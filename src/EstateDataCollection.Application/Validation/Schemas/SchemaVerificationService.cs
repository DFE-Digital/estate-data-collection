using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Json.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Validation.Schemas;

public sealed partial class SchemaVerificationService(
    IBusinessLogicValidator logicValidator,
    ISchemaValidator schemaValidator,
    IOdcsContractParser odcsParser,
    IContractConsistencyAnalyser consistencyAnalyser,
    IPipelineDispatcher pipelineDispatcher,
    IOptions<ValidationOptions> validationOptions,
    SchemaVerificationServiceInstrumentation instrumentation,
    IOptions<FileManagementOptions>? fileManagementOptions = null,
    IContractDialectRegistry? dialectRegistry = null
) : ISchemaVerificationService
{
    private static readonly JsonSerializerOptions RuleJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

    private readonly ValidationOptions _validationOptions =
        (validationOptions ?? throw new ArgumentNullException(nameof(validationOptions))).Value;
    private readonly FileManagementOptions _fileManagementOptions =
        fileManagementOptions?.Value ?? new FileManagementOptions();
    private readonly SchemaVerificationServiceInstrumentation _instrumentation =
        instrumentation ?? throw new ArgumentNullException(nameof(instrumentation));

    private readonly WorkflowEngineDescriptor _schemaEngineDescriptor =
        (schemaValidator ?? throw new ArgumentNullException(nameof(schemaValidator))).Descriptor ?? new WorkflowEngineDescriptor(
            EngineId: "json-schema",
            DisplayName: SchemaValidationMessages.SchemaValidatorFallbackDisplayName,
            Kind: ValidationEngineKinds.StructuralSchema,
            Description: SchemaValidationMessages.SchemaValidatorFallbackDescription);

    private readonly IOdcsContractParser _odcsParser =
        odcsParser ?? throw new ArgumentNullException(nameof(odcsParser));

    private readonly IContractConsistencyAnalyser _consistencyAnalyser =
        consistencyAnalyser ?? throw new ArgumentNullException(nameof(consistencyAnalyser));

    private readonly IPipelineDispatcher _pipelineDispatcher =
        pipelineDispatcher ?? throw new ArgumentNullException(nameof(pipelineDispatcher));

    public Task<Result<SchemaVerificationResult>> VerifyCandidateSchemaAsync(
        string? rawSchemaJson,
        string? rawRulesJson,
        IReadOnlyList<string> sampleValidPayloads,
        IReadOnlyList<string> sampleInvalidPayloads,
        SchemaIdentifierConfig? identifierConfig = null,
        CancellationToken cancellationToken = default,
        SchemaValidationPolicy? validationPolicy = null,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures = null,
        ContractGroupProfile? groupProfile = null)
    {
        return VerifyCandidateSchemaAsync(
            rawSchemaJson,
            rawRulesJson,
            sampleValidPayloads,
            sampleInvalidPayloads,
            identifierConfig,
            cancellationToken,
            validationPolicy,
            ambientFixtures,
            groupProfile,
            filePolicy: null);
    }

    public Task<Result<SchemaVerificationResult>> VerifyCandidateSchemaAsync(
        string? rawSchemaJson,
        string? rawRulesJson,
        IReadOnlyList<string> sampleValidPayloads,
        IReadOnlyList<string> sampleInvalidPayloads,
        SchemaIdentifierConfig? identifierConfig,
        CancellationToken cancellationToken,
        SchemaValidationPolicy? validationPolicy,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures,
        ContractGroupProfile? groupProfile,
        SchemaFilePolicy? filePolicy)
    {
        return VerifyCandidateSchemaAsync(
            rawSchemaJson,
            rawRulesJson,
            sampleValidPayloads,
            sampleInvalidPayloads,
            identifierConfig,
            cancellationToken,
            validationPolicy,
            ambientFixtures,
            groupProfile,
            filePolicy,
            extras: null);
    }

    public async Task<Result<SchemaVerificationResult>> VerifyCandidateSchemaAsync(
        string? rawSchemaJson,
        string? rawRulesJson,
        IReadOnlyList<string> sampleValidPayloads,
        IReadOnlyList<string> sampleInvalidPayloads,
        SchemaIdentifierConfig? identifierConfig,
        CancellationToken cancellationToken,
        SchemaValidationPolicy? validationPolicy,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures,
        ContractGroupProfile? groupProfile,
        SchemaFilePolicy? filePolicy,
        SchemaVerificationExtras? extras)
    {
        var effectiveAnalyserProfile = groupProfile?.AnalyserProfile ?? ContractAnalyserProfile.CreateSubmissionDefault();

        var syntaxErrors = new List<ValidationMessage>();
        var fixtureErrors = new List<ValidationMessage>();
        var warnings = new List<ValidationMessage>();
        var analyserFindings = new List<ValidationError>();
        var additionalIssues = new List<ValidationError>();
        var consistencyTrace = new EngineRunState(_consistencyAnalyser.Descriptor);

        var registeredRuleEngines = logicValidator.GetRegisteredEngines() ?? [];
        var schemaTrace = new EngineRunState(_schemaEngineDescriptor);
        var ruleTraces = new Dictionary<string, EngineRunState>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in registeredRuleEngines)
        {
            ruleTraces[descriptor.EngineId] = new EngineRunState(descriptor);
        }

        var identifierTrace = new EngineRunState(PayloadIdentifierExtractor.Descriptor);
        var enrichmentTraces = new Dictionary<string, EngineRunState>(StringComparer.OrdinalIgnoreCase);

        EngineRunState GetOrCreateEnrichmentTrace(WorkflowEngineDescriptor descriptor)
        {
            if (!enrichmentTraces.TryGetValue(descriptor.EngineId, out var state))
            {
                state = new EngineRunState(descriptor);
                enrichmentTraces[descriptor.EngineId] = state;
            }

            return state;
        }

        EngineRunState GetOrCreateRuleTrace(string engineId)
        {
            if (!ruleTraces.TryGetValue(engineId, out var state))
            {
                var descriptor = new WorkflowEngineDescriptor(
                    EngineId: engineId,
                    DisplayName: engineId,
                    Kind: ValidationEngineKinds.QualityRule,
                    Description: WorkflowMessages.QualityRuleEngineDescription(engineId));
                state = new EngineRunState(descriptor);
                ruleTraces[engineId] = state;
            }

            return state;
        }

        if (string.IsNullOrWhiteSpace(rawSchemaJson) && string.IsNullOrWhiteSpace(rawRulesJson))
        {
            return new SchemaVerificationResult(
                [ValidationMessage.For(ValidationSources.Verification, SchemaValidationMessages.SchemaOrRulesRequired, identifier: "schema", engineType: typeof(SchemaVerificationService))],
                [],
                EngineTraces: BuildEngineTraces(
                    schemaTrace,
                    ruleTraces.Values,
                    identifierTrace,
                    consistencyTrace,
                    hasSchema: false,
                    hasRules: false,
                    identifierEnabled: false,
                    validFixtureCount: 0,
                    invalidFixtureCount: 0,
                    identifierLabel: null));
        }

        SchemaValidationPolicy? odcsValidationPolicy = null;
        SchemaFilePolicy? odcsFilePolicy = null;
        DialectAttachmentBag? dialectAttachments = extras?.DialectAttachments;
        var externalSchemaJson = extras?.ExternalSchemaJson;

        if (!string.IsNullOrWhiteSpace(rawSchemaJson) && _odcsParser.IsOdcsYaml(rawSchemaJson))
        {
            var odcsResult = _odcsParser.Parse(rawSchemaJson);
            if (odcsResult.IsFailure)
            {
                var msg = odcsResult.Error.Description ?? SchemaValidationMessages.OdcsParseFailedFallback;
                _instrumentation.CandidateVerificationCompleted(false, 1, 0);
                return new SchemaVerificationResult(
                    [ValidationMessage.For(ValidationSources.Odcs, msg, identifier: "odcs", engineType: _odcsParser.GetType())],
                    [],
                    EngineTraces: BuildEngineTraces(
                        schemaTrace,
                        ruleTraces.Values,
                        identifierTrace,
                        consistencyTrace,
                        hasSchema: false,
                        hasRules: false,
                        identifierEnabled: false,
                        validFixtureCount: 0,
                        invalidFixtureCount: 0,
                        identifierLabel: null));
            }

            rawSchemaJson = odcsResult.Value.GeneratedSchemaJson;
            odcsValidationPolicy = odcsResult.Value.ValidationPolicy;
            odcsFilePolicy = odcsResult.Value.FilePolicy;
            dialectAttachments = _dialectRegistry.MergeCompanionAttachments(odcsResult.Value.DialectAttachments, dialectAttachments);
            if (string.IsNullOrWhiteSpace(rawRulesJson) && !string.IsNullOrWhiteSpace(odcsResult.Value.GeneratedRulesJson))
            {
                rawRulesJson = odcsResult.Value.GeneratedRulesJson;
            }
        }

        if (!string.IsNullOrWhiteSpace(extras?.RawReferenceDataYaml))
        {
            var refParseResult = _odcsParser.ParseReferenceData(extras.RawReferenceDataYaml);
            if (refParseResult.IsFailure)
            {
                syntaxErrors.Add(ValidationMessage.For(
                    ValidationSources.Odcs,
                    refParseResult.Error.Description ?? "Malformed companion reference-data YAML.",
                    identifier: "referenceData",
                    engineType: _odcsParser.GetType()));
            }
            else
            {
                dialectAttachments = _dialectRegistry.MergeCompanionAttachments(dialectAttachments, refParseResult.Value);
            }
        }

        var hasSchemaInput = !string.IsNullOrWhiteSpace(rawSchemaJson);
        var hasRulesInput = !string.IsNullOrWhiteSpace(rawRulesJson);

        JsonSchema? candidateSchema = null;
        if (hasSchemaInput)
        {
            var syntaxResult = EvaluateSchemaSyntax(rawSchemaJson!, schemaTrace, syntaxErrors, out candidateSchema);
            if (syntaxResult is not null)
            {
                return new SchemaVerificationResult(
                    syntaxResult,
                    [],
                    EngineTraces: BuildEngineTraces(
                        schemaTrace,
                        ruleTraces.Values,
                        identifierTrace,
                        consistencyTrace,
                        hasSchema: true,
                        hasRules: hasRulesInput,
                        identifierEnabled: false,
                        validFixtureCount: 0,
                        invalidFixtureCount: 0,
                        identifierLabel: null));
            }
        }

        IReadOnlyList<BusinessRule>? candidateRules = null;
        if (hasRulesInput)
        {
            EvaluateRulesSyntax(rawRulesJson!, syntaxErrors, GetOrCreateRuleTrace, ruleTraces.Values, out candidateRules);
        }

        var effectivePolicy = (validationPolicy ?? odcsValidationPolicy ?? SchemaValidationPolicy.Default).Normalise();
        var effectiveFilePolicy = (filePolicy ?? odcsFilePolicy)?.Normalise();

        var alignmentInputConfig = effectiveAnalyserProfile.IdentifierAlignment == AnalyserCheckSeverity.Off && identifierConfig is null
            ? SchemaIdentifierConfig.Disabled()
            : identifierConfig;

        var dialectDefaultIdentifier = ResolveDialectDefaultIdentifierConfig(
            candidateSchema is not null ? rawSchemaJson : null,
            dialectAttachments);

        var idAlignStart = Stopwatch.GetTimestamp();
        var identifierAlignment = IdentifierSchemaValidator.ValidateAndAlign(
            candidateSchema is not null ? rawSchemaJson : null,
            alignmentInputConfig,
            _validationOptions.DefaultIdentifierJsonPaths,
            _validationOptions.RequireIdentifierOnFinalise,
            dialectDefaultConfig: dialectDefaultIdentifier,
            dialectRegistry: _dialectRegistry);
        identifierTrace.ElapsedTicks += Stopwatch.GetTimestamp() - idAlignStart;

        if (identifierAlignment.IsEnabled && candidateSchema is not null)
        {
            identifierTrace.ItemsEvaluated++;
        }

        if (!identifierAlignment.IsValid)
        {
            switch (effectiveAnalyserProfile.IdentifierAlignment)
            {
                case AnalyserCheckSeverity.Off:
                    identifierAlignment = new IdentifierSchemaAlignmentResult(
                        IsValid: true,
                        IsEnabled: false,
                        EffectiveConfig: SchemaIdentifierConfig.Disabled(),
                        ResolvedPaths: [],
                        IsRequiredInSchema: false,
                        Errors: []);
                    break;
                case AnalyserCheckSeverity.Warning:
                    identifierTrace.WarningCount += identifierAlignment.Errors.Count;
                    identifierTrace.FirstIssue ??= identifierAlignment.Errors.FirstOrDefault()?.Message;
                    warnings.AddRange(identifierAlignment.Errors);
                    break;
                case AnalyserCheckSeverity.Error:
                default:
                    identifierTrace.ViolationCount += identifierAlignment.Errors.Count;
                    identifierTrace.FirstIssue ??= identifierAlignment.Errors.FirstOrDefault()?.Message;
                    syntaxErrors.AddRange(identifierAlignment.Errors);
                    break;
            }
        }

        var hasDialectAttachments = dialectAttachments.HasAttachments();
        if (candidateRules is { Count: > 0 } || effectivePolicy.Steps is { Count: > 0 } || effectiveFilePolicy is not null || hasDialectAttachments)
        {
            RunConsistencyCheck(
                candidateSchema is not null ? rawSchemaJson : null,
                candidateRules ?? [],
                effectiveAnalyserProfile,
                effectivePolicy,
                groupProfile,
                effectiveFilePolicy,
                dialectAttachments,
                externalSchemaJson,
                consistencyTrace,
                analyserFindings,
                syntaxErrors,
                warnings);
        }

        var effectiveIdentifierType = identifierAlignment.EffectiveConfig?.Type ?? _validationOptions.DefaultIdentifierType;
        var effectiveIdentifierLabel = FormatIdentifierLabel(identifierAlignment, effectiveIdentifierType);

        if (syntaxErrors.Count > 0)
        {
            _instrumentation.CandidateVerificationCompleted(false, syntaxErrors.Count, 0);
            return new SchemaVerificationResult(
                syntaxErrors,
                [],
                ResolvedIdentifierConfig: identifierAlignment.EffectiveConfig,
                Warnings: warnings,
                EngineTraces: BuildEngineTraces(
                    schemaTrace,
                    ruleTraces.Values,
                    identifierTrace,
                    consistencyTrace,
                    hasSchema: candidateSchema is not null || hasSchemaInput,
                    hasRules: hasRulesInput,
                    identifierEnabled: identifierAlignment.IsEnabled && candidateSchema is not null,
                    validFixtureCount: 0,
                    invalidFixtureCount: 0,
                    identifierLabel: effectiveIdentifierLabel),
                AnalyserFindings: analyserFindings);
        }

        ResolvedSchema? candidateResolvedSchema = null;
        if (candidateSchema is not null)
        {
            var effectiveIdForWorkflow = identifierAlignment.IsEnabled && identifierAlignment.IsValid
                ? identifierAlignment.EffectiveConfig
                : SchemaIdentifierConfig.Disabled();
            var transientMeta = SchemaMetadata.CreateDraft(
                name: "candidate-verification",
                version: 1,
                rawJsonSchema: rawSchemaJson!,
                identifierConfig: effectiveIdForWorkflow,
                validationPolicy: effectivePolicy,
                group: groupProfile?.Name,
                filePolicy: effectiveFilePolicy);
            candidateResolvedSchema = new ResolvedSchema(
                Metadata: transientMeta,
                Schema: candidateSchema,
                Rules: candidateRules,
                RawRulesJson: rawRulesJson)
            {
                DialectAttachments = dialectAttachments
            };
        }

        for (var i = 0; i < sampleValidPayloads.Count; i++)
        {
            await EvaluateValidFixtureAsync(
                sampleValidPayloads[i],
                $"SampleValidFixtures:{i}",
                candidateResolvedSchema,
                candidateRules,
                identifierAlignment,
                effectiveIdentifierType,
                effectivePolicy,
                ambientFixtures,
                groupProfile,
                schemaTrace,
                identifierTrace,
                ruleTraces.Values,
                GetOrCreateRuleTrace,
                GetOrCreateEnrichmentTrace,
                fixtureErrors,
                warnings,
                additionalIssues,
                cancellationToken);
        }

        var invalidFixtureOutcomes = new List<InvalidFixtureOutcome>(sampleInvalidPayloads.Count);
        for (var i = 0; i < sampleInvalidPayloads.Count; i++)
        {
            var outcome = await EvaluateInvalidFixtureAsync(
                i,
                sampleInvalidPayloads[i],
                candidateResolvedSchema,
                candidateRules,
                identifierAlignment,
                effectiveIdentifierType,
                effectivePolicy,
                ambientFixtures,
                groupProfile,
                schemaTrace,
                identifierTrace,
                ruleTraces.Values,
                GetOrCreateRuleTrace,
                GetOrCreateEnrichmentTrace,
                fixtureErrors,
                warnings,
                cancellationToken);
            invalidFixtureOutcomes.Add(outcome);
        }

        var isSuccess = syntaxErrors.Count == 0 && fixtureErrors.Count == 0;
        _instrumentation.CandidateVerificationCompleted(isSuccess, syntaxErrors.Count, fixtureErrors.Count);

        var traces = BuildEngineTraces(
            schemaTrace,
            ruleTraces.Values,
            identifierTrace,
            consistencyTrace,
            hasSchema: candidateSchema is not null,
            hasRules: hasRulesInput && candidateRules is { Count: > 0 },
            identifierEnabled: identifierAlignment.IsEnabled && candidateSchema is not null,
            validFixtureCount: sampleValidPayloads.Count,
            invalidFixtureCount: sampleInvalidPayloads.Count,
            identifierLabel: effectiveIdentifierLabel,
            enrichmentStates: enrichmentTraces.Values);

        return new SchemaVerificationResult(
            syntaxErrors,
            fixtureErrors,
            ResolvedIdentifierConfig: identifierAlignment.EffectiveConfig,
            InvalidFixtureOutcomes: invalidFixtureOutcomes,
            Warnings: warnings,
            EngineTraces: traces,
            AnalyserFindings: analyserFindings,
            AdditionalIssues: additionalIssues);
    }

    private IReadOnlyList<ValidationMessage>? EvaluateSchemaSyntax(
        string rawSchemaJson,
        EngineRunState schemaTrace,
        List<ValidationMessage> syntaxErrors,
        out JsonSchema? candidateSchema)
    {
        candidateSchema = null;
        var schemaPhaseStart = Stopwatch.GetTimestamp();
        schemaTrace.ItemsEvaluated++;
        try
        {
            var node = JsonNode.Parse(rawSchemaJson);

            if (node is null)
            {
                schemaTrace.ViolationCount++;
                schemaTrace.FirstIssue ??= SchemaValidationMessages.SchemaJsonEmptyOrNull;
                syntaxErrors.Add(ValidationMessage.For(
                    ValidationSources.Schema,
                    SchemaValidationMessages.SchemaJsonEmptyOrNull,
                    identifier: "schema",
                    engineType: typeof(JsonSchema)));
            }
            else
            {
                var meta = ResolveMetaSchema(node, syntaxErrors);
                if (meta is not null)
                {
                    using var schemaDoc = JsonDocument.Parse(rawSchemaJson);
                    var metaResult = meta.Evaluate(schemaDoc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });

                    if (!metaResult.IsValid)
                    {
                        var metaErrors = new List<ValidationMessage>();
                        CollectSchemaErrors(metaResult, "schema", metaErrors, addFallbackIfEmpty: false);
                        var errors = metaErrors.Distinct().ToList();
                        schemaTrace.ViolationCount += errors.Count;
                        schemaTrace.FirstIssue ??= errors.FirstOrDefault()?.Message;
                        syntaxErrors.AddRange(errors);
                    }
                }
                else
                {
                    schemaTrace.ViolationCount++;
                    schemaTrace.FirstIssue ??= syntaxErrors.LastOrDefault()?.Message;
                }

                candidateSchema = JsonSchemaCompiler.Compile(rawSchemaJson);
            }

            return null;
        }
        catch (Exception ex)
        {
            schemaTrace.HasFailure = true;
            schemaTrace.ViolationCount++;
            schemaTrace.FirstIssue ??= ex.Message;

            return
            [
                ValidationMessage.For(ValidationSources.Schema, SchemaValidationMessages.MalformedJsonSchemaSyntax, identifier: "schema", engineType: typeof(JsonSchema)),
                ValidationMessage.For(ValidationSources.Schema, ex.Message, identifier: "schema", engineType: typeof(JsonSchema))
            ];
        }
        finally
        {
            schemaTrace.ElapsedTicks += Stopwatch.GetTimestamp() - schemaPhaseStart;
        }
    }

    private void EvaluateRulesSyntax(
        string rawRulesJson,
        List<ValidationMessage> syntaxErrors,
        Func<string, EngineRunState> getOrCreateRuleTrace,
        IEnumerable<EngineRunState> registeredStates,
        out IReadOnlyList<BusinessRule>? candidateRules)
    {
        var rulesSyntaxStart = Stopwatch.GetTimestamp();
        var logicSyntaxResult = logicValidator.ValidateRulesSyntax(rawRulesJson, out candidateRules);
        var rulesSyntaxTicks = Stopwatch.GetTimestamp() - rulesSyntaxStart;

        if (candidateRules is { Count: > 0 })
        {
            foreach (var ruleGroup in candidateRules.GroupBy(
                         r => r.ResolveEngine(_validationOptions.DefaultEngine),
                         StringComparer.OrdinalIgnoreCase))
            {
                var engineState = getOrCreateRuleTrace(ruleGroup.Key);
                engineState.RuleCount = ruleGroup.Count();
                engineState.ItemsEvaluated += engineState.RuleCount;
                engineState.ElapsedTicks += rulesSyntaxTicks;
            }
        }
        else if (logicSyntaxResult.IsSuccess && logicSyntaxResult.Value.Count > 0)
        {
            RecordRuleSyntaxErrors(
                rawRulesJson,
                logicSyntaxResult.Value,
                rulesSyntaxTicks,
                getOrCreateRuleTrace,
                registeredStates);
        }

        if (logicSyntaxResult.IsSuccess && logicSyntaxResult.Value.Count > 0)
        {
            syntaxErrors.AddRange(logicSyntaxResult.Value);
        }
    }

    private void RunConsistencyCheck(
        string? rawSchemaJson,
        IReadOnlyList<BusinessRule> candidateRules,
        ContractAnalyserProfile analyserProfile,
        SchemaValidationPolicy effectivePolicy,
        ContractGroupProfile? groupProfile,
        SchemaFilePolicy? effectiveFilePolicy,
        DialectAttachmentBag? dialectAttachments,
        string? externalSchemaJson,
        EngineRunState consistencyTrace,
        List<ValidationError> analyserFindings,
        List<ValidationMessage> syntaxErrors,
        List<ValidationMessage> warnings)
    {
        var consistencyStart = Stopwatch.GetTimestamp();
        var consistencyReport = effectiveFilePolicy is not null || dialectAttachments.HasAttachments()
            ? _consistencyAnalyser.Analyse(new ContractConsistencyAnalysisRequest(
                RawSchemaJson: rawSchemaJson,
                Rules: candidateRules,
                Profile: analyserProfile,
                ValidationPolicy: effectivePolicy,
                ValidationOptions: _validationOptions,
                GroupProfile: groupProfile,
                FilePolicy: effectiveFilePolicy,
                FileManagementOptions: _fileManagementOptions)
            {
                DialectAttachments = dialectAttachments,
                ExternalSchemaJson = externalSchemaJson
            })
            : _consistencyAnalyser.Analyse(
                rawSchemaJson,
                candidateRules,
                analyserProfile,
                effectivePolicy,
                _validationOptions,
                groupProfile);
        consistencyTrace.ElapsedTicks += Stopwatch.GetTimestamp() - consistencyStart;
        consistencyTrace.ItemsEvaluated += candidateRules.Count;

        if (consistencyReport.Findings.Count > 0)
        {
            analyserFindings.AddRange(consistencyReport.Findings);
        }

        if (consistencyReport.Errors.Count > 0)
        {
            consistencyTrace.ViolationCount += consistencyReport.Errors.Count;
            consistencyTrace.FirstIssue ??= consistencyReport.Errors[0].Message;
            syntaxErrors.AddRange(consistencyReport.Errors);
        }

        if (consistencyReport.Warnings.Count > 0)
        {
            consistencyTrace.WarningCount += consistencyReport.Warnings.Count;
            consistencyTrace.FirstIssue ??= consistencyReport.Warnings[0].Message;
            warnings.AddRange(consistencyReport.Warnings);
        }
    }

    private JsonSchema? ResolveMetaSchema(JsonNode schemaNode, List<ValidationMessage> syntaxErrors)
    {
        if (schemaNode is JsonObject obj && obj.TryGetPropertyValue("$schema", out var schemaUriNode) &&
            schemaUriNode is JsonValue val && val.TryGetValue<string>(out var schemaUri) &&
            !string.IsNullOrWhiteSpace(schemaUri))
        {
            if (_validationOptions.AllowedMetaSchemas.Count > 0 &&
                !_validationOptions.AllowedMetaSchemas.Any(allowed =>
                    string.Equals(allowed.TrimEnd('#'), schemaUri.TrimEnd('#'), StringComparison.OrdinalIgnoreCase)))
            {
                syntaxErrors.Add(ValidationMessage.For(
                    ValidationSources.Schema,
                    SchemaValidationMessages.MetaSchemaNotAllowed(schemaUri),
                    identifier: "$schema",
                    path: "/$schema",
                    engineType: typeof(JsonSchema),
                    metadata: new Dictionary<string, object?> { ["schemaUri"] = schemaUri }));
                return null;
            }

            if (schemaUri.Contains("draft-07", StringComparison.OrdinalIgnoreCase))
            {
                return MetaSchemas.Draft7;
            }
        }

        return MetaSchemas.Draft202012;
    }

    private SchemaIdentifierConfig? ResolveDialectDefaultIdentifierConfig(
        string? rawSchemaJson,
        DialectAttachmentBag? dialectAttachments)
    {
        if (dialectAttachments.HasAttachments())
        {
            var matchedByAttachments = _dialectRegistry.ResolveAttachments(dialectAttachments);
            var config = matchedByAttachments.AsCapability<IDialectPolicyProvider>()?.GetDefaultIdentifierConfig(dialectAttachments: dialectAttachments);
            if (config is not null)
            {
                return config;
            }
        }

        if (!string.IsNullOrWhiteSpace(rawSchemaJson))
        {
            try
            {
                if (JsonNode.Parse(rawSchemaJson) is JsonObject rootSchemaObj)
                {
                    return _dialectRegistry
                        .ResolveJsonSchema(rootSchemaObj)
                        .AsCapability<IDialectPolicyProvider>()
                        ?.GetDefaultIdentifierConfig(dialectAttachments: dialectAttachments);
                }
            }
            catch
            {
                // Ignore parse failures here; syntax validation already reported them.
            }
        }

        return null;
    }
}
