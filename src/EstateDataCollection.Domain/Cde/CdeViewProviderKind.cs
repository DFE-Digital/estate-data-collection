namespace EstateDataCollection.Domain.Cde;

/// <summary>
/// Selects which <c>ICdeViewProvider</c> implementation is registered in the host.
/// </summary>
public enum CdeViewProviderKind
{
    Null,
    BlobStatic,
    Composite
}
