using System.Text.Json.Serialization;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.AzureFunctions.Public.OpenApi;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Models.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Public.Routes;

/// <summary>
/// Health and build metadata endpoint.
/// Route: GET /api/about
/// </summary>
[AllowAnonymous]
[OpenApiOrder(90)]
[OpenApiWiki("Public-API-Health", "Public API health check and version diagnostics guide")]
public sealed class GetVersionAboutEndpoint(
    FunctionEndpointInstrumentation? instrumentation = null,
    IActorContext? actorContext = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "VersionAbout";

    /// <summary>
    /// Diagnostic build and service health payload.
    /// </summary>
    /// <param name="Service">Logical service name.</param>
    /// <param name="Version">Semantic/CalVer assembly version.</param>
    /// <param name="InformativeVersion">Full informational version including build metadata.</param>
    /// <param name="Sha">Git commit SHA associated with this deployment.</param>
    /// <param name="Environment">Active Azure Functions hosting environment name.</param>
    /// <param name="ServerUtc">Current server UTC timestamp.</param>
    /// <param name="ActorId">Stable non-secret caller identifier when authenticated; omitted for anonymous callers.</param>
    /// <param name="ActorName">Friendly caller or consumer organisation name when authenticated and known.</param>
    /// <param name="AuthenticationType">Authentication scheme resolved for the request when authenticated.</param>
    /// <param name="AuthMechanic">Primary authentication mechanic (OAuth2 or SubscriptionKey) when authenticated.</param>
    /// <param name="SubscriptionId">FaUAPI / APIM subscription identifier when present.</param>
    /// <param name="SubscriptionName">FaUAPI / APIM subscription display name when present.</param>
    /// <param name="Roles">Application roles granted to the authenticated OAuth 2.0 principal when present.</param>
    /// <param name="Scopes">Delegated OAuth 2.0 scopes granted to the authenticated principal when present.</param>
    public sealed record VersionAboutPayload(
        string Service,
        string Version,
        string InformativeVersion,
        string Sha,
        string Environment,
        DateTimeOffset ServerUtc,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActorContextDto? Actor = null);

    /// <summary>
    /// Get service health and build version metadata.
    /// </summary>
    /// <remarks>
    /// Anonymous diagnostic probe returning the running application version, commit SHA, hosting environment, and server UTC time.
    /// Suitable for readiness checks without requiring a FaUAPI subscription key.
    /// When valid authentication credentials (OAuth 2.0 Bearer token and/or FaUAPI subscription credentials) are supplied,
    /// non-secret details about the verified caller are included on the response payload.
    /// </remarks>
    /// <param name="req">Incoming HTTP request.</param>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <response code="200">Service health and build metadata wrapped in an `ApiResponse`.</response>
    [Function(EndpointName)]
    [ProducesResponseType(typeof(ApiResponse<VersionAboutPayload>), StatusCodes.Status200OK)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = AppRoutes.PublicApi.Templates.About)]
        HttpRequest req,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync<VersionAboutPayload>(
            EndpointName,
            _ =>
            {
                var environment = Environment.GetEnvironmentVariable("AZURE_FUNCTIONS_ENVIRONMENT") ?? "UNDECLARED";
                var actor = actorContext?.ToDto();
                if (actor is not null && req.HttpContext is not null)
                {
                    req.HttpContext.Response.Headers.CacheControl = "no-store";
                }

                var payload = new VersionAboutPayload(
                    Service: nameof(EstateDataCollection),
                    Version: AppVersionProvider.Version,
                    InformativeVersion: AppVersionProvider.InformativeVersion,
                    Sha: AppVersionProvider.Sha,
                    Environment: environment,
                    ServerUtc: DateTimeOffset.UtcNow,
                    Actor: actor);
                return Task.FromResult(Result<VersionAboutPayload>.Success(payload));
            },
            StatusCodes.Status200OK,
            cancellationToken: cancellationToken);
    }
}
