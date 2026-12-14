using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.UseCases.Schemas.GetSchemaDetail;
using EstateDataCollection.Application.UseCases.Schemas.GetSchemas;
using EstateDataCollection.Application.UseCases.Schemas.IngestDraftSchema;
using EstateDataCollection.Application.UseCases.Schemas.RunSchemaTests;
using EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;
using EstateDataCollection.Application.UseCases.Schemas.SubmitSchema;
using EstateDataCollection.Application.UseCases.Schemas.UpdateSchemaTests;
using EstateDataCollection.Application.UseCases.Schemas.VerifySchema;
using EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using Microsoft.Extensions.Logging.Abstractions;

namespace EstateDataCollection.Tests.Unit.TestHelpers;

/// <summary>
/// Creates instrumentation instances backed by <see cref="NullLogger{T}"/> for unit tests
/// that construct production types directly instead of resolving them from DI.
/// </summary>
internal static class TestInstrumentation
{
    public static ProcessExecutionInstrumentation ProcessExecution { get; } =
        new(NullLogger<ProcessExecutionInstrumentation>.Instance);

    public static BlobSubmissionInfrastructureInstrumentation BlobSubmissionInfrastructure { get; } =
        new(NullLogger<BlobSubmissionInfrastructure>.Instance);

    public static BlobSubmissionAuditStoreInstrumentation BlobSubmissionAuditStore { get; } =
        new(NullLogger<BlobSubmissionAuditStore>.Instance);

    public static BlobSchemaRegistryInstrumentation BlobSchemaRegistry { get; } =
        new(NullLogger<BlobSchemaRegistry>.Instance);

    public static CreateSubmissionUseCaseInstrumentation CreateSubmissionUseCase { get; } =
        new(NullLogger<CreateSubmissionUseCase>.Instance);

    public static FinaliseSubmissionUseCaseInstrumentation FinaliseSubmissionUseCase { get; } =
        new(NullLogger<FinaliseSubmissionUseCase>.Instance);

    public static GetSubmissionStatusUseCaseInstrumentation GetSubmissionStatusUseCase { get; } =
        new(NullLogger<GetSubmissionStatusUseCase>.Instance);

    public static UpdateSubmissionUseCaseInstrumentation UpdateSubmissionUseCase { get; } =
        new(NullLogger<UpdateSubmissionUseCase>.Instance);

    public static GetSchemaDetailUseCaseInstrumentation GetSchemaDetailUseCase { get; } =
        new(NullLogger<GetSchemaDetailUseCase>.Instance);

    public static GetSchemasUseCaseInstrumentation GetSchemasUseCase { get; } =
        new(NullLogger<GetSchemasUseCase>.Instance);

    public static IngestDraftSchemaUseCaseInstrumentation IngestDraftSchemaUseCase { get; } =
        new(NullLogger<IngestDraftSchemaUseCase>.Instance);

    public static RunSchemaTestsUseCaseInstrumentation RunSchemaTestsUseCase { get; } =
        new(NullLogger<RunSchemaTestsUseCase>.Instance);

    public static ScheduleSchemaUseCaseInstrumentation ScheduleSchemaUseCase { get; } =
        new(NullLogger<ScheduleSchemaUseCase>.Instance);

    public static SubmitSchemaUseCaseInstrumentation SubmitSchemaUseCase { get; } =
        new(NullLogger<SubmitSchemaUseCase>.Instance);

    public static UpdateSchemaTestsUseCaseInstrumentation UpdateSchemaTestsUseCase { get; } =
        new(NullLogger<UpdateSchemaTestsUseCase>.Instance);

    public static VerifySchemaUseCaseInstrumentation VerifySchemaUseCase { get; } =
        new(NullLogger<VerifySchemaUseCase>.Instance);

    public static JsonSchemaNetValidatorInstrumentation JsonSchemaNetValidator { get; } =
        new(NullLogger<JsonSchemaNetValidator>.Instance);

    public static QualityRuleCoordinatorInstrumentation QualityRuleCoordinator { get; } =
        new(NullLogger<QualityRuleCoordinator>.Instance);

    public static CdeViewEnrichmentInstrumentation CdeViewEnrichment { get; } =
        new(NullLogger<CdeViewEnrichmentWorkflowStep>.Instance);

    public static FunctionEndpointInstrumentation FunctionEndpoint { get; } =
        new(NullLogger<FunctionEndpointInstrumentation>.Instance);
}
