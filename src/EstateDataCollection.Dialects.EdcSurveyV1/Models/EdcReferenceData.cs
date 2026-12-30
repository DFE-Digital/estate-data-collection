using System.Text.Json.Nodes;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

/// <summary>
/// Parsed representation of a companion <c>*.reference-data.yaml</c> file (<c>kind: EdcReferenceData</c>)
/// holding large reference-data lists (<c>valuesIn: referenceData</c>) and the element catalogue.
/// </summary>
public sealed record EdcReferenceData(
    string Kind,
    string? ContractId,
    string? ContractVersion,
    string? CollectionId,
    string RawSha256,
    IReadOnlyList<EdcElementCatalogueEntry> ElementCatalogueElements,
    IReadOnlyList<EdcRefDataList> RefDataLists);

public sealed record EdcElementCatalogueEntry(
    string Code,
    string? Name,
    string? Scheme,
    string? Parent,
    bool InScope,
    JsonObject? RawNode = null);
