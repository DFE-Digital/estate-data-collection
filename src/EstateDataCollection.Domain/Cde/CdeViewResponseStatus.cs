namespace EstateDataCollection.Domain.Cde;

/// <summary>
/// Outcome status returned by a CDE view query.
/// </summary>
public enum CdeViewResponseStatus
{
    Found,
    Empty,
    Unconfigured,
    Unavailable
}
