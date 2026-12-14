using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Models.Validation;

public sealed record PayloadEvaluationResult(
    ResolvedSchema Schema,
    IReadOnlyList<ValidationError> ValidationErrors,
    PayloadIdentifierExtractor.ExtractionEvaluation IdentifierEvaluation,
    SubmissionAuditIdentifier? AuditIdentifier,
    IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>>? Issues = null,
    IReadOnlyList<ValidationError>? AllIssues = null,
    WorkflowErrorPolicy ErrorPolicy = WorkflowErrorPolicy.Hard)
{
    public IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>> EffectiveIssues => Issues ?? ValidationIssuesHelper.GroupBySeverity(AllIssues ?? ValidationErrors);

    public bool HasBlockingErrors => ValidationErrors.Count > 0;

    public bool ShouldReject => ErrorPolicy == WorkflowErrorPolicy.Hard && HasBlockingErrors;
}
