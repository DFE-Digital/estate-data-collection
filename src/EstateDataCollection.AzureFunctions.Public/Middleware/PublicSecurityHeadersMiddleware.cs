using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;

namespace EstateDataCollection.AzureFunctions.Public.Middleware;

/// <summary>
/// Applies defensive HTTP security headers across all Public Function App responses
/// (X-Content-Type-Options, X-Frame-Options, Referrer-Policy, Permissions-Policy, HSTS, and no-store on API JSON).
/// </summary>
public sealed class PublicSecurityHeadersMiddleware : IFunctionsWorkerMiddleware
{
    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext is null)
        {
            await next(context);
            return;
        }

        ApplySecurityHeaders(httpContext);
        await next(context);
    }

    public static void ApplySecurityHeaders(HttpContext httpContext)
    {
        var headers = httpContext.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";

        var isHttps = httpContext.Request.IsHttps ||
                      string.Equals(
                          httpContext.Request.Headers["X-Forwarded-Proto"].ToString().Split(',')[0].Trim(),
                          Uri.UriSchemeHttps,
                          StringComparison.OrdinalIgnoreCase);
        if (isHttps)
        {
            headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
        }

        var path = httpContext.Request.Path.Value ?? string.Empty;
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("/api/openapi", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("/api/docs", StringComparison.OrdinalIgnoreCase) &&
            !headers.ContainsKey("Cache-Control"))
        {
            headers["Cache-Control"] = "no-store";
        }
    }
}
