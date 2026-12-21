using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;

public sealed class ListSubmissionFilesUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionEvaluationService evaluationService,
    ISubmissionFileStore fileStore,
    ISubmissionFileReadinessEvaluator readinessEvaluator,
    IOptions<FileManagementOptions> fileOptions,
    ListSubmissionFilesUseCaseInstrumentation instrumentation,
    IActorContext? actorContext = null
) : IUseCase<ListSubmissionFilesResult, ListSubmissionFilesRequest>
{
    public async Task<Result<ListSubmissionFilesResult>> ExecuteAsync(
        ListSubmissionFilesRequest request,
        CancellationToken cancellationToken = default)
    {
        var sessionResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.GetSession,
            () => submissionInfrastructure.GetSessionAsync(request.SubmissionId, cancellationToken),
            loaded => new ProcessStepDetails(
                Summary: loaded.IsFinalised ? SubmissionMessages.SessionFinalised : SubmissionMessages.DraftSessionLoaded));

        if (sessionResult.IsFailure)
        {
            return sessionResult.Error;
        }

        var session = sessionResult.Value;
        ExecutionScope.Current?.SetSubmissionContext(
            session,
            evaluationService.BuildAuditIdentifier(session));

        var ownershipCheck = SubmissionOwnershipGuard.Authorise(session, actorContext);
        if (ownershipCheck.IsFailure)
        {
            return ownershipCheck.Error;
        }

        SchemaFilePolicy? schemaFilePolicy = null;
        var resolvedSchema = await evaluationService.ResolveSchemaForSessionAsync(session, cancellationToken);
        if (resolvedSchema.IsSuccess)
        {
            schemaFilePolicy = resolvedSchema.Value.Metadata.FilePolicy;
        }

        var opts = fileOptions.Value;
        var now = DateTimeOffset.UtcNow;

        IReadOnlyList<SubmissionFilePublicDto> projectedFiles;
        SubmissionFilesSummaryDto summary;
        string weakETag;

        if (session.IsFinalised && !string.IsNullOrWhiteSpace(session.ProcessedBundlePrefix))
        {
            var manifestResult = await fileStore.ReadManifestAsync(session.ProcessedBundlePrefix, cancellationToken);
            if (manifestResult.IsFailure)
            {
                return manifestResult.Error;
            }

            if (manifestResult.Value is { } manifest)
            {
                var readiness = readinessEvaluator.EvaluateFinalisedManifest(manifest, schemaFilePolicy);
                summary = readiness.Summary;

                var combined = new List<SubmissionFilePublicDto>(manifest.Files.Count + manifest.RejectedFiles.Count);
                combined.AddRange(manifest.Files.Select(f => SubmissionFilePublicMapper.FromPromotedEntry(session.SubmissionId, f)));
                combined.AddRange(manifest.RejectedFiles.Select(r => SubmissionFilePublicMapper.FromRejectedEntry(session.SubmissionId, r)));

                projectedFiles = ApplyFilters(combined, request.Category, request.IncludeDeleted);
                weakETag = SubmissionFilePublicMapper.ComputeWeakListETag(
                    session.SubmissionId,
                    projectedFiles.Select(f => (f.FileId, f.Status.Key, (string?)null, f.UpdatedAtUtc, f.IsScanStale)));

                return FinaliseResponse(session, request, opts, projectedFiles, summary, weakETag);
            }
        }

        var listResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.ListFileEnvelopes,
            () => fileStore.ListEnvelopesAsync(session.SubmissionId, cancellationToken),
            items => new ProcessStepDetails(
                ItemCount: items.Count,
                Summary: $"Loaded {items.Count} file envelope(s)."));

        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        var records = listResult.Value;
        var envelopes = records.Select(r => r.Envelope).ToArray();
        var draftReadiness = readinessEvaluator.EvaluateEnvelopes(session.SubmissionId, envelopes, schemaFilePolicy, now);
        summary = draftReadiness.Summary;

        var etagLookup = records.ToDictionary(r => r.Envelope.FileId, r => r.ETag);
        var mapped = envelopes
            .Select(e => SubmissionFilePublicMapper.FromEnvelope(e, now, opts.ScanTimeoutMinutes))
            .ToArray();

        projectedFiles = ApplyFilters(mapped, request.Category, request.IncludeDeleted);
        weakETag = SubmissionFilePublicMapper.ComputeWeakListETag(
            session.SubmissionId,
            projectedFiles.Select(f => (
                f.FileId,
                f.Status.Key,
                etagLookup.TryGetValue(f.FileId, out var tag) ? tag : null,
                f.UpdatedAtUtc,
                f.IsScanStale)));

        return FinaliseResponse(session, request, opts, projectedFiles, summary, weakETag);
    }

    private ListSubmissionFilesResult FinaliseResponse(
        SubmissionSession session,
        ListSubmissionFilesRequest request,
        FileManagementOptions opts,
        IReadOnlyList<SubmissionFilePublicDto> files,
        SubmissionFilesSummaryDto summary,
        string weakETag)
    {
        var isNotModified = SubmissionFilePublicMapper.ETagMatches(request.IfNoneMatch, weakETag);

        ApplyReadAuditPolicy(opts.ReadAuditMode, isNotModified, files.Count);

        instrumentation.SubmissionFilesListed(session.SubmissionId, files.Count, session.IsFinalised, isNotModified);

        return new ListSubmissionFilesResult(
            SubmissionId: session.SubmissionId,
            Files: files,
            Summary: summary,
            ETag: weakETag,
            IsNotModified: isNotModified);
    }

    private static IReadOnlyList<SubmissionFilePublicDto> ApplyFilters(
        IReadOnlyList<SubmissionFilePublicDto> items,
        string? category,
        bool includeDeleted)
    {
        IEnumerable<SubmissionFilePublicDto> query = items;

        if (!includeDeleted)
        {
            query = query.Where(f => f.Status.Key != SubmissionFileStatus.Deleted);
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var trimmed = category.Trim();
            query = query.Where(f => string.Equals(f.Category, trimmed, StringComparison.OrdinalIgnoreCase));
        }

        return query.ToArray();
    }

    private static void ApplyReadAuditPolicy(FileReadAuditMode mode, bool isNotModified, int count)
    {
        if (mode == FileReadAuditMode.None ||
            (mode == FileReadAuditMode.ResponsesOnly && isNotModified))
        {
            ExecutionScope.Current?.SuppressAudit();
            return;
        }

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
            httpStatus: isNotModified ? 304 : 200,
            message: isNotModified
                ? "Submission file listing unchanged (304 Not Modified)."
                : $"Returned {count} submission file attachment(s).");
    }
}
