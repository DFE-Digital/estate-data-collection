using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ScheduleSchemaViewModel(
    AdminPageMeta Page,
    string SchemaName,
    int Version,
    SchemaVersionDetail? Detail,
    SchemaLifecycleAction SelectedAction = SchemaLifecycleAction.Schedule,
    string EffectiveFromInput = "",
    string EffectiveToInput = "",
    string IdentifierMode = "enabled",
    string IdentifierProperty = IdentifierPropertyDiscovery.CustomOptionValue,
    string IdentifierPointer = "",
    string IdentifierLabel = "",
    bool? IdentifierRequired = null,
    IReadOnlyList<SchemaIdentifierPropertyOption>? AvailableIdentifierProperties = null,
    Error? PageError = null,
    ActiveVersionConflictResolution? SelectedConflictResolution = null,
    bool ConfirmMissingEffectiveDate = false,
    FilePolicyFormValues? FilePolicyForm = null,
    ContractPoliciesFormValues? ContractPoliciesForm = null)
{
    public ErrorSummaryViewModel? ErrorSummary => HasActivationConfirmation
        ? null
        : ErrorSummaryViewModel.From(PageError);

    public SchemaActivationConfirmationPrompt? ActivationConfirmation =>
        PageError?.Details as SchemaActivationConfirmationPrompt;

    public bool HasActivationConfirmation => ActivationConfirmation is not null;

    public string ActivationConfirmationHeading => AdminUiMessages.ActivationConfirmationHeading;

    public IReadOnlyList<string> ConfirmationWarnings => ActivationConfirmation?.Warnings ?? [];

    public bool ShowMissingEffectiveDateConfirm => ActivationConfirmation?.MissingEffectiveDateWarning == true;

    public string ConfirmMissingEffectiveDateLabel => AdminUiMessages.ConfirmMissingEffectiveDateLabel;

    public bool ShowConflictResolutionOptions =>
        ActivationConfirmation is { HasActiveVersionConflict: true, AllowedResolutions.Count: > 0 };

    public bool ShowConfirmationInputs => ShowConflictResolutionOptions || ShowMissingEffectiveDateConfirm;

    public bool PreserveMissingEffectiveDateConfirmHidden =>
        HasActivationConfirmation && !ShowMissingEffectiveDateConfirm && ConfirmMissingEffectiveDate;

    public bool PreserveConflictResolutionHidden =>
        HasActivationConfirmation && !ShowConflictResolutionOptions && SelectedConflictResolution.HasValue;

    public string? SelectedConflictResolutionValue => SelectedConflictResolution?.ToString();

    public bool HasActiveConflictVersions =>
        ActivationConfirmation is { ActiveVersions.Count: > 0 };

    public IReadOnlyList<ActiveVersionConflictRowViewModel> ActiveConflictVersions =>
        ActivationConfirmation?.ActiveVersions
            .Select(v => new ActiveVersionConflictRowViewModel(
                VersionLabel: string.IsNullOrWhiteSpace(v.SemanticVersion)
                    ? $"v{v.Version}"
                    : $"v{v.Version} ({v.SemanticVersion})",
                EffectiveFromDisplay: v.EffectiveFromUtc.HasValue
                    ? $"{v.EffectiveFromUtc.Value:yyyy-MM-dd HH:mm} UTC"
                    : AdminUiMessages.UnscheduledLabel,
                StateTag: LifecycleTagViewModel.From(v.State)))
            .ToArray()
        ?? [];

    public IReadOnlyList<ConflictResolutionOptionViewModel> ConflictResolutionOptions =>
        ActivationConfirmation?.AllowedResolutions
            .Select(r => new ConflictResolutionOptionViewModel(
                InputId: $"conflict-resolution-{r.Name.ToLowerInvariant()}",
                Value: r.Name,
                Label: GetResolutionLabel(r.Key),
                IsChecked: SelectedConflictResolution == r.Key))
            .ToArray()
        ?? [];

    public string SubmitButtonText => HasActivationConfirmation
        ? AdminUiMessages.ActivationConfirmationSubmitButton
        : "Save Lifecycle & Schedule";

    public string BackToDetailsUrl => AppRoutes.AdminUi.SchemaDetail(SchemaName, Version);

    public string BackToDetailsText => AdminUiMessages.BackToSchemaDetails(SchemaName, Version);

    public string HeadingText => AdminUiMessages.ManageSchemaHeading(SchemaName, Version);

    public string FormActionUrl => AppRoutes.AdminUi.SchemaSchedule(SchemaName, Version);

    public bool HasDetail => Detail is not null;

    public LifecycleTagViewModel? DetailStateTag => Detail is null ? null : LifecycleTagViewModel.From(Detail.State);

    public string ShortSha256Hash =>
        Detail is null
            ? string.Empty
            : (Detail.Sha256Hash.Length > 12 ? Detail.Sha256Hash[..12] : Detail.Sha256Hash);

    public bool IsScheduleSelected => SelectedAction == SchemaLifecycleAction.Schedule;

    public bool IsActivateSelected => SelectedAction == SchemaLifecycleAction.Activate;

    public bool IsDeprecateSelected => SelectedAction == SchemaLifecycleAction.Deprecate;

    public bool IsRetireSelected => SelectedAction == SchemaLifecycleAction.Retire;

    public IdentifierConfigFieldsetViewModel IdentifierConfig
    {
        get
        {
            return _identifierConfig ??= IdentifierConfigFieldsetViewModel.Create(
                mode: IdentifierMode,
                selectedProperty: IdentifierProperty,
                pointer: IdentifierPointer,
                label: IdentifierLabel,
                required: IdentifierRequired,
                availableProperties: AvailableIdentifierProperties);
        }
    }

    public ContractPoliciesAccordionViewModel ContractPolicies =>
        _contractPolicies ??= ContractPoliciesAccordionViewModel.Create(
            accordionId: "schedule-contract-policies",
            policies: ContractPoliciesForm,
            fallbackFilePolicy: FilePolicyForm,
            pageError: PageError);

    public FilePolicyFieldsetViewModel FilePolicyConfig => ContractPolicies.FilePolicy;

    public static class TabIds
    {
        public const string Lifecycle = "schedule-tab-lifecycle";
        public const string Identifier = "schedule-tab-identifier";
        public const string Policies = "schedule-tab-policies";
    }

    public GovUkTabsViewModel EditorTabs =>
        _editorTabs ??= GovUkTabsViewModel.Create(
            "schedule-editor-tabs",
            [
                (TabIds.Lifecycle, "Schedule & lifecycle", true),
                (TabIds.Identifier, "Identifier", true),
                (TabIds.Policies, ContractPolicies.HasConfiguredPolicies ? $"Policies ({ContractPolicies.ConfiguredPolicyCount})" : "Policies", true)
            ],
            preferredSelectedId: ResolvePreferredTabId(PageError, HasActivationConfirmation),
            title: "Schedule sections");

    public GovUkTabItemViewModel? LifecycleTab => EditorTabs.Find(TabIds.Lifecycle);
    public GovUkTabItemViewModel? IdentifierTab => EditorTabs.Find(TabIds.Identifier);
    public GovUkTabItemViewModel? PoliciesTab => EditorTabs.Find(TabIds.Policies);

    private static string ResolvePreferredTabId(Error? error, bool hasActivationConfirmation)
    {
        if (hasActivationConfirmation)
        {
            return TabIds.Lifecycle;
        }

        var paths = error?.ValidationErrors.Select(e => e.PropertyPath ?? string.Empty).ToArray() ?? [];
        if (paths.Length == 0)
        {
            return TabIds.Lifecycle;
        }

        if (paths.Any(p =>
                p.StartsWith("lifecycleAction", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("effectiveFromUtc", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("effectiveToUtc", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("conflictResolution", StringComparison.OrdinalIgnoreCase)))
        {
            return TabIds.Lifecycle;
        }

        if (paths.Any(p => p.StartsWith("identifier", StringComparison.OrdinalIgnoreCase)))
        {
            return TabIds.Identifier;
        }

        if (paths.Any(ContractPoliciesAccordionViewModel.IsPolicyErrorPath))
        {
            return TabIds.Policies;
        }

        return TabIds.Lifecycle;
    }

    private IdentifierConfigFieldsetViewModel? _identifierConfig;
    private ContractPoliciesAccordionViewModel? _contractPolicies;
    private GovUkTabsViewModel? _editorTabs;

    private static string GetResolutionLabel(ActiveVersionConflictResolution resolution) => resolution switch
    {
        ActiveVersionConflictResolution.RetirePreviousImmediately => AdminUiMessages.ResolutionRetirePreviousLabel,
        ActiveVersionConflictResolution.DeprecatePrevious => AdminUiMessages.ResolutionDeprecatePreviousLabel,
        ActiveVersionConflictResolution.RunInParallel => AdminUiMessages.ResolutionRunInParallelLabel,
        ActiveVersionConflictResolution.ScheduleInstead => AdminUiMessages.ResolutionScheduleInsteadLabel,
        _ => resolution.ToString()
    };
}
