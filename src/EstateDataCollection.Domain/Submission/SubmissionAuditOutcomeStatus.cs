using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Submission;

[JsonConverter(typeof(FallbackStringEnumJsonConverter<SubmissionAuditOutcomeStatus>))]
public enum SubmissionAuditOutcomeStatus
{
    Unknown = 0,
    Succeeded = 1,
    SavedWithPendingErrors = 2,
    Finalised = 3,
    DraftAwaitingPayload = 4,
    ReadyToFinalise = 5,
    DraftPendingErrors = 6,
    Rejected = 7,
    Failed = 8,
    AwaitingExternal = 9
}
