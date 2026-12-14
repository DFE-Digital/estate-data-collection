using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Models.Validation;

public sealed record PayloadValidationReport(
    IReadOnlyList<ValidationError> Errors,
    IReadOnlyList<SubmissionProcessExecution> ProcessesExecuted,
    PayloadIdentifierExtractor.ExtractionEvaluation? IdentifierEvaluation = null,
    IReadOnlyList<ValidationEngineTrace>? EngineTraces = null,
    IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>>? Issues = null,
    IReadOnlyList<ValidationError>? AllIssues = null,
    WorkflowErrorPolicy ErrorPolicy = WorkflowErrorPolicy.Hard)
{
    public IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>> EffectiveIssues => Issues ?? ValidationIssuesHelper.GroupBySeverity(AllIssues ?? Errors);

    public bool HasBlockingErrors => Errors.Count > 0;

    public bool ShouldReject => ErrorPolicy == WorkflowErrorPolicy.Hard && HasBlockingErrors;

    public bool IsSuccessful(RuleSeverity failOnMinimumSeverity = RuleSeverity.Error)
    {
        return !ValidationIssuesHelper.HasIssuesAtOrAbove(EffectiveIssues, failOnMinimumSeverity);
    }
}
