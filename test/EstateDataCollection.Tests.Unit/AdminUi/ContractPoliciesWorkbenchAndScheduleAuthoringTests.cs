using System.Net;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.AzureFunctions.Admin.Helpers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Builders;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace EstateDataCollection.Tests.Unit.AdminUi;

public sealed class ContractPoliciesWorkbenchAndScheduleAuthoringTests
{
    private static RazorComponentRenderer CreateRenderer()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new RazorComponentRenderer(services, NullLoggerFactory.Instance);
    }

    private static AdminPageMeta CreateMeta(string title = "Test Page", string activeNav = "workbench") =>
        new(Title: title, ActiveNav: activeNav, SignedInUser: "jane.doe@education.gov.uk", AppVersion: "2026.12.1");

    private static FormCollection BuildForm(Dictionary<string, StringValues> values) => new(values);

    private static FormCollection BuildSimpleForm(Dictionary<string, string> values) =>
        new(values.ToDictionary(kv => kv.Key, kv => new StringValues(kv.Value)));

    [Fact]
    public void ParseValidationPolicyPatch_Should_Return_Null_When_All_Policy_Modes_Are_Default_Or_Omitted()
    {
        var errors = new List<ValidationError>();

        var omitted = WorkbenchFormParser.ParseValidationPolicyPatch(BuildSimpleForm([]), errors);
        var explicitDefaults = WorkbenchFormParser.ParseValidationPolicyPatch(
            BuildSimpleForm(new Dictionary<string, string>
            {
                ["validationPolicyMode"] = "default",
                ["validationPolicyNumericToleranceOverride"] = "not-a-decimal",
                ["draftMergePolicyMode"] = "default",
                ["draftMergeKeyedArrayRulesJson"] = "{not-json",
                ["workflowStepsPolicyMode"] = "default",
                ["workflowStepsAdditionalJson"] = "{not-json",
                ["serverEnvelopePolicyMode"] = "default",
                ["serverEnvelopeFieldBindingsJson"] = "{not-json",
                ["dialectOptionsPolicyMode"] = "default",
                ["dialectOptionsJson"] = "{not-json"
            }),
            errors);

        omitted.Should().BeNull();
        explicitDefaults.Should().BeNull();
        errors.Should().BeEmpty();
    }

    [Fact]
    public void ParseValidationPolicyPatch_Should_Parse_All_Five_ValidationPolicy_Domains_Cleanly()
    {
        var errors = new List<ValidationError>();
        var form = BuildForm(new Dictionary<string, StringValues>
        {
            ["validationPolicyMode"] = "custom",
            ["validationPolicyFailOnMinimumSeverity"] = "Warning",
            ["validationPolicyCrossSubmissionDraftPolicy"] = "BlockFinaliseOnDraftReferences",
            ["validationPolicyNumericToleranceOverride"] = "0.005",

            ["draftMergePolicyMode"] = "keyed",
            ["draftMergeKeyedArrayRulesJson"] = """
                [
                  { "arrayPath": "/entities", "keyFields": ["entityId"] },
                  { "arrayPath": "/answerSets", "keyFields": ["entityId", "sectionId"], "fallbackKeyFields": ["answerSetId"] }
                ]
                """,

            ["workflowStepsPolicyMode"] = "custom",
            [$"workflowStepState_{WorkflowStepIds.CrossSubmissionEnrichment}"] = "enabled",
            [$"workflowStepOperations_{WorkflowStepIds.CrossSubmissionEnrichment}"] = "SubmissionDraft, SubmissionFinalise",
            [$"workflowStepState_{WorkflowStepIds.FileMetadataInspection}"] = "disabled",
            ["workflowStepsCdeViewsJson"] = """
                [
                  {
                    "alias": "estate_sites",
                    "viewAddress": "cde.gold.estate_sites",
                    "filters": { "urn": "$identifier.value" },
                    "onUnavailable": "Warn",
                    "cacheSeconds": 120
                  }
                ]
                """,
            ["workflowStepsAdditionalJson"] = """
                {
                  "identifier-access-check": {
                    "enabled": true,
                    "settings": { "viewAddress": "so-allocations" }
                  }
                }
                """,

            ["serverEnvelopePolicyMode"] = "custom",
            ["serverEnvelopeOnlyStampDeclared"] = new StringValues(["false"]),
            ["serverEnvelopeForbiddenClientPaths"] = "/validationResults, /internalMeta",
            ["serverEnvelopeStatusTargetPointer"] = "/status",
            ["serverEnvelopeStatusDraftValue"] = "DRAFT",
            ["serverEnvelopeStatusFinaliseValue"] = "VALIDATED",
            ["serverEnvelopeStatusForbiddenClientValues"] = "VALIDATED, ACCEPTED, REJECTED",
            ["serverEnvelopeFieldBindingsJson"] = """
                [
                  {
                    "targetPointer": "/submissionId",
                    "sourceToken": "session.submissionId",
                    "conflictMode": "RejectMismatch",
                    "caseInsensitiveComparison": true
                  },
                  {
                    "targetPointer": "/submittedAt",
                    "sourceToken": "clock.utcNow",
                    "conflictMode": "Overwrite",
                    "finaliseOnly": true
                  }
                ]
                """,

            ["dialectOptionsPolicyMode"] = "custom",
            ["dialectOptionsJson"] = """{"allowEmptyCatalogueTagWarnings": true, "maxDepth": 4}"""
        });

        var patch = WorkbenchFormParser.ParseValidationPolicyPatch(form, errors);

        errors.Should().BeEmpty();
        patch.Should().NotBeNull();
        patch!.HasCoreOverride.Should().BeTrue();
        patch.HasDraftMergeOverride.Should().BeTrue();
        patch.HasWorkflowStepsOverride.Should().BeTrue();
        patch.HasServerEnvelopeOverride.Should().BeTrue();
        patch.HasDialectOptionsOverride.Should().BeTrue();

        var effective = patch.ApplyTo(null)!;
        effective.FailOnMinimumSeverity.Should().Be(RuleSeverity.Warning);
        effective.CrossSubmissionDraftPolicy.Should().Be(CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences);
        effective.NumericToleranceOverride.Should().Be(0.005m);

        effective.DraftMergeStrategy.Should().Be(DraftMergeStrategy.KeyedArray);
        effective.KeyedArrayMergeRules.Should().HaveCount(2);
        effective.KeyedArrayMergeRules![1].FallbackKeyFields.Should().BeEquivalentTo(["answerSetId"]);

        effective.Steps.Should().ContainKey(WorkflowStepIds.CrossSubmissionEnrichment);
        effective.Steps[WorkflowStepIds.CrossSubmissionEnrichment].Enabled.Should().BeTrue();
        effective.Steps[WorkflowStepIds.CrossSubmissionEnrichment].Operations.Should().BeEquivalentTo(["SubmissionDraft", "SubmissionFinalise"]);
        effective.Steps[WorkflowStepIds.FileMetadataInspection].Enabled.Should().BeFalse();
        effective.Steps[WorkflowStepIds.CdeViewEnrichment].Enabled.Should().BeTrue();
        effective.Steps[WorkflowStepIds.CdeViewEnrichment].Settings.Should().ContainKey("views");
        effective.Steps[WorkflowStepIds.IdentifierAccessCheck].Enabled.Should().BeTrue();
        effective.Steps[WorkflowStepIds.IdentifierAccessCheck].Settings!["viewAddress"]!.GetValue<string>().Should().Be("so-allocations");

        effective.ServerEnvelope.Should().NotBeNull();
        effective.ServerEnvelope!.OnlyStampSchemaDeclaredProperties.Should().BeFalse();
        effective.ServerEnvelope.ForbiddenClientPaths.Should().BeEquivalentTo(["/validationResults", "/internalMeta"]);
        effective.ServerEnvelope.StatusBinding.Should().NotBeNull();
        effective.ServerEnvelope.StatusBinding!.TargetPointer.Should().Be("/status");
        effective.ServerEnvelope.StatusBinding.DraftValue.Should().Be("DRAFT");
        effective.ServerEnvelope.StatusBinding.FinaliseValue.Should().Be("VALIDATED");
        effective.ServerEnvelope.StatusBinding.ForbiddenClientValues.Should().BeEquivalentTo(["VALIDATED", "ACCEPTED", "REJECTED"]);
        effective.ServerEnvelope.FieldBindings.Should().HaveCount(2);
        effective.ServerEnvelope.FieldBindings[0].ConflictMode.Should().Be(ServerFieldConflictMode.RejectMismatch);
        effective.ServerEnvelope.FieldBindings[0].CaseInsensitiveComparison.Should().BeTrue();
        effective.ServerEnvelope.FieldBindings[1].FinaliseOnly.Should().BeTrue();

        effective.DialectOptions.Should().NotBeNull();
        effective.TryGetDialectOptionBool("allowEmptyCatalogueTagWarnings", out var allowWarn).Should().BeTrue();
        allowWarn.Should().BeTrue();
        effective.DialectOptions!["maxDepth"]!.GetValue<int>().Should().Be(4);
    }

    [Fact]
    public void ParseFilePolicy_Should_Parse_And_Validate_ManifestBinding()
    {
        var errors = new List<ValidationError>();
        var form = BuildForm(new Dictionary<string, StringValues>
        {
            ["filePolicyMode"] = "enabled",
            ["filePolicyManifestArrayPointer"] = "/evidence",
            ["filePolicyManifestFileIdProperty"] = "evidenceId",
            ["filePolicyManifestSha256Property"] = "checksumSha256",
            ["filePolicyManifestCategoryProperty"] = "evidenceTag",
            ["filePolicyManifestRequireReadyOnFinalise"] = new StringValues(["false"])
        });

        var policy = WorkbenchFormParser.ParseFilePolicy(form, errors);

        errors.Should().BeEmpty();
        policy.Should().NotBeNull();
        policy!.ManifestBinding.Should().NotBeNull();
        policy.ManifestBinding!.ArrayPointer.Should().Be("/evidence");
        policy.ManifestBinding.FileIdProperty.Should().Be("evidenceId");
        policy.ManifestBinding.Sha256Property.Should().Be("checksumSha256");
        policy.ManifestBinding.CategoryProperty.Should().Be("evidenceTag");
        policy.ManifestBinding.RequireReadyOnFinalise.Should().BeFalse();

        // Invalid manifest binding (missing fileIdProperty) reports validation error
        var invalidErrors = new List<ValidationError>();
        var invalidForm = BuildSimpleForm(new Dictionary<string, string>
        {
            ["filePolicyMode"] = "enabled",
            ["filePolicyManifestArrayPointer"] = "/evidence"
        });

        _ = WorkbenchFormParser.ParseFilePolicy(invalidForm, invalidErrors);
        invalidErrors.Should().Contain(e => e.PropertyPath == "filePolicy.manifestBinding.fileIdProperty");
    }

    [Fact]
    public void ParseValidationPolicyPatch_Should_Support_Disabled_ServerEnvelope_And_Explicit_Rfc7396_And_Empty_DialectOptions()
    {
        var errors = new List<ValidationError>();
        var form = BuildSimpleForm(new Dictionary<string, string>
        {
            ["draftMergePolicyMode"] = "rfc7396",
            ["serverEnvelopePolicyMode"] = "disabled",
            ["dialectOptionsPolicyMode"] = "custom",
            ["dialectOptionsJson"] = "{}"
        });

        var patch = WorkbenchFormParser.ParseValidationPolicyPatch(form, errors);

        errors.Should().BeEmpty();
        patch.Should().NotBeNull();
        patch!.HasDraftMergeOverride.Should().BeTrue();
        patch.DraftMergeStrategy.Should().Be(DraftMergeStrategy.Rfc7396);
        patch.KeyedArrayMergeRules.Should().BeNull();

        patch.HasServerEnvelopeOverride.Should().BeTrue();
        patch.ServerEnvelope.Should().NotBeNull();
        patch.ServerEnvelope!.FieldBindings.Should().BeEmpty();
        patch.ServerEnvelope.StatusBinding.Should().BeNull();
        patch.ServerEnvelope.ForbiddenClientPaths.Should().BeEmpty();

        patch.HasDialectOptionsOverride.Should().BeTrue();
        patch.DialectOptions.Should().BeNull();

        // Round-trip disabled ServerEnvelope through FromDomain -> ViewModel
        var formValues = ServerEnvelopePolicyFormValues.FromDomain(patch.ApplyTo(null));
        formValues.Mode.Should().Be("disabled");
        var vm = ServerEnvelopePolicyFieldsetViewModel.Create(formValues);
        vm.IsDisabled.Should().BeTrue();
        vm.SummaryText.Should().Be("Disabled");
    }

    [Fact]
    public void ParseValidationPolicyPatch_Should_Report_Clear_Validation_Errors_For_Invalid_Inputs()
    {
        var errors = new List<ValidationError>();
        var form = BuildSimpleForm(new Dictionary<string, string>
        {
            ["validationPolicyMode"] = "custom",
            ["validationPolicyFailOnMinimumSeverity"] = "SuperCritical",
            ["validationPolicyCrossSubmissionDraftPolicy"] = "IgnoreDrafts",
            ["validationPolicyNumericToleranceOverride"] = "-0.5",

            ["draftMergePolicyMode"] = "keyed",
            ["draftMergeKeyedArrayRulesJson"] = """{"not":"an-array"}""",

            ["workflowStepsPolicyMode"] = "custom",
            [$"workflowStepState_{WorkflowStepIds.CrossSubmissionEnrichment}"] = "enabled",
            [$"workflowStepOperations_{WorkflowStepIds.CrossSubmissionEnrichment}"] = "UnknownOp",
            ["workflowStepsCdeViewsJson"] = """[{"alias":"","viewAddress":""}]""",
            ["workflowStepsAdditionalJson"] = """["not-an-object"]""",

            ["serverEnvelopePolicyMode"] = "custom",
            ["serverEnvelopeStatusTargetPointer"] = "/status",
            ["serverEnvelopeFieldBindingsJson"] = """{"not":"an-array"}""",

            ["dialectOptionsPolicyMode"] = "custom",
            ["dialectOptionsJson"] = """["not-an-object"]"""
        });

        _ = WorkbenchFormParser.ParseValidationPolicyPatch(form, errors);

        errors.Select(e => e.PropertyPath).Should().Contain("validationPolicyFailOnMinimumSeverity");
        errors.Select(e => e.PropertyPath).Should().Contain("validationPolicyCrossSubmissionDraftPolicy");
        errors.Select(e => e.PropertyPath).Should().Contain("validationPolicyNumericToleranceOverride");
        errors.Select(e => e.PropertyPath).Should().Contain("draftMergeKeyedArrayRulesJson");
        errors.Select(e => e.PropertyPath).Should().Contain($"workflowStepOperations_{WorkflowStepIds.CrossSubmissionEnrichment}");
        errors.Select(e => e.PropertyPath).Should().Contain("workflowStepsCdeViewsJson");
        errors.Select(e => e.PropertyPath).Should().Contain("workflowStepsAdditionalJson");
        errors.Select(e => e.PropertyPath).Should().Contain("serverEnvelopeStatusTargetPointer");
        errors.Select(e => e.PropertyPath).Should().Contain("serverEnvelopeFieldBindingsJson");
        errors.Select(e => e.PropertyPath).Should().Contain("dialectOptionsJson");
    }

    [Fact]
    public void ContractPolicies_FromDomain_Should_RoundTrip_Losslessly_Through_Form_And_Parser()
    {
        var originalValidation = new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = RuleSeverity.Warning,
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences,
            NumericToleranceOverride = 0.01m,
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
            KeyedArrayMergeRules =
            [
                new KeyedArrayMergeRule("/entities", ["entityId"]),
                new KeyedArrayMergeRule("/answerSets", ["entityId", "sectionId"], FallbackKeyFields: ["answerSetId"])
            ],
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.PayloadEntityEnrichment] = new(true, ["SubmissionDraft", "SubmissionFinalise"]),
                [WorkflowStepIds.CdeViewEnrichment] = new(
                    enabled: true,
                    operations: null,
                    settings: new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["views"] = JsonNode.Parse("""[{"alias":"sites","viewAddress":"cde.gold.sites","onUnavailable":"Warn"}]""")
                    }),
                [WorkflowStepIds.IdentifierAccessCheck] = new(
                    enabled: true,
                    operations: null,
                    settings: new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["viewAddress"] = JsonValue.Create("so-allocations")
                    })
            },
            ServerEnvelope = new ServerEnvelopePolicy
            {
                OnlyStampSchemaDeclaredProperties = false,
                ForbiddenClientPaths = ["/validationResults"],
                StatusBinding = new ServerStatusBinding("/status", "DRAFT", "VALIDATED", ["VALIDATED"]),
                FieldBindings =
                [
                    new ServerFieldBinding("/submissionId", ServerBindingTokens.SessionSubmissionId, ServerFieldConflictMode.RejectMismatch, CaseInsensitiveComparison: true)
                ]
            },
            DialectOptions = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            {
                ["allowEmptyCatalogueTagWarnings"] = JsonValue.Create(true)
            }
        }.Normalise();

        var originalFile = new SchemaFilePolicy
        {
            Enabled = true,
            AllowedExtensions = [".pdf", ".jpg"],
            MaxFileSizeMb = 10,
            ManifestBinding = new FileManifestBinding
            {
                ArrayPointer = "/evidence",
                FileIdProperty = "evidenceId",
                Sha256Property = "checksumSha256",
                CategoryProperty = "evidenceTag",
                RequireReadyOnFinalise = false
            }
        }.Normalise();

        var formValues = ContractPoliciesFormValues.FromDomain(originalValidation, originalFile);

        // Simulate browser POST from rendered form values
        var posted = new Dictionary<string, StringValues>
        {
            ["validationPolicyMode"] = formValues.ValidationPolicy!.Mode,
            ["validationPolicyFailOnMinimumSeverity"] = formValues.ValidationPolicy.FailOnMinimumSeverity,
            ["validationPolicyCrossSubmissionDraftPolicy"] = formValues.ValidationPolicy.CrossSubmissionDraftPolicy,
            ["validationPolicyNumericToleranceOverride"] = formValues.ValidationPolicy.NumericToleranceOverride,

            ["draftMergePolicyMode"] = formValues.DraftMergePolicy!.Mode,
            ["draftMergeKeyedArrayRulesJson"] = formValues.DraftMergePolicy.KeyedArrayMergeRulesJson,

            ["workflowStepsPolicyMode"] = formValues.WorkflowStepsPolicy!.Mode,
            ["workflowStepsCdeViewsJson"] = formValues.WorkflowStepsPolicy.CdeViewsJson,
            ["workflowStepsAdditionalJson"] = formValues.WorkflowStepsPolicy.AdditionalStepsJson,

            ["serverEnvelopePolicyMode"] = formValues.ServerEnvelopePolicy!.Mode,
            ["serverEnvelopeOnlyStampDeclared"] = formValues.ServerEnvelopePolicy.OnlyStampSchemaDeclaredProperties
                ? new StringValues(["true", "false"])
                : new StringValues(["false"]),
            ["serverEnvelopeForbiddenClientPaths"] = formValues.ServerEnvelopePolicy.ForbiddenClientPaths,
            ["serverEnvelopeStatusTargetPointer"] = formValues.ServerEnvelopePolicy.StatusTargetPointer,
            ["serverEnvelopeStatusDraftValue"] = formValues.ServerEnvelopePolicy.StatusDraftValue,
            ["serverEnvelopeStatusFinaliseValue"] = formValues.ServerEnvelopePolicy.StatusFinaliseValue,
            ["serverEnvelopeStatusForbiddenClientValues"] = formValues.ServerEnvelopePolicy.StatusForbiddenClientValues,
            ["serverEnvelopeFieldBindingsJson"] = formValues.ServerEnvelopePolicy.FieldBindingsJson,

            ["dialectOptionsPolicyMode"] = formValues.DialectOptionsPolicy!.Mode,
            ["dialectOptionsJson"] = formValues.DialectOptionsPolicy.DialectOptionsJson,

            ["filePolicyMode"] = formValues.FilePolicy!.Mode,
            ["filePolicyAllowedExtensions"] = formValues.FilePolicy.AllowedExtensions,
            ["filePolicyMaxFileSizeMb"] = formValues.FilePolicy.MaxFileSizeMb,
            ["filePolicyManifestArrayPointer"] = formValues.FilePolicy.ManifestArrayPointer,
            ["filePolicyManifestFileIdProperty"] = formValues.FilePolicy.ManifestFileIdProperty,
            ["filePolicyManifestSha256Property"] = formValues.FilePolicy.ManifestSha256Property,
            ["filePolicyManifestCategoryProperty"] = formValues.FilePolicy.ManifestCategoryProperty,
            ["filePolicyManifestRequireReadyOnFinalise"] = formValues.FilePolicy.ManifestRequireReadyOnFinalise
                ? new StringValues(["true", "false"])
                : new StringValues(["false"])
        };

        foreach (var (stepId, stepForm) in formValues.WorkflowStepsPolicy.KnownSteps ?? new Dictionary<string, WorkflowStepOverrideFormValue>())
        {
            posted[$"workflowStepState_{stepId}"] = stepForm.State;
            posted[$"workflowStepOperations_{stepId}"] = stepForm.Operations;
        }

        var errors = new List<ValidationError>();
        var roundTrippedPatch = WorkbenchFormParser.ParseValidationPolicyPatch(BuildForm(posted), errors);
        var roundTrippedFile = WorkbenchFormParser.ParseFilePolicy(BuildForm(posted), errors);

        errors.Should().BeEmpty();
        roundTrippedPatch.Should().NotBeNull();
        var roundTrippedValidation = roundTrippedPatch!.ApplyTo(null)!;

        roundTrippedValidation.FailOnMinimumSeverity.Should().Be(originalValidation.FailOnMinimumSeverity);
        roundTrippedValidation.CrossSubmissionDraftPolicy.Should().Be(originalValidation.CrossSubmissionDraftPolicy);
        roundTrippedValidation.NumericToleranceOverride.Should().Be(originalValidation.NumericToleranceOverride);
        roundTrippedValidation.DraftMergeStrategy.Should().Be(originalValidation.DraftMergeStrategy);
        roundTrippedValidation.KeyedArrayMergeRules.Should().HaveCount(2);
        roundTrippedValidation.Steps.Keys.Should().BeEquivalentTo(originalValidation.Steps.Keys);
        roundTrippedValidation.Steps[WorkflowStepIds.CdeViewEnrichment].Settings.Should().ContainKey("views");
        roundTrippedValidation.Steps[WorkflowStepIds.IdentifierAccessCheck].Settings!["viewAddress"]!.GetValue<string>().Should().Be("so-allocations");
        roundTrippedValidation.ServerEnvelope!.OnlyStampSchemaDeclaredProperties.Should().BeFalse();
        roundTrippedValidation.ServerEnvelope.StatusBinding!.TargetPointer.Should().Be("/status");
        roundTrippedValidation.ServerEnvelope.FieldBindings.Should().ContainSingle();
        roundTrippedValidation.TryGetDialectOptionBool("allowEmptyCatalogueTagWarnings", out var flag).Should().BeTrue();
        flag.Should().BeTrue();

        roundTrippedFile.Should().NotBeNull();
        roundTrippedFile!.ManifestBinding.Should().NotBeNull();
        roundTrippedFile.ManifestBinding!.ArrayPointer.Should().Be("/evidence");
        roundTrippedFile.ManifestBinding.FileIdProperty.Should().Be("evidenceId");
        roundTrippedFile.ManifestBinding.RequireReadyOnFinalise.Should().BeFalse();
    }

    [Fact]
    public async Task WorkbenchPage_ScheduleSchemaPage_And_SchemaDetailPage_Should_Render_All_Contract_Policies()
    {
        var renderer = CreateRenderer();
        var validationPolicy = new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = RuleSeverity.Warning,
            CrossSubmissionDraftPolicy = CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences,
            NumericToleranceOverride = 0.005m,
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray,
            KeyedArrayMergeRules = [new KeyedArrayMergeRule("/entities", ["entityId"])],
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.CrossSubmissionEnrichment] = new(true)
            },
            ServerEnvelope = new ServerEnvelopePolicy
            {
                ForbiddenClientPaths = ["/validationResults"],
                StatusBinding = new ServerStatusBinding("/status", "DRAFT", "VALIDATED"),
                FieldBindings = [new ServerFieldBinding("/submissionId", ServerBindingTokens.SessionSubmissionId, ServerFieldConflictMode.RejectMismatch)]
            },
            DialectOptions = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
            {
                ["allowEmptyCatalogueTagWarnings"] = JsonValue.Create(true)
            }
        }.Normalise();

        var filePolicy = new SchemaFilePolicy
        {
            Enabled = true,
            AllowedExtensions = [".pdf"],
            MaxFileSizeMb = 10,
            UnsafeFileFinalisationPolicy = RejectedFileFinalisationPolicy.BlockUntilDismissed,
            ManifestBinding = new FileManifestBinding
            {
                ArrayPointer = "/evidence",
                FileIdProperty = "evidenceId"
            }
        }.Normalise();

        var policiesForm = ContractPoliciesFormValues.FromDomain(validationPolicy, filePolicy);

        var workbenchHtml = await renderer.RenderComponentAsync<WorkbenchPage>(new Dictionary<string, object?>
        {
            ["Model"] = new WorkbenchViewModel(CreateMeta("Contract Workbench", "workbench"), ContractPoliciesForm: policiesForm)
        });
        var scheduleHtml = await renderer.RenderComponentAsync<ScheduleSchemaPage>(new Dictionary<string, object?>
        {
            ["Model"] = new ScheduleSchemaViewModel(
                Page: CreateMeta("Schedule", "schemas"),
                SchemaName: "estate-return",
                Version: 2,
                Detail: null,
                ContractPoliciesForm: policiesForm)
        });

        foreach (var rawHtml in new[] { workbenchHtml, scheduleHtml })
        {
            var decoded = WebUtility.HtmlDecode(rawHtml);
            decoded.Should().Contain("Contract & ODCS Policy Overrides");
            decoded.Should().Contain("6 policy overrides active");
            decoded.Should().Contain("Validation & Severity Policy");
            decoded.Should().Contain("Workflow Steps & Enrichment Policy");
            decoded.Should().Contain("Draft Payload Merge Policy");
            decoded.Should().Contain("Server Envelope & Anti-Spoofing Policy");
            decoded.Should().Contain("Binary File Attachment Policy");
            decoded.Should().Contain("Contract Dialect Options Policy");
            decoded.Should().Contain("id=\"validationPolicyMode-custom\"");
            decoded.Should().Contain("id=\"draftMergePolicyMode-keyed\"");
            decoded.Should().Contain("id=\"workflowStepsPolicyMode-custom\"");
            decoded.Should().Contain("id=\"serverEnvelopePolicyMode-custom\"");
            decoded.Should().Contain("id=\"dialectOptionsPolicyMode-custom\"");
            decoded.Should().Contain("id=\"filePolicyManifestArrayPointer\"");
            decoded.Should().Contain("/evidence");
            decoded.Should().Contain("allowEmptyCatalogueTagWarnings");
            decoded.Should().NotContain("Platform default");
        }

        // SchemaDetailPage renders summaries for all 6 policy domains
        var detail = new SchemaVersionDetailBuilder()
            .WithSchema("estate-return", 2)
            .Build() with
        {
            ValidationPolicy = validationPolicy,
            FilePolicy = filePolicy
        };

        var detailHtml = WebUtility.HtmlDecode(await renderer.RenderComponentAsync<SchemaDetailPage>(new Dictionary<string, object?>
        {
            ["Model"] = new SchemaDetailViewModel(CreateMeta("estate-return v2", "schemas"), detail)
        }));

        detailHtml.Should().Contain("Draft merge policy");
        detailHtml.Should().Contain("KeyedArray");
        detailHtml.Should().Contain("/entities [entityId]");
        detailHtml.Should().Contain("Workflow steps policy");
        detailHtml.Should().Contain("cross-submission-enrichment: Enabled");
        detailHtml.Should().Contain("Server envelope policy");
        detailHtml.Should().Contain("/validationResults");
        detailHtml.Should().Contain("Dialect options policy");
        detailHtml.Should().Contain("allowEmptyCatalogueTagWarnings=true");
        detailHtml.Should().Contain("Manifest binding:");
        detailHtml.Should().Contain("/evidence (evidenceId)");
    }

    [Fact]
    public void ContractPoliciesAccordionViewModel_Should_AutoExpand_Sections_With_Validation_Errors()
    {
        var error = Error.Validation(
            "Workbench.InvalidForm",
            "Invalid",
            [
                new ValidationError("serverEnvelopeFieldBindingsJson", "Invalid JSON"),
                new ValidationError("dialectOptionsJson", "Must be JSON object")
            ]);

        var vm = ContractPoliciesAccordionViewModel.Create(
            "test-accordion",
            policies: null,
            fallbackFilePolicy: null,
            pageError: error);

        vm.ServerEnvelopeSectionCssClass.Should().Contain("govuk-accordion__section--expanded");
        vm.DialectOptionsSectionCssClass.Should().Contain("govuk-accordion__section--expanded");
        vm.ValidationSectionCssClass.Should().NotContain("--expanded");
        vm.DraftMergeSectionCssClass.Should().NotContain("--expanded");
        vm.WorkflowStepsSectionCssClass.Should().NotContain("--expanded");
        vm.FilePolicySectionCssClass.Should().NotContain("--expanded");
    }

    [Fact]
    public void New_Policy_Razor_Components_Should_Comply_With_Adr0018_Zero_Logic_Rules()
    {
        var repoRoot = LocateRepositoryRoot();
        var componentsDir = Path.Combine(repoRoot, "src/EstateDataCollection.Admin.UI/Components");
        var files = new[]
        {
            "ContractPoliciesAccordion.razor",
            "ValidationPolicyFieldset.razor",
            "WorkflowStepsPolicyFieldset.razor",
            "DraftMergePolicyFieldset.razor",
            "ServerEnvelopePolicyFieldset.razor",
            "DialectOptionsPolicyFieldset.razor",
            "FilePolicyFieldset.razor"
        };

        foreach (var file in files)
        {
            var content = File.ReadAllText(Path.Combine(componentsDir, file));
            content.Should().NotContain("@{", $"{file} must not contain inline Razor code blocks (ADR 0018).");
            content.Should().NotContain("Platform default", $"{file} must not contain 'Platform default' wording.");
        }
    }

    [Fact]
    public void Workbench_And_Schedule_EditorTabs_Should_Group_Sections_And_Select_Error_Tab_Automatically()
    {
        var policyError = Error.Validation(
            "Workbench.InvalidForm",
            "Invalid",
            [new ValidationError("serverEnvelopeFieldBindingsJson", "Invalid JSON")]);
        var identifierError = Error.Validation(
            "Workbench.InvalidForm",
            "Invalid",
            [new ValidationError("identifierPointer", "Invalid pointer")]);
        var fixtureError = Error.Validation(
            "Workbench.InvalidForm",
            "Invalid",
            [new ValidationError("validFixtureJson", "Invalid JSON")]);

        var wbDefault = new WorkbenchViewModel(CreateMeta());
        wbDefault.EditorTabs.Tabs.Select(t => t.Id).Should().Equal(
            WorkbenchViewModel.TabIds.Contract,
            WorkbenchViewModel.TabIds.Fixtures,
            WorkbenchViewModel.TabIds.Identifier,
            WorkbenchViewModel.TabIds.Policies);
        wbDefault.ContractTab!.IsSelected.Should().BeTrue();

        var wbPolicyErr = new WorkbenchViewModel(CreateMeta(), PageError: policyError);
        wbPolicyErr.PoliciesTab!.IsSelected.Should().BeTrue();
        wbPolicyErr.EditorTabs.DefaultTabId.Should().Be(WorkbenchViewModel.TabIds.Policies);

        var wbIdErr = new WorkbenchViewModel(CreateMeta(), PageError: identifierError);
        wbIdErr.IdentifierTab!.IsSelected.Should().BeTrue();

        var wbFixtureErr = new WorkbenchViewModel(CreateMeta(), PageError: fixtureError);
        wbFixtureErr.FixturesTab!.IsSelected.Should().BeTrue();

        var schedPolicyErr = new ScheduleSchemaViewModel(
            Page: CreateMeta("Schedule", "schemas"),
            SchemaName: "estate-return",
            Version: 1,
            Detail: null,
            PageError: policyError);
        schedPolicyErr.EditorTabs.Tabs.Select(t => t.Id).Should().Equal(
            ScheduleSchemaViewModel.TabIds.Lifecycle,
            ScheduleSchemaViewModel.TabIds.Identifier,
            ScheduleSchemaViewModel.TabIds.Policies);
        schedPolicyErr.PoliciesTab!.IsSelected.Should().BeTrue();
        schedPolicyErr.EditorTabs.DefaultTabId.Should().Be(ScheduleSchemaViewModel.TabIds.Policies);
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EstateDataCollection.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate EstateDataCollection.slnx.");
    }
}
