using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Common.Web.Security;

/// <summary>
/// Cached authorisation metadata extracted at startup from a function endpoint class and its
/// <c>[Function]</c> entry-point method.
/// </summary>
public sealed record EndpointAuthMetadata(
    string FunctionName,
    string EntryPoint,
    bool AllowAnonymous,
    IReadOnlyList<IReadOnlyList<string>> RoleRequirements,
    IReadOnlyList<IReadOnlyList<string>> ScopeRequirements,
    IReadOnlyList<IReadOnlyList<ActorType>>? ActorTypeRequirements = null,
    IReadOnlyList<IReadOnlyList<Type>>? ActorPolicyRequirements = null)
{
    public EndpointAuthMetadata(
        string FunctionName,
        string EntryPoint,
        bool AllowAnonymous,
        IReadOnlyList<IReadOnlyList<string>> RoleRequirements)
        : this(FunctionName, EntryPoint, AllowAnonymous, RoleRequirements, [], [], [])
    {
    }

    public IReadOnlyList<IReadOnlyList<ActorType>> EffectiveActorTypeRequirements =>
        ActorTypeRequirements ?? [];

    public IReadOnlyList<IReadOnlyList<Type>> EffectiveActorPolicyRequirements =>
        ActorPolicyRequirements ?? [];

    public static EndpointAuthMetadata DefaultProtected { get; } = new(
        FunctionName: string.Empty,
        EntryPoint: string.Empty,
        AllowAnonymous: false,
        RoleRequirements: [],
        ScopeRequirements: [],
        ActorTypeRequirements: [],
        ActorPolicyRequirements: []);

    public static EndpointAuthMetadata Anonymous { get; } = new(
        FunctionName: string.Empty,
        EntryPoint: string.Empty,
        AllowAnonymous: true,
        RoleRequirements: [],
        ScopeRequirements: [],
        ActorTypeRequirements: [],
        ActorPolicyRequirements: []);

    public static EndpointAuthMetadata RequireRole(params string[] roles)
    {
        var normalized = roles
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return normalized.Length == 0
            ? DefaultProtected
            : new EndpointAuthMetadata(
                FunctionName: string.Empty,
                EntryPoint: string.Empty,
                AllowAnonymous: false,
                RoleRequirements: [normalized],
                ScopeRequirements: [],
                ActorTypeRequirements: [],
                ActorPolicyRequirements: []);
    }

    public static EndpointAuthMetadata RequireScope(params string[] scopes)
    {
        var normalized = scopes
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return normalized.Length == 0
            ? DefaultProtected
            : new EndpointAuthMetadata(
                FunctionName: string.Empty,
                EntryPoint: string.Empty,
                AllowAnonymous: false,
                RoleRequirements: [],
                ScopeRequirements: [normalized],
                ActorTypeRequirements: [],
                ActorPolicyRequirements: []);
    }

    public static EndpointAuthMetadata RequireActorType(params ActorType[] actorTypes)
    {
        var filtered = actorTypes
            .Where(t => t != ActorType.Unknown && Enum.IsDefined(t))
            .Distinct()
            .ToArray();

        return filtered.Length == 0
            ? DefaultProtected
            : new EndpointAuthMetadata(
                FunctionName: string.Empty,
                EntryPoint: string.Empty,
                AllowAnonymous: false,
                RoleRequirements: [],
                ScopeRequirements: [],
                ActorTypeRequirements: [filtered],
                ActorPolicyRequirements: []);
    }

    public static EndpointAuthMetadata RequireActorPolicy(params Type[] policyTypes)
    {
        var filtered = policyTypes
            .Where(t => t is not null)
            .Distinct()
            .ToArray();

        return filtered.Length == 0
            ? DefaultProtected
            : new EndpointAuthMetadata(
                FunctionName: string.Empty,
                EntryPoint: string.Empty,
                AllowAnonymous: false,
                RoleRequirements: [],
                ScopeRequirements: [],
                ActorTypeRequirements: [],
                ActorPolicyRequirements: [filtered]);
    }
}
