using EstateDataCollection.AzureFunctions.Public.Security.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EstateDataCollection.AzureFunctions.Public.Security;

public static class PublicSecurityServiceCollectionExtensions
{
    /// <summary>
    /// Registers pluggable <see cref="IActorIdentityProvider"/> implementations (OAuth 2.0 and FaUAPI
    /// subscription key) and <see cref="IActorIdentityResolver"/> for the Public Functions host.
    /// </summary>
    public static IServiceCollection AddPublicActorIdentityProviders(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActorIdentityProvider, OAuth2ActorIdentityProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActorIdentityProvider, FaUApiSubscriptionKeyIdentityProvider>());
        services.TryAddSingleton<IActorIdentityResolver, CompositeActorIdentityResolver>();
        return services;
    }
}
