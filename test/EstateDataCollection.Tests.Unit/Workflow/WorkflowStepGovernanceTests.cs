using AwesomeAssertions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class WorkflowStepGovernanceTests
{
    private const string SimpleSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn"],
      "properties": { "urn": { "type": "integer" } }
    }
    """;

    [Fact]
    public void SecurityInvariant_Step_Cannot_Be_Disabled_By_Instance_Group_Or_Schema()
    {
        var options = new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["file-landing-cleanup"] = false
            }
        };
        var group = new ContractGroupProfile
        {
            Name = "custom",
            AllowSchemaOptOut = true,
            StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["file-landing-cleanup"] = false
            }
        };
        var schemaPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                ["file-landing-cleanup"] = new(enabled: false, operations: ["SchemaVerify"])
            }
        };

        var decision = WorkflowStepActivationResolver.ResolveStepActivation(
            "file-landing-cleanup",
            defaultEnabled: true,
            schemaPolicy,
            options,
            group,
            WorkflowStepGovernanceTier.SecurityInvariant);

        decision.Enabled.Should().BeTrue();
        decision.GovernanceOverrideBlocked.Should().BeTrue();
        WorkflowStepActivationResolver.CanSchemaRestrictOperations(WorkflowStepGovernanceTier.SecurityInvariant, group)
            .Should().BeFalse();
    }

    [Fact]
    public void PlatformGoverned_Step_Honours_Group_Or_Instance_But_Blocks_Schema_Disable_And_Operation_Narrowing()
    {
        var schemaDisabling = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                ["file-content-validation"] = new(enabled: false, operations: ["SchemaVerify"])
            }
        };

        var permissiveGroup = new ContractGroupProfile
        {
            Name = "permissive",
            AllowSchemaOptOut = true
        };

        // Schema cannot disable even if group has AllowSchemaOptOut = true
        var decision = WorkflowStepActivationResolver.ResolveStepActivation(
            "file-content-validation",
            defaultEnabled: true,
            schemaDisabling,
            options: null,
            groupProfile: permissiveGroup,
            governanceTier: WorkflowStepGovernanceTier.PlatformGoverned);

        decision.Enabled.Should().BeTrue();
        decision.GovernanceOverrideBlocked.Should().BeTrue();
        WorkflowStepActivationResolver.CanSchemaRestrictOperations(WorkflowStepGovernanceTier.PlatformGoverned, permissiveGroup)
            .Should().BeFalse();

        // Platform instance config CAN disable a PlatformGoverned step
        var instanceDisabling = new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["file-content-validation"] = false
            }
        };
        var instanceDecision = WorkflowStepActivationResolver.ResolveStepActivation(
            "file-content-validation",
            defaultEnabled: true,
            policy: null,
            options: instanceDisabling,
            groupProfile: permissiveGroup,
            governanceTier: WorkflowStepGovernanceTier.PlatformGoverned);

        instanceDecision.Enabled.Should().BeFalse();
        instanceDecision.GovernanceOverrideBlocked.Should().BeFalse();
    }

    [Fact]
    public void GroupGoverned_Step_Blocks_Schema_OptOut_By_Default_And_Allows_When_Group_Permits()
    {
        var schemaDisabling = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.JsonSchema] = new(enabled: false)
            }
        };

        var defaultGroup = ContractGroupProfile.CreateSubmissionDefault();
        var blockedDecision = WorkflowStepActivationResolver.ResolveStepActivation(
            WorkflowStepIds.JsonSchema,
            defaultEnabled: true,
            schemaDisabling,
            options: null,
            groupProfile: defaultGroup,
            governanceTier: WorkflowStepGovernanceTier.GroupGoverned);

        blockedDecision.Enabled.Should().BeTrue();
        blockedDecision.GovernanceOverrideBlocked.Should().BeTrue();
        WorkflowStepActivationResolver.CanSchemaRestrictOperations(WorkflowStepGovernanceTier.GroupGoverned, defaultGroup)
            .Should().BeFalse();

        var optOutGroup = new ContractGroupProfile
        {
            Name = "sandbox",
            AllowSchemaOptOut = true
        };
        var allowedDecision = WorkflowStepActivationResolver.ResolveStepActivation(
            WorkflowStepIds.JsonSchema,
            defaultEnabled: true,
            schemaDisabling,
            options: null,
            groupProfile: optOutGroup,
            governanceTier: WorkflowStepGovernanceTier.GroupGoverned);

        allowedDecision.Enabled.Should().BeFalse();
        allowedDecision.GovernanceOverrideBlocked.Should().BeFalse();
        WorkflowStepActivationResolver.CanSchemaRestrictOperations(WorkflowStepGovernanceTier.GroupGoverned, optOutGroup)
            .Should().BeTrue();
    }

    [Fact]
    public async Task WorkflowRunner_Should_Clamp_Protected_Step_Disable_And_Operations_Narrowing_FailClosed()
    {
        var invariantExecuted = false;
        var platformExecuted = false;

        var invariantStep = new GovernedTestStep(
            "security-invariant-step",
            WorkflowStepGovernanceTier.SecurityInvariant,
            () => invariantExecuted = true);
        var platformStep = new GovernedTestStep(
            "platform-governed-step",
            WorkflowStepGovernanceTier.PlatformGoverned,
            () => platformExecuted = true);

        var definition = new WorkflowDefinition(
            Name: "governed-pipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps:
            [
                // Even if binding.Enabled is false, SecurityInvariant must still run!
                new WorkflowStepBinding("security-invariant-step", Enabled: false, Required: true),
                new WorkflowStepBinding("platform-governed-step", Enabled: true, Required: true)
            ],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);

        var hostilePolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                ["security-invariant-step"] = new(enabled: false, operations: ["SchemaVerify"]),
                ["platform-governed-step"] = new(enabled: false, operations: ["SchemaVerify"])
            }
        };

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m.WithValidationPolicy(hostilePolicy))
            .Build();

        var runner = new WorkflowRunner(
            [invariantStep, platformStep],
            TestValidationFactory.CreatePipelineRegistry([definition], includeBuiltIns: false),
            TestInstrumentation.ProcessExecution);

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":100001}""",
            pipelineName: "governed-pipeline",
            groupProfile: ContractGroupProfile.CreateSubmissionDefault());

        await using var execution = (await runner.ExecuteAsync(definition, context)).ShouldSucceed();

        execution.Status.Should().Be(WorkflowRunStatus.Completed);
        invariantExecuted.Should().BeTrue();
        platformExecuted.Should().BeTrue();
    }

    [Fact]
    public void ContractConsistencyAnalyser_Should_Reject_Protected_Step_Disable_Operation_Narrowing_And_Unknown_Step_Even_With_Zero_Rules()
    {
        var platformStep = new GovernedTestStep("file-content-validation", WorkflowStepGovernanceTier.PlatformGoverned, () => { });
        var analyser = TestValidationFactory.CreateContractConsistencyAnalyser([platformStep]);

        var allOffProfile = new ContractAnalyserProfile
        {
            IdentifierAlignment = AnalyserCheckSeverity.Off,
            RuleFieldExistence = AnalyserCheckSeverity.Off,
            RuleFieldCasing = AnalyserCheckSeverity.Off,
            RuleTargetPaths = AnalyserCheckSeverity.Off,
            RuleDependencies = AnalyserCheckSeverity.Off,
            EnumLiterals = AnalyserCheckSeverity.Off,
            ThresholdInversions = AnalyserCheckSeverity.Off,
            RequiredVsOptionalConflicts = AnalyserCheckSeverity.Off,
            DisabledStepAmbientReferences = AnalyserCheckSeverity.Off
        };

        var hostilePolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.JsonSchema] = new(enabled: false),
                ["file-content-validation"] = new(enabled: true, operations: ["SchemaVerify"]),
                ["file-macr0-typo"] = new(enabled: true)
            }
        };

        var report = analyser.Analyse(
            SimpleSchemaJson,
            rules: [], // zero quality rules — governance check must still run!
            profile: allOffProfile,
            validationPolicy: hostilePolicy,
            groupProfile: ContractGroupProfile.CreateSubmissionDefault());

        report.Errors.Should().HaveCount(3);
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-STEP-DISABLE" && f.PropertyPath == "/validationPolicy/steps/json-schema");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-STEP-OPERATIONS" && f.PropertyPath == "/validationPolicy/steps/file-content-validation/operations");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-UNKNOWN-STEP" && f.PropertyPath == "/validationPolicy/steps/file-macr0-typo");
    }

    [Fact]
    public void WorkflowDefinitionIntegrityValidator_Should_Flag_Invalid_SecurityInvariant_And_Operation_Bindings()
    {
        var invariantStep = new GovernedTestStep(
            "cleanup-step",
            WorkflowStepGovernanceTier.SecurityInvariant,
            () => { },
            supportedOperations: new HashSet<WorkflowOperationKind> { WorkflowOperationKind.SubmissionFinalise });

        var brokenDefinition = new WorkflowDefinition(
            Name: "broken-pipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps: [new WorkflowStepBinding("cleanup-step", Enabled: false, Required: false)],
            OperationKind: WorkflowOperationKind.SubmissionDraft);

        var violations = WorkflowDefinitionIntegrityValidator.Validate([brokenDefinition], [invariantStep]);

        violations.Should().HaveCount(2);
        violations.Should().Contain(v => v.Contains("SecurityInvariant", StringComparison.Ordinal));
        violations.Should().Contain(v => v.Contains("does not support that operation", StringComparison.Ordinal));
    }

    [Fact]
    public void WorkflowDefinitionIntegrityValidator_Should_Pass_For_All_BuiltIn_Pipelines_And_Steps()
    {
        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator());

        var violations = WorkflowDefinitionIntegrityValidator.Validate(
            runner.GetRegisteredDefinitions(),
            runner.GetRegisteredSteps());

        violations.Should().BeEmpty();
    }

    private sealed class GovernedTestStep(
        string stepName,
        WorkflowStepGovernanceTier tier,
        Action onExecute,
        IReadOnlySet<WorkflowOperationKind>? supportedOperations = null
    ) : WorkflowStepBase
    {
        public override string StepName => stepName;
        public override bool DefaultEnabled => true;
        public override WorkflowStepGovernanceTier GovernanceTier => tier;
        public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => supportedOperations;
        public override SubmissionProcessDescriptor ProcessDescriptor => new(stepName, stepName);
        public override WorkflowEngineDescriptor EngineDescriptor => new(stepName, stepName, "test", "test step");

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            onExecute();
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true)));
        }
    }
}
