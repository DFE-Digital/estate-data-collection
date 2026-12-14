using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validators;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schema.GetWorkflowCatalog;

public sealed class GetWorkflowCatalogUseCase(
    IWorkflowRunnerFactory workflowRunnerFactory,
    IBusinessLogicValidator businessLogicValidator,
    IContractConsistencyAnalyser consistencyAnalyser,
    ISchemaRegistry schemaRegistry,
    IOptions<ValidationOptions> options
) : IUseCase<GetWorkflowCatalogResult, GetWorkflowCatalogRequest>
{
    private readonly ValidationOptions _options =
        (options ?? throw new ArgumentNullException(nameof(options))).Value;
    private readonly WorkflowEngineDescriptor _consistencyDescriptor =
        (consistencyAnalyser ?? throw new ArgumentNullException(nameof(consistencyAnalyser))).Descriptor;
    private readonly ISchemaRegistry _schemaRegistry =
        schemaRegistry ?? throw new ArgumentNullException(nameof(schemaRegistry));

    public async Task<Result<GetWorkflowCatalogResult>> ExecuteAsync(
        GetWorkflowCatalogRequest request,
        CancellationToken cancellationToken = default)
    {
        var filterKey = string.IsNullOrWhiteSpace(request.PipelineKey)
            ? null
            : request.PipelineKey.Trim();

        var registeredSteps = workflowRunnerFactory.GetRegisteredSteps();
        var stepsById = new Dictionary<string, IWorkflowStep>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in registeredSteps)
        {
            stepsById[step.StepId] = step;
        }

        var schemaOverrides = await LoadSchemaOverridesAsync(cancellationToken);

        var optInCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var optOutCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var schemaOverride in schemaOverrides)
        {
            foreach (var (stepKey, enabled) in schemaOverride.StepOverrides)
            {
                if (enabled)
                {
                    optInCounts[stepKey] = optInCounts.GetValueOrDefault(stepKey) + 1;
                }
                else
                {
                    optOutCounts[stepKey] = optOutCounts.GetValueOrDefault(stepKey) + 1;
                }
            }
        }

        // 1. Build Workflow Step Catalog
        var stepItems = new List<WorkflowStepCatalogItem>(registeredSteps.Count);
        foreach (var step in registeredSteps)
        {
            var hasInstanceOverride = TryGetInstanceDefault(_options, step.StepId, out var instanceOverride);
            var effectiveEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                step.StepId,
                step.DefaultEnabled,
                policy: null,
                _options);

            var status = ResolveActivationStatus(step.DefaultEnabled, hasInstanceOverride ? instanceOverride : null);
            IReadOnlyList<string>? supportedOps = step is WorkflowStepBase stepBase && stepBase.SupportedOperations is { Count: > 0 } ops
                ? ops.Select(o => o.ToString()).OrderBy(o => o, StringComparer.OrdinalIgnoreCase).ToArray()
                : null;

            stepItems.Add(new WorkflowStepCatalogItem(
                StepName: step.StepId,
                ProcessName: step.ProcessDescriptor.ProcessName,
                EngineDescriptor: step.EngineDescriptor,
                DefaultEnabled: step.DefaultEnabled,
                InstanceDefaultOverride: hasInstanceOverride ? instanceOverride : null,
                EffectiveDefaultEnabled: effectiveEnabled,
                Status: status,
                SupportedOperations: supportedOps,
                SchemaOptInCount: optInCounts.GetValueOrDefault(step.StepId),
                SchemaOptOutCount: optOutCounts.GetValueOrDefault(step.StepId)));
        }

        // 2. Build Pipelines & Ordered Step Bindings
        var definitions = workflowRunnerFactory.GetRegisteredDefinitions();
        var pipelines = new List<WorkflowPipelineDescriptor>(definitions.Count);
        foreach (var def in definitions)
        {
            if (filterKey is not null &&
                !string.Equals(def.PipelineKey, filterKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var stepInfos = new List<WorkflowPipelineStepInfo>(def.Steps.Count);
            for (var i = 0; i < def.Steps.Count; i++)
            {
                var binding = def.Steps[i];
                var isRegistered = stepsById.TryGetValue(binding.StepId, out var step);
                var address = new WorkflowStepAddress(def.PipelineKey, binding.StepId).ToString();

                bool? defaultEnabled = null;
                bool? effectiveEnabled = null;
                WorkflowStepActivationStatus status;

                if (!isRegistered)
                {
                    status = WorkflowStepActivationStatus.Unregistered;
                }
                else if (!binding.Enabled)
                {
                    defaultEnabled = step!.DefaultEnabled;
                    effectiveEnabled = false;
                    status = WorkflowStepActivationStatus.DisabledByInstanceConfig;
                }
                else
                {
                    defaultEnabled = step!.DefaultEnabled;
                    var hasInstanceOverride = TryGetInstanceDefault(_options, step.StepId, out var instanceOverride);
                    effectiveEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                        step.StepId,
                        step.DefaultEnabled,
                        policy: null,
                        _options);
                    status = ResolveActivationStatus(step.DefaultEnabled, hasInstanceOverride ? instanceOverride : null);
                }

                stepInfos.Add(new WorkflowPipelineStepInfo(
                    Order: i + 1,
                    StepId: binding.StepId,
                    RuntimeAddress: address,
                    DisplayName: step?.EngineDescriptor.DisplayName,
                    ProcessName: step?.ProcessDescriptor.ProcessName,
                    BindingEnabled: binding.Enabled,
                    Required: binding.Required,
                    IsRegistered: isRegistered,
                    RunCondition: binding.RunCondition,
                    DependsOnSteps: binding.DependsOnSteps ?? [],
                    DefaultEnabled: defaultEnabled,
                    EffectiveDefaultEnabled: effectiveEnabled,
                    Status: status));
            }

            pipelines.Add(new WorkflowPipelineDescriptor(
                PipelineKey: def.PipelineKey,
                OperationKind: def.OperationKind,
                Steps: stepInfos));
        }

        // 3. Build Engines & Statuses (Workflow Step Engines + Quality Rule Engines + Contract Analyser)
        var engines = new List<WorkflowEngineStatusDescriptor>();
        var seenEngineIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var stepItem in stepItems)
        {
            if (string.Equals(stepItem.StepName, WorkflowStepIds.QualityRules, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (seenEngineIds.Add(stepItem.EngineDescriptor.EngineId))
            {
                engines.Add(new WorkflowEngineStatusDescriptor(
                    Descriptor: stepItem.EngineDescriptor,
                    Category: "WorkflowStep",
                    StepAddress: stepItem.StepName,
                    IsDefaultEngine: false,
                    EffectiveEnabled: stepItem.EffectiveDefaultEnabled,
                    Status: stepItem.Status));
            }
        }

        var enabledRuleEnginesSet = new HashSet<string>(
            _options.EnabledEngines ?? [],
            StringComparer.OrdinalIgnoreCase);

        var ruleEngines = businessLogicValidator.GetRegisteredEngines();
        if (ruleEngines is { Count: > 0 })
        {
            foreach (var ruleEngine in ruleEngines)
            {
                if (!seenEngineIds.Add(ruleEngine.EngineId))
                {
                    continue;
                }

                var isEnabled = enabledRuleEnginesSet.Contains(ruleEngine.EngineId);
                var isDefault = string.Equals(ruleEngine.EngineId, _options.DefaultEngine, StringComparison.OrdinalIgnoreCase);
                engines.Add(new WorkflowEngineStatusDescriptor(
                    Descriptor: ruleEngine,
                    Category: "QualityRuleEngine",
                    StepAddress: WorkflowStepIds.QualityRules,
                    IsDefaultEngine: isDefault,
                    EffectiveEnabled: isEnabled,
                    Status: isEnabled
                        ? WorkflowStepActivationStatus.EnabledByDefault
                        : WorkflowStepActivationStatus.DisabledByInstanceConfig));
            }
        }

        if (seenEngineIds.Add(_consistencyDescriptor.EngineId))
        {
            engines.Add(new WorkflowEngineStatusDescriptor(
                Descriptor: _consistencyDescriptor,
                Category: "ContractAnalyser",
                StepAddress: WorkflowStepIds.ContractConsistency,
                IsDefaultEngine: false,
                EffectiveEnabled: true,
                Status: WorkflowStepActivationStatus.EnabledByDefault));
        }

        var filteredOverrides = filterKey is null
            ? schemaOverrides
            : schemaOverrides
                .Where(o => string.Equals(o.PipelineKey, filterKey, StringComparison.OrdinalIgnoreCase))
                .ToArray();

        var availablePipelineKeys = definitions
            .Select(d => d.PipelineKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new GetWorkflowCatalogResult(
            Engines: engines,
            Steps: stepItems,
            Pipelines: pipelines,
            SchemaOverrides: filteredOverrides,
            DefaultRuleEngine: _options.DefaultEngine,
            UnknownEngineBehavior: _options.UnknownEngineBehavior,
            EnabledRuleEngines: _options.EnabledEngines?.ToArray() ?? [],
            InstanceStepDefaults: new Dictionary<string, bool>(_options.WorkflowStepDefaults, StringComparer.OrdinalIgnoreCase),
            FilteredPipelineKey: filterKey,
            AvailablePipelineKeys: availablePipelineKeys);
    }

    private async Task<IReadOnlyList<SchemaWorkflowOverrideSummary>> LoadSchemaOverridesAsync(CancellationToken cancellationToken)
    {
        var listResult = await _schemaRegistry.ListSchemasAsync(cancellationToken: cancellationToken);
        if (listResult.IsFailure || listResult.Value is not { Count: > 0 } schemas)
        {
            return [];
        }

        var now = DateTimeOffset.UtcNow;
        var overrides = new List<SchemaWorkflowOverrideSummary>();
        foreach (var schema in schemas)
        {
            var effectiveState = schema.GetEffectiveStateAt(now);
            if (effectiveState == SchemaLifecycleState.Deleted)
            {
                continue;
            }

            var policy = schema.EffectiveValidationPolicy;
            var hasPipelineOverride = !string.IsNullOrWhiteSpace(policy.WorkflowPipelineKey) &&
                                      !string.Equals(policy.WorkflowPipelineKey, WorkflowDefinition.DefaultPipelineKey, StringComparison.OrdinalIgnoreCase);
            var hasStepOverrides = policy.Steps is { Count: > 0 };

            if (!hasPipelineOverride && !hasStepOverrides)
            {
                continue;
            }

            var stepMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (policy.Steps is { Count: > 0 })
            {
                foreach (var (stepKey, stepPolicy) in policy.Steps)
                {
                    if (!string.IsNullOrWhiteSpace(stepKey) && stepPolicy is not null)
                    {
                        stepMap[stepKey.Trim()] = stepPolicy.Enabled;
                    }
                }
            }

            overrides.Add(new SchemaWorkflowOverrideSummary(
                SchemaName: schema.Name,
                Version: schema.Version,
                LifecycleState: effectiveState,
                PipelineKey: string.IsNullOrWhiteSpace(policy.WorkflowPipelineKey)
                    ? WorkflowDefinition.DefaultPipelineKey
                    : policy.WorkflowPipelineKey.Trim(),
                StepOverrides: stepMap));
        }

        return overrides
            .OrderBy(o => o.SchemaName, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(o => o.Version)
            .ToArray();
    }

    private static WorkflowStepActivationStatus ResolveActivationStatus(bool defaultEnabled, bool? instanceOverride)
    {
        if (instanceOverride.HasValue)
        {
            return instanceOverride.Value
                ? WorkflowStepActivationStatus.EnabledByInstanceConfig
                : WorkflowStepActivationStatus.DisabledByInstanceConfig;
        }

        return defaultEnabled
            ? WorkflowStepActivationStatus.EnabledByDefault
            : WorkflowStepActivationStatus.DisabledByDefault;
    }

    private static bool TryGetInstanceDefault(ValidationOptions options, string stepName, out bool enabled)
    {
        enabled = false;
        if (options.WorkflowStepDefaults is not { Count: > 0 })
        {
            return false;
        }

        if (options.WorkflowStepDefaults.TryGetValue(stepName, out var direct))
        {
            enabled = direct;
            return true;
        }

        foreach (var (key, value) in options.WorkflowStepDefaults)
        {
            if (string.Equals(key?.Trim(), stepName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                enabled = value;
                return true;
            }
        }

        return false;
    }
}
