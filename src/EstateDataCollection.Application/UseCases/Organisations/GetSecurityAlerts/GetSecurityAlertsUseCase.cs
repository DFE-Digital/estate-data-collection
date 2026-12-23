using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;

/// <summary>
/// Read-only Admin Operator use case aggregating organisation malware security flags under
/// Core <c>organisations/security-flags/**</c> and enriching them with <see cref="OrganisationEnvelope"/>
/// display names and lifecycle status (ADR 0023, ADR 0033, ADR 0034).
/// </summary>
public sealed class GetSecurityAlertsUseCase(
    IOrganisationSecurityFlagStore securityFlagStore,
    IOrganisationEnvelopeStore organisationEnvelopeStore,
    TimeProvider? timeProvider = null
) : IUseCase<GetSecurityAlertsResult, GetSecurityAlertsRequest>
{
    public async Task<Result<GetSecurityAlertsResult>> ExecuteAsync(
        GetSecurityAlertsRequest request,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = timeProvider?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        var selectedOrgKey = string.IsNullOrWhiteSpace(request.OrgKey)
            ? null
            : OrganisationEnvelope.NormaliseOrgKey(request.OrgKey);
        if (string.IsNullOrWhiteSpace(selectedOrgKey))
        {
            selectedOrgKey = string.IsNullOrWhiteSpace(request.OrgKey) ? null : request.OrgKey.Trim();
        }

        var query = string.IsNullOrWhiteSpace(request.Query) ? null : request.Query.Trim();

        var summariesResult = await securityFlagStore.ListSummariesAsync(cancellationToken);
        if (summariesResult.IsFailure)
        {
            return summariesResult.Error;
        }

        var envelopesByOrgKey = new Dictionary<string, OrganisationEnvelope>(StringComparer.OrdinalIgnoreCase);
        var envelopesResult = await organisationEnvelopeStore.ListAsync(cancellationToken: cancellationToken);
        if (envelopesResult is { IsSuccess: true, Value: not null })
        {
            foreach (var envelope in envelopesResult.Value)
            {
                envelopesByOrgKey[envelope.OrgKey] = envelope;
                var normalised = OrganisationEnvelope.NormaliseOrgKey(envelope.OrgKey);
                if (!string.IsNullOrWhiteSpace(normalised))
                {
                    envelopesByOrgKey.TryAdd(normalised, envelope);
                }
            }
        }

        var allJoinedSummaries = summariesResult.Value
            .Select(summary => JoinWithEnvelope(summary, envelopesByOrgKey))
            .OrderByDescending(s => s.LastIncidentAtUtc)
            .ThenByDescending(s => s.TotalIncidents)
            .ThenBy(s => s.OrgKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var cutoff24h = nowUtc.AddHours(-24);
        var totalOrgsFlagged = allJoinedSummaries.Length;
        var totalIncidents = allJoinedSummaries.Sum(s => s.TotalIncidents);
        var activeLast24h = allJoinedSummaries.Count(s => s.LastIncidentAtUtc.HasValue && s.LastIncidentAtUtc.Value >= cutoff24h);
        var suspendedOrRevoked = allJoinedSummaries.Count(s =>
            s.OrganisationStatus?.Key is OrganisationStatus.Suspended or OrganisationStatus.Revoked);

        var availableOrgKeys = allJoinedSummaries
            .Select(s => s.OrgKey)
            .Concat(selectedOrgKey is not null ? [selectedOrgKey] : [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var filteredSummaries = allJoinedSummaries
            .Where(s => selectedOrgKey is null || string.Equals(s.OrgKey, selectedOrgKey, StringComparison.OrdinalIgnoreCase))
            .Where(s => MatchesSummaryQuery(s, query))
            .ToArray();

        OrganisationSecurityAlertSummary? selectedOrganisation = null;
        IReadOnlyList<OrganisationSecurityFlag> selectedFlags = [];

        if (selectedOrgKey is not null)
        {
            var flagsResult = await securityFlagStore.ListFlagsAsync(selectedOrgKey, cancellationToken);
            if (flagsResult.IsFailure)
            {
                return flagsResult.Error;
            }

            selectedFlags = flagsResult.Value
                .Where(f => MatchesFlagQuery(f, query))
                .ToArray();

            selectedOrganisation = allJoinedSummaries
                .FirstOrDefault(s => string.Equals(s.OrgKey, selectedOrgKey, StringComparison.OrdinalIgnoreCase));

            if (selectedOrganisation is null)
            {
                envelopesByOrgKey.TryGetValue(selectedOrgKey, out var envelope);
                selectedOrganisation = new OrganisationSecurityAlertSummary(
                    OrgKey: envelope?.OrgKey ?? selectedOrgKey,
                    DisplayName: envelope?.DisplayName,
                    OrganisationStatus: envelope is not null ? envelope.Status.ToNode() : null,
                    ActorType: envelope is not null ? envelope.ActorType.ToNode() : null,
                    TotalIncidents: flagsResult.Value.Count,
                    FirstIncidentAtUtc: flagsResult.Value.Count > 0 ? flagsResult.Value.Min(f => f.OccurredAtUtc) : null,
                    LastIncidentAtUtc: flagsResult.Value.Count > 0 ? flagsResult.Value.Max(f => f.OccurredAtUtc) : null,
                    LastEventId: flagsResult.Value.FirstOrDefault()?.EventId,
                    LastSubmissionId: flagsResult.Value.FirstOrDefault()?.SubmissionId,
                    LastFileId: flagsResult.Value.FirstOrDefault()?.FileId,
                    RecentMalwareNames: flagsResult.Value
                        .SelectMany(f => f.MalwareNamesFound ?? [])
                        .Where(m => !string.IsNullOrWhiteSpace(m))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray());
            }
        }

        var isStorageBacked = securityFlagStore is not NullOrganisationSecurityFlagStore;

        return new GetSecurityAlertsResult(
            Summaries: filteredSummaries,
            TotalOrganisationsFlagged: totalOrgsFlagged,
            TotalIncidents: totalIncidents,
            OrganisationsActiveLast24Hours: activeLast24h,
            SuspendedOrRevokedOrganisations: suspendedOrRevoked,
            SelectedOrgKey: selectedOrgKey,
            SelectedOrganisation: selectedOrganisation,
            SelectedOrganisationFlags: selectedFlags,
            AvailableOrgKeys: availableOrgKeys,
            Query: query,
            IsStorageBacked: isStorageBacked,
            EvaluatedAtUtc: nowUtc);
    }

    private static OrganisationSecurityAlertSummary JoinWithEnvelope(
        OrganisationSecurityFlagSummary summary,
        IReadOnlyDictionary<string, OrganisationEnvelope> envelopesByOrgKey)
    {
        if (!envelopesByOrgKey.TryGetValue(summary.OrgKey, out var envelope))
        {
            var normalised = OrganisationEnvelope.NormaliseOrgKey(summary.OrgKey);
            if (!string.IsNullOrWhiteSpace(normalised))
            {
                envelopesByOrgKey.TryGetValue(normalised, out envelope);
            }
        }

        return new OrganisationSecurityAlertSummary(
            OrgKey: summary.OrgKey,
            DisplayName: envelope?.DisplayName,
            OrganisationStatus: envelope is not null ? envelope.Status.ToNode() : null,
            ActorType: envelope is not null ? envelope.ActorType.ToNode() : null,
            TotalIncidents: summary.TotalIncidents,
            FirstIncidentAtUtc: summary.FirstIncidentAtUtc,
            LastIncidentAtUtc: summary.LastIncidentAtUtc,
            LastEventId: summary.LastEventId,
            LastSubmissionId: summary.LastSubmissionId,
            LastFileId: summary.LastFileId,
            RecentMalwareNames: summary.RecentMalwareNames ?? []);
    }

    private static bool MatchesSummaryQuery(OrganisationSecurityAlertSummary summary, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        return summary.OrgKey.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (summary.DisplayName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (summary.OrganisationStatus?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (summary.LastSubmissionId?.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               summary.RecentMalwareNames.Any(m => m.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesFlagQuery(OrganisationSecurityFlag flag, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        return flag.OrgKey.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               flag.SanitisedFileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               flag.SubmissionId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
               flag.FileId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
               flag.EventId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (flag.DefenderCorrelationId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (flag.UploadedByActorId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (flag.QuarantineBlobName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (flag.MalwareNamesFound?.Any(m => m.Contains(query, StringComparison.OrdinalIgnoreCase)) ?? false);
    }
}
