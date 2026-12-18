using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// <see cref="WorkflowStepGovernanceTier.SchemaConfigurable"/> (Default: Off) non-destructive clean-triage step
/// delegating to <see cref="IFileInspectorCoordinator"/> under the strict dual-gated GPS policy
/// (<c>Files:AllowGpsMetadataExtraction &amp;&amp; SchemaFilePolicy.ExtractGpsCoordinates</c>) (ADR 0032, ADR 0033).
/// </summary>
public sealed class FileMetadataInspectionWorkflowStep(
    IFileInspectorCoordinator inspectorCoordinator
) : WorkflowStepBase
{
    public const string Address = "file-metadata-inspection";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileTriage };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "File Metadata Inspection",
        Kind: ValidationEngineKinds.FileTriage,
        Description: "Opt-in non-destructive metadata inspection (image dimensions/EXIF, PDF page count/signatures) with dual-gated GPS extraction.");

    public override string StepName => Address;

    public override bool DefaultEnabled => false;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SchemaConfigurable;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FileMetadataInspection;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var triage = context.GetRequiredItem<FileTriageContextItem>();
        var envelope = triage.Envelope;

        // Dual opt-in AND gate for GPS coordinates (ADR 0032, ADR 0033).
        var allowGps = triage.FileOptions.AllowGpsMetadataExtraction &&
                       triage.EffectiveFilePolicy?.ExtractGpsCoordinates == true;

        var policy = new FileMetadataExtractionPolicy(AllowGpsCoordinates: allowGps);
        var input = new FileInspectionInput(
            FileId: envelope.FileId,
            SubmissionId: envelope.SubmissionId,
            SanitisedFileName: envelope.SanitisedFileName,
            Extension: envelope.Extension,
            DeclaredContentType: envelope.DeclaredContentType,
            ActualSizeBytes: triage.VerifiedSizeBytes ?? envelope.DeclaredSizeBytes,
            HeaderBytes: triage.HeaderBytes,
            MaxOfficeZipEntries: triage.FileOptions.MaxOfficeZipEntries,
            DetectedContentType: triage.DetectedContentType);

        var inspectResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () => inspectorCoordinator.InspectAsync(
                input,
                policy,
                openSeekableStreamAsync: _ =>
                {
                    var view = triage.OpenSeekableContentView();
                    return Task.FromResult(view is not null
                        ? Result<Stream>.Success(view)
                        : Result<Stream>.Failure(Error.Failure(
                            ErrorCodes.StorageReadFailed,
                            new { Message = "Verified content stream is unavailable for metadata inspection." })));
                },
                cancellationToken),
            res => new ProcessStepDetails(
                ItemCount: res.Traces.Count,
                Summary: res.Metadata is not null
                    ? $"Extracted structural metadata via {res.Traces.Count} inspector(s)."
                    : $"No metadata extracted across {res.Traces.Count} inspector(s)."),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 1,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (inspectResult.IsFailure)
        {
            // Metadata inspection is non-destructive enrichment; never reject a clean file on optional metadata faults.
            return new WorkflowStepOutcome(
                Succeeded: true,
                Summary: $"Metadata inspection skipped due to non-fatal error: {inspectResult.Error.Description ?? inspectResult.Error.Code}",
                ItemsEvaluated: 0);
        }

        var outcome = inspectResult.Value;
        foreach (var trace in outcome.Traces)
        {
            context.EngineTraces.Add(trace with { RuntimeAddress = stepContext.RuntimeAddress });
        }

        triage.ExtractedMetadata = outcome.Metadata;

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: outcome.Metadata is not null
                ? $"Extracted structural metadata for '{envelope.SanitisedFileName}'."
                : $"No metadata inspectors matched '{envelope.Extension}'.",
            ItemsEvaluated: outcome.Traces.Count,
            SuppressRunnerTrace: outcome.Traces.Count > 0);
    }
}
