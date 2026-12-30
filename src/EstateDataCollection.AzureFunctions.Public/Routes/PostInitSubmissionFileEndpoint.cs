using AzureFunctions.Extensions.Swashbuckle.Attribute;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.InitFileUpload;
using EstateDataCollection.AzureFunctions.Public.OpenApi;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Extensions;
using EstateDataCollection.Common.Web.Models.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Public.Routes;

/// <summary>
/// Initiates a direct-to-Landing binary file upload for a draft submission.
/// Runs <c>file-upload-preflight</c>, creates a permanent file envelope, persists an async suspension bookmark,
/// and returns a short-lived User Delegation SAS upload URL (<c>202 Accepted</c>).
/// Route: POST /api/submissions/{submissionId:guid}/files
/// </summary>
[OpenApiOrder(81)]
[OpenApiWiki("Submission-Files#initiate-file-upload", "Initiating a direct-to-storage file attachment upload")]
public sealed class PostInitSubmissionFileEndpoint(
    IUseCase<InitFileUploadResult, InitFileUploadRequest> initFileUploadUseCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "InitSubmissionFileUpload";

    /// <summary>
    /// Initiate a direct binary file upload for a draft submission.
    /// </summary>
    /// <remarks>
    /// Validates the file name, MIME type, size, schema file policy, and submission quotas, creates a permanent
    /// file envelope with a new (or caller-supplied RFC 9562 UUIDv7 `clientFileId`) `fileId`, and returns a
    /// short-lived `PUT` SAS URL targeting Landing Storage.
    /// Poll the returned `Location` URL until `status` transitions to `Ready`.
    /// </remarks>
    /// <param name="http">Incoming HTTP request containing file metadata (`fileName`, `contentType`, `sizeBytes`, and optional `category`, `clientMetadata`, `correlationId`, and `clientFileId`).</param>
    /// <param name="submissionId">Submission session GUID returned by Create Submission.</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="202">Upload initialised; upload binary directly to `uploadUrl` using `requiredHeaders` and poll `Location`.</response>
    /// <response code="400">Request body was empty or not valid JSON.</response>
    /// <response code="403">Submission has already been finalised or uploads are globally disabled.</response>
    /// <response code="404">No submission session exists with `{submissionId}`.</response>
    /// <response code="422">File policy, type, size, category, or quota check failed.</response>
    /// <response code="503">Landing file storage is not configured or unavailable.</response>
    [Function(EndpointName)]
    [ProducesResponseType(typeof(ApiResponse<InitFileUploadResult>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Post),
            Route = AppRoutes.PublicApi.Templates.SubmissionFiles)]
        [RequestBodyType(typeof(InitFileUploadBodyDto), "Declared file name, MIME content type, byte length, and optional category, metadata, correlationId, or UUIDv7 clientFileId.")]
        HttpRequest http,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        return ExecuteWithHeadersAsync(
            EndpointName,
            http,
            initFileUploadUseCase,
            () => BindAsync(http, submissionId, cancellationToken),
            static value => Result<InitFileUploadResult>.Success(value),
            StatusCodes.Status202Accepted,
            applyHeaders: static (response, result) =>
            {
                response.Headers.Location = result.StatusUrl;
                response.Headers.RetryAfter = result.RetryAfterSeconds.ToString();
                response.Headers["Cache-Control"] = "no-store";
                if (!string.IsNullOrWhiteSpace(result.ETag))
                {
                    response.Headers.ETag = result.ETag;
                }
            },
            context: submissionId.ToString(),
            cancellationToken: cancellationToken);
    }

    private static async Task<Result<InitFileUploadRequest>> BindAsync(
        HttpRequest http,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        var rawBody = await http.ReadRequestBodyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return Error.Failure(ErrorCodes.PayloadEmpty);
        }

        var dtoResult = DeserialiseJson<InitFileUploadBodyDto>(rawBody, ErrorMessages.InvalidInitFileUploadRequestBody);
        if (dtoResult.IsFailure)
        {
            return dtoResult.Error;
        }

        var body = dtoResult.Value;
        var rawIdempotencyKey = http.Headers.TryGetValue("Idempotency-Key", out var idemValues)
            ? idemValues.ToString().Trim()
            : null;
        var idempotencyKey = string.IsNullOrWhiteSpace(rawIdempotencyKey) || rawIdempotencyKey.Length > 128
            ? null
            : rawIdempotencyKey;

        return new InitFileUploadRequest(
            SubmissionId: submissionId,
            FileName: body.FileName,
            ContentType: body.ContentType,
            SizeBytes: body.SizeBytes,
            Category: body.Category,
            ClientMetadata: body.ClientMetadata,
            CorrelationId: body.CorrelationId,
            ClientFileId: body.ClientFileId,
            IdempotencyKey: idempotencyKey);
    }
}
