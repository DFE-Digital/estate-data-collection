using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Application.Security;
using EstateDataCollection.Application.Security.Decorators;
using EstateDataCollection.Application.Security.Guards;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.Security.Resolvers;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.AzureFunctions.Public.Middleware;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Security;

public sealed class SecurityGuardDecoratorAndWorkflowCanRunTests
{
    public sealed record DummyGuardedSubmissionRequest(
        Guid SubmissionId,
        string? ExpectedContractGroup = null) : IAuditedSubmissionRequest, IGuardedRequest
    {
        public string AuditActionName => "DummyGuardedAction";
        public Guid InitialSubmissionId => SubmissionId;
        public SecurityGuardTarget SecurityTarget =>
            new SubmissionGuardTarget(SubmissionId, ExpectedContractGroup);
    }

    private sealed class CachingProbeUseCase(
        ISubmissionInfrastructure infra)
        : IUseCase<Guid, DummyGuardedSubmissionRequest>
    {
        public async Task<Result<Guid>> ExecuteAsync(DummyGuardedSubmissionRequest request, CancellationToken cancellationToken = default)
        {
            // Should reuse cached SubmissionSession placed on ExecutionScope by SubmissionAccessSecurityGuard
            if (ExecutionScope.Current?.TryGetExtension<SubmissionSession>(out var cached) == true &&
                cached.SubmissionId == request.SubmissionId)
            {
                return cached.SubmissionId;
            }

            var loaded = await infra.GetSessionAsync(request.SubmissionId, cancellationToken);
            return loaded.IsFailure ? loaded.Error : loaded.Value.SubmissionId;
        }
    }

    private sealed class ActorFilteredStep(IReadOnlySet<ActorType> supported) : WorkflowStepBase
    {
        public int ExecutionCount { get; private set; }
        public override string StepName => "actor-filtered-step";
        public override bool DefaultEnabled => true;
        public override IReadOnlySet<ActorType>? SupportedActorTypes => supported;
        public override SubmissionProcessDescriptor ProcessDescriptor => new("ActorFiltered", "test");
        public override WorkflowEngineDescriptor EngineDescriptor => new("actor-filtered-step", "Actor Filtered", "test", "test");

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            ExecutionCount++;
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true, Summary: "Executed")));
        }
    }

    [RequireActorPolicies(typeof(SurveyorActorPolicy))]
    private sealed class SurveyorOnlyGuardedStep : WorkflowStepBase
    {
        public int ExecutionCount { get; private set; }
        public override string StepName => "surveyor-only-step";
        public override bool DefaultEnabled => true;
        public override bool RequiresSubmissionAuthorisation => true;
        public override SubmissionProcessDescriptor ProcessDescriptor => new("SurveyorOnly", "test");
        public override WorkflowEngineDescriptor EngineDescriptor => new("surveyor-only-step", "Surveyor Only", "test", "test");

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            ExecutionCount++;
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true, Summary: "Executed")));
        }
    }

    private sealed class DynamicSecurityHookStep(bool deny) : WorkflowStepBase
    {
        public int ExecutionCount { get; private set; }
        public override string StepName => "dynamic-security-hook-step";
        public override bool DefaultEnabled => true;
        public override SubmissionProcessDescriptor ProcessDescriptor => new("DynamicSecurityHook", "test");
        public override WorkflowEngineDescriptor EngineDescriptor => new("dynamic-security-hook-step", "Dynamic Security Hook", "test", "test");

        public override ValueTask<StepRunDecision> EvaluateSecurityAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(deny
                ? StepRunDecision.Deny(Error.Forbidden(ErrorCodes.OrganisationEstablishmentNotAllowed, new { Identifier = "100999" }))
                : StepRunDecision.Allow());
        }

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default)
        {
            ExecutionCount++;
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true, Summary: "Executed")));
        }
    }

    [RequireActorTypes(ActorType.Surveyor)]
    [RequireActorPolicies(typeof(SurveyorActorPolicy))]
    private sealed class SampleSurveyorOnlyEndpoint : IFunctionEndpoint
    {
        [Function("SampleSurveyorOnly")]
        public void Run() { }
    }

    [Fact]
    public async Task SecurityGuardDecorator_Should_Cache_SubmissionSession_For_Single_Blob_Read_And_Record_Audit_On_403()
    {
        var session = SubmissionSession.Create("school-survey", 1, ownerOrgKey: "so-owner");
        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        var evalService = Substitute.For<ISubmissionEvaluationService>();
        var auditStore = Substitute.For<ISubmissionAuditStore>();

        var policyResolver = new ActorPolicyResolver([new SurveyorActorPolicy()]);
        ISecurityGuard[] guards =
        [
            new ActorPolicyRequirementGuard(),
            new SubmissionAccessSecurityGuard(infra, evalService)
        ];

        // 1. Authorised owner -> GetSessionAsync called EXACTLY ONCE across guard + use case
        var owner = new ActorContext();
        owner.SetActor("client-1", "FaUApiOAuth2");
        owner.SetActorEnvelope(new ActorEnvelope("so-owner", "Owner SO", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));

        var ownerPipeline = new ExecutionScopeDecorator<Guid, DummyGuardedSubmissionRequest>(
            new SecurityGuardDecorator<Guid, DummyGuardedSubmissionRequest>(
                new CachingProbeUseCase(infra), guards, policyResolver, owner),
            auditStore: auditStore,
            actorContext: owner);

        var ok = await ownerPipeline.ExecuteAsync(new DummyGuardedSubmissionRequest(session.SubmissionId));
        ok.IsSuccess.Should().BeTrue();
        ok.Value.Should().Be(session.SubmissionId);
        await infra.Received(1).GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>());

        // 2. Cross-org intruder -> blocked before inner use case, durable Rejected audit entry recorded
        var intruder = new ActorContext();
        intruder.SetActor("client-2", "FaUApiOAuth2");
        intruder.SetActorEnvelope(new ActorEnvelope("so-intruder", "Intruder SO", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));

        SubmissionAuditEntry? recordedAudit = null;
        auditStore.AppendAsync(Arg.Do<SubmissionAuditEntry>(e => recordedAudit = e), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("audit-blob"));

        var innerNeverCalled = Substitute.For<IUseCase<Guid, DummyGuardedSubmissionRequest>>();
        var intruderPipeline = new ExecutionScopeDecorator<Guid, DummyGuardedSubmissionRequest>(
            new SecurityGuardDecorator<Guid, DummyGuardedSubmissionRequest>(innerNeverCalled, guards, policyResolver, intruder),
            auditStore: auditStore,
            actorContext: intruder);

        var denied = await intruderPipeline.ExecuteAsync(new DummyGuardedSubmissionRequest(session.SubmissionId));
        denied.IsFailure.Should().BeTrue();
        denied.Error.Type.Should().Be(ErrorType.Forbidden);
        denied.Error.Code.Should().Be(ErrorCodes.SubmissionAccessDenied.GetName());
        await innerNeverCalled.DidNotReceive().ExecuteAsync(Arg.Any<DummyGuardedSubmissionRequest>(), Arg.Any<CancellationToken>());
        recordedAudit.Should().NotBeNull();
        recordedAudit!.Outcome.Status.Should().Be(SubmissionAuditOutcomeStatus.Rejected);
        recordedAudit.Outcome.HttpStatus.Should().Be(403);
    }

    [Fact]
    public async Task FileDownloadEnabledGuard_Should_Block_Before_Storage_Lookup_When_Downloads_Disabled()
    {
        var infra = Substitute.For<ISubmissionInfrastructure>();
        var evalService = Substitute.For<ISubmissionEvaluationService>();
        var policyResolver = new ActorPolicyResolver([new SurveyorActorPolicy()]);
        var disabledOpts = Options.Create(new FileManagementOptions { Download = new FileDownloadOptions { Enabled = false } });

        ISecurityGuard[] guards =
        [
            new FileDownloadEnabledGuard(disabledOpts),
            new SubmissionAccessSecurityGuard(infra, evalService)
        ];

        var inner = Substitute.For<IUseCase<DownloadSubmissionFileContentResult, DownloadSubmissionFileContentRequest>>();
        var decorator = new SecurityGuardDecorator<DownloadSubmissionFileContentResult, DownloadSubmissionFileContentRequest>(
            inner, guards, policyResolver);

        var result = await decorator.ExecuteAsync(new DownloadSubmissionFileContentRequest(Guid.CreateVersion7(), Guid.CreateVersion7()));
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(ErrorCodes.FileDownloadDisabled.GetName());
        await infra.DidNotReceive().GetSessionAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await inner.DidNotReceive().ExecuteAsync(Arg.Any<DownloadSubmissionFileContentRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SubmissionAccessSecurityGuard_Should_Enforce_RouteCluster_And_Organisation_ContractGroup_Scoping()
    {
        var tqmSession = SubmissionSession.Create(
            schemaName: "tqm-inspection",
            schemaVersion: 1,
            schemaGroup: "tqm-results",
            ownerOrgKey: "so-owner");

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(tqmSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(tqmSession));
        var evalService = Substitute.For<ISubmissionEvaluationService>();
        var auditStore = Substitute.For<ISubmissionAuditStore>();
        auditStore.AppendAsync(Arg.Any<SubmissionAuditEntry>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("audit-blob"));

        var policyResolver = new ActorPolicyResolver([new SurveyorActorPolicy()]);
        ISecurityGuard[] guards =
        [
            new ActorPolicyRequirementGuard(),
            new SubmissionAccessSecurityGuard(infra, evalService)
        ];

        var inner = Substitute.For<IUseCase<Guid, DummyGuardedSubmissionRequest>>();
        inner.ExecuteAsync(Arg.Any<DummyGuardedSubmissionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<Guid>.Success(tqmSession.SubmissionId));

        // 1. Caller allowed all groups, but calling wrong route cluster ("batch" for a "tqm-results" session) -> 403 SubmissionAccessDenied
        var broadOwner = new ActorContext();
        broadOwner.SetActor("client-1", "FaUApiOAuth2");
        broadOwner.SetActorEnvelope(new ActorEnvelope(
            "so-owner",
            "Owner SO",
            OrganisationStatus.Active,
            true,
            "EnvelopeStore",
            ActorType: ActorType.Surveyor,
            AllowedContractGroups: ["submission", "batch", "tqm-results"]));

        var broadPipeline = new ExecutionScopeDecorator<Guid, DummyGuardedSubmissionRequest>(
            new SecurityGuardDecorator<Guid, DummyGuardedSubmissionRequest>(inner, guards, policyResolver, broadOwner),
            auditStore: auditStore,
            actorContext: broadOwner);

        var wrongCluster = await broadPipeline.ExecuteAsync(
            new DummyGuardedSubmissionRequest(tqmSession.SubmissionId, ExpectedContractGroup: "batch"));
        wrongCluster.IsFailure.Should().BeTrue();
        wrongCluster.Error.Type.Should().Be(ErrorType.Forbidden);
        wrongCluster.Error.Code.Should().Be(ErrorCodes.SubmissionAccessDenied.GetName());

        // 2. Caller scoped to ["submission"] accessing a "tqm-results" session -> 403 OrganisationContractGroupNotAllowed
        var scopedOwner = new ActorContext();
        scopedOwner.SetActor("client-1", "FaUApiOAuth2");
        scopedOwner.SetActorEnvelope(new ActorEnvelope(
            "so-owner",
            "Owner SO",
            OrganisationStatus.Active,
            true,
            "EnvelopeStore",
            ActorType: ActorType.Surveyor,
            AllowedContractGroups: ["submission"]));

        var scopedPipeline = new ExecutionScopeDecorator<Guid, DummyGuardedSubmissionRequest>(
            new SecurityGuardDecorator<Guid, DummyGuardedSubmissionRequest>(inner, guards, policyResolver, scopedOwner),
            auditStore: auditStore,
            actorContext: scopedOwner);

        var disallowedGroup = await scopedPipeline.ExecuteAsync(
            new DummyGuardedSubmissionRequest(tqmSession.SubmissionId, ExpectedContractGroup: "tqm-results"));
        disallowedGroup.IsFailure.Should().BeTrue();
        disallowedGroup.Error.Type.Should().Be(ErrorType.Forbidden);
        disallowedGroup.Error.Code.Should().Be(ErrorCodes.OrganisationContractGroupNotAllowed.GetName());

        // 3. Caller allowed "tqm-results" hitting matching cluster -> allowed
        var ok = await broadPipeline.ExecuteAsync(
            new DummyGuardedSubmissionRequest(tqmSession.SubmissionId, ExpectedContractGroup: "tqm-results"));
        ok.IsSuccess.Should().BeTrue();
        await inner.Received(1).ExecuteAsync(Arg.Any<DummyGuardedSubmissionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WorkflowRunner_CanRun_Should_Skip_Unsupported_ActorType_And_FailClosed_Deny_On_Guarded_Steps()
    {
        var filteredStep = new ActorFilteredStep(new HashSet<ActorType> { ActorType.Surveyor });
        var guardedStep = new SurveyorOnlyGuardedStep();
        var dynamicDeniedStep = new DynamicSecurityHookStep(deny: true);

        var def = new WorkflowDefinition(
            Name: "test-security-pipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps:
            [
                new(filteredStep.StepId),
                new(guardedStep.StepId),
                new(dynamicDeniedStep.StepId)
            ],
            OperationKind: WorkflowOperationKind.SubmissionDraft);

        var registry = new PipelineRegistry([new InMemoryWorkflowDefinitionProvider([def])]);
        var policyResolver = new ActorPolicyResolver([new SurveyorActorPolicy()]);
        var runner = new WorkflowRunner(
            [filteredStep, guardedStep, dynamicDeniedStep],
            registry,
            new ProcessExecutionInstrumentation(NullLogger<ProcessExecutionInstrumentation>.Instance),
            new WorkflowSecurityEvaluator(policyResolver));

        var session = SubmissionSession.Create("school-survey", 1, ownerOrgKey: "so-owner");

        // 1. Unknown actor: filteredStep skips cleanly (Disabled), guardedStep halts pipeline fail-closed (Deny 403)!
        var unknownActor = new ActorContext();
        unknownActor.SetActor("client-unknown", "FaUApiOAuth2");
        unknownActor.SetActorEnvelope(new ActorEnvelope("org-u", "Unknown", OrganisationStatus.Active, false, "ActorIdFallback", ActorType: ActorType.Unknown));

        await using var unknownCtx = WorkflowContext.Create(
            pipelineName: def.Name,
            operationKind: WorkflowOperationKind.SubmissionDraft,
            items:
            [
                new ActorContextItem(unknownActor, policyResolver.Resolve(unknownActor)),
                new SubmissionSessionContextItem(session)
            ]);

        var unknownExec = await runner.ExecuteAsync(def, unknownCtx);
        unknownExec.IsSuccess.Should().BeTrue();
        unknownExec.Value.State.Should().BeOfType<WorkflowFailedInfo>();
        var unknownFailed = (WorkflowFailedInfo)unknownExec.Value.State;
        unknownFailed.FailedStepId.Should().Be(guardedStep.StepId);
        unknownFailed.Error.Code.Should().Be(ErrorCodes.ActorPolicyUnrecognised.GetName());
        filteredStep.ExecutionCount.Should().Be(0);
        guardedStep.ExecutionCount.Should().Be(0);

        // 2. Cross-org Surveyor: filteredStep executes, guardedStep denies via RequiresSubmissionAuthorisation!
        var intruderSurveyor = new ActorContext();
        intruderSurveyor.SetActor("client-other", "FaUApiOAuth2");
        intruderSurveyor.SetActorEnvelope(new ActorEnvelope("so-other", "Other SO", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));

        await using var intruderCtx = WorkflowContext.Create(
            pipelineName: def.Name,
            operationKind: WorkflowOperationKind.SubmissionDraft,
            items:
            [
                new ActorContextItem(intruderSurveyor, policyResolver.Resolve(intruderSurveyor)),
                new SubmissionSessionContextItem(session)
            ]);

        var intruderExec = await runner.ExecuteAsync(def, intruderCtx);
        intruderExec.IsSuccess.Should().BeTrue();
        intruderExec.Value.State.Should().BeOfType<WorkflowFailedInfo>();
        ((WorkflowFailedInfo)intruderExec.Value.State).Error.Code.Should().Be(ErrorCodes.SubmissionAccessDenied.GetName());
        filteredStep.ExecutionCount.Should().Be(1);
        guardedStep.ExecutionCount.Should().Be(0);

        // 3. Owner Surveyor: filteredStep & guardedStep execute, dynamicDeniedStep halts via EvaluateSecurityAsync!
        var ownerSurveyor = new ActorContext();
        ownerSurveyor.SetActor("client-owner", "FaUApiOAuth2");
        ownerSurveyor.SetActorEnvelope(new ActorEnvelope("so-owner", "Owner SO", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));

        await using var ownerCtx = WorkflowContext.Create(
            pipelineName: def.Name,
            operationKind: WorkflowOperationKind.SubmissionDraft,
            items:
            [
                new ActorContextItem(ownerSurveyor, policyResolver.Resolve(ownerSurveyor)),
                new SubmissionSessionContextItem(session)
            ]);

        var ownerExec = await runner.ExecuteAsync(def, ownerCtx);
        ownerExec.IsSuccess.Should().BeTrue();
        ownerExec.Value.State.Should().BeOfType<WorkflowFailedInfo>();
        var hookFailed = (WorkflowFailedInfo)ownerExec.Value.State;
        hookFailed.FailedStepId.Should().Be(dynamicDeniedStep.StepId);
        hookFailed.Error.Code.Should().Be(ErrorCodes.OrganisationEstablishmentNotAllowed.GetName());
        guardedStep.ExecutionCount.Should().Be(1);
        dynamicDeniedStep.ExecutionCount.Should().Be(0);
    }

    [Fact]
    public async Task FunctionAuthMetadataResolver_And_ActorContextMiddleware_Should_Enforce_Endpoint_Actor_Attributes()
    {
        var method = typeof(SampleSurveyorOnlyEndpoint).GetMethod(nameof(SampleSurveyorOnlyEndpoint.Run))!;
        var metadata = FunctionAuthMetadataResolver.ExtractMetadata("SampleSurveyorOnly", typeof(SampleSurveyorOnlyEndpoint), method);

        metadata.EffectiveActorTypeRequirements.Should().ContainSingle()
            .Which.Should().ContainSingle().Which.Should().Be(ActorType.Surveyor);
        metadata.EffectiveActorPolicyRequirements.Should().ContainSingle()
            .Which.Should().ContainSingle().Which.Should().Be(typeof(SurveyorActorPolicy));

        var authOptions = Options.Create(new PublicAuthOptions
        {
            Mode = PublicAuthMode.GatewaySubscriptionKey,
            DefaultActorType = ActorType.Unknown // Strict mode so undeclared caller resolves to NullActorPolicy
        });
        var middleware = new ActorContextMiddleware(authOptions, NullLogger<ActorContextMiddleware>.Instance);
        var envelopeResolver = new ActorEnvelopeResolver(NullOrganisationEnvelopeStore.Instance);
        var policyResolver = new ActorPolicyResolver([new SurveyorActorPolicy()]);

        // 1. Undeclared actor -> NullActorPolicy -> blocked with 403
        var deniedHttp = new DefaultHttpContext();
        deniedHttp.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-undeclared";
        deniedHttp.Response.Body = new MemoryStream();
        var nextCalled = false;
        await middleware.InvokeHttpAsync(
            deniedHttp,
            () => { nextCalled = true; return Task.CompletedTask; },
            metadata: metadata,
            envelopeResolver: envelopeResolver,
            policyResolver: policyResolver);

        nextCalled.Should().BeFalse();
        deniedHttp.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // 2. Declared Surveyor actor -> allowed
        var allowedHttp = new DefaultHttpContext();
        allowedHttp.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-so-1";
        allowedHttp.Request.Headers["X-FaUAPI-Actor-Type"] = "Surveyor";
        allowedHttp.Response.Body = new MemoryStream();
        await middleware.InvokeHttpAsync(
            allowedHttp,
            () => { nextCalled = true; return Task.CompletedTask; },
            metadata: metadata,
            envelopeResolver: envelopeResolver,
            policyResolver: policyResolver);

        nextCalled.Should().BeTrue();
    }
}
