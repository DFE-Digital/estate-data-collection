using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Benchmarks;

/// <summary>
/// Lightweight reproducible micro-benchmark suite measuring hot-path latency (p50/p95) and GC allocations
/// for CEL rule evaluation, JsonLogic rule evaluation, keyed-array DraftPayloadMerger, and BoundedYamlParser
/// on realistic multi-block estate survey payloads.
/// Run: <c>dotnet run -c Release --project test/EstateDataCollection.Benchmarks</c>
/// </summary>
public static class Program
{
    public static async Task Main(string[] args)
    {
        var iterations = args.Length > 0 && int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : 25;

        Console.WriteLine($"EstateDataCollection Performance Benchmarks ({iterations} measured iterations after warmup)");
        Console.WriteLine(new string('-', 96));
        Console.WriteLine($"{"Benchmark",-46} {"p50 (ms)",10} {"p95 (ms)",10} {"Alloc (KB)",12}");
        Console.WriteLine(new string('-', 96));

        var surveyJson = BuildSurveyPayloadJson(blockCount: 100, questionsPerBlock: 2);
        var celRules = BuildCelRules(ruleCount: 40);
        var jsonLogicRules = BuildJsonLogicRules(ruleCount: 40);
        var yamlDoc = BuildSyntheticOdcsYaml(propertyCount: 100);
        var draftChunks = BuildDraftChunks(chunkCount: 25, blocksPerChunk: 4);
        IReadOnlyList<KeyedArrayMergeRule> keyedRules = [new KeyedArrayMergeRule("/blocks", ["id"])];

        var options = Options.Create(new ValidationOptions());
        var celEngine = new CelQualityEngine(options);
        var jsonLogicEngine = new JsonLogicQualityEngine(options);
        var coordinator = new QualityRuleCoordinator(
            [celEngine, jsonLogicEngine],
            [],
            options,
            new QualityRuleCoordinatorInstrumentation(NullLogger<QualityRuleCoordinator>.Instance),
            RuleFunctionRegistry.Default,
            ContractDialectRegistry.Default);

        await RunBenchmarkAsync("QualityRuleCoordinator (40 CEL x 100 blocks)", iterations, async () =>
        {
            var res = await coordinator.ValidateAsync(surveyJson, celRules);
            if (res.IsFailure)
            {
                throw new InvalidOperationException(res.Error.Description);
            }
        });

        await RunBenchmarkAsync("QualityRuleCoordinator (40 JsonLogic x 100 blocks)", iterations, async () =>
        {
            var res = await coordinator.ValidateAsync(surveyJson, jsonLogicRules);
            if (res.IsFailure)
            {
                throw new InvalidOperationException(res.Error.Description);
            }
        });

        await RunBenchmarkAsync("DraftPayloadMerger (25 chunks, keyed /blocks)", iterations, () =>
        {
            var merged = DraftPayloadMerger.MergeJsonPayloads(draftChunks, keyedRules);
            if (merged.IsFailure)
            {
                throw new InvalidOperationException(merged.Error.Description);
            }

            return Task.CompletedTask;
        });

        var odcsParser = new OdcsContractParser(ContractDialectRegistry.Default);
        await RunBenchmarkAsync("OdcsContractParser + BoundedYaml (100 props)", iterations, () =>
        {
            var parsed = odcsParser.Parse(yamlDoc);
            if (parsed.IsFailure)
            {
                throw new InvalidOperationException(parsed.Error.Description);
            }

            return Task.CompletedTask;
        });

        Console.WriteLine(new string('-', 96));
    }

    private static async Task RunBenchmarkAsync(string name, int iterations, Func<Task> action)
    {
        // Warmup caches & JIT
        for (var w = 0; w < 3; w++)
        {
            await action();
        }

        var timingsMs = new double[iterations];
        long totalAllocated = 0;

        for (var i = 0; i < iterations; i++)
        {
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            await action();
            var elapsed = Stopwatch.GetElapsedTime(start);
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();

            timingsMs[i] = elapsed.TotalMilliseconds;
            totalAllocated += Math.Max(0, allocAfter - allocBefore);
        }

        Array.Sort(timingsMs);
        var p50 = timingsMs[iterations / 2];
        var p95 = timingsMs[Math.Min(iterations - 1, (int)Math.Ceiling(iterations * 0.95) - 1)];
        var avgAllocKb = (totalAllocated / (double)iterations) / 1024.0;

        Console.WriteLine($"{name,-46} {p50,10:F2} {p95,10:F2} {avgAllocKb,12:F1}");
    }

    private static string BuildSurveyPayloadJson(int blockCount, int questionsPerBlock)
    {
        var blocks = new JsonArray();
        for (var i = 0; i < blockCount; i++)
        {
            var block = new JsonObject
            {
                ["id"] = $"BLK-{i:D4}",
                ["areaSqm"] = 250 + (i * 5),
                ["yearBuilt"] = 1960 + (i % 60),
                ["conditionGrade"] = (i % 4) switch { 0 => "A", 1 => "B", 2 => "C", _ => "D" }
            };

            for (var q = 0; q < questionsPerBlock; q++)
            {
                block[$"q{q}"] = $"Answer-{i}-{q}";
            }

            blocks.Add(block);
        }

        return new JsonObject
        {
            ["urn"] = 104521,
            ["siteName"] = "Benchmark Primary School",
            ["blocks"] = blocks
        }.ToJsonString();
    }

    private static IReadOnlyList<BusinessRule> BuildCelRules(int ruleCount)
    {
        var rules = new List<BusinessRule>(ruleCount);
        for (var i = 0; i < ruleCount; i++)
        {
            rules.Add(new BusinessRule
            {
                Id = $"CEL-{i:D3}",
                Description = $"Benchmark CEL rule {i}",
                Path = "blocks[*]",
                Engine = "cel",
                Implementation = JsonValue.Create("areaSqm > 0 && yearBuilt >= 1800 && yearBuilt <= 2030"),
                Message = "Block area and build year must be within valid bounds."
            });
        }

        return rules;
    }

    private static IReadOnlyList<BusinessRule> BuildJsonLogicRules(int ruleCount)
    {
        var rules = new List<BusinessRule>(ruleCount);
        for (var i = 0; i < ruleCount; i++)
        {
            var expr = JsonNode.Parse("""{"and":[{">":[{"var":"areaSqm"},0]},{">=":[{"var":"yearBuilt"},1800]}]}""");
            rules.Add(new BusinessRule
            {
                Id = $"JL-{i:D3}",
                Description = $"Benchmark JsonLogic rule {i}",
                Path = "blocks[*]",
                Engine = "jsonlogic",
                Assert = expr,
                Message = "Block area and build year must be valid."
            });
        }

        return rules;
    }

    private static IReadOnlyList<string> BuildDraftChunks(int chunkCount, int blocksPerChunk)
    {
        var chunks = new List<string>(chunkCount);
        for (var c = 0; c < chunkCount; c++)
        {
            var blocks = new JsonArray();
            for (var b = 0; b < blocksPerChunk; b++)
            {
                var idx = (c * blocksPerChunk) + b;
                blocks.Add(new JsonObject
                {
                    ["id"] = $"BLK-{idx:D4}",
                    ["areaSqm"] = 200 + idx,
                    ["conditionGrade"] = "B"
                });
            }

            chunks.Add(new JsonObject
            {
                ["urn"] = 104521,
                ["blocks"] = blocks
            }.ToJsonString());
        }

        return chunks;
    }

    private static string BuildSyntheticOdcsYaml(int propertyCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine("apiVersion: v3.0.2");
        sb.AppendLine("kind: DataContract");
        sb.AppendLine("id: bench-contract");
        sb.AppendLine("version: 1.0.0");
        sb.AppendLine("schema:");
        sb.AppendLine("  - name: survey");
        sb.AppendLine("    properties:");
        for (var i = 0; i < propertyCount; i++)
        {
            sb.AppendLine($"      - name: field_{i}");
            sb.AppendLine("        logicalType: string");
            sb.AppendLine("        required: false");
        }

        return sb.ToString();
    }
}
