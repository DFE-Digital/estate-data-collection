using System.Text.Json.Nodes;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

/// <summary>
/// Strongly-typed representation of the collection catalogue declared in <c>customProperties</c>
/// of a DfE EDC ODCS v3.2.0 contract (e.g. <c>edc-nonccd</c>, <c>edc-nonccd-pre-survey</c>, <c>ccd-core</c>).
/// </summary>
public sealed record EdcCollectionContract
{
    public required string ContractId { get; init; }
    public string? ContractName { get; init; }
    public string? ContractVersion { get; init; }
    public EdcSourceWorkbook? SourceWorkbook { get; init; }
    public required EdcCollectionInfo Collection { get; init; }
    public required EdcEnvelopeInfo Envelope { get; init; }
    public EdcRuleEngineInfo? RuleEngine { get; init; }
    public EdcReferenceDataManifest? ReferenceData { get; init; }
    public string RootLevel { get; init; } = "ESTABLISHMENT";
    public IReadOnlyList<EdcLocationLevel> LocationLevels { get; init; } = [];
    public IReadOnlyList<string> EvidenceTags { get; init; } = [];
    public IReadOnlyList<EdcSection> Sections { get; init; } = [];
    public IReadOnlyList<EdcQuestionPlacement> Questions { get; init; } = [];
    public IReadOnlyList<EdcRefDataList> RefDataLists { get; init; } = [];
    public IReadOnlyList<EdcElementCatalogueEntry> ElementCatalogue { get; init; } = [];
    public EdcPreSurveyInfo? PreSurvey { get; init; }

    /// <summary>
    /// Exact set of top-level property names declared on <c>schema[0].properties</c>
    /// (used for schema-aware server envelope stamping without violating <c>additionalProperties: false</c>).
    /// </summary>
    public IReadOnlySet<string> DeclaredEnvelopeProperties { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Regex pattern enforced on <c>valueCode</c> / <c>valueCodes</c> / <c>reference.code</c> by the envelope schema.
    /// </summary>
    public string? AnswerCodePattern { get; init; }

    /// <summary>
    /// True when the source ODCS declared a non-standard <c>format</c> (e.g. <c>yyyy-MM-dd</c>) on a <c>date</c> property.
    /// </summary>
    public bool HasNonStandardDateFormat { get; init; }

    /// <summary>
    /// Normalised <c>customProperties</c> JSON map exposed as <c>contract</c> inside CEL expressions.
    /// Platform-control keys (<c>workflow*</c>, <c>filePolicy</c>, etc.) are excluded, and missing optional keys
    /// on <c>locationLevels</c> and <c>refDataLists</c> are hydrated with safe defaults for strict CEL runtimes.
    /// </summary>
    public JsonObject RawContractMap { get; init; } = new();

    /// <summary>
    /// Returns a merged contract incorporating companion <c>.reference-data.yaml</c> catalogues
    /// (<c>elementCatalogue.elements</c> and large <c>valuesIn: referenceData</c> lists).
    /// </summary>
    public EdcCollectionContract WithReferenceData(EdcReferenceData? referenceData)
    {
        if (referenceData is null)
        {
            return this;
        }

        var externalById = referenceData.RefDataLists
            .Where(l => !string.IsNullOrWhiteSpace(l.Id))
            .ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);

        var mergedLists = new List<EdcRefDataList>(RefDataLists.Count);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var list in RefDataLists)
        {
            seenIds.Add(list.Id);
            if (externalById.TryGetValue(list.Id, out var externalList) && externalList.Values.Count > 0)
            {
                mergedLists.Add(list with
                {
                    Values = externalList.Values,
                    ValueCount = externalList.Values.Count
                });
            }
            else
            {
                mergedLists.Add(list);
            }
        }

        foreach (var ext in referenceData.RefDataLists)
        {
            if (!string.IsNullOrWhiteSpace(ext.Id) && seenIds.Add(ext.Id))
            {
                mergedLists.Add(ext);
            }
        }

        var mergedElements = referenceData.ElementCatalogueElements.Count > 0
            ? referenceData.ElementCatalogueElements
            : ElementCatalogue;

        return this with
        {
            RefDataLists = mergedLists,
            ElementCatalogue = mergedElements
        };
    }

    public EdcLocationLevel? FindLocationLevel(string? code)
    {
        return string.IsNullOrWhiteSpace(code)
            ? null
            : LocationLevels.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    public EdcRefDataList? FindRefDataList(string? listId)
    {
        return string.IsNullOrWhiteSpace(listId)
            ? null
            : RefDataLists.FirstOrDefault(l => string.Equals(l.Id, listId, StringComparison.OrdinalIgnoreCase));
    }
}