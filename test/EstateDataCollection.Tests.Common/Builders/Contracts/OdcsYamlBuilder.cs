using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace EstateDataCollection.Tests.Common.Builders.Contracts;

/// <summary>
/// Dedicated YAML emitter for <see cref="OdcsContractSpec"/> and <see cref="EdcReferenceDataSpec"/>.
/// Uses <see cref="YamlDotNet.RepresentationModel"/> so ODCS customProperties ordering,
/// explicit <c>null</c> vs omitted keys vs empty <c>[]</c>, and YAML 1.1/1.2 scalar quoting
/// (e.g. <c>"YES"</c>, <c>"NO"</c>, <c>"Y"</c>, <c>"N"</c>, <c>"2.0"</c>, <c>"2.0.0"</c>) are
/// completely decoupled from <see cref="EdcSurveyV1ContractBuilder"/>.
/// </summary>
public sealed class OdcsYamlBuilder
{
    private static readonly HashSet<string> YamlBooleanOrNullLiterals = new(StringComparer.OrdinalIgnoreCase)
    {
        "y", "n", "yes", "no", "true", "false", "on", "off", "null", "~"
    };

    public string BuildContract(OdcsContractSpec spec, string? precomputedRefDataYaml = null)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var root = Map()
            .With("apiVersion", spec.ApiVersion)
            .With("kind", spec.Kind)
            .With("id", spec.Id)
            .WithQuoted("name", spec.Name)
            .WithQuoted("version", spec.Version)
            .With("tenant", spec.Tenant)
            .With("domain", spec.Domain)
            .WithNode("schema", LoadEnvelopeSchemaNode());

        var customProps = new YamlSequenceNode();

        if (spec.SourceWorkbook is { } wb)
        {
            AddCustomProp(customProps, "sourceWorkbook", BuildWorkbook(wb));
        }

        AddCustomProp(customProps, "collection", BuildCollection(spec.Collection));

        if (spec.PreSurvey is { } pre)
        {
            AddCustomProp(customProps, "preSurvey", BuildPreSurvey(pre));
        }

        AddCustomProp(customProps, "envelope", BuildEnvelope(spec.Envelope));

        if (spec.ReferenceDataLink is { } refLink)
        {
            var sha = refLink.Sha256Override
                ?? ComputeSha256Hex(
                    precomputedRefDataYaml
                    ?? BuildReferenceData(
                        spec.ReferenceData
                        ?? throw new InvalidOperationException(
                            "ReferenceDataLink requires either ReferenceData or Sha256Override.")));

            AddCustomProp(
                customProps,
                "referenceData",
                Map()
                    .With("file", refLink.File)
                    .With("sha256", sha)
                    .WithNode("contains", StringSeq(refLink.Contains)));
        }

        AddCustomProp(customProps, "rootLevel", new YamlScalarNode(spec.RootLevel));

        if (spec.EvidenceTags is not null)
        {
            AddCustomProp(customProps, "evidenceTags", StringSeq(spec.EvidenceTags));
        }

        AddCustomProp(customProps, "locationLevels", Seq(spec.LocationLevels, BuildLocationLevel));
        AddCustomProp(customProps, "sections", Seq(spec.Sections, BuildSection));
        AddCustomProp(customProps, "refDataLists", Seq(spec.RefDataLists, BuildRefDataList));
        AddCustomProp(customProps, "questions", Seq(spec.Questions, BuildQuestion));

        if (spec.FilePolicy is { } fp)
        {
            AddCustomProp(customProps, "filePolicy", Map().With("enabled", fp.Enabled));
        }

        foreach (var (property, value) in spec.ExtraCustomProperties)
        {
            AddCustomProp(customProps, property, ToYamlNode(value));
        }

        root.WithNode("customProperties", customProps);

        if (spec.ContractCreatedTs is not null)
        {
            root.WithQuoted("contractCreatedTs", spec.ContractCreatedTs);
        }

        return Render(root);
    }

    public string BuildReferenceData(EdcReferenceDataSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var root = Map()
            .With("kind", spec.Kind)
            .With("contractId", spec.ContractId)
            .WithQuoted("contractVersion", spec.ContractVersion)
            .With("collectionId", spec.CollectionId);

        if (spec.SourceWorkbook is { } wb)
        {
            root.WithNode("sourceWorkbook", BuildWorkbook(wb));
        }

        var catalogue = Map()
            .WithNode("schemes", Seq(spec.ElementCatalogue.Schemes, BuildElementScheme))
            .WithNode("elements", Seq(spec.ElementCatalogue.Elements, BuildElementEntry));

        root.WithNode("elementCatalogue", catalogue);
        root.WithNode("refDataLists", Seq(spec.RefDataLists, BuildRefDataList));

        return Render(root);
    }

    public static string ComputeSha256Hex(string content)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static YamlMappingNode BuildWorkbook(SourceWorkbookSpec wb) =>
        Map()
            .With("file", wb.File)
            .WithQuoted("version", wb.Version)
            .WithQuoted("sha256", wb.Sha256);

    private static YamlMappingNode BuildCollection(CollectionSpec collection)
    {
        var map = Map()
            .With("id", collection.Id)
            .WithQuoted("name", collection.Name)
            .WithQuoted("proformaVersion", collection.ProformaVersion)
            .With("status", collection.Status)
            .With("frequency", collection.Frequency);

        if (collection.DataCategories is not null)
        {
            map.WithNode("dataCategories", StringSeq(collection.DataCategories));
        }

        return map;
    }

    private static YamlMappingNode BuildPreSurvey(PreSurveySpec pre) =>
        Map()
            .With("derivedFrom", pre.DerivedFrom)
            .WithNode("excludedRules", Seq(pre.ExcludedRules, static r =>
                Map()
                    .With("ruleId", r.RuleId)
                    .With("reason", r.Reason)));

    private static YamlMappingNode BuildEnvelope(EnvelopeSpec envelope)
    {
        var valueFieldMap = Map();
        foreach (var (answerType, valueField) in envelope.AnswerValueField)
        {
            valueFieldMap.WithNullable(answerType, valueField);
        }

        return Map()
            .WithQuoted("schemaId", envelope.SchemaId)
            .WithQuoted("schemaVersion", envelope.SchemaVersion)
            .WithNode("answerValueField", valueFieldMap)
            .With("ruleEngine", envelope.RuleEngine);
    }

    private static YamlMappingNode BuildElementScheme(ElementSchemeSpec scheme) =>
        Map()
            .With("id", scheme.Id)
            .With("name", scheme.Name);

    private static YamlMappingNode BuildElementEntry(ElementCatalogueEntrySpec element) =>
        Map()
            .With("code", element.Code)
            .WithOptional("name", element.Name)
            .WithOptional("scheme", element.Scheme)
            .WithOptional("parent", element.Parent)
            .With("inScope", element.InScope);

    private static YamlMappingNode BuildLocationLevel(LocationLevelSpec level)
    {
        var map = Map()
            .With("code", level.Code)
            .With("name", level.Name)
            .With("hierarchyOrder", level.HierarchyOrder);

        if (level.ParentLevels is not null)
        {
            map.WithNode("parentLevels", StringSeq(level.ParentLevels));
        }

        if (level.TypeLists is not null)
        {
            map.WithNode("typeLists", StringSeq(level.TypeLists));
        }

        return map
            .With("mandatoryInHierarchy", level.MandatoryInHierarchy)
            .With("multiplePerParent", level.MultiplePerParent)
            .With("elementRequired", level.ElementRequired)
            .With("kind", level.Kind)
            .With("usedByCollection", level.UsedByCollection);
    }

    private static YamlMappingNode BuildSection(SectionSpec section) =>
        Map()
            .With("id", section.Id)
            .With("name", section.Name)
            .With("category", section.Category)
            .With("targetLevel", section.TargetLevel)
            .With("displayOrder", section.DisplayOrder);

    private static YamlMappingNode BuildRefDataList(RefDataListSpec list) =>
        Map()
            .With("id", list.Id)
            .With("name", list.Name)
            .With("kind", list.Kind)
            .WithNode("values", Seq(list.Values, BuildRefDataValue));

    private static YamlMappingNode BuildRefDataValue(RefDataValueSpec value)
    {
        var map = Map()
            .WithSafeString("code", value.Code)
            .WithSafeString("label", value.Label)
            .With("active", value.Active);

        if (value.Exclusive.HasValue)
        {
            map.With("exclusive", value.Exclusive.Value);
        }

        if (value.ParentCode is not null)
        {
            map.WithSafeString("parentCode", value.ParentCode);
        }

        return map;
    }

    private static YamlMappingNode BuildQuestion(QuestionSpec q)
    {
        var map = Map()
            .With("id", q.Id)
            .With("questionId", q.QuestionId)
            .With("sectionId", q.SectionId)
            .With("displayOrder", q.DisplayOrder)
            .With("fieldRef", q.FieldRef)
            .WithSafeString("text", q.Text)
            .With("answerType", q.AnswerType);

        if (q.ValueField is not null)
        {
            map.With("valueField", q.ValueField);
        }

        map.WithOptional("answerListId", q.AnswerListId);
        map.WithOptional("format", q.Format, quoted: true);

        if (q.AllowMultiple.HasValue)
        {
            map.With("allowMultiple", q.AllowMultiple.Value);
        }

        map.With("targetLevel", q.TargetLevel)
            .WithQuoted("mandatory", q.Mandatory)
            .WithOptional("conditionCel", q.ConditionCel, quoted: true);

        if (q.Validation is { Count: > 0 })
        {
            map.WithNode("validation", Seq(q.Validation, BuildQuestionRule));
        }

        return map;
    }

    private static YamlMappingNode BuildQuestionRule(QuestionRuleSpec rule)
    {
        var map = Map()
            .With("id", rule.Id)
            .With("ruleId", rule.RuleId)
            .WithSafeString("name", rule.Name)
            .With("ruleType", rule.RuleType)
            .With("trigger", rule.Trigger)
            .With("severity", rule.Severity)
            .WithQuoted("cel", rule.Cel);

        if (rule.Parameters is { Count: > 0 })
        {
            var parametersMap = Map();
            foreach (var (k, v) in rule.Parameters)
            {
                parametersMap.WithQuoted(k, v);
            }

            map.WithNode("parameters", parametersMap);
        }

        return map
            .WithSafeString("message", rule.Message)
            .With("active", rule.Active);
    }

    private static YamlNode LoadEnvelopeSchemaNode()
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(EdcEnvelopeV11Schema.Yaml));
        return stream.Documents[0].RootNode;
    }

    private static string Render(YamlNode root)
    {
        using var writer = new StringWriter();
        new YamlStream(new YamlDocument(root)).Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private static YamlMappingNode Map() => new();

    private static YamlSequenceNode StringSeq(IEnumerable<string> items)
    {
        var seq = new YamlSequenceNode();
        foreach (var item in items)
        {
            seq.Add(CreateSafeStringScalar(item));
        }

        if (seq.Children.Count == 0)
        {
            seq.Style = SequenceStyle.Flow;
        }

        return seq;
    }

    private static YamlSequenceNode Seq<T>(IEnumerable<T> items, Func<T, YamlNode> map)
    {
        var seq = new YamlSequenceNode();
        foreach (var item in items)
        {
            seq.Add(map(item));
        }

        if (seq.Children.Count == 0)
        {
            seq.Style = SequenceStyle.Flow;
        }

        return seq;
    }

    private static void AddCustomProp(YamlSequenceNode target, string property, YamlNode value) =>
        target.Add(new YamlMappingNode
        {
            { "property", property },
            { "value", value }
        });

    private static YamlNode ToYamlNode(object? value) => value switch
    {
        null => new YamlScalarNode("null") { Style = ScalarStyle.Plain },
        YamlNode node => node,
        string s => CreateSafeStringScalar(s),
        bool b => new YamlScalarNode(b ? "true" : "false") { Style = ScalarStyle.Plain },
        int i => new YamlScalarNode(i.ToString(CultureInfo.InvariantCulture)) { Style = ScalarStyle.Plain },
        long l => new YamlScalarNode(l.ToString(CultureInfo.InvariantCulture)) { Style = ScalarStyle.Plain },
        double d => new YamlScalarNode(d.ToString(CultureInfo.InvariantCulture)) { Style = ScalarStyle.Plain },
        decimal m => new YamlScalarNode(m.ToString(CultureInfo.InvariantCulture)) { Style = ScalarStyle.Plain },
        IDictionary dict => BuildDictionaryNode(dict),
        IEnumerable enumerable => BuildEnumerableNode(enumerable),
        _ => CreateSafeStringScalar(value.ToString() ?? string.Empty)
    };

    private static YamlMappingNode BuildDictionaryNode(IDictionary dict)
    {
        var map = Map();
        foreach (DictionaryEntry entry in dict)
        {
            map.Add(entry.Key.ToString() ?? string.Empty, ToYamlNode(entry.Value));
        }

        return map;
    }

    private static YamlSequenceNode BuildEnumerableNode(IEnumerable items)
    {
        var seq = new YamlSequenceNode();
        foreach (var item in items)
        {
            seq.Add(ToYamlNode(item));
        }

        if (seq.Children.Count == 0)
        {
            seq.Style = SequenceStyle.Flow;
        }

        return seq;
    }

    internal static YamlScalarNode CreateSafeStringScalar(string value)
    {
        var needsQuotes =
            value.Length == 0 ||
            YamlBooleanOrNullLiterals.Contains(value) ||
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        return needsQuotes
            ? new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted }
            : new YamlScalarNode(value);
    }
}

internal static class YamlNodeExtensions
{
    public static YamlMappingNode With(this YamlMappingNode map, string key, string value)
    {
        map.Add(key, new YamlScalarNode(value));
        return map;
    }

    public static YamlMappingNode WithQuoted(this YamlMappingNode map, string key, string value)
    {
        map.Add(key, new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted });
        return map;
    }

    public static YamlMappingNode WithSafeString(this YamlMappingNode map, string key, string value)
    {
        map.Add(key, OdcsYamlBuilder.CreateSafeStringScalar(value));
        return map;
    }

    public static YamlMappingNode WithOptional(this YamlMappingNode map, string key, string? value, bool quoted = false)
    {
        if (value is null)
        {
            return map;
        }

        return quoted ? map.WithQuoted(key, value) : map.With(key, value);
    }

    public static YamlMappingNode With(this YamlMappingNode map, string key, bool value) =>
        map.With(key, value ? "true" : "false");

    public static YamlMappingNode With(this YamlMappingNode map, string key, int value) =>
        map.With(key, value.ToString(CultureInfo.InvariantCulture));

    public static YamlMappingNode WithNullable(this YamlMappingNode map, string key, string? value)
    {
        map.Add(
            key,
            value is null
                ? new YamlScalarNode("null") { Style = ScalarStyle.Plain }
                : new YamlScalarNode(value));
        return map;
    }

    public static YamlMappingNode WithNode(this YamlMappingNode map, string key, YamlNode node)
    {
        map.Add(key, node);
        return map;
    }
}
