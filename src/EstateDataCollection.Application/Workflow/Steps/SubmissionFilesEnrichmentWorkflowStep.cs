using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// <see cref="WorkflowStepGovernanceTier.SchemaConfigurable"/> enrichment step (Default: Off; auto-enabled
/// when effective <c>SchemaFilePolicy.Enabled == true</c>) projecting submission file attachments into
/// <c>ambient.files.*</c> and shorthand <c>files.*</c> for CEL/JsonLogic quality rules (ADR 0033).
/// </summary>
public sealed class SubmissionFilesEnrichmentWorkflowStep(
    ISubmissionFileStore fileStore,
    ISubmissionFileReadinessEvaluator readinessEvaluator,
    IOptions<FileManagementOptions>? fileOptions = null
) : WorkflowStepBase
{
    public const string Address = "submission-files-enrichment";

    private static readonly JsonSerializerOptions MetadataJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "Submission Files Enrichment",
        Kind: ValidationEngineKinds.ContextEnrichment,
        Description: "Injects submission attachment summaries, items, category groupings, and extracted metadata into ambient.files.* for quality rules.");

    public override string StepName => Address;

    public override bool DefaultEnabled => false;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SchemaConfigurable;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.SubmissionFilesEnrichment;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        // Support offline ambientFixtures["files"] or ambientFixtures["ambient"]["files"] (e.g. SchemaVerify).
        if (TryExtractFixtureFilesNode(context.AmbientFixtures, out var fixtureFilesNode) &&
            fixtureFilesNode is not null)
        {
            InjectFilesAmbient(context, fixtureFilesNode);
            var fixtureItemCount = (fixtureFilesNode as JsonObject)?["items"] is JsonArray arr ? arr.Count : 0;

            return new WorkflowStepOutcome(
                Succeeded: true,
                Summary: $"Loaded {fixtureItemCount} fixture file(s) into ambient.files.",
                ItemsEvaluated: fixtureItemCount);
        }

        var submissionId = context.SubmissionId;
        var now = DateTimeOffset.UtcNow;

        if (!submissionId.HasValue || submissionId.Value == Guid.Empty)
        {
            var emptySummary = readinessEvaluator.EvaluateEnvelopes(
                Guid.Empty,
                [],
                context.Schema.Metadata.FilePolicy,
                now);
            var emptyNode = BuildAmbientFilesObject([], emptySummary.Summary, now);
            InjectFilesAmbient(context, emptyNode);
            context.SetItem(new SubmissionFilesContextItem([], emptySummary.Summary));

            return new WorkflowStepOutcome(
                Succeeded: true,
                Summary: "No submission ID in context; seeded empty ambient.files projection.",
                ItemsEvaluated: 0);
        }

        var listResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () => fileStore.ListEnvelopesAsync(submissionId.Value, cancellationToken),
            records => new ProcessStepDetails(
                ItemCount: records.Count,
                Summary: $"Loaded {records.Count} file envelope(s) into ambient.files."),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 0,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        var envelopes = listResult.Value.Select(r => r.Envelope).ToArray();
        var readiness = readinessEvaluator.EvaluateEnvelopes(
            submissionId.Value,
            envelopes,
            context.Schema.Metadata.FilePolicy,
            now);

        var filesNode = BuildAmbientFilesObject(envelopes, readiness.Summary, now);
        InjectFilesAmbient(context, filesNode);
        context.SetItem(new SubmissionFilesContextItem(envelopes, readiness.Summary));

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: $"Projected {envelopes.Length} submission file(s) ({readiness.Summary.ReadyCount} ready) into ambient.files.",
            ItemsEvaluated: envelopes.Length);
    }

    private JsonObject BuildAmbientFilesObject(
        IReadOnlyList<SubmissionFileEnvelope> envelopes,
        Models.Files.SubmissionFilesSummaryDto summary,
        DateTimeOffset now)
    {
        var scanTimeoutMinutes = fileOptions?.Value.ScanTimeoutMinutes ?? 30;

        var itemsArray = new JsonArray();
        var byIdObj = new JsonObject();
        var byCategoryGroups = new Dictionary<string, JsonArray>(StringComparer.OrdinalIgnoreCase);

        foreach (var env in envelopes)
        {
            var effectiveStatus = env.GetEffectiveStatus(now);
            var itemObj = new JsonObject
            {
                ["fileId"] = env.FileId.ToString(),
                ["fileName"] = env.SanitisedFileName,
                ["extension"] = env.Extension,
                ["contentType"] = env.DetectedContentType ?? env.DeclaredContentType,
                ["sizeBytes"] = env.EffectiveSizeBytes,
                // Plain string enum name for ergonomic CEL/JsonLogic expressions (status == "Ready").
                ["status"] = effectiveStatus.ToString(),
                ["category"] = env.Category,
                ["sha256"] = env.OriginalSha256,
                ["isScanStale"] = env.IsScanStale(now, scanTimeoutMinutes)
            };

            if (env.ClientMetadata is { Count: > 0 })
            {
                var metaObj = new JsonObject();
                foreach (var (k, v) in env.ClientMetadata)
                {
                    metaObj[k] = v;
                }

                itemObj["clientMetadata"] = metaObj;
            }

            if (env.ExtractedMetadata is not null)
            {
                itemObj["extractedMetadata"] = JsonSerializer.SerializeToNode(env.ExtractedMetadata, MetadataJsonOptions);
            }

            itemsArray.Add(itemObj);
            byIdObj[env.FileId.ToString()] = itemObj.DeepClone();

            if (!string.IsNullOrWhiteSpace(env.Category))
            {
                if (!byCategoryGroups.TryGetValue(env.Category, out var catArr))
                {
                    catArr = new JsonArray();
                    byCategoryGroups[env.Category] = catArr;
                }

                catArr.Add(itemObj.DeepClone());
            }
        }

        var byCategoryObj = new JsonObject();
        foreach (var (cat, arr) in byCategoryGroups)
        {
            byCategoryObj[cat] = arr;
        }

        var summaryObj = new JsonObject
        {
            ["totalCount"] = summary.TotalEnvelopes,
            ["readyCount"] = summary.ReadyCount,
            ["pendingCount"] = summary.PendingCount,
            ["unsafeCount"] = summary.UnsafeCount,
            ["invalidCount"] = summary.InvalidCount,
            ["scanFailedCount"] = summary.ScanFailedCount,
            ["deletedCount"] = summary.DeletedCount,
            ["expiredCount"] = summary.ExpiredCount,
            ["totalReadySizeBytes"] = summary.TotalReadyBytes,
            ["isReadyToFinalise"] = summary.IsReadyForFinalisation,
            ["hasStaleScans"] = summary.StaleScanCount > 0
        };

        return new JsonObject
        {
            ["summary"] = summaryObj,
            ["items"] = itemsArray,
            ["byId"] = byIdObj,
            ["byCategory"] = byCategoryObj
        };
    }

    private static void InjectFilesAmbient(WorkflowContext context, JsonNode filesNode)
    {
        context.AmbientContext["files"] = filesNode.DeepClone();

        if (!context.AmbientContext.TryGetValue("ambient", out var existingAmbient) ||
            existingAmbient is not JsonObject ambientObj)
        {
            ambientObj = new JsonObject();
            context.AmbientContext["ambient"] = ambientObj;
        }

        ambientObj["files"] = filesNode.DeepClone();
    }

    private static bool TryExtractFixtureFilesNode(
        IReadOnlyDictionary<string, JsonNode?>? fixtures,
        out JsonNode? filesNode)
    {
        filesNode = null;
        if (fixtures is null)
        {
            return false;
        }

        foreach (var (k, v) in fixtures)
        {
            if (string.Equals(k, "files", StringComparison.OrdinalIgnoreCase) && v is not null)
            {
                filesNode = v.DeepClone();
                return true;
            }
        }

        foreach (var (k, v) in fixtures)
        {
            if (string.Equals(k, "ambient", StringComparison.OrdinalIgnoreCase) && v is JsonObject ambientObj)
            {
                foreach (var (nk, nv) in ambientObj)
                {
                    if (string.Equals(nk, "files", StringComparison.OrdinalIgnoreCase) && nv is not null)
                    {
                        filesNode = nv.DeepClone();
                        return true;
                    }
                }
            }
        }

        return false;
    }
}
