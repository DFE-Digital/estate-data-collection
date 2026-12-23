using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item carrying the authenticated <see cref="IActorContext"/> and its
/// resolved governing <see cref="IActorPolicy"/> into composable workflow steps and <c>CanRun</c> guards.
/// </summary>
public sealed record ActorContextItem(
    IActorContext Actor,
    IActorPolicy Policy) : IWorkflowContextItem;
