using AwesomeAssertions;
using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Persistence.Files;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Files;

public class FileManagementOptionsAndPolicyTests
{
    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void FileManagementOptionsValidator_Should_Accept_Default_Options()
    {
        var validator = new FileManagementOptionsValidator();

        var result = validator.Validate(null, new FileManagementOptions());

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(".exe")]
    [InlineData(".xlsm")]
    [InlineData(".docm")]
    [InlineData(".svg")]
    [InlineData(".zip")]
    public void FileManagementOptionsValidator_Should_Reject_AlwaysDenied_Extensions_In_AllowedFileTypes(string ext)
    {
        var validator = new FileManagementOptionsValidator();
        var options = new FileManagementOptions
        {
            AllowedFileTypes = new Dictionary<string, string[]>
            {
                [ext] = ["application/octet-stream"]
            }
        };

        var result = validator.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(f => f.Contains(ext, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FileManagementOptionsValidator_Should_Reject_Inconsistent_Limits()
    {
        var validator = new FileManagementOptionsValidator();
        var options = new FileManagementOptions
        {
            MaxFileSizeMb = 600,
            MaxSubmissionTotalSizeMb = 500,
            MaxFilesPerSubmission = 200,
            MaxTotalEnvelopesPerSubmission = 100,
            Download = new FileDownloadOptions { MaxStreamSizeMb = 0 }
        };

        var result = validator.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().HaveCount(3);
    }

    [Fact]
    public void LandingBlobStorageOptionsValidator_Should_FailClosed_In_Production_When_Endpoint_Missing_Or_SharedKey_Used()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:LandingBlobStorage"] = "DefaultEndpointsProtocol=https;AccountName=test;AccountKey=abc=="
            })
            .Build();

        var validator = new LandingBlobStorageOptionsValidator(
            config,
            Options.Create(new FileManagementOptions { Provider = FileStorageProviderKind.AzureBlob }),
            new StubHostEnvironment(Environments.Production));

        var valid = validator.TryValidate(new LandingBlobStorageOptions(), out var failures);

        valid.Should().BeFalse();
        failures.Should().Contain(f => f.Contains("shared-key", StringComparison.OrdinalIgnoreCase));
        failures.Should().Contain(f => f.Contains("EDC_LANDING_STORAGE_BLOB_ENDPOINT", StringComparison.Ordinal));
    }

    [Fact]
    public void LandingBlobStorageOptionsValidator_Should_Pass_In_Production_With_Https_Endpoint_And_Optional_Quarantine()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EDC_LANDING_STORAGE_BLOB_ENDPOINT"] = "https://stedclandingprod.blob.core.windows.net"
            })
            .Build();

        var options = new LandingBlobStorageOptions
        {
            ContainerName = "landing",
            QuarantineContainerName = string.Empty
        };

        var validator = new LandingBlobStorageOptionsValidator(
            config,
            Options.Create(new FileManagementOptions { Provider = FileStorageProviderKind.AzureBlob }),
            new StubHostEnvironment(Environments.Production));

        var valid = validator.TryValidate(options, out var failures);

        valid.Should().BeTrue();
        failures.Should().BeEmpty();
        options.IsQuarantineConfigured.Should().BeFalse();
    }

    [Fact]
    public void LandingBlobStorageOptionsValidator_Should_Pass_When_Provider_Is_Null()
    {
        var config = new ConfigurationBuilder().Build();
        var validator = new LandingBlobStorageOptionsValidator(
            config,
            Options.Create(new FileManagementOptions { Provider = FileStorageProviderKind.Null }),
            new StubHostEnvironment(Environments.Production));

        validator.TryValidate(new LandingBlobStorageOptions(), out var failures).Should().BeTrue();
        failures.Should().BeEmpty();
    }

    [Fact]
    public void Admin_DI_Should_Have_No_LandingStorage_Options_Or_Credentials_While_Public_DI_Registers_Them()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:BlobStorage"] = "UseDevelopmentStorage=true",
                ["Files:Provider"] = nameof(FileStorageProviderKind.AzureBlob),
                ["Blob:Landing:ContainerName"] = "landing"
            })
            .Build();

        // Admin host setup (AddInfrastructure only — NEVER AddPublicFileStorage)
        var adminServices = new ServiceCollection();
        adminServices.AddLogging();
        adminServices.AddSingleton<IConfiguration>(config);
        adminServices.AddSingleton<IHostEnvironment>(new StubHostEnvironment(Environments.Development));
        adminServices.AddApplication();
        adminServices.AddDomain();
        adminServices.AddInfrastructure(config);

        using (var adminProvider = adminServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        }))
        {
            adminProvider.GetService<IRuntimeOptionsValidator<LandingBlobStorageOptions>>().Should().BeNull();
            adminProvider.GetService<LandingBlobServiceClientProvider>().Should().BeNull();
            using var adminScope = adminProvider.CreateScope();
            adminScope.ServiceProvider.GetRequiredService<ILandingBlobStore>().Should().BeOfType<NullLandingBlobStore>();
            adminScope.ServiceProvider.GetRequiredService<ISasTokenGenerator>().Should().BeOfType<NullSasTokenGenerator>();
            adminScope.ServiceProvider.GetRequiredService<ISubmissionFileStore>().Should().BeOfType<BlobSubmissionFileStore>();
        }

        // Public host setup (AddInfrastructure + AddPublicFileStorage)
        var publicServices = new ServiceCollection();
        publicServices.AddLogging();
        publicServices.AddSingleton<IConfiguration>(config);
        publicServices.AddSingleton<IHostEnvironment>(new StubHostEnvironment(Environments.Development));
        publicServices.AddApplication();
        publicServices.AddDomain();
        publicServices.AddInfrastructure(config);
        publicServices.AddPublicFileStorage(config);

        using (var publicProvider = publicServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        }))
        {
            publicProvider.GetRequiredService<IRuntimeOptionsValidator<LandingBlobStorageOptions>>().Should().NotBeNull();
            publicProvider.GetRequiredService<LandingBlobServiceClientProvider>().Should().NotBeNull();
            using var publicScope = publicProvider.CreateScope();
            publicScope.ServiceProvider.GetRequiredService<ILandingBlobStore>().Should().BeOfType<BlobLandingBlobStore>();
            publicScope.ServiceProvider.GetRequiredService<ISasTokenGenerator>().Should().BeOfType<AzuriteSharedKeySasGenerator>();
            publicScope.ServiceProvider.GetRequiredService<ISubmissionFileStore>().Should().BeOfType<BlobSubmissionFileStore>();
        }
    }

    [Fact]
    public void OdcsContractParser_Should_Parse_FilePolicy_From_CustomProperties_And_SchemaMetadata_Clone_Should_DeepCopy_It()
    {
        const string odcsYaml = """
            apiVersion: v3.0.2
            kind: DataContract
            id: urn:edc:test:files
            name: survey-with-files
            version: 1.0.0
            customProperties:
              - property: filePolicy
                value:
                  enabled: true
                  allowedExtensions:
                    - .pdf
                    - jpg
                  maxFileSizeMb: 25
                  maxSubmissionTotalSizeMb: 200
                  maxFilesPerSubmission: 20
                  unsafeFileFinalisationPolicy: BlockUntilDismissed
                  invalidFileFinalisationPolicy: AllowAutoDeleted
                  extractGpsCoordinates: false
                  categories:
                    - name: site-photo
                      description: Exterior site photograph
                      allowedExtensions: [".jpg"]
                      maxFileSizeMb: 10
                      maxFiles: 5
                      minFiles: 1
                      required: true
            schema:
              - name: survey-with-files
                properties:
                  - name: urn
                    logicalType: integer
                    required: true
            """;

        var parser = new OdcsContractParser();
        var parsed = parser.Parse(odcsYaml);

        parsed.IsSuccess.Should().BeTrue();
        parsed.Value.FilePolicy.Should().NotBeNull();
        parsed.Value.FilePolicy!.Enabled.Should().BeTrue();
        parsed.Value.FilePolicy.AllowedExtensions.Should().BeEquivalentTo([".pdf", ".jpg"]);
        parsed.Value.FilePolicy.MaxFileSizeMb.Should().Be(25);
        parsed.Value.FilePolicy.UnsafeFileFinalisationPolicy.Should().Be(RejectedFileFinalisationPolicy.BlockUntilDismissed);
        parsed.Value.FilePolicy.Categories.Should().ContainSingle();
        parsed.Value.FilePolicy.Categories![0].Name.Should().Be("site-photo");
        parsed.Value.FilePolicy.Categories[0].Required.Should().BeTrue();

        var metadata = SchemaMetadata.CreateDraft(
            "survey-with-files",
            1,
            parsed.Value.GeneratedSchemaJson,
            filePolicy: parsed.Value.FilePolicy);

        var cloned = metadata.Clone();
        cloned.FilePolicy.Should().BeEquivalentTo(metadata.FilePolicy);
        ReferenceEquals(cloned.FilePolicy, metadata.FilePolicy).Should().BeFalse();
        ReferenceEquals(cloned.FilePolicy!.Categories, metadata.FilePolicy!.Categories).Should().BeFalse();
    }

    [Fact]
    public void ContractConsistencyAnalyser_Should_Reject_FilePolicy_Exceeding_Platform_Ceilings_Or_Forbidden_Extensions_Even_With_Zero_Rules()
    {
        var analyser = TestValidationFactory.CreateContractConsistencyAnalyser();
        var platformOptions = new FileManagementOptions
        {
            MaxFileSizeMb = 50,
            MaxSubmissionTotalSizeMb = 500,
            MaxFilesPerSubmission = 100,
            AllowGpsMetadataExtraction = false,
            DefaultUnsafeFilePolicy = RejectedFileFinalisationPolicy.BlockUntilDismissed
        };

        var violatingFilePolicy = new SchemaFilePolicy
        {
            Enabled = true,
            AllowedExtensions = [".pdf", ".exe", ".unknownext"],
            MaxFileSizeMb = 80,
            MaxSubmissionTotalSizeMb = 900,
            MaxFilesPerSubmission = 150,
            UnsafeFileFinalisationPolicy = RejectedFileFinalisationPolicy.AllowAutoDeleted,
            ExtractGpsCoordinates = true
        };

        // Even with an AnalyserProfile that turns all optional checks Off, governance violations stay Error.
        var permissiveProfile = new ContractAnalyserProfile
        {
            IdentifierAlignment = AnalyserCheckSeverity.Off,
            DisabledStepAmbientReferences = AnalyserCheckSeverity.Off
        };

        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: "{\"type\":\"object\"}",
            Rules: [],
            Profile: permissiveProfile,
            FilePolicy: violatingFilePolicy,
            FileManagementOptions: platformOptions));

        report.Errors.Should().NotBeEmpty();
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-FILE-EXTENSION-DENIED");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-FILE-EXTENSION-NOT-ALLOWED");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-FILE-MAX-SIZE");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-FILE-TOTAL-SIZE");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-FILE-MAX-COUNT");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-FILE-UNSAFE-POLICY");
        report.Findings.Should().Contain(f => f.RuleId == "GOVERNANCE-FILE-GPS-FORBIDDEN");
    }

    [Fact]
    public void FileTypePolicyValidator_Should_Sanitise_Filename_And_Enforce_Monotonic_Schema_Ceilings()
    {
        var options = Options.Create(new FileManagementOptions
        {
            MaxFileSizeMb = 50,
            DefaultSchemaFilesEnabled = false
        });
        var validator = new FileTypePolicyValidator(options);

        var schemaWithPolicy = SchemaMetadata.CreateDraft(
            "survey",
            1,
            "{\"type\":\"object\"}",
            filePolicy: new SchemaFilePolicy
            {
                Enabled = true,
                AllowedExtensions = [".pdf", ".jpg"],
                MaxFileSizeMb = 10,
                Categories =
                [
                    new SchemaFileCategoryPolicy
                    {
                        Name = "photo",
                        AllowedExtensions = [".jpg"],
                        MaxFileSizeMb = 5
                    }
                ]
            });

        // Valid upload within category limit
        var ok = validator.ValidateUploadRequest(
            "Front Elevation (Main).JPG",
            "image/jpeg; charset=utf-8",
            2 * 1024 * 1024,
            "photo",
            new Dictionary<string, string> { ["block"] = "A" },
            schemaWithPolicy);

        ok.IsSuccess.Should().BeTrue();
        ok.Value.SanitisedFileName.Should().Be("Front_Elevation__Main.jpg");
        ok.Value.Extension.Should().Be(".jpg");
        ok.Value.DeclaredContentType.Should().Be("image/jpeg");

        // Rejects path traversal
        var traversal = validator.ValidateUploadRequest("../secret.jpg", "image/jpeg", 1024, "photo", null, schemaWithPolicy);
        traversal.IsFailure.Should().BeTrue();
        traversal.Error.Code.Should().Be("File.NameInvalid");

        // Rejects mismatched MIME
        var badMime = validator.ValidateUploadRequest("a.jpg", "application/pdf", 1024, "photo", null, schemaWithPolicy);
        badMime.IsFailure.Should().BeTrue();
        badMime.Error.Code.Should().Be("File.TypeNotAllowed");

        // Rejects PDF in photo category
        var wrongCatExt = validator.ValidateUploadRequest("doc.pdf", "application/pdf", 1024, "photo", null, schemaWithPolicy);
        wrongCatExt.IsFailure.Should().BeTrue();
        wrongCatExt.Error.Code.Should().Be("File.TypeNotAllowed");

        // Rejects oversized for category (6 MB > 5 MB category limit)
        var tooLarge = validator.ValidateUploadRequest("big.jpg", "image/jpeg", 6L * 1024 * 1024, "photo", null, schemaWithPolicy);
        tooLarge.IsFailure.Should().BeTrue();
        tooLarge.Error.Code.Should().Be("File.TooLarge");

        // Rejects unknown category
        var badCat = validator.ValidateUploadRequest("a.jpg", "image/jpeg", 1024, "unknown", null, schemaWithPolicy);
        badCat.IsFailure.Should().BeTrue();
        badCat.Error.Code.Should().Be("File.CategoryNotAllowed");

        // Rejects schema where files are disabled by default
        var disabledSchema = SchemaMetadata.CreateDraft("no-files", 1, "{\"type\":\"object\"}");
        var notAllowed = validator.ValidateUploadRequest("a.pdf", "application/pdf", 1024, null, null, disabledSchema);
        notAllowed.IsFailure.Should().BeTrue();
        notAllowed.Error.Code.Should().Be("Submission.FilesNotAllowedForSchema");
    }

    [Fact]
    public async Task ScheduleSchemaUseCase_Should_Update_FilePolicy_Without_Changing_Lifecycle_And_Enforce_Platform_Ceilings()
    {
        var metadata = SchemaMetadata.CreateDraft(
            "edc_payload",
            1,
            "{\"type\":\"object\",\"required\":[\"urn\"],\"properties\":{\"urn\":{\"type\":\"integer\"}}}",
            identifierConfig: new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true });
        metadata.MarkValidated();
        metadata.ScheduleActivation(DateTimeOffset.UtcNow.AddDays(-1));

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(call => Result<ResolvedSchema>.Success(
                new ResolvedSchema(metadata.Clone(), JsonSchema.FromText(metadata.RawJsonSchema))));
        SchemaMetadata? persisted = null;
        registry.UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                persisted = call.ArgAt<SchemaMetadata>(0);
                return Result.Success();
            });

        var useCase = new ScheduleSchemaUseCase(
            registry,
            new SchemaUpdatePolicyEvaluator(),
            Options.Create(new ValidationOptions()),
            Options.Create(new ContractGroupOptions()),
            new ScheduleSchemaUseCaseInstrumentation(NullLogger<ScheduleSchemaUseCase>.Instance),
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            Options.Create(new FileManagementOptions { MaxFileSizeMb = 50 }));

        // 1. Valid FilePolicy update succeeds without altering Active state
        var validUpdate = await useCase.ExecuteAsync(new ScheduleSchemaRequest(
            SchemaName: "edc_payload",
            Version: 1,
            FilePolicy: new SchemaFilePolicy
            {
                Enabled = true,
                AllowedExtensions = [".pdf", ".jpg"],
                MaxFileSizeMb = 25
            }));

        validUpdate.IsSuccess.Should().BeTrue();
        validUpdate.Value.State.Key.Should().Be(SchemaLifecycleState.Active);
        validUpdate.Value.FilePolicy.Should().NotBeNull();
        validUpdate.Value.FilePolicy!.Enabled.Should().BeTrue();
        validUpdate.Value.FilePolicy.AllowedExtensions.Should().BeEquivalentTo([".pdf", ".jpg"]);
        persisted.Should().NotBeNull();
        persisted!.FilePolicy!.MaxFileSizeMb.Should().Be(25);

        // 2. FilePolicy exceeding platform ceiling or allowing always-denied extension is rejected (422)
        var invalidUpdate = await useCase.ExecuteAsync(new ScheduleSchemaRequest(
            SchemaName: "edc_payload",
            Version: 1,
            FilePolicy: new SchemaFilePolicy
            {
                Enabled = true,
                AllowedExtensions = [".exe"],
                MaxFileSizeMb = 999
            }));

        invalidUpdate.IsFailure.Should().BeTrue();
        invalidUpdate.Error.Type.Should().Be(ErrorType.Validation);
        invalidUpdate.Error.ValidationErrors.Should().Contain(e => e.RuleId == "GOVERNANCE-FILE-EXTENSION-DENIED");
        invalidUpdate.Error.ValidationErrors.Should().Contain(e => e.RuleId == "GOVERNANCE-FILE-MAX-SIZE");
    }
}
