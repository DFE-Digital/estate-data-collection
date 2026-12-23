using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validation;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Infrastructure.Workflow.Enrichment;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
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

    public static PipelineRegistry CreatePipelineRegistry(
        IEnumerable<WorkflowDefinition>? additionalDefinitions = null,
        bool includeBuiltIns = true)
    {
        if (!includeBuiltIns)
        {
            return new PipelineRegistry(
                additionalDefinitions is null
                    ? []
                    : [new InMemoryWorkflowDefinitionProvider(additionalDefinitions)]);
        }

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddApplication();

        if (additionalDefinitions is not null)
        {
            services.AddSingleton<IWorkflowDefinitionProvider>(
                new InMemoryWorkflowDefinitionProvider(additionalDefinitions));
        }

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = false
        });
        using var scope = provider.CreateScope();
        return (PipelineRegistry)scope.ServiceProvider.GetRequiredService<IPipelineRegistry>();
    }

    public static WorkflowRunner CreateWorkflowRunner(
        ISchemaValidator? schemaValidator = null,
        IBusinessLogicValidator? logicValidator = null,
        ProcessExecutionInstrumentation? processInstrumentation = null,
        IIdentifierIndexRepository? identifierIndexRepository = null,
        IReferenceDataProvider? referenceDataProvider = null,
        ICdeViewProvider? cdeViewProvider = null,
        IEnumerable<WorkflowDefinition>? additionalDefinitions = null,
        ISubmissionFileStore? submissionFileStore = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddApplication();
        services.AddNullWorkflowProviders();

        if (additionalDefinitions is not null)
        {
            services.AddSingleton<IWorkflowDefinitionProvider>(
                new InMemoryWorkflowDefinitionProvider(additionalDefinitions));
        }

        services.Replace(ServiceDescriptor.Singleton<ISchemaValidator>(
            schemaValidator ?? CreateJsonSchemaValidator()));
        services.Replace(ServiceDescriptor.Singleton<IBusinessLogicValidator>(
            logicValidator ?? CreateQualityRuleCoordinator()));
        services.Replace(ServiceDescriptor.Singleton(
            processInstrumentation ?? TestInstrumentation.ProcessExecution));

        if (identifierIndexRepository is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(identifierIndexRepository));
        }

        if (referenceDataProvider is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(referenceDataProvider));
        }

        if (cdeViewProvider is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(cdeViewProvider));
        }

        if (submissionFileStore is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(submissionFileStore));
        }

        configureServices?.Invoke(services);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = false
        });
        using var scope = provider.CreateScope();
        return (WorkflowRunner)scope.ServiceProvider.GetRequiredService<IWorkflowRunner>();
    }

    public static ContractConsistencyAnalyser CreateContractConsistencyAnalyser(
        IEnumerable<IWorkflowStep>? additionalSteps = null,
        bool includeBuiltIns = true)
    {
        if (!includeBuiltIns)
        {
            return new ContractConsistencyAnalyser(additionalSteps ?? []);
        }

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddApplication();
        services.AddNullWorkflowProviders();
        services.Replace(ServiceDescriptor.Singleton<ISchemaValidator>(CreateJsonSchemaValidator()));
        services.Replace(ServiceDescriptor.Singleton<IBusinessLogicValidator>(CreateQualityRuleCoordinator()));
        services.Replace(ServiceDescriptor.Singleton(TestInstrumentation.ProcessExecution));

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = false
        });
        using var scope = provider.CreateScope();

        var steps = scope.ServiceProvider.GetServices<IWorkflowStep>().ToList();
        if (additionalSteps is not null)
        {
            steps.AddRange(additionalSteps);
        }

        return new ContractConsistencyAnalyser(steps);
    }

    public static PipelineDispatcher CreatePipelineDispatcher(
        IWorkflowRunner runner,
        ContractGroupOptions? groupOptions = null,
        IPipelineRegistry? registry = null,
        IPipelineQueue? pipelineQueue = null,
        ProcessExecutionInstrumentation? processInstrumentation = null)
    {
        var runnerDefinitions = runner.GetRegisteredDefinitions();
        var effectiveRegistry = registry ?? CreatePipelineRegistry(
            runnerDefinitions,
            includeBuiltIns: runnerDefinitions.Count == 0);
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
        var effectiveRunner = workflowRunner ?? CreateWorkflowRunner(
            effectiveSchemaValidator,
            effectiveLogicValidator,
            processInstrumentation);
        var effectiveDispatcher = pipelineDispatcher ?? CreatePipelineDispatcher(
            effectiveRunner,
            groupOptions,
            registry,
            processInstrumentation: processInstrumentation);

        return new PayloadValidationService(
            effectiveLogicValidator,
            effectiveDispatcher,
            consistencyAnalyser ?? CreateContractConsistencyAnalyser(),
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
            CreateWorkflowRunner(effectiveSchemaValidator, effectiveLogicValidator),
            groupOptions);

        return new SchemaVerificationService(
            effectiveLogicValidator,
            effectiveSchemaValidator,
            odcsParser ?? new OdcsContractParser(),
            consistencyAnalyser ?? CreateContractConsistencyAnalyser(),
            effectiveDispatcher,
            effectiveOptions,
            instrumentation ?? new SchemaVerificationServiceInstrumentation(
                NullLogger<SchemaVerificationService>.Instance));
    }
}
