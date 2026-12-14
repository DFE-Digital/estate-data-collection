using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

public sealed record WorkflowStepOutcome(
    bool Succeeded,
    bool HaltPipeline = false,
    string? Summary = null,
    bool WasSkipped = false,
    SubmissionProcessOutcome? TraceOutcome = null,
    int ItemsEvaluated = 0,
    int ViolationCount = 0,
    bool SuppressRunnerTrace = false,
    string? TraceSummary = null);
