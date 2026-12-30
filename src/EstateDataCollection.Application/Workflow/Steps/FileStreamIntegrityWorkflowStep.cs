using System.Security.Cryptography;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// <see cref="WorkflowStepGovernanceTier.SecurityInvariant"/> step that opens the Landing blob pinned to
/// Defender's scanned ETag (<c>IfMatch</c>), enforces 0-byte, actual per-file size, and cumulative submission
/// size ceilings while streaming once through incremental SHA-256 hashing (ADR 0032, ADR 0033).
/// </summary>
public sealed class FileStreamIntegrityWorkflowStep(
    ILandingBlobStore landingBlobStore
) : WorkflowStepBase
{
    public const string Address = "file-stream-integrity";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileTriage };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "File Stream Integrity & ETag Pinning",
        Kind: ValidationEngineKinds.FileTriage,
        Description: "Pins Landing download to Defender's scanned ETag (preventing TOCTOU overwrites), enforces actual byte ceilings, and computes verified SHA-256.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SecurityInvariant;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FileStreamIntegrity;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var triage = context.GetRequiredItem<FileTriageContextItem>();
        var envelope = triage.Envelope;
        var landingBlobName = envelope.LandingBlobName
                              ?? landingBlobStore.BuildLandingBlobName(envelope.SubmissionId, envelope.FileId);

        var openResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () => landingBlobStore.OpenReadWithETagAsync(landingBlobName, triage.ScannedETag, cancellationToken),
            opened => new ProcessStepDetails(
                ItemCount: 1,
                Summary: opened.IsETagMismatch
                    ? "Landing blob ETag mismatch detected (TOCTOU)."
                    : opened.IsNotFound
                        ? "Landing blob not found."
                        : $"Opened landing blob '{landingBlobName}' ({opened.ContentLength:N0} bytes)."),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 1,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (openResult.IsFailure)
        {
            triage.IsTransientFailure = true;
            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: true,
                Summary: openResult.Error.Description ?? openResult.Error.Code,
                IsTransientFailure: true);
        }

        await using var opened = openResult.Value;

        if (opened.IsETagMismatch)
        {
            triage.IsETagMismatch = true;
            triage.RejectionCode = FilePublicFailureCode.FileRejectedInvalidType;
            triage.RejectionPublicReason = FileMessages.GenericInvalidFailureReason;
            triage.RejectionInternalDetail =
                $"Landing blob ETag mismatch for file '{envelope.FileId}' (expected scanned ETag '{triage.ScannedETag}'). Potential TOCTOU overwrite.";

            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: true,
                Summary: triage.RejectionInternalDetail,
                ItemsEvaluated: 1,
                ViolationCount: 1);
        }

        if (opened.IsNotFound || opened.Content is null)
        {
            triage.IsMissingFromLanding = true;
            triage.RejectionCode = FilePublicFailureCode.FileRejectedInvalidType;
            triage.RejectionPublicReason = FileMessages.GenericInvalidFailureReason;
            triage.RejectionInternalDetail = $"Landing blob '{landingBlobName}' was not found during clean triage.";

            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: true,
                Summary: triage.RejectionInternalDetail,
                ItemsEvaluated: 1,
                ViolationCount: 1);
        }

        var maxFileBytes = ResolveEffectiveMaxFileBytes(triage);
        var maxSubmissionBytes = ResolveEffectiveMaxSubmissionBytes(triage);
        var existingOtherBytes = ComputeOtherActiveSubmissionBytes(triage);

        if (opened.ContentLength <= 0)
        {
            return Reject(
                triage,
                FilePublicFailureCode.FileRejectedEmptyOrOversized,
                FileMessages.GenericInvalidFailureReason,
                $"Uploaded file '{envelope.SanitisedFileName}' is 0 bytes.");
        }

        if (opened.ContentLength > maxFileBytes)
        {
            return Reject(
                triage,
                FilePublicFailureCode.FileRejectedEmptyOrOversized,
                FileMessages.GenericInvalidFailureReason,
                $"Actual uploaded size ({opened.ContentLength:N0} bytes) exceeds maximum permitted file size ({maxFileBytes:N0} bytes).");
        }

        if (existingOtherBytes + opened.ContentLength > maxSubmissionBytes)
        {
            return Reject(
                triage,
                FilePublicFailureCode.FileRejectedEmptyOrOversized,
                FileMessages.GenericInvalidFailureReason,
                $"Actual uploaded size ({opened.ContentLength:N0} bytes) pushes submission total ({existingOtherBytes + opened.ContentLength:N0} bytes) above ceiling ({maxSubmissionBytes:N0} bytes).");
        }

        // Stream sequentially once: hash incrementally, capture leading 64 KB header bytes, and buffer
        // in-memory (<= 4 MB) or in a bounded temp file under /tmp/edc-file-triage/ cleaned up on DisposeAsync.
        var useTempFile = opened.ContentLength > FileTriageContextItem.InMemoryBufferThresholdBytes;
        string? tempPath = null;
        Stream targetStream;

        if (useTempFile)
        {
            var spoolDir = Path.Combine(Path.GetTempPath(), "edc-file-triage");
            Directory.CreateDirectory(spoolDir);
            tempPath = Path.Combine(spoolDir, $"{envelope.FileId:N}_{Guid.NewGuid():N}.bin");
            targetStream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);
        }
        else
        {
            targetStream = new MemoryStream((int)Math.Min(opened.ContentLength, FileTriageContextItem.InMemoryBufferThresholdBytes));
        }

        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var headerBuffer = new byte[Math.Min(opened.ContentLength, FileTriageContextItem.MaxHeaderBytes)];
            var headerFilled = 0;
            var buffer = new byte[81920];
            long totalRead = 0;

            int bytesRead;
            while ((bytesRead = await opened.Content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > maxFileBytes)
                {
                    await DisposeSpoolAsync(targetStream, tempPath);
                    return Reject(
                        triage,
                        FilePublicFailureCode.FileRejectedEmptyOrOversized,
                        FileMessages.GenericInvalidFailureReason,
                        $"Streamed byte count ({totalRead:N0}) exceeded maximum permitted file size ({maxFileBytes:N0} bytes).");
                }

                if (existingOtherBytes + totalRead > maxSubmissionBytes)
                {
                    await DisposeSpoolAsync(targetStream, tempPath);
                    return Reject(
                        triage,
                        FilePublicFailureCode.FileRejectedEmptyOrOversized,
                        FileMessages.GenericInvalidFailureReason,
                        $"Streamed byte count pushes submission total above ceiling ({maxSubmissionBytes:N0} bytes).");
                }

                hasher.AppendData(buffer, 0, bytesRead);

                if (headerFilled < headerBuffer.Length)
                {
                    var toCopy = Math.Min(bytesRead, headerBuffer.Length - headerFilled);
                    Buffer.BlockCopy(buffer, 0, headerBuffer, headerFilled, toCopy);
                    headerFilled += toCopy;
                }

                await targetStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }

            if (totalRead <= 0)
            {
                await DisposeSpoolAsync(targetStream, tempPath);
                return Reject(
                    triage,
                    FilePublicFailureCode.FileRejectedEmptyOrOversized,
                    FileMessages.GenericInvalidFailureReason,
                    $"Uploaded file '{envelope.SanitisedFileName}' yielded 0 bytes during streaming.");
            }

            await targetStream.FlushAsync(cancellationToken);
            targetStream.Position = 0;

            var sha256 = Convert.ToHexString(hasher.GetCurrentHash()).ToLowerInvariant();
            triage.VerifiedSizeBytes = totalRead;
            triage.VerifiedSha256 = sha256;
            triage.HeaderBytes = headerBuffer.AsMemory(0, headerFilled);
            triage.AttachBufferedContent(targetStream, tempPath);

            return new WorkflowStepOutcome(
                Succeeded: true,
                Summary: $"Verified stream integrity for '{envelope.SanitisedFileName}' ({totalRead:N0} bytes, sha256={sha256[..12]}...).",
                ItemsEvaluated: 1);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await DisposeSpoolAsync(targetStream, tempPath);
            triage.IsTransientFailure = true;
            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: true,
                Summary: $"Transient stream error while reading landing blob: {ex.Message}",
                IsTransientFailure: true);
        }
    }

    private static WorkflowStepOutcome Reject(
        FileTriageContextItem triage,
        FilePublicFailureCode code,
        string publicReason,
        string internalDetail)
    {
        triage.RejectionCode = code;
        triage.RejectionPublicReason = publicReason;
        triage.RejectionInternalDetail = internalDetail;

        return new WorkflowStepOutcome(
            Succeeded: false,
            HaltPipeline: true,
            Summary: internalDetail,
            ItemsEvaluated: 1,
            ViolationCount: 1);
    }

    private static long ResolveEffectiveMaxFileBytes(FileTriageContextItem triage)
    {
        var platformCeilingMb = Math.Max(1, triage.FileOptions.MaxFileSizeMb);
        var schemaMb = triage.EffectiveFilePolicy?.MaxFileSizeMb;
        var effectiveMb = schemaMb.HasValue ? Math.Min(schemaMb.Value, platformCeilingMb) : platformCeilingMb;

        if (!string.IsNullOrWhiteSpace(triage.Envelope.Category) &&
            triage.EffectiveFilePolicy?.Categories is { Count: > 0 } categories)
        {
            var cat = categories.FirstOrDefault(c =>
                string.Equals(c.Name, triage.Envelope.Category, StringComparison.OrdinalIgnoreCase));
            if (cat?.MaxFileSizeMb is { } catMax && catMax > 0)
            {
                effectiveMb = Math.Min(effectiveMb, catMax);
            }
        }

        return (long)effectiveMb * 1024L * 1024L;
    }

    private static long ResolveEffectiveMaxSubmissionBytes(FileTriageContextItem triage)
    {
        var platformCeilingMb = Math.Max(1, triage.FileOptions.MaxSubmissionTotalSizeMb);
        var schemaMb = triage.EffectiveFilePolicy?.MaxSubmissionTotalSizeMb;
        var effectiveMb = schemaMb.HasValue ? Math.Min(schemaMb.Value, platformCeilingMb) : platformCeilingMb;
        return (long)effectiveMb * 1024L * 1024L;
    }

    private static long ComputeOtherActiveSubmissionBytes(FileTriageContextItem triage)
    {
        long total = 0;
        var now = triage.OccurredAtUtc;
        foreach (var existing in triage.ExistingSubmissionEnvelopes)
        {
            if (existing.FileId == triage.Envelope.FileId)
            {
                continue;
            }

            var status = existing.GetEffectiveStatus(now);
            if (status is SubmissionFileStatus.AwaitingUpload or
                SubmissionFileStatus.Scanning or
                SubmissionFileStatus.PostProcessing or
                SubmissionFileStatus.Ready or
                SubmissionFileStatus.Promoted)
            {
                total += existing.EffectiveSizeBytes;
            }
        }

        return total;
    }

    private static async Task DisposeSpoolAsync(Stream stream, string? tempPath)
    {
        await stream.DisposeAsync();
        if (!string.IsNullOrWhiteSpace(tempPath))
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup failure.
            }
        }
    }
}
