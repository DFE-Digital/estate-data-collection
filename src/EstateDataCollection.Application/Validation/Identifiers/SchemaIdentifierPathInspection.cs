namespace EstateDataCollection.Application.Validation.Identifiers;

public sealed record SchemaIdentifierPathInspection(
    bool Exists,
    bool IsScalarCompatible,
    bool IsRequiredInSchema,
    bool AllowsNull,
    string? NormalizedPointer,
    string? FailureReason = null);