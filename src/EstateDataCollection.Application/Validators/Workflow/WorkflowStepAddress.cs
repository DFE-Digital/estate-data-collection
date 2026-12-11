namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Runtime execution address identifying a workflow step invocation within a pipeline.
/// Formats as <c>{PipelineName}.{StepName}</c>, or <c>{PipelineName}.{StepName}@{Version}{Runtime}</c>
/// when version/runtime metadata is supplied.
/// </summary>
public readonly record struct WorkflowStepAddress(
    string PipelineName,
    string StepName,
    string? Version = null,
    string? Runtime = null)
{
    public override string ToString()
    {
        var pipeline = string.IsNullOrWhiteSpace(PipelineName)
            ? WorkflowDefinition.DefaultPipelineKey
            : PipelineName.Trim();
        var step = string.IsNullOrWhiteSpace(StepName)
            ? "unknown-step"
            : StepName.Trim();

        if (string.IsNullOrWhiteSpace(Version) && string.IsNullOrWhiteSpace(Runtime))
        {
            return $"{pipeline}.{step}";
        }

        return $"{pipeline}.{step}@{Version?.Trim()}{Runtime?.Trim()}";
    }
}
