using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.Common.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace EstateDataCollection.AzureFunctions.Public.Security.Identity;

/// <summary>
/// Coordinates priority-ordered <see cref="IActorIdentityProvider"/> implementations to populate
/// a normalised <see cref="ActorContext"/> across single or dual authentication modes.
/// </summary>
public interface IActorIdentityResolver
{
    ActorContext Resolve(
        HttpContext httpContext,
        PublicAuthOptions options,
        ActorContext? target = null,
        IHostEnvironment? hostEnvironment = null);
}