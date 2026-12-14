using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Schemas;

public sealed record SchemaIngestionPolicyDecision(
    SchemaIngestionAction Action,
    SemVerBumpKind BumpKind,
    int AssignedInternalVersion,
    string? EffectiveSemanticVersion,
    string? BaselineSemanticVersion,
    string? RejectionReason = null);