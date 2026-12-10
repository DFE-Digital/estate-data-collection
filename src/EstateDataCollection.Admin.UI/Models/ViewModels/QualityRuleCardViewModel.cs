using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record QualityRuleCardViewModel(
    string Id,
    string Description,
    string Engine,
    Node<RuleSeverity> Severity,
    string ErrorMessage);