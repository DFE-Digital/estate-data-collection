namespace EstateDataCollection.Common.Web.Security;

/// <summary>
/// Cached authorization metadata extracted at startup from a function endpoint class and its
/// <c>[Function]</c> entry-point method.
/// </summary>
public sealed record EndpointAuthMetadata(
    string FunctionName,
    string EntryPoint,
    bool AllowAnonymous,
    IReadOnlyList<IReadOnlyList<string>> RoleRequirements,
    IReadOnlyList<IReadOnlyList<string>> ScopeRequirements)
{
    public EndpointAuthMetadata(
        string FunctionName,
        string EntryPoint,
        bool AllowAnonymous,
        IReadOnlyList<IReadOnlyList<string>> RoleRequirements)
        : this(FunctionName, EntryPoint, AllowAnonymous, RoleRequirements, [])
    {
    }

    public static EndpointAuthMetadata DefaultProtected { get; } = new(
        FunctionName: string.Empty,
        EntryPoint: string.Empty,
        AllowAnonymous: false,
        RoleRequirements: [],
        ScopeRequirements: []);

    public static EndpointAuthMetadata Anonymous { get; } = new(
        FunctionName: string.Empty,
        EntryPoint: string.Empty,
        AllowAnonymous: true,
        RoleRequirements: [],
        ScopeRequirements: []);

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
                ScopeRequirements: []);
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
                ScopeRequirements: [normalized]);
    }
}
