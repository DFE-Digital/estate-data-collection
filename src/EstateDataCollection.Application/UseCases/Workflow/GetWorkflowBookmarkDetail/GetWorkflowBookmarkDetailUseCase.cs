using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarkDetail;

/// <summary>
/// Read-only Admin Operator use case inspecting a single durable <see cref="WorkflowSuspensionBookmark"/>
/// together with its definition-driven pipeline steps and async continuation branches (ADR 0031).
/// </summary>
public sealed class GetWorkflowBookmarkDetailUseCase(
    IWorkflowBookmarkStore bookmarkStore,
    IPipelineDispatcher? pipelineDispatcher = null,
    TimeProvider? timeProvider = null
) : IUseCase<GetWorkflowBookmarkDetailResult, GetWorkflowBookmarkDetailRequest>
{
    public async Task<Result<GetWorkflowBookmarkDetailResult>> ExecuteAsync(
        GetWorkflowBookmarkDetailRequest request,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = timeProvider?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        var pipelineName = request.PipelineName?.Trim() ?? string.Empty;
        var correlationKey = request.CorrelationKey?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(pipelineName) || string.IsNullOrWhiteSpace(correlationKey))
        {
            return Error.NotFound(
                ErrorCodes.WorkflowBookmarkNotFound,
                new { Message = WorkflowMessages.BookmarkNotFound(pipelineName, correlationKey) });
        }

        var lookup = await bookmarkStore.GetAsync(pipelineName, correlationKey, cancellationToken);
        if (lookup.IsFailure)
        {
            return lookup.Error;
        }

        if (lookup.Value is null)
        {
            return Error.NotFound(
                ErrorCodes.WorkflowBookmarkNotFound,
                new { Message = WorkflowMessages.BookmarkNotFound(pipelineName, correlationKey) });
        }

        var bookmark = lookup.Value.Bookmark;
        var stepsById = WorkflowBookmarkProjection.BuildStepLookup(pipelineDispatcher);
        var definitionsByName = BuildDefinitionLookup(pipelineDispatcher);
        definitionsByName.TryGetValue(bookmark.PipelineName, out var definition);

        var item = WorkflowBookmarkProjection.ToDiagnosticItem(bookmark, nowUtc, stepsById);
        var continuationTargets = ResolveContinuationTargets(definition, bookmark.WaitingForEvent);
        var failedInContinuation = bookmark.Status == WorkflowBookmarkStatus.Failed &&
                                   !string.IsNullOrWhiteSpace(bookmark.ResumedPipelineName) &&
                                   continuationTargets.Any(t =>
                                       string.Equals(t, bookmark.ResumedPipelineName, StringComparison.OrdinalIgnoreCase));

        var steps = ProjectPipelineSteps(bookmark, definition, stepsById, failedInContinuation);
        var continuationOrder = steps.Count + 1;
        var continuationBranches = ProjectContinuationBranches(
            bookmark,
            continuationTargets,
            definitionsByName,
            stepsById,
            continuationOrder);

        var isStorageBacked = bookmarkStore is not NullWorkflowBookmarkStore;

        return new GetWorkflowBookmarkDetailResult(
            Item: item,
            Steps: steps,
            ContinuationBranches: continuationBranches,
            IsStorageBacked: isStorageBacked,
            EvaluatedAtUtc: nowUtc);
    }

    private static Dictionary<string, WorkflowDefinition> BuildDefinitionLookup(IPipelineDispatcher? dispatcher)
    {
        var lookup = new Dictionary<string, WorkflowDefinition>(StringComparer.OrdinalIgnoreCase);
        if (dispatcher is null)
        {
            return lookup;
        }

        foreach (var def in dispatcher.GetRegisteredDefinitions())
        {
            if (def is not null && !string.IsNullOrWhiteSpace(def.Name))
            {
                lookup[def.Name] = def;
            }
        }

        return lookup;
    }

    private static IReadOnlyList<string> ResolveContinuationTargets(
        WorkflowDefinition? definition,
        string waitingForEvent)
    {
        if (definition?.Continuations is not { Count: > 0 } continuations)
        {
            return [];
        }

        var matching = continuations
            .Where(c => string.Equals(c.WaitingForEvent, waitingForEvent, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var source = matching.Length > 0 ? matching : continuations;
        return source
            .SelectMany(c => c.TargetPipelines)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<WorkflowBookmarkStepItem> ProjectPipelineSteps(
        WorkflowSuspensionBookmark bookmark,
        WorkflowDefinition? definition,
        IReadOnlyDictionary<string, IWorkflowStep> stepsById,
        bool failedInContinuation)
    {
        if (definition is null || definition.Steps.Count == 0)
        {
            stepsById.TryGetValue(bookmark.SuspendedAtStepId, out var fallbackStep);
            var fallbackStatus = ResolveSuspendedStepStatus(bookmark.Status, failedInContinuation);
            var fallbackDetail = ResolveSuspendedStepDetail(bookmark, fallbackStatus);

            return
            [
                new WorkflowBookmarkStepItem(
                    Order: 1,
                    StepId: bookmark.SuspendedAtStepId,
                    DisplayName: fallbackStep?.EngineDescriptor.DisplayName ?? bookmark.SuspendedAtStepId,
                    Description: fallbackStep?.EngineDescriptor.Description,
                    Status: fallbackStatus.ToNode(),
                    IsCurrentStep: fallbackStatus is WorkflowBookmarkStepStatus.Paused or WorkflowBookmarkStepStatus.Failed or WorkflowBookmarkStepStatus.TimedOut,
                    IsOptIn: fallbackStep is { DefaultEnabled: false },
                    DetailNote: fallbackDetail)
            ];
        }

        var suspendedIndex = -1;
        for (var i = 0; i < definition.Steps.Count; i++)
        {
            if (string.Equals(definition.Steps[i].StepId, bookmark.SuspendedAtStepId, StringComparison.OrdinalIgnoreCase))
            {
                suspendedIndex = i;
                break;
            }
        }

        var resumeIndex = -1;
        if (!string.IsNullOrWhiteSpace(bookmark.ResumeAtStepId))
        {
            for (var i = 0; i < definition.Steps.Count; i++)
            {
                if (string.Equals(definition.Steps[i].StepId, bookmark.ResumeAtStepId, StringComparison.OrdinalIgnoreCase))
                {
                    resumeIndex = i;
                    break;
                }
            }
        }

        var items = new List<WorkflowBookmarkStepItem>(definition.Steps.Count);
        for (var i = 0; i < definition.Steps.Count; i++)
        {
            var binding = definition.Steps[i];
            stepsById.TryGetValue(binding.StepId, out var step);

            WorkflowBookmarkStepStatus status;
            string? detailNote = null;

            if (suspendedIndex < 0)
            {
                status = bookmark.Status == WorkflowBookmarkStatus.Resumed
                    ? WorkflowBookmarkStepStatus.Completed
                    : WorkflowBookmarkStepStatus.CannotStartYet;
            }
            else if (i < suspendedIndex)
            {
                status = WorkflowBookmarkStepStatus.Completed;
            }
            else if (i == suspendedIndex)
            {
                var failedOnLaterLinearStep = bookmark.Status == WorkflowBookmarkStatus.Failed &&
                                              !failedInContinuation &&
                                              resumeIndex > suspendedIndex;
                status = failedOnLaterLinearStep
                    ? WorkflowBookmarkStepStatus.Completed
                    : ResolveSuspendedStepStatus(bookmark.Status, failedInContinuation);
                detailNote = ResolveSuspendedStepDetail(bookmark, status);
            }
            else
            {
                if (bookmark.Status == WorkflowBookmarkStatus.Resumed)
                {
                    status = WorkflowBookmarkStepStatus.Completed;
                }
                else if (bookmark.Status == WorkflowBookmarkStatus.Failed && !failedInContinuation && i == resumeIndex)
                {
                    status = WorkflowBookmarkStepStatus.Failed;
                    detailNote = bookmark.FailureSummary;
                }
                else if (bookmark.Status is WorkflowBookmarkStatus.TimedOut or WorkflowBookmarkStatus.Cancelled or WorkflowBookmarkStatus.Failed)
                {
                    status = WorkflowBookmarkStepStatus.NotTaken;
                }
                else
                {
                    status = WorkflowBookmarkStepStatus.CannotStartYet;
                }
            }

            var isCurrent = status is WorkflowBookmarkStepStatus.Paused or WorkflowBookmarkStepStatus.Failed or WorkflowBookmarkStepStatus.TimedOut;

            items.Add(new WorkflowBookmarkStepItem(
                Order: i + 1,
                StepId: binding.StepId,
                DisplayName: step?.EngineDescriptor.DisplayName ?? binding.StepId,
                Description: step?.EngineDescriptor.Description,
                Status: status.ToNode(),
                IsCurrentStep: isCurrent,
                IsOptIn: step is { DefaultEnabled: false },
                DetailNote: detailNote));
        }

        return items;
    }

    private static IReadOnlyList<WorkflowBookmarkContinuationBranchItem> ProjectContinuationBranches(
        WorkflowSuspensionBookmark bookmark,
        IReadOnlyList<string> continuationTargets,
        IReadOnlyDictionary<string, WorkflowDefinition> definitionsByName,
        IReadOnlyDictionary<string, IWorkflowStep> stepsById,
        int branchOrder)
    {
        if (continuationTargets.Count == 0)
        {
            return [];
        }

        var branches = new List<WorkflowBookmarkContinuationBranchItem>(continuationTargets.Count);
        foreach (var targetName in continuationTargets)
        {
            definitionsByName.TryGetValue(targetName, out var targetDef);

            var branchSteps = targetDef is not null
                ? targetDef.Steps
                    .Select(s =>
                    {
                        stepsById.TryGetValue(s.StepId, out var step);
                        return new WorkflowBookmarkContinuationStepSummary(
                            StepId: s.StepId,
                            DisplayName: step?.EngineDescriptor.DisplayName ?? s.StepId,
                            IsOptIn: step is { DefaultEnabled: false });
                    })
                    .ToArray()
                : [];

            var isMatchedBranch = !string.IsNullOrWhiteSpace(bookmark.ResumedPipelineName) &&
                                  string.Equals(bookmark.ResumedPipelineName, targetName, StringComparison.OrdinalIgnoreCase);

            var status = bookmark.Status switch
            {
                WorkflowBookmarkStatus.Suspended => WorkflowBookmarkStepStatus.CannotStartYet,
                WorkflowBookmarkStatus.Resumed when isMatchedBranch => WorkflowBookmarkStepStatus.Completed,
                WorkflowBookmarkStatus.Resumed => WorkflowBookmarkStepStatus.NotTaken,
                WorkflowBookmarkStatus.Failed when isMatchedBranch => WorkflowBookmarkStepStatus.Failed,
                WorkflowBookmarkStatus.Failed => WorkflowBookmarkStepStatus.NotTaken,
                WorkflowBookmarkStatus.TimedOut => WorkflowBookmarkStepStatus.NotTaken,
                WorkflowBookmarkStatus.Cancelled => WorkflowBookmarkStepStatus.NotTaken,
                _ => WorkflowBookmarkStepStatus.CannotStartYet
            };

            string? detailNote = status switch
            {
                WorkflowBookmarkStepStatus.Failed => bookmark.FailureSummary,
                WorkflowBookmarkStepStatus.Completed when isMatchedBranch => bookmark.Reason,
                _ => null
            };

            branches.Add(new WorkflowBookmarkContinuationBranchItem(
                Order: branchOrder,
                PipelineName: targetName,
                TriggerEventName: targetDef?.Triggers.FirstOrDefault()?.EventName,
                Steps: branchSteps,
                Status: status.ToNode(),
                IsCurrentStep: status == WorkflowBookmarkStepStatus.Failed,
                DetailNote: detailNote));
        }

        return branches;
    }

    private static WorkflowBookmarkStepStatus ResolveSuspendedStepStatus(
        WorkflowBookmarkStatus bookmarkStatus,
        bool failedInContinuation) =>
        bookmarkStatus switch
        {
            WorkflowBookmarkStatus.Suspended => WorkflowBookmarkStepStatus.Paused,
            WorkflowBookmarkStatus.Resumed => WorkflowBookmarkStepStatus.Completed,
            WorkflowBookmarkStatus.TimedOut => WorkflowBookmarkStepStatus.TimedOut,
            WorkflowBookmarkStatus.Cancelled => WorkflowBookmarkStepStatus.Cancelled,
            WorkflowBookmarkStatus.Failed when failedInContinuation => WorkflowBookmarkStepStatus.Completed,
            WorkflowBookmarkStatus.Failed => WorkflowBookmarkStepStatus.Failed,
            _ => WorkflowBookmarkStepStatus.Paused
        };

    private static string? ResolveSuspendedStepDetail(
        WorkflowSuspensionBookmark bookmark,
        WorkflowBookmarkStepStatus stepStatus) =>
        stepStatus switch
        {
            WorkflowBookmarkStepStatus.Failed => bookmark.FailureSummary,
            WorkflowBookmarkStepStatus.TimedOut => bookmark.FailureSummary,
            WorkflowBookmarkStepStatus.Cancelled => bookmark.Reason,
            _ => null
        };
}
