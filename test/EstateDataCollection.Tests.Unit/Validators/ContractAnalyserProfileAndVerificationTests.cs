using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validators;
using EstateDataCollection.Application.Validators.Logic;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Application.Validators.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Workflow;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Options;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Validators;

public sealed class ContractAnalyserProfileAndVerificationTests
{
    private const string SchoolSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn", "pupilCount"],
      "properties": {
        "urn": { "type": "string" },
        "pupilCount": { "type": "integer", "minimum": 0 },
        "status": { "type": "string", "enum": ["OPEN", "CLOSED"] }
      }
    }
    """;

    private const string InternalSchemaNoUrnJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["score"],
      "properties": {
        "score": { "type": "integer" }
      }
    }
    """;

    [Fact]
    public void ContractConsistencyAnalyser_ProfileSeverities_Should_Suppress_Downgrade_And_Escalate_Findings()
    {
        var analyser = new ContractConsistencyAnalyser();
        var rules = new List<BusinessRule>
        {
            // Triggers field_casing (default Error): PupilCount vs pupilCount
            new()
            {
                Id = "r-casing",
                Engine = "jsonlogic",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = JsonNode.Parse("""{ ">=": [{ "var": "PupilCount" }, 0] }""")
            },
            // Triggers threshold_severity_inversion (default Warning): Error <= 50 vs Warning <= 100
            new()
            {
                Id = "r-err-bound",
                Engine = "jsonlogic",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = JsonNode.Parse("""{ "<=": [{ "var": "pupilCount" }, 50] }""")
            },
            new()
            {
                Id = "r-warn-bound",
                Engine = "jsonlogic",
                Path = "/",
                Severity = RuleSeverity.Warning,
                Implementation = JsonNode.Parse("""{ "<=": [{ "var": "pupilCount" }, 100] }""")
            }
        };

        // 1. Default profile: casing = Error, threshold inversion = Warning
        var defaultReport = analyser.Analyse(SchoolSchemaJson, rules, ContractAnalyserProfile.CreateSubmissionDefault());
        defaultReport.Errors.Should().Contain(e => e.RuleId == "r-casing");
        defaultReport.Warnings.Should().Contain(w => w.Metadata != null && Equals(w.Metadata["check"], "threshold_severity_inversion"));

        // 2. Downgrade casing to Warning and escalate threshold inversion to Error
        var customProfile = ContractAnalyserProfile.CreateSubmissionDefault();
        customProfile.RuleFieldCasing = AnalyserCheckSeverity.Warning;
        customProfile.ThresholdInversions = AnalyserCheckSeverity.Error;

        var customReport = analyser.Analyse(SchoolSchemaJson, rules, customProfile);
        customReport.Errors.Should().NotContain(e => e.RuleId == "r-casing");
        customReport.Warnings.Should().Contain(w => w.RuleId == "r-casing");
        customReport.Errors.Should().Contain(e => e.Metadata != null && Equals(e.Metadata["check"], "threshold_severity_inversion"));

        // 3. Turn both Off -> zero findings for both checks
        var offProfile = ContractAnalyserProfile.CreateSubmissionDefault();
        offProfile.RuleFieldCasing = AnalyserCheckSeverity.Off;
        offProfile.ThresholdInversions = AnalyserCheckSeverity.Off;

        var offReport = analyser.Analyse(SchoolSchemaJson, rules, offProfile);
        offReport.Errors.Should().BeEmpty();
        offReport.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void ContractConsistencyAnalyser_DisabledStepAmbientReferences_Should_Flag_JsonLogic_And_Cel_When_Steps_Are_Disabled()
    {
        var analyser = new ContractConsistencyAnalyser();
        var rules = new List<BusinessRule>
        {
            new()
            {
                Id = "r-cde-jl",
                Engine = "jsonlogic",
                Path = "/",
                Implementation = JsonNode.Parse("""{ "==": [{ "var": "ambient.cde.school.open" }, true] }""")
            },
            new()
            {
                Id = "r-ref-cel",
                Engine = "cel",
                Path = "/",
                Implementation = JsonValue.Create("ambient.reference.codes.exists(c, c == status)")
            },
            new()
            {
                Id = "r-xsub-cel",
                Engine = "cel",
                Path = "/",
                Implementation = JsonValue.Create("ambient.cross_submission.previousCount <= pupilCount")
            }
        };

        var disabledPolicy = SchemaValidationPolicy.Default;
        var profile = ContractAnalyserProfile.CreateSubmissionDefault();
        profile.DisabledStepAmbientReferences = AnalyserCheckSeverity.Warning;

        // Steps off by default -> 3 warnings
        var disabledReport = analyser.Analyse(
            SchoolSchemaJson,
            rules,
            profile,
            validationPolicy: disabledPolicy,
            validationOptions: new ValidationOptions(),
            groupProfile: ContractGroupProfile.CreateSubmissionDefault());

        disabledReport.Warnings.Should().HaveCount(3);
        disabledReport.Warnings.Select(w => w.RuleId).Should().BeEquivalentTo(["r-cde-jl", "r-ref-cel", "r-xsub-cel"]);

        // Enable CDE & CrossSubmission via group profile, Reference via schema policy -> 0 warnings
        var enablingGroup = ContractGroupProfile.CreateSubmissionDefault();
        enablingGroup.StepDefaults[WorkflowStepIds.CdeViewEnrichment] = true;
        enablingGroup.StepDefaults[WorkflowStepIds.CrossSubmissionEnrichment] = true;

        var enablingPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.ReferenceDataEnrichment] = new(enabled: true)
            }
        };

        var enabledReport = analyser.Analyse(
            SchoolSchemaJson,
            rules,
            profile,
            validationPolicy: enablingPolicy,
            validationOptions: new ValidationOptions(),
            groupProfile: enablingGroup);

        enabledReport.Warnings.Should().NotContain(w => w.Metadata != null && Equals(w.Metadata["check"], "disabled_step_ambient_reference"));
    }

    [Fact]
    public void WorkflowStepActivationResolver_Should_Respect_FourLayer_Precedence()
    {
        const string step = WorkflowStepIds.CdeViewEnrichment;

        var instanceOptions = new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [step] = true
            }
        };

        var groupDisabling = new ContractGroupProfile
        {
            Name = "custom-group",
            StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [step] = false
            }
        };

        var schemaEnabling = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [step] = new(enabled: true)
            }
        };

        // Layer 1: Step default (false)
        WorkflowStepActivationResolver.IsStepEnabled(step, defaultEnabled: false, policy: null, options: null, groupProfile: null)
            .Should().BeFalse();

        // Layer 2: Instance default overrides step default -> true
        WorkflowStepActivationResolver.IsStepEnabled(step, defaultEnabled: false, policy: null, options: instanceOptions, groupProfile: null)
            .Should().BeTrue();

        // Layer 3: Group default overrides instance default -> false
        WorkflowStepActivationResolver.IsStepEnabled(step, defaultEnabled: false, policy: null, options: instanceOptions, groupProfile: groupDisabling)
            .Should().BeFalse();

        // Layer 4: Per-schema override overrides group default -> true
        WorkflowStepActivationResolver.IsStepEnabled(step, defaultEnabled: false, policy: schemaEnabling, options: instanceOptions, groupProfile: groupDisabling)
            .Should().BeTrue();
    }

    [Fact]
    public async Task SchemaVerificationService_With_WorkflowRunnerFactory_Should_Execute_Fixtures_And_Honour_Profile_IdentifierAlignment()
    {
        // Arrange
        var schemaValidator = new JsonSchemaNetValidator();
        var logicCoordinator = new QualityRuleCoordinator();
        var runner = WorkflowRunner.CreateDefault(schemaValidator, logicCoordinator);
        var groupOptions = Options.Create(new ContractGroupOptions());
        var runnerFactory = new WorkflowRunnerFactory(runner, groupOptions);

        var sut = TestValidationFactory.CreateSchemaVerificationService(
            logicValidator: logicCoordinator,
            schemaValidator: schemaValidator,
            workflowRunnerFactory: runnerFactory);

        const string rulesJson = """
        [
          {
            "id": "score-positive",
            "description": "Score must be positive",
            "engine": "jsonlogic",
            "path": "/",
            "assert": { ">": [{ "var": "score" }, 0] },
            "message": "Score must be positive"
          }
        ]
        """;

        // 1. Submission group (IdentifierAlignment = Error): schema without URN fails syntax alignment
        var submissionResult = (await sut.VerifyCandidateSchemaAsync(
            InternalSchemaNoUrnJson,
            rulesJson,
            ["""{"score":10}"""],
            ["""{"score":0}"""],
            groupProfile: ContractGroupProfile.CreateSubmissionDefault())).ShouldSucceed();

        submissionResult.IsSuccessful.Should().BeFalse();
        submissionResult.SyntaxErrors.Should().NotBeEmpty();

        // 2. Warning profile: emits warning instead of syntax error and executes fixtures via workflow runner
        var warningGroup = ContractGroupProfile.CreateSubmissionDefault();
        warningGroup.AnalyserProfile.IdentifierAlignment = AnalyserCheckSeverity.Warning;

        var warningResult = (await sut.VerifyCandidateSchemaAsync(
            InternalSchemaNoUrnJson,
            rulesJson,
            ["""{"score":10}"""],
            ["""{"score":0}"""],
            groupProfile: warningGroup)).ShouldSucceed();

        warningResult.IsSuccessful.Should().BeTrue();
        warningResult.Warnings.Should().NotBeEmpty();
        warningResult.InvalidFixtureOutcomes.Should().ContainSingle(o => o.FailedAsExpected);

        // 3. Internal group qa-results (IdentifierAlignment = Off): clean pass with no identifier warnings
        var qaResultsResult = (await sut.VerifyCandidateSchemaAsync(
            InternalSchemaNoUrnJson,
            rulesJson,
            ["""{"score":10}"""],
            ["""{"score":0}"""],
            groupProfile: ContractGroupProfile.CreateQaResultsDefault())).ShouldSucceed();

        qaResultsResult.IsSuccessful.Should().BeTrue();
        qaResultsResult.SyntaxErrors.Should().BeEmpty();
        qaResultsResult.FixtureErrors.Should().BeEmpty();
        qaResultsResult.InvalidFixtureOutcomes.Should().ContainSingle(o => o.FailedAsExpected);
    }

    [Fact]
    public async Task SchemaVerificationService_With_WorkflowRunnerFactory_Should_Gate_StepAmbientFixtures_When_Step_Is_Disabled()
    {
        // Arrange
        var schemaValidator = new JsonSchemaNetValidator();
        var logicCoordinator = new QualityRuleCoordinator();
        var runner = WorkflowRunner.CreateDefault(
            schemaValidator,
            logicCoordinator,
            referenceDataProvider: new EstateDataCollection.Infrastructure.Workflow.Providers.NullReferenceDataProvider());
        var runnerFactory = new WorkflowRunnerFactory(runner, Options.Create(new ContractGroupOptions()));

        var sut = TestValidationFactory.CreateSchemaVerificationService(
            logicValidator: logicCoordinator,
            schemaValidator: schemaValidator,
            workflowRunnerFactory: runnerFactory);

        const string rulesJson = """
        [
          {
            "id": "ref-check",
            "description": "Status must be in reference data",
            "engine": "jsonlogic",
            "path": "/",
            "assert": { "in": [{ "var": "status" }, { "var": "ambient.reference.allowedStatuses" }] },
            "message": "Status must be in reference data"
          }
        ]
        """;

        var ambientFixtures = new Dictionary<string, JsonNode?>
        {
            ["reference"] = JsonNode.Parse("""{ "allowedStatuses": ["OPEN"] }""")
        };

        var validPayload = """{"urn":"104521","pupilCount":10,"status":"OPEN"}""";

        // 1. Reference step disabled -> ambient.reference is NOT seeded, so fixture fails rule evaluation
        var disabledPolicy = SchemaValidationPolicy.Default;
        var disabledResult = (await sut.VerifyCandidateSchemaAsync(
            SchoolSchemaJson,
            rulesJson,
            [validPayload],
            [],
            validationPolicy: disabledPolicy,
            ambientFixtures: ambientFixtures,
            groupProfile: ContractGroupProfile.CreateSubmissionDefault())).ShouldSucceed();

        disabledResult.IsSuccessful.Should().BeFalse();
        disabledResult.FixtureErrors.Should().NotBeEmpty();

        // 2. Reference step enabled -> ambient.reference IS seeded from ambientFixtures and fixture passes
        var enabledPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.ReferenceDataEnrichment] = new(enabled: true)
            }
        };

        var enabledResult = (await sut.VerifyCandidateSchemaAsync(
            SchoolSchemaJson,
            rulesJson,
            [validPayload],
            [],
            validationPolicy: enabledPolicy,
            ambientFixtures: ambientFixtures,
            groupProfile: ContractGroupProfile.CreateSubmissionDefault())).ShouldSucceed();

        enabledResult.IsSuccessful.Should().BeTrue();
        enabledResult.FixtureErrors.Should().BeEmpty();
    }
}
