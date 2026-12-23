using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Schemas.SubmitSchema;
using EstateDataCollection.Application.UseCases.Schemas.VerifySchema;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class WorkflowHardeningAndGovernanceGapTests
{
    private const string AmbientAnalysisSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn", "siteId", "blockId", "evidenceId", "pupilCount", "status"],
      "properties": {
        "urn": { "type": "string" },
        "siteId": { "type": "string" },
        "blockId": { "type": "string" },
        "evidenceId": { "type": "string" },
        "pupilCount": { "type": "integer", "minimum": 0 },
        "status": { "type": "string", "enum": ["OPEN", "CLOSED"] }
      }
    }
    """;

    #region DraftSchemaBlobPathParser Negative & Companion/Rules Helpers

    [Theory]
    // 1-segment invalid version paths
    [InlineData("v0.odcs.yaml")]
    [InlineData("v-1.odcs.yaml")]
    [InlineData("0.schema.json")]
    [InlineData("-1.schema.json")]
    [InlineData("school-survey-v0.odcs.yaml")]
    [InlineData("school_survey_v-1.schema.json")]
    // 2-segment invalid version paths
    [InlineData("school-survey/v0.odcs.yaml")]
    [InlineData("school-survey/v-1.odcs.yaml")]
    [InlineData("school-survey/0.schema.json")]
    [InlineData("school-survey/-1.schema.json")]
    [InlineData("v0/school-survey.odcs.yaml")]
    [InlineData("v-1/school-survey.odcs.yaml")]
    [InlineData("qa-ingest/school-survey-v0.odcs.yaml")]
    [InlineData("qa-ingest/school_survey_v-1.schema.json")]
    // 3-segment invalid version paths
    [InlineData("submission/v0/school-survey.odcs.yaml")]
    [InlineData("submission/v-1/school-survey.odcs.yaml")]
    [InlineData("submission/0/school-survey.schema.json")]
    [InlineData("submission/-1/school-survey.schema.json")]
    [InlineData("submission/school-survey/v0.odcs.yaml")]
    [InlineData("submission/school-survey/v-1.odcs.yaml")]
    [InlineData("submission/school-survey/0.schema.json")]
    [InlineData("submission/school-survey/-1.schema.json")]
    [InlineData("submission/folder/school-survey-v0.odcs.yaml")]
    [InlineData("submission/folder/school_survey_v-1.schema.json")]
    public void DraftSchemaBlobPathParser_Should_Reject_NonPositive_Version_Segments_Across_All_Path_Shapes(
        string normalizedPath)
    {
        var parsed = DraftSchemaBlobPathParser.TryParseDraftBlobPathConvention(
            normalizedPath,
            out _,
            out var schemaName,
            out var version,
            out var pathSemVer,
            out _);

        parsed.Should().BeFalse($"path '{normalizedPath}' contains a zero or negative integer version");
        schemaName.Should().BeNull();
        version.Should().BeNull();
        pathSemVer.Should().BeNull();
    }

    [Theory]
    [InlineData("school-survey/v1.meta.json", ".error.json", true)]
    [InlineData("school-survey/v1.META.JSON", ".error.json", true)]
    [InlineData("school-survey/v1.error.json", ".error.json", true)]
    [InlineData("school-survey/v1.valid.json", ".error.json", true)]
    [InlineData("school-survey/v1.invalid.json", ".error.json", true)]
    [InlineData("school-survey/v1.custom-err.json", ".custom-err.json", true)]
    [InlineData("school-survey/v1.schema.json", ".error.json", false)]
    [InlineData("school-survey/v1.odcs.yaml", ".error.json", false)]
    [InlineData("school-survey/v1.rules.json", ".error.json", false)]
    public void DraftSchemaBlobPathParser_IsIgnoredCompanionBlob_Should_Classify_Companion_And_Contract_Blobs(
        string normalizedPath,
        string draftErrorBlobSuffix,
        bool expectedIgnored)
    {
        DraftSchemaBlobPathParser.IsIgnoredCompanionBlob(normalizedPath, draftErrorBlobSuffix)
            .Should().Be(expectedIgnored);
    }

    [Theory]
    [InlineData("school-survey/v1.rules.json", "{}", true)]
    [InlineData("school-survey/v1.RULES.JSON", "[]", true)]
    [InlineData("school-survey/v1.json", "  [{\"id\":\"r1\"}]", true)]
    [InlineData("school-survey/v1.schema.json", "{\"type\":\"object\"}", false)]
    [InlineData("school-survey/v1.odcs.yaml", "kind: DataContract", false)]
    public void DraftSchemaBlobPathParser_IsRulesBlob_Should_Distinguish_Rules_From_Schemas(
        string blobPath,
        string content,
        bool expectedIsRules)
    {
        DraftSchemaBlobPathParser.IsRulesBlob(blobPath, content)
            .Should().Be(expectedIsRules);
    }

    #endregion

    #region ContractConsistencyAnalyser Ambient & Shorthand Roots

    [Fact]
    public void ContractConsistencyAnalyser_Should_Detect_PayloadEntity_Ambient_Vars_When_Disabled_And_Pass_When_Enabled()
    {
        // Arrange
        var analyser = TestValidationFactory.CreateContractConsistencyAnalyser();
        var rules = new List<BusinessRule>
        {
            new()
            {
                Id = "r-site-jl",
                Engine = "jsonlogic",
                Path = "/",
                Implementation = JsonNode.Parse("""{ "in": [{ "var": "siteId" }, { "var": "valid_site_ids" }] }""")
            },
            new()
            {
                Id = "r-block-cel",
                Engine = "cel",
                Path = "/",
                Implementation = JsonValue.Create("blockId in valid_block_ids")
            },
            new()
            {
                Id = "r-evidence-jl",
                Engine = "jsonlogic",
                Path = "/",
                Implementation = JsonNode.Parse("""{ "in": [{ "var": "evidenceId" }, { "var": "valid_evidence_ids" }] }""")
            }
        };

        var profile = ContractAnalyserProfile.CreateSubmissionDefault();
        profile.DisabledStepAmbientReferences = AnalyserCheckSeverity.Warning;

        // Act 1: payload-entity-enrichment disabled -> all 3 flagged with disabled_step_ambient_reference, no missing_field
        var disabledReport = analyser.Analyse(
            AmbientAnalysisSchemaJson,
            rules,
            profile,
            validationPolicy: SchemaValidationPolicy.Default,
            validationOptions: new ValidationOptions(),
            groupProfile: ContractGroupProfile.CreateSubmissionDefault());

        disabledReport.Errors.Should().BeEmpty();
        disabledReport.Warnings.Should().HaveCount(3);
        disabledReport.Warnings.Select(w => w.RuleId)
            .Should().BeEquivalentTo(["r-site-jl", "r-block-cel", "r-evidence-jl"]);
        disabledReport.Warnings.Should().AllSatisfy(w =>
        {
            w.Metadata.Should().NotBeNull();
            w.Metadata!["check"].Should().Be("disabled_step_ambient_reference");
            w.Metadata["requiredStepId"].Should().Be(WorkflowStepIds.PayloadEntityEnrichment);
        });

        // Act 2: payload-entity-enrichment enabled -> zero errors and zero warnings
        var enabledPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.PayloadEntityEnrichment] = new(enabled: true)
            }
        };

        var enabledReport = analyser.Analyse(
            AmbientAnalysisSchemaJson,
            rules,
            profile,
            validationPolicy: enabledPolicy,
            validationOptions: new ValidationOptions(),
            groupProfile: ContractGroupProfile.CreateSubmissionDefault());

        enabledReport.Errors.Should().BeEmpty();
        enabledReport.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void ContractConsistencyAnalyser_Should_Detect_Shorthand_Ambient_Roots_When_Disabled_And_Allow_Without_False_MissingField_When_Enabled()
    {
        // Arrange
        var analyser = TestValidationFactory.CreateContractConsistencyAnalyser();
        var rules = new List<BusinessRule>
        {
            new()
            {
                Id = "r-cde-short",
                Engine = "jsonlogic",
                Path = "/",
                Implementation = JsonNode.Parse("""{ "==": [{ "var": "cde.school.open" }, true] }""")
            },
            new()
            {
                Id = "r-ref-short",
                Engine = "cel",
                Path = "/",
                Implementation = JsonValue.Create("reference.codes.exists(c, c == status)")
            },
            new()
            {
                Id = "r-xsub-short",
                Engine = "cel",
                Path = "/",
                Implementation = JsonValue.Create("cross_submission.previousCount <= pupilCount")
            }
        };

        var profile = ContractAnalyserProfile.CreateSubmissionDefault();
        profile.DisabledStepAmbientReferences = AnalyserCheckSeverity.Warning;

        // Act 1: enrichment steps disabled -> 3 disabled_step_ambient_reference warnings and zero missing_field errors
        var disabledReport = analyser.Analyse(
            AmbientAnalysisSchemaJson,
            rules,
            profile,
            validationPolicy: SchemaValidationPolicy.Default,
            validationOptions: new ValidationOptions(),
            groupProfile: ContractGroupProfile.CreateSubmissionDefault());

        disabledReport.Errors.Should().BeEmpty("shorthand roots cde.*, reference.*, cross_submission.* must not trigger false missing_field errors");
        disabledReport.Warnings.Should().HaveCount(3);
        disabledReport.Warnings.Select(w => (w.RuleId, Step: w.Metadata?["requiredStepId"] as string))
            .Should().BeEquivalentTo(
            [
                ("r-cde-short", WorkflowStepIds.CdeViewEnrichment),
                ("r-ref-short", WorkflowStepIds.ReferenceDataEnrichment),
                ("r-xsub-short", WorkflowStepIds.CrossSubmissionEnrichment)
            ]);

        // Act 2: enrichment steps enabled -> zero errors and zero warnings
        var enabledPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.CdeViewEnrichment] = new(enabled: true),
                [WorkflowStepIds.ReferenceDataEnrichment] = new(enabled: true),
                [WorkflowStepIds.CrossSubmissionEnrichment] = new(enabled: true)
            }
        };

        var enabledReport = analyser.Analyse(
            AmbientAnalysisSchemaJson,
            rules,
            profile,
            validationPolicy: enabledPolicy,
            validationOptions: new ValidationOptions(),
            groupProfile: ContractGroupProfile.CreateSubmissionDefault());

        enabledReport.Errors.Should().BeEmpty();
        enabledReport.Warnings.Should().BeEmpty();
    }

    #endregion

    #region SubmitSchemaUseCase SemVer Extraction & Update Policy Enforcement

    [Theory]
    [InlineData("version", "1.4.2")]
    [InlineData("x-version", "2.1.0")]
    public async Task SubmitSchemaUseCase_Should_Extract_Embedded_JsonSchema_SemVer_When_Request_SemanticVersion_Is_Null(
        string versionPropertyName,
        string expectedSemVer)
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var verifier = Substitute.For<ISchemaVerificationService>();
        SchemaMetadata? persistedMetadata = null;

        registry.ExistsAsync("school-return", 1, Arg.Any<CancellationToken>())
            .Returns(Result<bool>.Success(false));
        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([]));
        verifier.VerifyCandidateSchemaAsync(
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<SchemaIdentifierConfig?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<SchemaValidationPolicy?>(),
                Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
                Arg.Any<ContractGroupProfile?>())
            .Returns(Result<SchemaVerificationResult>.Success(new SchemaVerificationResult([], [])));
        registry.SaveSchemaAsync(
                Arg.Do<SchemaMetadata>(m => persistedMetadata = m),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var schemaJson = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "{{versionPropertyName}}": "{{expectedSemVer}}",
          "type": "object",
          "properties": {
            "urn": { "type": "string" }
          }
        }
        """;

        var sut = new SubmitSchemaUseCase(
            registry,
            verifier,
            new OdcsContractParser(),
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.SubmitSchemaUseCase);

        // Act
        var result = (await sut.ExecuteAsync(
            new SubmitSchemaRequest(
                SchemaName: "school-return",
                Version: 1,
                SchemaJson: schemaJson,
                SemanticVersion: null),
            CancellationToken.None)).ShouldSucceed();

        // Assert
        result.State.Key.Should().Be(SchemaLifecycleState.Validated);
        persistedMetadata.Should().NotBeNull();
        persistedMetadata!.SemanticVersion.Should().Be(expectedSemVer);
    }

    [Fact]
    public async Task SubmitSchemaUseCase_Should_Reject_SameOrLower_SemVer_When_Group_UpdatePolicy_Is_Reject()
    {
        // Arrange — submission default policy sets SameOrLower = SchemaIngestionAction.Reject
        var registry = Substitute.For<ISchemaRegistry>();
        var verifier = Substitute.For<ISchemaVerificationService>();

        var existingV1 = new SchemaMetadataBuilder()
            .WithName("school-return")
            .WithVersion(1)
            .WithGroup(ContractGroupNames.Submission)
            .WithSemanticVersion("1.0.0")
            .Build();

        registry.ExistsAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<bool>.Success(false));
        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([existingV1]));

        var sut = new SubmitSchemaUseCase(
            registry,
            verifier,
            new OdcsContractParser(),
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.SubmitSchemaUseCase);

        // Act
        var result = await sut.ExecuteAsync(
            new SubmitSchemaRequest(
                SchemaName: "school-return",
                Version: 2,
                SchemaJson: """{"type":"object","properties":{"urn":{"type":"string"}}}""",
                Group: ContractGroupNames.Submission,
                SemanticVersion: "1.0.0"),
            CancellationToken.None);

        // Assert
        var error = result.ShouldFailWith(ErrorCodes.SchemaVersionRejectedByPolicy.GetName());
        error.Type.Should().Be(ErrorType.Conflict);

        await verifier.DidNotReceive().VerifyCandidateSchemaAsync(
            Arg.Any<string?>(),
            Arg.Any<string?>(),
            Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<SchemaIdentifierConfig?>(),
            Arg.Any<CancellationToken>(),
            Arg.Any<SchemaValidationPolicy?>(),
            Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
            Arg.Any<ContractGroupProfile?>());
        await registry.DidNotReceive().SaveSchemaAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>());
    }

    #endregion

    #region PostVerifySchemaEndpoint Group Binding

    [Fact]
    public async Task PostVerifySchemaEndpoint_Should_Bind_Group_From_Json_Body_Query_On_Raw_Yaml_And_Header_On_Raw_Rules_Array()
    {
        // Arrange
        var capturedRequests = new List<VerifySchemaRequest>();
        var verifyUseCase = Substitute.For<IUseCase<VerifySchemaResult, VerifySchemaRequest>>();
        verifyUseCase.ExecuteAsync(
                Arg.Do<VerifySchemaRequest>(req => capturedRequests.Add(req)),
                Arg.Any<CancellationToken>())
            .Returns(Result<VerifySchemaResult>.Success(new VerifySchemaResult("Verification passed")));

        var endpoint = new PostVerifySchemaEndpoint(verifyUseCase, TestInstrumentation.FunctionEndpoint);

        // 1. JSON body VerifySchemaBodyDto.Group = "qa-ingest"
        var jsonDto = new VerifySchemaBodyDto(
            SchemaJson: """{"type":"object","properties":{"score":{"type":"integer"}}}""",
            Group: TestContractGroups.InternalGoverned);
        var jsonHttpRequest = CreateHttpRequest(
            body: JsonSerializer.Serialize(jsonDto),
            contentType: "application/json");

        // 2. Query string ?group=... on raw YAML
        const string rawYaml = "apiVersion: v3.0.2\nkind: DataContract\nname: internal-feed\nversion: 1.0.0\n";
        var yamlHttpRequest = CreateHttpRequest(
            body: rawYaml,
            contentType: "application/x-yaml",
            queryString: $"?group={TestContractGroups.InternalGoverned}");

        // 3. X-Contract-Group header on raw rules JSON array
        const string rawRulesArray = """[{"id":"r1","engine":"jsonlogic","path":"/","assert":{"==":[1,1]}}]""";
        var rulesHttpRequest = CreateHttpRequest(
            body: rawRulesArray,
            contentType: "application/json",
            headers: new Dictionary<string, string> { ["X-Contract-Group"] = TestContractGroups.InternalGoverned });

        // Act
        var jsonAction = await endpoint.HandleAsync(jsonHttpRequest, CancellationToken.None);
        var yamlAction = await endpoint.HandleAsync(yamlHttpRequest, CancellationToken.None);
        var rulesAction = await endpoint.HandleAsync(rulesHttpRequest, CancellationToken.None);

        // Assert
        jsonAction.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status200OK);
        yamlAction.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status200OK);
        rulesAction.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status200OK);

        capturedRequests.Should().HaveCount(3);

        capturedRequests[0].Group.Should().Be(TestContractGroups.InternalGoverned);
        capturedRequests[0].SchemaJson.Should().Be(jsonDto.SchemaJson);

        capturedRequests[1].Group.Should().Be(TestContractGroups.InternalGoverned);
        capturedRequests[1].OdcsYaml.Should().Be(rawYaml);

        capturedRequests[2].Group.Should().Be(TestContractGroups.InternalGoverned);
        capturedRequests[2].RulesJson.Should().Be(rawRulesArray);
    }

    #endregion

    #region GetWorkflowCatalogUseCase Contract Group Status, Default Pipeline & Override Attribution

    [Fact]
    public async Task GetWorkflowCatalogUseCase_Should_Reflect_DefaultGroup_StepDefaults_In_StepCatalog_And_Default_Pipeline()
    {
        // Arrange
        var pipelineDispatcher = Substitute.For<IPipelineDispatcher>();
        var businessLogicValidator = Substitute.For<IBusinessLogicValidator>();
        var schemaRegistry = Substitute.For<ISchemaRegistry>();

        businessLogicValidator.GetRegisteredEngines().Returns([]);
        schemaRegistry.ListSchemasAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([]));

        var crossSubmissionStep = CreateMockStep(
            WorkflowStepIds.CrossSubmissionEnrichment,
            defaultEnabled: false,
            engineId: "cross-submission-enrichment",
            displayName: "Cross-Submission Enricher",
            kind: ValidationEngineKinds.ContextEnrichment,
            processName: "Workflow:CrossSubmissionEnrichment");

        var identifierStep = CreateMockStep(
            WorkflowStepIds.IdentifierExtraction,
            defaultEnabled: true,
            engineId: "identifier-extraction",
            displayName: "Identifier Extractor",
            kind: ValidationEngineKinds.IdentifierExtraction,
            processName: "Validation:IdentifierExtraction");

        pipelineDispatcher.GetRegisteredSteps().Returns([crossSubmissionStep, identifierStep]);
        pipelineDispatcher.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                Name: PipelineNames.SubmissionFinalise,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionFinaliseValidatingEvent>()],
                Steps:
                [
                    new(WorkflowStepIds.CrossSubmissionEnrichment, Required: false),
                    new(WorkflowStepIds.IdentifierExtraction)
                ],
                OperationKind: WorkflowOperationKind.SubmissionFinalise)
        ]);

        var groupOptions = new ContractGroupOptions();
        groupOptions.Groups[ContractGroupNames.Submission].StepDefaults[WorkflowStepIds.CrossSubmissionEnrichment] = true;
        groupOptions.Groups[ContractGroupNames.Submission].StepDefaults[WorkflowStepIds.IdentifierExtraction] = false;

        var sut = new GetWorkflowCatalogUseCase(
            pipelineDispatcher,
            businessLogicValidator,
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            schemaRegistry,
            TestValidationFactory.DefaultValidationOptions,
            Options.Create(groupOptions));

        // Act
        var catalog = (await sut.ExecuteAsync(new GetWorkflowCatalogRequest(), CancellationToken.None)).ShouldSucceed();

        // Assert — Section 1 (Steps) status aligns with EffectiveDefaultEnabled via ContractGroup overrides
        var catalogCrossStep = catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment);
        catalogCrossStep.EffectiveDefaultEnabled.Should().BeTrue();
        catalogCrossStep.Status.Key.Should().Be(WorkflowStepActivationStatus.EnabledByContractGroup);

        var catalogIdStep = catalog.Steps.Single(s => s.StepName == WorkflowStepIds.IdentifierExtraction);
        catalogIdStep.EffectiveDefaultEnabled.Should().BeFalse();
        catalogIdStep.Status.Key.Should().Be(WorkflowStepActivationStatus.DisabledByContractGroup);

        // Assert — Section 2 (pipeline resolves default group StepDefaults)
        var finalisePipeline = catalog.Pipelines.Single(p => p.Name == PipelineNames.SubmissionFinalise);
        var pipelineCrossStep = finalisePipeline.Steps.Single(s => s.StepId == WorkflowStepIds.CrossSubmissionEnrichment);
        pipelineCrossStep.EffectiveDefaultEnabled.Should().BeTrue();
        pipelineCrossStep.Status.Key.Should().Be(WorkflowStepActivationStatus.EnabledByContractGroup);

        var pipelineIdStep = finalisePipeline.Steps.Single(s => s.StepId == WorkflowStepIds.IdentifierExtraction);
        pipelineIdStep.EffectiveDefaultEnabled.Should().BeFalse();
        pipelineIdStep.Status.Key.Should().Be(WorkflowStepActivationStatus.DisabledByContractGroup);
    }

    [Fact]
    public async Task GetWorkflowCatalogUseCase_Should_Filter_Pipelines_By_Name_And_Surface_Schema_ContractGroup_StepOverrides()
    {
        // Arrange
        var pipelineDispatcher = Substitute.For<IPipelineDispatcher>();
        var businessLogicValidator = Substitute.For<IBusinessLogicValidator>();
        var schemaRegistry = Substitute.For<ISchemaRegistry>();

        businessLogicValidator.GetRegisteredEngines().Returns([]);

        var refStep = CreateMockStep(
            WorkflowStepIds.ReferenceDataEnrichment,
            defaultEnabled: false,
            engineId: "reference-data-enrichment",
            displayName: "Reference Data Enricher",
            kind: ValidationEngineKinds.ContextEnrichment,
            processName: "Workflow:ReferenceDataEnrichment");

        pipelineDispatcher.GetRegisteredSteps().Returns([refStep]);
        pipelineDispatcher.GetRegisteredDefinitions().Returns(
        [
            new WorkflowDefinition(
                Name: PipelineNames.SubmissionFinalise,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionFinaliseValidatingEvent>()],
                Steps: [new(WorkflowStepIds.ReferenceDataEnrichment, Required: false)],
                OperationKind: WorkflowOperationKind.SubmissionFinalise),
            new WorkflowDefinition(
                Name: PipelineNames.SchemaVerify,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [WorkflowTriggerBinding.ForEvent<SchemaVerificationRequestedEvent>()],
                Steps: [new(WorkflowStepIds.ReferenceDataEnrichment, Required: false)],
                OperationKind: WorkflowOperationKind.SchemaVerify)
        ]);

        var customGroupSchema = new SchemaMetadataBuilder()
            .WithName("internal-feed")
            .WithVersion(1)
            .WithGroup(TestContractGroups.InternalGoverned)
            .WithValidationPolicy(new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.ReferenceDataEnrichment] = new(enabled: true)
                }
            })
            .Build();

        var submissionSchema = new SchemaMetadataBuilder()
            .WithName("submission-survey")
            .WithVersion(1)
            .WithGroup(ContractGroupNames.Submission)
            .WithValidationPolicy(new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.ReferenceDataEnrichment] = new(enabled: true)
                }
            })
            .Build();

        schemaRegistry.ListSchemasAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([customGroupSchema, submissionSchema]));

        var sut = new GetWorkflowCatalogUseCase(
            pipelineDispatcher,
            businessLogicValidator,
            TestValidationFactory.CreateContractConsistencyAnalyser(),
            schemaRegistry,
            TestValidationFactory.DefaultValidationOptions,
            Options.Create(TestContractGroups.CreateOptionsWithInternalGroups()));

        // Act
        var catalog = (await sut.ExecuteAsync(
            new GetWorkflowCatalogRequest(PipelineName: PipelineNames.SchemaVerify),
            CancellationToken.None)).ShouldSucceed();

        // Assert
        catalog.FilteredPipelineName.Should().Be(PipelineNames.SchemaVerify);
        catalog.Pipelines.Should().ContainSingle(p => p.Name == PipelineNames.SchemaVerify);
        catalog.SchemaOverrides.Should().Contain(o =>
            o.SchemaName == "internal-feed" &&
            o.ContractGroup == TestContractGroups.InternalGoverned &&
            o.StepOverrides[WorkflowStepIds.ReferenceDataEnrichment]);
        catalog.SchemaOverrides.Should().Contain(o =>
            o.SchemaName == "submission-survey" &&
            o.ContractGroup == ContractGroupNames.Submission &&
            o.StepOverrides[WorkflowStepIds.ReferenceDataEnrichment]);
    }

    #endregion

    #region ScheduleSchemaPage Two-Warning Confirmation State Preservation

    [Fact]
    public async Task ScheduleSchemaPage_Should_Preserve_ConfirmMissingEffectiveDate_As_Hidden_Input_When_Only_Conflict_Warning_Remains()
    {
        // Arrange
        var renderer = CreateRenderer();
        var prompt = new SchemaActivationConfirmationPrompt(
            SchemaName: "school-return",
            TargetVersion: 2,
            Group: ContractGroupNames.Submission,
            SemanticVersion: "2.0.0",
            MissingEffectiveDateWarning: false,
            HasActiveVersionConflict: true,
            Warnings: ["Schema 'school-return' already has active version(s): v1 (1.0.0)."],
            ActiveVersions:
            [
                new ActiveSchemaVersionSummary(
                    Version: 1,
                    SemanticVersion: "1.0.0",
                    State: SchemaLifecycleState.Active.ToNode(),
                    EffectiveFromUtc: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
                    EffectiveToUtc: null)
            ],
            AllowedResolutions:
            [
                ActiveVersionConflictResolution.RetirePreviousImmediately.ToNode(),
                ActiveVersionConflictResolution.DeprecatePrevious.ToNode()
            ]);

        var pageError = Error.Conflict(
            ErrorCodes.SchemaActivationRequiresConfirmation,
            new { SchemaName = "school-return", Version = 2, Reason = prompt.Warnings[0] },
            details: prompt);

        var model = new ScheduleSchemaViewModel(
            Page: new AdminPageMeta("Schedule", "schemas", "jane.doe@education.gov.uk", "2026.12.1"),
            SchemaName: "school-return",
            Version: 2,
            Detail: null,
            SelectedAction: SchemaLifecycleAction.Activate,
            PageError: pageError,
            SelectedConflictResolution: null,
            ConfirmMissingEffectiveDate: true);

        // Act
        var html = await renderer.RenderComponentAsync<ScheduleSchemaPage>(new Dictionary<string, object?>
        {
            ["Model"] = model
        });

        // Assert
        model.HasActivationConfirmation.Should().BeTrue();
        model.PreserveMissingEffectiveDateConfirmHidden.Should().BeTrue();
        model.PreserveConflictResolutionHidden.Should().BeFalse();
        html.Should().Contain("""<input type="hidden" name="confirmMissingEffectiveDate" value="true">""");
    }

    [Fact]
    public async Task ScheduleSchemaPage_Should_Preserve_ConflictResolution_As_Hidden_Input_When_Only_MissingEffectiveDate_Warning_Remains()
    {
        // Arrange
        var renderer = CreateRenderer();
        var prompt = new SchemaActivationConfirmationPrompt(
            SchemaName: "school-return",
            TargetVersion: 2,
            Group: ContractGroupNames.Submission,
            SemanticVersion: "2.0.0",
            MissingEffectiveDateWarning: true,
            HasActiveVersionConflict: false,
            Warnings: ["No EffectiveFromUtc date was specified for 'school-return' v2."],
            ActiveVersions: [],
            AllowedResolutions: []);

        var pageError = Error.Conflict(
            ErrorCodes.SchemaActivationRequiresConfirmation,
            new { SchemaName = "school-return", Version = 2, Reason = prompt.Warnings[0] },
            details: prompt);

        var model = new ScheduleSchemaViewModel(
            Page: new AdminPageMeta("Schedule", "schemas", "jane.doe@education.gov.uk", "2026.12.1"),
            SchemaName: "school-return",
            Version: 2,
            Detail: null,
            SelectedAction: SchemaLifecycleAction.Activate,
            PageError: pageError,
            SelectedConflictResolution: ActiveVersionConflictResolution.RetirePreviousImmediately,
            ConfirmMissingEffectiveDate: false);

        // Act
        var html = await renderer.RenderComponentAsync<ScheduleSchemaPage>(new Dictionary<string, object?>
        {
            ["Model"] = model
        });

        // Assert
        model.HasActivationConfirmation.Should().BeTrue();
        model.PreserveConflictResolutionHidden.Should().BeTrue();
        model.PreserveMissingEffectiveDateConfirmHidden.Should().BeFalse();
        html.Should().Contain("""<input type="hidden" name="conflictResolution" value="RetirePreviousImmediately" />""");
    }

    #endregion

    private static HttpRequest CreateHttpRequest(
        string body,
        string contentType,
        string? queryString = null,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = contentType;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));

        if (!string.IsNullOrWhiteSpace(queryString))
        {
            context.Request.QueryString = new QueryString(queryString);
        }

        if (headers is not null)
        {
            foreach (var (key, value) in headers)
            {
                context.Request.Headers[key] = value;
            }
        }

        return context.Request;
    }

    private static IWorkflowStep CreateMockStep(
        string stepId,
        bool defaultEnabled,
        string engineId,
        string displayName,
        string kind,
        string processName)
    {
        var step = Substitute.For<IWorkflowStep>();
        step.StepId.Returns(stepId);
        step.DefaultEnabled.Returns(defaultEnabled);
        step.EngineDescriptor.Returns(new WorkflowEngineDescriptor(engineId, displayName, kind, $"Description for {engineId}"));
        step.ProcessDescriptor.Returns(new SubmissionProcessDescriptor(processName, engineId));
        return step;
    }

    private static RazorComponentRenderer CreateRenderer()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new RazorComponentRenderer(services, NullLoggerFactory.Instance);
    }
}
