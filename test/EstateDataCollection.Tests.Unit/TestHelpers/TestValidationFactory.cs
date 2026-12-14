using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validation;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.Cde;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Infrastructure.Workflow.Enrichment;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using EstateDataCollection.Infrastructure.Workflow.ReferenceData;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Tests.Unit.TestHelpers;

internal static class TestValidationFactory
{
    public static IOptions<ValidationOptions> DefaultValidationOptions => Options.Create(new ValidationOptions());

    public static IOptions<ContractGroupOptions> DefaultContractGroupOptions => Options.Create(new ContractGroupOptions());

    public static IOptions<CdeViewOptions> DefaultCdeViewOptions => Options.Create(new CdeViewOptions());

    public static JsonSchemaNetValidator CreateJsonSchemaValidator(
        IOptions<ValidationOptions>? options = null,
        JsonSchemaNetValidatorInstrumentation? instrumentation = null)
    {
        return new JsonSchemaNetValidator(
            instrumentation ?? TestInstrumentation.JsonSchemaNetValidator,
            options ?? DefaultValidationOptions);
    }

    public static CelQualityEngine CreateCelEngine(IOptions<ValidationOptions>? options = null)
    {
        return new CelQualityEngine(options ?? DefaultValidationOptions);
    }

    public static JsonLogicQualityEngine CreateJsonLogicEngine(IOptions<ValidationOptions>? options = null)
    {
        return new JsonLogicQualityEngine(options ?? DefaultValidationOptions);
    }

    public static QualityRuleCoordinator CreateQualityRuleCoordinator(
        IEnumerable<IQualityRuleEngine>? engines = null,
        IEnumerable<IRuleContextEnricher>? contextEnrichers = null,
        IOptions<ValidationOptions>? options = null,
        QualityRuleCoordinatorInstrumentation? instrumentation = null)
    {
        var effectiveOptions = options ?? DefaultValidationOptions;
        var effectiveEngines = engines ??
        [
            CreateJsonLogicEngine(effectiveOptions),
            CreateCelEngine(effectiveOptions),
            new UniqueCombinationQualityEngine()
        ];
        var effectiveEnrichers = contextEnrichers ?? [new SurveyAnswerContextEnricher()];

        return new QualityRuleCoordinator(
            effectiveEngines,
            effectiveEnrichers,
            effectiveOptions,
            instrumentation ?? TestInstrumentation.QualityRuleCoordinator);
    }

    public static PipelineDispatcher CreatePipelineDispatcher(
        IWorkflowRunner runner,
        ContractGroupOptions? groupOptions = null,
        IPipelineRegistry? registry = null,
        IPipelineQueue? pipelineQueue = null,
        ProcessExecutionInstrumentation? processInstrumentation = null)
    {
        var effectiveRegistry = registry ?? PipelineRegistry.CreateDefault(runner.GetRegisteredDefinitions());
        return new PipelineDispatcher(
            effectiveRegistry,
            runner,
            pipelineQueue ?? NullPipelineQueue.Instance,
            Options.Create(groupOptions ?? new ContractGroupOptions()),
            processInstrumentation ?? TestInstrumentation.ProcessExecution);
    }

    public static PayloadValidationService CreatePayloadValidationService(
        ISchemaValidator? schemaValidator = null,
        IBusinessLogicValidator? logicValidator = null,
        ValidationOptions? options = null,
        ProcessExecutionInstrumentation? processInstrumentation = null,
        IWorkflowRunner? workflowRunner = null,
        IContractConsistencyAnalyser? consistencyAnalyser = null,
        IPipelineDispatcher? pipelineDispatcher = null,
        ContractGroupOptions? groupOptions = null,
        IPipelineRegistry? registry = null)
    {
        var effectiveOptions = Options.Create(options ?? new ValidationOptions());
        var effectiveSchemaValidator = schemaValidator ?? CreateJsonSchemaValidator(effectiveOptions);
        var effectiveLogicValidator = logicValidator ?? CreateQualityRuleCoordinator(options: effectiveOptions);
        var effectiveRunner = workflowRunner ?? WorkflowRunner.CreateDefault(
            effectiveSchemaValidator,
            effectiveLogicValidator,
            processInstrumentation,
            identifierIndexRepository: NullIdentifierIndexRepository.Instance,
            referenceDataProvider: NullReferenceDataProvider.Instance,
            cdeViewProvider: NullCdeViewProvider.Instance);
        var effectiveDispatcher = pipelineDispatcher ?? CreatePipelineDispatcher(
            effectiveRunner,
            groupOptions,
            registry,
            processInstrumentation: processInstrumentation);

        return new PayloadValidationService(
            effectiveLogicValidator,
            effectiveDispatcher,
            consistencyAnalyser ?? new ContractConsistencyAnalyser(),
            effectiveOptions);
    }

    public static SchemaVerificationService CreateSchemaVerificationService(
        IBusinessLogicValidator? logicValidator = null,
        ISchemaValidator? schemaValidator = null,
        IOdcsContractParser? odcsParser = null,
        IContractConsistencyAnalyser? consistencyAnalyser = null,
        IPipelineDispatcher? pipelineDispatcher = null,
        ValidationOptions? options = null,
        SchemaVerificationServiceInstrumentation? instrumentation = null,
        ContractGroupOptions? groupOptions = null)
    {
        var effectiveOptions = Options.Create(options ?? new ValidationOptions());
        var effectiveSchemaValidator = schemaValidator ?? CreateJsonSchemaValidator(effectiveOptions);
        var effectiveLogicValidator = logicValidator ?? CreateQualityRuleCoordinator(options: effectiveOptions);
        var effectiveDispatcher = pipelineDispatcher ?? CreatePipelineDispatcher(
            WorkflowRunner.CreateDefault(
                effectiveSchemaValidator,
                effectiveLogicValidator,
                identifierIndexRepository: NullIdentifierIndexRepository.Instance,
                referenceDataProvider: NullReferenceDataProvider.Instance,
                cdeViewProvider: NullCdeViewProvider.Instance),
            groupOptions);

        return new SchemaVerificationService(
            effectiveLogicValidator,
            effectiveSchemaValidator,
            odcsParser ?? new OdcsContractParser(),
            consistencyAnalyser ?? new ContractConsistencyAnalyser(),
            effectiveDispatcher,
            effectiveOptions,
            instrumentation ?? new SchemaVerificationServiceInstrumentation(
                NullLogger<SchemaVerificationService>.Instance));
    }
}
