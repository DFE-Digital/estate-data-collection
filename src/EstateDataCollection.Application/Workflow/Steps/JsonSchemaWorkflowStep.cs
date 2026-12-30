using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

public sealed class JsonSchemaWorkflowStep(
    ISchemaValidator schemaValidator
) : WorkflowStepBase
{
    public const string Address = "json-schema";

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.GroupGoverned;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.JsonSchemaValidator;

    public override WorkflowEngineDescriptor EngineDescriptor =>
        schemaValidator.Descriptor ?? new WorkflowEngineDescriptor(
            Address,
            WorkflowMessages.JsonSchemaDisplayName,
            ValidationEngineKinds.StructuralSchema,
            WorkflowMessages.JsonSchemaDescription);

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var schemaResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () =>
            {
                if (schemaValidator is IJsonElementSchemaValidator elementValidator &&
                    context.TryGetItem<PayloadContextItem>(out var payloadItem) &&
                    payloadItem.TryGetOrParseDocument(out var doc, out _) &&
                    doc is not null)
                {
                    return elementValidator.ValidateAsync(doc.RootElement, context.Schema.Schema, cancellationToken);
                }

                return schemaValidator.ValidateAsync(context.RawPayloadJson, context.Schema.Schema, cancellationToken);
            },
            val =>
            {
                var count = val.Errors?.Count ?? 0;
                return new ProcessStepDetails(
                    Outcome: count == 0 ? SubmissionProcessOutcome.Succeeded : SubmissionProcessOutcome.ValidationErrorsFound,
                    ItemCount: count,
                    Summary: count == 0 ? WorkflowMessages.SchemaStructureValid : WorkflowMessages.SchemaErrorCount(count),
                    Errors: MapAuditIssues(val.Errors));
            },
            runtimeAddress: stepContext.RuntimeAddress);

        if (schemaResult.IsFailure)
        {
            return schemaResult.Error;
        }

        var schemaErrorCount = schemaResult.Value.Errors?.Count ?? 0;
        var summary = schemaErrorCount == 0
            ? WorkflowMessages.SchemaStructureValid
            : WorkflowMessages.SchemaErrorCount(schemaErrorCount);

        if (schemaResult.Value.Errors is { Count: > 0 } schemaErrors)
        {
            context.AllIssues.AddRange(schemaErrors.Select(e => string.IsNullOrWhiteSpace(e.EngineId)
                ? e with { EngineId = Address }
                : e));
        }

        return new WorkflowStepOutcome(
            Succeeded: schemaErrorCount == 0,
            Summary: summary,
            TraceOutcome: schemaErrorCount == 0
                ? SubmissionProcessOutcome.Succeeded
                : SubmissionProcessOutcome.ValidationErrorsFound,
            ItemsEvaluated: 1,
            ViolationCount: schemaErrorCount);
    }

    private static IReadOnlyList<SubmissionAuditValidationIssue>? MapAuditIssues(IReadOnlyList<ValidationError>? validationErrors)
    {
        return validationErrors is { Count: > 0 }
            ? validationErrors
                .Select(e => new SubmissionAuditValidationIssue(e.PropertyPath, e.Message, e.RuleId, e.Severity))
                .ToArray()
            : null;
    }
}
