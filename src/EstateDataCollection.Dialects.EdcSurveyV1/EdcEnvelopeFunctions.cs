using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Dialects.EdcSurveyV1.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

/// <summary>
/// Built-in rule functions for the shared DfE EDC Survey Envelope v1.1.0 (<c>edc-envelope-v1</c>),
/// reused across Non-CCD, Pre-Survey, and future CCD-Core contracts.
/// </summary>
public static class EdcEnvelopeFunctions
{
    public const string Category = "edc-envelope-v1";

    private static readonly IReadOnlySet<string> CelOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cel" };

    public static IReadOnlyList<IBuiltInRuleFunction> CreateAll()
    {
        return
        [
            new EntityFunction(),
            new LevelFunction(),
            new QuestionFunction(),
            new ListValueFunction(),
            new ActiveListCodesFunction(),
            new ValueFieldsFunction(),
            new TagsCascadeFunction(),
            new ElementCatalogueCodesFunction(),
            new RecordExistsFunction(),
            new AnswerFunction(),
            new AnswersFunction(),
            new RefsFunction(),
            new AnswerAtFunction(),
            new LocationExistsFunction(),
            new RecordRefFunction(),
            new RecordKeyFunction(),
            new AnsweredCountFunction(),
            new CountEvidenceFunction(),
            new UnitFunction(),
            new ExclusiveSelectedFunction(),
            new UniqueAcrossFunction()
        ];
    }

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