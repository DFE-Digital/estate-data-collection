using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.Application.Workflow.Catalog;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record WorkflowsViewModel(
    AdminPageMeta Page,
    GetWorkflowCatalogResult? Catalog,
    Error? PageError = null)
{
    private static readonly JsonSerializerOptions PipelinePrettyOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool HasCatalog => Catalog is not null;

    public int DistinctPipelineCount => Catalog is null
        ? 0
        : Catalog.Pipelines
            .Select(p => p.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

    public int PipelineTriggerCount => Catalog?.Pipelines.Sum(p => p.Triggers.Count) ?? 0;

    public int TotalStepCount => Catalog?.Steps.Count ?? 0;

    public int ActiveByDefaultStepCount => Catalog?.Steps.Count(s => s.EffectiveDefaultEnabled) ?? 0;

    public int OptInStepCount => Catalog?.Steps.Count(s => !s.EffectiveDefaultEnabled) ?? 0;

    public int TotalEngineCount => Catalog?.Engines.Count ?? 0;

    public int EnabledEngineCount => Catalog?.Engines.Count(e => e.EffectiveEnabled) ?? 0;

    public int SchemaOverrideCount => Catalog?.SchemaOverrides.Count ?? 0;

    public int TotalDialectCount => Catalog?.Dialects?.Count ?? 0;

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

    public string FilteredPipelineName => Catalog?.FilteredPipelineName ?? string.Empty;

    public bool HasPipelineFilter => !string.IsNullOrWhiteSpace(FilteredPipelineName);

    public IReadOnlyList<SelectSchemaFilterOptionViewModel> PipelineOptions
    {
        get
        {
            return _pipelineOptions ??= (Catalog?.AvailablePipelineNames ?? [])
                .Select(name => new SelectSchemaFilterOptionViewModel(
                    Value: name,
                    Label: name,
                    IsSelected: string.Equals(name, FilteredPipelineName, StringComparison.OrdinalIgnoreCase)))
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

    public IReadOnlyList<WorkflowDialectRowViewModel> DialectRows
    {
        get
        {
            return _dialectRows ??= (Catalog?.Dialects ?? [])
                .Select(WorkflowDialectRowViewModel.From)
                .ToList();
        }
    }

    private IReadOnlyList<WorkflowDialectRowViewModel>? _dialectRows;

    public bool HasDialectRows => DialectRows.Count > 0;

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
            WorkflowStepActivationStatus.EnabledByContractGroup => ("Enabled (group)", "govuk-tag govuk-tag--blue"),
            WorkflowStepActivationStatus.DisabledByContractGroup => ("Disabled (group)", "govuk-tag govuk-tag--purple"),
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

    public static (string Text, string CssClass) MapGovernanceTier(WorkflowStepGovernanceTier tier)
    {
        return tier switch
        {
            WorkflowStepGovernanceTier.SecurityInvariant => ("Security invariant", "govuk-tag govuk-tag--red"),
            WorkflowStepGovernanceTier.PlatformGoverned => ("Platform governed", "govuk-tag govuk-tag--orange"),
            WorkflowStepGovernanceTier.GroupGoverned => ("Group governed", "govuk-tag govuk-tag--blue"),
            WorkflowStepGovernanceTier.SchemaConfigurable => ("Schema configurable", "govuk-tag govuk-tag--grey"),
            _ => (tier.ToString(), "govuk-tag govuk-tag--grey")
        };
    }

    public static string FormatDomainLabel(WorkflowPipelineDomain domain)
    {
        return domain switch
        {
            WorkflowPipelineDomain.SubmissionPayload => "Submission payload",
            WorkflowPipelineDomain.FileIngestion => "File ingestion",
            WorkflowPipelineDomain.FileTriage => "File triage",
            WorkflowPipelineDomain.SchemaGovernance => "Schema governance",
            WorkflowPipelineDomain.General => "General",
            _ => domain.ToString()
        };
    }

    public static string FormatCategoryLabel(WorkflowEngineCategory category)
    {
        return category switch
        {
            WorkflowEngineCategory.WorkflowStep => "Workflow step",
            WorkflowEngineCategory.QualityRuleEngine => "Quality rule engine",
            WorkflowEngineCategory.ContractAnalyser => "Contract analyser",
            WorkflowEngineCategory.FileValidator => "File validator",
            WorkflowEngineCategory.FileInspector => "File inspector",
            _ => category.ToString()
        };
    }

    private static IReadOnlyList<WorkflowPipelineGroupViewModel> BuildPipelineGroups(
        IReadOnlyList<WorkflowPipelineDescriptor>? pipelines)
    {
        if (pipelines is not { Count: > 0 })
        {
            return [];
        }

        var groups = new List<WorkflowPipelineGroupViewModel>(pipelines.Count);
        for (var i = 0; i < pipelines.Count; i++)
        {
            var pipeline = pipelines[i];
            var modeLabel = string.IsNullOrWhiteSpace(pipeline.Mode.Name)
                ? pipeline.Mode.Key.ToString()
                : pipeline.Mode.Name;
            var modeTagCss = pipeline.Mode.Key == WorkflowExecutionMode.Direct
                ? "govuk-tag govuk-tag--turquoise"
                : "govuk-tag govuk-tag--purple";

            var errorPolicyKey = pipeline.ErrorPolicy?.Key ?? WorkflowErrorPolicy.Hard;
            var errorPolicyLabel = pipeline.ErrorPolicy is { } policyNode && !string.IsNullOrWhiteSpace(policyNode.Name)
                ? policyNode.Name
                : errorPolicyKey.ToString();
            var errorPolicyTagCss = errorPolicyKey == WorkflowErrorPolicy.Soft
                ? "govuk-tag govuk-tag--blue"
                : "govuk-tag govuk-tag--orange";

            var operationKindDisplay = pipeline.OperationKind is { } op
                ? string.IsNullOrWhiteSpace(op.Name) ? op.Key.ToString() : op.Name
                : string.Empty;

            var triggers = pipeline.Triggers
                .Select(t => t.EventName)
                .ToList();

            var steps = pipeline.Steps
                .Select(WorkflowPipelineStepRowViewModel.From)
                .ToList();

            var domainLabel = pipeline.Domain is { } domainNode
                ? FormatDomainLabel(domainNode.Key)
                : FormatDomainLabel(WorkflowPipelineDomain.SubmissionPayload);

            var continuations = (pipeline.Continuations ?? [])
                .Select(c => $"{c.WaitingForEvent} -> {string.Join(", ", c.TargetPipelines)}")
                .ToList();

            groups.Add(new WorkflowPipelineGroupViewModel(
                SequenceNumber: i + 1,
                Name: pipeline.Name,
                ModeLabel: modeLabel,
                ModeTagCssClass: modeTagCss,
                ErrorPolicyLabel: errorPolicyLabel,
                ErrorPolicyTagCssClass: errorPolicyTagCss,
                OperationKindDisplay: operationKindDisplay,
                Triggers: triggers,
                Steps: steps,
                RawPipelineJson: JsonSerializer.Serialize(pipeline, PipelinePrettyOptions),
                DomainLabel: domainLabel,
                Continuations: continuations));
        }

        return groups;
    }
}

public sealed record WorkflowPipelineGroupViewModel(
    int SequenceNumber,
    string Name,
    string ModeLabel,
    string ModeTagCssClass,
    string ErrorPolicyLabel,
    string ErrorPolicyTagCssClass,
    string OperationKindDisplay,
    IReadOnlyList<string> Triggers,
    IReadOnlyList<WorkflowPipelineStepRowViewModel> Steps,
    string RawPipelineJson,
    string DomainLabel = "Submission payload",
    IReadOnlyList<string>? Continuations = null)
{
    public bool HasOperationKind => !string.IsNullOrWhiteSpace(OperationKindDisplay);

    public bool HasTriggers => Triggers.Count > 0;

    public bool HasSteps => Steps.Count > 0;

    public bool HasContinuations => Continuations is { Count: > 0 };

    public string StepCountShortDisplay =>
        $"{Steps.Count} step{(Steps.Count == 1 ? string.Empty : "s")}";

    public string StepCountDisplay =>
        $"{Steps.Count} ordered step binding{(Steps.Count == 1 ? string.Empty : "s")}";
}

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
    string StatusTagCssClass,
    string GovernanceTierText = "Schema configurable",
    string GovernanceTierCssClass = "govuk-tag govuk-tag--grey")
{
    public bool HasDependencies => DependsOnDisplay != "—";

    public bool HasProcessName => !string.IsNullOrWhiteSpace(ProcessName) && ProcessName != "—";

    public static WorkflowPipelineStepRowViewModel From(WorkflowPipelineStepInfo info)
    {
        var (statusText, statusCss) = WorkflowsViewModel.MapActivationStatus(info.Status.Key);
        var (tierText, tierCss) = WorkflowsViewModel.MapGovernanceTier(
            info.GovernanceTier?.Key ?? WorkflowStepGovernanceTier.SchemaConfigurable);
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
            StatusTagCssClass: statusCss,
            GovernanceTierText: tierText,
            GovernanceTierCssClass: tierCss);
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
    int SchemaOptOutCount,
    string GovernanceTierText = "Schema configurable",
    string GovernanceTierCssClass = "govuk-tag govuk-tag--grey")
{
    public string SchemaOverridesDisplay =>
        SchemaOptInCount == 0 && SchemaOptOutCount == 0
            ? "None"
            : $"+{SchemaOptInCount} opt-in / -{SchemaOptOutCount} opt-out";

    public static WorkflowStepCatalogRowViewModel From(WorkflowStepCatalogItem item)
    {
        var (statusText, statusCss) = WorkflowsViewModel.MapActivationStatus(item.Status.Key);
        var (tierText, tierCss) = WorkflowsViewModel.MapGovernanceTier(
            item.GovernanceTier?.Key ?? WorkflowStepGovernanceTier.SchemaConfigurable);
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
            SchemaOptOutCount: item.SchemaOptOutCount,
            GovernanceTierText: tierText,
            GovernanceTierCssClass: tierCss);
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
            CategoryLabel: WorkflowsViewModel.FormatCategoryLabel(item.Category.Key),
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
    string ContractGroup,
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
            ContractGroup: summary.ContractGroup,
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

public sealed record WorkflowDialectRowViewModel(
    string DialectId,
    string DisplayName,
    string Version,
    int Priority,
    IReadOnlyList<string> Capabilities,
    string Description)
{
    public bool HasCapabilities => Capabilities.Count > 0;

    public static WorkflowDialectRowViewModel From(ContractDialectDescriptor item)
    {
        return new WorkflowDialectRowViewModel(
            DialectId: item.DialectId,
            DisplayName: item.DisplayName,
            Version: item.Version,
            Priority: item.Priority,
            Capabilities: item.Capabilities,
            Description: item.Description);
    }
}
