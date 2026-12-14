namespace EstateDataCollection.Application.Workflow.Engine.Models;

public sealed record WorkflowStepBinding(
    string StepId,
    WorkflowStepCondition RunCondition = WorkflowStepCondition.Always,
    bool Enabled = true,
    bool Required = true,
    IReadOnlyList<string>? DependsOnSteps = null);
