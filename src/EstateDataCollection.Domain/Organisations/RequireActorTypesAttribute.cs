namespace EstateDataCollection.Domain.Organisations;

/// <summary>
/// Declares one or more <see cref="ActorType"/> values permitted to invoke an endpoint,
/// execute a workflow step, or run a guarded use case.
/// Passing multiple types in one attribute requires any one of them (OR);
/// applying multiple attributes requires all of them (AND).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequireActorTypesAttribute(params ActorType[] actorTypes) : Attribute
{
    public IReadOnlyList<ActorType> ActorTypes { get; } = actorTypes
        .Where(t => t != ActorType.Unknown && Enum.IsDefined(t))
        .Distinct()
        .ToArray();
}
