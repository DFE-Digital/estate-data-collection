using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Security.Identity;
using EstateDataCollection.Common.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace EstateDataCollection.AzureFunctions.Public.Security;

/// <summary>
/// Backwards-compatible static facade delegating to <see cref="CompositeActorIdentityResolver"/>
/// (backed by <see cref="OAuth2ActorIdentityProvider"/> and <see cref="FaUApiSubscriptionKeyIdentityProvider"/>).
/// </summary>
public static class FaUApiActorResolver
{
    private static readonly CompositeActorIdentityResolver DefaultResolver =
        CompositeActorIdentityResolver.CreateDefault();

    public static ActorContext Resolve(
        HttpContext httpContext,
        PublicAuthOptions options,
        ActorContext? target = null,
        IHostEnvironment? hostEnvironment = null)
    {
        return DefaultResolver.Resolve(httpContext, options, target, hostEnvironment);
    }

    public static string ComputeKeyFingerprint(string rawSubscriptionKey)
    {
        return FaUApiSubscriptionKeyIdentityProvider.ComputeKeyFingerprint(rawSubscriptionKey);
    }
}
