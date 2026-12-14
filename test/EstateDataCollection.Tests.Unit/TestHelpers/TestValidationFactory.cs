using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.Validators;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow;
using EstateDataCollection.Infrastructure.Workflow.Cde;
using EstateDataCollection.Infrastructure.Workflow.Providers;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Tests.Unit.TestHelpers;

internal static class TestValidationFactory
{
    public static IOptions<ValidationOptions> DefaultValidationOptions => Options.Create(new ValidationOptions());

    public static IOptions<ContractGroupOptions> DefaultContractGroupOptions => Options.Create(new ContractGroupOptions());

    public static IOptions<CdeViewOptions> DefaultCdeViewOptions => Options.Create(new CdeViewOptions());

    public static WorkflowRunnerFactory CreateRunnerFactory(
        IWorkflowRunner runner,
        ContractGroupOptions? groupOptions = null)
    {
        return new WorkflowRunnerFactory(
            runner,
            Options.Create(groupOptions ?? new ContractGroupOptions()));
    }

    public static PayloadValidationService CreatePayloadValidationService(
        ISchemaValidator? schemaValidator = null,
        IBusinessLogicValidator? logicValidator = null,
        ValidationOptions? options = null,
        ProcessExecutionInstrumentation? processInstrumentation = null,
        IWorkflowRunner? workflowRunner = null,
        IContractConsistencyAnalyser? consistencyAnalyser = null,
        IWorkflowRunnerFactory? workflowRunnerFactory = null,
        ContractGroupOptions? groupOptions = null)
    {
        var effectiveSchemaValidator = schemaValidator ?? new JsonSchemaNetValidator();
        var effectiveLogicValidator = logicValidator ?? new QualityRuleCoordinator();
        var effectiveRunner = workflowRunner ?? WorkflowRunner.CreateDefault(
            effectiveSchemaValidator,
            effectiveLogicValidator,
            processInstrumentation);
        var effectiveFactory = workflowRunnerFactory ?? CreateRunnerFactory(effectiveRunner, groupOptions);

        return new PayloadValidationService(
            effectiveLogicValidator,
            effectiveFactory,
            consistencyAnalyser ?? new ContractConsistencyAnalyser(),
            Options.Create(options ?? new ValidationOptions()));
    }

    public static SchemaVerificationService CreateSchemaVerificationService(
        IBusinessLogicValidator? logicValidator = null,
        ISchemaValidator? schemaValidator = null,
        IOdcsContractParser? odcsParser = null,
        IContractConsistencyAnalyser? consistencyAnalyser = null,
        IWorkflowRunnerFactory? workflowRunnerFactory = null,
        ValidationOptions? options = null,
        SchemaVerificationServiceInstrumentation? instrumentation = null,
        ContractGroupOptions? groupOptions = null)
    {
        var effectiveSchemaValidator = schemaValidator ?? new JsonSchemaNetValidator();
        var effectiveLogicValidator = logicValidator ?? new QualityRuleCoordinator();
        var effectiveFactory = workflowRunnerFactory ?? CreateRunnerFactory(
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
            effectiveFactory,
            Options.Create(options ?? new ValidationOptions()),
            instrumentation);
    }
}
