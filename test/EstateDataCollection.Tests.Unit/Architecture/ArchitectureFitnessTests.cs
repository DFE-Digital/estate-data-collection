using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;
using EstateDataCollection.Application.UseCases.Workflow.ProcessWorkflowOutbox;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Architecture;

/// <summary>
/// Architectural fitness tests enforcing Clean Architecture dependency boundaries, middleware pipeline order,
/// ErrorCodes catalog completeness, Command-pattern infrastructure dispatch, scoped request cache isolation,
/// HTTP Idempotency-Key replay/conflict handling, and durable workflow outbox replay semantics (ADR 0001, ADR 0036).
/// </summary>
public sealed class ArchitectureFitnessTests
{
    [Fact]
    public void Domain_Assembly_Should_Not_Reference_Application_Infrastructure_Web_Or_Azure_Sdk()
    {
        var domainAssembly = typeof(SubmissionSession).Assembly;
        var referenced = domainAssembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();

        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.Application", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.Infrastructure", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.Common.Web", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.AzureFunctions", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.Dialects", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("Azure.", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Application_Assembly_Should_Not_Reference_Infrastructure_Web_Dialects_Or_Azure_Sdk()
    {
        var appAssembly = typeof(CreateSubmissionUseCase).Assembly;
        var referenced = appAssembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();

        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.Infrastructure", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.Common.Web", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.AzureFunctions", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("EstateDataCollection.Dialects", StringComparison.OrdinalIgnoreCase));
        referenced.Should().NotContain(n => n.StartsWith("Azure.", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Core_Host_Program_Files_Should_Register_SecurityHeaders_And_RateLimiting_Before_FunctionsMiddleware_And_Auth()
    {
        var repoRoot = LocateRepositoryRoot();

        var publicProgram = File.ReadAllText(Path.Combine(repoRoot, "src/EstateDataCollection.AzureFunctions.Public/Program.cs"));
        var pubSecIdx = publicProgram.IndexOf("UseMiddleware<PublicSecurityHeadersMiddleware>()", StringComparison.Ordinal);
        var pubRateIdx = publicProgram.IndexOf("UseMiddleware<RateLimitingMiddleware>()", StringComparison.Ordinal);
        var pubFnIdx = publicProgram.IndexOf("UseFunctionsMiddleware()", StringComparison.Ordinal);
        var pubJwtIdx = publicProgram.IndexOf("UseMiddleware<JwtAuthMiddleware>()", StringComparison.Ordinal);
        var pubActorIdx = publicProgram.IndexOf("UseMiddleware<ActorContextMiddleware>()", StringComparison.Ordinal);

        pubSecIdx.Should().BeGreaterThan(0);
        pubRateIdx.Should().BeGreaterThan(pubSecIdx);
        pubFnIdx.Should().BeGreaterThan(pubRateIdx);
        pubJwtIdx.Should().BeGreaterThan(pubFnIdx);
        pubActorIdx.Should().BeGreaterThan(pubJwtIdx);

        var adminProgram = File.ReadAllText(Path.Combine(repoRoot, "src/EstateDataCollection.AzureFunctions.Admin/Program.cs"));
        var admSecIdx = adminProgram.IndexOf("UseMiddleware<AdminSecurityHeadersMiddleware>()", StringComparison.Ordinal);
        var admRateIdx = adminProgram.IndexOf("UseMiddleware<RateLimitingMiddleware>()", StringComparison.Ordinal);
        var admFnIdx = adminProgram.IndexOf("UseFunctionsMiddleware()", StringComparison.Ordinal);
        var admJwtIdx = adminProgram.IndexOf("UseMiddleware<JwtAuthMiddleware>()", StringComparison.Ordinal);
        var admAuthIdx = adminProgram.IndexOf("UseMiddleware<AdminAuthMiddleware>()", StringComparison.Ordinal);

        admSecIdx.Should().BeGreaterThan(0);
        admRateIdx.Should().BeGreaterThan(admSecIdx);
        admFnIdx.Should().BeGreaterThan(admRateIdx);
        admJwtIdx.Should().BeGreaterThan(admFnIdx);
        admAuthIdx.Should().BeGreaterThan(admJwtIdx);
    }

    [Fact]
    public void Every_NonNone_ErrorCodes_Member_Should_Have_Unique_NonEmpty_Display_Name()
    {
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var value in Enum.GetValues<ErrorCodes>())
        {
            if (value == ErrorCodes.None)
            {
                continue;
            }

            var member = typeof(ErrorCodes).GetField(value.ToString())!;
            var display = member.GetCustomAttribute<DisplayAttribute>();
            display.Should().NotBeNull($"ErrorCodes.{value} must declare a [Display(Name = \"...\")] attribute.");
            display!.Name.Should().NotBeNullOrWhiteSpace();
            seenNames.Add(display.Name!).Should().BeTrue($"Duplicate ErrorCodes display name '{display.Name}' on {value}.");
        }
    }

    [Fact]
    public async Task SubmissionInfrastructureCommandExtensions_Should_Dispatch_To_Command_Interface_Or_Legacy_Fallback()
    {
        var submissionId = Guid.CreateVersion7();

        var commandInfra = Substitute.For<ICommandSubmissionInfrastructure>();
        commandInfra.PromoteAsync(Arg.Any<PromoteSubmissionCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("/processed/cmd/payload.json"));

        var cmdResult = await ((ISubmissionInfrastructure)commandInfra).PromoteAsync(
            new PromoteSubmissionCommand(submissionId, "URN", "104521", "edc", 1, UpdateIdentifierIndex: true));
        cmdResult.IsSuccess.Should().BeTrue();
        cmdResult.Value.Should().Be("/processed/cmd/payload.json");
        await commandInfra.Received(1).PromoteAsync(Arg.Any<PromoteSubmissionCommand>(), Arg.Any<CancellationToken>());

        var legacyInfra = Substitute.For<ISubmissionInfrastructure>();
        legacyInfra.PromoteToProcessedAsync(submissionId, "URN", "104521", "edc", 1, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("/processed/legacy/payload.json"));

        var legacyResult = await legacyInfra.PromoteAsync(
            new PromoteSubmissionCommand(submissionId, "URN", "104521", "edc", 1));
        legacyResult.IsSuccess.Should().BeTrue();
        legacyResult.Value.Should().Be("/processed/legacy/payload.json");
    }

    [Fact]
    public void SubmissionRequestCache_Should_Store_And_Invalidate_Scoped_Entries_Independently_Of_ExecutionScope()
    {
        var cache = new SubmissionRequestCache();
        var session = SubmissionSession.Create("edc-survey", 1);
        var snapshot = new PrecomputedDraftSnapshot(session.SubmissionId, "{\"a\":1}", "{\"a\":1,\"b\":2}");

        cache.SetSession(session);
        cache.TryGetSession(session.SubmissionId, out var loadedSession).Should().BeTrue();
        loadedSession.Should().BeSameAs(session);

        cache.SetPrecomputedSnapshot(snapshot);
        cache.TryGetPrecomputedSnapshot(session.SubmissionId, "{\"a\":1}", out var merged).Should().BeTrue();
        merged.Should().Be("{\"a\":1,\"b\":2}");

        cache.ClearDraftCaches(session.SubmissionId);
        cache.TryGetPrecomputedSnapshot(session.SubmissionId, "{\"a\":1}", out _).Should().BeFalse();
    }

    [Fact]
    public async Task CreateSubmissionUseCase_With_IdempotencyKey_Should_Replay_Identical_Request_And_Reject_Mismatched_Fingerprint()
    {
        var now = new DateTimeOffset(2026, 12, 30, 14, 0, 0, TimeSpan.Zero);
        var fakeTime = new FixedTimeProvider(now);
        var meta = SchemaMetadata.CreateDraft("edc-survey", 1, "{}");
        meta.MarkValidated();
        meta.ScheduleActivation(now.AddMinutes(-10));
        var resolvedSchema = new ResolvedSchema(meta, JsonSchemaCompiler.Compile("{}"));

        var registry = Substitute.For<ISchemaRegistry>();
        registry.ResolveActiveSchemaAsync("edc-survey", now, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.CreateSessionAsync(Arg.Any<SubmissionSession>(), Arg.Any<CancellationToken>())
            .Returns(call => Result<Guid>.Success(call.Arg<SubmissionSession>().SubmissionId));

        var idemStore = new InMemoryIdempotencyStore();
        var actor = Substitute.For<IActorContext>();
        actor.IsAuthenticated.Returns(true);
        actor.OrganisationKey.Returns("so-idem");
        actor.ActorId.Returns("actor-idem");

        var sut = new CreateSubmissionUseCase(
            registry,
            infra,
            msOptions.Create(new ContractGroupOptions()),
            new CreateSubmissionUseCaseInstrumentation(NullLogger<CreateSubmissionUseCase>.Instance),
            actor,
            idemStore,
            fakeTime);

        var first = await sut.ExecuteAsync(new CreateSubmissionRequest("edc-survey", null, "idem-key-001"));
        first.IsSuccess.Should().BeTrue();

        // Identical retry replays cached submissionId without creating a second session
        var replay = await sut.ExecuteAsync(new CreateSubmissionRequest("edc-survey", null, "idem-key-001"));
        replay.IsSuccess.Should().BeTrue();
        replay.Value.SubmissionId.Should().Be(first.Value.SubmissionId);
        await infra.Received(1).CreateSessionAsync(Arg.Any<SubmissionSession>(), Arg.Any<CancellationToken>());

        // Reusing same key with different schema/version returns 409 IdempotencyKeyConflict
        var conflict = await sut.ExecuteAsync(new CreateSubmissionRequest("other-schema", 2, "idem-key-001"));
        conflict.IsFailure.Should().BeTrue();
        conflict.Error.Type.Should().Be(ErrorType.Conflict);
        conflict.Error.Code.Should().Be("Request.IdempotencyConflict");
    }

    [Fact]
    public async Task ProcessWorkflowOutboxUseCase_Should_Replay_Pending_Events_And_DeadLetter_Persistent_Failures()
    {
        var now = new DateTimeOffset(2026, 12, 30, 15, 0, 0, TimeSpan.Zero);
        var fakeTime = new FixedTimeProvider(now);
        var submissionId = Guid.CreateVersion7();

        var finalisedEvent = new SubmissionFinalisedEvent(submissionId, "edc-survey", 1, "submission", "/processed/p.json");
        var pendingOk = WorkflowOutboxEntry.CreatePending(
            WorkflowOutboxEventTypes.SubmissionFinalised,
            JsonSerializer.Serialize(finalisedEvent),
            now.AddMinutes(-1),
            submissionId);

        var pendingFailing = WorkflowOutboxEntry.CreatePending(
            WorkflowOutboxEventTypes.IdentifierIndexUpsert,
            JsonSerializer.Serialize(new IdentifierIndexUpsertOutboxPayload(
                "URN",
                "104521",
                new IdentifierIndexEntry(submissionId, "edc-survey", 1, SubmissionLifecycleState.Draft, now))),
            now.AddMinutes(-1),
            submissionId) with
        {
            AttemptCount = WorkflowOutboxEntry.DefaultMaxAttempts - 1
        };

        var outboxStore = Substitute.For<IWorkflowOutboxStore>();
        outboxStore.ListPendingAsync(now, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<WorkflowOutboxRecord>>.Success(
            [
                new WorkflowOutboxRecord(pendingOk, "\"e1\""),
                new WorkflowOutboxRecord(pendingFailing, "\"e2\"")
            ]));

        var updatedEntries = new List<WorkflowOutboxEntry>();
        outboxStore.UpdateAsync(Arg.Any<WorkflowOutboxEntry>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var updated = call.Arg<WorkflowOutboxEntry>();
                updatedEntries.Add(updated);
                return Result<WorkflowOutboxRecord>.Success(new WorkflowOutboxRecord(updated, "\"e-next\""));
            });

        var dispatcher = Substitute.For<IPipelineDispatcher>();
        dispatcher.DispatchEventAsync(Arg.Any<SubmissionFinalisedEvent>(), Arg.Any<CancellationToken>())
            .Returns(Result<PipelineDispatchReceipt>.Success(
                new PipelineDispatchReceipt(Guid.NewGuid(), "SubmissionFinalisedEvent", [])));

        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        indexRepo.UpsertEntryAsync("URN", "104521", Arg.Any<IdentifierIndexEntry>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Error.Failure(ErrorCodes.StorageUploadFailed, new { Message = "Simulated outage" })));

        var sut = new ProcessWorkflowOutboxUseCase(outboxStore, dispatcher, indexRepo, fakeTime);
        var result = await sut.ExecuteAsync(new ProcessWorkflowOutboxRequest());

        result.IsSuccess.Should().BeTrue();
        result.Value.EntriesInspected.Should().Be(2);
        result.Value.EntriesDispatched.Should().Be(1);
        result.Value.EntriesDeadLettered.Should().Be(1);
        result.Value.EntriesRetried.Should().Be(0);

        updatedEntries.Should().ContainSingle(e => e.EntryId == pendingOk.EntryId && e.Status == WorkflowOutboxStatus.Dispatched);
        updatedEntries.Should().ContainSingle(e => e.EntryId == pendingFailing.EntryId && e.Status == WorkflowOutboxStatus.DeadLettered);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class InMemoryIdempotencyStore : IIdempotencyStore
    {
        private readonly Dictionary<string, IdempotencyRecord> _records = new(StringComparer.Ordinal);

        public Task<Result<IdempotencyRecord?>> TryGetAsync(
            string scope,
            string ownerScopeKey,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
        {
            var key = $"{scope}:{ownerScopeKey}:{idempotencyKey}";
            _records.TryGetValue(key, out var rec);
            return Task.FromResult(Result<IdempotencyRecord?>.Success(rec));
        }

        public Task<Result> SaveAsync(
            string scope,
            string ownerScopeKey,
            string idempotencyKey,
            string requestFingerprint,
            string responseJson,
            TimeSpan ttl,
            CancellationToken cancellationToken = default)
        {
            var key = $"{scope}:{ownerScopeKey}:{idempotencyKey}";
            _records.TryAdd(key, new IdempotencyRecord(
                scope, key, requestFingerprint, responseJson, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.Add(ttl)));
            return Task.FromResult(Result.Success());
        }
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

        throw new DirectoryNotFoundException("Could not locate EstateDataCollection.slnx above test output directory.");
    }
}
