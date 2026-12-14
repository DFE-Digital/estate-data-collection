using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.UseCases.Submissions.Audit;

/// <summary>
/// Submission-specific <see cref="IExecutionAuditSink"/> that persists immutable audit entries
/// via <see cref="ISubmissionAuditStore"/> when an <see cref="ExecutionScope"/> has submission
/// auditing enabled and a non-empty <see cref="ExecutionScope.SubmissionId"/>.
/// </summary>
public sealed class SubmissionExecutionAuditSink(
    ISubmissionAuditStore auditStore
) : IExecutionAuditSink
{
    public bool CanHandle(ExecutionScope scope) =>
        scope.IsAuditEnabled && scope.SubmissionId != Guid.Empty;

    public Task RecordSuccessAsync(ExecutionScope scope, CancellationToken cancellationToken = default)
    {
        return scope.RecordAuditAsync(
            scope.SchemaName,
            scope.SchemaVersion,
            scope.OutcomeStatus ?? SubmissionAuditOutcomeStatus.Succeeded,
            scope.HttpStatus ?? 200,
            message: scope.Message,
            validationErrors: scope.ValidationErrors,
            identifier: scope.Identifier,
            details: scope.Details,
            cancellationToken: cancellationToken,
            auditStoreOverride: auditStore);
    }

    public Task RecordFailureAsync(ExecutionScope scope, Error error, CancellationToken cancellationToken = default)
    {
        var failureValidationErrors = scope.ValidationErrors
            ?? (error.ValidationErrors is { Count: > 0 } ? error.ValidationErrors : null);

        return scope.RecordErrorAuditAsync(
            scope.SchemaName,
            scope.SchemaVersion,
            error,
            outcomeStatus: scope.FailureOutcomeStatus,
            message: scope.Message,
            validationErrors: failureValidationErrors,
            identifier: scope.Identifier,
            details: scope.Details,
            cancellationToken: cancellationToken,
            auditStoreOverride: auditStore);
    }
}
