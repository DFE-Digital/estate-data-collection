namespace EstateDataCollection.Application.Security.Targets;

/// <summary>
/// Resource target for schema/contract-scoped operations (such as creating a new session).
/// Automatically triggers <c>SchemaAccessSecurityGuard</c> to enforce organisation schema
/// and contract-group allowlists via the caller's <c>IActorPolicy</c>.
/// </summary>
public sealed record SchemaGuardTarget(string SchemaName) : SecurityGuardTarget
{
    public SchemaGuardTarget(string schemaName, string? contractGroup)
        : this(schemaName)
    {
        ContractGroup = contractGroup;
    }
}
