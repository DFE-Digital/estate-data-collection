namespace EstateDataCollection.Common.Security;

/// <summary>
/// Declares one or more OAuth 2.0 delegated scopes (<c>scp</c> / <c>scope</c>) required to invoke
/// a function endpoint when authenticated with an OAuth 2.0 Bearer token. Passing multiple scopes in
/// one attribute requires any one of them (OR); applying multiple attributes requires all of them (AND).
/// Overridden by <c>[AllowAnonymous]</c> on a more specific class or <c>[Function]</c> method.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequireScopesAttribute(params string[] scopes) : Attribute
{
    public IReadOnlyList<string> Scopes { get; } = scopes
        .Where(s => !string.IsNullOrWhiteSpace(s))
        .Select(s => s.Trim())
        .Distinct(StringComparer.Ordinal)
        .ToArray();
}
