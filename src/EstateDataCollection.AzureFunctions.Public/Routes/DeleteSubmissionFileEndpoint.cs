using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;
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
/// Soft-deletes or dismisses a file attachment on a Draft submission, removing any ephemeral landing or
/// Core draft binary while preserving the permanent envelope, audit history, and security records.
/// Route: DELETE /api/submissions/{submissionId:guid}/files/{fileId:guid}
/// </summary>
[OpenApiOrder(84)]
[OpenApiWiki("Submission-Files#delete-submission-file", "Removing or dismissing a draft file attachment")]
public sealed class DeleteSubmissionFileEndpoint(
    IUseCase<DeleteSubmissionFileResult, DeleteSubmissionFileRequest> deleteSubmissionFileUseCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "DeleteSubmissionFile";

    /// <summary>
    /// Delete or dismiss a file attachment on a draft submission.
    /// </summary>
    /// <remarks>
    /// Allowed only while the submission is in `Draft` state (returns `403 Submission.AlreadyFinalised` once finalised).
    /// Transitions the permanent envelope to `Deleted` under ETag optimistic concurrency and deletes any draft binary
    /// from Landing or Core draft storage. To replace a file, delete the old `fileId` and initiate a new upload.
    /// </remarks>
    /// <param name="http">Incoming HTTP request.</param>
    /// <param name="submissionId">Submission session GUID.</param>
    /// <param name="fileId">UUIDv7 file identifier to delete or dismiss.</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="200">File transitioned to `Deleted` wrapped in an `ApiResponse`.</response>
    /// <response code="403">Submission has already been finalised and cannot be modified.</response>
    /// <response code="404">Submission or file does not exist.</response>
    [Function(EndpointName)]
    [ProducesResponseType(typeof(ApiResponse<DeleteSubmissionFileResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Delete),
            Route = AppRoutes.PublicApi.Templates.SubmissionFileDetail)]
        HttpRequest http,
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken)
    {
        return ExecuteWithHeadersAsync(
            EndpointName,
            http,
            deleteSubmissionFileUseCase,
            () => Task.FromResult(Result<DeleteSubmissionFileRequest>.Success(
                new DeleteSubmissionFileRequest(submissionId, fileId))),
            static value => Result<DeleteSubmissionFileResult>.Success(value),
            StatusCodes.Status200OK,
            applyHeaders: static (response, _) =>
            {
                response.Headers["Cache-Control"] = "no-store";
            },
            context: $"{submissionId}/{fileId}",
            cancellationToken: cancellationToken);
    }
}
