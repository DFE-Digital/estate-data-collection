using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Security;
using EstateDataCollection.Application.Security.Decorators;
using EstateDataCollection.Application.Security.Guards;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Providers;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddOptions();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<ContractGroupOptions>, ContractGroupOptionsPostConfigure>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ContractGroupOptions>, ContractGroupOptionsValidator>());
        
        services.Scan(scan => scan
            .FromAssemblies(typeof(DependencyInjection).Assembly)
            .AddClasses(classes => classes.AssignableTo<IBuiltInPipeline>())
            .AsImplementedInterfaces()
            .WithSingletonLifetime()
            .AddClasses(classes => classes.AssignableTo<IBuiltInRuleFunction>())
            .AsImplementedInterfaces()
            .WithSingletonLifetime()
            .AddClasses(classes => classes.AssignableTo<IRuleFunctionContextInitializer>())
            .AsImplementedInterfaces()
            .WithSingletonLifetime()
            .AddClasses(classes => classes.AssignableTo<IContractDialect>().Where(t => t != typeof(NullContractDialect)))
            .AsImplementedInterfaces()
            .WithSingletonLifetime()
            .AddClasses(classes => classes.AssignableTo<IApplication>())
            .AsImplementedInterfaces()
            .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo<IActorPolicy>().Where(t => t != typeof(NullActorPolicy)))
            .AsImplementedInterfaces()
            .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo<ISecurityGuard>())
            .AsImplementedInterfaces()
            .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo<IWorkflowStep>())
            .AsImplementedInterfaces()
            .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo<IUseCase>().Where(t => !t.IsGenericTypeDefinition))
            .AsImplementedInterfaces()
            .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo<IInstrumentation>())
            .AsSelf()
            .WithSingletonLifetime());

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowDefinitionProvider, BuiltInWorkflowDefinitionProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRuleFunctionProvider, BuiltInRuleFunctionProvider>());
        services.TryAddSingleton<IRuleFunctionRegistry, RuleFunctionRegistry>();
        services.TryAddSingleton<IContractDialectRegistry, ContractDialectRegistry>();
        services.Decorate(typeof(IUseCase<,>), typeof(SecurityGuardDecorator<,>));
        services.Decorate(typeof(IUseCase<,>), typeof(ExecutionScopeDecorator<,>));

        return services;
    }
}
