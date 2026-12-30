using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatistics;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using Json.Schema;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Architecture;

public sealed class Phase3ArchitecturalConsolidationTests
{
    private sealed class ThrowingRuleEngine : IQualityRuleEngine
    {
        public string EngineName => "cel";
        public WorkflowEngineDescriptor Descriptor => new("cel", "Boom", ValidationEngineKinds.QualityRule, "Throws");
        public IReadOnlyList<ValidationMessage> ValidateSyntax(BusinessRule rule, string ruleId) => [];
        public Result<bool> Evaluate(BusinessRule rule, JsonNode enrichedContextNode, JsonNode rootNode) =>
            throw new InvalidOperationException("Simulated unexpected engine failure");
    }

    [Fact]
    public async Task QualityRuleCoordinator_Should_Map_JsonSyntaxError_To_JsonMalformed_And_RuntimeException_To_Failure()
    {
        var opts = msOptions.Create(new ValidationOptions { DefaultEngine = "cel" });
        var coordinator = new QualityRuleCoordinator(
            [new ThrowingRuleEngine()],
            [],
            opts,
            new QualityRuleCoordinatorInstrumentation(NullLogger<QualityRuleCoordinator>.Instance));

        var rule = new BusinessRule
        {
            Id = "r1",
            Engine = "cel",
            Implementation = JsonValue.Create("true")
        };

        var malformed = await coordinator.ValidateAsync("{ not valid json", [rule]);
        malformed.IsFailure.Should().BeTrue();
        malformed.Error.Type.Should().Be(ErrorType.Validation);
        malformed.Error.Code.Should().Be("Json.Malformed");

        var runtimeBoom = await coordinator.ValidateAsync("""{"ok":true}""", [rule]);
        runtimeBoom.IsFailure.Should().BeTrue();
        runtimeBoom.Error.Type.Should().Be(ErrorType.Failure);
        runtimeBoom.Error.Code.Should().NotBe("Json.Malformed");
    }

    [Fact]
    public async Task QualityRulesWorkflowStep_RecordSkipped_Should_Emit_Trace_For_FileManifestOnly_Schema()
    {
        var validator = Substitute.For<IBusinessLogicValidator>();
        var step = new QualityRulesWorkflowStep(validator);
        var meta = SchemaMetadata.CreateDraft(
            "manifest-only",
            1,
            """{"type":"object"}""",
            filePolicy: new SchemaFilePolicy
            {
                Enabled = true,
                ManifestBinding = new FileManifestBinding { ArrayPointer = "/evidence", FileIdProperty = "fileId" }
            });
        var schema = new ResolvedSchema(meta, JsonSchema.FromText(meta.RawJsonSchema));

        await using var ctx = new WorkflowContext(WorkflowOperationKind.SubmissionDraft, schema, "{}", new ValidationOptions());
        var stepExec = new WorkflowStepExecutionContext(
            new WorkflowStepAddress("default", step.StepId),
            new WorkflowStepBinding(step.StepId),
            SchemaStepPolicy: null,
            EffectiveEnabled: true,
            PreviousStepSucceeded: true);

        step.RecordSkipped(ctx, stepExec, "Skipped on draft");

        ctx.EngineTraces.Should().ContainSingle(t =>
            t.Descriptor.EngineId == "file-manifest" &&
            t.Outcome == SubmissionProcessOutcome.Skipped);
    }

    [Fact]
    public void ContractDialectRegistration_ScrutorScan_Should_Be_Idempotent_And_Expose_Adr0024_Nodes()
    {
        var services = new ServiceCollection();
        services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>();
        services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>();

        var dialectRegistrations = services.Where(s => s.ServiceType == typeof(IContractDialect)).ToList();
        dialectRegistrations.Should().ContainSingle(s => s.ImplementationType == typeof(EdcSurveyEnvelopeV1Dialect));

        var descriptor = new EdcSurveyEnvelopeV1Dialect().Descriptor;
        descriptor.CapabilityNodes.Should().NotBeEmpty();
        descriptor.CapabilityNodes.Should().Contain(n => n.Key == ContractDialectCapability.SchemaParsing);
        descriptor.DefaultCheckSeverityNodes.Should().NotBeEmpty();
    }

    [Fact]
    public void PayloadEntityExtractionContext_Should_Support_Generic_Buckets_And_Standard_Convenience_Helpers()
    {
        var sites = new List<string>();
        var custom = new List<string>();
        var ctx = new PayloadEntityExtractionContext(
            new JsonObject(),
            id => { if (id is not null) sites.Add(id); },
            _ => { },
            _ => { },
            additionalBuckets: new Dictionary<string, Action<string?>>
            {
                ["rooms"] = id => { if (id is not null) custom.Add(id); }
            });

        ctx.AddSiteId("S-1");
        ctx.AddBucketItem("rooms", "RM-101");

        sites.Should().ContainSingle().Which.Should().Be("S-1");
        custom.Should().ContainSingle().Which.Should().Be("RM-101");
    }

    [Fact]
    public void Adr0018_ViewModels_Should_Project_Conditional_Flags_And_Css_Classes()
    {
        var enabledVm = IdentifierConfigFieldsetViewModel.Create("enabled", "/urn", "/urn", "", true, []);
        var noneVm = IdentifierConfigFieldsetViewModel.Create("none", "", "", "", false, []);
        enabledVm.ConditionalPanelCssClass.Should().Be("govuk-radios__conditional");
        noneVm.ConditionalPanelCssClass.Should().Be("govuk-radios__conditional govuk-radios__conditional--hidden");

        var statRow = SchemaStatRowViewModel.From(new SchemaSubmissionStatistic(
            "s", 1, SchemaLifecycleState.Active, 2, 1, 1, 0, 1, 2, 3, 50, DateTimeOffset.UtcNow));
        statRow.HasDraftSubmissions.Should().BeTrue();
        statRow.HasFinalisedSubmissions.Should().BeTrue();

        var subsVm = new SubmissionsViewModel(
            new AdminPageMeta("Submissions", "submissions", "user@education.gov.uk"),
            new GetSubmissionsResult([], [], null, SchemaVersion: 2, SubmissionStatusFilter.All, null));
        subsVm.HasSelectedVersion.Should().BeTrue();
    }
}
