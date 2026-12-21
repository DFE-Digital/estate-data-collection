using System.Net;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.AzureFunctions.Admin.Helpers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace EstateDataCollection.Tests.Unit.AdminUi;

public sealed class FilePolicyWorkbenchAndScheduleAuthoringTests
{
    private static RazorComponentRenderer CreateRenderer()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new RazorComponentRenderer(services, NullLoggerFactory.Instance);
    }

    private static AdminPageMeta CreateMeta(string title = "Test Page", string activeNav = "workbench") =>
        new(Title: title, ActiveNav: activeNav, SignedInUser: "jane.doe@education.gov.uk", AppVersion: "2026.12.1");

    private static FormCollection BuildForm(Dictionary<string, string> values) =>
        new(values.ToDictionary(kv => kv.Key, kv => new StringValues(kv.Value)));

    [Fact]
    public void WorkbenchFormParser_ParseFilePolicy_Should_Return_Null_When_Default_Or_Omitted()
    {
        var errors = new List<ValidationError>();

        var omitted = WorkbenchFormParser.ParseFilePolicy(BuildForm([]), errors);
        var explicitDefault = WorkbenchFormParser.ParseFilePolicy(
            BuildForm(new Dictionary<string, string>
            {
                ["filePolicyMode"] = "default",
                ["filePolicyMaxFileSizeMb"] = "not-a-number"
            }),
            errors);

        omitted.Should().BeNull();
        explicitDefault.Should().BeNull();
        errors.Should().BeEmpty();
    }

    [Fact]
    public void WorkbenchFormParser_ParseFilePolicy_Should_Return_Disabled_Policy_When_Mode_Is_Disabled()
    {
        var errors = new List<ValidationError>();
        var form = BuildForm(new Dictionary<string, string>
        {
            ["filePolicyMode"] = "disabled"
        });

        var policy = WorkbenchFormParser.ParseFilePolicy(form, errors);

        errors.Should().BeEmpty();
        policy.Should().NotBeNull();
        policy!.Enabled.Should().BeFalse();
        policy.AllowedExtensions.Should().BeNull();
    }

    [Fact]
    public void WorkbenchFormParser_ParseFilePolicy_Should_Parse_Enabled_Policy_With_Extensions_Limits_Policies_Gps_And_Categories()
    {
        var errors = new List<ValidationError>();
        var form = BuildForm(new Dictionary<string, string>
        {
            ["filePolicyMode"] = "enabled",
            ["filePolicyAllowedExtensions"] = "pdf, .JPG; png .pdf",
            ["filePolicyMaxFileSizeMb"] = "15",
            ["filePolicyMaxSubmissionTotalSizeMb"] = "120",
            ["filePolicyMaxFilesPerSubmission"] = "25",
            ["filePolicyUnsafeFinalisationPolicy"] = "BlockUntilDismissed",
            ["filePolicyInvalidFinalisationPolicy"] = "AllowAutoDeleted",
            ["filePolicyExtractGpsCoordinates"] = "true",
            ["filePolicyCategoriesJson"] = """
                [
                  {
                    "name": "site-photo",
                    "description": "Exterior site photos",
                    "allowedExtensions": ["jpg", ".PNG"],
                    "maxFileSizeMb": 10,
                    "minFiles": 1,
                    "maxFiles": 8,
                    "required": true
                  }
                ]
                """
        });

        var policy = WorkbenchFormParser.ParseFilePolicy(form, errors);

        errors.Should().BeEmpty();
        policy.Should().NotBeNull();
        policy!.Enabled.Should().BeTrue();
        policy.AllowedExtensions.Should().BeEquivalentTo([".pdf", ".jpg", ".png"]);
        policy.MaxFileSizeMb.Should().Be(15);
        policy.MaxSubmissionTotalSizeMb.Should().Be(120);
        policy.MaxFilesPerSubmission.Should().Be(25);
        policy.UnsafeFileFinalisationPolicy.Should().Be(RejectedFileFinalisationPolicy.BlockUntilDismissed);
        policy.InvalidFileFinalisationPolicy.Should().Be(RejectedFileFinalisationPolicy.AllowAutoDeleted);
        policy.ExtractGpsCoordinates.Should().BeTrue();
        policy.Categories.Should().ContainSingle();
        policy.Categories![0].Name.Should().Be("site-photo");
        policy.Categories[0].AllowedExtensions.Should().BeEquivalentTo([".jpg", ".png"]);
        policy.Categories[0].MinFiles.Should().Be(1);
        policy.Categories[0].MaxFiles.Should().Be(8);
        policy.Categories[0].Required.Should().BeTrue();
    }

    [Fact]
    public void WorkbenchFormParser_ParseFilePolicy_Should_Report_Validation_Errors_For_Invalid_Inputs()
    {
        var errors = new List<ValidationError>();
        var form = BuildForm(new Dictionary<string, string>
        {
            ["filePolicyMode"] = "enabled",
            ["filePolicyAllowedExtensions"] = "*.exe",
            ["filePolicyMaxFileSizeMb"] = "0",
            ["filePolicyMaxSubmissionTotalSizeMb"] = "abc",
            ["filePolicyMaxFilesPerSubmission"] = "-2",
            ["filePolicyUnsafeFinalisationPolicy"] = "IgnoreAll",
            ["filePolicyInvalidFinalisationPolicy"] = "Nope",
            ["filePolicyCategoriesJson"] = """{"name":"not-an-array"}"""
        });

        _ = WorkbenchFormParser.ParseFilePolicy(form, errors);

        errors.Select(e => e.PropertyPath).Should().Contain("filePolicyMaxFileSizeMb");
        errors.Select(e => e.PropertyPath).Should().Contain("filePolicyMaxSubmissionTotalSizeMb");
        errors.Select(e => e.PropertyPath).Should().Contain("filePolicyMaxFilesPerSubmission");
        errors.Select(e => e.PropertyPath).Should().Contain("filePolicyUnsafeFinalisationPolicy");
        errors.Select(e => e.PropertyPath).Should().Contain("filePolicyInvalidFinalisationPolicy");
        errors.Select(e => e.PropertyPath).Should().Contain("filePolicyCategoriesJson");
        errors.Select(e => e.PropertyPath).Should().Contain("filePolicy.allowedExtensions");
    }

    [Fact]
    public void WorkbenchFormParser_Parse_Should_Reject_MaxFileSize_Exceeding_MaxSubmissionTotalSize()
    {
        var form = BuildForm(new Dictionary<string, string>
        {
            ["inputMode"] = "json",
            ["schemaName"] = "school-files",
            ["version"] = "1",
            ["schemaJson"] = """{"type":"object","properties":{"urn":{"type":"integer"}}}""",
            ["identifierMode"] = "none",
            ["filePolicyMode"] = "enabled",
            ["filePolicyMaxFileSizeMb"] = "60",
            ["filePolicyMaxSubmissionTotalSizeMb"] = "20"
        });

        var result = WorkbenchFormParser.Parse(form, requireSchemaIdentity: true);

        result.IsFailure.Should().BeTrue();
        result.Error.ValidationErrors.Should().Contain(e => e.PropertyPath == "filePolicy.maxFileSizeMb");
    }

    [Fact]
    public void WorkbenchFormParser_Parse_Should_Populate_FilePolicy_And_RoundTrip_Into_ViewModel()
    {
        var form = BuildForm(new Dictionary<string, string>
        {
            ["inputMode"] = "json",
            ["schemaName"] = "school-files",
            ["version"] = "1",
            ["schemaJson"] = """{"type":"object","properties":{"urn":{"type":"integer"}}}""",
            ["identifierMode"] = "none",
            ["filePolicyMode"] = "enabled",
            ["filePolicyAllowedExtensions"] = ".pdf, .png",
            ["filePolicyMaxFileSizeMb"] = "20",
            ["filePolicyMaxFilesPerSubmission"] = "5"
        });

        var result = WorkbenchFormParser.Parse(form, requireSchemaIdentity: true);

        result.IsSuccess.Should().BeTrue();
        result.Value.FilePolicy.Should().NotBeNull();
        result.Value.FilePolicy!.Enabled.Should().BeTrue();
        result.Value.FilePolicy.AllowedExtensions.Should().BeEquivalentTo([".pdf", ".png"]);
        result.Value.FilePolicy.MaxFileSizeMb.Should().Be(20);
        result.Value.FilePolicy.MaxFilesPerSubmission.Should().Be(5);

        var vm = result.Value.ToViewModel(CreateMeta());
        vm.FilePolicyConfig.IsEnabled.Should().BeTrue();
        vm.FilePolicyConfig.AllowedExtensionsInput.Should().Be(".pdf, .png");
        vm.FilePolicyConfig.MaxFileSizeMbInput.Should().Be("20");
        vm.FilePolicyConfig.MaxFilesPerSubmissionInput.Should().Be("5");
    }

    [Fact]
    public async Task WorkbenchPage_And_ScheduleSchemaPage_Should_Render_FilePolicyFieldset_From_Domain_Policy()
    {
        var renderer = CreateRenderer();
        var domainPolicy = new SchemaFilePolicy
        {
            Enabled = true,
            AllowedExtensions = [".pdf", ".jpg"],
            MaxFileSizeMb = 12,
            MaxSubmissionTotalSizeMb = 80,
            MaxFilesPerSubmission = 10,
            UnsafeFileFinalisationPolicy = RejectedFileFinalisationPolicy.BlockUntilDismissed,
            InvalidFileFinalisationPolicy = RejectedFileFinalisationPolicy.AllowAutoDeleted,
            ExtractGpsCoordinates = true,
            Categories =
            [
                new SchemaFileCategoryPolicy
                {
                    Name = "floor-plan",
                    AllowedExtensions = [".pdf"],
                    MaxFiles = 3
                }
            ]
        };

        var formValues = FilePolicyFormValues.FromDomain(domainPolicy);

        var workbenchHtml = await renderer.RenderComponentAsync<WorkbenchPage>(new Dictionary<string, object?>
        {
            ["Model"] = new WorkbenchViewModel(CreateMeta("Contract Workbench", "workbench"), FilePolicyForm: formValues)
        });
        var scheduleHtml = await renderer.RenderComponentAsync<ScheduleSchemaPage>(new Dictionary<string, object?>
        {
            ["Model"] = new ScheduleSchemaViewModel(
                Page: CreateMeta("Schedule", "schemas"),
                SchemaName: "estate-return",
                Version: 2,
                Detail: null,
                FilePolicyForm: formValues)
        });

        foreach (var rawHtml in new[] { workbenchHtml, scheduleHtml })
        {
            var decoded = WebUtility.HtmlDecode(rawHtml);
            decoded.Should().Contain("Binary File Attachment Policy");
            decoded.Should().Contain("id=\"filePolicyMode-enabled\"");
            decoded.Should().Contain("value=\".pdf, .jpg\"");
            decoded.Should().Contain("id=\"filePolicyMaxFileSizeMb\"");
            decoded.Should().Contain("value=\"12\"");
            decoded.Should().Contain("id=\"filePolicyMaxSubmissionTotalSizeMb\"");
            decoded.Should().Contain("value=\"80\"");
            decoded.Should().Contain("id=\"filePolicyMaxFilesPerSubmission\"");
            decoded.Should().Contain("value=\"10\"");
            decoded.Should().Contain("floor-plan");
            decoded.Should().Contain("id=\"filePolicyExtractGpsCoordinates\"");
            decoded.Should().NotContain("Platform default");
        }
    }
}
