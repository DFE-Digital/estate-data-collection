using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Cde;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.Validators.Workflow.Steps;

/// <summary>
/// Source-generated structured instrumentation for <see cref="CdeViewEnrichmentWorkflowStep"/> (ADR 0005).
/// </summary>
public sealed partial class CdeViewEnrichmentInstrumentation(
    ILogger<CdeViewEnrichmentWorkflowStep> logger
) : IInstrumentation
{
    [LoggerMessage(
        EventId = 1400,
        Level = LogLevel.Warning,
        Message = "CDE view '{ViewAddress}' (alias '{Alias}') exceeded MaxMaterializedRows ({MaxRows}) at '{RuntimeAddress}'. Materialisation was capped at {MaxRows} row(s).")]
    public partial void ViewRowLimitExceeded(string viewAddress, string alias, int maxRows, string runtimeAddress);

    [LoggerMessage(
        EventId = 1401,
        Level = LogLevel.Warning,
        Message = "CDE view '{ViewAddress}' (alias '{Alias}') returned status '{Status}' at '{RuntimeAddress}': {Message}")]
    public partial void ViewUnavailableOrUnconfigured(
        string viewAddress,
        string alias,
        CdeViewResponseStatus status,
        string runtimeAddress,
        string message);
}
