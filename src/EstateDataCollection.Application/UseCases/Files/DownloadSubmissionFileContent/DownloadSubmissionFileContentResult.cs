using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;

namespace EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;

public sealed record DownloadSubmissionFileContentResult(
    SubmissionFileContentStream ContentStream);
