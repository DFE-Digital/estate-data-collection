using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Infrastructure.Workflow.Enrichment;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace EstateDataCollection.Tests.Unit.Edc;

/// <summary>
/// Pure in-memory test factory for EDC Survey Envelope v1.1.0 unit tests (zero disk file I/O).
/// </summary>
internal static class EdcTestDataLoader
{
    private static readonly Lazy<IContractDialectRegistry> DialectRegistryLazy = new(
        () => ContractDialectAssemblyLoader.CreateDialectRegistry(typeof(EdcSurveyEnvelopeV1Dialect).Assembly));
    private static readonly Lazy<IRuleFunctionRegistry> FunctionRegistryLazy = new(
        () => ContractDialectAssemblyLoader.CreateFunctionRegistry(typeof(EdcSurveyEnvelopeV1Dialect).Assembly));
    private static readonly Lazy<ParsedOdcsContract> ParsedNonCcdLazy = new(LoadParsedNonCcd);
    private static readonly Lazy<ParsedOdcsContract> ParsedNonCcdWithDefectsLazy = new(LoadParsedNonCcdWithDefects);
    private static readonly Lazy<DialectAttachmentBag> NonCcdRefDataAttachmentsLazy = new(LoadNonCcdReferenceDataAttachments);

    public static IContractDialectRegistry DialectRegistry => DialectRegistryLazy.Value;

    public static IRuleFunctionRegistry FunctionRegistry => FunctionRegistryLazy.Value;

    public static OdcsContractParser CreateParser() => new(DialectRegistry);

    public static CelQualityEngine CreateCelEngine() =>
        new(TestValidationFactory.DefaultValidationOptions, FunctionRegistry);

    public static JsonLogicQualityEngine CreateJsonLogicEngine() =>
        new(TestValidationFactory.DefaultValidationOptions, FunctionRegistry);

    public static QualityRuleCoordinator CreateQualityRuleCoordinator() =>
        new(
            engines: [CreateJsonLogicEngine(), CreateCelEngine(), new UniqueCombinationQualityEngine()],
            contextEnrichers: [new SurveyAnswerContextEnricher()],
            options: TestValidationFactory.DefaultValidationOptions,
            instrumentation: TestInstrumentation.QualityRuleCoordinator,
            functionRegistry: FunctionRegistry,
            dialectRegistry: DialectRegistry);

    public static ContractConsistencyAnalyser CreateConsistencyAnalyser() =>
        new(
            registeredSteps: [],
            functionRegistry: FunctionRegistry,
            ruleEngines: [CreateCelEngine()],
            dialectRegistry: DialectRegistry);

    public static Application.Validation.PayloadValidationService CreatePayloadValidationService()
    {
        var schemaValidator = TestValidationFactory.CreateJsonSchemaValidator();
        var coordinator = CreateQualityRuleCoordinator();
        var runner = TestValidationFactory.CreateWorkflowRunner(
            schemaValidator: schemaValidator,
            logicValidator: coordinator,
            configureServices: services => services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>());
        var dispatcher = TestValidationFactory.CreatePipelineDispatcher(runner);
        return TestValidationFactory.CreatePayloadValidationService(
            schemaValidator: schemaValidator,
            logicValidator: coordinator,
            workflowRunner: runner,
            consistencyAnalyser: CreateConsistencyAnalyser(),
            pipelineDispatcher: dispatcher);
    }

    public static SchemaVerificationService CreateSchemaVerificationService()
    {
        var schemaValidator = TestValidationFactory.CreateJsonSchemaValidator();
        var coordinator = CreateQualityRuleCoordinator();
        var runner = TestValidationFactory.CreateWorkflowRunner(
            schemaValidator: schemaValidator,
            logicValidator: coordinator,
            configureServices: services => services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>());
        var dispatcher = TestValidationFactory.CreatePipelineDispatcher(runner);
        return new SchemaVerificationService(
            coordinator,
            schemaValidator,
            CreateParser(),
            CreateConsistencyAnalyser(),
            dispatcher,
            TestValidationFactory.DefaultValidationOptions,
            new SchemaVerificationServiceInstrumentation(NullLogger<SchemaVerificationService>.Instance),
            dialectRegistry: DialectRegistry);
    }

    public static ParsedOdcsContract ParsedNonCcd => ParsedNonCcdLazy.Value;

    public static ParsedOdcsContract ParsedNonCcdWithDefects => ParsedNonCcdWithDefectsLazy.Value;

    public static EdcCollectionContract NonCcdContract =>
        ParsedNonCcd.DialectAttachments.GetEdcContract()
        ?? throw new InvalidOperationException("Parsed in-memory Non-CCD contract did not yield an EdcCollectionContract attachment.");

    public static EdcCollectionContract NonCcdContractWithDefects =>
        ParsedNonCcdWithDefects.DialectAttachments.GetEdcContract()
        ?? throw new InvalidOperationException("Parsed defective in-memory Non-CCD contract did not yield an EdcCollectionContract attachment.");

    public static DialectAttachmentBag NonCcdReferenceDataAttachments => NonCcdRefDataAttachmentsLazy.Value;

    public static EdcReferenceData NonCcdReferenceData =>
        NonCcdReferenceDataAttachments.GetEdcReferenceData()
        ?? throw new InvalidOperationException("Parsed in-memory reference data did not yield an EdcReferenceData attachment.");

    public static DialectAttachmentBag NonCcdMergedAttachments =>
        DialectRegistry.MergeCompanionAttachments(ParsedNonCcd.DialectAttachments, NonCcdReferenceDataAttachments)!;

    private static ParsedOdcsContract LoadParsedNonCcd()
    {
        var parser = CreateParser();
        var result = parser.Parse(EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml());
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Failed to parse in-memory Non-CCD ODCS YAML: {result.Error.Code} - {result.Error.Description}");
        }

        return result.Value;
    }

    private static ParsedOdcsContract LoadParsedNonCcdWithDefects()
    {
        var parser = CreateParser();
        var result = parser.Parse(EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml(includeDraftDefects: true));
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Failed to parse defective in-memory Non-CCD ODCS YAML: {result.Error.Code} - {result.Error.Description}");
        }

        return result.Value;
    }

    private static DialectAttachmentBag LoadNonCcdReferenceDataAttachments()
    {
        var parser = CreateParser();
        var result = parser.ParseReferenceData(EdcSurveyV1ContractBuilder.NonCcdReferenceDataYaml);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Failed to parse in-memory reference-data YAML: {result.Error.Code} - {result.Error.Description}");
        }

        return result.Value;
    }
}
