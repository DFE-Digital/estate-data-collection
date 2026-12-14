using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases.Schema.GetWorkflowCatalog;
using EstateDataCollection.Application.Validators;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases;

public sealed class GetWorkflowCatalogUseCaseTests
{
    private readonly IWorkflowRunnerFactory _runnerFactory = Substitute.For<IWorkflowRunnerFactory>();
    private readonly IBusinessLogicValidator _businessLogicValidator = Substitute.For<IBusinessLogicValidator>();
    private readonly ISchemaRegistry _schemaRegistry = Substitute.For<ISchemaRegistry>();

    public GetWorkflowCatalogUseCaseTests()
    {
        _schemaRegistry.ListSchemasAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([]));

        _businessLogicValidator.GetRegisteredEngines().Returns(
        [
            new WorkflowEngineDescriptor("jsonlogic", "JsonLogic Engine", ValidationEngineKinds.QualityRule, "Evaluates JsonLogic rules"),
            new WorkflowEngineDescriptor("cel", "Google CEL Engine", ValidationEngineKinds.QualityRule, "Evaluates CEL rules"),
            new WorkflowEngineDescriptor("unique", "Unique Constraint Engine", ValidationEngineKinds.QualityRule, "Checks unique fields")
        ]);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Expose_Registered_Steps_Pipelines_And_Engines_With_Default_Statuses()
    {
        // Arrange
        var jsonSchemaStep = CreateMockStep(
            WorkflowStepIds.JsonSchema,
            defaultEnabled: true,
            engineId: "json-schema",
            displayName: "JSON Schema Validator",
            kind: ValidationEngineKinds.StructuralSchema,
            processName: "Validation:JsonSchema");

        var crossSubmissionStep = CreateMockStep(
            WorkflowStepIds.CrossSubmissionEnrichment,
            defaultEnabled: false,
            engineId: "cross-submission-enrichment",
            displayName: "Cross-Submission Context Enricher",
            kind: ValidationEngineKinds.ContextEnrichment,
            processName: "Workflow:CrossSubmissionEnrichment");

        var qualityRulesStep = CreateMockStep(
            WorkflowStepIds.QualityRules,
            defaultEnabled: true,
            engineId: "quality-rules",
            displayName: "Quality Rules Step",
            kind: ValidationEngineKinds.QualityRule,
            processName: "Validation:QualityRules");

        _runnerFactory.GetRegisteredSteps().Returns([jsonSchemaStep, crossSubmissionStep, qualityRulesStep]);
        _runnerFactory.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                WorkflowOperationKind.SubmissionFinalise,
                WorkflowDefinition.DefaultPipelineKey,
                [
                    new(WorkflowStepIds.JsonSchema),
                    new(WorkflowStepIds.CrossSubmissionEnrichment, Required: false),
                    new("unregistered-optional-step", Required: false),
                    new(WorkflowStepIds.QualityRules,
                        RunCondition: WorkflowStepCondition.NoCriticalIssues,
                        DependsOnSteps: [WorkflowStepIds.JsonSchema])
                ])
        ]);

        var options = Options.Create(new ValidationOptions
        {
            DefaultEngine = "jsonlogic",
            EnabledEngines = ["jsonlogic", "cel"],
            UnknownEngineBehavior = UnknownEngineBehavior.Fail
        });

        var sut = new GetWorkflowCatalogUseCase(
            _runnerFactory,
            _businessLogicValidator,
            new ContractConsistencyAnalyser(),
            _schemaRegistry,
            options);

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(), CancellationToken.None)).ShouldSucceed();

        // Assert — steps
        catalog.Steps.Should().HaveCount(3);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.JsonSchema).Should().BeEquivalentTo(new
        {
            DefaultEnabled = true,
            EffectiveDefaultEnabled = true,
            InstanceDefaultOverride = (bool?)null
        });
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.JsonSchema).Status.Key
            .Should().Be(WorkflowStepActivationStatus.EnabledByDefault);

        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment).Should().BeEquivalentTo(new
        {
            DefaultEnabled = false,
            EffectiveDefaultEnabled = false,
            InstanceDefaultOverride = (bool?)null
        });
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment).Status.Key
            .Should().Be(WorkflowStepActivationStatus.DisabledByDefault);

        // Assert — pipeline & runtime addresses
        var pipeline = catalog.Pipelines.Should().ContainSingle().Subject;
        pipeline.PipelineKey.Should().Be(WorkflowDefinition.DefaultPipelineKey);
        pipeline.OperationKind.Key.Should().Be(WorkflowOperationKind.SubmissionFinalise);
        pipeline.Steps.Select(s => s.RuntimeAddress).Should().ContainInOrder(
            "Default.json-schema",
            "Default.cross-submission-enrichment",
            "Default.unregistered-optional-step",
            "Default.quality-rules");

        var missingStep = pipeline.Steps.Single(s => s.StepId == "unregistered-optional-step");
        missingStep.IsRegistered.Should().BeFalse();
        missingStep.Status.Key.Should().Be(WorkflowStepActivationStatus.Unregistered);

        var qualityBinding = pipeline.Steps.Single(s => s.StepId == WorkflowStepIds.QualityRules);
        qualityBinding.RunCondition.Key.Should().Be(WorkflowStepCondition.NoCriticalIssues);
        qualityBinding.DependsOnSteps.Should().ContainSingle().Which.Should().Be(WorkflowStepIds.JsonSchema);

        // Assert — engines (step engines except quality-rules wrapper + 3 rule engines + contract analyser)
        catalog.Engines.Should().Contain(e =>
            e.Descriptor.EngineId == "json-schema" && e.Category == "WorkflowStep" && e.EffectiveEnabled);
        catalog.Engines.Should().Contain(e =>
            e.Descriptor.EngineId == "cross-submission-enrichment" &&
            e.Category == "WorkflowStep" &&
            !e.EffectiveEnabled &&
            e.Status.Key == WorkflowStepActivationStatus.DisabledByDefault);
        catalog.Engines.Should().Contain(e =>
            e.Descriptor.EngineId == "jsonlogic" &&
            e.Category == "QualityRuleEngine" &&
            e.IsDefaultEngine &&
            e.EffectiveEnabled);
        catalog.Engines.Should().Contain(e =>
            e.Descriptor.EngineId == "unique" &&
            e.Category == "QualityRuleEngine" &&
            !e.EffectiveEnabled &&
            e.Status.Key == WorkflowStepActivationStatus.DisabledByInstanceConfig);
        catalog.Engines.Should().Contain(e =>
            e.Descriptor.EngineId == ContractConsistencyAnalyser.EngineDescriptor.EngineId &&
            e.Category == "ContractAnalyser" &&
            e.EffectiveEnabled);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Reflect_Instance_WorkflowStepDefaults_Overrides()
    {
        // Arrange
        var jsonSchemaStep = CreateMockStep(
            WorkflowStepIds.JsonSchema,
            defaultEnabled: true,
            engineId: "json-schema",
            displayName: "JSON Schema Validator",
            kind: ValidationEngineKinds.StructuralSchema,
            processName: "Validation:JsonSchema");

        var crossSubmissionStep = CreateMockStep(
            WorkflowStepIds.CrossSubmissionEnrichment,
            defaultEnabled: false,
            engineId: "cross-submission-enrichment",
            displayName: "Cross-Submission Context Enricher",
            kind: ValidationEngineKinds.ContextEnrichment,
            processName: "Workflow:CrossSubmissionEnrichment");

        _runnerFactory.GetRegisteredSteps().Returns([jsonSchemaStep, crossSubmissionStep]);
        _runnerFactory.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                WorkflowOperationKind.SubmissionDraft,
                WorkflowDefinition.DefaultPipelineKey,
                [new(WorkflowStepIds.JsonSchema), new(WorkflowStepIds.CrossSubmissionEnrichment, Required: false)])
        ]);

        var options = Options.Create(new ValidationOptions
        {
            WorkflowStepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.JsonSchema] = false,
                [WorkflowStepIds.CrossSubmissionEnrichment] = true
            }
        });

        var sut = new GetWorkflowCatalogUseCase(
            _runnerFactory,
            _businessLogicValidator,
            new ContractConsistencyAnalyser(),
            _schemaRegistry,
            options);

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(), CancellationToken.None)).ShouldSucceed();

        // Assert
        var jsonStep = catalog.Steps.Single(s => s.StepName == WorkflowStepIds.JsonSchema);
        jsonStep.InstanceDefaultOverride.Should().BeFalse();
        jsonStep.EffectiveDefaultEnabled.Should().BeFalse();
        jsonStep.Status.Key.Should().Be(WorkflowStepActivationStatus.DisabledByInstanceConfig);

        var crossStep = catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment);
        crossStep.InstanceDefaultOverride.Should().BeTrue();
        crossStep.EffectiveDefaultEnabled.Should().BeTrue();
        crossStep.Status.Key.Should().Be(WorkflowStepActivationStatus.EnabledByInstanceConfig);

        catalog.InstanceStepDefaults.Should().ContainKey(WorkflowStepIds.CrossSubmissionEnrichment).WhoseValue.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_Should_Surface_NonDeleted_Schema_Overrides_And_Aggregate_Step_Counts()
    {
        // Arrange
        var crossStep = CreateMockStep(
            WorkflowStepIds.CrossSubmissionEnrichment,
            defaultEnabled: false,
            engineId: "cross-submission-enrichment",
            displayName: "Cross-Submission Context Enricher",
            kind: ValidationEngineKinds.ContextEnrichment,
            processName: "Workflow:CrossSubmissionEnrichment");
        var idStep = CreateMockStep(
            WorkflowStepIds.IdentifierExtraction,
            defaultEnabled: true,
            engineId: "identifier-extractor",
            displayName: "Identifier Extractor",
            kind: ValidationEngineKinds.IdentifierExtraction,
            processName: "Validation:IdentifierExtraction");

        _runnerFactory.GetRegisteredSteps().Returns([idStep, crossStep]);
        _runnerFactory.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(WorkflowOperationKind.SubmissionDraft, WorkflowDefinition.DefaultPipelineKey, [new(WorkflowStepIds.IdentifierExtraction)]),
            new WorkflowDefinition(WorkflowOperationKind.SubmissionDraft, "QaIngest", [new(WorkflowStepIds.IdentifierExtraction)])
        ]);

        var activeWithOverrides = new SchemaMetadataBuilder()
            .WithName("ccd-elemental")
            .WithVersion(3)
            .WithValidationPolicy(new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>
                {
                    [WorkflowStepIds.CrossSubmissionEnrichment] = new(enabled: true),
                    [WorkflowStepIds.IdentifierExtraction] = new(enabled: false)
                }
            })
            .Build();

        var customPipelineSchema = new SchemaMetadataBuilder()
            .WithName("qa-ingest-contract")
            .WithVersion(1)
            .Unscheduled()
            .WithValidationPolicy(new SchemaValidationPolicy { WorkflowPipelineKey = "QaIngest" })
            .Build();

        var defaultSchema = new SchemaMetadataBuilder()
            .WithName("plain-schema")
            .WithVersion(1)
            .Build();

        var deletedSchema = new SchemaMetadataBuilder()
            .WithName("deleted-schema")
            .WithVersion(1)
            .WithValidationPolicy(new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>
                {
                    [WorkflowStepIds.CrossSubmissionEnrichment] = new(enabled: true)
                }
            })
            .Build();
        deletedSchema.MarkDeleted();

        _schemaRegistry.ListSchemasAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success(
                [activeWithOverrides, customPipelineSchema, defaultSchema, deletedSchema]));

        var sut = new GetWorkflowCatalogUseCase(
            _runnerFactory,
            _businessLogicValidator,
            new ContractConsistencyAnalyser(),
            _schemaRegistry,
            TestValidationFactory.DefaultValidationOptions);

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(), CancellationToken.None)).ShouldSucceed();

        // Assert
        catalog.SchemaOverrides.Should().HaveCount(2);
        catalog.SchemaOverrides.Should().Contain(o =>
            o.SchemaName == "ccd-elemental" &&
            o.Version == 3 &&
            o.LifecycleState.Key == SchemaLifecycleState.Active &&
            o.PipelineKey == WorkflowDefinition.DefaultPipelineKey &&
            o.StepOverrides[WorkflowStepIds.CrossSubmissionEnrichment] &&
            !o.StepOverrides[WorkflowStepIds.IdentifierExtraction]);

        catalog.SchemaOverrides.Should().Contain(o =>
            o.SchemaName == "qa-ingest-contract" &&
            o.PipelineKey == "QaIngest" &&
            o.StepOverrides.Count == 0);

        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment).SchemaOptInCount.Should().Be(1);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.IdentifierExtraction).SchemaOptOutCount.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_When_PipelineKey_Filter_Provided_Should_Filter_Pipelines_And_Overrides_While_Preserving_AvailableKeys()
    {
        // Arrange
        var step = CreateMockStep(
            WorkflowStepIds.JsonSchema,
            defaultEnabled: true,
            engineId: "json-schema",
            displayName: "JSON Schema Validator",
            kind: ValidationEngineKinds.StructuralSchema,
            processName: "Validation:JsonSchema");

        _runnerFactory.GetRegisteredSteps().Returns([step]);
        _runnerFactory.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(WorkflowOperationKind.SubmissionDraft, WorkflowDefinition.DefaultPipelineKey, [new(WorkflowStepIds.JsonSchema)]),
            new WorkflowDefinition(WorkflowOperationKind.SchemaIngest, "QaIngest", [new(WorkflowStepIds.JsonSchema)])
        ]);

        var defaultOverride = new SchemaMetadataBuilder()
            .WithName("default-override")
            .WithVersion(1)
            .WithValidationPolicy(new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy> { [WorkflowStepIds.JsonSchema] = new(enabled: true) }
            })
            .Build();
        var qaOverride = new SchemaMetadataBuilder()
            .WithName("qa-override")
            .WithVersion(1)
            .WithValidationPolicy(new SchemaValidationPolicy { WorkflowPipelineKey = "QaIngest" })
            .Build();

        _schemaRegistry.ListSchemasAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([defaultOverride, qaOverride]));

        var sut = new GetWorkflowCatalogUseCase(
            _runnerFactory,
            _businessLogicValidator,
            new ContractConsistencyAnalyser(),
            _schemaRegistry,
            TestValidationFactory.DefaultValidationOptions);

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(PipelineKey: "QaIngest"), CancellationToken.None))
            .ShouldSucceed();

        // Assert
        catalog.FilteredPipelineKey.Should().Be("QaIngest");
        catalog.AvailablePipelineKeys.Should().BeEquivalentTo(["Default", "QaIngest"]);
        catalog.Pipelines.Should().ContainSingle(p => p.PipelineKey == "QaIngest");
        catalog.SchemaOverrides.Should().ContainSingle(o => o.SchemaName == "qa-override");
    }

    [Fact]
    public void WorkflowsViewModel_Should_Group_Identical_Pipelines_And_Map_Status_Tags()
    {
        // Arrange
        var defaultSteps = new[]
        {
            new WorkflowPipelineStepInfo(
                Order: 1,
                StepId: WorkflowStepIds.JsonSchema,
                RuntimeAddress: "Default.json-schema",
                DisplayName: "JSON Schema Validator",
                ProcessName: "Validation:JsonSchema",
                BindingEnabled: true,
                Required: true,
                IsRegistered: true,
                RunCondition: WorkflowStepCondition.Always,
                DependsOnSteps: [],
                DefaultEnabled: true,
                EffectiveDefaultEnabled: true,
                Status: WorkflowStepActivationStatus.EnabledByDefault)
        };

        var catalog = new GetWorkflowCatalogResult(
            Engines: [],
            Steps: [],
            Pipelines:
            [
                new(WorkflowDefinition.DefaultPipelineKey, WorkflowOperationKind.SubmissionDraft, defaultSteps),
                new(WorkflowDefinition.DefaultPipelineKey, WorkflowOperationKind.SubmissionFinalise, defaultSteps),
                new(WorkflowDefinition.DefaultPipelineKey, WorkflowOperationKind.SchemaVerify, defaultSteps),
                new(WorkflowDefinition.DefaultPipelineKey, WorkflowOperationKind.SchemaIngest, defaultSteps)
            ],
            SchemaOverrides: [],
            DefaultRuleEngine: "jsonlogic",
            UnknownEngineBehavior: UnknownEngineBehavior.Fail,
            EnabledRuleEngines: ["jsonlogic", "cel"],
            InstanceStepDefaults: new Dictionary<string, bool>(),
            FilteredPipelineKey: null,
            AvailablePipelineKeys: [WorkflowDefinition.DefaultPipelineKey]);

        var vm = new WorkflowsViewModel(
            new AdminPageMeta("Workflows & Engines", "workflows"),
            catalog);

        // Assert
        vm.DistinctPipelineCount.Should().Be(1);
        vm.PipelineDefinitionCount.Should().Be(4);
        vm.PipelineGroups.Should().ContainSingle();
        vm.PipelineGroups[0].Operations.Should().HaveCount(4);

        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.EnabledByDefault)
            .Should().Be(("Enabled (default)", "govuk-tag govuk-tag--green"));
        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.EnabledByInstanceConfig)
            .Should().Be(("Enabled (instance)", "govuk-tag govuk-tag--turquoise"));
        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.DisabledByDefault)
            .Should().Be(("Opt-in (default off)", "govuk-tag govuk-tag--grey"));
        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.DisabledByInstanceConfig)
            .Should().Be(("Disabled (instance)", "govuk-tag govuk-tag--orange"));
        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.Unregistered)
            .Should().Be(("Unregistered", "govuk-tag govuk-tag--red"));
    }

    private static IWorkflowStep CreateMockStep(
        string stepId,
        bool defaultEnabled,
        string engineId,
        string displayName,
        string kind,
        string processName)
    {
        var step = Substitute.For<IWorkflowStep>();
        step.StepId.Returns(stepId);
        step.DefaultEnabled.Returns(defaultEnabled);
        step.EngineDescriptor.Returns(new WorkflowEngineDescriptor(engineId, displayName, kind, $"Description for {engineId}"));
        step.ProcessDescriptor.Returns(new SubmissionProcessDescriptor(processName, engineId));
        return step;
    }
}
