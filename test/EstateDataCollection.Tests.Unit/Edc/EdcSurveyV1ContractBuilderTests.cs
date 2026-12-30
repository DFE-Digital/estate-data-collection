using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Common.Extensions;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Edc;

public sealed class EdcSurveyV1ContractBuilderTests
{
    [Fact]
    public void NonCcd_BuildPair_AutoComputesMatchingReferenceDataSha256()
    {
        var (contractYaml, refDataYaml) = EdcSurveyV1ContractBuilder.NonCcd()
            .WithFilePolicy(enabled: true)
            .WithReferenceData(r => r
                .AddScheme("CDR", "Condition Data")
                .AddElement("EL-001", name: "Roof", scheme: "CDR"))
            .BuildPair();

        var parser = EdcTestDataLoader.CreateParser();
        var parsedContract = parser.Parse(contractYaml).ShouldSucceed();
        var parsedRef = parser.ParseReferenceData(refDataYaml).ShouldSucceed();

        var edc = parsedContract.DialectAttachments.GetEdcContract();
        var refData = parsedRef.GetEdcReferenceData();

        edc.Should().NotBeNull();
        refData.Should().NotBeNull();
        edc!.ReferenceData!.Sha256.Should().Be(refData!.RawSha256);
        parsedContract.FilePolicy.Should().NotBeNull();
        parsedContract.FilePolicy!.Enabled.Should().BeTrue();
        refData.ElementCatalogueElements.Should().ContainSingle(e => e.Code == "EL-001");
    }

    [Fact]
    public void FocusedInlineDefect_OptionalQuestionWithLeakedVrMand_IsFlaggedByAnalyser()
    {
        var yaml = EdcSurveyV1ContractBuilder.NonCcd()
            .AddQuestion("Q-DEF01", q => q
                .Placement("QP-DEF01", sectionId: "NC-01", order: 90, fieldRef: "NC-01.90")
                .Text("Optional question with leaked VR-MAND rule")
                .Optional()
                .AddRule("RA-DEF01", "VR-MAND", r => r
                    .Type("MANDATORY")
                    .Cel("notBlank(answer('Q-DEF01'))")
                    .Message("Optional question leaked VR-MAND")))
            .BuildYaml();

        var parser = EdcTestDataLoader.CreateParser();
        var parsed = parser.Parse(yaml).ShouldSucceed();
        var analyser = EdcTestDataLoader.CreateConsistencyAnalyser();

        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: parsed.GeneratedSchemaJson,
            Rules: parsed.ExtractedRules)
        {
            DialectAttachments = parsed.DialectAttachments
        });

        report.Warnings.Should().Contain(f =>
            GetCheck(f) == EdcAnalyserCheckKeys.MandatoryRuleConflict &&
            (f.Path ?? string.Empty).Contains("QP-DEF01", StringComparison.Ordinal));
    }

    [Fact]
    public void TamperedReferenceDataSha256_IsFlaggedByAnalyser()
    {
        const string tamperedHash = "0000000000000000000000000000000000000000000000000000000000000000";
        var (contractYaml, refDataYaml) = EdcSurveyV1ContractBuilder.NonCcd()
            .WithReferenceDataSha256(tamperedHash)
            .BuildPair();

        var parser = EdcTestDataLoader.CreateParser();
        var parsed = parser.Parse(contractYaml).ShouldSucceed();
        var refAttachments = parser.ParseReferenceData(refDataYaml).ShouldSucceed();
        var analyser = EdcTestDataLoader.CreateConsistencyAnalyser();

        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: parsed.GeneratedSchemaJson,
            Rules: parsed.ExtractedRules)
        {
            DialectAttachments = DialectAttachmentBag.Merge(parsed.DialectAttachments, refAttachments)
        });

        report.Errors.Should().Contain(f => GetCheck(f) == EdcAnalyserCheckKeys.ReferenceDataIntegrity);
    }

    [Fact]
    public void MinimalPreset_BuildsValidStandaloneContract_AndSupportsMutators()
    {
        var yaml = EdcSurveyV1ContractBuilder.Minimal()
            .WithContractId("edc-minimal-custom")
            .UpdateQuestion("Q-NC001", q => q.Text("Updated Establishment Name"))
            .AddQuestion("Q-NC002", q => q
                .Placement("QP-NC002", "NC-01", 2)
                .Text("Optional notes")
                .AnswerType("LONG_TEXT")
                .Optional())
            .AddExtraCustomProperty("customFlag", true)
            .BuildYaml();

        var parser = EdcTestDataLoader.CreateParser();
        var parsed = parser.Parse(yaml).ShouldSucceed();
        var edc = parsed.DialectAttachments.GetEdcContract();

        parsed.ContractId.Should().Be("edc-minimal-custom");
        edc.Should().NotBeNull();
        edc!.Questions.Should().HaveCount(2);
        edc.Questions[0].Text.Should().Be("Updated Establishment Name");
        edc.Questions[1].ValueField.Should().Be("valueText");
        edc.Envelope.AnswerValueField.Should().ContainKey("DERIVED");
        edc.Envelope.AnswerValueField["DERIVED"].Should().BeNull();
        yaml.Should().Contain("DERIVED: null");
    }

    [Fact]
    public void RemoveQuestion_And_ScalarQuoting_PreserveExactYamlSemantics()
    {
        var builder = EdcSurveyV1ContractBuilder.NonCcd()
            .RemoveQuestion("Q-NC022");

        var spec = builder.BuildSpec();
        spec.Questions.Should().NotContain(q => q.QuestionId == "Q-NC022");

        var yaml = builder.BuildYaml();
        yaml.Should().Contain("code: \"YES\"");
        yaml.Should().Contain("code: \"NO\"");
        yaml.Should().Contain("mandatory: \"Y\"");
        yaml.Should().Contain("mandatory: \"N\"");
        yaml.Should().Contain("values: []");
    }

    private static string? GetCheck(ValidationMessage message) =>
        message.Metadata is not null && message.Metadata.TryGetValue("check", out var v)
            ? v?.ToString()
            : null;
}
