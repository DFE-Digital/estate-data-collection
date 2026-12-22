using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

public sealed partial class BlobOrganisationSecurityFlagStoreInstrumentation(
    ILogger<BlobOrganisationSecurityFlagStore> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Recorded organisation security flag {EventId} for org {OrgKey} (submission={SubmissionId}, file={FileId}) at {BlobName}"
    )]
    public partial void SecurityFlagRecorded(Guid eventId, string orgKey, Guid submissionId, Guid fileId, string blobName);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to record organisation security flag {EventId} for org {OrgKey}: {Error}"
    )]
    public partial void SecurityFlagRecordFailed(Guid eventId, string orgKey, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to update organisation security summary for org {OrgKey} after {Attempts} attempts: {Error}"
    )]
    public partial void SecuritySummaryUpdateFailed(string orgKey, int attempts, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to list organisation security flags for scope {Scope}: {Error}"
    )]
    public partial void SecurityFlagsListFailed(string scope, string error);
}
