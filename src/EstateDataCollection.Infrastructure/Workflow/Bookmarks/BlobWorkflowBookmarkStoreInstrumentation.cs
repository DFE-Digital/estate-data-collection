using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Infrastructure.Workflow.Bookmarks;

public sealed partial class BlobWorkflowBookmarkStoreInstrumentation(
    ILogger<BlobWorkflowBookmarkStore> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Saved workflow bookmark for pipeline {PipelineName} (correlation {CorrelationKey}, status {Status}, originExecution {OriginExecutionId}, trace {TraceId}) at {BlobName}"
    )]
    public partial void BookmarkSaved(
        string pipelineName,
        string correlationKey,
        string status,
        Guid originExecutionId,
        string traceId,
        string blobName);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Concurrency conflict while saving workflow bookmark for pipeline {PipelineName} (correlation {CorrelationKey}): {Error}"
    )]
    public partial void BookmarkConcurrencyConflict(string pipelineName, string correlationKey, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to save workflow bookmark for pipeline {PipelineName} (correlation {CorrelationKey}): {Error}"
    )]
    public partial void BookmarkSaveFailed(string pipelineName, string correlationKey, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to read workflow bookmark for pipeline {PipelineName} (correlation {CorrelationKey}): {Error}"
    )]
    public partial void BookmarkReadFailed(string pipelineName, string correlationKey, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to list workflow bookmarks (pipeline={PipelineName}): {Error}"
    )]
    public partial void BookmarkListFailed(string pipelineName, string error);
}
