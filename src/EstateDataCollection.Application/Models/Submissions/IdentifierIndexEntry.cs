using System.Text.Json.Serialization;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Models.Submissions;

public sealed record IdentifierIndexEntry(
    Guid SubmissionId,
    string SchemaName,
    int SchemaVersion,
    [property: JsonConverter(typeof(JsonStringEnumConverter<SubmissionLifecycleState>))]
    SubmissionLifecycleState Status,
    DateTimeOffset UpdatedAtUtc,
    string? PayloadPath = null,
    string? ProcessedBundlePrefix = null,
    string? OwnerOrgKey = null);