using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record WorkbenchViewModel(
    AdminPageMeta Page,
    string InputMode = "odcs",
    string SchemaName = "",
    int Version = 1,
    string FileName = "",
    string OdcsYaml = "",
    string SchemaJson = "",
    string RulesJson = "",
    string ValidFixtureJson = "",
    string InvalidFixtureJson = "",
    string IdentifierMode = "enabled",
    string IdentifierProperty = IdentifierPropertyDiscovery.CustomOptionValue,
    string IdentifierPointer = "",
    string IdentifierLabel = "",
    bool? IdentifierRequired = null,
    IReadOnlyList<SchemaIdentifierPropertyOption>? AvailableIdentifierProperties = null,
    WorkbenchVerifyViewModel? Verification = null,
    Error? PageError = null,
    FilePolicyFormValues? FilePolicyForm = null,
    string ReferenceDataYaml = "",
    ContractPoliciesFormValues? ContractPoliciesForm = null)
{
    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool IsJsonMode => string.Equals(InputMode, "json", StringComparison.Ordinal);

    public bool IsOdcsMode => !IsJsonMode;

    public bool AreFixturesExpanded =>
        !string.IsNullOrWhiteSpace(ValidFixtureJson) ||
        !string.IsNullOrWhiteSpace(InvalidFixtureJson);

    public bool IsReferenceDataExpanded => !string.IsNullOrWhiteSpace(ReferenceDataYaml);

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
            accordionId: "workbench-contract-policies",
            policies: ContractPoliciesForm,
            fallbackFilePolicy: FilePolicyForm,
            pageError: PageError ?? Verification?.Error);

    public FilePolicyFieldsetViewModel FilePolicyConfig => ContractPolicies.FilePolicy;

    public static class TabIds
    {
        public const string Contract = "workbench-tab-contract";
        public const string Fixtures = "workbench-tab-fixtures";
        public const string Identifier = "workbench-tab-identifier";
        public const string Policies = "workbench-tab-policies";
    }

    public GovUkTabsViewModel EditorTabs =>
        _editorTabs ??= GovUkTabsViewModel.Create(
            "workbench-editor-tabs",
            [
                (TabIds.Contract, "Contract", true),
                (TabIds.Fixtures, AreFixturesExpanded ? "Fixtures (set)" : "Fixtures", true),
                (TabIds.Identifier, "Identifier", true),
                (TabIds.Policies, ContractPolicies.HasConfiguredPolicies ? $"Policies ({ContractPolicies.ConfiguredPolicyCount})" : "Policies", true)
            ],
            preferredSelectedId: ResolvePreferredTabId(PageError ?? Verification?.Error),
            title: "Workbench sections");

    public GovUkTabItemViewModel? ContractTab => EditorTabs.Find(TabIds.Contract);
    public GovUkTabItemViewModel? FixturesTab => EditorTabs.Find(TabIds.Fixtures);
    public GovUkTabItemViewModel? IdentifierTab => EditorTabs.Find(TabIds.Identifier);
    public GovUkTabItemViewModel? PoliciesTab => EditorTabs.Find(TabIds.Policies);

    private static string ResolvePreferredTabId(Error? error)
    {
        var paths = error?.ValidationErrors.Select(e => e.PropertyPath ?? string.Empty).ToArray() ?? [];
        if (paths.Length == 0)
        {
            return TabIds.Contract;
        }

        if (paths.Any(p =>
                p.StartsWith("schemaName", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("version", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("odcsYaml", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("schemaJson", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("rulesJson", StringComparison.OrdinalIgnoreCase)))
        {
            return TabIds.Contract;
        }

        if (paths.Any(p =>
                p.StartsWith("validFixtureJson", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("invalidFixtureJson", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("fixtures", StringComparison.OrdinalIgnoreCase)))
        {
            return TabIds.Fixtures;
        }

        if (paths.Any(p => p.StartsWith("identifier", StringComparison.OrdinalIgnoreCase)))
        {
            return TabIds.Identifier;
        }

        if (paths.Any(ContractPoliciesAccordionViewModel.IsPolicyErrorPath))
        {
            return TabIds.Policies;
        }

        return TabIds.Contract;
    }

    private IdentifierConfigFieldsetViewModel? _identifierConfig;
    private ContractPoliciesAccordionViewModel? _contractPolicies;
    private GovUkTabsViewModel? _editorTabs;
}
