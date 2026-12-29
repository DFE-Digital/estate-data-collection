using System.Reflection;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Functions.BuiltIn;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EstateDataCollection.Application.Validation.Dialects;

/// <summary>
/// Assembly-anchored DI registration helpers for contract dialect plugin assemblies (ADR 0011 / ADR 0035).
/// Automatically discovers and idempotently registers all <see cref="IContractDialect"/>,
/// <see cref="IBuiltInRuleFunction"/>, and <see cref="IRuleFunctionContextInitializer"/> implementations
/// in a dialect plugin assembly.
/// </summary>
public static class ContractDialectServiceCollectionExtensions
{
    public static IServiceCollection AddContractDialectFromAssembly(
        this IServiceCollection services,
        Assembly dialectAssembly)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(dialectAssembly);

        foreach (var type in GetConcreteDiscoverableTypes(dialectAssembly))
        {
            if (typeof(IContractDialect).IsAssignableFrom(type) && type != typeof(NullContractDialect))
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IContractDialect), type));
            }

            if (typeof(IBuiltInRuleFunction).IsAssignableFrom(type))
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IBuiltInRuleFunction), type));
            }

            if (typeof(IRuleFunctionContextInitializer).IsAssignableFrom(type))
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IRuleFunctionContextInitializer), type));
            }
        }

        return services;
    }

    public static IServiceCollection AddContractDialect<TDialect>(this IServiceCollection services)
        where TDialect : class, IContractDialect =>
        services.AddContractDialectFromAssembly(typeof(TDialect).Assembly);

    internal static IEnumerable<Type> GetConcreteDiscoverableTypes(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null).Cast<Type>().ToArray();
        }

        return types
            .Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false })
            .OrderBy(t => t.FullName, StringComparer.Ordinal);
    }
}

/// <summary>
/// Standalone assembly-anchored factory helpers for constructing <see cref="IContractDialectRegistry"/>
/// and <see cref="IRuleFunctionRegistry"/> instances outside a full DI container (e.g. unit tests).
/// </summary>
public static class ContractDialectAssemblyLoader
{
    public static IContractDialectRegistry CreateDialectRegistry(params Assembly[] dialectAssemblies)
    {
        ArgumentNullException.ThrowIfNull(dialectAssemblies);

        var dialects = new List<IContractDialect>();
        foreach (var assembly in dialectAssemblies.Distinct())
        {
            foreach (var type in ContractDialectServiceCollectionExtensions.GetConcreteDiscoverableTypes(assembly))
            {
                if (typeof(IContractDialect).IsAssignableFrom(type) && type != typeof(NullContractDialect))
                {
                    dialects.Add((IContractDialect)Activator.CreateInstance(type, nonPublic: true)!);
                }
            }
        }

        return new ContractDialectRegistry(dialects);
    }

    public static IRuleFunctionRegistry CreateFunctionRegistry(params Assembly[] dialectAssemblies)
    {
        ArgumentNullException.ThrowIfNull(dialectAssemblies);

        var functions = new List<IBuiltInRuleFunction>(StdCoreFunctions.CreateAll());
        var initializers = new List<IRuleFunctionContextInitializer>();

        foreach (var assembly in dialectAssemblies.Distinct())
        {
            foreach (var type in ContractDialectServiceCollectionExtensions.GetConcreteDiscoverableTypes(assembly))
            {
                if (typeof(IBuiltInRuleFunction).IsAssignableFrom(type))
                {
                    functions.Add((IBuiltInRuleFunction)Activator.CreateInstance(type, nonPublic: true)!);
                }

                if (typeof(IRuleFunctionContextInitializer).IsAssignableFrom(type))
                {
                    initializers.Add((IRuleFunctionContextInitializer)Activator.CreateInstance(type, nonPublic: true)!);
                }
            }
        }

        return new RuleFunctionRegistry(
            [new BuiltInRuleFunctionProvider(functions)],
            initializers);
    }
}
