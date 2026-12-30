using System.Text.Json.Serialization;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Infrastructure.Serialization;

/// <summary>
/// Source-generated <see cref="System.Text.Json.Serialization.JsonSerializerContext"/> for indented default-policy
/// persistence documents (<see cref="IdentifierIndexDocument"/>).
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(IdentifierIndexDocument))]
internal sealed partial class IndentedPersistenceJsonSerializerContext : JsonSerializerContext;

/// <summary>
/// Source-generated <see cref="System.Text.Json.Serialization.JsonSerializerContext"/> for camelCase persistence records
/// (<see cref="SubmissionAuditEntry"/>, <see cref="SubmissionFileManifest"/>, <see cref="WorkflowSuspensionBookmark"/>)
/// reducing cold-start reflection and serialization overhead.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(SubmissionAuditEntry))]
[JsonSerializable(typeof(SubmissionFileManifest))]
[JsonSerializable(typeof(WorkflowSuspensionBookmark))]
internal sealed partial class CamelCasePersistenceJsonSerializerContext : JsonSerializerContext;
