using Azure.Messaging.EventGrid;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Web.Events;
using EstateDataCollection.Infrastructure.Persistence.Files;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Events;

/// <summary>
/// Event Grid trigger listening to Microsoft Defender for Storage <c>Microsoft.Security.MalwareScanningResult</c>
/// events. Routes verdicts into <see cref="HandleFileScanVerdictUseCase"/>; throws only on transient
/// infrastructure failures so Event Grid retries/DLQs cleanly without looping poison files (ADR 0023, ADR 0033).
/// </summary>
public sealed class ProcessFileScanVerdictEvent(
    IUseCase<HandleFileScanVerdictResult, HandleFileScanVerdictRequest> useCase,
    IOptions<FileManagementOptions> fileOptions,
    IOptions<LandingBlobStorageOptions> landingOptions,
    ILogger<ProcessFileScanVerdictEvent>? logger = null,
    FunctionEventInstrumentation? instrumentation = null
) : FunctionEventBase(instrumentation)
{
    public const string EventName = "ProcessFileScanVerdictOnDefenderResult";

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

        if (!LandingEventGridParser.TryParseDefenderVerdict(
                gridEvent,
                landingOptions.Value.ContainerName,
                out var parsed,
                expectedHost) ||
            parsed is null)
        {
            logger?.LogWarning(
                "Ignoring {EventName}: could not parse Defender verdict for Landing container '{Container}' from subject '{Subject}'.",
                EventName,
                landingOptions.Value.ContainerName,
                gridEvent.Subject);
            return;
        }

        var result = await ExecuteEventAsync(
            EventName,
            gridEvent.Subject ?? parsed.LandingBlobName,
            useCase,
            () => Task.FromResult(Result<HandleFileScanVerdictRequest>.Success(new HandleFileScanVerdictRequest(
                SubmissionId: parsed.SubmissionId,
                FileId: parsed.FileId,
                LandingBlobName: parsed.LandingBlobName,
                Verdict: parsed.Verdict,
                ScannedETag: parsed.ScannedETag,
                DefenderCorrelationId: parsed.DefenderCorrelationId,
                MalwareNames: parsed.MalwareNames,
                RawScanResultType: parsed.RawScanResultType,
                FailureDetail: parsed.FailureDetail,
                OccurredAtUtc: gridEvent.EventTime))),
            cancellationToken);

        // Throw ONLY on transient infrastructure errors so Event Grid retries & eventually DLQs.
        // Permanent file rejections (Invalid, Unsafe, ScanFailed) return Success and are never retried.
        if (result.IsFailure && result.Error.Type is ErrorType.Failure or ErrorType.ServiceUnavailable or ErrorType.Conflict)
        {
            throw new InvalidOperationException(
                $"Transient failure processing Defender verdict '{parsed.Verdict}' for file '{parsed.FileId}': {result.Error.Description ?? result.Error.Code}");
        }
    }
}
