using Azure.Storage.Blobs;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Admin;

/// <summary>
/// Anonymous liveness and readiness health probe for the Admin Function App verifying Core Blob Storage
/// connectivity and runtime Entra ID configuration posture without exposing secrets or hostnames.
/// Route: GET /manage/health
/// </summary>
[AllowAnonymous]
public sealed class GetHealthEndpoint(
    BlobServiceClient blobServiceClient,
    IOptions<AdminAuthOptions> authOptions,
    IRuntimeOptionsValidator<AdminAuthOptions>? authValidator = null,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "AdminHealth";

    public sealed record HealthCheckResponse(
        string Status,
        string Service,
        string Version,
        DateTimeOffset TimestampUtc,
        IReadOnlyDictionary<string, string> Checks);

    [Function(EndpointName)]
    public async Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, nameof(HttpMethods.Get), Route = AppRoutes.AdminUi.Templates.Health)]
        HttpRequest http,
        CancellationToken cancellationToken = default)
    {
        var checks = new Dictionary<string, string>(StringComparer.Ordinal);
        var isHealthy = true;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            await blobServiceClient.GetPropertiesAsync(timeoutCts.Token);
            checks["blobStorage"] = "healthy";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            checks["blobStorage"] = "unhealthy";
            isHealthy = false;
        }

        if (authValidator is not null && !authValidator.TryValidate(authOptions.Value, out _))
        {
            checks["authConfiguration"] = "unhealthy";
            isHealthy = false;
        }
        else
        {
            checks["authConfiguration"] = "healthy";
        }

        if (http.HttpContext is not null)
        {
            http.HttpContext.Response.Headers.CacheControl = "no-store";
        }

        var payload = new HealthCheckResponse(
            Status: isHealthy ? "healthy" : "unhealthy",
            Service: "estate-data-collection-admin",
            Version: AppVersionProvider.Version,
            TimestampUtc: DateTimeOffset.UtcNow,
            Checks: checks);

        return new ObjectResult(payload)
        {
            StatusCode = isHealthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable
        };
    }
}
