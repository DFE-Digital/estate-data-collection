namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ConflictResolutionOptionViewModel(
    string InputId,
    string Value,
    string Label,
    bool IsChecked);