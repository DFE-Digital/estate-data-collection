using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Schemas;

public interface IOdcsContractParser : IInfrastructure
{
    /// <summary>
    /// Determines whether the provided file name, content type, or raw content represents a YAML/ODCS contract.
    /// </summary>
    bool IsOdcsYaml(string? content, string? fileName = null, string? contentType = null);

    /// <summary>
    /// Parses an ODCS v3.2.0 YAML contract into a generated JSON Schema, extracted quality rules,
    /// and any typed opaque dialect-specific attachments extracted by a matching <see cref="IContractDialect"/>.
    /// </summary>
    Result<ParsedOdcsContract> Parse(string odcsYaml, string? targetSchemaName = null);

    /// <summary>
    /// Parses a companion reference-data YAML document through registered <see cref="IContractDialect"/> plugins
    /// into a typed <see cref="DialectAttachmentBag"/>.
    /// </summary>
    Result<DialectAttachmentBag> ParseReferenceData(string referenceDataYaml) =>
        Error.Validation(ErrorCodes.SchemaVerificationFailed, "Reference data YAML parsing is not supported by this parser.");
}
