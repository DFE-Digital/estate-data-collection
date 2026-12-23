using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Security.Guards;

/// <summary>
/// High-priority guard enforcing <c>Files:Download:Enabled</c> before storage lookups on
/// file content download requests.
/// </summary>
public sealed class FileDownloadEnabledGuard(
    IOptions<FileManagementOptions> fileOptions
) : ISecurityGuard
{
    public int Priority => 5;

    public bool CanEvaluate(SecurityGuardContext guardContext) =>
        guardContext.Request is DownloadSubmissionFileContentRequest;

    public Task<Result> EvaluateAsync(
        SecurityGuardContext guardContext,
        CancellationToken cancellationToken = default)
    {
        if (!fileOptions.Value.Download.Enabled)
        {
            return Task.FromResult<Result>(Error.Forbidden(ErrorCodes.FileDownloadDisabled));
        }

        return Task.FromResult(Result.Success());
    }
}
