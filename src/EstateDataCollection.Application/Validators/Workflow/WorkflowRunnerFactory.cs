using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Validators.Workflow;

public sealed class WorkflowRunnerFactory(
    IWorkflowRunner defaultRunner
) : IWorkflowRunnerFactory
{
    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngineDescriptors()
    {
        return defaultRunner.GetRegisteredEngineDescriptors();
    }

    public IReadOnlyList<IWorkflowStep> GetRegisteredSteps()
    {
        return defaultRunner.GetRegisteredSteps();
    }

    public IReadOnlyList<WorkflowDefinition> GetRegisteredDefinitions()
    {
        return defaultRunner.GetRegisteredDefinitions();
    }

    public IWorkflowRunner ResolveRunner(WorkflowRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return defaultRunner;
    }

    public WorkflowContext CreateContext(WorkflowRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var pipelineKey = !string.IsNullOrWhiteSpace(request.PipelineKeyOverride)
            ? request.PipelineKeyOverride.Trim()
            : !string.IsNullOrWhiteSpace(request.Schema.Metadata.EffectiveValidationPolicy.WorkflowPipelineKey)
                ? request.Schema.Metadata.EffectiveValidationPolicy.WorkflowPipelineKey.Trim()
                : WorkflowDefinition.DefaultPipelineKey;

        var context = new WorkflowContext(
            request.OperationKind,
            request.Schema,
            request.RawPayloadJson,
            request.Options,
            request.SubmissionId,
            request.AmbientFixtures,
            pipelineKey);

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

    public Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowRunRequest request,
        CancellationToken cancellationToken = default)
    {
        var runner = ResolveRunner(request);
        var context = CreateContext(request);
        return runner.RunAsync(context, cancellationToken);
    }
}
