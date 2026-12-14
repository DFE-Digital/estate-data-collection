using System.Diagnostics;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Telemetry;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.Execution;

/// <summary>
/// Source-generated instrumentation and OpenTelemetry metric emitter for execution and workflow pipeline steps.
/// </summary>
public sealed partial class ProcessExecutionInstrumentation(
    ILogger<ProcessExecutionInstrumentation> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Execution {ScopeContext} [{Action}] step '{ProcessName}' ({Engine}) succeeded in {DurationMs} ms: {Summary}"
    )]
    public partial void ProcessSucceeded(
        string scopeContext,
        string action,
        string processName,
        string? engine,
        long durationMs,
        string? summary);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Execution {ScopeContext} [{Action}] step '{ProcessName}' ({Engine}) found {ItemCount} validation issue(s) in {DurationMs} ms: {Summary}"
    )]
    public partial void ProcessValidationErrorsFound(
        string scopeContext,
        string action,
        string processName,
        string? engine,
        int? itemCount,
        long durationMs,
        string? summary);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Execution {ScopeContext} [{Action}] step '{ProcessName}' ({Engine}) skipped: {Summary}"
    )]
    public partial void ProcessSkipped(
        string scopeContext,
        string action,
        string processName,
        string? engine,
        string? summary);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Execution {ScopeContext} [{Action}] step '{ProcessName}' ({Engine}) reported missing in {DurationMs} ms: {Summary}"
    )]
    public partial void ProcessMissing(
        string scopeContext,
        string action,
        string processName,
        string? engine,
        long durationMs,
        string? summary);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Execution {ScopeContext} [{Action}] step '{ProcessName}' ({Engine}) failed in {DurationMs} ms: {Summary}"
    )]
    public partial void ProcessFailed(
        string scopeContext,
        string action,
        string processName,
        string? engine,
        long durationMs,
        string? summary);

    public void RecordProcess(
        string scopeContext,
        string action,
        string? pipelineName,
        ExecutionTriggerKind triggerKind,
        SubmissionProcessExecution execution)
    {
        switch (execution.Outcome)
        {
            case SubmissionProcessOutcome.Succeeded:
                ProcessSucceeded(scopeContext, action, execution.ProcessName, execution.Engine, execution.DurationMs, execution.Summary);
                break;
            case SubmissionProcessOutcome.ValidationErrorsFound:
                ProcessValidationErrorsFound(scopeContext, action, execution.ProcessName, execution.Engine, execution.ItemCount, execution.DurationMs, execution.Summary);
                break;
            case SubmissionProcessOutcome.Skipped:
                ProcessSkipped(scopeContext, action, execution.ProcessName, execution.Engine, execution.Summary);
                break;
            case SubmissionProcessOutcome.Missing:
                ProcessMissing(scopeContext, action, execution.ProcessName, execution.Engine, execution.DurationMs, execution.Summary);
                break;
            case SubmissionProcessOutcome.Failed:
                ProcessFailed(scopeContext, action, execution.ProcessName, execution.Engine, execution.DurationMs, execution.Summary);
                break;
        }

        var tags = new TagList
        {
            { "execution.action", action },
            { "execution.trigger_kind", triggerKind.ToString() },
            { "process.name", execution.ProcessName },
            { "process.engine", execution.Engine ?? string.Empty },
            { "process.outcome", execution.Outcome.ToString() }
        };

        if (!string.IsNullOrWhiteSpace(pipelineName))
        {
            tags.Add("workflow.pipeline", pipelineName);
        }

        if (!string.IsNullOrWhiteSpace(execution.RuntimeAddress))
        {
            tags.Add("workflow.step.address", execution.RuntimeAddress);
        }

        EstateDataCollectionTelemetry.ProcessExecutions.Add(1, tags);
        EstateDataCollectionTelemetry.ProcessDurationMs.Record(execution.DurationMs, tags);
    }

    public void RecordAuditAction(string action, SubmissionAuditOutcomeStatus outcomeStatus, int httpStatus)
    {
        var tags = new TagList
        {
            { "submission.action", action },
            { "outcome.status", outcomeStatus.ToString() },
            { "http.status", httpStatus }
        };

        EstateDataCollectionTelemetry.SubmissionAuditEvents.Add(1, tags);
    }
}
