using System.Text.Json;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Workflow.ProcessWorkflowOutbox;

/// <summary>
/// Replays pending durable <see cref="WorkflowOutboxEntry"/> records with ETag concurrency,
/// exponential backoff on transient failure, and dead-lettering after max attempts (ADR 0036).
/// </summary>
public sealed class ProcessWorkflowOutboxUseCase(
    IWorkflowOutboxStore outboxStore,
    IPipelineDispatcher pipelineDispatcher,
    IIdentifierIndexRepository identifierIndexRepository,
    TimeProvider? timeProvider = null
) : IUseCase<ProcessWorkflowOutboxResult, ProcessWorkflowOutboxRequest>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<ProcessWorkflowOutboxResult>> ExecuteAsync(
        ProcessWorkflowOutboxRequest request,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var maxItems = Math.Clamp(request.MaxItems, 1, 500);

        var listResult = await outboxStore.ListPendingAsync(now, maxItems, cancellationToken);
        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        var inspected = 0;
        var dispatched = 0;
        var retried = 0;
        var deadLettered = 0;

        foreach (var record in listResult.Value)
        {
            cancellationToken.ThrowIfCancellationRequested();
            inspected++;

            var entry = record.Entry;
            var replayOutcome = await ReplayEntryAsync(entry, cancellationToken);

            if (replayOutcome.IsSuccess)
            {
                var updated = entry.MarkDispatched(now);
                var save = await outboxStore.UpdateAsync(updated, record.ETag, cancellationToken);
                if (save.IsSuccess)
                {
                    dispatched++;
                }
            }
            else
            {
                var errMsg = replayOutcome.Error.Description ?? replayOutcome.Error.Code;
                var failed = entry.MarkAttemptFailed(now, errMsg);
                var save = await outboxStore.UpdateAsync(failed, record.ETag, cancellationToken);
                if (save.IsSuccess)
                {
                    if (failed.Status == WorkflowOutboxStatus.DeadLettered)
                    {
                        deadLettered++;
                    }
                    else
                    {
                        retried++;
                    }
                }
            }
        }

        return new ProcessWorkflowOutboxResult(
            ProcessedAtUtc: now,
            EntriesInspected: inspected,
            EntriesDispatched: dispatched,
            EntriesRetried: retried,
            EntriesDeadLettered: deadLettered);
    }

    private async Task<Result> ReplayEntryAsync(WorkflowOutboxEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            switch (entry.EventType)
            {
                case WorkflowOutboxEventTypes.SubmissionFinalised:
                {
                    var evt = JsonSerializer.Deserialize<SubmissionFinalisedEvent>(entry.PayloadJson, JsonOptions);
                    if (evt is null)
                    {
                        return Error.Failure(ErrorCodes.StorageSerialisationError, new { Message = "Malformed SubmissionFinalisedEvent outbox payload." });
                    }

                    var res = await pipelineDispatcher.DispatchEventAsync(evt, cancellationToken);
                    return res.IsFailure ? res.Error : Result.Success();
                }

                case WorkflowOutboxEventTypes.FilePromoted:
                {
                    var evt = JsonSerializer.Deserialize<FilePromotedEvent>(entry.PayloadJson, JsonOptions);
                    if (evt is null)
                    {
                        return Error.Failure(ErrorCodes.StorageSerialisationError, new { Message = "Malformed FilePromotedEvent outbox payload." });
                    }

                    var res = await pipelineDispatcher.DispatchEventAsync(evt, cancellationToken);
                    return res.IsFailure ? res.Error : Result.Success();
                }

                case WorkflowOutboxEventTypes.IdentifierIndexUpsert:
                {
                    var payload = JsonSerializer.Deserialize<IdentifierIndexUpsertOutboxPayload>(entry.PayloadJson, JsonOptions);
                    if (payload is null)
                    {
                        return Error.Failure(ErrorCodes.StorageSerialisationError, new { Message = "Malformed IdentifierIndexUpsert outbox payload." });
                    }

                    return await identifierIndexRepository.UpsertEntryAsync(
                        payload.IdentifierType,
                        payload.IdentifierValue,
                        payload.Entry,
                        cancellationToken);
                }

                default:
                    return Error.Validation(
                        ErrorCodes.WorkflowStepNotFoundInPipeline,
                        new { Message = $"Unsupported outbox event type '{entry.EventType}'." });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }
}
