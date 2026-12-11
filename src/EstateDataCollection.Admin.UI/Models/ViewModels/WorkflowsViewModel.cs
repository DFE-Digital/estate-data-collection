using EstateDataCollection.Application.UseCases.Schema.GetWorkflowCatalog;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record WorkflowsViewModel(
    AdminPageMeta Page,
    GetWorkflowCatalogResult? Catalog,
    Error? PageError = null)
{
    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool HasCatalog => Catalog is not null;

    public int DistinctPipelineCount => Catalog is null
        ? 0
        : Catalog.Pipelines
            .Select(p => p.PipelineKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

    public int PipelineDefinitionCount => Catalog?.Pipelines.Count ?? 0;

    public int TotalStepCount => Catalog?.Steps.Count ?? 0;

    public int ActiveByDefaultStepCount => Catalog?.Steps.Count(s => s.EffectiveDefaultEnabled) ?? 0;

    public int OptInStepCount => Catalog?.Steps.Count(s => !s.EffectiveDefaultEnabled) ?? 0;

    public int TotalEngineCount => Catalog?.Engines.Count ?? 0;

    public int EnabledEngineCount => Catalog?.Engines.Count(e => e.EffectiveEnabled) ?? 0;

    public int SchemaOverrideCount => Catalog?.SchemaOverrides.Count ?? 0;

    public string DefaultRuleEngineDisplay => string.IsNullOrWhiteSpace(Catalog?.DefaultRuleEngine)
        ? "—"
        : Catalog.DefaultRuleEngine;

    public string UnknownEngineBehaviorDisplay => Catalog is null
        ? "—"
        : string.IsNullOrWhiteSpace(Catalog.UnknownEngineBehavior.Name)
            ? Catalog.UnknownEngineBehavior.Key.ToString()
            : Catalog.UnknownEngineBehavior.Name;

    public string EnabledRuleEnginesDisplay => Catalog?.EnabledRuleEngines is { Count: > 0 } enabled
        ? string.Join(", ", enabled)
        : "None";

    public string FilteredPipelineKey => Catalog?.FilteredPipelineKey ?? string.Empty;

    public bool HasPipelineFilter => !string.IsNullOrWhiteSpace(FilteredPipelineKey);

    public IReadOnlyList<SelectSchemaFilterOptionViewModel> PipelineOptions
    {
        get
        {
            return _pipelineOptions ??= (Catalog?.AvailablePipelineKeys ?? [])
                .Select(key => new SelectSchemaFilterOptionViewModel(
                    Value: key,
                    Label: key,
                    IsSelected: string.Equals(key, FilteredPipelineKey, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    private IReadOnlyList<SelectSchemaFilterOptionViewModel>? _pipelineOptions;

    public IReadOnlyList<WorkflowStepOverrideBadgeViewModel> InstanceStepOverrides
    {
        get
        {
            return _instanceStepOverrides ??= (Catalog?.InstanceStepDefaults ?? new Dictionary<string, bool>())
                .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kvp => WorkflowStepOverrideBadgeViewModel.From(kvp.Key, kvp.Value))
                .ToList();
        }
    }

    private IReadOnlyList<WorkflowStepOverrideBadgeViewModel>? _instanceStepOverrides;

    public bool HasInstanceStepOverrides => InstanceStepOverrides.Count > 0;

    public IReadOnlyList<WorkflowPipelineGroupViewModel> PipelineGroups
    {
        get
        {
            return _pipelineGroups ??= BuildPipelineGroups(Catalog?.Pipelines);
        }
    }

    private IReadOnlyList<WorkflowPipelineGroupViewModel>? _pipelineGroups;

    public bool HasPipelineGroups => PipelineGroups.Count > 0;

    public IReadOnlyList<WorkflowStepCatalogRowViewModel> StepRows
    {
        get
        {
            return _stepRows ??= (Catalog?.Steps ?? [])
                .Select(WorkflowStepCatalogRowViewModel.From)
                .ToList();
        }
    }

    private IReadOnlyList<WorkflowStepCatalogRowViewModel>? _stepRows;

    public bool HasStepRows => StepRows.Count > 0;

    public IReadOnlyList<WorkflowEngineStatusRowViewModel> EngineRows
    {
        get
        {
            return _engineRows ??= (Catalog?.Engines ?? [])
                .Select(WorkflowEngineStatusRowViewModel.From)
                .ToList();
        }
    }

    private IReadOnlyList<WorkflowEngineStatusRowViewModel>? _engineRows;

    public bool HasEngineRows => EngineRows.Count > 0;

    public IReadOnlyList<SchemaWorkflowOverrideRowViewModel> SchemaOverrideRows
    {
        get
        {
            return _schemaOverrideRows ??= (Catalog?.SchemaOverrides ?? [])
                .Select(SchemaWorkflowOverrideRowViewModel.From)
                .ToList();
        }
    }

    private IReadOnlyList<SchemaWorkflowOverrideRowViewModel>? _schemaOverrideRows;

    public bool HasSchemaOverrideRows => SchemaOverrideRows.Count > 0;

    public static (string Text, string CssClass) MapActivationStatus(WorkflowStepActivationStatus status)
    {
        return status switch
        {
            WorkflowStepActivationStatus.EnabledByDefault => ("Enabled (default)", "govuk-tag govuk-tag--green"),
            WorkflowStepActivationStatus.EnabledByInstanceConfig => ("Enabled (instance)", "govuk-tag govuk-tag--turquoise"),
            WorkflowStepActivationStatus.DisabledByDefault => ("Opt-in (default off)", "govuk-tag govuk-tag--grey"),
            WorkflowStepActivationStatus.DisabledByInstanceConfig => ("Disabled (instance)", "govuk-tag govuk-tag--orange"),
            WorkflowStepActivationStatus.Unregistered => ("Unregistered", "govuk-tag govuk-tag--red"),
            _ => (status.ToString(), "govuk-tag govuk-tag--grey")
        };
    }

    public static string FormatConditionLabel(WorkflowStepCondition condition)
    {
        return condition switch
        {
            WorkflowStepCondition.Always => "Always",
            WorkflowStepCondition.NoCriticalIssues => "No critical issues",
            WorkflowStepCondition.NoBlockingIssues => "No blocking issues",
            WorkflowStepCondition.PreviousStepSucceeded => "Previous step succeeded",
            _ => condition.ToString()
        };
    }

    public static string FormatCategoryLabel(string category)
    {
        return category switch
        {
            "WorkflowStep" => "Workflow step",
            "QualityRuleEngine" => "Quality rule engine",
            "ContractAnalyser" => "Contract analyser",
            _ => string.IsNullOrWhiteSpace(category) ? "Engine" : category
        };
    }

    private static IReadOnlyList<WorkflowPipelineGroupViewModel> BuildPipelineGroups(
        IReadOnlyList<WorkflowPipelineDescriptor>? pipelines)
    {
        if (pipelines is not { Count: > 0 })
        {
            return [];
        }

        var groups = new List<WorkflowPipelineGroupViewModel>();
        var grouped = pipelines
            .GroupBy(p => new
            {
                Key = p.PipelineKey.ToLowerInvariant(),
                Signature = BuildStepSignature(p.Steps)
            });

        foreach (var group in grouped)
        {
            var representative = group.First();
            var operations = group
                .Select(p => string.IsNullOrWhiteSpace(p.OperationKind.Name)
                    ? p.OperationKind.Key.ToString()
                    : p.OperationKind.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var steps = representative.Steps
                .Select(WorkflowPipelineStepRowViewModel.From)
                .ToList();

            groups.Add(new WorkflowPipelineGroupViewModel(
                PipelineKey: representative.PipelineKey,
                Operations: operations,
                Steps: steps));
        }

        return groups;
    }

    private static string BuildStepSignature(IReadOnlyList<WorkflowPipelineStepInfo> steps)
    {
        return string.Join("|", steps.Select(s =>
            $"{s.Order}:{s.StepId}:{s.BindingEnabled}:{s.Required}:{s.RunCondition.Key}:{string.Join(",", s.DependsOnSteps)}"));
    }
}

public sealed record WorkflowPipelineGroupViewModel(
    string PipelineKey,
    IReadOnlyList<string> Operations,
    IReadOnlyList<WorkflowPipelineStepRowViewModel> Steps);

public sealed record WorkflowPipelineStepRowViewModel(
    int Order,
    string StepId,
    string RuntimeAddress,
    string DisplayName,
    string ProcessName,
    bool IsRegistered,
    bool BindingEnabled,
    string RequirementLabel,
    string RequirementTagCssClass,
    string ConditionLabel,
    string DependsOnDisplay,
    string StatusText,
    string StatusTagCssClass)
{
    public static WorkflowPipelineStepRowViewModel From(WorkflowPipelineStepInfo info)
    {
        var (statusText, statusCss) = WorkflowsViewModel.MapActivationStatus(info.Status.Key);
        return new WorkflowPipelineStepRowViewModel(
            Order: info.Order,
            StepId: info.StepId,
            RuntimeAddress: info.RuntimeAddress,
            DisplayName: string.IsNullOrWhiteSpace(info.DisplayName) ? info.StepId : info.DisplayName,
            ProcessName: string.IsNullOrWhiteSpace(info.ProcessName) ? "—" : info.ProcessName,
            IsRegistered: info.IsRegistered,
            BindingEnabled: info.BindingEnabled,
            RequirementLabel: info.Required ? "Required" : "Optional",
            RequirementTagCssClass: info.Required ? "govuk-tag govuk-tag--blue" : "govuk-tag govuk-tag--grey",
            ConditionLabel: WorkflowsViewModel.FormatConditionLabel(info.RunCondition.Key),
            DependsOnDisplay: info.DependsOnSteps is { Count: > 0 } deps ? string.Join(", ", deps) : "—",
            StatusText: statusText,
            StatusTagCssClass: statusCss);
    }
}

public sealed record WorkflowStepCatalogRowViewModel(
    string StepName,
    string DisplayName,
    string ProcessName,
    string KindLabel,
    string Description,
    string CodeDefaultLabel,
    string InstanceOverrideLabel,
    string StatusText,
    string StatusTagCssClass,
    string SupportedOperationsDisplay,
    int SchemaOptInCount,
    int SchemaOptOutCount)
{
    public string SchemaOverridesDisplay =>
        SchemaOptInCount == 0 && SchemaOptOutCount == 0
            ? "None"
            : $"+{SchemaOptInCount} opt-in / -{SchemaOptOutCount} opt-out";

    public static WorkflowStepCatalogRowViewModel From(WorkflowStepCatalogItem item)
    {
        var (statusText, statusCss) = WorkflowsViewModel.MapActivationStatus(item.Status.Key);
        var instanceOverride = item.InstanceDefaultOverride.HasValue
            ? (item.InstanceDefaultOverride.Value ? "Enabled" : "Disabled")
            : "—";

        var opsDisplay = item.SupportedOperations is { Count: > 0 } ops
            ? string.Join(", ", ops)
            : "All operations";

        return new WorkflowStepCatalogRowViewModel(
            StepName: item.StepName,
            DisplayName: item.EngineDescriptor.DisplayName,
            ProcessName: item.ProcessName,
            KindLabel: ValidationEngineDiagnosticsViewModel.FormatKindLabel(item.EngineDescriptor.Kind),
            Description: item.EngineDescriptor.Description,
            CodeDefaultLabel: item.DefaultEnabled ? "On" : "Off",
            InstanceOverrideLabel: instanceOverride,
            StatusText: statusText,
            StatusTagCssClass: statusCss,
            SupportedOperationsDisplay: opsDisplay,
            SchemaOptInCount: item.SchemaOptInCount,
            SchemaOptOutCount: item.SchemaOptOutCount);
    }
}

public sealed record WorkflowEngineStatusRowViewModel(
    string EngineId,
    string DisplayName,
    string KindLabel,
    string CategoryLabel,
    string StepAddressDisplay,
    bool IsDefaultEngine,
    string StatusText,
    string StatusTagCssClass,
    string Description)
{
    public static WorkflowEngineStatusRowViewModel From(WorkflowEngineStatusDescriptor item)
    {
        var (statusText, statusCss) = WorkflowsViewModel.MapActivationStatus(item.Status.Key);
        return new WorkflowEngineStatusRowViewModel(
            EngineId: item.Descriptor.EngineId,
            DisplayName: item.Descriptor.DisplayName,
            KindLabel: ValidationEngineDiagnosticsViewModel.FormatKindLabel(item.Descriptor.Kind),
            CategoryLabel: WorkflowsViewModel.FormatCategoryLabel(item.Category),
            StepAddressDisplay: string.IsNullOrWhiteSpace(item.StepAddress) ? "—" : item.StepAddress,
            IsDefaultEngine: item.IsDefaultEngine,
            StatusText: statusText,
            StatusTagCssClass: statusCss,
            Description: item.Descriptor.Description);
    }
}

public sealed record SchemaWorkflowOverrideRowViewModel(
    string SchemaName,
    int Version,
    string SchemaDisplayName,
    string SchemaDetailUrl,
    LifecycleTagViewModel LifecycleTag,
    string PipelineKey,
    IReadOnlyList<WorkflowStepOverrideBadgeViewModel> StepOverrideBadges)
{
    public bool HasStepOverrideBadges => StepOverrideBadges.Count > 0;

    public static SchemaWorkflowOverrideRowViewModel From(SchemaWorkflowOverrideSummary summary)
    {
        var badges = summary.StepOverrides
            .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kvp => WorkflowStepOverrideBadgeViewModel.From(kvp.Key, kvp.Value))
            .ToList();

        return new SchemaWorkflowOverrideRowViewModel(
            SchemaName: summary.SchemaName,
            Version: summary.Version,
            SchemaDisplayName: $"{summary.SchemaName} v{summary.Version}",
            SchemaDetailUrl: AppRoutes.AdminUi.SchemaDetail(summary.SchemaName, summary.Version),
            LifecycleTag: LifecycleTagViewModel.From(summary.LifecycleState),
            PipelineKey: summary.PipelineKey,
            StepOverrideBadges: badges);
    }
}

public sealed record WorkflowStepOverrideBadgeViewModel(
    string StepName,
    bool Enabled,
    string DisplayText,
    string TagCssClass)
{
    public static WorkflowStepOverrideBadgeViewModel From(string stepName, bool enabled)
    {
        return new WorkflowStepOverrideBadgeViewModel(
            StepName: stepName,
            Enabled: enabled,
            DisplayText: $"{stepName}: {(enabled ? "on" : "off")}",
            TagCssClass: enabled ? "govuk-tag govuk-tag--green" : "govuk-tag govuk-tag--grey");
    }
}
