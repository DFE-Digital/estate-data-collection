using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;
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
/// O(1) point-read status endpoint for a single submission file attachment.
/// Supports <c>ETag</c> / <c>If-None-Match</c> (<c>304 Not Modified</c>) and returns <c>Retry-After: 3</c>
/// while the file is in-flight (<c>AwaitingUpload</c>, <c>Scanning</c>, or <c>PostProcessing</c>).
/// Route: GET /api/submissions/{submissionId:guid}/files/{fileId:guid}
/// </summary>
[OpenApiOrder(83)]
[OpenApiWiki("Submission-Files#get-submission-file", "Polling individual file scan and triage status")]
public sealed class GetSubmissionFileEndpoint(
    IUseCase<GetSubmissionFileResult, GetSubmissionFileRequest> getSubmissionFileUseCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "GetSubmissionFile";

    /// <summary>
    /// Get current scan and validation status for a single file attachment.
    /// </summary>
    /// <remarks>
    /// Performs an O(1) point read of the file's permanent envelope and returns a safe, redacted status projection
    /// (excluding internal Defender malware names and storage paths). Includes `Retry-After` while in-flight and
    /// supports `If-None-Match` conditional polling.
    /// </remarks>
    /// <param name="http">Incoming HTTP request.</param>
    /// <param name="submissionId">Submission session GUID.</param>
    /// <param name="fileId">UUIDv7 file identifier returned by Initiate File Upload.</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="200">File attachment status wrapped in an `ApiResponse`.</response>
    /// <response code="304">File envelope unchanged since the supplied `If-None-Match` ETag.</response>
    /// <response code="404">Submission or file envelope does not exist.</response>
    [Function(EndpointName)]
    [ProducesResponseType(typeof(ApiResponse<GetSubmissionFileResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Get),
            Route = AppRoutes.PublicApi.Templates.SubmissionFileDetail)]
        HttpRequest http,
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken)
    {
        var ifNoneMatch = GetIfNoneMatchHeader(http);

        return ExecuteWithHeadersAsync(
            EndpointName,
            http,
            getSubmissionFileUseCase,
            () => Task.FromResult(Result<GetSubmissionFileRequest>.Success(
                new GetSubmissionFileRequest(submissionId, fileId, ifNoneMatch))),
            static value => Result<GetSubmissionFileResult>.Success(value),
            StatusCodes.Status200OK,
            applyHeaders: static (response, result) =>
            {
                response.Headers.ETag = result.ETag;
                response.Headers["Cache-Control"] = "private, no-cache";
                if (result.RetryAfterSeconds.HasValue)
                {
                    response.Headers.RetryAfter = result.RetryAfterSeconds.Value.ToString();
                }
            },
            isNotModified: static result => result.IsNotModified,
            context: $"{submissionId}/{fileId}",
            cancellationToken: cancellationToken);
    }
}
