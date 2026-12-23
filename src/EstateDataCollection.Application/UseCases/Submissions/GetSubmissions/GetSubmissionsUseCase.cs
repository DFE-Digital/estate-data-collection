using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;

public sealed class GetSubmissionsUseCase(
    ISchemaRegistry schemaRegistry,
    ISubmissionQueryRepository queryRepository,
    IOrganisationEnvelopeStore? organisationEnvelopeStore = null
) : IUseCase<GetSubmissionsResult, GetSubmissionsRequest>
{
    public async Task<Result<GetSubmissionsResult>> ExecuteAsync(
        GetSubmissionsRequest request,
        CancellationToken cancellationToken = default)
    {
        var schemasResult = await schemaRegistry.ListSchemasAsync(null, cancellationToken);
        if (schemasResult.IsFailure)
        {
            return schemasResult.Error;
        }

        var ownerOrgKey = string.IsNullOrWhiteSpace(request.OwnerOrgKey)
            ? null
            : request.OwnerOrgKey.Trim();

        var submissionsResult = await queryRepository.ListSubmissionsAsync(
            schemaName: request.SchemaName,
            schemaVersion: request.SchemaVersion,
            status: request.Status,
            searchQuery: request.Query,
            cancellationToken: cancellationToken,
            ownerOrgKey: ownerOrgKey);

        if (submissionsResult.IsFailure)
        {
            return submissionsResult.Error;
        }

        var availableSchemas = schemasResult.Value
            .Select(m => m.Name)
            .Concat(submissionsResult.Value.Select(s => s.SchemaName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var orgKeyCandidates = submissionsResult.Value
            .Select(s => s.OwnerOrgKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Cast<string>()
            .ToList();

        if (organisationEnvelopeStore is not null)
        {
            var envelopesResult = await organisationEnvelopeStore.ListAsync(cancellationToken: cancellationToken);
            if (envelopesResult is { IsSuccess: true, Value: not null })
            {
                orgKeyCandidates.AddRange(envelopesResult.Value.Select(e => e.OrgKey));
            }
        }

        if (ownerOrgKey is not null)
        {
            orgKeyCandidates.Add(ownerOrgKey);
        }

        var availableOrgKeys = orgKeyCandidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new GetSubmissionsResult(
            Submissions: submissionsResult.Value,
            AvailableSchemaNames: availableSchemas,
            SchemaName: request.SchemaName,
            SchemaVersion: request.SchemaVersion,
            Status: request.Status?.ToNode(),
            Query: request.Query,
            OwnerOrgKey: ownerOrgKey,
            AvailableOrgKeys: availableOrgKeys);
    }
}
