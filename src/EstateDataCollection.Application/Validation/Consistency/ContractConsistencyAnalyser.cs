using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Validation.Consistency;

/// <summary>
/// Cross-checks JSON Schema AST against Quality Rules (JsonLogic, CEL, Unique) for:
/// path &amp; casing mismatches, enum/literal mismatches, runbook dependency graph errors,
/// severity/threshold inversions, required-vs-conditional-optional conflicts,
/// and ambient references targeting disabled workflow steps (ADR 0029).
/// </summary>
public sealed partial class ContractConsistencyAnalyser(
    IEnumerable<IWorkflowStep> registeredSteps,
    IRuleFunctionRegistry? functionRegistry = null,
    IEnumerable<IQualityRuleEngine>? ruleEngines = null,
    IContractDialectRegistry? dialectRegistry = null
) : IContractConsistencyAnalyser
{
    private const int MaxAstDepth = 12;
    private const string EngineIdValue = "contract-consistency-analyser";
    private const string SourceTag = "Consistency";
    private const string GovernancePolicyViolationCheckKey = "governance_policy_violation";

    private readonly IReadOnlyDictionary<string, WorkflowStepGovernanceTier> _stepGovernanceById =
        BuildStepGovernanceCatalog(registeredSteps);

    private readonly IRuleFunctionRegistry _functionRegistry =
        functionRegistry ?? RuleFunctionRegistry.Default;

    private readonly IContractDialectRegistry _dialectRegistry =
        dialectRegistry ?? ContractDialectRegistry.Default;

    private readonly IReadOnlyDictionary<string, IQualityRuleEngine> _enginesByName =
        (ruleEngines ?? [])
            .GroupBy(e => e.EngineName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> CelReservedWords = new(StringComparer.Ordinal)
    {
        "true", "false", "null", "in", "and", "or",
        "this", "self", "item", "root", "ambient", "answers",
        "has", "size", "int", "uint", "double", "string", "bool", "bytes",
        "timestamp", "duration", "type", "math", "dyn",
        "all", "exists", "exists_one", "filter", "map",
        "contains", "startsWith", "endsWith", "matches",
        "getFullYear", "getMonth", "getDate", "getDayOfMonth", "getDayOfWeek", "getDayOfYear",
        "getHours", "getMinutes", "getSeconds", "getMilliseconds"
    };

    private static readonly HashSet<string> SpecialAmbientRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "ambient", "cde", "reference", "cross_submission", "files",
        "$ancestors", "$index", "answers",
        "valid_site_ids", "valid_block_ids", "valid_evidence_ids", "valid_element_ids", "valid_product_types",
        "value_is_numeric", "value_is_boolean",
        "__edc_ancestors", "__edc_index"
    };

    private static readonly HashSet<string> SpecialAmbientPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "question.expected_asset_type"
    };

    public static WorkflowEngineDescriptor EngineDescriptor { get; } = new(
        EngineId: EngineIdValue,
        DisplayName: ConsistencyAnalyserMessages.DescriptorDisplayName,
        Kind: ValidationEngineKinds.ContractConsistency,
        Description: ConsistencyAnalyserMessages.DescriptorDescription);

    public WorkflowEngineDescriptor Descriptor => EngineDescriptor;

    public ContractConsistencyReport Analyse(
        string? rawSchemaJson,
        IReadOnlyList<BusinessRule>? rules)
    {
        return Analyse(rawSchemaJson, rules, profile: null, validationPolicy: null, validationOptions: null,
            groupProfile: null);
    }

    public ContractConsistencyReport Analyse(
        string? rawSchemaJson,
        IReadOnlyList<BusinessRule>? rules,
        ContractAnalyserProfile? profile,
        SchemaValidationPolicy? validationPolicy = null,
        ValidationOptions? validationOptions = null,
        ContractGroupProfile? groupProfile = null)
    {
        return Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: rawSchemaJson,
            Rules: rules,
            Profile: profile,
            ValidationPolicy: validationPolicy,
            ValidationOptions: validationOptions,
            GroupProfile: groupProfile));
    }

    public ContractConsistencyReport Analyse(ContractConsistencyAnalysisRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rawSchemaJson = request.RawSchemaJson;
        var rules = request.Rules;
        var profile = request.Profile;
        var validationPolicy = request.ValidationPolicy;
        var validationOptions = request.ValidationOptions;
        var groupProfile = request.GroupProfile;
        var filePolicy = request.FilePolicy;
        var fileOptions = request.FileManagementOptions;

        var hasRules = rules is { Count: > 0 };
        var hasStepPolicies = validationPolicy?.Steps is { Count: > 0 };
        var hasFilePolicy = filePolicy is not null;
        var matchedDialect = _dialectRegistry.ResolveAnalysisRequest(request);
        var dialectAnalyser = matchedDialect.AsCapability<IDialectContractAnalyser>();
        var hasDialect = !matchedDialect.IsNullDialect();
        if (!hasRules && !hasStepPolicies && !hasFilePolicy && !hasDialect)
        {
            return new ContractConsistencyReport([], [], []);
        }

        var effectiveProfile = profile ?? groupProfile?.AnalyserProfile ?? ContractAnalyserProfile.CreateSubmissionDefault();

        var findings = new List<ValidationError>();
        var errors = new List<ValidationMessage>();
        var warnings = new List<ValidationMessage>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFinding(
            RuleSeverity severity,
            string propertyPath,
            string message,
            string? ruleId,
            IReadOnlyDictionary<string, object?>? metadata = null)
        {
            if (!TryApplyProfileSeverity(effectiveProfile, dialectAnalyser, metadata, severity, out var effectiveSeverity))
            {
                return;
            }

            var dedupKey = $"{effectiveSeverity}|{ruleId}|{propertyPath}|{message}";
            if (!seenKeys.Add(dedupKey))
            {
                return;
            }

            findings.Add(new ValidationError(
                PropertyPath: string.IsNullOrWhiteSpace(propertyPath) ? "/" : propertyPath,
                Message: message,
                RuleId: ruleId,
                Severity: effectiveSeverity,
                Action: effectiveSeverity.IsAtOrAbove(RuleSeverity.Error) ? "reject_schema" : "highlight_issue",
                EngineId: EngineIdValue));

            var vm = ValidationMessage.For(
                source: SourceTag,
                message: message,
                identifier: ruleId ?? propertyPath,
                path: string.IsNullOrWhiteSpace(propertyPath) ? "/" : propertyPath,
                ruleId: ruleId,
                engineType: typeof(ContractConsistencyAnalyser),
                metadata: metadata);

            if (effectiveSeverity.IsAtOrAbove(RuleSeverity.Error))
            {
                errors.Add(vm);
            }
            else
            {
                warnings.Add(vm);
            }
        }

        // 0. Non-downgradable workflow step & file policy governance checks (ADR 0032): runs even without quality rules.
        if (hasStepPolicies)
        {
            AnalyseWorkflowStepGovernance(validationPolicy!, groupProfile, AddFinding);
        }

        if (hasFilePolicy)
        {
            AnalyseFilePolicyGovernance(filePolicy!, fileOptions ?? new FileManagementOptions(), AddFinding);
        }

        if (dialectAnalyser is not null)
        {
            dialectAnalyser.AnalyseContract(new ContractDialectAnalysisContext(
                request,
                _functionRegistry,
                _enginesByName,
                AddFinding,
                (expr, rId, path) => ValidateCelFunctionCalls(expr, rId, path, AddFinding)));
        }

        if (!hasRules)
        {
            return new ContractConsistencyReport(findings, errors, warnings);
        }

        var ruleList = rules!;

        // 1. Runbook dependency graph checks (DAG, missing target, later stage)
        AnalyseRunbookGraph(ruleList, AddFinding);

        // 2. Parse JSON Schema AST if available
        SchemaAstNode? rootAst = null;
        if (!string.IsNullOrWhiteSpace(rawSchemaJson))
        {
            rootAst = TryBuildSchemaAst(rawSchemaJson);
        }

        // Collectors for cross-rule checks (threshold inversions + required vs conditional-optional)
        var numericBounds = new List<NumericBoundRecord>();
        var unconditionalRequiredRules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var conditionalOptionalRules = new List<(string CanonicalFieldKey, string FieldName, string RuleId, string PropertyPath)>();

        foreach (var rule in ruleList)
        {
            var ruleId = string.IsNullOrWhiteSpace(rule.Id) ? "rule" : rule.Id.Trim();
            var normalizedTargetPath = NormaliseRulePath(rule.Path);

            // Check 2a: Target rule.Path resolves against Schema AST
            SchemaAstNode? targetAst = rootAst;
            if (rootAst is not null && !IsRootPath(normalizedTargetPath))
            {
                var pathRes = ResolvePathInAst(rootAst, normalizedTargetPath);
                if (pathRes.Status == AstLookupStatus.Found)
                {
                    targetAst = pathRes.Node;
                }
                else if (pathRes.Status == AstLookupStatus.OpenObject)
                {
                    targetAst = null;
                }
                else if (pathRes.Status == AstLookupStatus.CaseMismatch)
                {
                    AddFinding(
                        RuleSeverity.Error,
                        ToJsonPointer(normalizedTargetPath),
                        ConsistencyAnalyserMessages.RulePathCaseMismatch(ruleId, rule.Path, pathRes.SuggestedPath),
                        ruleId,
                        new Dictionary<string, object?> { ["check"] = "path_casing", ["suggestion"] = pathRes.SuggestedPath });
                    continue;
                }
                else if (pathRes.Status == AstLookupStatus.Missing)
                {
                    AddFinding(
                        RuleSeverity.Error,
                        ToJsonPointer(normalizedTargetPath),
                        ConsistencyAnalyserMessages.RuleTargetPathMissing(ruleId, rule.Path, pathRes.SuggestedPath),
                        ruleId,
                        new Dictionary<string, object?> { ["check"] = "missing_path", ["suggestion"] = pathRes.SuggestedPath });
                    continue;
                }
            }

            var evalScope = ResolveEvaluationScope(normalizedTargetPath, targetAst);
            var defaultEngine = !string.IsNullOrWhiteSpace(validationOptions?.DefaultEngine)
                ? validationOptions.DefaultEngine
                : "jsonlogic";
            var engine = rule.ResolveEngine(defaultEngine);

            // Check 2b: Unique composite keys
            if (string.Equals(engine, "unique", StringComparison.OrdinalIgnoreCase) && rule.Fields is { Count: > 0 })
            {
                if (rootAst is not null && targetAst is not null)
                {
                    foreach (var fieldExpr in rule.Fields)
                    {
                        if (string.IsNullOrWhiteSpace(fieldExpr) || IsSpecialReference(fieldExpr))
                        {
                            continue;
                        }

                        var trimmedField = fieldExpr.Trim();
                        var fieldRes = ResolveExpressionReference(rootAst, evalScope, trimmedField, allowRootFallback: false);
                        ReportReferenceFinding(ruleId, trimmedField, trimmedField, evalScope, normalizedTargetPath, rootAst, fieldRes, AddFinding);
                    }
                }

                continue;
            }

            // Check 2c: JsonLogic rules
            if (string.Equals(engine, "jsonlogic", StringComparison.OrdinalIgnoreCase) && rule.EffectiveAssertion is not null)
            {
                AnalyzeJsonLogicRule(
                    rule,
                    ruleId,
                    evalScope,
                    rootAst,
                    targetAst,
                    AddFinding,
                    numericBounds,
                    unconditionalRequiredRules,
                    conditionalOptionalRules);
            }
            // Check 2d: CEL rules
            else if (string.Equals(engine, "cel", StringComparison.OrdinalIgnoreCase))
            {
                var expr = ExtractCelExpression(rule.EffectiveAssertion);
                if (!string.IsNullOrWhiteSpace(expr))
                {
                    AnalyseCelRule(
                        rule,
                        ruleId,
                        evalScope,
                        expr,
                        rootAst,
                        targetAst,
                        matchedDialect,
                        AddFinding,
                        numericBounds,
                        unconditionalRequiredRules,
                        conditionalOptionalRules);
                }
            }
        }

        // Check 3: Severity / numeric threshold inversions
        AnalyzeNumericBoundInversions(numericBounds, rootAst, AddFinding);

        // Check 4: Required vs conditional-optional conflicts
        if (rootAst is not null || unconditionalRequiredRules.Count > 0)
        {
            AnalyseRequiredVsOptionalConflicts(
                rootAst,
                unconditionalRequiredRules,
                conditionalOptionalRules,
                AddFinding);
        }

        // Check 5: Ambient references targeting workflow steps that are disabled by effective policy (ADR 0029)
        if (effectiveProfile.DisabledStepAmbientReferences != AnalyserCheckSeverity.Off)
        {
            AnalyseDisabledStepAmbientReferences(
                ruleList,
                profile,
                validationPolicy,
                validationOptions,
                groupProfile,
                filePolicy,
                AddFinding);
        }

        return new ContractConsistencyReport(findings, errors, warnings);
    }

    private static bool TryApplyProfileSeverity(
        ContractAnalyserProfile profile,
        IDialectContractAnalyser? dialectAnalyser,
        IReadOnlyDictionary<string, object?>? metadata,
        RuleSeverity defaultSeverity,
        out RuleSeverity effectiveSeverity)
    {
        effectiveSeverity = defaultSeverity;

        if (metadata is null ||
            !metadata.TryGetValue("check", out var rawCheck) ||
            rawCheck is not string checkKey ||
            string.IsNullOrWhiteSpace(checkKey))
        {
            return true;
        }

        var normalizedKey = checkKey.Trim();
        if (string.Equals(normalizedKey, GovernancePolicyViolationCheckKey, StringComparison.OrdinalIgnoreCase))
        {
            // Governance violations are strictly non-downgradable Errors regardless of ContractAnalyserProfile (ADR 0032).
            effectiveSeverity = RuleSeverity.Error;
            return true;
        }

        AnalyserCheckSeverity? configured = null;
        if (profile.CheckSeverities is { Count: > 0 } overrides &&
            overrides.TryGetValue(normalizedKey, out var explicitOverride))
        {
            configured = explicitOverride;
        }
        else
        {
            configured = normalizedKey.ToLowerInvariant() switch
            {
                "path_casing" or "missing_path" => profile.RuleTargetPaths,
                "missing_dependency" or "later_stage_dependency" or "dependency_cycle" => profile.RuleDependencies,
                "enum_literal_mismatch" => profile.EnumLiterals,
                "threshold_severity_inversion" or "schema_bound_conflict" => profile.ThresholdInversions,
                "required_vs_conditional_optional" => profile.RequiredVsOptionalConflicts,
                "field_casing" => profile.RuleFieldCasing,
                "missing_field" => profile.RuleFieldExistence,
                "disabled_step_ambient_reference" => profile.DisabledStepAmbientReferences,
                "unknown_function" or "invalid_function_arity" => profile.UnknownRuleFunction,
                _ => dialectAnalyser?.DefaultCheckSeverities is { Count: > 0 } dialectDefaults &&
                     dialectDefaults.TryGetValue(normalizedKey, out var dialectSeverity)
                    ? dialectSeverity
                    : null
            };
        }

        if (configured is null)
        {
            return true;
        }

        switch (configured.Value)
        {
            case AnalyserCheckSeverity.Off:
                return false;
            case AnalyserCheckSeverity.Warning:
                effectiveSeverity = RuleSeverity.Warning;
                return true;
            case AnalyserCheckSeverity.Error:
                effectiveSeverity = RuleSeverity.Error;
                return true;
            default:
                return true;
        }
    }

    private void AnalyseWorkflowStepGovernance(
        SchemaValidationPolicy validationPolicy,
        ContractGroupProfile? groupProfile,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var groupName = string.IsNullOrWhiteSpace(groupProfile?.Name)
            ? ContractGroupNames.Default
            : groupProfile.Name;

        foreach (var (rawStepKey, stepPolicy) in validationPolicy.Steps)
        {
            if (string.IsNullOrWhiteSpace(rawStepKey) || stepPolicy is null)
            {
                continue;
            }

            var stepKey = rawStepKey.Trim();
            var propertyPath = $"/validationPolicy/steps/{stepKey}";

            if (!_stepGovernanceById.TryGetValue(stepKey, out var governanceTier))
            {
                addFinding(
                    RuleSeverity.Error,
                    propertyPath,
                    ConsistencyAnalyserMessages.UnknownWorkflowStepPolicy(stepKey),
                    "GOVERNANCE-UNKNOWN-STEP",
                    new Dictionary<string, object?>
                    {
                        ["check"] = GovernancePolicyViolationCheckKey,
                        ["stepId"] = stepKey
                    });
                continue;
            }

            var schemaCanDisableOrNarrow = WorkflowStepActivationResolver.CanSchemaRestrictOperations(
                governanceTier,
                groupProfile);

            if (!stepPolicy.Enabled && !schemaCanDisableOrNarrow)
            {
                addFinding(
                    RuleSeverity.Error,
                    propertyPath,
                    ConsistencyAnalyserMessages.GovernanceCannotDisableStep(stepKey, governanceTier, groupName),
                    "GOVERNANCE-STEP-DISABLE",
                    new Dictionary<string, object?>
                    {
                        ["check"] = GovernancePolicyViolationCheckKey,
                        ["stepId"] = stepKey,
                        ["governanceTier"] = governanceTier.ToString(),
                        ["contractGroup"] = groupName
                    });
            }

            if (stepPolicy.Operations is { Count: > 0 } && !schemaCanDisableOrNarrow)
            {
                addFinding(
                    RuleSeverity.Error,
                    $"{propertyPath}/operations",
                    ConsistencyAnalyserMessages.GovernanceCannotNarrowStepOperations(stepKey, governanceTier, groupName),
                    "GOVERNANCE-STEP-OPERATIONS",
                    new Dictionary<string, object?>
                    {
                        ["check"] = GovernancePolicyViolationCheckKey,
                        ["stepId"] = stepKey,
                        ["governanceTier"] = governanceTier.ToString(),
                        ["contractGroup"] = groupName
                    });
            }
        }
    }

    private static void AnalyseFilePolicyGovernance(
        SchemaFilePolicy filePolicy,
        FileManagementOptions platformOptions,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var platformAllowed = platformOptions.GetEffectiveAllowedFileTypes();

        void CheckExtensions(IReadOnlyList<string>? extensions, string path)
        {
            if (extensions is not { Count: > 0 })
            {
                return;
            }

            foreach (var rawExt in extensions)
            {
                if (string.IsNullOrWhiteSpace(rawExt))
                {
                    continue;
                }

                var ext = SchemaFileCategoryPolicy.NormaliseExtension(rawExt);
                if (FileManagementOptions.AlwaysDeniedExtensions.Contains(ext))
                {
                    addFinding(
                        RuleSeverity.Error,
                        path,
                        $"Schema filePolicy cannot permit always-denied extension '{ext}'.",
                        "GOVERNANCE-FILE-EXTENSION-DENIED",
                        new Dictionary<string, object?>
                        {
                            ["check"] = GovernancePolicyViolationCheckKey,
                            ["extension"] = ext
                        });
                }
                else if (!platformAllowed.ContainsKey(ext))
                {
                    addFinding(
                        RuleSeverity.Error,
                        path,
                        $"Schema filePolicy extension '{ext}' is not in the platform Files:AllowedFileTypes allowlist.",
                        "GOVERNANCE-FILE-EXTENSION-NOT-ALLOWED",
                        new Dictionary<string, object?>
                        {
                            ["check"] = GovernancePolicyViolationCheckKey,
                            ["extension"] = ext
                        });
                }
            }
        }

        CheckExtensions(filePolicy.AllowedExtensions, "/filePolicy/allowedExtensions");

        if (filePolicy.MaxFileSizeMb.HasValue && filePolicy.MaxFileSizeMb.Value > platformOptions.MaxFileSizeMb)
        {
            addFinding(
                RuleSeverity.Error,
                "/filePolicy/maxFileSizeMb",
                $"Schema filePolicy.maxFileSizeMb ({filePolicy.MaxFileSizeMb.Value} MB) exceeds platform ceiling ({platformOptions.MaxFileSizeMb} MB).",
                "GOVERNANCE-FILE-MAX-SIZE",
                new Dictionary<string, object?>
                {
                    ["check"] = GovernancePolicyViolationCheckKey,
                    ["requested"] = filePolicy.MaxFileSizeMb.Value,
                    ["ceiling"] = platformOptions.MaxFileSizeMb
                });
        }

        if (filePolicy.MaxSubmissionTotalSizeMb.HasValue &&
            filePolicy.MaxSubmissionTotalSizeMb.Value > platformOptions.MaxSubmissionTotalSizeMb)
        {
            addFinding(
                RuleSeverity.Error,
                "/filePolicy/maxSubmissionTotalSizeMb",
                $"Schema filePolicy.maxSubmissionTotalSizeMb ({filePolicy.MaxSubmissionTotalSizeMb.Value} MB) exceeds platform ceiling ({platformOptions.MaxSubmissionTotalSizeMb} MB).",
                "GOVERNANCE-FILE-TOTAL-SIZE",
                new Dictionary<string, object?>
                {
                    ["check"] = GovernancePolicyViolationCheckKey,
                    ["requested"] = filePolicy.MaxSubmissionTotalSizeMb.Value,
                    ["ceiling"] = platformOptions.MaxSubmissionTotalSizeMb
                });
        }

        if (filePolicy.MaxFilesPerSubmission.HasValue &&
            filePolicy.MaxFilesPerSubmission.Value > platformOptions.MaxFilesPerSubmission)
        {
            addFinding(
                RuleSeverity.Error,
                "/filePolicy/maxFilesPerSubmission",
                $"Schema filePolicy.maxFilesPerSubmission ({filePolicy.MaxFilesPerSubmission.Value}) exceeds platform ceiling ({platformOptions.MaxFilesPerSubmission}).",
                "GOVERNANCE-FILE-MAX-COUNT",
                new Dictionary<string, object?>
                {
                    ["check"] = GovernancePolicyViolationCheckKey,
                    ["requested"] = filePolicy.MaxFilesPerSubmission.Value,
                    ["ceiling"] = platformOptions.MaxFilesPerSubmission
                });
        }

        if (platformOptions.DefaultUnsafeFilePolicy == RejectedFileFinalisationPolicy.BlockUntilDismissed &&
            filePolicy.UnsafeFileFinalisationPolicy == RejectedFileFinalisationPolicy.AllowAutoDeleted)
        {
            addFinding(
                RuleSeverity.Error,
                "/filePolicy/unsafeFileFinalisationPolicy",
                "Schema filePolicy cannot weaken unsafeFileFinalisationPolicy below platform floor 'BlockUntilDismissed'.",
                "GOVERNANCE-FILE-UNSAFE-POLICY",
                new Dictionary<string, object?>
                {
                    ["check"] = GovernancePolicyViolationCheckKey
                });
        }

        if (platformOptions.DefaultInvalidFilePolicy == RejectedFileFinalisationPolicy.BlockUntilDismissed &&
            filePolicy.InvalidFileFinalisationPolicy == RejectedFileFinalisationPolicy.AllowAutoDeleted)
        {
            addFinding(
                RuleSeverity.Error,
                "/filePolicy/invalidFileFinalisationPolicy",
                "Schema filePolicy cannot weaken invalidFileFinalisationPolicy below platform floor 'BlockUntilDismissed'.",
                "GOVERNANCE-FILE-INVALID-POLICY",
                new Dictionary<string, object?>
                {
                    ["check"] = GovernancePolicyViolationCheckKey
                });
        }

        if (filePolicy.ExtractGpsCoordinates && !platformOptions.AllowGpsMetadataExtraction)
        {
            addFinding(
                RuleSeverity.Error,
                "/filePolicy/extractGpsCoordinates",
                "Schema filePolicy.extractGpsCoordinates cannot be true while platform Files:AllowGpsMetadataExtraction is false.",
                "GOVERNANCE-FILE-GPS-FORBIDDEN",
                new Dictionary<string, object?>
                {
                    ["check"] = GovernancePolicyViolationCheckKey
                });
        }

        if (filePolicy.Categories is { Count: > 0 })
        {
            var effectiveSchemaMaxMb = Math.Min(filePolicy.MaxFileSizeMb ?? platformOptions.MaxFileSizeMb, platformOptions.MaxFileSizeMb);
            for (var i = 0; i < filePolicy.Categories.Count; i++)
            {
                var cat = filePolicy.Categories[i];
                if (cat is null)
                {
                    continue;
                }

                CheckExtensions(cat.AllowedExtensions, $"/filePolicy/categories/{i}/allowedExtensions");

                if (cat.MaxFileSizeMb.HasValue && cat.MaxFileSizeMb.Value > platformOptions.MaxFileSizeMb)
                {
                    addFinding(
                        RuleSeverity.Error,
                        $"/filePolicy/categories/{i}/maxFileSizeMb",
                        $"Category '{cat.Name}' maxFileSizeMb ({cat.MaxFileSizeMb.Value} MB) exceeds platform ceiling ({platformOptions.MaxFileSizeMb} MB).",
                        "GOVERNANCE-FILE-CATEGORY-MAX-SIZE",
                        new Dictionary<string, object?>
                        {
                            ["check"] = GovernancePolicyViolationCheckKey,
                            ["category"] = cat.Name,
                            ["requested"] = cat.MaxFileSizeMb.Value,
                            ["ceiling"] = platformOptions.MaxFileSizeMb
                        });
                }
                else if (cat.MaxFileSizeMb.HasValue && cat.MaxFileSizeMb.Value > effectiveSchemaMaxMb)
                {
                    addFinding(
                        RuleSeverity.Error,
                        $"/filePolicy/categories/{i}/maxFileSizeMb",
                        $"Category '{cat.Name}' maxFileSizeMb ({cat.MaxFileSizeMb.Value} MB) exceeds schema filePolicy.maxFileSizeMb ({effectiveSchemaMaxMb} MB).",
                        "GOVERNANCE-FILE-CATEGORY-MAX-SIZE",
                        new Dictionary<string, object?>
                        {
                            ["check"] = GovernancePolicyViolationCheckKey,
                            ["category"] = cat.Name
                        });
                }
            }
        }
    }

    private static IReadOnlyDictionary<string, WorkflowStepGovernanceTier> BuildStepGovernanceCatalog(
        IEnumerable<IWorkflowStep> registeredSteps)
    {
        ArgumentNullException.ThrowIfNull(registeredSteps);

        var map = new Dictionary<string, WorkflowStepGovernanceTier>(StringComparer.OrdinalIgnoreCase);

        foreach (var step in registeredSteps)
        {
            if (step is not null && !string.IsNullOrWhiteSpace(step.StepId))
            {
                map[step.StepId.Trim()] = step.GovernanceTier;
            }
        }

        return map;
    }

    private static void AnalyseDisabledStepAmbientReferences(
        IReadOnlyList<BusinessRule> rules,
        ContractAnalyserProfile? profile,
        SchemaValidationPolicy? validationPolicy,
        ValidationOptions? validationOptions,
        ContractGroupProfile? groupProfile,
        SchemaFilePolicy? filePolicy,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        if (profile is null && validationPolicy is null && validationOptions is null && groupProfile is null && filePolicy is null)
        {
            // Without any effective policy context we cannot know which workflow steps are enabled.
            return;
        }

        var defaultEngine = !string.IsNullOrWhiteSpace(validationOptions?.DefaultEngine)
            ? validationOptions.DefaultEngine
            : "jsonlogic";

        foreach (var rule in rules)
        {
            var ruleId = string.IsNullOrWhiteSpace(rule.Id) ? "rule" : rule.Id.Trim();
            var normalizedTargetPath = NormaliseRulePath(rule.Path);
            var engine = rule.ResolveEngine(defaultEngine);

            var ambientRefs = new List<string>();
            if (string.Equals(engine, "jsonlogic", StringComparison.OrdinalIgnoreCase) && rule.EffectiveAssertion is not null)
            {
                CollectJsonLogicAmbientVars(rule.EffectiveAssertion, ambientRefs);
            }
            else if (string.Equals(engine, "cel", StringComparison.OrdinalIgnoreCase))
            {
                var expr = ExtractCelExpression(rule.EffectiveAssertion);
                if (!string.IsNullOrWhiteSpace(expr))
                {
                    var masked = MaskStringLiterals(expr, out _);
                    foreach (Match match in CelIdentifierChainRegex().Matches(masked))
                    {
                        var token = match.Value;
                        if (ResolveRequiredStepForAmbientReference(token) is not null)
                        {
                            ambientRefs.Add(token);
                        }
                    }
                }
            }

            if (ambientRefs.Count == 0)
            {
                continue;
            }

            var reportedStepsForRule = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ambientRef in ambientRefs)
            {
                var requiredStepId = ResolveRequiredStepForAmbientReference(ambientRef);
                if (requiredStepId is not null && reportedStepsForRule.Add(requiredStepId))
                {
                    var isStepEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                        requiredStepId,
                        defaultEnabled: false,
                        validationPolicy,
                        validationOptions,
                        groupProfile,
                        filePolicy: filePolicy);

                    if (!isStepEnabled)
                    {
                        addFinding(
                            RuleSeverity.Warning,
                            ToJsonPointer(normalizedTargetPath),
                            ConsistencyAnalyserMessages.DisabledStepAmbientReference(ruleId, ambientRef, requiredStepId),
                            ruleId,
                            new Dictionary<string, object?>
                            {
                                ["check"] = "disabled_step_ambient_reference",
                                ["ambientReference"] = ambientRef,
                                ["requiredStepId"] = requiredStepId
                            });
                    }
                }

                // Flag quality rules reading ambient.files.*.extractedMetadata.* (including CEL lambda vars like f.extractedMetadata.*)
                // while file-metadata-inspection is disabled.
                var ruleText = rule.EffectiveAssertion?.ToJsonString() ?? string.Empty;
                if (string.Equals(requiredStepId, WorkflowStepIds.SubmissionFilesEnrichment, StringComparison.OrdinalIgnoreCase) &&
                    (ambientRef.Contains("extractedMetadata", StringComparison.OrdinalIgnoreCase) ||
                     ruleText.Contains("extractedMetadata", StringComparison.OrdinalIgnoreCase)) &&
                    reportedStepsForRule.Add(WorkflowStepIds.FileMetadataInspection))
                {
                    var isMetadataInspectionEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                        WorkflowStepIds.FileMetadataInspection,
                        defaultEnabled: false,
                        validationPolicy,
                        validationOptions,
                        groupProfile,
                        filePolicy: filePolicy);

                    if (!isMetadataInspectionEnabled)
                    {
                        addFinding(
                            RuleSeverity.Warning,
                            ToJsonPointer(normalizedTargetPath),
                            ConsistencyAnalyserMessages.DisabledStepAmbientReference(
                                ruleId,
                                ambientRef,
                                WorkflowStepIds.FileMetadataInspection),
                            ruleId,
                            new Dictionary<string, object?>
                            {
                                ["check"] = "disabled_step_ambient_reference",
                                ["ambientReference"] = ambientRef,
                                ["requiredStepId"] = WorkflowStepIds.FileMetadataInspection
                            });
                    }
                }
            }
        }
    }

    private static void CollectJsonLogicAmbientVars(JsonNode? node, List<string> sink)
    {
        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("var", out var varNode))
            {
                var varPath = ExtractJsonLogicVarPath(varNode);
                if (!string.IsNullOrWhiteSpace(varPath) &&
                    ResolveRequiredStepForAmbientReference(varPath) is not null)
                {
                    sink.Add(varPath);
                }

                return;
            }

            foreach (var (_, value) in obj)
            {
                CollectJsonLogicAmbientVars(value, sink);
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                CollectJsonLogicAmbientVars(item, sink);
            }
        }
    }

    private static string? ResolveRequiredStepForAmbientReference(string ambientRef)
    {
        var trimmed = ambientRef.Trim();
        if (trimmed.Equals("ambient.cde", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ambient.cde.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("cde", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("cde.", StringComparison.OrdinalIgnoreCase))
        {
            return WorkflowStepIds.CdeViewEnrichment;
        }

        if (trimmed.Equals("ambient.reference", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ambient.reference.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ambient.ref", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ambient.ref.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("reference", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("reference.", StringComparison.OrdinalIgnoreCase))
        {
            return WorkflowStepIds.ReferenceDataEnrichment;
        }

        if (trimmed.Equals("ambient.cross_submission", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ambient.cross_submission.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("cross_submission", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("cross_submission.", StringComparison.OrdinalIgnoreCase))
        {
            return WorkflowStepIds.CrossSubmissionEnrichment;
        }

        if (trimmed.Equals("ambient.files", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ambient.files.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("files", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("files.", StringComparison.OrdinalIgnoreCase))
        {
            return WorkflowStepIds.SubmissionFilesEnrichment;
        }

        if (trimmed.Equals("valid_site_ids", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("valid_site_ids.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("valid_block_ids", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("valid_block_ids.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("valid_evidence_ids", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("valid_evidence_ids.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ambient.valid_site_ids", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ambient.valid_block_ids", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ambient.valid_evidence_ids", StringComparison.OrdinalIgnoreCase))
        {
            return WorkflowStepIds.PayloadEntityEnrichment;
        }

        return null;
    }

    private static string NormaliseRulePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Trim() is "/" or "$")
        {
            return string.Empty;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }
        else if (trimmed.StartsWith('/'))
        {
            trimmed = trimmed.TrimStart('/').Replace('/', '.');
        }

        return trimmed;
    }

    private static bool IsRootPath(string normalized)
    {
        return string.IsNullOrWhiteSpace(normalized);
    }

    private static string[] SplitSegments(string normalizedPath)
    {
        return string.IsNullOrWhiteSpace(normalizedPath)
            ? []
            : normalizedPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string StripBracketIndex(string seg)
    {
        var idx = seg.IndexOf('[', StringComparison.Ordinal);
        return idx >= 0 ? seg[..idx] : seg;
    }

    private static string ToJsonPointer(string? path)
    {
        var norm = NormaliseRulePath(path);
        return string.IsNullOrEmpty(norm) ? "/" : "/" + norm.Replace('.', '/');
    }

    private static bool IsNumericIndex(string s)
    {
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
    }

    private static bool IsSpecialReference(string pathOrSegment)
    {
        var trimmed = pathOrSegment.Trim();
        if (SpecialAmbientPaths.Contains(trimmed))
        {
            return true;
        }

        var first = trimmed.Split('.')[0];
        return SpecialAmbientRoots.Contains(first) || first.StartsWith("__STR_", StringComparison.Ordinal);
    }

    private static bool TryGetNumericLiteral(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue val)
        {
            return false;
        }

        if (val.TryGetValue<double>(out var d))
        {
            value = d;
            return true;
        }

        if (val.TryGetValue<decimal>(out var dec))
        {
            value = (double)dec;
            return true;
        }

        if (val.TryGetValue<long>(out var l))
        {
            value = l;
            return true;
        }

        return false;
    }

    private enum AstLookupStatus
    {
        Found,
        CaseMismatch,
        Missing,
        OpenObject
    }

    private sealed record EvaluationScope(
        string ContextPath,
        string? MergedChildPath,
        string AncestorBasePath);

    private sealed record SchemaAstNode(
        string CanonicalPath,
        Dictionary<string, SchemaAstNode> Properties,
        bool HasExplicitProperties,
        bool IsObjectType,
        SchemaAstNode? Items,
        bool IsRequiredInParent,
        List<string>? EnumValues,
        double? Minimum,
        double? Maximum);

    private sealed record AstLookupResult(
        AstLookupStatus Status,
        SchemaAstNode? Node,
        string? CanonicalPath,
        string? SuggestedPath);

    private enum BoundDirection
    {
        Upper,
        Lower
    }

    private sealed record NumericBoundRecord(
        string RuleId,
        RuleSeverity Severity,
        string CanonicalFieldKey,
        string FieldName,
        string PropertyPath,
        BoundDirection Direction,
        bool IsInclusive,
        double Threshold);
}
