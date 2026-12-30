using EstateDataCollection.Common.Web.Models.Options;
using EstateDataCollection.Common.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Middleware;

/// <summary>
/// Applies defensive HTTP security headers across all Public Function App responses
/// (X-Content-Type-Options, X-Frame-Options, Referrer-Policy, Permissions-Policy, HSTS, and no-store on API JSON).
/// </summary>
public sealed class PublicSecurityHeadersMiddleware(
    IOptions<RateLimitingOptions>? rateLimitingOptions = null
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

        ApplySecurityHeaders(httpContext, rateLimitingOptions?.Value?.TrustedProxyAddresses);
        await next(context);
    }

    public static void ApplySecurityHeaders(
        HttpContext httpContext,
        IReadOnlyList<string>? trustedProxyAddresses = null)
    {
        var headers = httpContext.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";

        if (ForwardedProtoResolver.IsEffectiveHttps(httpContext.Request, trustedProxyAddresses))
        {
            headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
        }

        var path = httpContext.Request.Path.Value ?? string.Empty;
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("/api/openapi", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("/api/docs", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("/api/scalar", StringComparison.OrdinalIgnoreCase) &&
            !headers.ContainsKey("Cache-Control"))
        {
            headers["Cache-Control"] = "no-store";
        }
    }
}
