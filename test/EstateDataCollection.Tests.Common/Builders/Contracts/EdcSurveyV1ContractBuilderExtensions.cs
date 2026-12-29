namespace EstateDataCollection.Tests.Common.Builders.Contracts;

/// <summary>
/// Reusable scenario extension methods for <see cref="EdcSurveyV1ContractBuilder"/>
/// composed purely from the fluent builder API with zero duplicated YAML.
/// </summary>
public static class EdcSurveyV1ContractBuilderExtensions
{
    /// <summary>
    /// Appends the full draft-defect scenario (oversized refData codes, missing exclusive metadata,
    /// optional question with leaked <c>VR-MAND</c>, <c>format</c>/<c>VR-MAXLEN</c> max-length
    /// conflict, singular <c>answer()</c> on an <c>allowMultiple</c> question, and
    /// <c>exclusiveSelected()</c> against a list with no explicit <c>exclusive</c> flag).
    /// </summary>
    public static EdcSurveyV1ContractBuilder WithDraftDefects(this EdcSurveyV1ContractBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder
            .AddRefDataList("DEFECT_OVERSIZED_LIST", l => l
                .Name("Oversized Code Defect List")
                .Kind("ANSWER")
                .AddValue("THIS_SINGLE_CODE_INTENTIONALLY_EXCEEDS_THE_64_CHARACTER_ENVELOPE_PATTERN_LIMIT_01", "Oversized Code 1")
                .AddValue("THIS_SINGLE_CODE_INTENTIONALLY_EXCEEDS_THE_64_CHARACTER_ENVELOPE_PATTERN_LIMIT_02", "Oversized Code 2"))
            .AddRefDataList("DEFECT_MULTI_NO_EXCLUSIVE", l => l
                .Name("Multi Select Without Explicit Exclusive Flag")
                .Kind("ANSWER")
                .AddValue("OPT_A", "Option A")
                .AddValue("NONE", "None of the above"))
            .AddQuestion("Q-DEF01", q => q
                .Placement("QP-DEF01", sectionId: "NC-01", order: 90, fieldRef: "NC-01.90")
                .Text("Optional question with leaked VR-MAND rule")
                .AnswerType("TEXT")
                .Optional()
                .AddRule("RA-DEF01", "VR-MAND", r => r
                    .Name("Leaked mandatory rule")
                    .Type("MANDATORY")
                    .Cel("notBlank(answer('Q-DEF01'))")
                    .Message("Optional question leaked VR-MAND")))
            .AddQuestion("Q-DEF02", q => q
                .Placement("QP-DEF02", sectionId: "NC-01", order: 91, fieldRef: "NC-01.91")
                .Text("Text question with format max 1000 vs VR-MAXLEN 750")
                .AnswerType("LONG_TEXT")
                .Format("Max 1000 characters")
                .Optional()
                .AddRule("RA-DEF02", "VR-MAXLEN", r => r
                    .Name("Max length mismatch")
                    .Type("FORMAT")
                    .Cel("size(answer('Q-DEF02')) <= 750")
                    .Parameter("max", "750")
                    .Message("Must be at most 750 characters")))
            .AddQuestion("Q-DEF03", q => q
                .Placement("QP-DEF03", sectionId: "NC-01", order: 92, fieldRef: "NC-01.92")
                .Text("Multi-answer question using singular answer()")
                .AnswerType("TEXT")
                .AllowMultiple()
                .Optional()
                .AddRule("RA-DEF03", "VR-MAXLEN", r => r
                    .Name("Singular answer on allowMultiple")
                    .Type("FORMAT")
                    .Cel("size(answer('Q-DEF03')) <= 100")
                    .Message("Singular answer used on multi-answer question")))
            .AddQuestion("Q-DEF04", q => q
                .Placement("QP-DEF04", sectionId: "NC-01", order: 93, fieldRef: "NC-01.93")
                .Text("Multi-select with exclusiveSelected() but no exclusive flag")
                .AnswerType("MULTI_SELECT")
                .AnswerList("DEFECT_MULTI_NO_EXCLUSIVE")
                .Optional()
                .AddRule("RA-DEF04", "VR-EXCL", r => r
                    .Name("Exclusive check")
                    .Type("CROSS_FIELD")
                    .Cel("!exclusiveSelected(answer('Q-DEF04')) || count(answer('Q-DEF04')) == 1")
                    .Message("Exclusive option cannot be combined")));
    }
}
