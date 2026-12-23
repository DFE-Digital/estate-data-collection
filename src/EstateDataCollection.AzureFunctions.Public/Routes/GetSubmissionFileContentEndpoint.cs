using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;
using EstateDataCollection.AzureFunctions.Public.OpenApi;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Models.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Public.Routes;

/// <summary>
/// Config-gated (<c>Files:Download:Enabled</c>, default <c>false</c>) non-buffered binary download endpoint
/// streaming clean <c>Ready</c> file bytes from Core Storage with <c>Content-Disposition: attachment</c>
/// and <c>X-Content-Type-Options: nosniff</c>.
/// Route: GET /api/submissions/{submissionId:guid}/files/{fileId:guid}/content
/// </summary>
[OpenApiOrder(85)]
[OpenApiWiki("Submission-Files#download-submission-file-content", "Streaming clean file content when downloads are enabled")]
public sealed class GetSubmissionFileContentEndpoint(
    IUseCase<DownloadSubmissionFileContentResult, DownloadSubmissionFileContentRequest> downloadUseCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "DownloadSubmissionFileContent";

    /// <summary>
    /// Download verified clean binary content for a Ready file attachment.
    /// </summary>
    /// <remarks>
    /// Disabled by default (`403 File.DownloadDisabled` unless `Files:Download:Enabled = true`).
    /// Streams verified clean bytes directly from Core Storage with `Content-Disposition: attachment` and
    /// `X-Content-Type-Options: nosniff`.
    /// </remarks>
    /// <param name="http">Incoming HTTP request.</param>
    /// <param name="submissionId">Submission session GUID.</param>
    /// <param name="fileId">UUIDv7 file identifier.</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="200">Raw binary attachment stream.</response>
    /// <response code="403">File downloads are disabled or restricted to Draft submissions.</response>
    /// <response code="404">Submission or file does not exist.</response>
    /// <response code="409">File is not in `Ready` state.</response>
    [Function(EndpointName)]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Get),
            Route = AppRoutes.PublicApi.Templates.SubmissionFileContent)]
        HttpRequest http,
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken)
    {
        return ExecuteFileStreamAsync(
            EndpointName,
            http,
            downloadUseCase,
            () => Task.FromResult(Result<DownloadSubmissionFileContentRequest>.Success(
                new DownloadSubmissionFileContentRequest(submissionId, fileId))),
            static result => (
                result.ContentStream.Content,
                result.ContentStream.ContentType,
                result.ContentStream.FileName,
                result.ContentStream.ContentLength,
                result.ContentStream.ETag),
            context: $"{submissionId}/{fileId}",
            cancellationToken: cancellationToken);
    }
}
