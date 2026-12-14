using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models;

public sealed record SchemaActivationConfirmationPrompt(
    string SchemaName,
    int TargetVersion,
    string Group,
    string? SemanticVersion,
    bool MissingEffectiveDateWarning,
    bool HasActiveVersionConflict,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<ActiveSchemaVersionSummary> ActiveVersions,
    IReadOnlyList<Node<ActiveVersionConflictResolution>> AllowedResolutions);