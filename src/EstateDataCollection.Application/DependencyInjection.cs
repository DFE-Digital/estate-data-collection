using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Security;
using EstateDataCollection.Application.Security.Decorators;
using EstateDataCollection.Application.Security.Guards;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.UseCases;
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
            .WithTransientLifetime());

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowDefinitionProvider, BuiltInWorkflowDefinitionProvider>());
        services.Decorate(typeof(IUseCase<,>), typeof(SecurityGuardDecorator<,>));
        services.Decorate(typeof(IUseCase<,>), typeof(ExecutionScopeDecorator<,>));

        return services;
    }
}
