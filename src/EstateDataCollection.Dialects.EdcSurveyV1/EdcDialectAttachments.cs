using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

/// <summary>
/// Well-known strongly-typed attachment keys, dialect option keys, and extension helpers
/// owned exclusively by the <c>EstateDataCollection.Dialects.EdcSurveyV1</c> plugin.
/// </summary>
public static class EdcDialectAttachments
{
    public static readonly DialectAttachmentKey<EdcCollectionContract> ContractKey =
        DialectAttachmentKey<EdcCollectionContract>.Create(EdcSurveyEnvelopeV1Dialect.Id, "contract");

    public static readonly DialectAttachmentKey<EdcReferenceData> ReferenceDataKey =
        DialectAttachmentKey<EdcReferenceData>.Create(EdcSurveyEnvelopeV1Dialect.Id, "referenceData");

    public const string AllowEmptyCatalogueTagWarningsOptionKey = "allowEmptyCatalogueTagWarnings";

    public static EdcCollectionContract? GetEdcContract(this DialectAttachmentBag? attachments) =>
        attachments?.Get(ContractKey);

    public static EdcReferenceData? GetEdcReferenceData(this DialectAttachmentBag? attachments) =>
        attachments?.Get(ReferenceDataKey);

    public static DialectAttachmentBag Create(
        EdcCollectionContract? contract = null,
        EdcReferenceData? referenceData = null)
    {
        var builder = DialectAttachmentBag.CreateBuilder(EdcSurveyEnvelopeV1Dialect.Id);
        if (contract is not null)
        {
            builder.Set(ContractKey, contract);
        }

        if (referenceData is not null)
        {
            builder.Set(ReferenceDataKey, referenceData);
        }

        return builder.Build();
    }

    public static SchemaValidationPolicy WithAllowEmptyCatalogueTagWarnings(
        this SchemaValidationPolicy policy,
        bool allow = true)
    {
        var merged = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        if (policy.DialectOptions is { Count: > 0 })
        {
            foreach (var (k, v) in policy.DialectOptions)
            {
                merged[k] = v?.DeepClone();
            }
        }

        merged[AllowEmptyCatalogueTagWarningsOptionKey] = JsonValue.Create(allow);
        return (policy with { DialectOptions = merged }).Normalise();
    }

    public static bool IsAllowEmptyCatalogueTagWarningsEnabled(this SchemaValidationPolicy? policy)
    {
        return policy is not null &&
               policy.TryGetDialectOptionBool(AllowEmptyCatalogueTagWarningsOptionKey, out var enabled) &&
               enabled;
    }
}
