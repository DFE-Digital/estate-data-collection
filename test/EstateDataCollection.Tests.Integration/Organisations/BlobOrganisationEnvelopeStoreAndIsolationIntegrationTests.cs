using AwesomeAssertions;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Infrastructure.Persistence.Organisations;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EstateDataCollection.Tests.Integration.Organisations;

[Collection("AzuriteCollection")]
public sealed class BlobOrganisationEnvelopeStoreAndIsolationIntegrationTests(AzuriteFixture fixture)
{
    [Fact]
    public async Task BlobOrganisationEnvelopeStore_Should_Persist_Enforce_ETag_FindByActorId_And_Invalidate_Cache()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var orgsContainerName = $"organisations-{suffix}";

        var blobServiceClient = new BlobServiceClient(
            fixture.ConnectionString,
            new BlobClientOptions(BlobClientOptions.ServiceVersion.V2025_11_05));

        var blobOpts = Options.Create(new BlobSubmissionRepositoryOptions
        {
            OrganisationsContainerName = orgsContainerName
        });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var store = new BlobOrganisationEnvelopeStore(
            blobServiceClient,
            blobOpts,
            new BlobOrganisationEnvelopeStoreInstrumentation(NullLogger<BlobOrganisationEnvelopeStore>.Instance),
            memoryCache);

        try
        {
            var now = DateTimeOffset.UtcNow;
            var created = OrganisationEnvelope.Create(
                orgKey: "so-acme",
                displayName: "Acme Estates",
                utcNow: now,
                boundActorIds: ["oauth-client-1", "fauapi-key:abcdef012345"],
                externalOrganisationId: "ext-org-001",
                allowedSchemas: ["school-condition"]);

            // 1. Create succeeds & duplicate create without ETag conflicts
            var saved = await store.SaveAsync(created);
            saved.IsSuccess.Should().BeTrue();
            saved.Value.ETag.Should().NotBeNullOrWhiteSpace();

            var duplicate = await store.SaveAsync(created);
            duplicate.IsFailure.Should().BeTrue();
            duplicate.Error.Type.Should().Be(ErrorType.Conflict);

            // 2. FindByActorIdAsync resolves across bound credentials and populates cache
            var byOAuth = await store.FindByActorIdAsync(["oauth-client-1"]);
            byOAuth.IsSuccess.Should().BeTrue();
            byOAuth.Value.Should().NotBeNull();
            byOAuth.Value!.Envelope.OrgKey.Should().Be("so-acme");
            byOAuth.Value.Envelope.Status.Should().Be(OrganisationStatus.Active);

            var byExternalOrg = await store.FindByActorIdAsync(["ext-org-001"]);
            byExternalOrg.IsSuccess.Should().BeTrue();
            byExternalOrg.Value!.Envelope.OrgKey.Should().Be("so-acme");

            // 3. Stale ETag update conflicts; valid ETag update suspends org & invalidates cache immediately
            var suspended = saved.Value.Envelope.Suspend("Malware alerts", now.AddMinutes(5), "ops@education.gov.uk");
            var staleUpdate = await store.SaveAsync(suspended, "\"stale-etag\"");
            staleUpdate.IsFailure.Should().BeTrue();
            staleUpdate.Error.Type.Should().Be(ErrorType.Conflict);

            var validUpdate = await store.SaveAsync(suspended, saved.Value.ETag);
            validUpdate.IsSuccess.Should().BeTrue();

            var afterSuspend = await store.FindByActorIdAsync(["fauapi-key:abcdef012345"]);
            afterSuspend.IsSuccess.Should().BeTrue();
            afterSuspend.Value!.Envelope.Status.Should().Be(OrganisationStatus.Suspended);
            afterSuspend.Value.Envelope.StatusReason.Should().Be("Malware alerts");

            // 4. ListAsync filters by status via blob metadata
            var suspendedList = await store.ListAsync(OrganisationStatus.Suspended);
            suspendedList.IsSuccess.Should().BeTrue();
            suspendedList.Value.Should().ContainSingle(e => e.OrgKey == "so-acme");

            var activeList = await store.ListAsync(OrganisationStatus.Active);
            activeList.IsSuccess.Should().BeTrue();
            activeList.Value.Should().BeEmpty();
        }
        finally
        {
            await blobServiceClient.GetBlobContainerClient(orgsContainerName).DeleteIfExistsAsync();
        }
    }

    [Fact]
    public async Task SubmissionSession_OwnerOrgKey_Should_RoundTrip_In_Azurite_And_Project_To_SubmissionSummary()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var payloadContainerName = $"payloads-{suffix}";
        var processedContainerName = $"processed-{suffix}";

        var blobServiceClient = new BlobServiceClient(
            fixture.ConnectionString,
            new BlobClientOptions(BlobClientOptions.ServiceVersion.V2025_11_05));

        var blobOpts = Options.Create(new BlobSubmissionRepositoryOptions
        {
            PayloadContainerName = payloadContainerName,
            ProcessedContainerName = processedContainerName
        });

        await blobServiceClient.GetBlobContainerClient(payloadContainerName).CreateIfNotExistsAsync();
        await blobServiceClient.GetBlobContainerClient(processedContainerName).CreateIfNotExistsAsync();

        try
        {
            var subInfra = new BlobSubmissionInfrastructure(
                blobServiceClient,
                blobOpts,
                NullIdentifierIndexRepository.Instance,
                new BlobSubmissionInfrastructureInstrumentation(NullLogger<BlobSubmissionInfrastructure>.Instance),
                Options.Create(new ValidationOptions()),
                NullSubmissionFileStore.Instance,
                Options.Create(new FileManagementOptions()));

            var queryRepo = new BlobSubmissionQueryRepository(
                blobServiceClient,
                blobOpts,
                new BlobSubmissionQueryRepositoryInstrumentation(NullLogger<BlobSubmissionQueryRepository>.Instance));

            var session = SubmissionSession.Create(
                "edc_tenant",
                1,
                ownerOrgKey: "so-acme",
                createdByActorId: "oauth-client-1");

            (await subInfra.CreateSessionAsync(session)).IsSuccess.Should().BeTrue();

            var reloaded = await subInfra.GetSessionAsync(session.SubmissionId);
            reloaded.IsSuccess.Should().BeTrue();
            reloaded.Value.OwnerOrgKey.Should().Be("so-acme");
            reloaded.Value.CreatedByActorId.Should().Be("oauth-client-1");

            var summaries = await queryRepo.ListSubmissionsAsync();
            summaries.IsSuccess.Should().BeTrue();
            summaries.Value.Should().ContainSingle(s =>
                s.SubmissionId == session.SubmissionId &&
                s.OwnerOrgKey == "so-acme");
        }
        finally
        {
            await blobServiceClient.GetBlobContainerClient(payloadContainerName).DeleteIfExistsAsync();
            await blobServiceClient.GetBlobContainerClient(processedContainerName).DeleteIfExistsAsync();
        }
    }
}
