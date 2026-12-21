---
status: "accepted"
sub-status: "implemented"
date: 2026-12-15
decision-makers: ["Chris Kelly"]
---

# 31. Context-Item-Driven `WorkflowContext`, Typed `IWorkflowInfoState` Outcomes, and Lightweight Durable Workflow Bookmarks

## Context and Problem Statement

[ADR 0028](0028-standardised-workflow-step-base-runner-factory-and-context-items.md) standardised `WorkflowStepBase`, typed `IWorkflowContextItem` objects, and declarative `IBuiltInPipeline` definitions. However, as Estate Data Collection expands beyond JSON submission payloads to support binary file ingestion (`file-upload-preflight`), Defender malware triage (`file-clean-triage`, `file-malicious-triage`), and future asynchronous background services (CDE callbacks, QA engines), three limitations emerged in the core workflow engine:

1. **Payload Coupling on `WorkflowContext`:** `WorkflowContext` directly owns `ResolvedSchema Schema`, `string RawPayloadJson`, `SchemaValidationPolicy Policy`, `AmbientContext`, and `AmbientFixtures`, forcing non-payload pipelines either to invent fake JSON payloads/schemas or to accumulate nullable domain properties on the core context.
2. **Untyped Terminal States & Failure Classification:** `IWorkflowRunner.RunAsync` returns only `Result<PayloadValidationReport>`, offering no structured representation for completed-vs-failed-vs-suspended pipeline states or whether a failure is transient (retryable via Event Grid/queue) vs permanent (poison message).
3. **Resuming & Investigating Paused Async Workflows on Flex Consumption:** On serverless Azure Functions Flex Consumption (which scales to zero between HTTP and Event Grid invocations), a pipeline pausing while waiting for an external service (e.g. direct SAS upload + Microsoft Defender scan) needs an out-of-memory correlation record to know where to resume and to give support engineers visibility into stuck, timed-out, or failed async runs alongside Application Insights traces.

How should EDC evolve `WorkflowContext`, workflow execution results, and asynchronous suspension/resumption while staying lightweight and deterministic on Flex Consumption?

## Decision Drivers

* **Pure Context-Item Composition:** `WorkflowContext` should carry only pipeline-agnostic orchestration state and typed `IWorkflowContextItem` bags (with `IAsyncDisposable` cleanup for bounded streams/spools), with zero nullable domain properties leaking onto the core context.
* **Exhaustive Outcome Typing:** Callers should pattern-match on a closed `IWorkflowInfoState` hierarchy (`WorkflowCompletedInfo`, `WorkflowFailedInfo`, `WorkflowSuspendedInfo`) rather than inspecting disconnected nullable properties.
* **No Fragile Object-Graph Serialisation or Heavy Orchestrators:** Avoid serialising arbitrary C# memory graphs/streams across deployments (version-skew risk) and avoid external orchestration runtimes (Durable Functions / Temporal) on Flex Consumption ([ADR 0028](0028-standardised-workflow-step-base-runner-factory-and-context-items.md)).
* **Support Forensics & Application Insights Correlation:** Retain lightweight suspension bookmarks for 14–30 days via Azure Storage Lifecycle Management with W3C `TraceId` (`Activity.Current?.TraceId`) and `OriginExecutionId` links so support teams can diagnose patterns and jump straight to Application Insights exceptions.
* **100% Backwards Compatibility:** Existing submission payload pipelines, `PayloadValidationReport` callers, and tests must continue functioning without breaking changes.

## Considered Options

* **Option 1: Context-Item `WorkflowContext` + `IWorkflowInfoState` + Lightweight Durable `WorkflowSuspensionBookmark` Store (`IWorkflowBookmarkStore` + `IWorkflowContextRehydrator`)**
* **Option 2: Nullable `ResolvedSchema?` / `RawPayloadJson?` Properties on `WorkflowContext` + Domain-Only Event Routing Without Bookmark Store**
* **Option 3: Full Durable Checkpoint-Resume (Azure Durable Functions or Serialising Full `WorkflowContext` Object Graphs)**

## Decision Outcome

Chosen option: **"Option 1: Context-Item `WorkflowContext` + `IWorkflowInfoState` + Lightweight Durable `WorkflowSuspensionBookmark` Store (`IWorkflowBookmarkStore` + `IWorkflowContextRehydrator`)"**, because it finishes ADR 0028's context-item separation cleanly, enables true ETag-safe mid-pipeline resumption by rehydrating fresh domain state from storage, and doubles as a low-cost operational diagnostics ledger correlated with Application Insights.

### Key Architectural Decisions

1. **Pure Context-Item `WorkflowContext` (`SchemaContextItem`, `AmbientRuleContextItem`, `WorkflowContext.Create`):**
   - Extract `SchemaContextItem(ResolvedSchema, SchemaValidationPolicy)` and `AmbientRuleContextItem(AmbientContext, AmbientFixtures)` as `IWorkflowContextItem` implementations.
   - Add `WorkflowContext.Create(...)` for context-item-only pipelines alongside the existing payload constructor (which seeds the extracted items automatically and retains backwards-compatible facade accessors + `TryGetSchema`).
   - Implement `IAsyncDisposable` on `WorkflowContext` and `WorkflowExecutionResult` so disposable context items (such as bounded temporary file spools) are cleaned up deterministically via `await using`.

2. **Typed Discriminated Execution State (`IWorkflowInfoState` & `WorkflowExecutionResult`):**
   - `IWorkflowRunner.ExecuteAsync(...)` and `IPipelineDispatcher.RunDirectContextAsync(...)` / `RunDirectContextForEventAsync(...)` return `Result<WorkflowExecutionResult>` carrying a non-null `IWorkflowInfoState State`:
     - `WorkflowCompletedInfo` — `CompletedAtUtc`, `Duration`, `HasBlockingIssues`, `StepsExecuted`, `StepsSkipped`, `Summary`.
     - `WorkflowFailedInfo` — `FailedAtUtc`, `Error`, `FailedStepId`, `RuntimeAddress`, `IsTransient` (separating retryable infrastructure faults from permanent poison failures), `Summary`.
     - `WorkflowSuspendedInfo` — `SuspendedAtUtc`, `WaitingForEvent`, `CorrelationKey`, `SuspendedStepId`, `RuntimeAddress`, `ResumeAtStepId`, `EntityType`, `EntityRef`, `ExpiresAtUtc`, `Reason`, `Summary`.
   - `WorkflowExecutionResult.ToPayloadValidationReport()` preserves 100% compatibility for existing `RunAsync` / `RunDirectForEventAsync` callers.
   - Append `AwaitingExternal` to `SubmissionProcessOutcome` and `SubmissionAuditOutcomeStatus` (append-only, backwards compatible) and expose `ExecutionScope.RecordAwaitingExternal(...)` and `ExecutionScope.SetOriginExecutionId(...)`.

3. **Lightweight Durable Bookmark Store (`IWorkflowBookmarkStore` + `IWorkflowContextRehydrator`):**
   - When a step returns `WorkflowStepOutcome.Suspend(...)`, `PipelineDispatcher` persists a lightweight JSON `WorkflowSuspensionBookmark` (~400–500 bytes) to Core Blob Storage (`workflow-bookmarks/{pipelineName}/{correlationKey}.json`, configured via `Blob:Submission:WorkflowBookmarksContainerName`) with `NullWorkflowBookmarkStore` as the pure Null Object fallback ([ADR 0030](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)).
   - Bookmarks store **routing, entity-reference, and trace metadata only** (`OriginExecutionId`, `OriginTraceId`, `ResumedExecutionId`, `ResumedTraceId`, `PipelineName`, `SuspendedAtStepId`, `ResumeAtStepId`, `WaitingForEvent`, `CorrelationKey`, `EntityType`, `EntityRef`, `Status`, `ExpiresAtUtc`, `FailureSummary`) — never serialised C# object graphs.
   - `IPipelineDispatcher.ResumeAsync(pipelineName, correlationKey, resumeEvent)` loads the bookmark with Blob `ETag` (`IfMatch`), rejects expired bookmarks (marking them `TimedOut`), rehydrates fresh domain state via `IWorkflowContextRehydrator`, runs `WorkflowRunner.ExecuteAsync` starting at `ResumeAtStepId`, and transitions the bookmark to `Resumed` / `Failed` / `Suspended`.
   - Completed, timed-out, cancelled, and failed bookmarks are **retained** for 14–30 days via Azure Storage Lifecycle Management so support teams can investigate operational failure patterns and jump directly to Application Insights via `OriginTraceId` / `ResumedTraceId`.

4. **Declarative Continuation Metadata & Pipeline Domains:**
   - Add `WorkflowPipelineDomain` (`SubmissionPayload`, `FileIngestion`, `FileTriage`, `SchemaGovernance`, `General`) and optional `IReadOnlyList<WorkflowContinuationBinding>? Continuations` to `IBuiltInPipeline`, `WorkflowDefinition`, and the `/manage/workflows` catalog.

### Consequences

* Good, because `WorkflowContext` never accumulates nullable properties as new domains (file management, QA, CDE jobs) adopt the workflow engine.
* Good, because `IWorkflowInfoState` gives callers compile-time exhaustive pattern matching over completed, failed (`IsTransient`), and suspended executions.
* Good, because lightweight JSON bookmarks survive deployments cleanly, prevent duplicate resume races via Blob `ETag`, and provide an immediate support forensics trail linked to Application Insights.
* Neutral, because linear mid-pipeline resumption requires implementing a small `IWorkflowContextRehydrator` for each resumable domain entity type.
* Bad, because adding the `workflow-bookmarks` container adds one extra Core storage container and Storage Lifecycle Management rule to provision per environment.

### Confirmation

Compliance is verified via:
- Unit tests for `WorkflowContext.Create`, `SchemaContextItem`, `AmbientRuleContextItem`, `IAsyncDisposable` cleanup, `WorkflowCompletedInfo` / `WorkflowFailedInfo` (`IsTransient`) / `WorkflowSuspendedInfo` pattern matching, and `ToPayloadValidationReport()`.
- Unit tests for `NullWorkflowBookmarkStore`, `BlobWorkflowBookmarkStore` (path resolution, metadata tags, `IfNoneMatch` / `IfMatch` concurrency conflict handling), and `PipelineDispatcher.ResumeAsync` (suspension persistence, `ResumeAtStepId` fast-forwarding, expiry → `TimedOut`, `OriginExecutionId` & W3C `TraceId` propagation, and duplicate-resume rejection).
- Architecture DI tests verifying `ValidateOnBuild` / `ValidateScopes` pass across both Public and Admin hosts.

## More Information

* Extends: [ADR 0028: Standardised WorkflowStepBase, Runner Factory, Typed Context Items, Runtime Addresses, and Layered Default-Off Switches](0028-standardised-workflow-step-base-runner-factory-and-context-items.md)
* Paired with: [ADR 0032: Workflow Step Governance Tiers, Monotonic Policy Ceilings, and Dual-Gate Enforcement](0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md)
* Related: [ADR 0023](0023-dual-storage-file-management-and-defender-triage.md), [ADR 0024](0024-strict-domain-enums-and-typed-node-boundaries.md), [ADR 0027](0027-decorator-based-submission-audit-trail.md), [ADR 0030](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)
