namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ActiveVersionConflictRowViewModel(
    string VersionLabel,
    string EffectiveFromDisplay,
    LifecycleTagViewModel StateTag);