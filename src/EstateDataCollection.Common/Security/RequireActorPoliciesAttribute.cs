namespace EstateDataCollection.Common.Security;

/// <summary>
/// Declares one or more <c>IActorPolicy</c> implementation types permitted to invoke an endpoint,
/// execute a workflow step, or run a guarded use case (paralleling <c>ProviderRequirement</c>).
/// Passing multiple types in one attribute requires any one of them (OR);
/// applying multiple attributes requires all of them (AND).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequireActorPoliciesAttribute(params Type[] policyTypes) : Attribute
{
    public IReadOnlyList<Type> PolicyTypes { get; } = policyTypes
        .Where(t => t is not null)
        .Distinct()
        .ToArray();
}
