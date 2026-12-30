using AwesomeAssertions;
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
}
