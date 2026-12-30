using EstateDataCollection.Application.Models.Submissions;

namespace EstateDataCollection.Application.UseCases.Workflow.ProcessWorkflowOutbox;

public static class WorkflowOutboxEventTypes
{
    public const string SubmissionFinalised = "SubmissionFinalisedEvent";
    public const string FilePromoted = "FilePromotedEvent";
    public const string IdentifierIndexUpsert = "IdentifierIndexUpsert";
}

public sealed record IdentifierIndexUpsertOutboxPayload(
    string IdentifierType,
    string IdentifierValue,
    IdentifierIndexEntry Entry);

public sealed record ProcessWorkflowOutboxRequest(int MaxItems = 100);

public sealed record ProcessWorkflowOutboxResult(
    DateTimeOffset ProcessedAtUtc,
    int EntriesInspected,
    int EntriesDispatched,
    int EntriesRetried,
    int EntriesDeadLettered);
