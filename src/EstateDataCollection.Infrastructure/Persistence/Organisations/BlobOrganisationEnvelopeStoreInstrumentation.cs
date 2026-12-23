using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Infrastructure.Persistence.Organisations;

public sealed partial class BlobOrganisationEnvelopeStoreInstrumentation(
    ILogger<BlobOrganisationEnvelopeStore> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Saved organisation envelope {OrgKey} (status={Status}) at {BlobName}"
    )]
    public partial void OrganisationEnvelopeSaved(string orgKey, string status, string blobName);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Concurrency conflict saving organisation envelope {OrgKey} at {BlobName}: {Error}"
    )]
    public partial void OrganisationEnvelopeConflict(string orgKey, string blobName, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to save organisation envelope {OrgKey}: {Error}"
    )]
    public partial void OrganisationEnvelopeSaveFailed(string orgKey, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to read organisation envelope(s) ({Context}): {Error}"
    )]
    public partial void OrganisationEnvelopeReadFailed(string context, string error);
}
