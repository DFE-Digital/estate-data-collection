using System.Text.Json.Serialization;
using EstateDataCollection.Application.Models.Files;

namespace EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;

public sealed record ListSubmissionFilesResult(
    Guid SubmissionId,
    IReadOnlyList<SubmissionFilePublicDto> Files,
    SubmissionFilesSummaryDto Summary,
    [property: JsonIgnore] string ETag,
    [property: JsonIgnore] bool IsNotModified = false);
