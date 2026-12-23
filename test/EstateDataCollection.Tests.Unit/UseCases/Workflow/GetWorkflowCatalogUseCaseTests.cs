using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Workflow.Catalog;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases.Workflow;

public sealed class GetWorkflowCatalogUseCaseTests
{
    private readonly IPipelineDispatcher _pipelineDispatcher = Substitute.For<IPipelineDispatcher>();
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

        _pipelineDispatcher.GetRegisteredSteps().Returns([jsonSchemaStep, crossSubmissionStep, qualityRulesStep]);
        _pipelineDispatcher.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                Name: PipelineNames.SubmissionFinalise,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionFinaliseValidatingEvent>()],
                Steps:
                [
                    new(WorkflowStepIds.JsonSchema),
                    new(WorkflowStepIds.CrossSubmissionEnrichment, Required: false),
                    new("unregistered-optional-step", Required: false),
                    new(WorkflowStepIds.QualityRules,
                        RunCondition: WorkflowStepCondition.NoCriticalIssues,
                        DependsOnSteps: [WorkflowStepIds.JsonSchema])
                ],
                OperationKind: WorkflowOperationKind.SubmissionFinalise)
        ]);

        var options = Options.Create(new ValidationOptions
        {
            DefaultEngine = "jsonlogic",
            EnabledEngines = ["jsonlogic", "cel"],
            UnknownEngineBehavior = UnknownEngineBehavior.Fail
        });

        var sut = new GetWorkflowCatalogUseCase(
            _pipelineDispatcher,
            _businessLogicValidator,
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            _schemaRegistry,
            options,
            TestValidationFactory.DefaultContractGroupOptions);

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

        // Assert — pipeline, mode, triggers & runtime addresses
        var pipeline = catalog.Pipelines.Should().ContainSingle().Subject;
        pipeline.Name.Should().Be(PipelineNames.SubmissionFinalise);
        pipeline.Mode.Key.Should().Be(WorkflowExecutionMode.Direct);
        pipeline.ErrorPolicy!.Key.Should().Be(WorkflowErrorPolicy.Hard);
        pipeline.Triggers.Should().ContainSingle(t =>
            t.EventName == nameof(SubmissionFinaliseValidatingEvent));
        pipeline.OperationKind!.Key.Should().Be(WorkflowOperationKind.SubmissionFinalise);
        pipeline.Steps.Select(s => s.RuntimeAddress).Should().ContainInOrder(
            "submission-finalise.json-schema",
            "submission-finalise.cross-submission-enrichment",
            "submission-finalise.unregistered-optional-step",
            "submission-finalise.quality-rules");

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

        _pipelineDispatcher.GetRegisteredSteps().Returns([jsonSchemaStep, crossSubmissionStep]);
        _pipelineDispatcher.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                Name: PipelineNames.SubmissionDraft,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionDraftValidatingEvent>()],
                Steps: [new(WorkflowStepIds.JsonSchema), new(WorkflowStepIds.CrossSubmissionEnrichment, Required: false)],
                OperationKind: WorkflowOperationKind.SubmissionDraft)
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
            _pipelineDispatcher,
            _businessLogicValidator,
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            _schemaRegistry,
            options,
            TestValidationFactory.DefaultContractGroupOptions);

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

        _pipelineDispatcher.GetRegisteredSteps().Returns([idStep, crossStep]);
        _pipelineDispatcher.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                Name: PipelineNames.SubmissionDraft,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionDraftValidatingEvent>()],
                Steps: [new(WorkflowStepIds.IdentifierExtraction)],
                OperationKind: WorkflowOperationKind.SubmissionDraft)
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
                [activeWithOverrides, defaultSchema, deletedSchema]));

        var sut = new GetWorkflowCatalogUseCase(
            _pipelineDispatcher,
            _businessLogicValidator,
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            _schemaRegistry,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions);

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(), CancellationToken.None)).ShouldSucceed();

        // Assert
        catalog.SchemaOverrides.Should().ContainSingle(o =>
            o.SchemaName == "ccd-elemental" &&
            o.Version == 3 &&
            o.LifecycleState.Key == SchemaLifecycleState.Active &&
            o.ContractGroup == ContractGroupNames.Submission &&
            o.StepOverrides[WorkflowStepIds.CrossSubmissionEnrichment] &&
            !o.StepOverrides[WorkflowStepIds.IdentifierExtraction]);

        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment).SchemaOptInCount.Should().Be(1);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.IdentifierExtraction).SchemaOptOutCount.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_When_PipelineName_Filter_Provided_Should_Filter_Pipelines_While_Preserving_AvailableNames()
    {
        // Arrange
        var step = CreateMockStep(
            WorkflowStepIds.JsonSchema,
            defaultEnabled: true,
            engineId: "json-schema",
            displayName: "JSON Schema Validator",
            kind: ValidationEngineKinds.StructuralSchema,
            processName: "Validation:JsonSchema");

        _pipelineDispatcher.GetRegisteredSteps().Returns([step]);
        _pipelineDispatcher.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                Name: PipelineNames.SubmissionDraft,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionDraftValidatingEvent>()],
                Steps: [new(WorkflowStepIds.JsonSchema)],
                OperationKind: WorkflowOperationKind.SubmissionDraft),
            new WorkflowDefinition(
                Name: PipelineNames.SchemaVerify,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SchemaVerificationRequestedEvent>()],
                Steps: [new(WorkflowStepIds.JsonSchema)],
                OperationKind: WorkflowOperationKind.SchemaVerify)
        ]);

        var sut = new GetWorkflowCatalogUseCase(
            _pipelineDispatcher,
            _businessLogicValidator,
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            _schemaRegistry,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions);

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(PipelineName: PipelineNames.SchemaVerify), CancellationToken.None))
            .ShouldSucceed();

        // Assert
        catalog.FilteredPipelineName.Should().Be(PipelineNames.SchemaVerify);
        catalog.AvailablePipelineNames.Should().BeEquivalentTo([PipelineNames.SubmissionDraft, PipelineNames.SchemaVerify]);
        catalog.Pipelines.Should().ContainSingle(p => p.Name == PipelineNames.SchemaVerify);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Apply_Default_Contract_Group_StepDefaults()
    {
        // Arrange
        var identifierStep = CreateMockStep(
            WorkflowStepIds.IdentifierExtraction,
            defaultEnabled: true,
            engineId: "identifier-extraction",
            displayName: "Identifier Extraction",
            kind: ValidationEngineKinds.ContextEnrichment,
            processName: "Workflow:IdentifierExtraction");

        _pipelineDispatcher.GetRegisteredSteps().Returns([identifierStep]);
        _pipelineDispatcher.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                Name: PipelineNames.SubmissionFinalise,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionFinaliseValidatingEvent>()],
                Steps: [new(WorkflowStepIds.IdentifierExtraction)],
                OperationKind: WorkflowOperationKind.SubmissionFinalise)
        ]);

        var groupOptions = new ContractGroupOptions
        {
            DefaultGroup = "custom-internal",
            Groups = new Dictionary<string, ContractGroupProfile>(StringComparer.OrdinalIgnoreCase)
            {
                ["custom-internal"] = new()
                {
                    Name = "custom-internal",
                    StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                    {
                        [WorkflowStepIds.IdentifierExtraction] = false
                    }
                }
            }
        };

        var sut = new GetWorkflowCatalogUseCase(
            _pipelineDispatcher,
            _businessLogicValidator,
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            _schemaRegistry,
            TestValidationFactory.DefaultValidationOptions,
            Options.Create(groupOptions));

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(), CancellationToken.None)).ShouldSucceed();

        // Assert
        var stepInfo = catalog.Pipelines.Single(p => p.Name == PipelineNames.SubmissionFinalise)
            .Steps.Single(s => s.StepId == WorkflowStepIds.IdentifierExtraction);
        stepInfo.EffectiveDefaultEnabled.Should().BeFalse();
        stepInfo.Status.Key.Should().Be(WorkflowStepActivationStatus.DisabledByContractGroup);
    }

    [Fact]
    public void WorkflowsViewModel_Should_Expose_Pipeline_Mode_Triggers_And_Map_Status_Tags()
    {
        // Arrange
        var defaultSteps = new[]
        {
            new WorkflowPipelineStepInfo(
                Order: 1,
                StepId: WorkflowStepIds.JsonSchema,
                RuntimeAddress: "submission-finalise.json-schema",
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
                new(
                    Name: PipelineNames.SubmissionFinalise,
                    Mode: WorkflowExecutionMode.Direct,
                    Triggers:
                    [
                        new(nameof(SubmissionFinaliseValidatingEvent)),
                        new(nameof(SubmissionStatusCheckingEvent))
                    ],
                    Steps: defaultSteps,
                    OperationKind: WorkflowOperationKind.SubmissionFinalise,
                    ErrorPolicy: WorkflowErrorPolicy.Hard)
            ],
            SchemaOverrides: [],
            DefaultRuleEngine: "jsonlogic",
            UnknownEngineBehavior: UnknownEngineBehavior.Fail,
            EnabledRuleEngines: ["jsonlogic", "cel"],
            InstanceStepDefaults: new Dictionary<string, bool>(),
            FilteredPipelineName: null,
            AvailablePipelineNames: [PipelineNames.SubmissionFinalise]);

        var vm = new WorkflowsViewModel(
            new AdminPageMeta("Workflows & Engines", "workflows"),
            catalog);

        // Assert
        vm.DistinctPipelineCount.Should().Be(1);
        vm.PipelineTriggerCount.Should().Be(2);
        vm.PipelineGroups.Should().ContainSingle();
        vm.PipelineGroups[0].SequenceNumber.Should().Be(1);
        vm.PipelineGroups[0].ModeLabel.Should().Be("Direct");
        vm.PipelineGroups[0].ErrorPolicyLabel.Should().Be("Hard");
        vm.PipelineGroups[0].ErrorPolicyTagCssClass.Should().Be("govuk-tag govuk-tag--orange");
        vm.PipelineGroups[0].HasOperationKind.Should().BeTrue();
        vm.PipelineGroups[0].OperationKindDisplay.Should().Be("SubmissionFinalise");
        vm.PipelineGroups[0].StepCountShortDisplay.Should().Be("1 step");
        vm.PipelineGroups[0].HasTriggers.Should().BeTrue();
        vm.PipelineGroups[0].Triggers.Should().Equal(
            nameof(SubmissionFinaliseValidatingEvent),
            nameof(SubmissionStatusCheckingEvent));
        vm.PipelineGroups[0].RawPipelineJson.Should().Contain("submission-finalise");
        vm.PipelineGroups[0].Steps[0].HasProcessName.Should().BeTrue();

        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.EnabledByDefault)
            .Should().Be(("Enabled (default)", "govuk-tag govuk-tag--green"));
        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.DisabledByDefault)
            .Should().Be(("Opt-in (default off)", "govuk-tag govuk-tag--grey"));
        WorkflowsViewModel.MapActivationStatus(WorkflowStepActivationStatus.EnabledByInstanceConfig)
            .Should().Be(("Enabled (instance)", "govuk-tag govuk-tag--turquoise"));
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
        step.ProcessDescriptor.Returns(new SubmissionProcessDescriptor(processName, engineId));
        step.EngineDescriptor.Returns(new WorkflowEngineDescriptor(engineId, displayName, kind, $"{displayName} description"));
        return step;
    }
}
