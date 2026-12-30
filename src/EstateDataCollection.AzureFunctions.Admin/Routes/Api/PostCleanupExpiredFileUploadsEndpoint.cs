using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.CleanupExpiredFileUploads;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Api;

/// <summary>
/// Admin Automation endpoint that sweeps expired <c>file-upload-preflight</c> suspension bookmarks
/// and transitions abandoned <c>AwaitingUpload</c> file envelopes to <c>Expired</c> in Core Storage
/// (respecting ADR 0023 strict Landing Storage isolation).
/// Route: POST /api/files/cleanup-expired
/// </summary>
[RequireRoles(AdminRoleKeys.Automation)]
public sealed class PostCleanupExpiredFileUploadsEndpoint(
    IUseCase<CleanupExpiredFileUploadsResult, CleanupExpiredFileUploadsRequest> useCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "CleanupExpiredFileUploads";

    [Function(EndpointName)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Post), Route = AppRoutes.AdminApi.Templates.CleanupExpiredFileUploads)]
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(
            EndpointName,
            useCase,
            () => BindAsync(http),
            StatusCodes.Status200OK,
            context: "files-cleanup-expired",
            cancellationToken: cancellationToken);
    }

    private static Task<Result<CleanupExpiredFileUploadsRequest>> BindAsync(HttpRequest http)
    {
        var dryRun = http.GetBoolFromQuery("dryRun", defaultValue: false);
        var maxItems = int.TryParse(http.Query["maxItems"].ToString(), out var parsed) && parsed > 0
            ? parsed
            : 250;

        return Task.FromResult(Result<CleanupExpiredFileUploadsRequest>.Success(
            new CleanupExpiredFileUploadsRequest(maxItems, dryRun)));
    }
}
