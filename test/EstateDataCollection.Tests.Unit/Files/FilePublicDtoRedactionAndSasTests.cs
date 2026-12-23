using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Infrastructure.Persistence.Files;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Files;

public class FilePublicDtoRedactionAndSasTests
{
    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void PublicDto_Projection_Should_Never_Leak_Internal_Defender_Or_Storage_Fields_And_Should_Use_Node_Enums()
    {
        var now = DateTimeOffset.UtcNow;
        var envelope = SubmissionFileEnvelope.Create(
            submissionId: Guid.CreateVersion7(),
            ownerOrgKey: "org-secret-tenant",
            originalFileName: "malware_test.pdf",
            sanitisedFileName: "malware_test.pdf",
            extension: ".pdf",
            declaredContentType: "application/pdf",
            declaredSizeBytes: 2048,
            createdAtUtc: now.AddMinutes(-5),
            uploadExpiresAtUtc: now.AddMinutes(10),
            landingBlobName: "secret-landing-path/blob-123");

        envelope.MarkUnsafe(
            scanCompletedAtUtc: now,
            scannedETag: "\"0x8DE123456\"",
            defenderCorrelationId: "defender-secret-corr-999",
            malwareNamesFound: ["Trojan:Win32/EICAR-Test-File"],
            quarantineBlobName: "quarantine/org-secret-tenant/sub/file",
            binaryDeletedAtUtc: now);

        var dto = SubmissionFilePublicMapper.FromEnvelope(envelope, now, scanTimeoutMinutes: 30);

        var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        // Assert zero sensitive disclosure
        json.Should().NotContain("EICAR");
        json.Should().NotContain("Trojan");
        json.Should().NotContain("quarantine/org-secret-tenant");
        json.Should().NotContain("secret-landing-path");
        json.Should().NotContain("defender-secret-corr-999");
        json.Should().NotContain("malwareNamesFound");
        json.Should().NotContain("quarantineBlobName");
        json.Should().NotContain("landingBlobName");
        json.Should().NotContain("scanVerdict");
        json.Should().NotContain("scannedETag");

        // Assert Node<TEnum> wire representation
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("status").GetProperty("name").GetString().Should().Be(nameof(SubmissionFileStatus.Unsafe));
        root.GetProperty("status").GetProperty("key").GetInt32().Should().Be((int)SubmissionFileStatus.Unsafe);
        root.GetProperty("transaction").GetProperty("state").GetProperty("name").GetString().Should().Be(nameof(FileTransactionState.Failed));
        root.GetProperty("transaction").GetProperty("stage").GetProperty("name").GetString().Should().Be(nameof(FileTransactionStage.Rejected));
        root.GetProperty("failureCode").GetProperty("name").GetString().Should().Be(nameof(FilePublicFailureCode.FileRejectedUnsafe));
    }

    [Fact]
    public void PublicDto_Projection_Should_Lazily_Report_Expired_And_Stale_Scans_And_Invalidate_ETag()
    {
        var created = new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
        var expires = created.AddMinutes(15);

        var awaiting = SubmissionFileEnvelope.Create(
            submissionId: Guid.CreateVersion7(),
            ownerOrgKey: "org-a",
            originalFileName: "site.pdf",
            sanitisedFileName: "site.pdf",
            extension: ".pdf",
            declaredContentType: "application/pdf",
            declaredSizeBytes: 1000,
            createdAtUtc: created,
            uploadExpiresAtUtc: expires,
            landingBlobName: "sub/file");

        var beforeExpiry = SubmissionFilePublicMapper.FromEnvelope(awaiting, created.AddMinutes(5), 30);
        beforeExpiry.Status.Key.Should().Be(SubmissionFileStatus.AwaitingUpload);
        var tagBefore = SubmissionFilePublicMapper.FormatItemETag("\"0x1\"", awaiting, beforeExpiry.Status.Key, false);

        var afterExpiry = SubmissionFilePublicMapper.FromEnvelope(awaiting, expires.AddSeconds(1), 30);
        afterExpiry.Status.Key.Should().Be(SubmissionFileStatus.Expired);
        afterExpiry.FailureCode!.Key.Should().Be(FilePublicFailureCode.UploadExpired);
        var tagAfter = SubmissionFilePublicMapper.FormatItemETag("\"0x1\"", awaiting, afterExpiry.Status.Key, false);

        SubmissionFilePublicMapper.ETagMatches(tagBefore, tagAfter).Should().BeFalse();

        // Stale scan detection
        awaiting.MarkScanning(created.AddMinutes(1));
        var freshScan = SubmissionFilePublicMapper.FromEnvelope(awaiting, created.AddMinutes(20), scanTimeoutMinutes: 30);
        freshScan.IsScanStale.Should().BeFalse();

        var staleScan = SubmissionFilePublicMapper.FromEnvelope(awaiting, created.AddMinutes(35), scanTimeoutMinutes: 30);
        staleScan.IsScanStale.Should().BeTrue();
        staleScan.Transaction.IsScanStale.Should().BeTrue();
    }

    [Fact]
    public void ETagMatches_Should_Handle_Weak_Strong_CommaList_And_Wildcard()
    {
        SubmissionFilePublicMapper.ETagMatches("W/\"abc123\"", "\"abc123\"").Should().BeTrue();
        SubmissionFilePublicMapper.ETagMatches("\"other\", W/\"abc123\"", "W/\"abc123\"").Should().BeTrue();
        SubmissionFilePublicMapper.ETagMatches("*", "\"anything\"").Should().BeTrue();
        SubmissionFilePublicMapper.ETagMatches("\"different\"", "\"abc123\"").Should().BeFalse();
        SubmissionFilePublicMapper.ETagMatches(null, "\"abc123\"").Should().BeFalse();
    }

    [Fact]
    public async Task EntraUserDelegationSasGenerator_Should_Mint_Https_CreateWrite_Sas_And_Cache_UserDelegationKey()
    {
        var now = DateTimeOffset.UtcNow;
        var key = BlobsModelFactory.UserDelegationKey(
            Guid.NewGuid().ToString(),
            Guid.NewGuid().ToString(),
            now.AddMinutes(-5),
            now.AddHours(2),
            "b",
            "2025-11-05",
            Convert.ToBase64String(new byte[32]));

        var mockBlobClient = Substitute.For<BlobClient>();
        mockBlobClient.Uri.Returns(new Uri("https://stedclanding.blob.core.windows.net/landing/sub/file1"));

        var mockContainer = Substitute.For<BlobContainerClient>();
        mockContainer.GetBlobClient(Arg.Any<string>()).Returns(mockBlobClient);

        var mockServiceClient = Substitute.For<BlobServiceClient>();
        mockServiceClient.AccountName.Returns("stedclanding");
        mockServiceClient.GetBlobContainerClient("landing").Returns(mockContainer);
        mockServiceClient.GetUserDelegationKeyAsync(
                Arg.Any<DateTimeOffset?>(),
                Arg.Any<DateTimeOffset>(),
                Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(key, Substitute.For<Response>()));

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EDC_LANDING_STORAGE_BLOB_ENDPOINT"] = "https://stedclanding.blob.core.windows.net"
            })
            .Build();
        var fileOpts = Options.Create(new FileManagementOptions
        {
            Provider = FileStorageProviderKind.AzureBlob,
            SasExpiryMinutes = 15,
            UserDelegationKeyCacheMinutes = 45
        });
        var landingOpts = Options.Create(new LandingBlobStorageOptions { ContainerName = "landing" });
        var validator = new LandingBlobStorageOptionsValidator(config, fileOpts, new StubHostEnvironment(Environments.Production));
        var clientProvider = new LandingBlobServiceClientProvider(config, landingOpts, validator, new StubHostEnvironment(Environments.Production));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var instrumentation = new SasTokenGeneratorInstrumentation(NullLogger<SasTokenGeneratorInstrumentation>.Instance);
        using var generator = new EntraUserDelegationSasGenerator(clientProvider, landingOpts, fileOpts, memoryCache, instrumentation);

        var subId = Guid.CreateVersion7();
        var first = await generator.GenerateUploadSasWithClientAsync(mockServiceClient, "landing", subId, Guid.CreateVersion7(), $"{subId}/f1");
        var second = await generator.GenerateUploadSasWithClientAsync(mockServiceClient, "landing", subId, Guid.CreateVersion7(), $"{subId}/f2");

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();

        first.Value.HttpMethod.Should().Be("PUT");
        first.Value.RequiredHeaders.Should().ContainKey("x-ms-blob-type").WhoseValue.Should().Be("BlockBlob");
        first.Value.UploadUrl.Scheme.Should().Be("https");
        first.Value.UploadUrl.Query.Should().Contain("sp=cw");
        first.Value.UploadUrl.Query.Should().Contain("sr=b");
        first.Value.UploadUrl.Query.Should().Contain("spr=https");

        // UserDelegationKey must be cached across both calls.
        await mockServiceClient.Received(1).GetUserDelegationKeyAsync(
            Arg.Any<DateTimeOffset?>(),
            Arg.Any<DateTimeOffset>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AzuriteSharedKeySasGenerator_Should_FailClosed_In_Production()
    {
        var config = new ConfigurationBuilder().Build();
        var fileOpts = Options.Create(new FileManagementOptions { Provider = FileStorageProviderKind.AzureBlob });
        var landingOpts = Options.Create(new LandingBlobStorageOptions());
        var prodEnv = new StubHostEnvironment(Environments.Production);
        var validator = new LandingBlobStorageOptionsValidator(config, fileOpts, prodEnv);
        var provider = new LandingBlobServiceClientProvider(config, landingOpts, validator, prodEnv);
        var instrumentation = new SasTokenGeneratorInstrumentation(NullLogger<SasTokenGeneratorInstrumentation>.Instance);

        var generator = new AzuriteSharedKeySasGenerator(provider, landingOpts, fileOpts, prodEnv, instrumentation);
        var result = await generator.GenerateUploadSasAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), "sub/file");

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.ServiceUnavailable);
        result.Error.Code.Should().Be("File.StorageNotConfigured");
    }

    [Fact]
    public void ActorContextExtensions_GetOwnerOrganisationKey_Should_Use_ActorId_Then_SubscriptionId_Then_Anonymous()
    {
        var oauthActor = new ActorContext();
        oauthActor.SetActor("client-app-123", "FaUApiOAuth2", subscriptionId: "sub-999");
        oauthActor.GetOwnerOrganisationKey().Should().Be("client-app-123");

        var subActor = new ActorContext();
        subActor.SetActor("sub-acme-01", "FaUApiSubscriptionKey", subscriptionId: "sub-acme-01");
        subActor.GetOwnerOrganisationKey().Should().Be("sub-acme-01");

        var subOnlyStub = Substitute.For<IActorContext>();
        subOnlyStub.SubscriptionId.Returns("sub-fallback");
        subOnlyStub.GetOwnerOrganisationKey().Should().Be("sub-fallback");

        var anonymous = new ActorContext();
        anonymous.GetOwnerOrganisationKey().Should().Be(ActorContextExtensions.AnonymousOrganisationKey);

        ((IActorContext?)null).GetOwnerOrganisationKey().Should().Be(ActorContextExtensions.AnonymousOrganisationKey);
    }
}
