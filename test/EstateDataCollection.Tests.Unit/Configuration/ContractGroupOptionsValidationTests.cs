using AwesomeAssertions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Configuration;

public sealed class ContractGroupOptionsValidationTests
{
    private readonly ContractGroupOptionsPostConfigure _postConfigure = new();
    private readonly ContractGroupOptionsValidator _validator = new();

    [Fact]
    public void PostConfigure_Should_Normalise_DefaultGroup_And_Populate_Blank_Profile_Name_Without_Overwriting_Explicit_Name()
    {
        // Arrange
        var options = new ContractGroupOptions
        {
            DefaultGroup = "  Internal-Governed  ",
            Groups = new Dictionary<string, ContractGroupProfile>(StringComparer.OrdinalIgnoreCase)
            {
                ["  Custom-Team  "] = new()
                {
                    Name = "   "
                },
                ["submission"] = new()
                {
                    Name = "Submission"
                },
                [TestContractGroups.InternalGoverned] = new()
                {
                    Name = "mismatched-explicit-name"
                }
            }
        };

        // Act
        _postConfigure.PostConfigure(name: null, options);

        // Assert
        options.DefaultGroup.Should().Be(TestContractGroups.InternalGoverned);
        options.Groups["  Custom-Team  "].Name.Should().Be("custom-team");
        options.Groups["submission"].Name.Should().Be("Submission", "matching explicit names must not be overwritten");
        options.Groups[TestContractGroups.InternalGoverned].Name.Should().Be("mismatched-explicit-name", "explicit names must remain untouched so validation catches mismatches");
    }

    [Fact]
    public void PostConfigure_Should_Preserve_Blank_DefaultGroup_So_Validator_Can_Reject_It()
    {
        // Arrange
        var options = new ContractGroupOptions
        {
            DefaultGroup = "   "
        };

        // Act
        _postConfigure.PostConfigure(name: null, options);
        var validation = _validator.Validate(name: null, options);

        // Assert
        options.DefaultGroup.Should().Be("   ");
        validation.Failed.Should().BeTrue();
        validation.Failures.Should().Contain(f => f.Contains("DefaultGroup", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_Should_Fail_When_DefaultGroup_Is_Empty_Or_Whitespace(string defaultGroup)
    {
        // Arrange
        var options = new ContractGroupOptions
        {
            DefaultGroup = defaultGroup
        };

        // Act
        var result = _validator.Validate(name: null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.Failures.Should().ContainSingle(f => f.Contains("ContractGroups:DefaultGroup", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_Should_Fail_When_Explicit_NonEmpty_Profile_Name_Mismatches_Dictionary_Key()
    {
        // Arrange
        var options = new ContractGroupOptions();
        options.Groups[TestContractGroups.InternalGoverned] = new ContractGroupProfile
        {
            Name = TestContractGroups.InternalRapid
        };

        // Act
        var result = _validator.Validate(name: null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f =>
            f.Contains($"ContractGroups:Groups:{TestContractGroups.InternalGoverned}:Name", StringComparison.Ordinal) &&
            f.Contains("does not match dictionary key", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_Should_Fail_On_Undefined_Enum_Values_In_SchemaUpdatePolicy()
    {
        // Arrange
        var options = new ContractGroupOptions();
        options.Groups["bad-policy"] = new ContractGroupProfile
        {
            Name = "bad-policy",
            UpdatePolicy = new SchemaUpdatePolicy
            {
                InitialVersion = (SchemaIngestionAction)901,
                Patch = (SchemaIngestionAction)902,
                Minor = (SchemaIngestionAction)903,
                Major = (SchemaIngestionAction)904,
                SameOrLower = (SchemaIngestionAction)905,
                MissingEffectiveDate = (MissingEffectiveDatePolicy)906,
                ExistingActiveVersion = (ActiveVersionConflictPolicy)907,
                InFlightPinning = (InFlightPinningStrategy)908
            }
        };

        // Act
        var result = _validator.Validate(name: null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:InitialVersion", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:Patch", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:Minor", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:Major", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:SameOrLower", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:MissingEffectiveDate", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:ExistingActiveVersion", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("UpdatePolicy:InFlightPinning", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_Should_Fail_On_Undefined_Enum_Values_In_ContractAnalyserProfile()
    {
        // Arrange
        var options = new ContractGroupOptions();
        options.Groups["bad-analyser"] = new ContractGroupProfile
        {
            Name = "bad-analyser",
            AnalyserProfile = new ContractAnalyserProfile
            {
                IdentifierAlignment = (AnalyserCheckSeverity)801,
                RuleFieldExistence = (AnalyserCheckSeverity)802,
                RuleFieldCasing = (AnalyserCheckSeverity)803,
                RuleTargetPaths = (AnalyserCheckSeverity)804,
                RuleDependencies = (AnalyserCheckSeverity)805,
                EnumLiterals = (AnalyserCheckSeverity)806,
                ThresholdInversions = (AnalyserCheckSeverity)807,
                RequiredVsOptionalConflicts = (AnalyserCheckSeverity)808,
                DisabledStepAmbientReferences = (AnalyserCheckSeverity)809
            }
        };

        // Act
        var result = _validator.Validate(name: null, options);

        // Assert
        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:IdentifierAlignment", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:RuleFieldExistence", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:RuleFieldCasing", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:RuleTargetPaths", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:RuleDependencies", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:EnumLiterals", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:ThresholdInversions", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:RequiredVsOptionalConflicts", StringComparison.Ordinal));
        result.Failures.Should().Contain(f => f.Contains("AnalyserProfile:DisabledStepAmbientReferences", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_Should_Succeed_On_Default_Configuration()
    {
        // Arrange
        var options = new ContractGroupOptions();
        _postConfigure.PostConfigure(name: null, options);

        // Act
        var result = _validator.Validate(name: null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validator_Should_Succeed_On_Valid_Custom_Group_Configuration()
    {
        // Arrange
        var options = new ContractGroupOptions
        {
            DefaultGroup = "  School-Data  "
        };
        options.Groups["school-data"] = new ContractGroupProfile
        {
            Name = "",
            StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["cde-view-enrichment"] = true
            },
            AnalyserProfile = ContractAnalyserProfile.CreateSubmissionDefault(),
            UpdatePolicy = TestContractGroups.CreateInternalGovernedUpdatePolicy()
        };
        options.Groups["partner-feed"] = new ContractGroupProfile
        {
            Name = "PARTNER-FEED",
            AnalyserProfile = ContractAnalyserProfile.CreateInternalContractDefault(),
            UpdatePolicy = TestContractGroups.CreateInternalRapidUpdatePolicy()
        };

        _postConfigure.PostConfigure(name: null, options);

        // Act
        var result = _validator.Validate(name: null, options);

        // Assert
        result.Succeeded.Should().BeTrue();
        options.DefaultGroup.Should().Be("school-data");
        options.Groups["school-data"].Name.Should().Be("school-data");
        options.Groups["partner-feed"].Name.Should().Be("PARTNER-FEED");
    }
}
