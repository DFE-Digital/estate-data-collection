using System.Diagnostics.CodeAnalysis;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Abstraction.Submissions;

/// <summary>
/// Explicit DI-scoped request cache for submission sessions, draft chunk inventories, precomputed merged snapshots,
/// and file envelope lists—separating persistence caching from <see cref="ExecutionScope"/> telemetry/audit concerns (ADR 0036).
/// </summary>
public interface ISubmissionRequestCache : IApplication
{
    bool TryGetSession(Guid submissionId, [NotNullWhen(true)] out SubmissionSession? session);
    void SetSession(SubmissionSession session);

    bool TryGetDraftChunks(Guid submissionId, [NotNullWhen(true)] out IReadOnlyList<SubmissionDraftItem>? chunks, out bool hasTimestampedChunks);
    void SetDraftChunks(Guid submissionId, IReadOnlyList<SubmissionDraftItem> chunks, bool hasTimestampedChunks);

    bool TryGetPrecomputedSnapshot(Guid submissionId, string rawChunkJson, [NotNullWhen(true)] out string? mergedSnapshotJson);
    void SetPrecomputedSnapshot(PrecomputedDraftSnapshot snapshot);
    void ClearDraftCaches(Guid submissionId);

    bool TryGetFileEnvelopes(Guid submissionId, [NotNullWhen(true)] out IReadOnlyList<SubmissionFileRecord>? records);
    void SetFileEnvelopes(Guid submissionId, IReadOnlyList<SubmissionFileRecord> records);
    void ClearFileEnvelopes(Guid submissionId);
}

public sealed class SubmissionRequestCache : ISubmissionRequestCache
{
    private readonly Dictionary<Guid, SubmissionSession> _sessions = [];
    private readonly Dictionary<Guid, (IReadOnlyList<SubmissionDraftItem> Chunks, bool HasTimestamped)> _draftChunks = [];
    private readonly Dictionary<Guid, PrecomputedDraftSnapshot> _snapshots = [];
    private readonly Dictionary<Guid, IReadOnlyList<SubmissionFileRecord>> _fileEnvelopes = [];

    public bool TryGetSession(Guid submissionId, [NotNullWhen(true)] out SubmissionSession? session)
        => _sessions.TryGetValue(submissionId, out session);

    public void SetSession(SubmissionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _sessions[session.SubmissionId] = session;
    }

    public bool TryGetDraftChunks(
        Guid submissionId,
        [NotNullWhen(true)] out IReadOnlyList<SubmissionDraftItem>? chunks,
        out bool hasTimestampedChunks)
    {
        if (_draftChunks.TryGetValue(submissionId, out var entry))
        {
            chunks = entry.Chunks;
            hasTimestampedChunks = entry.HasTimestamped;
            return true;
        }

        chunks = null;
        hasTimestampedChunks = false;
        return false;
    }

    public void SetDraftChunks(Guid submissionId, IReadOnlyList<SubmissionDraftItem> chunks, bool hasTimestampedChunks)
    {
        _draftChunks[submissionId] = (chunks, hasTimestampedChunks);
    }

    public bool TryGetPrecomputedSnapshot(
        Guid submissionId,
        string rawChunkJson,
        [NotNullWhen(true)] out string? mergedSnapshotJson)
    {
        if (_snapshots.TryGetValue(submissionId, out var snapshot) &&
            string.Equals(snapshot.RawChunkJson, rawChunkJson, StringComparison.Ordinal))
        {
            mergedSnapshotJson = snapshot.MergedSnapshotJson;
            return true;
        }

        mergedSnapshotJson = null;
        return false;
    }

    public void SetPrecomputedSnapshot(PrecomputedDraftSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshots[snapshot.SubmissionId] = snapshot;
    }

    public void ClearDraftCaches(Guid submissionId)
    {
        _draftChunks.Remove(submissionId);
        _snapshots.Remove(submissionId);
    }

    public bool TryGetFileEnvelopes(Guid submissionId, [NotNullWhen(true)] out IReadOnlyList<SubmissionFileRecord>? records)
        => _fileEnvelopes.TryGetValue(submissionId, out records);

    public void SetFileEnvelopes(Guid submissionId, IReadOnlyList<SubmissionFileRecord> records)
    {
        _fileEnvelopes[submissionId] = records;
    }

    public void ClearFileEnvelopes(Guid submissionId)
    {
        _fileEnvelopes.Remove(submissionId);
    }
}
