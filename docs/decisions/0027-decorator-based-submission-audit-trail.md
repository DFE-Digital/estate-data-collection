---
status: "accepted"
sub-status: "implemented"
date: 2026-12-10
decision-makers: ["Chris Kelly"]
---

# 27. Decorator-Based Submission Execution Audit Trail in Blob Storage

## Context and Problem Statement

ADR 0005 established source-generated structured logging and OpenTelemetry distributed tracing across EDC. While operational telemetry is ideal for real-time monitoring and incident diagnosis, DfE estate collection governance also requires a durable, immutable, per-submission **audit trail** that operators can inspect directly in the Admin UI (`SubmissionDetailPage`) and retain alongside promoted submission bundles — recording *who* (`IActorContext`) performed each lifecycle action (`CreateSubmission`, `UpdateSubmission`, `FinaliseSubmission`), *which* schema version and establishment identifier were involved, *what* validation errors or step outcomes occurred, and the resulting HTTP and audit outcome status (`Succeeded`, `Rejected`, `Failed`).

Embedding audit-writing calls manually inside every submission use case duplicates boilerplate, risks inconsistent coverage on early validation/error returns, and couples domain use-case logic to persistence concerns. Conversely, relying solely on Application Insights / OpenTelemetry log retention decouples audit evidence from the submission's storage lifecycle and prevents self-contained processed bundles.

How should immutable submission audit records be captured, correlated with OpenTelemetry traces, and persisted?

## Decision Drivers

* **Zero Boilerplate in Use Cases (Separation of Concerns):** Submission use cases should focus on business orchestration and report contextual facts (schema, identifier, validation errors, outcome) without manually managing audit storage or try/catch audit persistence on every exit path.
* **Complete Coverage of Success, Rejection, and Failure Paths:** Both successful operations and rejected/failed attempts (e.g. schema contract violations, malformed JSON, missing sessions) must be audited consistently.
* **Immutable Append-Only Storage Co-Located with Submissions:** Audit entries must be write-once (`IfNoneMatch = ETag.All`) and mirrored into the promoted `processed` bundle on finalisation so processed submissions are self-contained.
* **Unified Correlation with Telemetry & Actor Identity:** Each audit entry should capture the active `IActorContext`, OpenTelemetry trace/span correlation, and ordered step execution records from the same execution scope.

## Considered Options

* **Option 1: Scrutor `IUseCase<,>` Audit Decorator (`SubmissionUseCaseAuditDecorator`) + Ambient `SubmissionExecutionScope` + Append-Only `BlobSubmissionAuditStore`**
* **Option 2: Inline Audit Persistence Calls Inside Every Submission Use Case**
* **Option 3: Rely Solely on OpenTelemetry / Application Insights Logs (No Blob Audit Store)**
* **Option 4: Dedicated Relational Audit Table (Azure SQL / Cosmos DB)**

## Decision Outcome

Chosen option: **"Option 1: Scrutor `IUseCase<,>` Audit Decorator + Ambient `SubmissionExecutionScope` + Append-Only `BlobSubmissionAuditStore`"**:

1. **Opt-In Request Markers (`IAuditedSubmissionRequest`, `ITracedExecutionRequest`) & Scrutor Decoration:**
   - Submission write requests implement `IAuditedSubmissionRequest` (exposing `AuditActionName` and `InitialSubmissionId`); non-submission requests may implement `ITracedExecutionRequest`.
   - [`DependencyInjection.AddApplication`](../../src/EstateDataCollection.Application/DependencyInjection.cs) registers `services.Decorate(typeof(IUseCase<,>), typeof(ExecutionScopeDecorator<,>))` via Scrutor.
   - [`ExecutionScopeDecorator<TResult, TRequest>`](../../src/EstateDataCollection.Application/Execution/ExecutionScopeDecorator.cs) passes non-traced use cases straight through with zero overhead, wraps traced/audited requests in an ambient [`ExecutionScope`](../../src/EstateDataCollection.Application/Execution/ExecutionScope.cs), and delegates durable persistence to matching [`IExecutionAuditSink`](../../src/EstateDataCollection.Application/Execution/IExecutionAuditSink.cs) implementations (such as [`SubmissionExecutionAuditSink`](../../src/EstateDataCollection.Application/UseCases/Submissions/Audit/SubmissionExecutionAuditSink.cs)).
2. **Pipeline-Agnostic Ambient Execution Scope (`ExecutionScope`):**
   - Captures the ambient `IActorContext`, starts the root OpenTelemetry span (`edc.execution.process.*` metrics via `ProcessExecutionInstrumentation`), retains `SubmissionId` when running submission flows while accepting arbitrary run-specific `Context` metadata (`schema.name`, `schema.version`, `fixture.id`, etc.) propagated onto spans and logs, and collects step-level traces emitted during `WorkflowRunner` execution.
   - On completion, `SubmissionExecutionAuditSink` persists either a success or error submission audit entry centrally — guaranteeing consistent audit capture across every `Result.Success` and `Result.Failure` path while allowing non-submission pipelines to reuse `ExecutionScope` without submission coupling.
3. **Immutable Append-Only Blob Persistence & Processed Bundle Mirroring (`BlobSubmissionAuditStore`):**
   - [`BlobSubmissionAuditStore`](../../src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionAuditStore.cs) writes each `SubmissionAuditEntry` as a timestamp- and event-ID-keyed JSON blob under the submission's `payloads` prefix with `Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }` to enforce immutability and prevent silent overwrites, alongside searchable blob metadata (`submission_id`, `event_id`, `action`, `outcome_status`, `http_status`, `schema_name`, `schema_version`, `timestamp_utc`).
   - Post-promotion audit entries (such as `FinaliseSubmission` `Succeeded`, recorded after `PromoteToProcessedAsync` returns) are automatically mirrored into the promoted `processed` bundle so the final archived submission carries its complete chronological audit history.
   - Surfaced directly in the Admin UI via `GetSubmissionDetailUseCase` and `BlobSubmissionQueryRepository`.

### Consequences

* Good, because new audited submission operations automatically receive consistent OpenTelemetry tracing, actor attribution, and immutable audit persistence simply by implementing `IAuditedSubmissionRequest`.
* Good, because audit records remain self-contained within the pure Blob Storage architecture (ADR 0003 & ADR 0013) with no additional database infrastructure.
* Good, because `IfNoneMatch = ETag.All` guarantees append-only immutability and protects against accidental overwrites.
* Bad, because `SubmissionExecutionScope` relies on `AsyncLocal` ambient context, meaning unit tests that construct use cases directly without the decorator must account for optional audit store injection (addressed via dedicated decorator and DI tests).

### Confirmation

Compliance is confirmed via:
- Unit tests in [`SubmissionAuditCreateAndUpdateTests.cs`](../../test/EstateDataCollection.Tests.Unit/UseCases/SubmissionAuditCreateAndUpdateTests.cs), [`SubmissionAuditFinaliseAndDiTests.cs`](../../test/EstateDataCollection.Tests.Unit/UseCases/SubmissionAuditFinaliseAndDiTests.cs), [`SubmissionExecutionScopeTelemetryTests.cs`](../../test/EstateDataCollection.Tests.Unit/UseCases/SubmissionExecutionScopeTelemetryTests.cs), and [`BlobSubmissionAuditStoreTests.cs`](../../test/EstateDataCollection.Tests.Unit/Infrastructure/BlobSubmissionAuditStoreTests.cs).
- End-to-end Azurite integration tests in [`SubmissionAuditTrailIntegrationTests.cs`](../../test/EstateDataCollection.Tests.Integration/Public/SubmissionAuditTrailIntegrationTests.cs) verifying append-only persistence, chronological ordering, and mirroring into processed bundles.

## More Information

Artifacts:
* [`src/EstateDataCollection.Application/Execution/ExecutionScopeDecorator.cs`](../../src/EstateDataCollection.Application/Execution/ExecutionScopeDecorator.cs)
* [`src/EstateDataCollection.Application/Execution/ExecutionScope.cs`](../../src/EstateDataCollection.Application/Execution/ExecutionScope.cs)
* [`src/EstateDataCollection.Application/UseCases/Submissions/Audit/SubmissionExecutionAuditSink.cs`](../../src/EstateDataCollection.Application/UseCases/Submissions/Audit/SubmissionExecutionAuditSink.cs)
* [`src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionAuditStore.cs`](../../src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionAuditStore.cs)
* [`src/EstateDataCollection.Domain/Submission/SubmissionAuditEntry.cs`](../../src/EstateDataCollection.Domain/Submission/SubmissionAuditEntry.cs)

Related ADRs:
* [ADR 0001: Clean Architecture & Generic Use Case Pattern](0001-clean-architecture-and-use-cases.md)
* [ADR 0003: Multi-Container Blob Storage Landing Zone](0003-multi-container-blob-storage-landing-zone.md)
* [ADR 0005: Source-Generated Instrumentation and OpenTelemetry](0005-source-generated-instrumentation-and-opentelemetry.md)
* [ADR 0011: Architectural Marker Interfaces and Assembly-Anchored Scrutor Scanning](0011-architectural-marker-interfaces-and-assembly-scanning.md)
* [ADR 0025: Fail-Closed Authentication Hardening, Entra ID / Easy Auth Boundaries, Local Emulation, and Actor Context](0025-authentication-hardening-easyauth-and-actor-context.md)
