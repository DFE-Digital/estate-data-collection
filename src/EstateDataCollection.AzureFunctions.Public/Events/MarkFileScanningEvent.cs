using Azure.Messaging.EventGrid;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.MarkFileScanning;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Web.Events;
using EstateDataCollection.Infrastructure.Persistence.Files;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Events;

/// <summary>
/// Event Grid trigger listening to Landing Storage <c>Microsoft.Storage.BlobCreated</c> events
/// to transition uploaded files from <c>AwaitingUpload</c> to <c>Scanning</c> and immediately purge
/// rogue late uploads targeting unknown or terminal <c>fileId</c> envelopes (ADR 0023, ADR 0033).
/// </summary>
public sealed class MarkFileScanningEvent(
    IUseCase<MarkFileScanningResult, MarkFileScanningRequest> useCase,
    IOptions<FileManagementOptions> fileOptions,
    IOptions<LandingBlobStorageOptions> landingOptions,
    ILogger<MarkFileScanningEvent>? logger = null,
    FunctionEventInstrumentation? instrumentation = null
) : FunctionEventBase(instrumentation)
{
    public const string EventName = "MarkFileScanningOnBlobCreated";

    [Function(EventName)]
    public async Task HandleAsync(
        [EventGridTrigger] EventGridEvent gridEvent,
        CancellationToken cancellationToken)
    {
        if (!fileOptions.Value.EnableEventGridTriggers)
        {
            logger?.LogWarning("Ignoring {EventName}: Files:EnableEventGridTriggers is false.", EventName);
            return;
        }

        if (!LandingEventGridParser.IsTopicAllowed(gridEvent.Topic, landingOptions.Value.ExpectedEventGridTopic))
        {
            logger?.LogWarning(
                "Ignoring {EventName}: event topic '{Topic}' did not match ExpectedEventGridTopic '{ExpectedTopic}'.",
                EventName,
                gridEvent.Topic,
                landingOptions.Value.ExpectedEventGridTopic);
            return;
        }

        var expectedHost = LandingEventGridParser.ResolveExpectedBlobHost(
            landingOptions.Value.BlobEndpoint,
            landingOptions.Value.AccountName);

        if (!LandingEventGridParser.TryParseBlobCreatedTarget(
                gridEvent,
                landingOptions.Value.ContainerName,
                out var target,
                expectedHost) ||
            target is null)
        {
            logger?.LogWarning(
                "Ignoring {EventName}: could not parse Landing container '{Container}' submission/file GUIDs from subject '{Subject}'.",
                EventName,
                landingOptions.Value.ContainerName,
                gridEvent.Subject);
            return;
        }

        var result = await ExecuteEventAsync(
            EventName,
            gridEvent.Subject ?? target.LandingBlobName,
            useCase,
            () => Task.FromResult(Result<MarkFileScanningRequest>.Success(new MarkFileScanningRequest(
                SubmissionId: target.SubmissionId,
                FileId: target.FileId,
                LandingBlobName: target.LandingBlobName,
                OccurredAtUtc: gridEvent.EventTime))),
            cancellationToken);

        // Throw on unexpected transient storage failures so Event Grid retries cleanly.
        if (result.IsFailure && result.Error.Type is ErrorType.Failure or ErrorType.ServiceUnavailable)
        {
            throw new InvalidOperationException(
                $"Transient failure processing BlobCreated event for file '{target.FileId}': {result.Error.Description ?? result.Error.Code}");
        }
    }
}
