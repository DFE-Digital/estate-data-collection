using System.Text.Json.Serialization;
using EstateDataCollection.Application.Models.Files;

namespace EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;

public sealed record GetSubmissionFileResult(
    SubmissionFilePublicDto File,
    [property: JsonIgnore] string ETag,
    [property: JsonIgnore] bool IsNotModified = false,
    [property: JsonIgnore] int? RetryAfterSeconds = null);
