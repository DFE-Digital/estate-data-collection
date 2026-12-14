using System.Diagnostics;
using System.Security.Claims;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.Security;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Models.Results;
using EstateDataCollection.Common.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Middleware;

/// <summary>
/// Enforces attribute-driven Microsoft Entra ID authentication (<c>[AllowAnonymous]</c> /
/// <see cref="RequireRolesAttribute"/>), runtime auth configuration validity (failing closed with HTTP 503),
/// and tenant validation on the consolidated Admin Function App when authentication is enabled, and populates
/// scoped <see cref="IUserContext"/> from verified Entra ID credentials (Easy Auth
/// <c>X-MS-CLIENT-PRINCIPAL</c> on <c>/manage/*</c> or validated Bearer JWTs on <c>/api/*</c>).
/// Function-Key authentication for <c>/api/*</c> remains the responsibility of the Azure Functions host
/// via <c>[HttpTrigger(AuthorizationLevel.Function)]</c>.
/// </summary>
public sealed class AdminAuthMiddleware(
    IOptions<AdminAuthOptions> options,
    ILogger<AdminAuthMiddleware> logger,
    IFunctionAuthMetadataResolver? metadataResolver = null,
    IHostEnvironment? hostEnvironment = null,
    IConfiguration? configuration = null,
    IRuntimeOptionsValidator<AdminAuthOptions>? optionsValidator = null
) : IFunctionsWorkerMiddleware
{
    private const string AccessDeniedHeading = "You do not have permission to access this service";
    private const string AuthNotConfiguredHeading = "Authentication is not configured";

    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext is null)
        {
            await next(context);
            return;
        }

        var userContext = context.InstanceServices.GetService<UserContext>();
        var renderer = context.InstanceServices.GetService<RazorComponentRenderer>();
        var metadata = metadataResolver?.Resolve(context);
        await InvokeHttpAsync(httpContext, () => next(context), userContext, metadata, renderer);
    }

    public async Task InvokeHttpAsync(
        HttpContext httpContext,
        Func<Task> next,
        UserContext? userContext = null,
        EndpointAuthMetadata? metadata = null,
        RazorComponentRenderer? renderer = null)
    {
        var authOptions = options.Value;
        var resolvedUserContext = userContext ?? httpContext.RequestServices?.GetService<UserContext>();
        var resolvedRenderer = renderer ?? httpContext.RequestServices?.GetService<RazorComponentRenderer>();
        PopulateUserFromEasyAuth(httpContext, authOptions, resolvedUserContext);

        var authMetadata = metadata ?? EndpointAuthMetadata.DefaultProtected;
        if (authMetadata.AllowAnonymous)
        {
            await ExecuteWithUserTelemetryAsync(resolvedUserContext, next);
            return;
        }

        var isApiRequest = IsApiRequest(httpContext);
        if (optionsValidator is not null &&
            !optionsValidator.TryValidate(authOptions, out var configFailures))
        {
            logger.LogError(
                "Blocked Admin request to {Method} {Path} because Admin authentication configuration is invalid: {Failures}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                string.Join("; ", configFailures));

            await WriteAuthConfigurationErrorAsync(httpContext, isApiRequest, resolvedRenderer);
            return;
        }

        if (authOptions.Mode == AdminAuthMode.Disabled)
        {
            await ExecuteWithUserTelemetryAsync(resolvedUserContext, next);
            return;
        }

        if (!await AuthorisePrincipalAsync(
                httpContext,
                authOptions,
                authMetadata,
                isApiRequest,
                resolvedUserContext,
                resolvedRenderer))
        {
            return;
        }

        await ExecuteWithUserTelemetryAsync(resolvedUserContext, next);
    }

    private async Task<bool> AuthorisePrincipalAsync(
        HttpContext httpContext,
        AdminAuthOptions authOptions,
        EndpointAuthMetadata authMetadata,
        bool isApiRequest,
        UserContext? userContext,
        RazorComponentRenderer? renderer)
    {
        var user = httpContext.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            if (!isApiRequest &&
                (HttpMethods.IsGet(httpContext.Request.Method) || HttpMethods.IsHead(httpContext.Request.Method)))
            {
                var returnUrl = SanitiseLocalReturnUrl($"{httpContext.Request.Path}{httpContext.Request.QueryString}");
                var redirectUrl = authOptions.BuildLoginUrl(returnUrl);

                httpContext.Response.Redirect(redirectUrl);
                return false;
            }

            if (isApiRequest)
            {
                await WriteApiProblemAsync(
                    httpContext,
                    StatusCodes.Status401Unauthorized,
                    "Auth.Unauthorized",
                    "A valid Microsoft Entra ID credential is required.");
            }
            else
            {
                httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }

            return false;
        }

        var allowedTenants = authOptions.AllowedTenantIds
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .ToArray();

        if (allowedTenants.Length > 0)
        {
            var tenantId = EasyAuthPrincipalParser.FindTenantId(user);
            var tenantAllowed = !string.IsNullOrWhiteSpace(tenantId) &&
                                allowedTenants.Any(t => string.Equals(t, tenantId, StringComparison.OrdinalIgnoreCase));
            if (!tenantAllowed)
            {
                logger.LogWarning(
                    "Rejected Admin caller {User} from unauthorised Entra ID tenant '{TenantId}' on {Path}",
                    user.Identity?.Name ?? "(unknown)",
                    tenantId ?? "(missing)",
                    httpContext.Request.Path);

                await WriteForbiddenAsync(
                    httpContext,
                    authOptions,
                    isApiRequest,
                    apiDetail: "Caller Microsoft Entra ID tenant is not authorised.",
                    uiMessage: "Your Microsoft Entra ID account is not in an authorised Department for Education tenant for this portal.",
                    userContext: userContext,
                    renderer: renderer);
                return false;
            }
        }

        if (!SatisfiesAllRoleRequirements(user, authOptions, authMetadata, out var missingRequirement))
        {
            logger.LogWarning(
                "Authenticated caller {User} lacks required Entra ID role(s)/group(s) [{Roles}] on {Path}",
                user.Identity?.Name ?? "(unknown)",
                missingRequirement,
                httpContext.Request.Path);

            await WriteForbiddenAsync(
                httpContext,
                authOptions,
                isApiRequest,
                apiDetail: "Caller lacks the required Entra ID role.",
                uiMessage: "Your Microsoft Entra ID account does not hold the required Estate Data Collection administrator role.",
                userContext: userContext,
                renderer: renderer);
            return false;
        }

        return true;
    }

    private static string SanitiseLocalReturnUrl(string rawReturnUrl)
    {
        if (string.IsNullOrWhiteSpace(rawReturnUrl) ||
            rawReturnUrl.IndexOfAny(['\r', '\n']) >= 0)
        {
            return AppRoutes.AdminUi.Dashboard;
        }

        if (!IsSafeLocalPathPrefix(rawReturnUrl))
        {
            return AppRoutes.AdminUi.Dashboard;
        }

        var unescaped = Uri.UnescapeDataString(rawReturnUrl);
        if (!IsSafeLocalPathPrefix(unescaped) ||
            unescaped.IndexOfAny(['\r', '\n']) >= 0)
        {
            return AppRoutes.AdminUi.Dashboard;
        }

        return rawReturnUrl;
    }

    private static bool IsSafeLocalPathPrefix(string value)
    {
        return value.StartsWith('/') &&
               !value.StartsWith("//", StringComparison.Ordinal) &&
               !value.StartsWith("/\\", StringComparison.Ordinal);
    }

    private static async Task WriteAuthConfigurationErrorAsync(
        HttpContext httpContext,
        bool isApiRequest,
        RazorComponentRenderer? renderer)
    {
        if (isApiRequest)
        {
            await WriteApiProblemAsync(
                httpContext,
                StatusCodes.Status503ServiceUnavailable,
                "Auth.ConfigurationError",
                "Admin authentication is not properly configured for this environment.");
            return;
        }

        const string reason =
            "This service cannot grant access because Microsoft Entra ID authentication settings are missing or invalid for this environment.";

        if (renderer is not null)
        {
            var meta = new AdminPageMeta(
                Title: "Service unavailable",
                ActiveNav: string.Empty,
                SignedInUser: null,
                AppVersion: AppVersionProvider.Version,
                SignOutUrl: null,
                ShowServiceNav: false);

            var model = new AccessDeniedViewModel(
                Page: meta,
                Heading: AuthNotConfiguredHeading,
                ReasonSummary: reason,
                SignedInAccount: null,
                SignOutUrl: null,
                ShowAccessRequestGuidance: false);

            var html = await renderer.RenderComponentAsync<AccessDeniedPage>(new Dictionary<string, object?>
            {
                ["Model"] = model
            });

            httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            httpContext.Response.ContentType = "text/html; charset=utf-8";
            await httpContext.Response.WriteAsync(html, httpContext.RequestAborted);
            return;
        }

        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await httpContext.Response.WriteAsync(reason, httpContext.RequestAborted);
    }

    private static async Task WriteForbiddenAsync(
        HttpContext httpContext,
        AdminAuthOptions authOptions,
        bool isApiRequest,
        string apiDetail,
        string? uiMessage = null,
        UserContext? userContext = null,
        RazorComponentRenderer? renderer = null)
    {
        if (isApiRequest)
        {
            await WriteApiProblemAsync(
                httpContext,
                StatusCodes.Status403Forbidden,
                "Auth.Forbidden",
                apiDetail);
            return;
        }

        var reason = uiMessage ?? "Access denied.";
        if (renderer is not null)
        {
            var signedInAccount = userContext?.Email
                                  ?? userContext?.DisplayName
                                  ?? httpContext.User?.Identity?.Name;
            var signOutUrl = authOptions.BuildLogoutUrl();

            var meta = new AdminPageMeta(
                Title: "Access denied",
                ActiveNav: string.Empty,
                SignedInUser: signedInAccount,
                AppVersion: AppVersionProvider.Version,
                SignOutUrl: signOutUrl,
                ShowServiceNav: false);

            var model = new AccessDeniedViewModel(
                Page: meta,
                Heading: AccessDeniedHeading,
                ReasonSummary: reason,
                SignedInAccount: signedInAccount,
                SignOutUrl: signOutUrl);

            var html = await renderer.RenderComponentAsync<AccessDeniedPage>(new Dictionary<string, object?>
            {
                ["Model"] = model
            });

            httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            httpContext.Response.ContentType = "text/html; charset=utf-8";
            await httpContext.Response.WriteAsync(html, httpContext.RequestAborted);
            return;
        }

        httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
        await httpContext.Response.WriteAsync(reason, httpContext.RequestAborted);
    }

    private static bool SatisfiesAllRoleRequirements(
        ClaimsPrincipal user,
        AdminAuthOptions authOptions,
        EndpointAuthMetadata metadata,
        out string missingRequirement)
    {
        foreach (var requirementGroup in metadata.RoleRequirements)
        {
            var groupSatisfied = false;
            var expandedDisplay = new List<string>();

            foreach (var roleOrKey in requirementGroup)
            {
                var (allowAnyAuthenticated, acceptedRoles) = authOptions.ResolveAcceptedRoles(roleOrKey);
                if (allowAnyAuthenticated || EasyAuthPrincipalParser.HasAnyRole(user, acceptedRoles))
                {
                    groupSatisfied = true;
                    break;
                }

                expandedDisplay.AddRange(acceptedRoles);
            }

            if (!groupSatisfied)
            {
                missingRequirement = string.Join(", ", expandedDisplay);
                return false;
            }
        }

        missingRequirement = string.Empty;
        return true;
    }

    private async Task ExecuteWithUserTelemetryAsync(UserContext? userContext, Func<Task> next)
    {
        if (userContext is not { IsAuthenticated: true })
        {
            await next();
            return;
        }

        var activity = Activity.Current;
        if (activity is not null)
        {
            if (!string.IsNullOrWhiteSpace(userContext.UserId))
            {
                activity.SetTag("user.id", userContext.UserId);
            }

            if (!string.IsNullOrWhiteSpace(userContext.TenantId))
            {
                activity.SetTag("user.tenant_id", userContext.TenantId);
            }

            activity.SetTag("user.auth_type", userContext.AuthenticationType);
        }

        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["UserId"] = userContext.UserId,
            ["UserTenantId"] = userContext.TenantId,
            ["UserEmail"] = userContext.Email ?? userContext.DisplayName,
            ["UserAuthType"] = userContext.AuthenticationType
        });

        await next();
    }

    private void PopulateUserFromEasyAuth(
        HttpContext httpContext,
        AdminAuthOptions authOptions,
        UserContext? userContext)
    {
        if (httpContext.User?.Identity?.IsAuthenticated != true)
        {
            if (ShouldTrustEasyAuthHeaders(authOptions))
            {
                var parsed = EasyAuthPrincipalParser.ParseFromHeaders(httpContext.Request.Headers);
                if (parsed is not null)
                {
                    httpContext.User = parsed;
                }
            }
            else if (httpContext.Request.Headers.ContainsKey(EasyAuthPrincipalParser.ClientPrincipalHeader) ||
                     httpContext.Request.Headers.ContainsKey(EasyAuthPrincipalParser.ClientPrincipalNameHeader))
            {
                logger.LogWarning(
                    "Ignored untrusted Easy Auth header(s) on {Path} because WEBSITE_AUTH_ENABLED is not True.",
                    httpContext.Request.Path);
            }
        }

        if (userContext is not null)
        {
            EasyAuthPrincipalParser.PopulateUserContext(httpContext.User, userContext);
        }
    }

    private bool ShouldTrustEasyAuthHeaders(AdminAuthOptions authOptions)
    {
        var platformEasyAuthEnabled = string.Equals(
            configuration?["WEBSITE_AUTH_ENABLED"],
            "True",
            StringComparison.OrdinalIgnoreCase);

        if (platformEasyAuthEnabled)
        {
            return true;
        }

        var isLocal = hostEnvironment is not null &&
                      (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));

        return isLocal && authOptions.AllowSyntheticEasyAuthHeaders;
    }

    private static bool IsApiRequest(HttpContext httpContext)
    {
        if (AdminJwtAuthPolicy.IsAdminApiPath(httpContext.Request.Path.Value))
        {
            return true;
        }

        var accept = httpContext.Request.Headers.Accept.ToString();
        return !string.IsNullOrWhiteSpace(accept) &&
               accept.Contains("application/json", StringComparison.OrdinalIgnoreCase) &&
               !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WriteApiProblemAsync(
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
