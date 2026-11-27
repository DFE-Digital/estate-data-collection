namespace EstateDataCollection.Common.Web.Security;

/// <summary>
/// Parameters controlling OIDC/JWKS discovery and JWT claim validation for a Function host or route scope.
/// </summary>
public sealed record JwtValidationOptions
{
    public string? Issuer { get; init; }
    public IReadOnlyList<string> ValidIssuers { get; init; } = [];
    public string? Audience { get; init; }
    public IReadOnlyList<string> ValidAudiences { get; init; } = [];
    public string? OidcDiscoveryUrl { get; init; }
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];
    public IReadOnlyList<string> RequiredRoles { get; init; } = [];
    public IReadOnlyList<string> AllowedTenantIds { get; init; } = [];
    public int ClockSkewSeconds { get; init; } = 60;
    public bool RequireHttpsMetadata { get; init; } = true;

    public IReadOnlyList<string> GetAllValidIssuers()
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(Issuer))
        {
            list.Add(Issuer.Trim());
        }

        foreach (var item in ValidIssuers)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                list.Add(item.Trim());
            }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyList<string> GetAllValidAudiences()
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(Audience))
        {
            list.Add(Audience.Trim());
        }

        foreach (var item in ValidAudiences)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                list.Add(item.Trim());
            }
        }

        return list.Distinct(StringComparer.Ordinal).ToArray();
    }
}
