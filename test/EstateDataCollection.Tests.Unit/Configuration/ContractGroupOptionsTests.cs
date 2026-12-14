using AwesomeAssertions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Configuration;

public sealed class ContractGroupOptionsTests
{
    [Fact]
    public void ResolveProfile_Should_Assign_Normalised_Name_To_Custom_Group_Without_Mutating_Configuration()
    {
        // Arrange
        var configuredProfile = new ContractGroupProfile
        {
            PermissionPolicy = "SchoolDataOperators"
        };
        var options = new ContractGroupOptions();
        options.Groups["School-Data"] = configuredProfile;

        // Act
        var resolved = options.ResolveProfile("  SCHOOL-DATA  ");

        // Assert
        resolved.Name.Should().Be("school-data");
        resolved.PermissionPolicy.Should().Be("SchoolDataOperators");
        configuredProfile.Name.Should().BeEmpty("ResolveProfile must not mutate shared singleton configuration");
    }

    [Fact]
    public void ResolveProfile_Should_Return_Existing_Named_Profile_Unchanged()
    {
        // Arrange
        var configuredProfile = new ContractGroupProfile { Name = "custom-name" };
        var options = new ContractGroupOptions();
        options.Groups["custom"] = configuredProfile;

        // Act
        var resolved = options.ResolveProfile("custom");

        // Assert
        resolved.Should().BeSameAs(configuredProfile);
        resolved.Name.Should().Be("custom-name");
    }

    [Fact]
    public void ResolveProfile_Unknown_Group_Should_Return_Submission_Style_Fallback()
    {
        // Arrange
        var options = new ContractGroupOptions();

        // Act
        var resolved = options.ResolveProfile("not-configured");

        // Assert
        resolved.Name.Should().Be("not-configured");
        resolved.PermissionPolicy.Should().BeNull();
        resolved.StepDefaults.Should().NotBeNull();
        resolved.AnalyserProfile.Should().NotBeNull();
        resolved.UpdatePolicy.Should().NotBeNull();
    }

    [Fact]
    public void ResolveProfile_Null_Or_Blank_Should_Use_Configured_Default_Group()
    {
        // Arrange
        var options = TestContractGroups.CreateOptionsWithInternalGroups();
        options.DefaultGroup = TestContractGroups.InternalRapid;

        // Act
        var resolved = options.ResolveProfile(null);

        // Assert
        resolved.Name.Should().Be(TestContractGroups.InternalRapid);
        resolved.AnalyserProfile.IdentifierAlignment.Should().Be(AnalyserCheckSeverity.Off);
    }
}
