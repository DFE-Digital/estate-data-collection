using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Dialects.EdcSurveyV1.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

/// <summary>
/// Shared constants and context helpers for built-in rule functions of DfE's EDC Survey Envelope v1.1.0
/// (<c>edc-envelope-v1</c>), reused across Non-CCD, Pre-Survey, and future CCD-Core contracts.
/// Concrete <see cref="IBuiltInRuleFunction"/> implementations in <c>Functions/</c> are discovered
/// automatically via assembly-anchored dialect registration.
/// </summary>
public static class EdcEnvelopeFunctions
{
    public const string Category = "edc-envelope-v1";

    private static readonly IReadOnlySet<string> CelOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cel" };

    internal static IReadOnlySet<string> CelOnlyEngines
    {
        get { return CelOnly; }
    }

    internal static EdcSubmissionIndex? TryGetIndex(RuleFunctionExecutionContext? context)
    {
        return context is not null && context.TryGetState<EdcSubmissionIndex>(EdcSubmissionIndex.StateKey, out var idx)
            ? idx
            : null;
    }
}
