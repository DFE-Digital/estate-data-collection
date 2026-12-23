# File Management, Composable File Pipelines & Workflow Governance — Master Implementation Plan

> **Governing ADRs (Accepted & Implemented):** [ADR 0010](../decisions/0010-direct-to-storage-landing-zone-and-user-delegation-sas.md), [ADR 0023](../decisions/0023-dual-storage-file-management-and-defender-triage.md), [ADR 0024](../decisions/0024-strict-domain-enums-and-typed-node-boundaries.md), [ADR 0025](../decisions/0025-authentication-hardening-easyauth-and-actor-context.md), [ADR 0026](../decisions/0026-composable-validation-workflow-and-contract-consistency.md), [ADR 0027](../decisions/0027-decorator-based-submission-audit-trail.md), [ADR 0028](../decisions/0028-standardised-workflow-step-base-runner-factory-and-context-items.md), [ADR 0029](../decisions/0029-contract-groups-semver-update-policies-and-analyser-profiles.md), [ADR 0030](../decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md), [ADR 0031](../decisions/0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), [ADR 0032](../decisions/0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md), and [ADR 0033](../decisions/0033-consolidated-file-configuration-composable-file-pipelines-and-oss-inspection.md).
>
> **Status:** Phases 0–2 Implemented (Ready for Review); Phase 3 Scoped
> **Last Updated:** 2026-12-21

---

## 1. Executive Summary & Governing Principles

This master plan details the end-to-end architecture and phased delivery of binary file attachment management for Estate Data Collection (EDC), built on a hardened, context-item-driven, governance-enforced evolution of EDC's composable workflow engine.

### Governing Principles
1. **Dual Storage Account Isolation:** Untrusted external uploads land on a dedicated **Landing Storage Account** (public HTTPS ingress for Entra User Delegation SAS `PUT`, Shared Key access disabled, Microsoft Defender for Storage On-Upload Scanning enabled). Clean, validated binaries move into the **Core Storage Account** (Private Endpoint only). Unsafe binaries never touch Core Storage.
2. **Public-Owned Lifecycle, Read-Only Admin Monitoring:** All file HTTP endpoints, the keyed `Landing` `BlobServiceClient`, SAS minting, and Event Grid triage triggers live strictly in `EstateDataCollection.AzureFunctions.Public`. `EstateDataCollection.AzureFunctions.Admin` holds **no** Landing Storage configuration, DI registrations, or RBAC permissions and exposes **no** file mutation endpoints — it provides read-only visibility only.
3. **Permanent File Envelopes, ETag Concurrency & Unconditional Unsafe Cleanup:** Initiating an upload immediately creates a permanent `SubmissionFileEnvelope` (UUIDv7 `fileId`). Replacement uploads always receive a brand-new `fileId`. Envelope updates use Blob `ETag` optimistic concurrency (`IfMatch`). Clean triage pins its Landing download to Defender's scanned `eTag` (`IfMatch = scannedETag`) to eliminate SAS overwrite (TOCTOU) attacks. Untrusted binaries are **always** deleted from `landing`; optional forensic quarantine copying runs **only** when `Blob:Landing:QuarantineContainerName` is explicitly configured in `LandingBlobStorageOptions`.
4. **Zero Unsafe Disclosure:** Raw Defender malware names, quarantine paths, and internal storage blob paths are **never** returned to Public API callers.
5. **Universal Submission Auditing & Full Processed-Bundle Parity:** Every file HTTP request and Event Grid triage event executes through `IAuditedSubmissionRequest` / `ExecutionScopeDecorator<TResult, TRequest>` / `ExecutionScope` / `SubmissionExecutionAuditSink` (with `TriggerKind` supporting `ExecutionTriggerKind.Event` and `OriginExecutionId` linking suspended uploads to triage continuations). Every persisted audit entry for a finalised submission — including post-finalisation audited reads — automatically mirrors into `processed/{bundlePrefix}audit/` via `BlobSubmissionAuditStore.TryMirrorToProcessedBundleAsync`.
6. **Composable Pipelines, Pure Context Items, Durable Bookmarks & Enforced Step Governance:** `WorkflowContext` holds pipeline-agnostic state and typed `IWorkflowContextItem` bags, returns exhaustive typed `IWorkflowInfoState` outcomes (`WorkflowCompletedInfo`, `WorkflowFailedInfo`, `WorkflowSuspendedInfo`), persists lightweight routing/diagnostic bookmarks (`IWorkflowBookmarkStore` with 14–30 day retention for support forensics & App Insights correlation), and enforces a 4-tier `WorkflowStepGovernanceTier` + monotonic "tighten-only" ceilings at **both** static contract verification and runtime execution so schemas can never disable or narrow security/protected steps.
7. **Consolidated Configuration, Common Coordinator Patterns & Pure Null Objects:** Configuration collapses into 1 unified `FileManagementOptions` (`Files`) + 1 Public-only `LandingBlobStorageOptions` (`Blob:Landing` + `EDC_LANDING_STORAGE_BLOB_ENDPOINT`, validated via `IRuntimeOptionsValidator` with `ValidateOnStart => false` failing closed with HTTP `503`) + 2 container properties (`OrganisationsContainerName`, `WorkflowBookmarksContainerName`) on existing `Blob:Submission`. File format validation (`IFileValidator` + `FileValidatorCoordinator`) and metadata inspection (`IFileInspector` + `FileInspectorCoordinator`) mirror the repo's existing `IQualityRuleEngine` + `QualityRuleCoordinator` pattern. Unconfigured providers fall back to pure Null Objects ([ADR 0030](../decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)).
8. **Zero Commercial Licensing Requirements:** All third-party file inspection libraries must use permissive OSI licenses (MIT, Apache-2.0, BSD-3-Clause) with zero commercial or split-license obligations (explicitly excluding `SixLabors.ImageSharp` v3+ and native C/C++ graphics parsers).

---

## 2. Phase 0 — Platform Workflow Engine Foundation (Planned ADRs 0031 & 0032)

> Phase 0 upgrades EDC's shared workflow engine so payload pipelines, file pipelines, and future non-submission pipelines share one clean, governance-enforced runtime. Can land in its own PR or as clean leading commits ahead of Phase 1.

### 2.1 Pure Context-Item `WorkflowContext`, `IWorkflowInfoState` & Declarative Async Suspension (ADR 0031)

#### A. Thin Pipeline-Agnostic `WorkflowContext`
Complete [ADR 0028](../decisions/0028-standardised-workflow-step-base-runner-factory-and-context-items.md)'s separation so `WorkflowContext` carries zero domain-specific nullable bloat:
- **Core `WorkflowContext`:** Holds `PipelineName`, `OperationKind`, `ErrorPolicy`, `Options`, `GroupProfile`, `ScopeContext`, typed `IWorkflowContextItem` bag (`SetItem<T>`, `TryGetItem<T>`, `GetItem<T>`, `GetRequiredItem<T>`), `AllIssues`, `EngineTraces`, `StepOutcomes`, `StepDurations`, `StartedTimestamp`, `CompletedTimestamp`, `EffectiveFailOnMinimumSeverity`, and `IAsyncDisposable` cleanup of disposable context items inside `WorkflowRunner`'s `finally` block.
- **Extracted & New `IWorkflowContextItem` Types:**
  - *Existing:* `PayloadContextItem`, `SubmissionFlowContextItem`, `IdentifierContextItem`, `PayloadEntitiesContextItem`, `CdeViewResultsContextItem`.
  - *Extracted:* `SchemaContextItem(ResolvedSchema Schema, SchemaValidationPolicy Policy, SchemaFilePolicy? FilePolicy)`, `AmbientRuleContextItem(Dictionary<string, JsonNode?> AmbientContext, IReadOnlyDictionary<string, JsonNode?>? AmbientFixtures)`.
  - *New (File Management):* `FileUploadPreflightContextItem`, `FileTriageContextItem : IWorkflowContextItem, IAsyncDisposable`, `SubmissionFilesContextItem`.
- **Backwards Compatibility:** Existing `WorkflowContext(operationKind, schema, rawPayloadJson, ...)` constructor automatically seeds `SchemaContextItem`, `PayloadContextItem`, `SubmissionFlowContextItem`, and `AmbientRuleContextItem`; existing properties (`Schema`, `RawPayloadJson`, `Policy`, `AmbientContext`) remain as thin facade accessors so existing payload steps and tests require zero breaking churn. New non-payload pipelines use `WorkflowContext.Create(pipelineName, operationKind, errorPolicy, options, groupProfile, scopeContext, items[])`.

#### B. Typed Discriminated Execution State (`IWorkflowInfoState`)
Add `WorkflowExecutionResult` returned by `IPipelineDispatcher.RunDirectContextForEventAsync(...)` (existing `RunDirectForEventAsync(...)` continues projecting `PayloadValidationReport` unchanged), carrying a non-null **`IWorkflowInfoState State`**:
- **`IWorkflowInfoState`** base contract: `WorkflowRunStatus Status { get; }` (`Completed | Failed | Suspended`), `DateTimeOffset OccurredAtUtc { get; }`, `string? Summary { get; }`.
- **`WorkflowCompletedInfo : IWorkflowInfoState`** — `CompletedAtUtc`, `Duration`, `HasBlockingIssues`, `StepsExecuted`, `StepsSkipped`, `Summary`.
- **`WorkflowFailedInfo : IWorkflowInfoState`** — `FailedAtUtc`, `Error`, `FailedStepId`, `RuntimeAddress`, **`bool IsTransient`** (enabling Event Grid/queue handlers to distinguish retryable transient infra errors from terminal permanent file errors), `Summary`.
- **`WorkflowSuspendedInfo : IWorkflowInfoState`** — `SuspendedAtUtc`, `WaitingForEvent`, `CorrelationKey`, `SuspendedStepId`, `RuntimeAddress`, `ExpiresAtUtc`, `Reason`, `Summary`.

#### C. Lightweight Durable Workflow Bookmarks & Support Forensics (Option 2B)
- **`WorkflowStepOutcome.Suspend(waitingForEvent, correlationKey, resumeAtStepId?, expiresAtUtc?, reason?)`:** Halts pipeline execution cleanly (`HaltPipeline = true`) **without** serialising C# memory graphs or open streams (zero DLL version-skew risk, zero Durable Functions overhead, Flex Consumption scales cleanly to zero).
- **Lightweight Bookmark Store (`IWorkflowBookmarkStore` / `BlobWorkflowBookmarkStore` + `NullWorkflowBookmarkStore` fallback per ADR 0030):**
  - Persists a tiny (~400–500 byte) JSON `WorkflowSuspensionBookmark` into Core `workflow-bookmarks/{pipelineName}/{correlationKey}.json` containing **routing & diagnostic metadata only**: `BookmarkVersion`, `OriginExecutionId`, `OriginTraceId` (W3C `Activity.Current?.TraceId` for direct **Application Insights** correlation), `PipelineName`, `SuspendedAtStepId`, `ResumeAtStepId` *(optional for linear mid-pipeline resume)*, `WaitingForEvent`, `CorrelationKey`, `EntityType`, `EntityRef`, `SuspendedAtUtc`, `ExpiresAtUtc`, `Status` (`Suspended | Resumed | TimedOut | Cancelled | Failed`), `ResumedExecutionId`, `ResumedTraceId`, `CompletedAtUtc`, `FailureSummary`, and `ScopeContext`.
  - Stamps lightweight blob metadata (`bookmark_status`, `pipeline_name`, `waiting_for_event`, `expires_at_utc`) for O(1) operational listing/filtering.
  - Guarded by Blob `ETag` (`IfMatch`) on state transitions so duplicate Event Grid deliveries can never resume the same bookmark twice.
  - **14–30 Day Support Retention (Never Hard-Deleted on Resume):** Bookmarks remain in `workflow-bookmarks/` and are auto-expired via Azure Storage Lifecycle Management (14–30 days), giving support engineers an immediately queryable ledger of paused, resumed, timed-out, and failed async runs with `TraceId` links straight into Application Insights.
- **Rehydration & Resume (`IWorkflowContextRehydrator` + `IPipelineDispatcher.ResumeAsync`):**
  - For linear mid-pipeline resume: `ResumeAsync(waitingForEvent, correlationKey, externalPayload)` loads the bookmark (`IfMatch`), calls the registered `IWorkflowContextRehydrator` for `EntityType` to load fresh domain state from storage (respecting `Deleted`/`Expired`), starts `WorkflowRunner` at `ResumeAtStepId`, and marks the bookmark `Resumed`.
  - For branching event continuations (like Defender's `Clean` / `Malicious` / `ScanFailed` verdicts): `HandleFileScanVerdictUseCase` transitions the `file-upload-preflight` bookmark `Suspended → Resumed` (recording `ResumedExecutionId`, `ResumedTraceId`, and verdict branch) and executes the matching triage pipeline with `execution.origin_id = OriginExecutionId`.
- Records `SubmissionProcessOutcome.AwaitingExternal` (append-only enum value preserving existing numeric values, with dedicated badge styling in Admin UI `SubmissionDetailViewModel`) in `ExecutionScope` and `SubmissionAuditEntry`, and exposes declarative `WorkflowDefinition.Continuations` in `/manage/workflows`.

---

### 2.2 Workflow Step Governance Tiers & Dual-Gate Enforcement (ADR 0032)

#### A. Four-Tier `WorkflowStepGovernanceTier` on `WorkflowStepBase`
Every step declares its governance tier in code (`public virtual WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SchemaConfigurable;`):

| Tier | Who Can Toggle On/Off | Can Schema Disable OR Narrow `Operations`? | Built-In Steps |
| :--- | :--- | :---: | :--- |
| **`SecurityInvariant`** | **Immutable (Always On when bound)** | **Never** (neither `Enabled` nor `Operations` may restrict it at any layer) | `file-stream-integrity`, `file-landing-cleanup` |
| **`PlatformGoverned`** | **Platform operators only** (`Validation:WorkflowStepDefaults` → `ContractGroupProfile.StepDefaults`) | **Never** (schema disable or `Operations` narrowing rejected statically & ignored fail-closed at runtime) | `file-content-validation`, `file-malicious-quarantine`, `org-security-flag-recording` |
| **`GroupGoverned`** | **Instance & Contract Group** (`ContractGroupProfile.StepDefaults`) | **Only if Contract Group sets `AllowSchemaOptOut = true`** (default `false` for `submission`; internal groups like `qa-ingest` still disable `identifier-extraction` via `ContractGroupProfile.StepDefaults`) | `json-schema`, `identifier-extraction`, `quality-rules` |
| **`SchemaConfigurable`** | Full layered precedence (Step default → Instance → Group → Schema policy → Schema `workflow.steps`) | Yes | `payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`, `submission-files-enrichment`, `file-metadata-inspection`, future `file-lossless-optimisation` |

#### B. Monotonic Policy Ceilings ("Schemas Can Only Tighten, Never Weaken")
- **Step enablement & `Operations`:** Protected tiers (`SecurityInvariant`, `PlatformGoverned`, and `GroupGoverned` without opt-out) cannot be disabled **or** narrowed via `WorkflowStepPolicy.Operations` (closing the `operations: ["SchemaVerify"]` bypass).
- **Allowed file types:** Schema `AllowedExtensions` must be a strict subset of platform `Files:AllowedFileTypes` and can never permit `AlwaysDenied` types.
- **Limits:** `effectiveLimit = Math.Min(schemaLimit ?? platformCeiling, platformCeiling)` across `MaxFileSizeMb`, `MaxSubmissionTotalSizeMb`, `MaxFilesPerSubmission`, and `MaxOfficeZipEntries`.
- **Rejected-file finalisation posture:** Schemas may tighten (`AllowAutoDeleted` → `BlockUntilDismissed`), never weaken below platform floor.
- **PII / GPS extraction:** Dual opt-in **AND** gate (`Files:AllowGpsMetadataExtraction == true && SchemaFilePolicy.ExtractGpsCoordinates == true`; both default `false`).
- **Pipeline ownership:** Triggers own pipelines; schemas can never select, skip, or reorder pipelines ([ADR 0029](../decisions/0029-contract-groups-semver-update-policies-and-analyser-profiles.md)).

#### C. Defence-in-Depth Enforcement & Admin Visibility
1. **Startup Integrity Validation (`BuiltInWorkflowDefinitionProvider` + Architecture Tests):** Asserts every bound step supports the pipeline's `OperationKind`, every `SecurityInvariant` binding has `Enabled = true` and `Required = true`, and no duplicate `Direct` triggers conflict.
2. **Static Gate (`ContractConsistencyAnalyser` — Non-Downgradable `GovernancePolicyViolations` Check):** Always `AnalyserCheckSeverity.Error` (cannot be turned `Off` in `ContractAnalyserProfile`). Rejects attempts to disable or narrow `Operations` on protected steps, unknown step IDs in `SchemaValidationPolicy.Steps`, schema `FilePolicy` limits exceeding platform ceilings, disallowed extensions, or `ExtractGpsCoordinates = true` when forbidden by platform. Flags quality rules referencing `ambient.files.*.extractedMetadata.*` while `file-metadata-inspection` is disabled.
3. **Runtime Fail-Closed Gate (`WorkflowStepActivationResolver` + `WorkflowStepBase.CanRun`):** Re-enforces `WorkflowStepGovernanceTier` clamps at execution time (protecting against legacy or out-of-band `.meta.json` blobs), emitting structured warning telemetry (`WorkflowStepGovernanceOverrideBlocked`).
4. **Catalog Visibility (`GET /api/workflows` & `/manage/workflows`):** Group pipelines by **`WorkflowPipelineDomain`** (`SubmissionPayload`, `FileIngestion`, `FileTriage`), list registered `IFileValidator` and `IFileInspector` plugins alongside `IQualityRuleEngine`s, and display each step's **Governance Tier badge** (`Node<WorkflowStepGovernanceTier>`) and async continuation links.

---

## 3. Target Architecture, Storage Layout & Ordered Promotion

```mermaid
flowchart TD
    SO["M2M Surveyor System (SO)"] -->|"1. POST /api/submissions/{id}/files"| PUB["AzureFunctions.Public (Flex Consumption)"]
    PUB -->|"2. Pipeline: file-upload-preflight\n(Policy, Quota/Cap, Permanent Envelope, SAS -> Suspend)"| CORE_META[("Core: payloads/{subId}/files/meta/{fileId}.json")]
    PUB -->|"3. Mint 15m User Delegation SAS (Create|Write)"| LAND_KEY["Landing Storage: GetUserDelegationKey"]
    PUB -->|"4. Audit InitFileUpload (Outcome=AwaitingExternal, OriginId=X)"| CORE_AUD[("Core: payloads/{subId}/audit/{ts}_{id}.json")]
    PUB -->|"5. 202 Accepted + fileId + uploadUrl + Location + Retry-After"| SO

    SO -->|"6. Direct HTTPS PUT (Block Blob / staged blocks)"| LAND[("Landing: landing/{subId}/{fileId}")]
    LAND -->|"7a. BlobCreated -> MarkFileScanningEvent"| PUB_EV["Event Grid Triggers (AzureFunctions.Public)"]
    LAND -->|"7b. On-Upload Scan"| DEF["Microsoft Defender for Storage"]
    DEF -->|"8. Microsoft.Security.MalwareScanningResult (data.eTag)"| EG["Event Grid Custom Topic"]
    EG --> PUB_EV

    PUB_EV -->|"Malicious -> Pipeline: file-malicious-triage (OriginId=X)\n1. Quarantine (ONLY if QuarantineContainerName set; CopySourceAuth)\n2. Unconditional landing delete (SecurityInvariant)\n3. Append org security flag + ETag summary"| QUAR[("Landing: quarantine/{orgKey}/{subId}/{fileId} [Optional]")]
    PUB_EV --> SO_FLAG[("Core: organisations/security-flags/{orgKey}/{ts}_{id}.json")]

    PUB_EV -->|"Clean -> Pipeline: file-clean-triage (OriginId=X)\n1. file-stream-integrity (SecurityInvariant: IfMatch=scannedETag, size, SHA-256)\n2. file-content-validation (PlatformGoverned -> FileValidatorCoordinator / IFileValidator[])\n3. file-metadata-inspection (SchemaConfigurable, Default: Off -> FileInspectorCoordinator / IFileInspector[])"| CORE_BIN[("Core: payloads/{subId}/files/content/{fileId}")]
    PUB_EV -->|"Commit Core + delete landing + ETag update envelope + DispatchEvent(FileTriagedEvent)"| CORE_META
    PUB_EV -->|"Audit every event (mirrors to processed/.../audit/ once finalised)"| CORE_AUD

    PUB -->|"POST /finalise: files/* -> manifest.json -> audit/* -> session.json -> payload.json LAST"| PROC[("Core: processed/{partition}/schema={name}/v={v}/{submissionId}/")]

    ADMIN["AzureFunctions.Admin (Read-Only Monitoring, No Landing RBAC)"] -.->|"Read envelopes, audit & security flags"| CORE_META
    ADMIN -.-> CORE_AUD
    ADMIN -.-> SO_FLAG
```

### Hosting Strategy (Option A with Clean Seam to Option B)
- **MVP Host (`AzureFunctions.Public`):** Hosts all Public file HTTP routes, Public-only keyed `Landing` `BlobServiceClient`, SAS minting, and Event Grid triggers (`MarkFileScanningEvent`, `ProcessFileScanVerdictEvent`) gated by `Files:EnableEventGridTriggers`.
- **Future Host Split Seam (Option B):** All triage pipelines and steps live in `Application` and `Infrastructure`. Splitting into a dedicated `AzureFunctions.FileWorker` later moves only the two thin `FunctionEventBase` trigger classes with zero domain/pipeline refactoring.

### 3.1 Landing Storage Account (New — Public HTTPS Ingress, Shared Key Disabled, Defender Enabled)
| Container | Path Pattern | Purpose & Hardening Rules |
| :--- | :--- | :--- |
| `landing` | `{submissionId}/{fileId}` | Ephemeral direct-upload dropzone. Defender scans on upload. Clean downloads pin **`IfMatch = new ETag(defenderEvent.ETag)`** (closing SAS overwrite TOCTOU attacks). Rogue late `BlobCreated` events targeting an already-terminal `fileId` delete the rogue blob immediately. App always deletes after triage; Storage lifecycle rule auto-deletes orphans > 24h. |
| `quarantine` *(Optional — IOption-Gated)* | `{orgKey}/{submissionId}/{fileId}` | Optional forensic isolation for `Malicious` verdicts (excluded from Defender re-scan). **Runs ONLY when `Blob:Landing:QuarantineContainerName` is configured in `LandingBlobStorageOptions`** (otherwise `file-malicious-quarantine` skips cleanly in `CanRun`). Uses same-account server-side `SyncCopyFromUriAsync` with `BlobCopyFromUriOptions.CopySourceAuthorization` (Entra bearer token) or a short-lived source `Read` User Delegation SAS (required because Shared Key access is disabled). Retained 30–90 days; SOC read-only RBAC. |

### 3.2 Core Storage Account (Existing — Private Endpoint Only)
All Core paths are derived inside **`SubmissionBlobPathResolver`** (zero redundant path-format appsettings):
| Container | Path Pattern | Purpose |
| :--- | :--- | :--- |
| `payloads` | `{submissionId}/files/meta/{fileId}.json` | Permanent `SubmissionFileEnvelope` (never hard-deleted). Stamps `file_status` and `file_size_bytes` blob metadata on every write so `BlobSubmissionQueryRepository.ListSubmissionsAsync` computes Admin list counts & unsafe badges in O(1) (ignoring `files/content/*`). |
| `payloads` | `{submissionId}/files/content/{fileId}` | Clean, post-scan verified binary for a `Draft` submission, stamped with verified `sha256` metadata. |
| `payloads` | `{submissionId}/audit/{ts}_{eventId}.json` | Universal submission audit trail (captures all HTTP file endpoints and Event Grid triage runs). |
| `processed` | `{bundlePrefix}files/{fileId}_{sanitisedName}` | **Clean promoted binaries only**, inside `{bundlePrefix}` (`{partition}/schema={name}/v={v}/{submissionId}/`). |
| `processed` | `{bundlePrefix}manifest.json` | Frozen submission file manifest written from the exact promoted snapshot: clean `files[]` (with verified `sha256` & `actualSizeBytes`) plus safe, redacted `rejectedFiles[]` (zero malware names or internal paths). |
| `processed` | `{bundlePrefix}audit/{ts}_{eventId}.json` | Complete audit trail: pre-finalisation entries copied during promotion **plus** every post-finalisation audit entry automatically mirrored via `BlobSubmissionAuditStore.TryMirrorToProcessedBundleAsync`. |
| `processed` | `{bundlePrefix}session.json` | Finalised `SubmissionSession` envelope copy. |
| `processed` | `{bundlePrefix}payload.json` | **Written strictly last** with `has_attachments`, `attachment_count`, `manifest_blob_path` metadata so downstream CDE triggers listening on `*/payload.json` never race. |
| `organisations` | `security-flags/{orgKey}/{ts}_{eventId}.json`<br/>`security-flags/{orgKey}/summary.json` | Append-only malware incident records (`IfNoneMatch = ETag.All`) + O(1) summary rollup updated via `IfMatch = etag` optimistic concurrency retry loop (matching `BlobIdentifierIndexRepository`). |
| `workflow-bookmarks` | `{pipelineName}/{correlationKey}.json` | Lightweight durable `WorkflowSuspensionBookmark` records (~400–500 bytes, ETag-guarded) storing resume routing, `OriginExecutionId`, W3C `TraceId` (for App Insights correlation), status, and `ExpiresAtUtc`. Retained **14–30 days** via Storage Lifecycle rule for support forensics & pattern investigation. |

### 3.3 Strict Promotion Ordering & Rollback (`BlobSubmissionInfrastructure.PromoteToProcessedAsync`)
Reorders `PromoteToProcessedAsync` so every artifact participates in existing `uploadedBundleBlobs` / `RollbackBundleBlobsAsync` + `originalSessionSnapshot` recovery:
1. Capture an immutable promotion snapshot of all `Ready` envelopes `(fileId, envelopeETag, sha256, contentBlobName, sanitisedName, actualSizeBytes)` and verify each Core content blob exists.
2. Copy each clean binary to `processed/{bundlePrefix}files/{fileId}_{sanitisedName}` (append each `BlobClient` to `uploadedBundleBlobs`).
3. Write `processed/{bundlePrefix}manifest.json` from that exact snapshot (append to `uploadedBundleBlobs`).
4. Copy all existing `payloads/{submissionId}/audit/*.json` into `processed/{bundlePrefix}audit/` (append to `uploadedBundleBlobs`).
5. Transition `payloads/{submissionId}/session.json` to `Finalised` with `ProcessedBundlePrefix = bundlePrefix` (retaining `originalSessionSnapshot`) and write `processed/{bundlePrefix}session.json` (append to `uploadedBundleBlobs`).
6. Write **`processed/{bundlePrefix}payload.json` strictly last** with `has_attachments`, `attachment_count`, `manifest_blob_path` metadata (append to `uploadedBundleBlobs`).
7. Transition promoted envelopes to `Status = Promoted`, `BinaryState = Promoted`, `ProcessedBlobName` (only after `payload.json` succeeds so rolled-back promotions never leave stale `Promoted` states) and dispatch `FilePromotedEvent`.
8. `ExecutionScopeDecorator` writes the `FinaliseSubmission` `Succeeded` audit entry, which `BlobSubmissionAuditStore` automatically mirrors into `processed/{bundlePrefix}audit/`.

---

## 4. Consolidated Configuration (`IOption<T>`) & Zero-License OSS Inspection

Follows [ADR 0007](../decisions/0007-centralised-configuration-and-strongly-typed-options.md), [ADR 0025](../decisions/0025-authentication-hardening-easyauth-and-actor-context.md), and [ADR 0030](../decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md): **2 new `IOption<T>` classes + 2 container properties on existing `Blob:Submission`**, with triage step toggles managed cleanly through `Validation:WorkflowStepDefaults` → `ContractGroupProfile.StepDefaults` → `SchemaValidationPolicy.Steps` (subject to `WorkflowStepGovernanceTier`).

### 4.1 Core Storage Extension (`Blob:Submission` — `BlobSubmissionRepositoryOptions`)
- Add **`OrganisationsContainerName = "organisations"`** and **`WorkflowBookmarksContainerName = "workflow-bookmarks"`** alongside `PayloadContainerName`, `ProcessedContainerName`, and `ReferenceDataContainerName`.
- Core file prefixes (`files/meta/`, `files/content/`, `{bundlePrefix}files/`, `{bundlePrefix}manifest.json`, `security-flags/{orgKey}/`, and bookmark paths) are resolved by `SubmissionBlobPathResolver`.

### 4.2 Public-Only Landing Storage (`Blob:Landing` — `LandingBlobStorageOptions`)
Registered **exclusively** in `EstateDataCollection.AzureFunctions.Public` with **`ValidateOnStart => false`** + **`IRuntimeOptionsValidator<LandingBlobStorageOptions>`** (logs misconfiguration via `RuntimeOptionsValidationLogger`, keeps Admin isolated and Azure Functions deployment trigger sync healthy, and fails closed with HTTP `503 FileStorageNotConfigured` on Public file operations):

| Setting | Default | Description |
| :--- | :--- | :--- |
| `EDC_LANDING_STORAGE_BLOB_ENDPOINT` *(or `EDC_LANDING_STORAGE_ACCOUNT_NAME`)* | *(required in non-Dev/Test when `Files:Provider == AzureBlob`)* | Mirrors Core's `EDC_STORAGE_BLOB_ENDPOINT` / `EDC_STORAGE_ACCOUNT_NAME` convention (`Infrastructure/DependencyInjection.cs`). Shared-key connection strings rejected outside `Development`/`Testing`. |
| `Blob:Landing:ContainerName` | `"landing"` | Ephemeral direct-upload dropzone container. |
| `Blob:Landing:QuarantineContainerName` | `""` *(optional)* | **Explicit `IOption` gate for quarantine:** when blank/omitted, `file-malicious-quarantine` always skips cleanly in `CanRun` and malicious blobs are simply deleted from `landing`. |
| `Blob:Landing:ExpectedEventGridTopic` | `""` *(optional)* | Optional Event Grid topic resource ID verified by triage triggers in hosted environments. |

### 4.3 Unified File Management Options (`Files` — `FileManagementOptions`, `ValidateOnStart => true`)
| Setting | Default | Description |
| :--- | :--- | :--- |
| `Files:Provider` | `FileStorageProviderKind.Null` | Matches `CdeView:Provider` ([ADR 0030](../decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)): `Null` (pure Null Object providers) or `AzureBlob` (real Core + Landing providers). |
| `Files:Enabled` | `true` | Global kill-switch for initiating new uploads (`POST /files`). |
| `Files:EnableEventGridTriggers` | `true` | Enables Event Grid triage execution on the host (clean seam to future `AzureFunctions.FileWorker`). |
| `Files:DefaultSchemaFilesEnabled` | `false` | Default when a schema has no `FilePolicy` (`false` = explicit opt-in per schema). |
| `Files:MaxFileSizeMb` | `50` | Platform ceiling & default per-file size cap (protects Defender per-GB scan spend; independent of `Security:RequestSizeLimit`). |
| `Files:MaxSubmissionTotalSizeMb` | `500` | Platform ceiling & default cumulative size cap per submission. |
| `Files:MaxFilesPerSubmission` | `100` | Platform ceiling & default active file count cap per submission. |
| `Files:MaxTotalEnvelopesPerSubmission` | `500` | Hard anti-flooding cap across all permanent envelopes (`Ready` + `Deleted` + `Expired` + `Unsafe` + `Invalid`) per `Draft` submission. |
| `Files:SasExpiryMinutes` | `15` | Upload SAS lifetime (`5`–`60` minutes). |
| `Files:UserDelegationKeyCacheMinutes` | `45` | `IMemoryCache` TTL for Entra `UserDelegationKey` (requested for 2h under `SemaphoreSlim`). |
| `Files:ScanTimeoutMinutes` | `30` | Threshold after which a file stuck in `Scanning` surfaces a stale-scan diagnostic for recovery/dismissal. |
| `Files:AllowClientMetadata` / `MaxClientMetadataEntries` | `true` / `20` | Client tag controls on `POST /files`. |
| `Files:MaxOfficeZipEntries` | `10000` | Upper bound on OOXML ZIP central-directory entries inspected (ZIP-bomb protection). |
| `Files:AllowGpsMetadataExtraction` | `false` | Platform security gate for EXIF GPS extraction (dual opt-in: requires this `true` **AND** schema opt-in). |
| `Files:BlockOnPendingFiles` | `true` | Blocks `POST /finalise` (`409 Conflict`) while files are `AwaitingUpload` (unexpired), `Scanning`, or `PostProcessing`. |
| `Files:DefaultUnsafeFilePolicy` / `DefaultInvalidFilePolicy` | `AllowAutoDeleted` | Default finalisation behaviour (`RejectedFileFinalisationPolicy`: `AllowAutoDeleted | BlockUntilDismissed`). |
| `Files:IncludeRejectedMentionsInManifest` | `true` | Includes safe, redacted rejected-file mentions in `manifest.json` while copying only clean binaries into `processed/.../files/`. |
| `Files:Download:Enabled` / `DraftOnly` / `MaxStreamSizeMb` | `false` / `true` / `null` *(inherits `Files:MaxFileSizeMb`)* | Config-gated streaming downloads through `AzureFunctions.Public`. |
| `Files:ReadAuditMode` | `FileReadAuditMode.ResponsesOnly` | Controls read auditing (`None`, `ResponsesOnly` [audit `200`, suppress `304`], `All` [audit `200` + `304`]). **All mutations and triage events are unconditionally audited.** |
| `Files:AllowedFileTypes` | *(see Section 4.4)* | Global platform security allowlist (deny-by-default). |

### 4.4 Default Platform Allowlist & Zero-License OSS Inspection Candidates
| Category | Extensions | Allowed MIME Types | Post-Scan Verification |
| :--- | :--- | :--- | :--- |
| **Images** | `.jpg`, `.jpeg`, `.png`, `.webp`, `.heic`, `.heif`, `.tif`, `.tiff` | `image/jpeg`, `image/png`, `image/webp`, `image/heic`, `image/heif`, `image/tiff` | `MagicByteFileValidator` (`FF D8 FF`, `89 50 4E 47`, `RIFF..WEBP`, `ftypheic`/`ftypmif1`, `II*\0`/`MM\0*`); optional header-only metadata extraction via `ImageFileInspector : IFileInspector` (no pixel raster decode). |
| **Documents** | `.pdf` | `application/pdf` | `MagicByteFileValidator` + `PdfHeaderFileValidator` (`%PDF-`); optional page count / encrypted / signed flags via `PdfFileInspector : IFileInspector`. |
| **Office / Tabular** | `.docx`, `.xlsx`, `.pptx`, `.csv` | Standard OOXML MIME types, `text/csv` | `OoxmlMacroFileValidator : IFileValidator` (ZIP header `PK\x03\x04` + bounded central-directory scan up to `MaxOfficeZipEntries`, no entry decompression, verifying `[Content_Types].xml` and rejecting `vbaProject.bin`); `CsvEncodingFileValidator : IFileValidator` (UTF-8/ASCII, no NUL bytes). |
| **Building / CAD / GIS** | `.dwg`, `.dxf`, `.ifc`, `.geojson` | `application/acad`, `image/vnd.dwg`, `image/vnd.dxf`, `application/x-step`, `application/geo+json` | `CadGisHeaderFileValidator : IFileValidator` — DWG (`AC10xx`), IFC (`ISO-10303-21;`), DXF/GeoJSON structural check. |
| **Always Denied** | Executables, scripts, macro Office (`.docm`, `.xlsm`, `.pptm`), `.svg` (XSS), password-protected/nested archives | — | Rejected pre-scan and fail-closed post-scan; cannot be overridden by any schema. |

#### Vetted Zero-Cost Permissive Open-Source Candidates (Pluggable Behind `IFileValidator` & `IFileInspector`)
| Purpose | Candidate Repo | NuGet | License (incl. Transitive) | Assessment |
| :--- | :--- | :--- | :--- | :--- |
| **Image Dimensions, Orientation & EXIF** *(Recommended)* | [drewnoakes/metadata-extractor-dotnet](https://github.com/drewnoakes/metadata-extractor-dotnet) | `MetadataExtractor` | **Apache-2.0** (`XmpCore`: **BSD-3-Clause**) | Pure managed C# (zero native binaries, Linux Flex Consumption & AOT safe). Supports JPEG/PNG/WebP/HEIC/TIFF. Parses headers/metadata segments only (immune to pixel decompression bombs). |
| **PDF Pages, Encryption & Signatures** *(Recommended)* | [UglyToad/PdfPig](https://github.com/UglyToad/PdfPig) | `PdfPig` | **Apache-2.0** | Pure managed C#, zero native binaries. Reads `NumberOfPages` and encryption/catalog flags cleanly. |
| **Magic-Byte Detection** *(Optional vs Internal)* | [neilharvey/FileSignatures](https://github.com/neilharvey/FileSignatures) | `FileSignatures` | **MIT** | Pure managed C# with extensible hierarchy (custom classes for `.heic`/`.dwg`/`.dxf`/`.ifc`/`.geojson`), **or** a ~150-line zero-dependency internal `Span<byte>` verifier for security gating. |
| **Explicitly Excluded** | `SixLabors.ImageSharp` v3+ *(commercial split license; v2.1.x EOL)*; `Magick.NET` / `SkiaSharp` *(native C/C++ parser surface & cold-start bloat)*; `NetVips` *(LGPL native `libvips`)* | — | Commercial / Native / LGPL | Excluded due to licensing costs or unnecessary native C/C++ attack surface when pixel rendering is not needed. |

> **Flex Consumption Stream Strategy (Avoiding `/tmp` Exhaustion):** For seekable header/ZIP/metadata reads, prefer **`BlobClient.OpenReadAsync(new BlobOpenReadOptions(allowModifications: false))`** (which enforces ETag locking while range-reading directly from Blob Storage without writing large files to `/tmp`), and stream sequentially once through `HashingValidatingStream` straight into Core `payloads/files/content/{fileId}` — reserving bounded `/tmp/edc-file-triage/` spooling strictly as a fallback with `IAsyncDisposable` cleanup in `finally`.

---

## 5. Domain Models, Strict Enums (`Node<TEnum>`) & Per-Schema File Policy

### 5.1 Per-Schema File Policy (`SchemaFilePolicy` on `SchemaMetadata`)
- Added as `public SchemaFilePolicy? FilePolicy { get; private set; }` on `SchemaMetadata` (backwards-compatible: existing `.meta.json` deserialises `null` → `Files:DefaultSchemaFilesEnabled = false`).
- **Contract Ingestion & Cloning ([ADR 0029](../decisions/0029-contract-groups-semver-update-policies-and-analyser-profiles.md)):** Parsed from ODCS YAML `customProperties` (`filePolicy`) in `OdcsContractParser` → `ParsedOdcsContract` → `ResolvedContractInputs`; accepted on `SubmitSchemaBodyDto` / `VerifySchemaBodyDto`; persisted via `SchemaCandidatePersistence`; copied in **`SchemaMetadata.Clone()`**.
- **Floating Schema Pinning:** Draft file endpoints resolve the active schema via **`SubmissionEvaluationService.ResolveSchemaForSessionAsync(session, ct)`** (supporting `FloatPatch`, `FloatMinor`, `FloatLatestActive`) and reject new uploads if `metadata.IsRetired`.
- **Properties:** `Enabled`, `AllowedExtensions` (strict platform subset), `MaxFileSizeMb`, `MaxSubmissionTotalSizeMb`, `MaxFilesPerSubmission` (clamped to platform ceilings), `UnsafeFileFinalisationPolicy`, `InvalidFileFinalisationPolicy`, `ExtractGpsCoordinates` (`false` default; requires platform `Files:AllowGpsMetadataExtraction == true`), `Categories` (`SchemaFileCategoryPolicy[]`).
- **Public Schema Discovery:** Exposed on `GET /api/schemas/{schemaName}` (`SchemaCatalogueEntry` / `SchemaVersionSummary`) and **`GET /api/schemas/{schemaName}/versions/{version:int}`** (`SchemaVersionDetail`, `AppRoutes.PublicApi.Templates.SchemaVersionDetail`).

### 5.2 Strict Domain Enums & `Node<TEnum>` Wire Boundaries ([ADR 0024](../decisions/0024-strict-domain-enums-and-typed-node-boundaries.md))
- **New Enums:** `SubmissionFileStatus`, `FileBinaryState`, `FileScanVerdict`, `FilePublicFailureCode`, `RejectedFileFinalisationPolicy`, `FileTransactionState`, `FileTransactionStage`, `FileStorageProviderKind`, `FileReadAuditMode`, `WorkflowRunStatus`, `WorkflowBookmarkStatus`, `WorkflowStepGovernanceTier`, `WorkflowPipelineDomain`.
- **Append-Only Existing Enum Extensions:** Add `AwaitingExternal` to `SubmissionProcessOutcome` and `SubmissionAuditOutcomeStatus` (preserving existing integer values).
- **Serialisation Rules:** Storage blobs use `JsonStringEnumConverter` + `FallbackStringEnumJsonConverter<TEnum>`; Public/Admin DTOs and ViewModels wrap enums in **`Node<TEnum>`** via `.ToNode()`; `ambient.files.*` uses plain string enum names for ergonomic CEL/JsonLogic rules (`status == "Ready"`).

### 5.3 Permanent File Envelope (`SubmissionFileEnvelope`), Lifecycle & Redaction

```mermaid
stateDiagram-v2
    [*] --> AwaitingUpload: POST /files (file-upload-preflight -> Suspended)
    AwaitingUpload --> Expired: UploadExpiresAtUtc elapsed without upload
    AwaitingUpload --> Scanning: Landing BlobCreated event
    AwaitingUpload --> Deleted: DELETE /files/{fileId}

    Scanning --> PostProcessing: Defender verdict = No threats found (file-clean-triage)
    Scanning --> Unsafe: Defender verdict = Malicious (file-malicious-triage)
    Scanning --> ScanFailed: Defender verdict = NotScanned / Error / Unknown (file-scan-failed-triage)

    PostProcessing --> Ready: Integrity, magic bytes, macro check (& optional metadata) OK
    PostProcessing --> Invalid: 0-byte, oversized, ETag mismatch, spoofed MIME, or macro detected

    Ready --> Promoted: POST /finalise (clean binary promoted to processed/files/)
    Ready --> Deleted: DELETE /files/{fileId} (Draft only; Core binary deleted, envelope kept)

    Unsafe --> Deleted: Optional DELETE /files/{fileId}
    Invalid --> Deleted: Optional DELETE /files/{fileId}
    ScanFailed --> Deleted: Optional DELETE /files/{fileId}
```

- **Optimistic Concurrency & Idempotency:** All updates after creation use `IfMatch = etag` with bounded retries:
  - `MarkFileScanning` transitions **only** `AwaitingUpload → Scanning` (late `BlobCreated` is a no-op; rogue upload against terminal `fileId` deletes the landing blob).
  - Triage continuations accept `AwaitingUpload | Scanning` (handles verdict arriving before `BlobCreated`), are idempotent on terminal states, and **never resurrect `Deleted → Ready`** (still clean up landing + record security flag & optional quarantine if `Malicious`).
- **Internal vs Public Redaction:**
  - **Envelope (Core Blob & Admin UI):** `EnvelopeVersion`, `FileId`, `SubmissionId`, `InitExecutionId`, `OwnerOrgKey`, `UploadedByActorId`, `CorrelationId`, declared fields, lifecycle timestamps, verified fields (`ActualSizeBytes`, `DetectedContentType`, `OriginalSha256`, `ExtractedMetadata`), safe failure info, AND internal sensitive fields (`ScanVerdict`, `ScannedETag`, `DefenderCorrelationId`, `MalwareNamesFound`, `LandingBlobName`, `PayloadContentBlobName`, `QuarantineBlobName`, `ProcessedBlobName`).
  - **Public DTO (`SubmissionFilePublicDto`):** Projects safe identity, `fileName` (`SanitisedFileName`), declared/verified metadata, `status` (`Node<SubmissionFileStatus>`), `transaction` (`Node<FileTransactionState>`, `Node<FileTransactionStage>`), `isScanStale` (when `Scanning` exceeds `ScanTimeoutMinutes`), and generic safe `failureCode` (`Node<FilePublicFailureCode>?`) / `failureReason`. **Internal/Defender fields are NEVER returned.**

### 5.4 Error Codes (6000-series), `ErrorType.ServiceUnavailable` & Audit Catalog
- **`ErrorType`:** Add `ErrorType.ServiceUnavailable = 7` → HTTP **`503`** in `ResultExtensions.cs` and `ExecutionScope`.
- **`ErrorCodes`:**
  - `FileNotFound = 6000` (`NotFound` → `404`)
  - `FileTypeNotAllowed = 6001` (`Validation` → `422`)
  - `FileTooLarge = 6002` (`Validation` → `422`)
  - `FileQuotaExceeded = 6003` (`Validation` → `422`)
  - `FileNameInvalid = 6004` (`Validation` → `422`)
  - `FileUploadInitFailed = 6005` (`Unexpected` → `500`)
  - `SubmissionFilesStillProcessing = 6006` (`Conflict` → `409`)
  - `SubmissionUnsafeOrInvalidFilesPresent = 6007` (`Validation` → `422`)
  - `SubmissionFilesNotAllowedForSchema = 6008` (`Validation` → `422`)
  - `FileCategoryNotAllowed = 6009` (`Validation` → `422`)
  - `FileDownloadDisabled = 6010` (`Forbidden` → `403`)
  - `FileStorageNotConfigured = 6011` (`ServiceUnavailable` → `503`)
  - *(Deleting a file on a finalised submission reuses `ErrorCodes.SubmissionAlreadyFinalised` → `403 Forbidden`.)*
- **Auditing Extensions ([ADR 0027](../decisions/0027-decorator-based-submission-audit-trail.md)):**
  - Add `ExecutionTriggerKind TriggerKind => ExecutionTriggerKind.HttpEndpoint;` to `IAuditedSubmissionRequest` so Event Grid triage requests emit `ExecutionTriggerKind.Event`.
  - Add `ExecutionScope.SuppressAudit()` to honour `Files:ReadAuditMode` (`None` / `ResponsesOnly`).
  - Register `SubmissionProcessCatalog` entries for all file pipelines and steps.

---

## 6. Composable File Pipelines, Shared Steps & Async Failure Recovery

### 6.1 Built-In File Pipelines (`IBuiltInPipeline`, Auto-Discovered via Scrutor)

| Pipeline (`PipelineNames`) | Domain | Mode / ErrorPolicy | Trigger `IEvent` | Ordered Steps (`WorkflowStepBase`) & Governance Tier |
| :--- | :--- | :--- | :--- | :--- |
| **`file-upload-preflight`** (`FileUploadPreflightPipeline`) | `FileIngestion` | `Direct` / `Hard` | `FileUploadRequestedEvent` | 1. `file-policy-validation` (`PlatformGoverned`, Default: On) — filename sanitisation, schema policy, extension/MIME/category allowlist.<br/>2. `file-quota-check` (`PlatformGoverned`, Default: On) — per-file size, active count/total-size quotas (incl. unexpired `AwaitingUpload`), `MaxTotalEnvelopesPerSubmission` cap.<br/>3. `file-await-external-scan` (`SecurityInvariant`, Default: On) — returns `WorkflowStepOutcome.Suspend("FileScanVerdictReceived", fileId, expiresAtUtc)` (persisting a `WorkflowSuspensionBookmark` with `OriginExecutionId` & `TraceId`) with `Continuations` pointing to triage pipelines. |
| **`file-clean-triage`** (`FileCleanTriagePipeline`) | `FileTriage` | `Direct` / `Hard` | `FileScanCleanEvent` | 1. `file-stream-integrity` (**`SecurityInvariant`**, Required) — pins download to `IfMatch = scannedETag`, rejects `0`-byte & actual-size/cumulative-quota overflows, computes SHA-256.<br/>2. `file-content-validation` (**`PlatformGoverned`**, `DependsOn: [1]`, Default: On) — delegates to **`IFileValidatorCoordinator`** running all matching Scrutor-discovered `IFileValidator` plugins in `Order` (`MagicByteFileValidator`, `OoxmlMacroFileValidator`, `PdfHeaderFileValidator`, `CsvEncodingFileValidator`, `CadGisHeaderFileValidator`).<br/>3. `file-metadata-inspection` (**`SchemaConfigurable`**, `DependsOn: [2]`, `RunCondition: NoBlockingIssues`, **Default: Off**) — delegates to **`IFileInspectorCoordinator`** running matching Scrutor-discovered `IFileInspector` plugins (`ImageFileInspector`, `PdfFileInspector`) under strict typed structural allowlist + dual-gated GPS.<br/>4. *(Deferred / noted future seams only — no action planned yet)* Optional `file-content-safety` (AI adult/safeguarding detection) or `file-lossless-optimisation` (EXIF/GPS header stripping), if not handled externally by infrastructure tapping into file events. |
| **`file-malicious-triage`** (`FileMaliciousTriagePipeline`) | `FileTriage` | `Direct` / `Soft` | `FileScanMaliciousEvent` | 1. `file-malicious-quarantine` (**`PlatformGoverned`**, Optional, Default: On) — **`CanRun` requires `!string.IsNullOrWhiteSpace(LandingBlobStorageOptions.QuarantineContainerName)`**; Entra-authorised `CopySourceAuthorization` server-side copy.<br/>2. `file-landing-cleanup` (**`SecurityInvariant`**, Required, `RunCondition: Always`) — unconditionally deletes `landing` blob.<br/>3. `org-security-flag-recording` (**`PlatformGoverned`**, Optional, `RunCondition: Always`, Default: On) — appends immutable `OrganisationSecurityFlag` + ETag-retried `summary.json`. |
| **`file-scan-failed-triage`** (`FileScanFailedTriagePipeline`) | `FileTriage` | `Direct` / `Soft` | `FileScanFailedEvent` | 1. `file-landing-cleanup` (**`SecurityInvariant`**, Required, `RunCondition: Always`) — unconditionally deletes `landing` blob so unscanned/error bytes never linger. |

### 6.2 Common Coordinator Architecture (`IFileValidator` & `IFileInspector` — Mirrors `IQualityRuleEngine`)
Instead of creating format-specific workflow steps or pipelines for images, PDFs, Office docs, or CAD files, file validation and metadata inspection reuse EDC's exact **`QualityRulesWorkflowStep` → `QualityRuleCoordinator` → `IQualityRuleEngine`** pattern:

- **`IFileValidator : IInfrastructure`** *(Scrutor-discovered Singleton; security/structural gates that can reject a file as `Invalid`)*:
  - Properties: `ValidatorId`, `SupportedExtensions` (`["*"]` or specific e.g. `[".docx", ".xlsx", ".pptx"]`), `SupportedContentTypes`, `Order` (e.g. `10` magic bytes → `20` format structure/macros), `RequiresSeekableStream`, `WorkflowEngineDescriptor Descriptor`.
  - Method: `Task<Result<FileValidationOutcome>> ValidateAsync(FileInspectionInput input, CancellationToken ct)`.
  - **Coordinator (`FileValidatorCoordinator : IFileValidatorCoordinator`):** Resolves matching `IFileValidator`s for `(extension, detectedContentType)` in `Order` using `FrozenDictionary`/`FrozenSet`, checks `RequiresSeekableStream` up front (zero unnecessary seeking/spooling for `.csv`/`.geojson`), short-circuits on blocking validation failure, and emits per-validator `ValidationEngineTrace` entries (matching `QualityRulesWorkflowStep`).
- **`IFileInspector : IInfrastructure`** *(Scrutor-discovered Singleton; non-destructive metadata enrichment)*:
  - Properties: `InspectorId`, `SupportedExtensions` (e.g. `[".jpg", ".jpeg", ".png", ".webp", ".heic", ".heif", ".tif", ".tiff"]` for `ImageFileInspector`; `[".pdf"]` for `PdfFileInspector`), `SupportedContentTypes`, `RequiresSeekableStream`, `WorkflowEngineDescriptor Descriptor`.
  - Method: `Task<Result<FileExtractedMetadata>> InspectAsync(FileInspectionInput input, FileMetadataExtractionPolicy policy, CancellationToken ct)`.
  - **Coordinator (`FileInspectorCoordinator : IFileInspectorCoordinator`):** Resolves matching `IFileInspector`s, enforces the strict typed allowlist + dual-gated GPS policy, merges extracted metadata into `FileTriageContextItem`, and emits per-inspector `ValidationEngineTrace` entries.
- **Zero-Friction Extensibility:** Adding a new format validator/inspector or swapping `MetadataExtractor`/`PdfPig` requires adding/replacing a single `sealed class` — zero pipeline, step, or use-case changes, and automatic registration in `GET /api/workflows` & `/manage/workflows`.

> **Pipeline vs UseCase Boundary:** Pipelines inspect, validate, and enrich context items; UseCases (`InitFileUploadUseCase`, `HandleFileScanVerdictUseCase`) own durable persistence (Core blob commit, ETag-guarded envelope & bookmark state transitions, and HTTP/Event Grid responses) and dispatch typed `IEvent` notifications (`FileTriagedEvent`, `FilePromotedEvent`) through existing **`IPipelineDispatcher.DispatchEventAsync`** (replacing `IFileLifecycleNotifier`; future Phase 3 webhooks/SOC alerts simply subscribe via `WorkflowExecutionMode.Queued` pipelines).

### 6.3 Downstream & Background Service Failure Recovery Strategy
Because file processing spans external asynchronous infrastructure (Direct SAS upload, Defender scanning, Event Grid delivery, and Core/Landing Storage), recovery combines `WorkflowFailedInfo.IsTransient` with the durable `workflow-bookmarks` ledger:

1. **Transient vs Permanent Error Classification (`WorkflowFailedInfo.IsTransient`):**
   - **Transient (`IsTransient == true`):** Azure Storage `5xx` / throttling (`429`), transient network timeouts, or exhausted `412` ETag retries → Event Grid trigger **throws**, allowing Event Grid's built-in exponential retry policy (up to 24h) and eventual routing to the **Dead-Letter Storage container (`dlq`)**. Bookmark retains `Suspended` (or records transient attempt) so retries can resume cleanly.
   - **Permanent (`IsTransient == false`):** Spoofed MIME/magic bytes, macro detected, `0`-byte/oversized file, corrupt archive, missing/deleted envelope, or TOCTOU ETag mismatch → UseCase persists terminal envelope state (`Invalid` / `ScanFailed`), updates bookmark (`Failed` / `Resumed` with `FailureSummary` + `ResumedTraceId`), guarantees `landing` blob deletion, writes audit entry, and returns **success** to Event Grid so poison files never retry for 24h.
2. **TOCTOU Overwrite (`412 Precondition Failed` on `IfMatch = scannedETag`):**
   - Immediately aborts Core promotion, emits an alertable security log + `edc.files.triage_verdicts{verdict="etag_mismatch"}` metric, deletes the compromised `landing` blob, marks the envelope `Invalid` (`FileRejectedInvalidType`), and updates the bookmark with diagnostic details.
3. **Stalled / Lost Background Verdict Recovery (`Files:ScanTimeoutMinutes`, default `30`) & Support Forensics:**
   - If Defender fails silently or an Event Grid delivery is dropped before reaching the host, `GET /files/{fileId}` and `ISubmissionFileReadinessEvaluator` lazily flag `isScanStale = true` once `Status == Scanning && UtcNow > UploadedAtUtc + ScanTimeoutMinutes`, while the `workflow-bookmarks` container immediately shows all `Suspended` bookmarks past `ExpiresAtUtc` with their W3C `OriginTraceId` for **Application Insights** investigation.
   - The SO can cleanly call `DELETE /files/{fileId}` (dismissing the stuck envelope, marking the bookmark `Cancelled`, and cleaning up any remaining `landing` blob) and initiate a fresh replacement upload (new UUIDv7 `fileId`).
4. **Idempotent DLQ Replay & Future Recovery Seam:**
   - Because every triage pipeline rehydrates fresh ETag-guarded `SubmissionFileEnvelope` & bookmark state and is strictly idempotent on terminal states, dead-lettered Event Grid messages can be safely replayed after a downstream outage without duplicating Core writes or resurrecting deleted files.
   - Retained bookmarks (14–30 days via Storage Lifecycle Management) allow support teams to spot systemic failure patterns across SOs/pipelines and correlate directly with Application Insights exceptions; Phase 3 can add a scheduled bookmark timeout sweeper or Admin DLQ replay action reusing the same contracts.

---

## 7. SAS Mechanics & Public API Surface (`EstateDataCollection.AzureFunctions.Public`)

### 7.1 Public-Only Landing Storage & `ISasTokenGenerator`
- Registered exclusively in `AzureFunctions.Public/Program.cs` (`AddPublicFileStorage(...)`): keyed `Landing` `BlobServiceClient` (honouring `AZURE_CLIENT_ID` for UAMI and pinning `BlobClientOptions.ServiceVersion.V2025_11_05` for Azurite), `ISasTokenGenerator`, `ILandingBlobStore`, and `IRuntimeOptionsValidator<LandingBlobStorageOptions>`.
- **Production (`EntraUserDelegationSasGenerator`):** Validates options via `IRuntimeOptionsValidator` (failing closed with `503`), caches 2h `UserDelegationKey` in `IMemoryCache` for `UserDelegationKeyCacheMinutes` under `SemaphoreSlim`, mints HTTPS-only `Create | Write` SAS pinned to `landing/{submissionId}/{fileId}` (`StartsOn = now - 2m`, `ExpiresOn = now + SasExpiryMinutes`; supports standard `PUT` and staged block uploads).
- **Local Dev / Testing (`AzuriteSharedKeySasGenerator`):** Strictly gated behind `env.IsDevelopment() || env.IsEnvironment("Testing")`.

### 7.2 Routes, Base Helpers & Endpoints
- **`AppRoutes.PublicApi.Templates`:** Add `SubmissionFiles` (`"submissions/{submissionId:guid}/files"`), `SubmissionFileDetail` (`"submissions/{submissionId:guid}/files/{fileId:guid}"`), and `SubmissionFileContent` (`"submissions/{submissionId:guid}/files/{fileId:guid}/content"`).
- **`FunctionEndpointBase` Extensions:** Helpers for custom response headers (`Location`, `Retry-After`, `ETag`, `Cache-Control: no-store`), `304 Not Modified` short-circuit (honouring `Files:ReadAuditMode`), and non-buffered `FileStreamResult` streaming.
- **Event Grid Triggers:** `sealed` classes inheriting `FunctionEventBase`, ending in `Event`, single `[Function]` with `[EventGridTrigger]` (`MarkFileScanningEvent`, `ProcessFileScanVerdictEvent`), validating `Topic` (if configured), `Subject` (`landing/{guid}/{guid}`), `BlobUri`, and fail-closed `scanResultType` matching.
- **5 Public File Endpoints:**
  1. `POST /api/submissions/{submissionId:guid}/files` → runs `file-upload-preflight` (suspends awaiting Defender) → `202 Accepted`, `Location`, `Retry-After: 5`.
  2. `GET /api/submissions/{submissionId:guid}/files` → `Draft` projects envelopes (`Node<TEnum>`); `Finalised` reads `{bundlePrefix}manifest.json`; weak `ETag` → `304 Not Modified`.
  3. `GET /api/submissions/{submissionId:guid}/files/{fileId:guid}` → O(1) point-read, native Blob `ETag` → `304`, `Retry-After: 3` while in-flight, lazy `Expired` & `isScanStale`.
  4. `DELETE /api/submissions/{submissionId:guid}/files/{fileId:guid}` → `Draft` only (`403 Submission.AlreadyFinalised` if finalised); ETag-guarded transition to `Deleted`; deletes `landing` or Core `payloads/files/content/{fileId}` binary; never deletes `quarantine/`, `audit/`, or `security-flags/`.
  5. `GET /api/submissions/{submissionId:guid}/files/{fileId:guid}/content` → `403 FileDownloadDisabled` unless `Files:Download:Enabled == true`; streams `Ready` clean bytes with `Content-Disposition: attachment` and `X-Content-Type-Options: nosniff`.
- **Enriched Existing Endpoints (via Shared `ISubmissionFileReadinessEvaluator`):**
  - `GET /api/submissions/{id}` & `/check`: Populates `FilesSummary` on **all** return paths (including early-return no-draft-yet and finalised paths) and incorporates file readiness + `ambient.files.*` rules into `IsReadyToFinalise`, `PendingErrors`, and `NextSteps`.
  - `POST /api/submissions/{id}/finalise`: Enforces `ISubmissionFileReadinessEvaluator` (`409 Conflict` for pending vs `422` for unsafe/invalid per schema/platform policy), runs `SubmissionFinalisePipeline`, then executes strict ordered promotion (Section 3.3).

---

## 8. Submission Workflow Engine Integration (`ambient.files.*` & 4 Existing Pipelines)

- **`SubmissionFilesEnrichmentWorkflowStep`:** Inherits `WorkflowStepBase` (`Address = "submission-files-enrichment"`, `GovernanceTier = SchemaConfigurable`, `DefaultEnabled => false`), attaches `SubmissionFilesContextItem : IWorkflowContextItem`.
- **Auto-Enable Activation Precedence (`WorkflowStepActivationResolver`):**
  1. Code default (`false`) → 2. Instance `Validation:WorkflowStepDefaults` → 3. `ContractGroupProfile.StepDefaults` → 4. **Auto-enabled (`true`) when effective `SchemaFilePolicy.Enabled == true`** → 5. Explicit `SchemaValidationPolicy.Steps["submission-files-enrichment"].Enabled` override.
- **Ambient Context (`ambient.files.*` & Shorthand `files.*`):**
  - Populates both `AmbientContext["files"]` and `AmbientContext["ambient"]["files"]` (`summary`, `items[]`, `byId[fileId]`, `byCategory[category][]`, using plain string enum names for `status`).
  - Accepts fixtures from `ambientFixtures["files"]` or `ambientFixtures["ambient"]["files"]`; excludes `"files"` (root and nested under `"ambient"`) in `PipelineDispatcher.SeedCustomAmbientFixtures`.
- **Wired Across All 4 Existing Pipelines:** Add `new(WorkflowStepIds.SubmissionFilesEnrichment, Required: false)` before `QualityRules` on `SubmissionDraftPipeline`, `SubmissionStatusPipeline`, `SubmissionFinalisePipeline`, and `SchemaVerifyPipeline`, resolved via Scrutor DI auto-discovery (with optional `ISubmissionFileStore?` override on `TestValidationFactory.CreateWorkflowRunner(...)` in unit tests).
- **`ContractConsistencyAnalyser`:** Add `"files"` to `SpecialAmbientRoots`, map `ambient.files*`/`files*` → `WorkflowStepIds.SubmissionFilesEnrichment`, pass effective `SchemaFilePolicy` via `ContractConsistencyAnalysisRequest`, and flag `extractedMetadata.*` references when `file-metadata-inspection` is disabled.
- Update [VALIDATION-WORKFLOW.md](../VALIDATION-WORKFLOW.md) and `GetWorkflowCatalogUseCase`.

---

## 9. Read-Only Admin Monitoring, Pure Null Objects & Observability

- **Admin UI (`EstateDataCollection.AzureFunctions.Admin` & `Admin.UI`):** Zero Landing Storage config/DI/RBAC; `[RequireRoles(AdminRoleKeys.Operator)]` on every new page.
  - `/manage/submissions/{id}`: 4th tab (`Files`) on `SubmissionDetailViewModel`, read-only `SubmissionFilesDetail` (`Node<TEnum>` status/verdict badges, SHA-256, extracted metadata, internal Defender correlation IDs), `FormatBytes` extended to MB/GB, and `AwaitingExternal` badge styling in the Audit Timeline.
  - `/manage/submissions`: O(1) attachment counts & `Unsafe`/`ScanFailed` badges via `file_status`/`file_size_bytes` metadata in `BlobSubmissionQueryRepository.ListSubmissionsAsync`.
  - `/manage/workflows`: Pipelines grouped by `WorkflowPipelineDomain`, registered `IFileValidator`/`IFileInspector` plugin catalogs, step **Governance Tier** badges, and async continuation flow visualisation.
  - Schema Workbench & Schedule UI (Phase 2): Author & verify `SchemaFilePolicy` (JSON Workbench, Schedule page, and ODCS YAML `customProperties`).
  - Operational Dashboards (Phase 3):
    - **`/manage/alerts`** — Read-only Security Alerts dashboard over `organisations/security-flags/**` (KPI strip, O(1) per-org `summary.json` rollup table, per-org incident drill-down with Defender correlation IDs and read-only quarantine path references — never downloading quarantined binaries).
    - **`/manage/workflow/bookmarks`** — Read-only Async Workflows & Bookmarks diagnostics over `workflow-bookmarks/**` (KPI status strip, overdue/status/pipeline filters, direct links into `/manage/submissions/{id}#submission-files`, elapsed wait times, `FailureSummary`, and copyable/deep-linked W3C `OriginTraceId` / `ResumedTraceId` for Application Insights correlation).
- **Pure Null Object Providers ([ADR 0030](../decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)):** `NullWorkflowBookmarkStore`, `NullSubmissionFileStore`, `NullOrganisationSecurityFlagStore`, `NullLandingBlobStore` (plus existing `NullPipelineQueue`), listed in `NullFallbackProviderTypes` in `Infrastructure/DependencyInjection.cs` and registered via `TryAddSingleton`.
- **SO / ActorEnvelope & Automated Guards (ADR 0034 — Implemented in Early Phase 3):** Canonical `OrganisationEnvelope` / `ActorEnvelope` resolution (`organisations/envelopes/{orgKey}.json`), pluggable `IActorIdentityProvider` (`OAuth2`, `FaUApiSubscriptionKey`), priority-ordered `IActorPolicy` (`SurveyorActorPolicy` + fail-closed `NullActorPolicy`), automated `IGuardedRequest` / `SecurityGuardDecorator<,>` / `ExecutionScope.GetOrLoadAsync`, `WorkflowRunner` `CanRun` security gating, multi-connector CDE routing (`ICdeViewConnector` / `CompositeCdeViewProvider`), and `identifier-access-check` now enforce cross-organisation, contract-group, schema, and establishment-identifier isolation across Public submission and file endpoints.
- **Dedicated OpenTelemetry Metrics (`EstateDataCollectionTelemetry`):** `edc.files.uploads_initiated`, `edc.files.triage_verdicts` (tagged by `verdict` & `etag_mismatch`), `edc.files.bytes_ingested`, `edc.files.triage_duration_ms`.

---

## 10. Phased Delivery Roadmap, ADR Plan & Testing Strategy

### Phase 0 — Platform Workflow Foundation (ADRs 0031 & 0032) *(Implemented)*
- Draft **ADR 0031** (Context-Item `WorkflowContext`, `IWorkflowInfoState`, Lightweight Durable Bookmarks) and **ADR 0032** (Workflow Step Governance Tiers & Dual-Gate Enforcement).
- Extract `SchemaContextItem` & `AmbientRuleContextItem`, add `WorkflowContext.Create(...)`, `IAsyncDisposable` item cleanup, `IWorkflowInfoState` (`WorkflowCompletedInfo`, `WorkflowFailedInfo`, `WorkflowSuspendedInfo`), `WorkflowExecutionResult`, `WorkflowStepOutcome.Suspend(...)`, `WorkflowDefinition.Continuations`, `IPipelineDispatcher.RunDirectContextForEventAsync` + `ResumeAsync`, and append-only `AwaitingExternal` enum + Admin badge.
- Implement `IWorkflowBookmarkStore` (`BlobWorkflowBookmarkStore` backed by `Blob:Submission:WorkflowBookmarksContainerName = "workflow-bookmarks"` + `NullWorkflowBookmarkStore` fallback) and `IWorkflowContextRehydrator`, stamping W3C `TraceId` and `OriginExecutionId` for Application Insights support correlation.
- Add `WorkflowStepGovernanceTier` on `WorkflowStepBase` (applying `GroupGoverned` to `json-schema`, `identifier-extraction`, `quality-rules`), enforce both `Enabled` & `Operations` restrictions in `WorkflowStepActivationResolver` + `WorkflowStepBase.CanRun` + `ContractConsistencyAnalyser` (`GovernancePolicyViolations` `Error` + unknown step-ID rejection) + startup integrity checks.
- Update `GetWorkflowCatalogUseCase` & `/manage/workflows` for `WorkflowPipelineDomain` grouping and Governance Tier badges.
- **Tests:** Brand-new unit tests covering context-item execution, `IWorkflowInfoState` pattern matching, `Suspend`/`ResumeAsync` + ETag bookmark idempotency, governance clamps (both `Enabled` and `Operations`), and `ContractConsistencyAnalyser` rejections.

### Phase 1 — File Management Foundation: Consolidated Config, SAS, Envelopes, Preflight Pipeline & Public API (ADR 0023 / ADR 0033) *(Implemented)*
- Add `Microsoft.Azure.Functions.Worker.Extensions.EventGrid` & `Azure.Messaging.EventGrid` to `Directory.Packages.props` and `AzureFunctions.Public.csproj`.
- Add consolidated `FileManagementOptions` (`Files`), Public-only `LandingBlobStorageOptions` (`Blob:Landing` + `IRuntimeOptionsValidator`), and `OrganisationsContainerName` on `BlobSubmissionRepositoryOptions`; extend `SubmissionBlobPathResolver`, `ErrorType.ServiceUnavailable` (`503`), 6000-series `ErrorCodes`, `IAuditedSubmissionRequest.TriggerKind`, `ExecutionScope.SuppressAudit()`, and `SubmissionProcessCatalog`.
- Add strict enums, `SchemaFilePolicy` (ODCS `customProperties`, DTOs, `SchemaMetadata.Clone()`, floating schema resolution, Public schema discovery), `SubmissionFileEnvelope`, `BlobSubmissionFileStore` + `NullSubmissionFileStore`, `ISasTokenGenerator` (`EntraUserDelegationSasGenerator` + dev-only `AzuriteSharedKeySasGenerator`), and `ISubmissionFileReadinessEvaluator`.
- Implement `FileUploadPreflightPipeline` (`file-policy-validation` → `file-quota-check` → `file-await-external-scan` returning `WorkflowSuspendedInfo` + writing `WorkflowSuspensionBookmark`) and all 5 Public endpoints (`AppRoutes`, `FunctionEndpointBase` extensions) + `FilesSummary` on `GET /submissions/{id}` & `/check` + OpenAPI/Postman updates.
- **Tests:** Unit tests for config validation, `SchemaFilePolicy` ceilings/allowlists, SAS minting, `Node<TEnum>` DTO redaction, ETag/`304`, `ReadAuditMode`, and `file-upload-preflight` suspension/bookmark writes; Azurite integration tests executing real SAS `PUT` uploads.

### Phase 2 — Composable Defender Triage Pipelines, `IFileValidator`/`IFileInspector` Coordinators, `ambient.files.*`, Ordered Promotion & Admin UI *(Implemented)*
- Finalise OSS inspection package sign-off (`MetadataExtractor` + `PdfPig` + internal `Span<byte>` verifier).
- Implement **`IFileValidator` + `FileValidatorCoordinator`** (`MagicByteFileValidator`, `OoxmlMacroFileValidator`, `PdfHeaderFileValidator`, `CsvEncodingFileValidator`, `CadGisHeaderFileValidator`) and **`IFileInspector` + `FileInspectorCoordinator`** (`ImageFileInspector`, `PdfFileInspector`), auto-discovered via Scrutor and surfaced in `GetWorkflowCatalogUseCase` / `/manage/workflows`.
- Implement `sealed` Event Grid triggers (`MarkFileScanningEvent`, `ProcessFileScanVerdictEvent`) and composable pipelines (`FileCleanTriagePipeline` [3 steps], `FileMaliciousTriagePipeline`, `FileScanFailedTriagePipeline`) with Defender `eTag` `IfMatch` pinning, `BlobOpenReadOptions(allowModifications: false)` range-reads, `IOption`-gated `file-malicious-quarantine` (`CopySourceAuthorization`), unconditional `file-landing-cleanup`, `BlobOrganisationSecurityFlagStore` + `NullOrganisationSecurityFlagStore`, bookmark completion/failure updates, `IsTransient` retry/poison handling, and `FileTriagedEvent` / `FilePromotedEvent` dispatch.
- Implement `SubmissionFilesEnrichmentWorkflowStep` (`ambient.files.*` / `files.*`, auto-enabled via `SchemaFilePolicy.Enabled == true`), wire into all 4 existing pipelines via DI-backed Scrutor auto-discovery + `PipelineDispatcher.SeedCustomAmbientFixtures` + `ContractConsistencyAnalyser` + [VALIDATION-WORKFLOW.md](../VALIDATION-WORKFLOW.md). Remove legacy static `CreateDefault` factories and hardcoded step-governance fallbacks in favour of DI + `NullPipelineContextItem` / `InMemoryWorkflowDefinitionProvider`.
- Reorder `BlobSubmissionInfrastructure.PromoteToProcessedAsync` (`files/*` → `manifest.json` → `audit/*` → `session.json` → **`payload.json` last**) with rollback & envelope `Promoted` transition.
- Add Admin UI read-only monitoring (`/manage/submissions` O(1) badges, `/manage/submissions/{id}` 4th `Files` tab + `FormatBytes` MB/GB) and `SchemaFilePolicy` authoring (`FilePolicyFieldset` on Workbench & Schedule pages).
- **Tests:** Fast in-memory pipeline & coordinator unit test harness (valid fixtures, EXE-renamed `.jpg`, `vbaProject.bin`, ZIP bomb, `0`-byte, oversized, `IfMatch` ETag mismatch, `QuarantineContainerName` empty vs set, `RequiresSeekableStream` routing, GPS dual-gate, Admin UI `FilePolicyFieldset` authoring); dev/test EICAR scan simulator + Azurite E2E suites (out-of-order Event Grid, concurrent `DELETE` + bookmark cancellation, post-finalisation audit mirroring, ordered promotion).

### Phase 3 — Post-MVP Operational, Tenancy & Future Extensions
1. **ActorEnvelope / SO Envelope, Pluggable Auth & Policy Guards, Multi-Connector CDE & `identifier-access-check` (ADR 0034) *(Implemented)*:**
   - Implemented canonical **OrganisationEnvelope / ActorEnvelope** resolution (`BlobOrganisationEnvelopeStore` under `organisations/envelopes/{orgKey}.json`, `NullOrganisationEnvelopeStore`, `ActorEnvelopeResolver`) decoupling canonical `OrgKey` from rotating OAuth `client_id` / APIM `subscriptionId` credentials via `BoundActorIds`, `ExternalOrganisationId`, `ActorType`, `Status`, `AllowedSchemas`, `AllowedContractGroups`, and `AllowedEstablishmentIdentifiers`.
   - Implemented pluggable multi-auth `IActorIdentityProvider` (`OAuth2ActorIdentityProvider`, `FaUApiSubscriptionKeyIdentityProvider`, `CompositeActorIdentityResolver`), priority-ordered `IActorPolicy` (`SurveyorActorPolicy` + fail-closed `NullActorPolicy`), and automated Scrutor `SecurityGuardDecorator<,>` over `IGuardedRequest` / `SecurityGuardTarget` / `SecurityResource` / `ExecutionScope.GetOrLoadAsync` across all 9 Public submission and file use cases.
   - Added automated `WorkflowRunner` `CanRun` security gating (`IGuardedWorkflowStep`, `IWorkflowSecurityEvaluator`), multi-connector CDE view routing (`ICdeViewConnector`, `CompositeCdeViewProvider`, `blob-static` hosted CSV connector), and `IdentifierAccessCheckWorkflowStep` (`identifier-access-check`, `PlatformGoverned`, `DefaultEnabled = false`) wired immediately after `identifier-extraction`.
2. **Read-Only Admin Operational Dashboards (`[RequireRoles(AdminRoleKeys.Operator)]`, zero Landing RBAC) *(Implemented)*:**
   - **`/manage/alerts` & `/manage/alerts/{orgKey}` (Security Alerts):** Built over `organisations/security-flags/**` (`IOrganisationSecurityFlagStore.ListSummariesAsync()` / `ListFlagsAsync(orgKey)` joined with `IOrganisationEnvelopeStore` in `GetSecurityAlertsUseCase`): KPI strip, O(1) per-organisation `summary.json` rollup table, and filterable per-org incident drill-down showing Defender correlation IDs (with copy buttons), malware names, submission file links (`/manage/submissions/{id}#submission-files`), and strictly read-only quarantine path references (never downloading quarantined binaries).
   - **`/manage/workflow/bookmarks` (Async Workflows & Bookmarks):** Built over `workflow-bookmarks/**` (`IWorkflowBookmarkStore.ListAsync` in `GetWorkflowBookmarksUseCase`): KPI status strip (`Suspended`, `Overdue`, `TimedOut`, `Failed`, `Cancelled`, `Resumed`) with quick filters, pipeline/status/overdue/search filters, entity links to `/manage/submissions/{id}#submission-files`, elapsed wait times, `FailureSummary`, and copyable W3C `OriginTraceId` / `ResumedTraceId` for Application Insights investigation.
   - **`/manage/submissions` & `/manage/submissions/{id}`:** Added `OwnerOrgKey` column badge, organisation dropdown/search filter (`?orgKey=...`), and cross-links to `/manage/alerts/{orgKey}`.
3. **Scheduled `workflow-bookmarks` Timeout Sweeper & Event Grid DLQ Recovery:**
   - Timer-triggered sweeper querying `Suspended` bookmarks via `IWorkflowBookmarkStore.ListAsync(status: Suspended)`, applying ETag-guarded `MarkTimedOut(...)` for `IsExpiredAt(now)` records, distinguishing never-uploaded expired SAS windows (`AwaitingUpload` → persisted `Expired`) from stalled scans (`Scanning` past `ScanTimeoutMinutes`), and emitting alertable OTel metrics/logs without hard-deleting forensic bookmarks.
   - Admin/automated Event Grid `dlq` replay reusing Phase 2's ETag-guarded idempotent triage handlers.
4. **Queued Outbound M2M Webhooks & Additional Lifecycle Extensions:**
   - Queued outbound M2M webhooks (CloudEvents 1.0 + HMAC-SHA256) subscribing to `FileTriagedEvent` / `FilePromotedEvent` via `IPipelineDispatcher` + real `IPipelineQueue`, anchored to SO Envelopes.
   - Per-category `clientMetadata` JSON Schema validation, abandoned-draft Core content retention policy, and optional host split into `AzureFunctions.FileWorker`.
5. **Noted / Deferred Future Pipeline Seams *(No Action Planned Yet — Potential Infrastructure Responsibility)*:**
   - **AI Content Safety / Safeguarding (`file-content-safety`):** Adult/NSFW/violent content detection (e.g. Azure AI Content Safety over Private Endpoint) and school-photo safeguarding/PII detection (children's faces, number plates) behind `IFileContentSafetyScanner` + `NullFileContentSafetyScanner`. Deferred because infrastructure or downstream consumers may tap into file events to handle these centrally.
   - **Lossless Optimisation / EXIF Stripping (`file-lossless-optimisation`):** Header-only EXIF/GPS stripping vs byte-level optimisation (noting SHA-256 chain-of-custody trade-offs on immutable evidence originals). Deferred unless storage cost or downstream requirements justify mutating originals in EDC rather than generating derivatives in CDE/infrastructure.

### Repository Test Change Gate (`AGENTS.md`) — Existing Tests Requiring Explicit Developer Approval
Per `AGENTS.md`, brand-new test files require no prior approval, while edits to existing test files/shared fixtures must be approved with their planned diff first:
1. `test/EstateDataCollection.Tests.Unit/Architecture/FunctionEndpointAndEventArchitectureTests.cs` — asserts exact `IWorkflowStep` count (currently `7`; increases as Phase 1–2 file steps and `SubmissionFilesEnrichmentWorkflowStep` register).
2. `test/EstateDataCollection.Tests.Common/Fixtures/AzuriteFixture.cs` — container setup & `TestContainerPattern` cleanup for `landing`, `quarantine`, `organisations`, and `workflow-bookmarks`.
3. Any existing `FinaliseSubmissionUseCase`, `GetSubmissionStatusUseCase`, or `BlobSubmissionInfrastructure` unit/integration tests whose expected shapes or mock upload order change for `FilesSummary` or `PromoteToProcessedAsync` ordering.

---

## 11. Infrastructure Team Handoff Checklist

| Azure Resource | Configuration Required |
| :--- | :--- |
| **Core Storage Account (Existing)** | Remains **Private-Endpoint-only**. Add `organisations` (`Blob__Submission__OrganisationsContainerName=organisations`) and `workflow-bookmarks` (`Blob__Submission__WorkflowBookmarksContainerName=workflow-bookmarks`, with a **14–30 day Storage Lifecycle auto-delete rule** for support forensics retention). Align lifecycle/retention policy for abandoned draft binaries under `payloads/*/files/content/*` with draft submission retention policy. |
| **New Landing Storage Account** (`st...landing`) | Standard GPv2 (non-HNS), HTTPS-only, TLS 1.2+, **Shared Key Access disabled** (`allowSharedKeyAccess = false`), public blob HTTPS ingress enabled (for SO User Delegation SAS `PUT`). Containers: `landing` (required; 24h auto-delete lifecycle rule) and `quarantine` (optional; 30–90d retention — only used when `Blob__Landing__QuarantineContainerName` is set). |
| **Defender for Storage (Landing Account only)** | Enable Defender for Storage + **On-Upload Malware Scanning**; configure monthly GB cap; exclude `quarantine/` if present; route `Microsoft.Security.MalwareScanningResult` to an Event Grid Custom Topic in the same region. |
| **Managed Identity RBAC** | **Public Function MI:** `Storage Blob Delegator` + `Storage Blob Data Contributor` on Landing (`landing`, plus `quarantine` if enabled — supports User Delegation SAS minting and Entra `CopySourceAuthorization` quarantine copies) + existing Core `Storage Blob Data Contributor` (`payloads`, `processed`, `organisations`, `workflow-bookmarks`).<br/>**Admin Function MI:** No Landing Storage RBAC; Core read-only access only (`payloads`, `processed`, `organisations`, `workflow-bookmarks`).<br/>**SOC Group (if quarantine enabled):** `Storage Blob Data Reader` on Landing `quarantine` container only. |
| **Event Grid Subscriptions & DLQ** | (1) Defender Custom Topic (`Microsoft.Security.MalwareScanningResult`) → Public Function (`ProcessFileScanVerdictEvent`) with **Storage Dead-Letter container (`dlq`)**.<br/>(2) Landing System Topic (`Microsoft.Storage.BlobCreated`, subject prefix `/blobServices/default/containers/landing/`) → Public Function (`MarkFileScanningEvent`). |
| **Downstream CDE Triggers** | Filter processed-bundle ingestion on `processed/{partition}/schema={name}/v={v}/{submissionId}/payload.json`, written **strictly last** (after `files/*`, `manifest.json`, `audit/*`, and `session.json`). Post-finalisation audited operations also append immutable audit entries into `{bundlePrefix}audit/`. |
| **App Settings** | **Public Host Only:** `EDC_LANDING_STORAGE_BLOB_ENDPOINT`, `Blob__Landing__ContainerName=landing`, `Blob__Landing__QuarantineContainerName` *(optional — omit/blank to skip quarantine)*, `Blob__Landing__ExpectedEventGridTopic` *(optional)*.<br/>**Shared (`Files__*` & `Blob__Submission__*`):** `Files__Provider=AzureBlob`, `Blob__Submission__OrganisationsContainerName=organisations`, `Blob__Submission__WorkflowBookmarksContainerName=workflow-bookmarks`, `Files__DefaultSchemaFilesEnabled=false`, `Files__MaxFileSizeMb=50`, `Files__MaxSubmissionTotalSizeMb=500`, `Files__MaxFilesPerSubmission=100`, `Files__MaxTotalEnvelopesPerSubmission=500`, `Files__SasExpiryMinutes=15`, `Files__ScanTimeoutMinutes=30`, `Files__AllowGpsMetadataExtraction=false`, `Files__ReadAuditMode=ResponsesOnly`, `Files__Download__Enabled=false`. *(Do **not** configure `EDC_LANDING_STORAGE_BLOB_ENDPOINT` or `Blob__Landing__*` on `AzureFunctions.Admin`.)* |
