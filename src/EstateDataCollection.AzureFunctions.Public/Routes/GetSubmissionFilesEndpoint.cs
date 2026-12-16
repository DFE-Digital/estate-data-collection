using AzureFunctions.Extensions.Swashbuckle.Attribute;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;
using EstateDataCollection.AzureFunctions.Public.OpenApi;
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
/// Lists file attachments and summary status for a Draft or Finalised submission.
/// Supports conditional GET via weak <c>ETag</c> / <c>If-None-Match</c> (<c>304 Not Modified</c>).
/// Route: GET /api/submissions/{submissionId:guid}/files
/// </summary>
[OpenApiOrder(82)]
[OpenApiWiki("Submission-Files#list-submission-files", "Listing submission file attachments and polling status")]
public sealed class GetSubmissionFilesEndpoint(
    IUseCase<ListSubmissionFilesResult, ListSubmissionFilesRequest> listSubmissionFilesUseCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "ListSubmissionFiles";

    /// <summary>
    /// List file attachments for a submission session.
    /// </summary>
    /// <remarks>
    /// Returns safe, redacted file projections and aggregate counts (`summary`).
    /// For `Draft` submissions, reflects live envelope states including lazy `Expired` and `isScanStale` indicators;
    /// for `Finalised` submissions, reads the frozen `manifest.json`. Supply `If-None-Match` with the returned weak
    /// `ETag` to receive `304 Not Modified` when unchanged.
    /// </remarks>
    /// <param name="http">Incoming HTTP request.</param>
    /// <param name="submissionId">Submission session GUID.</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="200">Submission file list and summary wrapped in an `ApiResponse`.</response>
    /// <response code="304">File listing unchanged since the supplied `If-None-Match` ETag.</response>
    /// <response code="404">No submission session exists with `{submissionId}`.</response>
    [Function(EndpointName)]
    [QueryStringParameter("category", "Optional category filter matching declared file categories.", DataType = typeof(string))]
    [QueryStringParameter("includeDeleted", "Include soft-deleted file envelopes in the list (default: false).", DataType = typeof(bool))]
    [ProducesResponseType(typeof(ApiResponse<ListSubmissionFilesResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Get),
            Route = AppRoutes.PublicApi.Templates.SubmissionFiles)]
        HttpRequest http,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        var category = http.Query.TryGetValue("category", out var catVal) && !string.IsNullOrWhiteSpace(catVal)
            ? catVal.ToString().Trim()
            : null;
        var includeDeleted = http.GetBoolFromQuery("includeDeleted", defaultValue: false);
        var ifNoneMatch = GetIfNoneMatchHeader(http);

        return ExecuteWithHeadersAsync(
            EndpointName,
            http,
            listSubmissionFilesUseCase,
            () => Task.FromResult(Result<ListSubmissionFilesRequest>.Success(
                new ListSubmissionFilesRequest(submissionId, ifNoneMatch, category, includeDeleted))),
            static value => Result<ListSubmissionFilesResult>.Success(value),
            StatusCodes.Status200OK,
            applyHeaders: static (response, result) =>
            {
                response.Headers.ETag = result.ETag;
                response.Headers["Cache-Control"] = "private, no-cache";
            },
            isNotModified: static result => result.IsNotModified,
            context: submissionId.ToString(),
            cancellationToken: cancellationToken);
    }
}
