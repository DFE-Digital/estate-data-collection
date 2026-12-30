using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Files.Validators;
using EstateDataCollection.Infrastructure.Registry;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;
using AdminHealthEndpoint = EstateDataCollection.AzureFunctions.Admin.Routes.Admin.GetHealthEndpoint;
using PublicHealthEndpoint = EstateDataCollection.AzureFunctions.Public.Routes.GetHealthEndpoint;

namespace EstateDataCollection.Tests.Unit.Security;

/// <summary>
/// Deterministic seeded fuzzing, parser-hardening, readiness health-probe, and CI supply-chain pin tests.
/// </summary>
public sealed class ParserAndMergerFuzzTests
{
    [Fact]
    public void BoundedYamlParser_Fuzz_Should_Never_Throw_Unhandled_Exceptions_Across_Malformed_And_Hostile_Inputs()
    {
        var rng = new Random(20261230);
        var adversarialSeeds = new[]
        {
            "",
            "   \n\t  ",
            "---",
            "a: &a [1, 2]\nb: *a",
            string.Concat(Enumerable.Repeat("a:\n  ", 80)) + "leaf: 1",
            "key: [unclosed, array",
            "\"unterminated string",
            "\0\u0001\u0002\u0003: \uFFFF",
            "a: !custom/tag foo\nb: !!binary R0lGODlh",
            string.Concat(Enumerable.Repeat("[", 100)) + string.Concat(Enumerable.Repeat("]", 100)),
            "- a: 1\n- b: 2\n  c:\n    - *missing_alias"
        };

        var parser = new OdcsContractParser();
        foreach (var seed in adversarialSeeds)
        {
            var result = parser.Parse(seed);
            // Must return a clean Result (success or validation failure), never throw.
            (result.IsSuccess || result.IsFailure).Should().BeTrue();
        }

        // 60 randomized byte/character sequences
        var alphabet = "abc123:-\n []{}&*!\"'#\t,./\\|>\0";
        for (var i = 0; i < 60; i++)
        {
            var len = rng.Next(1, 256);
            var sb = new StringBuilder(len);
            for (var j = 0; j < len; j++)
            {
                sb.Append(alphabet[rng.Next(alphabet.Length)]);
            }

            var res = parser.Parse(sb.ToString());
            (res.IsSuccess || res.IsFailure).Should().BeTrue();
        }
    }

    [Fact]
    public void DraftPayloadMerger_Fuzz_Should_Handle_Arbitrary_Json_Structures_Without_Unhandled_Exceptions()
    {
        var rng = new Random(90210);
        var keyedRules = new[] { new KeyedArrayMergeRule("/items", ["id"]) };

        var corpus = new[]
        {
            "{}",
            """{"items":[]}""",
            """{"items":null}""",
            """{"items":"not-an-array"}""",
            """{"items":[{"id":"1","v":1},null,42,{"noId":true}]}""",
            """{"items":[{"id":"1","v":2,"nested":{"a":null}},{"id":"2","v":3}]}""",
            """{"a":{"b":{"c":1}}}""",
            """{"a":{"b":null}}""",
            "null",
            "[]",
            "not-json-at-all",
            ""
        };

        for (var i = 0; i < 60; i++)
        {
            var chunkCount = rng.Next(1, 6);
            var chunks = new List<string>(chunkCount);
            for (var c = 0; c < chunkCount; c++)
            {
                chunks.Add(corpus[rng.Next(corpus.Length)]);
            }

            var merged = DraftPayloadMerger.MergeJsonPayloads(chunks, keyedRules);
            (merged.IsSuccess || merged.IsFailure).Should().BeTrue();
        }
    }

    [Fact]
    public void SchemaNameValidator_Fuzz_Should_Reject_All_PathTraversal_And_Control_Characters()
    {
        var hostileNames = new[]
        {
            "", " ", ".", "..", "../etc/passwd", "foo/bar", "foo\\bar", "foo%2fbar",
            "-leading-dash", "_leading-underscore", ".hidden", "name\0null", "name\r\ninjected",
            "a b", "schema?query=1", "schema#frag", new string('a', 129)
        };

        foreach (var bad in hostileNames)
        {
            SchemaNameValidator.IsValid(bad).Should().BeFalse($"hostile schema name '{bad}' must be rejected");
        }

        SchemaNameValidator.IsValid("edc-survey_v1.0").Should().BeTrue();
        SchemaNameValidator.IsValid(new string('a', 128)).Should().BeTrue();
    }

    [Fact]
    public async Task BinaryFileValidators_Fuzz_Should_Never_Crash_On_Corrupt_Or_Hostile_Streams()
    {
        var rng = new Random(4242);
        var ooxmlValidator = new OoxmlMacroFileValidator();
        var pdfValidator = new PdfHeaderFileValidator();

        var hostileSamples = new[]
        {
            Array.Empty<byte>(),
            Encoding.ASCII.GetBytes("%PDF-1.7\n/OpenAction << /S /JavaScript /JS (app.alert(1)) >>\n%%EOF"),
            Encoding.ASCII.GetBytes("%PDF-1.7\n/Launch /F (cmd.exe)\n%%EOF"),
            Encoding.ASCII.GetBytes("PK\x03\x04corrupt-zip-header-truncated"),
            new byte[] { 0xFF, 0xD8, 0xFF, 0x00, 0x01, 0x02 }
        };

        var samples = new List<byte[]>(hostileSamples);
        for (var i = 0; i < 30; i++)
        {
            var buf = new byte[rng.Next(1, 512)];
            rng.NextBytes(buf);
            samples.Add(buf);
        }

        foreach (var bytes in samples)
        {
            using var msPdf = new MemoryStream(bytes);
            var pdfInput = new FileInspectionInput(
                FileId: Guid.CreateVersion7(),
                SubmissionId: Guid.CreateVersion7(),
                SanitisedFileName: "fuzz.pdf",
                Extension: ".pdf",
                DeclaredContentType: "application/pdf",
                ActualSizeBytes: bytes.Length,
                HeaderBytes: bytes);

            var pdfRes = await pdfValidator.ValidateAsync(pdfInput, msPdf);
            pdfRes.Should().NotBeNull();

            using var msDocx = new MemoryStream(bytes);
            var docxInput = pdfInput with
            {
                SanitisedFileName = "fuzz.docx",
                Extension = ".docx",
                DeclaredContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
            };

            var ooxmlRes = await ooxmlValidator.ValidateAsync(docxInput, msDocx);
            ooxmlRes.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task HealthEndpoints_Should_Return_200_When_Storage_Healthy_And_503_When_Storage_Unreachable()
    {
        var healthyBlob = Substitute.For<BlobServiceClient>();
        healthyBlob.GetPropertiesAsync(Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(new BlobServiceProperties(), Substitute.For<Response>()));

        var publicHealthy = new PublicHealthEndpoint(healthyBlob, msOptions.Create(new PublicAuthOptions()));
        var adminHealthy = new AdminHealthEndpoint(healthyBlob, msOptions.Create(new AdminAuthOptions()));

        var pubOk = await publicHealthy.HandleAsync(new DefaultHttpContext().Request);
        pubOk.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status200OK);

        var admOk = await adminHealthy.HandleAsync(new DefaultHttpContext().Request);
        admOk.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status200OK);

        var failingBlob = Substitute.For<BlobServiceClient>();
        failingBlob.GetPropertiesAsync(Arg.Any<CancellationToken>())
            .Returns<Task<Response<BlobServiceProperties>>>(_ => throw new RequestFailedException(503, "Storage down"));

        var publicUnhealthy = new PublicHealthEndpoint(failingBlob, msOptions.Create(new PublicAuthOptions()));
        var pubFail = await publicUnhealthy.HandleAsync(new DefaultHttpContext().Request);
        pubFail.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public void All_GitHub_Workflows_And_Composite_Actions_Should_Pin_ThirdParty_Actions_By_Full_Commit_Sha()
    {
        var repoRoot = LocateRepositoryRoot();
        var githubDir = Path.Combine(repoRoot, ".github");
        Directory.Exists(githubDir).Should().BeTrue();

        var yamlFiles = Directory.GetFiles(githubDir, "*.yml", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(githubDir, "*.yaml", SearchOption.AllDirectories))
            .Where(f => !Path.GetFileName(f).Equals("dependabot.yml", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        yamlFiles.Should().NotBeEmpty();

        var usesRegex = new Regex(@"^\s*-?\s*uses:\s*(?<ref>\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        var shaPinRegex = new Regex(@"^[^@]+@[0-9a-f]{40}$", RegexOptions.CultureInvariant);

        foreach (var file in yamlFiles)
        {
            var content = File.ReadAllText(file);
            foreach (Match match in usesRegex.Matches(content))
            {
                var actionRef = match.Groups["ref"].Value.Trim('\'', '"');
                if (actionRef.StartsWith("./", StringComparison.Ordinal))
                {
                    continue; // Local composite action
                }

                shaPinRegex.IsMatch(actionRef).Should().BeTrue(
                    $"Third-party action '{actionRef}' in '{Path.GetRelativePath(repoRoot, file)}' must be pinned to a full 40-char commit SHA.");
            }
        }
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EstateDataCollection.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate EstateDataCollection.slnx above test output directory.");
    }
}
