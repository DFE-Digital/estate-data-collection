using EstateDataCollection.Common;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Models.Validation;

/// <summary>
/// Typed execution summary produced per validation engine for a single payload evaluation.
/// </summary>
public sealed record ValidationEngineTrace(
    WorkflowEngineDescriptor Descriptor,
    Node<SubmissionProcessOutcome> Outcome,
    int ItemsEvaluated,
    int ViolationCount,
    long DurationMs,
    string? Summary = null,
    string? RuntimeAddress = null);