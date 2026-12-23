using EstateDataCollection.Application.Models.Files;

namespace EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;

public sealed record DeleteSubmissionFileResult(
    SubmissionFilePublicDto File,
    bool BinaryDeleted);
