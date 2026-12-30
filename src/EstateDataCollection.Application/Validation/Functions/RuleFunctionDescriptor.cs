namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Engine-agnostic metadata describing a registered custom rule function.
/// </summary>
public sealed record RuleFunctionDescriptor(
    string Name,
    string Category,
    int MinArity,
    int MaxArity,
    IReadOnlyList<string> ParameterNames,
    string Description,
    IReadOnlySet<string>? SupportedEngines = null)
{
    public bool SupportsEngine(string engineName)
    {
        if (SupportedEngines is null || SupportedEngines.Count == 0)
        {
            return true;
        }

        return SupportedEngines.Contains(engineName, StringComparer.OrdinalIgnoreCase);
    }
}
