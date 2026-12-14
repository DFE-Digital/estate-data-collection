namespace EstateDataCollection.Application.Workflow.Engine.Models;

/// <summary>
/// Condition evaluated before a bound workflow step executes.
/// </summary>
public enum WorkflowStepCondition
{
    /// <summary>
    /// Always run the step regardless of earlier validation issues or step outcomes.
    /// </summary>
    Always = 0,

    /// <summary>
    /// Run only when no <see cref="Common.Results.RuleSeverity.Critical"/> issues have been emitted by earlier steps.
    /// </summary>
    NoCriticalIssues = 1,

    /// <summary>
    /// Run only when no blocking issues (at or above the schema's minimum failure severity) have been emitted.
    /// </summary>
    NoBlockingIssues = 2,

    /// <summary>
    /// Run only when the immediately preceding non-skipped step succeeded.
    /// </summary>
    PreviousStepSucceeded = 3
}
