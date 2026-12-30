using Microsoft.Extensions.DependencyInjection;

namespace EstateDataCollection.Domain;

public static class DependencyInjection
{
    /// <summary>
    /// Reserved domain DI extension point (ADR 0001). The Domain layer contains pure domain models
    /// and invariants with no runtime service registrations.
    /// </summary>
    public static IServiceCollection AddDomain(this IServiceCollection services) => services;
}
