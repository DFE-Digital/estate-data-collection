using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Validators.Workflow;

public sealed class WorkflowRunnerFactory(
    IWorkflowRunner defaultRunner,
    IOptions<ContractGroupOptions> contractGroupOptions
) : IWorkflowRunnerFactory
{
    private readonly IWorkflowRunner _defaultRunner =
        defaultRunner ?? throw new ArgumentNullException(nameof(defaultRunner));
    private readonly ContractGroupOptions _contractGroupOptions =
        (contractGroupOptions ?? throw new ArgumentNullException(nameof(contractGroupOptions))).Value;

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngineDescriptors()
    {
        return _defaultRunner.GetRegisteredEngineDescriptors();
    }

    public IReadOnlyList<IWorkflowStep> GetRegisteredSteps()
    {
        return _defaultRunner.GetRegisteredSteps();
    }

    public IReadOnlyList<WorkflowDefinition> GetRegisteredDefinitions()
    {
        return _defaultRunner.GetRegisteredDefinitions();
    }

    public IWorkflowRunner ResolveRunner(WorkflowRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _defaultRunner;
    }

    public WorkflowContext CreateContext(WorkflowRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var groupProfile = _contractGroupOptions.ResolveProfile(request.Schema.Metadata.Group);

        var pipelineKey = ResolvePipelineKey(request, groupProfile.DefaultPipelineKey);

        var context = new WorkflowContext(
            request.OperationKind,
            request.Schema,
            request.RawPayloadJson,
            request.Options,
            request.SubmissionId,
            request.AmbientFixtures,
            pipelineKey,
            groupProfile);

        if (request.AmbientFixtures is { Count: > 0 })
        {
            SeedCustomAmbientFixtures(context, request.AmbientFixtures);
        }

        if (request.ContextItems is { Count: > 0 })
        {
            foreach (var item in request.ContextItems)
            {
                if (item is not null)
                {
                    context.SetItem(item);
                }
            }
        }

        return context;
    }

    private static void SeedCustomAmbientFixtures(
        WorkflowContext context,
        IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?> fixtures)
    {
        foreach (var (key, value) in fixtures)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            if (key.Equals("cde", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("reference", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("cross_submission", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (key.Equals("ambient", StringComparison.OrdinalIgnoreCase))
            {
                if (value is System.Text.Json.Nodes.JsonObject ambientObj)
                {
                    System.Text.Json.Nodes.JsonObject? customAmbient = null;
                    foreach (var (nestedKey, nestedVal) in ambientObj)
                    {
                        if (nestedKey.Equals("cde", StringComparison.OrdinalIgnoreCase) ||
                            nestedKey.Equals("reference", StringComparison.OrdinalIgnoreCase) ||
                            nestedKey.Equals("cross_submission", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        customAmbient ??= new System.Text.Json.Nodes.JsonObject();
                        customAmbient[nestedKey] = nestedVal?.DeepClone();
                    }

                    if (customAmbient is not null)
                    {
                        context.AmbientContext["ambient"] = customAmbient;
                    }
                }

                continue;
            }

            context.AmbientContext[key] = value?.DeepClone();
        }
    }

    public Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowRunRequest request,
        CancellationToken cancellationToken = default)
    {
        var runner = ResolveRunner(request);
        var context = CreateContext(request);
        return runner.RunAsync(context, cancellationToken);
    }

    private string ResolvePipelineKey(WorkflowRunRequest request, string? groupDefaultPipelineKey)
    {
        if (!string.IsNullOrWhiteSpace(request.PipelineKeyOverride))
        {
            return request.PipelineKeyOverride.Trim();
        }

        if (!string.IsNullOrWhiteSpace(request.Schema.Metadata.EffectiveValidationPolicy.WorkflowPipelineKey))
        {
            return request.Schema.Metadata.EffectiveValidationPolicy.WorkflowPipelineKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(groupDefaultPipelineKey))
        {
            var candidate = groupDefaultPipelineKey.Trim();
            var matched = defaultRunner.GetRegisteredDefinitions().FirstOrDefault(d =>
                d.OperationKind == request.OperationKind &&
                string.Equals(d.PipelineKey, candidate, StringComparison.OrdinalIgnoreCase));

            if (matched is not null)
            {
                return matched.PipelineKey;
            }
        }

        return WorkflowDefinition.DefaultPipelineKey;
    }
}
