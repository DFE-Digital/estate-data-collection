using System.Security.Claims;
using EstateDataCollection.Common.Web.Models.Results;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Web.Security.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace EstateDataCollection.Common.Web.Middleware;

/// <summary>
/// Shared OIDC/JWKS Bearer JWT validation middleware for Azure Functions isolated workers.
/// Validates signature (asymmetric algorithms only), <c>iss</c>, <c>aud</c>, lifetime, optional tenant ID (<c>tid</c>),
/// and delegated scopes (<c>scp</c>/<c>scope</c>) or app roles (<c>roles</c>/<c>role</c>),
/// populating <see cref="HttpContext.User"/> without logging or exposing raw tokens.
/// On <c>[AllowAnonymous]</c> endpoints, performs best-effort non-blocking Bearer validation when an
/// <c>Authorization</c> header is supplied so diagnostic routes (e.g. <c>/api/about</c>) can reflect
/// verified caller identity without ever rejecting anonymous or invalid requests.
/// </summary>
public sealed class JwtAuthMiddleware(
    IOidcConfigurationManagerProvider configurationManagerProvider,
    ILogger<JwtAuthMiddleware> logger,
    IJwtAuthPolicy? policy = null,
    IFunctionAuthMetadataResolver? metadataResolver = null
) : IFunctionsWorkerMiddleware
{
    private static readonly string[] AllowedAsymmetricAlgorithms =
    [
        SecurityAlgorithms.RsaSha256,
        SecurityAlgorithms.RsaSha384,
        SecurityAlgorithms.RsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256,
        SecurityAlgorithms.RsaSsaPssSha384,
        SecurityAlgorithms.RsaSsaPssSha512,
        SecurityAlgorithms.EcdsaSha256,
        SecurityAlgorithms.EcdsaSha384,
        SecurityAlgorithms.EcdsaSha512
    ];

    private static readonly string[] ScopeClaimTypes =
    [
        "scp",
        "scope",
        "http://schemas.microsoft.com/identity/claims/scope"
    ];

    private static readonly string[] RoleClaimTypes =
    [
        "roles",
        "role",
        ClaimTypes.Role,
        "http://schemas.microsoft.com/ws/2008/06/identity/claims/role"
    ];

    private static readonly string[] TenantIdClaimTypes =
    [
        "tid",
        "http://schemas.microsoft.com/identity/claims/tenantid"
    ];

    private readonly JsonWebTokenHandler _tokenHandler = new()
    {
        MapInboundClaims = false
    };

    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext is null)
        {
            await next(context);
            return;
        }

        var metadata = metadataResolver?.Resolve(context);
        await InvokeHttpAsync(httpContext, () => next(context), metadata);
    }

    public async Task InvokeHttpAsync(
        HttpContext httpContext,
        Func<Task> next,
        EndpointAuthMetadata? metadata = null)
    {
        var authMetadata = metadata ?? EndpointAuthMetadata.DefaultProtected;
        var isAnonymousEndpoint = authMetadata.AllowAnonymous;

        var hasAuthorizationHeader = TryReadAuthorizationHeader(httpContext.Request.Headers, out var rawAuthorization);
        if (isAnonymousEndpoint && !hasAuthorizationHeader)
        {
            await next();
            return;
        }

        var resolvedPolicy = policy ?? httpContext.RequestServices?.GetService<IJwtAuthPolicy>();
        if (resolvedPolicy is null)
        {
            await next();
            return;
        }

        var decision = resolvedPolicy.Evaluate(httpContext, authMetadata);
        if (decision.Mode == JwtRequirementMode.Disabled)
        {
            await next();
            return;
        }

        if (!hasAuthorizationHeader)
        {
            if (decision.Mode == JwtRequirementMode.Required)
            {
                logger.LogWarning(
                    "Rejected request to {Method} {Path}; missing required Bearer Authorization header.",
                    httpContext.Request.Method,
                    httpContext.Request.Path);

                await WriteAuthProblemAsync(
                    httpContext,
                    StatusCodes.Status401Unauthorized,
                    "Auth.Unauthorised",
                    "A valid OAuth 2.0 Bearer token is required.",
                    "Bearer");
                return;
            }

            await next();
            return;
        }

        if (!TryExtractBearerToken(rawAuthorization, out var token))
        {
            if (isAnonymousEndpoint)
            {
                logger.LogDebug(
                    "Ignored malformed Authorization header on anonymous endpoint {Method} {Path}.",
                    httpContext.Request.Method,
                    httpContext.Request.Path);

                await next();
                return;
            }

            logger.LogWarning(
                "Rejected request to {Method} {Path}; Authorization header is malformed or does not use the Bearer scheme.",
                httpContext.Request.Method,
                httpContext.Request.Path);

            await WriteAuthProblemAsync(
                httpContext,
                StatusCodes.Status401Unauthorized,
                "Auth.Unauthorised",
                "Authorization header must contain a valid Bearer token.",
                "Bearer error=\"invalid_request\"");
            return;
        }

        var opts = decision.ValidationOptions;
        var validIssuers = opts.GetAllValidIssuers();
        var validAudiences = opts.GetAllValidAudiences();
        if (string.IsNullOrWhiteSpace(opts.OidcDiscoveryUrl) ||
            validIssuers.Count == 0 ||
            validAudiences.Count == 0)
        {
            if (isAnonymousEndpoint)
            {
                logger.LogDebug(
                    "Skipped optional Bearer JWT validation on anonymous endpoint {Method} {Path}; OIDC configuration is incomplete.",
                    httpContext.Request.Method,
                    httpContext.Request.Path);

                await next();
                return;
            }

            logger.LogError(
                "Cannot validate Bearer JWT on {Method} {Path}; OIDC discovery URL, issuer, or audience configuration is incomplete.",
                httpContext.Request.Method,
                httpContext.Request.Path);

            await WriteAuthProblemAsync(
                httpContext,
                StatusCodes.Status503ServiceUnavailable,
                "Auth.ConfigurationError",
                "JWT authentication metadata is not properly configured.");
            return;
        }

        OpenIdConnectConfiguration oidcConfig;
        var configManager = configurationManagerProvider.GetManager(opts.OidcDiscoveryUrl, opts.RequireHttpsMetadata);
        try
        {
            oidcConfig = await configManager.GetConfigurationAsync(httpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (isAnonymousEndpoint)
            {
                logger.LogWarning(
                    ex,
                    "Skipped optional Bearer JWT validation on anonymous endpoint {Method} {Path}; unable to retrieve OIDC metadata from {DiscoveryUrl}.",
                    httpContext.Request.Method,
                    httpContext.Request.Path,
                    opts.OidcDiscoveryUrl);

                await next();
                return;
            }

            logger.LogError(
                ex,
                "Failed to retrieve OpenID Connect metadata from {DiscoveryUrl} on {Method} {Path}.",
                opts.OidcDiscoveryUrl,
                httpContext.Request.Method,
                httpContext.Request.Path);

            await WriteAuthProblemAsync(
                httpContext,
                StatusCodes.Status503ServiceUnavailable,
                "Auth.IdentityProviderUnavailable",
                "Unable to retrieve OpenID Connect signing keys to validate the Bearer token.");
            return;
        }

        TokenValidationResult validationResult;
        try
        {
            validationResult = await ValidateWithRotationRetryAsync(
                token,
                opts,
                validIssuers,
                validAudiences,
                configManager,
                oidcConfig,
                httpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (isAnonymousEndpoint)
            {
                logger.LogWarning(
                    ex,
                    "Skipped optional Bearer JWT validation on anonymous endpoint {Method} {Path}; unable to refresh OIDC metadata from {DiscoveryUrl}.",
                    httpContext.Request.Method,
                    httpContext.Request.Path,
                    opts.OidcDiscoveryUrl);

                await next();
                return;
            }

            logger.LogError(
                ex,
                "Failed to refresh OpenID Connect metadata from {DiscoveryUrl} on {Method} {Path}.",
                opts.OidcDiscoveryUrl,
                httpContext.Request.Method,
                httpContext.Request.Path);

            await WriteAuthProblemAsync(
                httpContext,
                StatusCodes.Status503ServiceUnavailable,
                "Auth.IdentityProviderUnavailable",
                "Unable to refresh OpenID Connect signing keys to validate the Bearer token.");
            return;
        }

        if (!validationResult.IsValid || validationResult.ClaimsIdentity is null)
        {
            if (isAnonymousEndpoint)
            {
                logger.LogDebug(
                    "Ignored invalid Bearer JWT on anonymous endpoint {Method} {Path}: {FailureType}.",
                    httpContext.Request.Method,
                    httpContext.Request.Path,
                    validationResult.Exception?.GetType().Name ?? "ValidationFailed");

                await next();
                return;
            }

            logger.LogWarning(
                "Rejected invalid Bearer JWT on {Method} {Path}: {FailureType}.",
                httpContext.Request.Method,
                httpContext.Request.Path,
                validationResult.Exception?.GetType().Name ?? "ValidationFailed");

            await WriteAuthProblemAsync(
                httpContext,
                StatusCodes.Status401Unauthorized,
                "Auth.Unauthorised",
                "Bearer token is invalid or expired.",
                "Bearer error=\"invalid_token\"");
            return;
        }

        var principal = new ClaimsPrincipal(validationResult.ClaimsIdentity);

        if (!IsTenantAllowed(principal, opts.AllowedTenantIds, out var actualTenantId))
        {
            if (isAnonymousEndpoint)
            {
                logger.LogDebug(
                    "Ignored Bearer JWT from unauthorised tenant '{TenantId}' on anonymous endpoint {Method} {Path}.",
                    actualTenantId ?? "(missing)",
                    httpContext.Request.Method,
                    httpContext.Request.Path);

                await next();
                return;
            }

            logger.LogWarning(
                "Rejected Bearer JWT from unauthorised tenant '{TenantId}' on {Method} {Path}.",
                actualTenantId ?? "(missing)",
                httpContext.Request.Method,
                httpContext.Request.Path);

            await WriteAuthProblemAsync(
                httpContext,
                StatusCodes.Status403Forbidden,
                "Auth.Forbidden",
                "Caller Microsoft Entra ID tenant is not authorised.");
            return;
        }

        if (!HasRequiredPermissions(principal, opts, authMetadata, decision.EnforceEndpointRoleAttributes, out var failureDetail))
        {
            if (isAnonymousEndpoint)
            {
                logger.LogDebug(
                    "Ignored Bearer JWT with insufficient permissions ({Reason}) on anonymous endpoint {Method} {Path}.",
                    failureDetail,
                    httpContext.Request.Method,
                    httpContext.Request.Path);

                await next();
                return;
            }

            logger.LogWarning(
                "Rejected Bearer JWT on {Method} {Path}; insufficient permissions ({Reason}).",
                httpContext.Request.Method,
                httpContext.Request.Path,
                failureDetail);

            await WriteAuthProblemAsync(
                httpContext,
                StatusCodes.Status403Forbidden,
                "Auth.Forbidden",
                failureDetail,
                "Bearer error=\"insufficient_scope\"");
            return;
        }

        httpContext.User = principal;
        await next();
    }

    private async Task<TokenValidationResult> ValidateWithRotationRetryAsync(
        string token,
        JwtValidationOptions opts,
        IReadOnlyList<string> validIssuers,
        IReadOnlyList<string> validAudiences,
        Microsoft.IdentityModel.Protocols.IConfigurationManager<OpenIdConnectConfiguration> configManager,
        OpenIdConnectConfiguration oidcConfig,
        CancellationToken cancellationToken)
    {
        var parameters = BuildTokenValidationParameters(opts, validIssuers, validAudiences, oidcConfig);
        var result = await _tokenHandler.ValidateTokenAsync(token, parameters);
        if (result.IsValid || !ShouldRetryForKeyRotation(result.Exception))
        {
            return result;
        }

        configManager.RequestRefresh();
        var refreshedConfig = await configManager.GetConfigurationAsync(cancellationToken);
        var refreshedParameters = BuildTokenValidationParameters(opts, validIssuers, validAudiences, refreshedConfig);
        return await _tokenHandler.ValidateTokenAsync(token, refreshedParameters);
    }

    private static bool ShouldRetryForKeyRotation(Exception? exception)
    {
        return exception is SecurityTokenSignatureKeyNotFoundException;
    }

    private static TokenValidationParameters BuildTokenValidationParameters(
        JwtValidationOptions opts,
        IReadOnlyList<string> validIssuers,
        IReadOnlyList<string> validAudiences,
        OpenIdConnectConfiguration oidcConfig)
    {
        return new TokenValidationParameters
        {
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(Math.Clamp(opts.ClockSkewSeconds, 0, 600)),
            ValidateIssuer = true,
            ValidIssuers = validIssuers,
            ValidateAudience = true,
            ValidAudiences = validAudiences,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = oidcConfig.SigningKeys,
            ValidAlgorithms = AllowedAsymmetricAlgorithms,
            NameClaimType = "name",
            RoleClaimType = "roles"
        };
    }

    private static bool IsTenantAllowed(
        ClaimsPrincipal principal,
        IReadOnlyList<string> allowedTenants,
        out string? actualTenantId)
    {
        actualTenantId = null;

        var normalizedAllowed = allowedTenants
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .ToArray();

        if (normalizedAllowed.Length == 0)
        {
            return true;
        }

        string? resolvedTenantId = null;
        foreach (var claimType in TenantIdClaimTypes)
        {
            var value = principal.Claims.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.Value) &&
                string.Equals(c.Type, claimType, StringComparison.OrdinalIgnoreCase))?.Value;

            if (!string.IsNullOrWhiteSpace(value))
            {
                resolvedTenantId = value.Trim();
                break;
            }
        }

        actualTenantId = resolvedTenantId;
        return !string.IsNullOrWhiteSpace(resolvedTenantId) &&
               normalizedAllowed.Any(t => string.Equals(t, resolvedTenantId, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasRequiredPermissions(
        ClaimsPrincipal principal,
        JwtValidationOptions opts,
        EndpointAuthMetadata metadata,
        bool enforceEndpointRoleAttributes,
        out string failureDetail)
    {
        var tokenScopes = ExtractScopes(principal);
        var tokenRoles = ExtractRoles(principal);

        var globalScopes = opts.RequiredScopes
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToArray();

        if (globalScopes.Length > 0 && !globalScopes.Any(tokenScopes.Contains))
        {
            failureDetail = "Bearer token lacks the required OAuth 2.0 scope.";
            return false;
        }

        foreach (var scopeGroup in metadata.ScopeRequirements)
        {
            if (scopeGroup.Count > 0 && !scopeGroup.Any(tokenScopes.Contains))
            {
                failureDetail = "Bearer token lacks the required endpoint OAuth 2.0 scope.";
                return false;
            }
        }

        var globalRoles = opts.RequiredRoles
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .ToArray();

        if (globalRoles.Length > 0 && !globalRoles.Any(tokenRoles.Contains))
        {
            failureDetail = "Bearer token lacks the required application role.";
            return false;
        }

        if (enforceEndpointRoleAttributes)
        {
            foreach (var roleGroup in metadata.RoleRequirements)
            {
                if (roleGroup.Count > 0 && !roleGroup.Any(tokenRoles.Contains))
                {
                    failureDetail = "Bearer token lacks the required endpoint application role.";
                    return false;
                }
            }
        }

        failureDetail = string.Empty;
        return true;
    }

    private static HashSet<string> ExtractScopes(ClaimsPrincipal principal)
    {
        var scopes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var claim in principal.Claims)
        {
            if (!ScopeClaimTypes.Any(st => string.Equals(claim.Type, st, StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrWhiteSpace(claim.Value))
            {
                continue;
            }

            foreach (var token in claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                scopes.Add(token);
            }
        }

        return scopes;
    }

    private static HashSet<string> ExtractRoles(ClaimsPrincipal principal)
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var claim in principal.Claims)
        {
            if (!RoleClaimTypes.Any(rt => string.Equals(claim.Type, rt, StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrWhiteSpace(claim.Value))
            {
                continue;
            }

            roles.Add(claim.Value.Trim());
        }

        return roles;
    }

    private static bool TryReadAuthorizationHeader(IHeaderDictionary headers, out string headerValue)
    {
        if (headers.TryGetValue("Authorization", out var values))
        {
            var nonEmpty = values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToArray();

            if (nonEmpty.Length > 1)
            {
                // Reject ambiguous duplicate Authorization headers downstream via TryExtractBearerToken.
                headerValue = "INVALID_MULTIPLE_AUTHORIZATION_HEADERS";
                return true;
            }

            if (nonEmpty.Length == 1)
            {
                headerValue = nonEmpty[0]!.Trim();
                return true;
            }
        }

        headerValue = string.Empty;
        return false;
    }

    private const int MaxBearerTokenLength = 16_384;

    private static bool TryExtractBearerToken(string headerValue, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return false;
        }

        const string prefix = "Bearer ";
        if (!headerValue.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = headerValue[prefix.Length..].Trim();
        if (string.IsNullOrWhiteSpace(candidate) ||
            candidate.Length > MaxBearerTokenLength ||
            candidate.Any(char.IsWhiteSpace))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    private static async Task WriteAuthProblemAsync(
        HttpContext httpContext,
        int statusCode,
        string title,
        string detail,
        string? wwwAuthenticate = null)
    {
        if (!string.IsNullOrWhiteSpace(wwwAuthenticate))
        {
            httpContext.Response.Headers.WWWAuthenticate = wwwAuthenticate;
        }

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
