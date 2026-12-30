using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using YamlDotNet.Serialization;

namespace EstateDataCollection.Infrastructure.Registry;

public sealed class OdcsContractParser(
    IContractDialectRegistry? dialectRegistry = null
) : IOdcsContractParser
{
    private const int MaxYamlDepth = 64;

    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

    private static readonly IDeserializer YamlDeserializer = new DeserializerBuilder()
        .WithAttemptingUnquotedStringTypeDeserialization()
        .WithMaximumRecursion(MaxYamlDepth)
        .Build();

    private static readonly ISerializer JsonCompatibleSerializer = new SerializerBuilder()
        .JsonCompatible()
        .Build();

    private static readonly JsonDocumentOptions ParseDocumentOptions = new()
    {
        MaxDepth = MaxYamlDepth
    };

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions PolicyDeserializeOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public bool IsOdcsYaml(string? content, string? fileName = null, string? contentType = null)
    {
        if (!string.IsNullOrWhiteSpace(fileName) &&
            (fileName.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
             fileName.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(contentType) &&
            contentType.Contains("yaml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var trimmed = content.AsSpan().TrimStart();
        if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
        {
            return false;
        }

        return content.Contains("kind: DataContract", StringComparison.OrdinalIgnoreCase) ||
               content.Contains("apiVersion:", StringComparison.OrdinalIgnoreCase);
    }

    public Result<ParsedOdcsContract> Parse(string odcsYaml, string? targetSchemaName = null)
    {
        if (string.IsNullOrWhiteSpace(odcsYaml))
        {
            return Error.Validation(ErrorCodes.PayloadEmpty, SchemaValidationMessages.OdcsYamlCannotBeEmpty);
        }

        JsonNode? rootDoc;
        try
        {
            var jsonText = BoundedYamlParser.DeserializeToJsonString(
                odcsYaml,
                YamlDeserializer,
                JsonCompatibleSerializer,
                maxDepth: MaxYamlDepth);
            if (jsonText is null)
            {
                return Error.Validation(ErrorCodes.SchemaVerificationFailed, SchemaValidationMessages.OdcsYamlDocumentEmpty);
            }

            rootDoc = JsonNode.Parse(jsonText, documentOptions: ParseDocumentOptions);
        }
        catch (Exception ex)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed.GetName(), SchemaValidationMessages.OdcsYamlMalformedSyntax(ex.Message));
        }

        if (rootDoc is not JsonObject contractObj)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed, SchemaValidationMessages.OdcsRootMustBeObject);
        }

        var contractId = GetString(contractObj, "id");
        var contractName = GetString(contractObj, "name");
        var contractVersion = GetString(contractObj, "version");

        if (contractObj["schema"] is not JsonArray schemaArray || schemaArray.Count == 0)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed, SchemaValidationMessages.OdcsMissingSchemaArray);
        }

        JsonObject? selectedSchemaObj = null;
        if (!string.IsNullOrWhiteSpace(targetSchemaName))
        {
            selectedSchemaObj = schemaArray
                .OfType<JsonObject>()
                .FirstOrDefault(s => string.Equals(GetString(s, "name"), targetSchemaName, StringComparison.OrdinalIgnoreCase));
        }

        selectedSchemaObj ??= schemaArray.OfType<JsonObject>().FirstOrDefault();
        if (selectedSchemaObj is null)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed, SchemaValidationMessages.OdcsTargetSchemaNotFound);
        }

        var topCustomProps = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        CollectCustomProperties(contractObj, topCustomProps);
        var matchedDialect = _dialectRegistry.MatchOdcsContract(contractObj, topCustomProps);
        var dialectParser = matchedDialect.AsCapability<IDialectSchemaParser>();

        var validationPolicyResult = ExtractValidationPolicy(contractObj, selectedSchemaObj);
        if (validationPolicyResult.IsFailure)
        {
            return validationPolicyResult.Error;
        }

        var validationPolicy = validationPolicyResult.Value;
        var filePolicy = ExtractFilePolicy(contractObj, selectedSchemaObj);

        var extractedRules = new List<BusinessRule>();
        var parseState = new SchemaBuildState(matchedDialect, dialectParser, topCustomProps);
        var jsonSchemaObj = BuildJsonSchemaObject(
            selectedSchemaObj,
            currentPath: string.Empty,
            isRoot: true,
            isNullable: false,
            extractedRules,
            depth: 0,
            parseState);

        // Auto-attach ODCS primaryKey/unique inferred keyed-array merge rules when keyed merging is enabled without explicit rules
        if (validationPolicy is { DraftMergeStrategy: not DraftMergeStrategy.Rfc7396, KeyedArrayMergeRules: null } &&
            parseState.InferredKeyedMergeRules.Count > 0)
        {
            validationPolicy = (validationPolicy with
            {
                KeyedArrayMergeRules = parseState.InferredKeyedMergeRules.ToArray()
            }).Normalise();
        }

        DialectAttachmentBag? dialectAttachments = null;
        if (dialectParser is not null)
        {
            dialectAttachments = dialectParser.ExtractContractAttachments(
                contractObj,
                selectedSchemaObj,
                topCustomProps,
                parseState.HasNonStandardDateFormat);
            filePolicy = dialectParser.EnrichFilePolicy(filePolicy, topCustomProps);
        }

        var generatedSchemaJson = jsonSchemaObj.ToJsonString(IndentedJsonOptions);
        string? generatedRulesJson = null;

        if (extractedRules.Count > 0)
        {
            generatedRulesJson = JsonSerializer.Serialize(extractedRules, IndentedJsonOptions);
        }

        return new ParsedOdcsContract(
            ContractId: contractId,
            Name: contractName,
            Version: contractVersion,
            GeneratedSchemaJson: generatedSchemaJson,
            GeneratedRulesJson: generatedRulesJson,
            ExtractedRules: extractedRules,
            ValidationPolicy: validationPolicy,
            FilePolicy: filePolicy)
        {
            MatchedDialectId = matchedDialect?.DialectId,
            DialectAttachments = dialectAttachments
        };
    }

    public Result<DialectAttachmentBag> ParseReferenceData(string referenceDataYaml)
    {
        if (string.IsNullOrWhiteSpace(referenceDataYaml))
        {
            return Error.Validation(ErrorCodes.PayloadEmpty, SchemaValidationMessages.OdcsYamlCannotBeEmpty);
        }

        JsonNode? rootDoc;
        try
        {
            var jsonText = BoundedYamlParser.DeserializeToJsonString(
                referenceDataYaml,
                YamlDeserializer,
                JsonCompatibleSerializer,
                maxDepth: MaxYamlDepth);
            if (jsonText is null)
            {
                return Error.Validation(ErrorCodes.SchemaVerificationFailed, SchemaValidationMessages.OdcsYamlDocumentEmpty);
            }

            rootDoc = JsonNode.Parse(jsonText, documentOptions: ParseDocumentOptions);
        }
        catch (Exception ex)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed.GetName(), SchemaValidationMessages.OdcsYamlMalformedSyntax(ex.Message));
        }

        if (rootDoc is not JsonObject refObj)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed, SchemaValidationMessages.OdcsRootMustBeObject);
        }

        foreach (var dialectParser in _dialectRegistry.GetAll().OfType<IDialectSchemaParser>())
        {
            if (dialectParser.TryParseReferenceData(refObj, referenceDataYaml, out var attachments))
            {
                return Result<DialectAttachmentBag>.Success(attachments);
            }
        }

        return Result<DialectAttachmentBag>.Success(DialectAttachmentBag.Empty);
    }

    private sealed class SchemaBuildState(
        IContractDialect? dialect,
        IDialectSchemaParser? dialectParser,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties)
    {
        public IContractDialect? Dialect { get; } = dialect;
        public IDialectSchemaParser? DialectParser { get; } = dialectParser;
        public IReadOnlyDictionary<string, JsonNode?> TopCustomProperties { get; } = topCustomProperties;
        public bool HasNonStandardDateFormat { get; set; }
        public List<KeyedArrayMergeRule> InferredKeyedMergeRules { get; } = [];
    }

    private static Result<SchemaValidationPolicy?> ExtractValidationPolicy(JsonObject contractObj, JsonObject schemaObj)
    {
        var props = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        CollectCustomProperties(contractObj, props);
        CollectCustomProperties(schemaObj, props);

        if (props.Count == 0)
        {
            return Result<SchemaValidationPolicy?>.Success(null);
        }

        var hasAny = false;
        var failOn = RuleSeverity.Error;
        var draftPolicy = CrossSubmissionDraftPolicy.WarnOnDraftReferences;
        decimal? numericTolerance = null;

        if (TryGetCustomString(props, ["failOnMinimumSeverity", "validation.failOnMinimumSeverity"], out var rawSeverity) &&
            RuleSeverityExtensions.TryParse(rawSeverity, out var parsedSeverity))
        {
            failOn = parsedSeverity;
            hasAny = true;
        }

        if (TryGetCustomString(props, ["crossSubmissionDraftPolicy", "validation.crossSubmissionDraftPolicy"], out var rawDraftPolicy) &&
            Enum.TryParse<CrossSubmissionDraftPolicy>(rawDraftPolicy, ignoreCase: true, out var parsedDraftPolicy))
        {
            draftPolicy = parsedDraftPolicy;
            hasAny = true;
        }

        if (TryGetCustomString(props, ["numericToleranceOverride", "validation.numericToleranceOverride"], out var rawTolerance) &&
            decimal.TryParse(rawTolerance, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedTolerance) &&
            parsedTolerance >= 0m)
        {
            numericTolerance = parsedTolerance;
            hasAny = true;
        }

        var draftMergeStrategy = DraftMergeStrategy.Rfc7396;
        if (TryGetCustomString(props, ["draftMergeStrategy", "validation.draftMergeStrategy"], out var rawMergeStrategy) &&
            Enum.TryParse<DraftMergeStrategy>(rawMergeStrategy, ignoreCase: true, out var parsedMergeStrategy))
        {
            draftMergeStrategy = parsedMergeStrategy;
            hasAny = true;
        }

        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules = null;
        if (props.TryGetValue("keyedArrayMergeRules", out var mergeRulesNode) && mergeRulesNode is JsonArray mergeRulesArr)
        {
            keyedArrayRules = ParseKeyedArrayMergeRules(mergeRulesArr);
            if (keyedArrayRules.Count > 0)
            {
                hasAny = true;
                if (draftMergeStrategy == DraftMergeStrategy.Rfc7396)
                {
                    draftMergeStrategy = DraftMergeStrategy.KeyedArray;
                }
            }
        }

        ServerEnvelopePolicy? serverEnvelope = null;
        if (TryGetCustomObject(props, ["serverEnvelope", "validation.serverEnvelope"], out var serverEnvObj) && serverEnvObj is not null)
        {
            try
            {
                serverEnvelope = JsonSerializer.Deserialize<ServerEnvelopePolicy>(
                    serverEnvObj.ToJsonString(),
                    PolicyDeserializeOptions);
                if (serverEnvelope is not null)
                {
                    hasAny = true;
                }
            }
            catch (JsonException ex)
            {
                return Error.Validation(
                    ErrorCodes.SchemaVerificationFailed,
                    $"Invalid ODCS 'serverEnvelope' customProperty: {ex.Message}");
            }
        }

        Dictionary<string, JsonNode?>? dialectOptions = null;
        if (TryGetCustomObject(props, ["dialectOptions", "validation.dialectOptions"], out var dialectOptsObj) && dialectOptsObj is { Count: > 0 })
        {
            dialectOptions = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in dialectOptsObj)
            {
                if (!string.IsNullOrWhiteSpace(k))
                {
                    dialectOptions[k.Trim()] = v?.DeepClone();
                }
            }

            if (dialectOptions.Count > 0)
            {
                hasAny = true;
            }
        }

        var steps = ExtractWorkflowSteps(props);
        if (steps.Count > 0)
        {
            hasAny = true;
        }

        if (!hasAny)
        {
            return Result<SchemaValidationPolicy?>.Success(null);
        }

        var policy = new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = failOn,
            CrossSubmissionDraftPolicy = draftPolicy,
            NumericToleranceOverride = numericTolerance,
            DraftMergeStrategy = draftMergeStrategy,
            KeyedArrayMergeRules = keyedArrayRules is { Count: > 0 } ? keyedArrayRules : null,
            ServerEnvelope = serverEnvelope,
            DialectOptions = dialectOptions is { Count: > 0 } ? dialectOptions : null,
            Steps = steps
        }.Normalise();

        return Result<SchemaValidationPolicy?>.Success(policy);
    }

    private static IReadOnlyList<KeyedArrayMergeRule> ParseKeyedArrayMergeRules(JsonArray arr)
    {
        var rules = new List<KeyedArrayMergeRule>();
        foreach (var item in arr.OfType<JsonObject>())
        {
            var arrayPath = GetString(item, "arrayPath");
            var keyFields = ExtractStringArray(item, "keyFields");
            var fallbackFields = ExtractStringArray(item, "fallbackKeyFields");
            if (!string.IsNullOrWhiteSpace(arrayPath) && keyFields is { Count: > 0 })
            {
                rules.Add(new KeyedArrayMergeRule(arrayPath, keyFields, fallbackFields));
            }
        }

        return rules;
    }

    private static SchemaFilePolicy? ExtractFilePolicy(JsonObject contractObj, JsonObject schemaObj)
    {
        var props = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        CollectCustomProperties(contractObj, props);
        CollectCustomProperties(schemaObj, props);

        if (props.Count == 0)
        {
            return null;
        }

        if (!TryGetCustomObject(props, ["filePolicy", "files", "files.policy", "attachments.policy"], out var policyObj) ||
            policyObj is null)
        {
            return null;
        }

        var enabled = GetBool(policyObj, "enabled") ?? false;
        var allowedExtensions = ExtractStringArray(policyObj, "allowedExtensions");
        var maxFileSizeMb = TryReadInt(policyObj, "maxFileSizeMb");
        var maxSubmissionTotalSizeMb = TryReadInt(policyObj, "maxSubmissionTotalSizeMb");
        var maxFilesPerSubmission = TryReadInt(policyObj, "maxFilesPerSubmission");
        var extractGps = GetBool(policyObj, "extractGpsCoordinates") ?? false;

        RejectedFileFinalisationPolicy? unsafePolicy = null;
        if (GetString(policyObj, "unsafeFileFinalisationPolicy") is { } rawUnsafe &&
            Enum.TryParse<RejectedFileFinalisationPolicy>(rawUnsafe, ignoreCase: true, out var parsedUnsafe))
        {
            unsafePolicy = parsedUnsafe;
        }

        RejectedFileFinalisationPolicy? invalidPolicy = null;
        if (GetString(policyObj, "invalidFileFinalisationPolicy") is { } rawInvalid &&
            Enum.TryParse<RejectedFileFinalisationPolicy>(rawInvalid, ignoreCase: true, out var parsedInvalid))
        {
            invalidPolicy = parsedInvalid;
        }

        List<SchemaFileCategoryPolicy>? categories = null;
        if (policyObj["categories"] is JsonArray categoriesArray && categoriesArray.Count > 0)
        {
            categories = [];
            foreach (var catNode in categoriesArray.OfType<JsonObject>())
            {
                var catName = GetString(catNode, "name");
                if (string.IsNullOrWhiteSpace(catName))
                {
                    continue;
                }

                categories.Add(new SchemaFileCategoryPolicy
                {
                    Name = catName,
                    Description = GetString(catNode, "description"),
                    AllowedExtensions = ExtractStringArray(catNode, "allowedExtensions"),
                    MaxFileSizeMb = TryReadInt(catNode, "maxFileSizeMb"),
                    MaxFiles = TryReadInt(catNode, "maxFiles"),
                    MinFiles = TryReadInt(catNode, "minFiles"),
                    Required = GetBool(catNode, "required") ?? false
                });
            }
        }

        FileManifestBinding? manifestBinding = null;
        if (policyObj["manifestBinding"] is JsonObject manifestObj)
        {
            var arrPtr = GetString(manifestObj, "arrayPointer");
            var fileIdProp = GetString(manifestObj, "fileIdProperty");
            if (!string.IsNullOrWhiteSpace(arrPtr) && !string.IsNullOrWhiteSpace(fileIdProp))
            {
                manifestBinding = new FileManifestBinding
                {
                    ArrayPointer = arrPtr,
                    FileIdProperty = fileIdProp,
                    Sha256Property = GetString(manifestObj, "sha256Property"),
                    CategoryProperty = GetString(manifestObj, "categoryProperty"),
                    RequireReadyOnFinalise = GetBool(manifestObj, "requireReadyOnFinalise") ?? true
                };
            }
        }

        return new SchemaFilePolicy
        {
            Enabled = enabled,
            AllowedExtensions = allowedExtensions,
            MaxFileSizeMb = maxFileSizeMb,
            MaxSubmissionTotalSizeMb = maxSubmissionTotalSizeMb,
            MaxFilesPerSubmission = maxFilesPerSubmission,
            UnsafeFileFinalisationPolicy = unsafePolicy,
            InvalidFileFinalisationPolicy = invalidPolicy,
            ExtractGpsCoordinates = extractGps,
            Categories = categories is { Count: > 0 } ? categories : null,
            ManifestBinding = manifestBinding
        }.Normalise();
    }

    private static IReadOnlyList<string>? ExtractStringArray(JsonObject obj, string propertyName)
    {
        if (obj[propertyName] is not JsonArray arr || arr.Count == 0)
        {
            return null;
        }

        var values = new List<string>(arr.Count);
        foreach (var node in arr)
        {
            if (node is JsonValue val && val.TryGetValue<string>(out var str) && !string.IsNullOrWhiteSpace(str))
            {
                values.Add(str.Trim());
            }
        }

        return values.Count > 0 ? values : null;
    }

    private static int? TryReadInt(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue val)
        {
            return null;
        }

        if (val.TryGetValue<int>(out var intVal))
        {
            return intVal;
        }

        if (val.TryGetValue<long>(out var longVal) && longVal is >= int.MinValue and <= int.MaxValue)
        {
            return (int)longVal;
        }

        if (val.TryGetValue<string>(out var strVal) &&
            int.TryParse(strVal.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static Dictionary<string, WorkflowStepPolicy> ExtractWorkflowSteps(Dictionary<string, JsonNode?> props)
    {
        var steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase);

        JsonObject? stepsObject = null;
        if (TryGetCustomObject(props, ["workflow.steps", "validation.workflow.steps", "workflowSteps"], out var directSteps))
        {
            stepsObject = directSteps;
        }
        else if (TryGetCustomObject(props, ["workflow", "validation.workflow"], out var workflowObj) &&
                 workflowObj is not null &&
                 workflowObj.TryGetPropertyValue("steps", out var nestedSteps) &&
                 nestedSteps is JsonObject nestedStepsObj)
        {
            stepsObject = nestedStepsObj;
        }

        if (stepsObject is null)
        {
            return steps;
        }

        foreach (var (rawStepKey, rawStepValue) in stepsObject)
        {
            if (string.IsNullOrWhiteSpace(rawStepKey) || rawStepValue is null)
            {
                continue;
            }

            var stepKey = rawStepKey.Trim();
            if (rawStepValue is JsonValue valNode)
            {
                if (TryReadBool(valNode, out var boolEnabled))
                {
                    steps[stepKey] = new WorkflowStepPolicy(boolEnabled);
                }

                continue;
            }

            if (rawStepValue is JsonObject stepObj)
            {
                var enabled = GetBool(stepObj, "enabled") ?? false;

                List<string>? operations = null;
                if (stepObj["operations"] is JsonArray opsArr && opsArr.Count > 0)
                {
                    operations = [];
                    foreach (var opNode in opsArr)
                    {
                        if (opNode is JsonValue opVal &&
                            opVal.TryGetValue<string>(out var opStr) &&
                            !string.IsNullOrWhiteSpace(opStr))
                        {
                            operations.Add(opStr.Trim());
                        }
                    }
                }

                Dictionary<string, JsonNode?>? settings = null;
                var settingsSource = stepObj["settings"] as JsonObject ?? stepObj["with"] as JsonObject;
                if (settingsSource is { Count: > 0 })
                {
                    settings = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (settingKey, settingVal) in settingsSource)
                    {
                        if (!string.IsNullOrWhiteSpace(settingKey))
                        {
                            settings[settingKey.Trim()] = settingVal?.DeepClone();
                        }
                    }
                }

                steps[stepKey] = new WorkflowStepPolicy(enabled, operations, settings);
            }
        }

        return steps;
    }

    private static bool TryGetCustomObject(
        Dictionary<string, JsonNode?> props,
        string[] candidateKeys,
        out JsonObject? value)
    {
        foreach (var key in candidateKeys)
        {
            if (props.TryGetValue(key, out var node) && node is JsonObject obj)
            {
                value = obj;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryReadBool(JsonValue valNode, out bool result)
    {
        if (valNode.TryGetValue<bool>(out result))
        {
            return true;
        }

        if (valNode.TryGetValue<string>(out var str) && bool.TryParse(str?.Trim(), out result))
        {
            return true;
        }

        result = false;
        return false;
    }

    private static void CollectCustomProperties(JsonObject source, Dictionary<string, JsonNode?> target)
    {
        if (!source.TryGetPropertyValue("customProperties", out var customNode) || customNode is null)
        {
            return;
        }

        if (customNode is JsonArray arr)
        {
            foreach (var item in arr.OfType<JsonObject>())
            {
                var key = GetString(item, "property") ?? GetString(item, "name") ?? GetString(item, "key");
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                item.TryGetPropertyValue("value", out var valNode);
                target[key.Trim()] = valNode;
            }
        }
        else if (customNode is JsonObject obj)
        {
            foreach (var kvp in obj)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key))
                {
                    target[kvp.Key.Trim()] = kvp.Value;
                }
            }
        }
    }

    private static bool TryGetCustomString(
        Dictionary<string, JsonNode?> props,
        string[] candidateKeys,
        out string? value)
    {
        foreach (var key in candidateKeys)
        {
            if (props.TryGetValue(key, out var node) && node is JsonValue jv)
            {
                value = jv.TryGetValue<string>(out var s) ? s : jv.ToString();
                return true;
            }
        }

        value = null;
        return false;
    }

    private static JsonObject BuildJsonSchemaObject(
        JsonObject odcsNode,
        string currentPath,
        bool isRoot,
        bool isNullable,
        List<BusinessRule> extractedRules,
        int depth,
        SchemaBuildState buildState)
    {
        if (depth > MaxYamlDepth)
        {
            throw new InvalidOperationException(SchemaValidationMessages.OdcsMaxNestingDepthExceeded(MaxYamlDepth));
        }

        var schemaNode = new JsonObject();
        if (isRoot)
        {
            schemaNode["$schema"] = buildState.Dialect is not null
                ? "https://json-schema.org/draft/2020-12/schema"
                : "http://json-schema.org/draft-07/schema#";
        }

        // Extract any quality rules attached at this node
        ExtractQualityRules(odcsNode, currentPath, extractedRules);

        var logicalType = GetString(odcsNode, "logicalType")?.ToLowerInvariant()
                          ?? GetString(odcsNode, "physicalType")?.ToLowerInvariant()
                          ?? "object";

        var baseJsonType = logicalType switch
        {
            "timestamp" or "date" or "string" => "string",
            "integer" or "int" or "long" or "bigint" => "integer",
            "number" or "float" or "double" or "decimal" => "number",
            "boolean" or "bool" => "boolean",
            "array" => "array",
            _ => "object"
        };

        var useNonNullableOptional = buildState.DialectParser?.UseNonNullableOptionalProperties ?? false;
        var effectiveNullable = isNullable && !isRoot && !useNonNullableOptional;
        if (effectiveNullable)
        {
            schemaNode["type"] = new JsonArray(JsonValue.Create(baseJsonType), JsonValue.Create("null"));
        }
        else
        {
            schemaNode["type"] = baseJsonType;
        }

        if (logicalType == "timestamp")
        {
            schemaNode["format"] = "date-time";
        }
        else if (logicalType == "date")
        {
            schemaNode["format"] = "date";
        }

        if (odcsNode["logicalTypeOptions"] is JsonObject typeOpts)
        {
            if (GetString(typeOpts, "pattern") is { } pattern && !string.IsNullOrWhiteSpace(pattern))
            {
                schemaNode["pattern"] = pattern;
            }

            if (GetString(typeOpts, "format") is { } format && !string.IsNullOrWhiteSpace(format))
            {
                if (logicalType == "date" && !string.Equals(format, "date", StringComparison.OrdinalIgnoreCase))
                {
                    // Preserve JSON Schema standard "date" format rather than overwriting with "yyyy-MM-dd",
                    // and flag drift for ContractConsistencyAnalyser.
                    buildState.HasNonStandardDateFormat = true;
                }
                else
                {
                    schemaNode["format"] = format;
                }
            }

            CopyIntOption(typeOpts, schemaNode, "maxLength");
            CopyIntOption(typeOpts, schemaNode, "minLength");
            CopyIntOption(typeOpts, schemaNode, "minItems");
            CopyIntOption(typeOpts, schemaNode, "maxItems");
            CopyNumberOption(typeOpts, schemaNode, "minimum");
            CopyNumberOption(typeOpts, schemaNode, "maximum");
            CopyBoolOption(typeOpts, schemaNode, "uniqueItems");
        }

        if (odcsNode["enum"] is JsonArray enumArr && enumArr.Count > 0)
        {
            var jsonEnum = new JsonArray();
            foreach (var item in enumArr)
            {
                if (item is JsonObject enumObj && enumObj.TryGetPropertyValue("value", out var valNode))
                {
                    jsonEnum.Add(valNode?.DeepClone());
                }
                else if (item is JsonValue enumVal)
                {
                    jsonEnum.Add(enumVal.DeepClone());
                }
            }

            if (effectiveNullable && !jsonEnum.Any(x => x is null))
            {
                jsonEnum.Add(null);
            }

            schemaNode["enum"] = jsonEnum;
        }

        if (baseJsonType == "object")
        {
            var propsArr = odcsNode["properties"] as JsonArray;
            var hasDeclaredProps = propsArr is { Count: > 0 };

            if (propsArr is not null)
            {
                var propertiesObj = new JsonObject();
                var requiredArr = new JsonArray();

                foreach (var propNode in propsArr.OfType<JsonObject>())
                {
                    var propName = GetString(propNode, "name");
                    if (string.IsNullOrWhiteSpace(propName))
                    {
                        continue;
                    }

                    var isRequired = GetBool(propNode, "required") ?? false;
                    if (isRequired)
                    {
                        requiredArr.Add(propName);
                    }

                    var childPath = string.IsNullOrEmpty(currentPath) ? propName : $"{currentPath}.{propName}";
                    var childSchema = BuildJsonSchemaObject(
                        propNode,
                        childPath,
                        isRoot: false,
                        isNullable: !isRequired,
                        extractedRules,
                        depth + 1,
                        buildState);

                    propertiesObj[propName] = childSchema;
                }

                schemaNode["properties"] = propertiesObj;
                if (requiredArr.Count > 0 || !useNonNullableOptional)
                {
                    schemaNode["required"] = requiredArr;
                }
            }

            var nodeCustomProps = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
            CollectCustomProperties(odcsNode, nodeCustomProps);
            if (TryGetCustomBool(nodeCustomProps, ["additionalProperties"], out var explicitAddl) && explicitAddl.HasValue)
            {
                schemaNode["additionalProperties"] = explicitAddl.Value;
            }
            else if (useNonNullableOptional)
            {
                schemaNode["additionalProperties"] = !hasDeclaredProps;
            }

            // Allow matched contract dialect to enrich generated object schemas (e.g. answer allOf/oneOf)
            buildState.DialectParser?.EnrichParsedSchemaNode(
                GetString(odcsNode, "name"),
                schemaNode,
                buildState.TopCustomProperties);
        }
        else if (baseJsonType == "array" && odcsNode["items"] is JsonObject itemsObj)
        {
            var itemRequired = GetBool(itemsObj, "required") ?? false;
            var arrayItemPath = string.IsNullOrEmpty(currentPath) ? "[]" : $"{currentPath}[]";
            schemaNode["items"] = BuildJsonSchemaObject(
                itemsObj,
                arrayItemPath,
                isRoot: false,
                isNullable: !itemRequired,
                extractedRules,
                depth + 1,
                buildState);

            // Auto-infer generic keyed-array merge rules from standard ODCS primaryKey / unique annotations
            if (!string.IsNullOrWhiteSpace(currentPath) && itemsObj["properties"] is JsonArray itemProps)
            {
                var pkFields = itemProps
                    .OfType<JsonObject>()
                    .Where(p => GetBool(p, "primaryKey") == true)
                    .Select(p => GetString(p, "name"))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Cast<string>()
                    .ToArray();

                if (pkFields.Length == 0)
                {
                    var uniqueField = itemProps
                        .OfType<JsonObject>()
                        .Where(p => GetBool(p, "unique") == true)
                        .Select(p => GetString(p, "name"))
                        .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                    if (!string.IsNullOrWhiteSpace(uniqueField))
                    {
                        pkFields = [uniqueField];
                    }
                }

                if (pkFields.Length > 0)
                {
                    var pointerPath = "/" + currentPath.Replace("[]", "/*").Replace('.', '/');
                    buildState.InferredKeyedMergeRules.Add(new KeyedArrayMergeRule(pointerPath, pkFields));
                }
            }
        }

        if (GetString(odcsNode, "description") is { } desc && !string.IsNullOrWhiteSpace(desc))
        {
            schemaNode["description"] = desc;
        }

        return schemaNode;
    }

    private static void CopyIntOption(JsonObject typeOpts, JsonObject schemaNode, string optionName)
    {
        if (TryReadInt(typeOpts, optionName) is { } intVal)
        {
            schemaNode[optionName] = intVal;
        }
    }

    private static void CopyNumberOption(JsonObject typeOpts, JsonObject schemaNode, string optionName)
    {
        if (!typeOpts.TryGetPropertyValue(optionName, out var node) || node is not JsonValue val)
        {
            return;
        }

        if (val.TryGetValue<long>(out var l))
        {
            schemaNode[optionName] = l;
        }
        else if (val.TryGetValue<double>(out var d) && !double.IsNaN(d) && !double.IsInfinity(d))
        {
            schemaNode[optionName] = d;
        }
        else if (val.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            schemaNode[optionName] = parsed;
        }
    }

    private static void CopyBoolOption(JsonObject typeOpts, JsonObject schemaNode, string optionName)
    {
        if (GetBool(typeOpts, optionName) is { } boolVal)
        {
            schemaNode[optionName] = boolVal;
        }
    }

    private static void ExtractQualityRules(
        JsonObject odcsNode,
        string currentPath,
        List<BusinessRule> extractedRules)
    {
        if (odcsNode["quality"] is not JsonArray qualityArr)
        {
            return;
        }

        for (var i = 0; i < qualityArr.Count; i++)
        {
            if (qualityArr[i] is not JsonObject qObj)
            {
                continue;
            }

            var ruleCustomProps = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
            CollectCustomProperties(qObj, ruleCustomProps);

            var id = GetString(qObj, "id") ?? $"ODCS-RULE-{extractedRules.Count + 1}";
            var type = GetString(qObj, "type") ?? "custom";
            var engine = GetString(qObj, "engine");
            var description = GetString(qObj, "description") ?? string.Empty;
            var message = GetString(qObj, "message") ?? description;

            var rawSeverity = GetString(qObj, "severity")
                              ?? (TryGetCustomString(ruleCustomProps, ["severity"], out var cpSev) ? cpSev : null);
            var severity = RuleSeverityExtensions.ParseOrDefault(rawSeverity, RuleSeverity.Error);

            var explicitPath = GetString(qObj, "path")
                               ?? (TryGetCustomString(ruleCustomProps, ["path"], out var cpPath) ? cpPath : null);
            var resolvedPath = !string.IsNullOrWhiteSpace(explicitPath)
                ? explicitPath
                : (string.IsNullOrWhiteSpace(currentPath) ? "/" : currentPath);

            var stage = GetInt(qObj, "stage")
                        ?? (TryGetCustomInt(ruleCustomProps, ["stage"], out var cpStage) ? cpStage : 100);
            var order = GetInt(qObj, "order")
                        ?? (TryGetCustomInt(ruleCustomProps, ["order"], out var cpOrder) ? cpOrder : 0);
            var dependsOn = GetStringList(qObj, "dependsOn")
                            ?? (TryGetCustomStringList(ruleCustomProps, ["dependsOn"], out var cpDeps) ? cpDeps : null);
            var stopOnFailure = GetBool(qObj, "stopOnFailure")
                                ?? (TryGetCustomBool(ruleCustomProps, ["stopOnFailure"], out var cpStop) ? cpStop : null);
            var action = GetString(qObj, "action")
                         ?? (TryGetCustomString(ruleCustomProps, ["action"], out var cpAction) ? cpAction : null);
            var fields = GetStringList(qObj, "fields")
                         ?? (TryGetCustomStringList(ruleCustomProps, ["fields"], out var cpFields) ? cpFields : null);

            JsonNode? implementation = null;
            if (qObj.TryGetPropertyValue("implementation", out var implNode) && implNode is not null)
            {
                implementation = implNode.DeepClone();
            }
            else if (qObj.TryGetPropertyValue("assert", out var assertNode) && assertNode is not null)
            {
                implementation = assertNode.DeepClone();
            }

            // ODCS v3.2.0 type: "text" quality entries without an executable implementation (e.g. COLLECTION-RULES)
            // are prose documentation and must not be turned into failing rules with null assertions.
            if (string.Equals(type, "text", StringComparison.OrdinalIgnoreCase) &&
                implementation is null &&
                fields is not { Count: > 0 })
            {
                continue;
            }

            extractedRules.Add(new BusinessRule
            {
                Id = id,
                Type = type,
                Engine = engine,
                Description = description,
                Message = message,
                Severity = severity,
                Stage = stage,
                Order = order,
                DependsOn = dependsOn,
                StopOnFailure = stopOnFailure,
                Action = action,
                Path = resolvedPath,
                Fields = fields,
                Implementation = implementation
            });
        }
    }

    private static string? GetString(JsonObject obj, string propertyName)
    {
        if (obj.TryGetPropertyValue(propertyName, out var node) && node is JsonValue val)
        {
            if (val.TryGetValue<string>(out var s))
            {
                return s;
            }
            return val.ToString();
        }
        return null;
    }

    private static int? GetInt(JsonObject obj, string propertyName)
    {
        if (obj.TryGetPropertyValue(propertyName, out var node) && node is JsonValue val)
        {
            if (val.TryGetValue<int>(out var i))
            {
                return i;
            }
            if (val.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static bool TryGetCustomInt(Dictionary<string, JsonNode?> props, string[] keys, out int value)
    {
        foreach (var key in keys)
        {
            if (props.TryGetValue(key, out var node) && node is JsonValue jv)
            {
                if (jv.TryGetValue<int>(out var i))
                {
                    value = i;
                    return true;
                }
                if (int.TryParse(jv.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return true;
                }
            }
        }

        value = 0;
        return false;
    }

    private static bool? GetBool(JsonObject obj, string propertyName)
    {
        if (obj.TryGetPropertyValue(propertyName, out var node) && node is JsonValue val)
        {
            if (val.TryGetValue<bool>(out var b))
            {
                return b;
            }
            if (val.TryGetValue<string>(out var s) && bool.TryParse(s, out var parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static bool TryGetCustomBool(Dictionary<string, JsonNode?> props, string[] keys, out bool? value)
    {
        foreach (var key in keys)
        {
            if (props.TryGetValue(key, out var node) && node is JsonValue jv)
            {
                if (jv.TryGetValue<bool>(out var b))
                {
                    value = b;
                    return true;
                }
                if (bool.TryParse(jv.ToString(), out var parsed))
                {
                    value = parsed;
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private static IReadOnlyList<string>? GetStringList(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is null)
        {
            return null;
        }

        return ParseStringListNode(node);
    }

    private static bool TryGetCustomStringList(Dictionary<string, JsonNode?> props, string[] keys, out IReadOnlyList<string>? list)
    {
        foreach (var key in keys)
        {
            if (props.TryGetValue(key, out var node) && node is not null)
            {
                list = ParseStringListNode(node);
                if (list is { Count: > 0 })
                {
                    return true;
                }
            }
        }

        list = null;
        return false;
    }

    private static IReadOnlyList<string>? ParseStringListNode(JsonNode node)
    {
        if (node is JsonArray arr)
        {
            var items = arr
                .OfType<JsonValue>()
                .Select(v => v.TryGetValue<string>(out var s) ? s : v.ToString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!.Trim())
                .ToArray();
            return items.Length > 0 ? items : null;
        }

        if (node is JsonValue jv)
        {
            var str = jv.TryGetValue<string>(out var s) ? s : jv.ToString();
            if (!string.IsNullOrWhiteSpace(str))
            {
                var items = str
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToArray();
                return items.Length > 0 ? items : null;
            }
        }

        return null;
    }
}
