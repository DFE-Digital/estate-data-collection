using System.Reflection;
using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Configuration;

public static class ConfigOptionsExtensions
{
    public static IServiceCollection AddConfigOptions(
        this IServiceCollection services, params Assembly[] assemblies)
    {
        // Use Scrutor purely as a type finder
        var found = new ServiceCollection();
        found.Scan(scan => scan
            .FromAssemblies(assemblies)
            .AddClasses(c => c.AssignableTo(typeof(IOption<>)), publicOnly: false)
            .AsSelf());

        var register = typeof(ConfigOptionsExtensions)
            .GetMethod(nameof(Register), BindingFlags.NonPublic | BindingFlags.Static)!;

        foreach (var descriptor in found)
        {
            register.MakeGenericMethod(descriptor.ServiceType).Invoke(null, [services]);
        }

        var runtimeValidators = new ServiceCollection();
        runtimeValidators.Scan(scan => scan
            .FromAssemblies(assemblies)
            .AddClasses(c => c.AssignableTo(typeof(IRuntimeOptionsValidator<>)), publicOnly: false)
            .AsImplementedInterfaces());

        var registerRuntimeLogger = typeof(ConfigOptionsExtensions)
            .GetMethod(nameof(RegisterRuntimeValidationLogger), BindingFlags.NonPublic | BindingFlags.Static)!;

        var runtimeValidatorImplTypes = new HashSet<Type>();
        foreach (var descriptor in runtimeValidators)
        {
            if (descriptor.ServiceType.IsGenericType &&
                descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IRuntimeOptionsValidator<>) &&
                descriptor.ImplementationType is not null)
            {
                runtimeValidatorImplTypes.Add(descriptor.ImplementationType);
                services.TryAddSingleton(descriptor.ServiceType, descriptor.ImplementationType);

                var optionsType = descriptor.ServiceType.GetGenericArguments()[0];
                registerRuntimeLogger.MakeGenericMethod(optionsType).Invoke(null, [services]);
            }
        }

        var validators = new ServiceCollection();
        validators.Scan(scan => scan
            .FromAssemblies(assemblies)
            .AddClasses(c => c.AssignableTo(typeof(IValidateOptions<>)), publicOnly: false)
            .AsImplementedInterfaces());

        foreach (var descriptor in validators)
        {
            if (descriptor.ServiceType.IsGenericType &&
                descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IValidateOptions<>) &&
                descriptor.ImplementationType is not null &&
                !runtimeValidatorImplTypes.Contains(descriptor.ImplementationType))
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton(descriptor.ServiceType, descriptor.ImplementationType));
            }
        }

        return services;
    }

    private static void Register<T>(IServiceCollection services)
        where T : class, IOption<T>
    {
        var builder = services.AddOptions<T>()
            .BindConfiguration(T.SectionName)
            .ValidateDataAnnotations();

        if (T.ValidateOnStart)
        {
            builder.ValidateOnStart();
        }
    }

    private static void RegisterRuntimeValidationLogger<T>(IServiceCollection services)
        where T : class
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, RuntimeOptionsValidationLogger<T>>());
    }
}
