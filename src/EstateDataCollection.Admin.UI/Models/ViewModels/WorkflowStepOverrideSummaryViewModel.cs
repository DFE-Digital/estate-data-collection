namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record WorkflowStepOverrideSummaryViewModel(
    string DisplayText,
    string TagCssClass);

public sealed record PolicySummaryLineViewModel(
    string Label,
    string Value,
    bool HasLabel);
