using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Schemas;

public sealed record SchemaActivationPolicyDecision(
    SchemaActivationPolicyOutcome Outcome,
    DateTimeOffset? ResolvedEffectiveFromUtc,
    IReadOnlyList<SchemaMetadata> VersionsToRetire,
    IReadOnlyList<SchemaMetadata> VersionsToDeprecate,
    SchemaActivationConfirmationPrompt? ConfirmationPrompt = null,
    Error? BlockingError = null);