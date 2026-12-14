namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Well-known contract group identifiers for schema registry namespacing (ADR 0029).
/// </summary>
public static class ContractGroupNames
{
    public const string Submission = "submission";
    public const string QaIngest = "qa-ingest";
    public const string QaResults = "qa-results";

    public const string Default = Submission;

    public static string Normalise(string? group)
    {
        return !string.IsNullOrWhiteSpace(group)
            ? group.Trim().ToLowerInvariant()
            : Default;
    }
}
