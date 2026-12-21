using System.Diagnostics;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Models.Results;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain.Organisations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Middleware;

/// <summary>
/// Resolves <see cref="IActorContext"/> on every Public API HTTP invocation from DfE Find and Use an API
/// (FaUAPI) OAuth 2.0 Bearer principals and/or subscription keys / forwarded APIM metadata headers,
/// enriches logs and OpenTelemetry traces, enforces runtime auth configuration validity (failing closed with HTTP 503),
/// and enforces actor presence on endpoints not marked <c>[AllowAnonymous]</c> when <see cref="PublicAuthOptions.Mode"/>
/// is not <see cref="PublicAuthMode.Disabled"/>.
/// </summary>
public sealed class ActorContextMiddleware(
    IOptions<PublicAuthOptions> options,
    ILogger<ActorContextMiddleware> logger,
    IFunctionAuthMetadataResolver? metadataResolver = null,
    IHostEnvironment? hostEnvironment = null,
    IRuntimeOptionsValidator<PublicAuthOptions>? optionsValidator = null
) : IFunctionsWorkerMiddleware
{
    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext is null)
        {
            await next(context);
            return;
        }

        var actorContext = context.InstanceServices.GetService<ActorContext>();
        var envelopeResolver = context.InstanceServices.GetService<IActorEnvelopeResolver>();
        var metadata = metadataResolver?.Resolve(context);
        await InvokeHttpAsync(httpContext, () => next(context), actorContext, metadata, envelopeResolver);
    }

    public async Task InvokeHttpAsync(
        HttpContext httpContext,
        Func<Task> next,
        ActorContext? actorContext = null,
        EndpointAuthMetadata? metadata = null,
        IActorEnvelopeResolver? envelopeResolver = null)
    {
        var authOptions = options.Value;
        var resolvedTarget = actorContext ?? httpContext.RequestServices?.GetService<ActorContext>();
        var actor = FaUApiActorResolver.Resolve(httpContext, authOptions, resolvedTarget, hostEnvironment);

        var isAnonymousEndpoint = (metadata ?? EndpointAuthMetadata.DefaultProtected).AllowAnonymous;
        if (!isAnonymousEndpoint &&
            optionsValidator is not null &&
            !optionsValidator.TryValidate(authOptions, out var configFailures))
        {
            logger.LogError(
                "Blocked Public API request to {Method} {Path} because Public authentication configuration is invalid: {Failures}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                string.Join("; ", configFailures));

            var configProblem = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Auth.ConfigurationError",
                Detail = "Public API authentication is not properly configured for this environment.",
                Instance = httpContext.Request.Path
            };

            httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await httpContext.Response.WriteAsJsonAsync(
                ApiResponse<object>.Failure(configProblem),
                options: null,
                contentType: "application/problem+json",
                cancellationToken: httpContext.RequestAborted);
            return;
        }

        var isEnforced = authOptions.Mode != PublicAuthMode.Disabled && authOptions.RequireActorOnAuthenticatedRoutes;
        var authMechanic = actor.Metadata.GetValueOrDefault("authMechanic");

        if (actor.IsAuthenticated)
        {
            var effectiveEnvelopeResolver = envelopeResolver ?? httpContext.RequestServices?.GetService<IActorEnvelopeResolver>();
            if (effectiveEnvelopeResolver is not null)
            {
                var envelopeResult = await effectiveEnvelopeResolver.ResolveAsync(
                    actor,
                    authOptions.ActorOrganisationMap,
                    httpContext.RequestAborted);

                if (envelopeResult.IsFailure)
                {
                    logger.LogError(
                        "Failed to resolve ActorEnvelope for actor {ActorId} on {Method} {Path}: {Error}",
                        actor.ActorId,
                        httpContext.Request.Method,
                        httpContext.Request.Path,
                        envelopeResult.Error.Description);

                    if (!isAnonymousEndpoint)
                    {
                        var storeProblem = new ProblemDetails
                        {
                            Status = StatusCodes.Status503ServiceUnavailable,
                            Title = "Auth.OrganisationStoreUnavailable",
                            Detail = "Unable to verify organisation access posture at this time.",
                            Instance = httpContext.Request.Path
                        };

                        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        await httpContext.Response.WriteAsJsonAsync(
                            ApiResponse<object>.Failure(storeProblem),
                            options: null,
                            contentType: "application/problem+json",
                            cancellationToken: httpContext.RequestAborted);
                        return;
                    }
                }
                else
                {
                    actor.SetActorEnvelope(envelopeResult.Value);

                    if (!isAnonymousEndpoint && !envelopeResult.Value.IsActive)
                    {
                        var isRevoked = envelopeResult.Value.Status == OrganisationStatus.Revoked;
                        var title = isRevoked
                            ? ErrorCodes.OrganisationRevoked.GetName()
                            : ErrorCodes.OrganisationSuspended.GetName();
                        var detail = isRevoked
                            ? ErrorMessages.OrganisationRevoked
                            : ErrorMessages.OrganisationSuspended;

                        logger.LogWarning(
                            "Blocked Public API request to {Method} {Path} for {Status} organisation {OrgKey} (actor={ActorId}).",
                            httpContext.Request.Method,
                            httpContext.Request.Path,
                            envelopeResult.Value.Status,
                            envelopeResult.Value.OrgKey,
                            actor.ActorId);

                        var orgProblem = new ProblemDetails
                        {
                            Status = StatusCodes.Status403Forbidden,
                            Title = title,
                            Detail = detail,
                            Instance = httpContext.Request.Path
                        };

                        httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await httpContext.Response.WriteAsJsonAsync(
                            ApiResponse<object>.Failure(orgProblem),
                            options: null,
                            contentType: "application/problem+json",
                            cancellationToken: httpContext.RequestAborted);
                        return;
                    }
                }
            }

            var activity = Activity.Current;
            if (activity is not null)
            {
                activity.SetTag("actor.id", actor.ActorId);
                activity.SetTag("actor.auth_type", actor.AuthenticationType);
                if (!string.IsNullOrWhiteSpace(authMechanic))
                {
                    activity.SetTag("actor.auth_mechanic", authMechanic);
                }

                if (!string.IsNullOrWhiteSpace(actor.SubscriptionId))
                {
                    activity.SetTag("actor.subscription_id", actor.SubscriptionId);
                }

                if (actor.ActorEnvelope is { } env)
                {
                    activity.SetTag("actor.org_key", env.OrgKey);
                    activity.SetTag("actor.org_status", env.Status.ToString());
                    activity.SetTag("actor.org_resolution_source", env.ResolutionSource);
                }
            }
        }
        else if (!isAnonymousEndpoint && isEnforced)
        {
            logger.LogWarning(
                "Rejected unauthenticated Public API request to {Method} {Path} under mode {AuthMode}; missing FaUAPI actor credentials.",
                httpContext.Request.Method,
                httpContext.Request.Path,
                authOptions.Mode);

            var detail = authOptions.Mode switch
            {
                PublicAuthMode.OAuth2 =>
                    "A valid OAuth 2.0 Bearer token is required.",
                PublicAuthMode.OAuth2AndSubscriptionKey =>
                    $"Both a valid OAuth 2.0 Bearer token and DfE FaUAPI subscription credentials ({authOptions.SubscriptionKeyHeader}) are required.",
                PublicAuthMode.GatewaySubscriptionKey =>
                    $"A valid DfE FaUAPI subscription key ({authOptions.SubscriptionKeyHeader}) is required.",
                _ =>
                    $"A valid DfE FaUAPI subscription key ({authOptions.SubscriptionKeyHeader}) or OAuth 2.0 Bearer token is required."
            };

            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Auth.Unauthorised",
                Detail = detail,
                Instance = httpContext.Request.Path
            };

            httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await httpContext.Response.WriteAsJsonAsync(
                ApiResponse<object>.Failure(problem),
                options: null,
                contentType: "application/problem+json",
                cancellationToken: httpContext.RequestAborted);
            return;
        }

        using var scope = actor.IsAuthenticated
            ? logger.BeginScope(new Dictionary<string, object?>
            {
                ["ActorId"] = actor.ActorId,
                ["ActorName"] = actor.ActorName,
                ["ActorAuthType"] = actor.AuthenticationType,
                ["ActorAuthMechanic"] = authMechanic,
                ["FaUApiSubscriptionId"] = actor.SubscriptionId,
                ["OrganisationKey"] = actor.OrganisationKey,
                ["OrganisationName"] = actor.ActorEnvelope?.DisplayName
            })
            : null;

        await next();
    }
}
