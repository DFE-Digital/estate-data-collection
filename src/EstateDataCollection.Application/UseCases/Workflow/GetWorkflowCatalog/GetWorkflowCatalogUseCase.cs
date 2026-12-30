using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Workflow.Catalog;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;

public sealed class GetWorkflowCatalogUseCase(
    IPipelineDispatcher pipelineDispatcher,
    IBusinessLogicValidator businessLogicValidator,
    IContractConsistencyAnalyser consistencyAnalyser,
    ISchemaRegistry schemaRegistry,
    IOptions<ValidationOptions> options,
    IOptions<ContractGroupOptions> contractGroupOptions,
    IFileValidatorCoordinator? fileValidatorCoordinator = null,
    IFileInspectorCoordinator? fileInspectorCoordinator = null,
    IContractDialectRegistry? dialectRegistry = null
) : IUseCase<GetWorkflowCatalogResult, GetWorkflowCatalogRequest>
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;
    public async Task<Result<GetWorkflowCatalogResult>> ExecuteAsync(
        GetWorkflowCatalogRequest request,
        CancellationToken cancellationToken = default)
    {
        var filterName = string.IsNullOrWhiteSpace(request.PipelineName)
            ? null
            : request.PipelineName.Trim();

        var registeredSteps = pipelineDispatcher.GetRegisteredSteps();
        var stepsById = new Dictionary<string, IWorkflowStep>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in registeredSteps)
        {
            stepsById[step.StepId] = step;
        }

        var definitions = pipelineDispatcher.GetRegisteredDefinitions();
        var availablePipelineNames = definitions
            .Select(d => d.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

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

        // 1. Build Workflow Step Catalog (instance-wide view uses the default contract group).
        var validationOptions = options.Value;
        var defaultGroupProfile = contractGroupOptions.Value.ResolveProfile(null);
        var stepItems = new List<WorkflowStepCatalogItem>(registeredSteps.Count);
        foreach (var step in registeredSteps)
        {
            var hasInstanceOverride = WorkflowStepActivationResolver.TryGetInstanceDefault(validationOptions, step.StepId, out var instanceOverride);
            var hasGroupOverride = defaultGroupProfile.TryGetStepDefault(step.StepId, out var groupOverride);
            var effectiveEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                step.StepId,
                step.DefaultEnabled,
                policy: null,
                validationOptions,
                groupProfile: defaultGroupProfile,
                governanceTier: step.GovernanceTier);

            var status = ResolveActivationStatus(
                step.DefaultEnabled,
                hasInstanceOverride ? instanceOverride : null,
                hasGroupOverride ? groupOverride : null);
            IReadOnlyList<Node<WorkflowOperationKind>>? supportedOps = step.SupportedOperations is { Count: > 0 } ops
                ? ops.Select(o => (Node<WorkflowOperationKind>)o)
                    .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray()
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
                SchemaOptOutCount: optOutCounts.GetValueOrDefault(step.StepId),
                GovernanceTier: (Node<WorkflowStepGovernanceTier>)step.GovernanceTier));
        }

        // 2. Build Pipelines & Ordered Step Bindings
        var pipelines = new List<WorkflowPipelineDescriptor>(definitions.Count);
        foreach (var def in definitions)
        {
            if (filterName is not null &&
                !string.Equals(def.Name, filterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var stepInfos = new List<WorkflowPipelineStepInfo>(def.Steps.Count);
            for (var i = 0; i < def.Steps.Count; i++)
            {
                var binding = def.Steps[i];
                var isRegistered = stepsById.TryGetValue(binding.StepId, out var step);
                var address = new WorkflowStepAddress(def.Name, binding.StepId).ToString();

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
                    var hasInstanceOverride = WorkflowStepActivationResolver.TryGetInstanceDefault(validationOptions, step.StepId, out var instanceOverride);
                    var hasGroupOverride = defaultGroupProfile.TryGetStepDefault(step.StepId, out var groupOverride);
                    effectiveEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                        step.StepId,
                        step.DefaultEnabled,
                        policy: null,
                        validationOptions,
                        groupProfile: defaultGroupProfile,
                        governanceTier: step.GovernanceTier);
                    status = ResolveActivationStatus(
                        step.DefaultEnabled,
                        hasInstanceOverride ? instanceOverride : null,
                        hasGroupOverride ? groupOverride : null);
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
                    Status: status,
                    GovernanceTier: step is not null ? (Node<WorkflowStepGovernanceTier>)step.GovernanceTier : null));
            }

            var triggerDescriptors = def.Triggers
                .Select(t => new WorkflowTriggerDescriptor(t.EventName))
                .ToArray();

            pipelines.Add(new WorkflowPipelineDescriptor(
                Name: def.Name,
                Mode: def.Mode,
                Triggers: triggerDescriptors,
                Steps: stepInfos,
                OperationKind: def.OperationKind.HasValue ? (Node<WorkflowOperationKind>)def.OperationKind.Value : null,
                ErrorPolicy: (Node<WorkflowErrorPolicy>)def.ErrorPolicy,
                Domain: (Node<WorkflowPipelineDomain>)def.Domain,
                Continuations: def.Continuations));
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
                    Category: WorkflowEngineCategory.WorkflowStep,
                    StepAddress: stepItem.StepName,
                    IsDefaultEngine: false,
                    EffectiveEnabled: stepItem.EffectiveDefaultEnabled,
                    Status: stepItem.Status));
            }
        }

        var enabledRuleEnginesSet = new HashSet<string>(
            validationOptions.EnabledEngines ?? [],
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
                var isDefault = string.Equals(ruleEngine.EngineId, validationOptions.DefaultEngine, StringComparison.OrdinalIgnoreCase);
                engines.Add(new WorkflowEngineStatusDescriptor(
                    Descriptor: ruleEngine,
                    Category: WorkflowEngineCategory.QualityRuleEngine,
                    StepAddress: WorkflowStepIds.QualityRules,
                    IsDefaultEngine: isDefault,
                    EffectiveEnabled: isEnabled,
                    Status: isEnabled
                        ? WorkflowStepActivationStatus.EnabledByDefault
                        : WorkflowStepActivationStatus.DisabledByInstanceConfig));
            }
        }

        var consistencyDescriptor = consistencyAnalyser.Descriptor;
        if (seenEngineIds.Add(consistencyDescriptor.EngineId))
        {
            engines.Add(new WorkflowEngineStatusDescriptor(
                Descriptor: consistencyDescriptor,
                Category: WorkflowEngineCategory.ContractAnalyser,
                StepAddress: WorkflowStepIds.ContractConsistency,
                IsDefaultEngine: false,
                EffectiveEnabled: true,
                Status: WorkflowStepActivationStatus.EnabledByDefault));
        }

        if (fileValidatorCoordinator is not null)
        {
            var contentValidationEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                WorkflowStepIds.FileContentValidation,
                defaultEnabled: true,
                policy: null,
                validationOptions,
                groupProfile: defaultGroupProfile,
                governanceTier: WorkflowStepGovernanceTier.PlatformGoverned);

            foreach (var validatorDescriptor in fileValidatorCoordinator.GetRegisteredDescriptors())
            {
                if (!seenEngineIds.Add(validatorDescriptor.EngineId))
                {
                    continue;
                }

                engines.Add(new WorkflowEngineStatusDescriptor(
                    Descriptor: validatorDescriptor,
                    Category: WorkflowEngineCategory.FileValidator,
                    StepAddress: WorkflowStepIds.FileContentValidation,
                    IsDefaultEngine: false,
                    EffectiveEnabled: contentValidationEnabled,
                    Status: contentValidationEnabled
                        ? WorkflowStepActivationStatus.EnabledByDefault
                        : WorkflowStepActivationStatus.DisabledByInstanceConfig));
            }
        }

        if (fileInspectorCoordinator is not null)
        {
            var metadataInspectionEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                WorkflowStepIds.FileMetadataInspection,
                defaultEnabled: false,
                policy: null,
                validationOptions,
                groupProfile: defaultGroupProfile,
                governanceTier: WorkflowStepGovernanceTier.SchemaConfigurable);

            foreach (var inspectorDescriptor in fileInspectorCoordinator.GetRegisteredDescriptors())
            {
                if (!seenEngineIds.Add(inspectorDescriptor.EngineId))
                {
                    continue;
                }

                engines.Add(new WorkflowEngineStatusDescriptor(
                    Descriptor: inspectorDescriptor,
                    Category: WorkflowEngineCategory.FileInspector,
                    StepAddress: WorkflowStepIds.FileMetadataInspection,
                    IsDefaultEngine: false,
                    EffectiveEnabled: metadataInspectionEnabled,
                    Status: metadataInspectionEnabled
                        ? WorkflowStepActivationStatus.EnabledByInstanceConfig
                        : WorkflowStepActivationStatus.DisabledByDefault));
            }
        }

        return new GetWorkflowCatalogResult(
            Engines: engines,
            Steps: stepItems,
            Pipelines: pipelines,
            SchemaOverrides: schemaOverrides,
            DefaultRuleEngine: validationOptions.DefaultEngine,
            UnknownEngineBehavior: validationOptions.UnknownEngineBehavior,
            EnabledRuleEngines: validationOptions.EnabledEngines?.ToArray() ?? [],
            InstanceStepDefaults: new Dictionary<string, bool>(validationOptions.WorkflowStepDefaults, StringComparer.OrdinalIgnoreCase),
            FilteredPipelineName: filterName,
            AvailablePipelineNames: availablePipelineNames,
            Dialects: _dialectRegistry.GetDescriptors());
    }

    private async Task<IReadOnlyList<SchemaWorkflowOverrideSummary>> LoadSchemaOverridesAsync(
        CancellationToken cancellationToken)
    {
        var listResult = await schemaRegistry.ListSchemasAsync(cancellationToken: cancellationToken);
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
            if (policy.Steps is not { Count: > 0 })
            {
                continue;
            }

            var stepMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var (stepKey, stepPolicy) in policy.Steps)
            {
                if (!string.IsNullOrWhiteSpace(stepKey) && stepPolicy is not null)
                {
                    stepMap[stepKey.Trim()] = stepPolicy.Enabled;
                }
            }

            if (stepMap.Count == 0)
            {
                continue;
            }

            overrides.Add(new SchemaWorkflowOverrideSummary(
                SchemaName: schema.Name,
                Version: schema.Version,
                LifecycleState: effectiveState,
                ContractGroup: ContractGroupNames.Normalise(schema.Group),
                StepOverrides: stepMap));
        }

        return overrides
            .OrderBy(o => o.SchemaName, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(o => o.Version)
            .ToArray();
    }

    private static WorkflowStepActivationStatus ResolveActivationStatus(
        bool defaultEnabled,
        bool? instanceOverride,
        bool? groupOverride = null)
    {
        if (groupOverride.HasValue)
        {
            return groupOverride.Value
                ? WorkflowStepActivationStatus.EnabledByContractGroup
                : WorkflowStepActivationStatus.DisabledByContractGroup;
        }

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
}
