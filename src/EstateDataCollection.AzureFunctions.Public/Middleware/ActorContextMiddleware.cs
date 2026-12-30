using System.Diagnostics;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security;
using EstateDataCollection.Application.Security.Requirements;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.AzureFunctions.Public.Security.Identity;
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
/// Resolves <see cref="IActorContext"/> on every Public API HTTP invocation via registered
/// <see cref="IActorIdentityProvider"/> instances, attaches the canonical <see cref="ActorEnvelope"/>
/// and governing <see cref="IActorPolicy"/>, enforces baseline <see cref="IActorPolicy.CanAccessAsync"/>
/// and endpoint <c>[RequireActorTypes]</c> / <c>[RequireActorPolicies]</c> attributes, enriches logs and
/// OpenTelemetry traces, and fails closed on invalid auth configuration or missing credentials.
/// </summary>
public sealed class ActorContextMiddleware(
    IOptions<PublicAuthOptions> options,
    ILogger<ActorContextMiddleware> logger,
    IFunctionAuthMetadataResolver? metadataResolver = null,
    IHostEnvironment? hostEnvironment = null,
    IRuntimeOptionsValidator<PublicAuthOptions>? optionsValidator = null,
    IActorIdentityResolver? identityResolver = null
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
        var policyResolver = context.InstanceServices.GetService<IActorPolicyResolver>();
        var resolvedIdentityResolver = identityResolver ?? context.InstanceServices.GetService<IActorIdentityResolver>();
        var metadata = metadataResolver?.Resolve(context);
        await InvokeHttpAsync(
            httpContext,
            () => next(context),
            actorContext,
            metadata,
            envelopeResolver,
            policyResolver,
            resolvedIdentityResolver);
    }

    public async Task InvokeHttpAsync(
        HttpContext httpContext,
        Func<Task> next,
        ActorContext? actorContext = null,
        EndpointAuthMetadata? metadata = null,
        IActorEnvelopeResolver? envelopeResolver = null,
        IActorPolicyResolver? policyResolver = null,
        IActorIdentityResolver? identityResolverOverride = null)
    {
        var authOptions = options.Value;
        var resolvedTarget = actorContext ?? httpContext.RequestServices?.GetService<ActorContext>();
        var effectiveIdentityResolver = identityResolverOverride
                                        ?? identityResolver
                                        ?? httpContext.RequestServices?.GetService<IActorIdentityResolver>();

        var actor = effectiveIdentityResolver is not null
            ? effectiveIdentityResolver.Resolve(httpContext, authOptions, resolvedTarget, hostEnvironment)
            : FaUApiActorResolver.Resolve(httpContext, authOptions, resolvedTarget, hostEnvironment);

        var effectiveMetadata = metadata ?? EndpointAuthMetadata.DefaultProtected;
        var isAnonymousEndpoint = effectiveMetadata.AllowAnonymous;

        if (!isAnonymousEndpoint &&
            optionsValidator is not null &&
            !optionsValidator.TryValidate(authOptions, out var configFailures))
        {
            logger.LogError(
                "Blocked Public API request to {Method} {Path} because Public authentication configuration is invalid: {Failures}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                string.Join("; ", configFailures));

            await WriteProblemAsync(
                httpContext,
                StatusCodes.Status503ServiceUnavailable,
                "Auth.ConfigurationError",
                "Public API authentication is not properly configured for this environment.");
            return;
        }

        var isEnforced = authOptions.Mode != PublicAuthMode.Disabled && authOptions.RequireActorOnAuthenticatedRoutes;
        var authMechanic = actor.Metadata.GetValueOrDefault("authMechanic");

        // Security: on [AllowAnonymous] routes (e.g. GET /api/about), skip OrganisationEnvelope store lookup
        // unless the caller presented a cryptographically verified OAuth2 Bearer JWT. This prevents unauthenticated
        // internet callers forging X-FaUAPI-Organisation-Id/Subscription-Id from enumerating registered organisations
        // or triggering BlobOrganisationEnvelopeStore container scans.
        var shouldResolveEnvelope = !isAnonymousEndpoint ||
                                    string.Equals(authMechanic, "OAuth2", StringComparison.OrdinalIgnoreCase);

        if (actor.IsAuthenticated && shouldResolveEnvelope)
        {
            var effectiveEnvelopeResolver = envelopeResolver ?? httpContext.RequestServices?.GetService<IActorEnvelopeResolver>();
            if (effectiveEnvelopeResolver is not null)
            {
                var envelopeResult = await effectiveEnvelopeResolver.ResolveAsync(
                    actor,
                    authOptions.ActorOrganisationMap,
                    authOptions.ActorTypeMap,
                    authOptions.DefaultActorType,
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
                        await WriteProblemAsync(
                            httpContext,
                            StatusCodes.Status503ServiceUnavailable,
                            "Auth.OrganisationStoreUnavailable",
                            "Unable to verify organisation access posture at this time.");
                        return;
                    }
                }
                else
                {
                    actor.SetActorEnvelope(envelopeResult.Value);
                }
            }

            var effectivePolicyResolver = policyResolver ?? httpContext.RequestServices?.GetService<IActorPolicyResolver>();
            if (effectivePolicyResolver is not null)
            {
                var policy = effectivePolicyResolver.Resolve(actor);
                actor.SetActorPolicy(policy);

                if (!isAnonymousEndpoint)
                {
                    var accessResult = await policy.CanAccessAsync(actor, httpContext.RequestAborted);
                    if (accessResult.IsFailure)
                    {
                        logger.LogWarning(
                            "Blocked Public API request to {Method} {Path} by policy {PolicyName} ({ErrorCode}) for org {OrgKey} (actor={ActorId}).",
                            httpContext.Request.Method,
                            httpContext.Request.Path,
                            policy.PolicyName,
                            accessResult.Error.Code,
                            actor.OrganisationKey,
                            actor.ActorId);

                        await WriteErrorProblemAsync(httpContext, accessResult.Error);
                        return;
                    }

                    var endpointRequirement = BuildEndpointPolicyRequirement(effectiveMetadata);
                    if (endpointRequirement.HasConstraints)
                    {
                        var requirementResult = endpointRequirement.Evaluate(policy);
                        if (requirementResult.IsFailure)
                        {
                            logger.LogWarning(
                                "Blocked Public API request to {Method} {Path}: actor policy {PolicyName} ({ActorType}) does not satisfy endpoint actor requirements.",
                                httpContext.Request.Method,
                                httpContext.Request.Path,
                                policy.PolicyName,
                                policy.ActorType);

                            await WriteErrorProblemAsync(httpContext, requirementResult.Error);
                            return;
                        }
                    }
                }
            }
            else if (!isAnonymousEndpoint && actor.ActorEnvelope is { IsActive: false } inactiveEnvelope)
            {
                var isRevoked = inactiveEnvelope.Status == OrganisationStatus.Revoked;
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
                    inactiveEnvelope.Status,
                    inactiveEnvelope.OrgKey,
                    actor.ActorId);

                await WriteProblemAsync(httpContext, StatusCodes.Status403Forbidden, title, detail);
                return;
            }

            var activity = Activity.Current;
            if (activity is not null)
            {
                activity.SetTag("actor.id", actor.ActorId);
                activity.SetTag("actor.auth_type", actor.AuthenticationType);
                if (!string.IsNullOrWhiteSpace(actor.AuthProvider))
                {
                    activity.SetTag("actor.auth_provider", actor.AuthProvider);
                }

                if (!string.IsNullOrWhiteSpace(authMechanic))
                {
                    activity.SetTag("actor.auth_mechanic", authMechanic);
                }

                if (!string.IsNullOrWhiteSpace(actor.SubscriptionId))
                {
                    activity.SetTag("actor.subscription_id", actor.SubscriptionId);
                }

                if (actor.ActorType != ActorType.Unknown)
                {
                    activity.SetTag("actor.type", actor.ActorType.ToString());
                }

                if (actor.ActorPolicy is { } resolvedPolicy)
                {
                    activity.SetTag("actor.policy", resolvedPolicy.PolicyName);
                }

                if (actor.ActorEnvelope is { } env)
                {
                    activity.SetTag("actor.org_key", env.OrgKey);
                    activity.SetTag("actor.org_status", env.Status.ToString());
                    activity.SetTag("actor.org_resolution_source", env.ResolutionSource);
                }
            }
        }
        else if (!isAnonymousEndpoint && (isEnforced || HasEndpointActorRequirements(effectiveMetadata)))
        {
            logger.LogWarning(
                "Rejected unauthenticated Public API request to {Method} {Path} under mode {AuthMode}; missing actor credentials.",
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

            await WriteProblemAsync(httpContext, StatusCodes.Status401Unauthorized, "Auth.Unauthorised", detail);
            return;
        }

        using var scope = actor.IsAuthenticated
            ? logger.BeginScope(new Dictionary<string, object?>
            {
                ["ActorId"] = actor.ActorId,
                ["ActorName"] = actor.ActorName,
                ["ActorAuthType"] = actor.AuthenticationType,
                ["ActorAuthProvider"] = actor.AuthProvider,
                ["ActorAuthMechanic"] = authMechanic,
                ["ActorType"] = actor.ActorType != ActorType.Unknown ? actor.ActorType.ToString() : null,
                ["ActorPolicy"] = actor.ActorPolicy?.PolicyName,
                ["FaUApiSubscriptionId"] = actor.SubscriptionId,
                ["OrganisationKey"] = actor.OrganisationKey,
                ["OrganisationName"] = actor.ActorEnvelope?.DisplayName
            })
            : null;

        await next();
    }

    private static bool HasEndpointActorRequirements(EndpointAuthMetadata metadata) =>
        metadata.EffectiveActorTypeRequirements.Count > 0 ||
        metadata.EffectiveActorPolicyRequirements.Count > 0;

    private static ActorPolicyRequirement BuildEndpointPolicyRequirement(EndpointAuthMetadata metadata)
    {
        if (!HasEndpointActorRequirements(metadata))
        {
            return ActorPolicyRequirement.Empty;
        }

        return new ActorPolicyRequirement(
            policyTypeRequirements: metadata.EffectiveActorPolicyRequirements,
            actorTypeRequirements: metadata.EffectiveActorTypeRequirements);
    }

    private static Task WriteErrorProblemAsync(HttpContext httpContext, Error error)
    {
        var status = error.Type == ErrorType.Unauthorized
            ? StatusCodes.Status401Unauthorized
            : StatusCodes.Status403Forbidden;

        return WriteProblemAsync(
            httpContext,
            status,
            error.Code,
            error.Description ?? error.Code);
    }

    private static async Task WriteProblemAsync(
        HttpContext httpContext,
        int statusCode,
        string title,
        string detail)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path
        };

        httpContext.Response.StatusCode = statusCode;
        await httpContext.Response.WriteAsJsonAsync(
            ApiResponse<object>.Failure(problem),
            options: null,
            contentType: "application/problem+json",
            cancellationToken: httpContext.RequestAborted);
    }
}
