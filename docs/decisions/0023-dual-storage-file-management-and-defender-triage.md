---
status: "accepted"
sub-status: "implemented"
date: 2026-12-15
decision-makers: ["Chris Kelly"]
---

# 23. Dual-Storage File Management, Permanent File Envelopes, and Public-Owned Defender Triage

> **Evolution Note:** Extended and refined by [ADR 0031](0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), [ADR 0032](0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md), and [ADR 0033](0033-consolidated-file-configuration-composable-file-pipelines-and-oss-inspection.md) for consolidated configuration (`Files` / `Blob:Landing`), composable file pipelines (`file-upload-preflight`, triage pipelines), coordinator-driven `IFileValidator`/`IFileInspector` plugins, `ambient.files.*` rule context, and event-driven lifecycle notifications.

## Context and Problem Statement

[ADR 0010](0010-direct-to-storage-landing-zone-and-user-delegation-sas.md) established the foundational decision to ingest large binary attachments directly into Azure Blob Storage via short-lived Entra ID User Delegation SAS tokens and asynchronous Microsoft Defender for Storage malware scanning rather than buffering binary payloads through HTTP application hosts.

Since ADR 0010 was written, EDC's production security, networking, and domain architecture has matured in several key ways:
1. **Private-Endpoint-Only Core Storage:** The Core EDC Storage Account (`schemas`, `payloads`, `processed`) sits behind an Azure Private Endpoint for internal application services, authorised support staff, and downstream CDE ingestion. External Surveying Organisations (SOs) cannot upload directly to a private-endpoint-only storage account via SAS.
2. **Host Segregation:** `EstateDataCollection.AzureFunctions.Public` owns the entire M2M ingestion lifecycle, while `EstateDataCollection.AzureFunctions.Admin` serves internal DfE operators via Easy Auth and should remain strictly **read-only** for submission file monitoring without holding Landing Storage credentials or handling untrusted file streams.
3. **Contract-Driven Submissions & Workflow Engine:** Not all schemas permit binary attachments, different survey schemas require different allowed file types/limits, and quality rules executed by the Workflow Engine need to validate against attached files.
4. **Forensic Auditability & Zero Unsafe Disclosure:** Every file lifecycle action (HTTP endpoint or background event) must be audited on the submission, a permanent file envelope must exist for every initiated upload even when unsafe binaries are automatically deleted, and no unsafe or sensitive Defender details may ever be exposed to external callers.

How should EDC pivot and extend ADR 0010 to support private-endpoint Core storage, configurable Landing/Quarantine topology, per-schema file policies, permanent file envelopes, and Workflow Engine rule validation?

## Decision Drivers

* **Core Network Isolation:** Untrusted external file bytes must never enter the Private-Endpoint-only Core Storage Account before passing Defender malware scanning and post-scan structural validation.
* **Least-Privilege Host Boundary:** All file management endpoints and triage workflows reside on the Public ingestion side; Admin remains strictly read-only for monitoring file status, audit trails, and security alerts.
* **Configurable Infrastructure & Policy:** Quarantine retention vs immediate deletion, file size/count limits, allowed file types, download availability, and audit verbosity must all be externally configurable via strongly-typed `IOption<T>` ([ADR 0007](0007-centralised-configuration-and-strongly-typed-options.md)), with schema-level overrides on `SchemaMetadata`.
* **Opt-In by Default:** Schemas do not accept file attachments unless explicitly enabled (`Files:DefaultSchemaFilesEnabled = false` by default).
* **Permanent File Envelopes & Universal Auditing:** Every initiated upload creates a permanent file envelope with a unique UUIDv7 `fileId`, and every HTTP call or background event records a `SubmissionAuditEntry` in `payloads/{submissionId}/audit/`.
* **Zero Unsafe Exposure:** Raw Defender malware names, internal blob paths, and quarantine locations are never returned by Public API endpoints.

## Considered Options

* **Option 1: Dual Storage Accounts (Public-Ingress Landing + Private Core), Public-Owned Endpoints & Co-Hosted Event Grid Triage, Permanent Envelopes, and Per-Schema `SchemaFilePolicy`**
* **Option 2: Same Dual Storage Architecture with a Dedicated Third Function App (`AzureFunctions.FileWorker`) for Event Grid Triage**
* **Option 3: Single Private Storage Account with Binary Streaming Proxied Through `AzureFunctions.Public` and APIM**

## Decision Outcome

Chosen option: **"Option 1: Dual Storage Accounts (Public-Ingress Landing + Private Core), Public-Owned Endpoints & Co-Hosted Event Grid Triage, Permanent Envelopes, and Per-Schema `SchemaFilePolicy`"**, because it preserves Core Private Endpoint isolation while avoiding unnecessary deployment topology complexity for MVP, and keeps all triage logic in clean Application/Infrastructure use cases behind a configurable toggle so extracting a dedicated worker host (Option 2) remains a low-friction future option if required.

### Key Architectural Decisions

1. **Dual Storage Account Topology:**
   - **Landing Storage Account (New):** Public HTTPS ingress enabled for direct external SO uploads via short-lived Entra ID User Delegation SAS (`Create | Write` only, Shared Key access disabled). Microsoft Defender for Storage On-Upload Malware Scanning is enabled on this account only.
     - `landing` container (`{submissionId}/{fileId}`): Ephemeral dropzone with a 24-hour lifecycle auto-delete rule.
     - `quarantine` container (`{orgKey}/{submissionId}/{fileId}` — **optional / infra-configurable**): Excluded from Defender re-scanning, retained 30–90 days for SOC read-only review. If quarantine is disabled or no quarantine container is configured, unsafe binaries are simply deleted immediately from `landing`.
   - **Core Storage Account (Existing — Private Endpoint Only):**
     - `payloads/{submissionId}/files/meta/{fileId}.json`: Permanent `SubmissionFileEnvelope` JSON records.
     - `payloads/{submissionId}/files/content/{fileId}`: Verified clean binaries moved from `landing` strictly after Defender returns `No threats found` and post-scan validation passes.
     - `payloads/{submissionId}/audit/{ts}_{eventId}.json`: Existing audit trail capturing every file endpoint and event.
     - `processed/{partition}/schema={name}/v={v}/{submissionId}/files/{fileId}_{sanitisedName}`: **Clean promoted binaries only**.
     - `processed/{partition}/schema={name}/v={v}/{submissionId}/manifest.json`: Frozen submission file manifest listing promoted clean files and safe, redacted mentions/counts of rejected/unsafe files (zero sensitive Defender details).
     - `processed/{partition}/schema={name}/v={v}/{submissionId}.json`: Written **last** with attachment metadata (`has_attachments`, `attachment_count`, `manifest_blob_path`) so downstream CDE triggers never race.
     - `organisations/security-flags/{orgKey}/{ts}_{eventId}.json`: Append-only security incident records keyed from `IActorContext.ActorId` (via `ActorContextExtensions.GetOwnerOrganisationKey()`, sanitised into a blob path segment inside `SubmissionBlobPathResolver`), ready to switch to DSI "Works with" / SO Envelope organisation IDs when available.

2. **Host Boundary (Public Ingestion vs Read-Only Admin):**
   - `EstateDataCollection.AzureFunctions.Public` hosts all file management HTTP routes (`POST /api/submissions/{id}/files`, `GET /api/submissions/{id}/files`, `GET /api/submissions/{id}/files/{fileId}`, `DELETE /api/submissions/{id}/files/{fileId}`, plus optional config-gated `GET .../content`), enriched submission status/check/finalise flows, and the Event Grid triage triggers (`BlobCreated` → `Scanning`, `MalwareScanningResult` → validate/promote or quarantine/delete).
   - `EstateDataCollection.AzureFunctions.Admin` exposes **no file mutation endpoints** and holds **no Landing Storage RBAC**. It renders read-only file envelopes, status summaries, audit trails, and organisation security alerts in `/manage/*`.

3. **Permanent File Envelopes & Automatic Deletion of Unsafe Binaries:**
   - Initiating an upload (`POST /files`) immediately persists a permanent `SubmissionFileEnvelope` with a new UUIDv7 `fileId`. Re-uploading a replacement always generates a new `fileId`.
   - When Defender reports `Malicious` (or post-scan verification marks a file `Invalid`), the binary is **automatically deleted** from `landing` (preceded by a same-account server-side copy to `quarantine` only when configured). The envelope is updated in place (`Status = Unsafe | Invalid`, `BinaryState = Deleted | QuarantinedAndDeletedFromLanding`, `BinaryDeletedAtUtc`) and never hard-deleted.
   - Public API responses project from a safe DTO that omits raw Defender malware names, internal blob names, and quarantine paths.

4. **Per-Schema File Policy (`SchemaFilePolicy`) & Workflow Engine Rule Integration:**
   - `SchemaMetadata` gains an optional `SchemaFilePolicy? FilePolicy` (defaulting to `Files:DefaultSchemaFilesEnabled = false` when omitted), parsed from ODCS `customProperties` (`filePolicy`) or Admin API DTOs, subject to monotonic platform policy ceilings ([ADR 0032](0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md)).
   - Schemas that opt in can define schema-specific allowed file extensions (strict subset of `Files:AllowedFileTypes`; always-denied extensions can never be permitted), size/count limits (clamped to platform ceilings), named categories, and finalisation behaviour for auto-deleted unsafe/invalid files (defaulting to non-blocking `AllowAutoDeleted`, with optional `BlockUntilDismissed`).
   - A new Workflow Engine enrichment step (`SubmissionFilesEnrichmentWorkflowStep`) injects an `ambient.files.*` (plus shorthand `files.*`) projection into `WorkflowContext` on submission evaluations (auto-enabled when `SchemaFilePolicy.Enabled == true`, and supporting `ambientFixtures["files"]` for schema regression testing).

5. **Universal Submission Auditing:**
   - Every file HTTP request and background triage event executes through an `IAuditedSubmissionRequest` use case wrapped by `ExecutionScopeDecorator<TResult, TRequest>`, recording `SubmissionAuditEntry` items into `payloads/{submissionId}/audit/` (and mirroring into `processed/{bundlePrefix}audit/` for finalised submissions). Read endpoints honour `Files:ReadAuditMode` (`None | ResponsesOnly | All`) via `ExecutionScope.SuppressAudit()`.

6. **Future-Iteration Seams (Out of Scope for Initial Delivery):**
   - Outbound M2M webhooks (dispatched as typed `IEvent`s — `FileTriagedEvent`, `FilePromotedEvent` — through `IPipelineDispatcher.DispatchEventAsync` rather than a dedicated notifier interface).
   - Non-destructive post-scan file size optimisation (parked behind an optional `SchemaConfigurable` pipeline step).
   - Public file content download (disabled by default via `Files:Download:Enabled = false`; when enabled, streams non-buffered bytes through `Public` since Core Storage is Private-Endpoint-only).

### Consequences

* Good, because the Core Storage Account stays 100% private behind its Private Endpoint with zero untrusted file bytes ever written to it.
* Good, because Admin remains strictly read-only for submission files and never requires Landing Storage permissions or processes untrusted uploads.
* Good, because every initiated upload leaves an immutable audit trail and persistent file envelope even after unsafe binaries are automatically deleted.
* Good, because schemas opt into file attachments explicitly and can constrain allowed file types and validate attachments directly through the existing Workflow Engine.
* Good, because quarantine vs pure deletion and every operational threshold is driven by configuration rather than hardcoded assumptions.
* Neutral, because co-hosting Event Grid triage triggers in `AzureFunctions.Public` means Public's Managed Identity holds Landing read/delete and optional quarantine write permissions; keeping the triage logic in clean Application use cases allows splitting into a dedicated `AzureFunctions.FileWorker` host (Option 2) later with minimal change.
* Bad, because introducing a second Storage Account adds one extra Azure resource, Event Grid subscription, and Managed Identity RBAC mapping for infrastructure teams to provision per environment.

### Confirmation

Compliance will be confirmed via:
- Startup options validation (`ValidateOnStart`) ensuring hosted environments fail closed if Landing storage uses shared keys or invalid limits/policies.
- Unit tests verifying `SchemaFilePolicy` allowlist/deny-list enforcement, User Delegation SAS scope/expiry, single-pass magic-byte/macro/size validation, safe Public DTO redaction (asserting malware names and internal blob paths are never serialised), and `$files` Workflow Engine rule evaluation.
- Ephemeral Azurite integration tests ([ADR 0021](0021-isolated-ephemeral-azurite-test-containers.md)) executing end-to-end SAS `PUT` uploads, simulated Clean/Malicious/Invalid scan verdicts (with and without quarantine configured), automatic unsafe deletion, universal audit entry persistence, and ordered CDE finalisation promotion.

## Pros and Cons of the Options

### Option 1: Dual Storage Accounts + Public-Hosted Triage (Chosen)

* Good, because Core Storage remains strictly private while SOs upload large files directly to Landing via User Delegation SAS.
* Good, because it preserves the existing 2-Function-App deployment topology (`Public` and `Admin`) and CI/CD pipelines.
* Good, because Flex Consumption scales HTTP and Event Grid triggers independently across worker instances.
* Neutral, because `Public` holds Landing read/delete permissions for triage alongside SAS minting.
* Bad, because high-memory post-scan workloads (if Phase 4 optimisation is later enabled) would share the Public Function App's instance memory profile until split.

### Option 2: Dual Storage Accounts + Dedicated `AzureFunctions.FileWorker` Host

* Good, because the internet-facing Public API only needs `Create | Write` SAS minting on `landing` and zero access to `quarantine` or unscanned blobs.
* Good, because background triage and future optimisation workers can be memory-sized independently of HTTP API instances.
* Bad, because it introduces a third Function App, deployment artifact, Managed Identity, and CI/CD pipeline before pilot traffic justifies the operational overhead.

### Option 3: Single Private Storage Account Proxied Through Public API + APIM

* Good, because no second Storage Account is required.
* Bad, because streaming 50–100MB+ files through APIM and Flex Consumption HTTP workers reintroduces timeout, buffering, and memory pressure risks explicitly rejected in ADR 0010.

## More Information

* Historical foundation: [ADR 0010: Direct-to-Storage Landing Zone with User Delegation SAS and Defender Quarantine](0010-direct-to-storage-landing-zone-and-user-delegation-sas.md)
* Related ADRs:
  * [ADR 0003: Multi-Container Blob Storage Landing Zone](0003-multi-container-blob-storage-landing-zone.md)
  * [ADR 0004: Session-Based Draft Ingestion and Schema Pinning](0004-session-based-draft-ingestion-and-schema-pinning.md)
  * [ADR 0007: Centralised Configuration and Strongly-Typed Options](0007-centralised-configuration-and-strongly-typed-options.md)
  * [ADR 0017: Server-Side Rendered Admin Portal & Consolidated Admin Host Boundary](0017-ssr-admin-portal-and-proxy-boundary.md)
  * [ADR 0021: Isolated Ephemeral Azurite Containers & Automatic Test Storage Cleanup](0021-isolated-ephemeral-azurite-test-containers.md)
* Implementation Blueprint: [`docs/plan/file_management_implementation_plan.md`](../plan/file_management_implementation_plan.md)
