using Microsoft.AspNetCore.Http;

namespace EstateDataCollection.Common.Web.Security.Interfaces;

/// <summary>
/// Per-host policy adapter determining whether <c>JwtAuthMiddleware</c> enforces, optionally validates,
/// or skips OAuth 2.0 Bearer JWT validation for the current HTTP request.
/// </summary>
public interface IJwtAuthPolicy
{
    JwtAuthPolicyDecision Evaluate(HttpContext httpContext, EndpointAuthMetadata metadata);
}
