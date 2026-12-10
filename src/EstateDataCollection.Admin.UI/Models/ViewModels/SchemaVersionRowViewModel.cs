using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record SchemaVersionRowViewModel(
    int Version,
    LifecycleTagViewModel StateTag,
    string TestStatusTagText,
    string TestStatusTagCssClass,
    bool HasTestRunTimestamp,
    string TestRunTimestampDisplay,
    string EffectiveFromDisplay,
    string EffectiveToDisplay,
    bool HasIdentifierConfig,
    bool IsIdentifierDisabled,
    bool HasCustomIdentifier,
    string IdentifierType,
    string IdentifierPointer,
    string ShortSha256Hash,
    string DetailsUrl,
    string TestsUrl,
    string ScheduleUrl,
    bool CanModifyLifecycle,
    bool CanRunTests = true,
    bool HasErrorReport = false,
    string ErrorReportTagText = "",
    string ErrorReportTagCssClass = "",
    string ErrorSummary = "",
    bool HasSignedOff = false,
    string SignedOffDisplay = "",
    bool IsDeleted = false,
    string DeletedDisplay = "")
{
    public bool HasErrorSummary => !string.IsNullOrWhiteSpace(ErrorSummary);

    public bool IsStateRecoverable => StateTag.Key is null
                                       || (StateTag.Key != SchemaLifecycleState.Retired
                                           && StateTag.Key != SchemaLifecycleState.Deleted);

    public bool RenderErrorReport => HasErrorReport && IsStateRecoverable;

    public bool RenderErrorSummary => HasErrorSummary && IsStateRecoverable;
}
