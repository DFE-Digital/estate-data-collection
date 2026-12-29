using EstateDataCollection.Application.Abstraction.Dialects;

namespace EstateDataCollection.Application.Validation.Dialects;

/// <summary>
/// Pure Null Object <see cref="IContractDialect"/> returned by <see cref="IContractDialectRegistry"/>
/// <c>Resolve*</c> methods when no registered dialect plugin matches (ADR 0030 / ADR 0035).
/// Implements zero optional capabilities (<c>IDialect*</c>), so all capability checks safely no-op.
/// </summary>
public sealed class NullContractDialect : ContractDialectBase
{
    public const string Id = "null";

    public static readonly NullContractDialect Instance = new();

    private NullContractDialect()
    {
    }

    public override string DialectId => Id;

    public override int Priority => int.MaxValue;

    public override string DisplayName => "None";

    public override string Version => "0.0.0";

    public override string Description => "Null Object fallback dialect for generic contracts with no active dialect plugin.";

    public override bool MatchesAttachments(DialectAttachmentBag? dialectAttachments) => false;
}

public static class NullContractDialectExtensions
{
    public static bool IsNullDialect(this IContractDialect? dialect) =>
        dialect is null or NullContractDialect;
}
