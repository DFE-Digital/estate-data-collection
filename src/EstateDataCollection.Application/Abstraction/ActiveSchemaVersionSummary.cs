using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction;

public sealed record ActiveSchemaVersionSummary(
    int Version,
    string? SemanticVersion,
    Node<SchemaLifecycleState> State,
    DateTimeOffset? EffectiveFromUtc,
    DateTimeOffset? EffectiveToUtc);