using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.Common.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Middleware;

/// <summary>
/// Adds defensive browser security headers across the Admin Function App and enforces
/// Same-Origin CSRF protection (<c>Origin</c> / <c>Referer</c> / <c>Sec-Fetch-Site</c>) on
/// state-changing <c>/manage/*</c> UI requests when authentication is active.
/// </summary>
public sealed class AdminSecurityHeadersMiddleware(
    IOptions<AdminAuthOptions> options,
    ILogger<AdminSecurityHeadersMiddleware> logger
) : IFunctionsWorkerMiddleware
{
    public const string BaselineContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; " +
        "font-src 'self' data:; " +
        "connect-src 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'; " +
        "object-src 'none'; " +
        "base-uri 'self'";

    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext is null)
        {
            await next(context);
            return;
        }

        await InvokeHttpAsync(httpContext, () => next(context));
    }

    public async Task InvokeHttpAsync(HttpContext httpContext, Func<Task> next)
    {
        var path = httpContext.Request.Path.Value ?? string.Empty;
        var isManageRoute = IsManagePath(path);
        var isAssetsRoute = IsAssetsPath(path);

        ApplySecurityHeaders(httpContext, isManageRoute, isAssetsRoute);

        var authOptions = options.Value;
        if (isManageRoute &&
            authOptions.Mode != AdminAuthMode.Disabled &&
            authOptions.EnforceUiSameOriginCsrf &&
            IsUnsafeMethod(httpContext.Request.Method) &&
            !IsSameOriginRequest(httpContext.Request, out var rejectionReason))
        {
            logger.LogWarning(
                "Rejected cross-origin or missing-origin {Method} request to {Path}: {Reason}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                rejectionReason);

            httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            await httpContext.Response.WriteAsync(
                "Cross-site request blocked.",
                httpContext.RequestAborted);
            return;
        }

        await next();
    }

    private static void ApplySecurityHeaders(HttpContext httpContext, bool isManageRoute, bool isAssetsRoute)
    {
        var headers = httpContext.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";

        var isHttps = httpContext.Request.IsHttps ||
                      string.Equals(ResolveEffectiveScheme(httpContext.Request), Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (isHttps)
        {
            headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
        }

        if (!isAssetsRoute)
        {
            headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            headers["Pragma"] = "no-cache";
            headers["X-Frame-Options"] = "DENY";
        }

        if (isManageRoute)
        {
            headers["Content-Security-Policy"] = BaselineContentSecurityPolicy;
        }
    }

    private static bool IsSameOriginRequest(HttpRequest request, out string rejectionReason)
    {
        var secFetchSite = request.Headers["Sec-Fetch-Site"].ToString().Trim();
        if (string.Equals(secFetchSite, "cross-site", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(secFetchSite, "same-site", StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = $"Sec-Fetch-Site header '{secFetchSite}' indicates a non-same-origin request.";
            return false;
        }

        if (!request.Host.HasValue || string.IsNullOrWhiteSpace(request.Host.Host))
        {
            rejectionReason = "Request Host header is missing.";
            return false;
        }

        var expectedScheme = ResolveEffectiveScheme(request);
        var expectedHost = request.Host.Host;
        var expectedPort = request.Host.Port ?? GetDefaultPort(expectedScheme);

        if (request.Headers.TryGetValue("Origin", out var originValues))
        {
            var originRaw = originValues.ToString().Trim();
            if (string.IsNullOrWhiteSpace(originRaw) ||
                string.Equals(originRaw, "null", StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = "Origin header is empty or 'null'.";
                return false;
            }

            if (!MatchesExpectedOrigin(originRaw, expectedScheme, expectedHost, expectedPort))
            {
                rejectionReason = $"Origin '{originRaw}' does not match expected origin '{expectedScheme}://{request.Host}'.";
                return false;
            }

            rejectionReason = string.Empty;
            return true;
        }

        if (request.Headers.TryGetValue("Referer", out var refererValues))
        {
            var refererRaw = refererValues.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(refererRaw) &&
                MatchesExpectedOrigin(refererRaw, expectedScheme, expectedHost, expectedPort))
            {
                rejectionReason = string.Empty;
                return true;
            }

            rejectionReason = $"Referer '{refererRaw}' does not match expected origin '{expectedScheme}://{request.Host}'.";
            return false;
        }

        rejectionReason = "Neither Origin nor Referer header was provided.";
        return false;
    }

    private static bool MatchesExpectedOrigin(
        string candidateUrl,
        string expectedScheme,
        string expectedHost,
        int expectedPort)
    {
        if (!Uri.TryCreate(candidateUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, expectedScheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(uri.Host, expectedHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return uri.Port == expectedPort;
    }

    private static string ResolveEffectiveScheme(HttpRequest request)
    {
        var forwardedProto = request.Headers["X-Forwarded-Proto"].ToString();
        if (!string.IsNullOrWhiteSpace(forwardedProto))
        {
            var first = forwardedProto.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            if (first is not null &&
                (string.Equals(first, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(first, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
            {
                return first;
            }
        }

        return string.IsNullOrWhiteSpace(request.Scheme) ? Uri.UriSchemeHttps : request.Scheme;
    }

    private static int GetDefaultPort(string scheme)
    {
        return string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ? 80 : 443;
    }

    private static bool IsUnsafeMethod(string method)
    {
        return !HttpMethods.IsGet(method) &&
               !HttpMethods.IsHead(method) &&
               !HttpMethods.IsOptions(method) &&
               !HttpMethods.IsTrace(method);
    }

    private static bool IsManagePath(string path)
    {
        return string.Equals(path, AppRoutes.AdminUi.Root, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith($"{AppRoutes.AdminUi.Root}/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAssetsPath(string path)
    {
        return string.Equals(path, AppRoutes.Assets.Root, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith($"{AppRoutes.Assets.Root}/", StringComparison.OrdinalIgnoreCase);
    }
}
