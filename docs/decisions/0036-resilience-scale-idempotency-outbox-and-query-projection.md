# ADR 0036: Resilience, Scale, Idempotency, Durable Outbox, and Metadata-Accelerated Query Projection

- **Status:** Accepted
- **Date:** 2026-12
- **Supersedes / Extends:** [ADR 0003](0003-multi-container-blob-storage-landing-zone.md), [ADR 0004](0004-session-based-draft-ingestion-and-schema-pinning.md), [ADR 0016](0016-self-healing-storage-container-initialisation.md), [ADR 0023](0023-dual-storage-file-management-and-defender-triage.md), [ADR 0025](0025-authentication-hardening-easyauth-and-actor-context.md), [ADR 0031](0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), [ADR 0034](0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)

---

## Context

Following the introduction of contract dialects ([ADR 0035](0035-contract-dialect-plugin-pattern.md)) and comprehensive security, performance, and process audits across the Public and Admin Function Apps, several structural improvements were identified to harden production resilience, eliminate scalability cliffs, and keep architectural boundaries crisp:

1. **Multi-tenant concurrency & browser boundary defence-in-depth:**
   - Concurrent `POST /submissions/{id}/files` requests could race quota checks (`MaxFilesPerSubmission` / `MaxTotalBytesPerSubmission`) without a per-submission lock.
   - `file-upload-preflight` suspension bookmarks keyed solely on `fileId` risked collision when callers supplied `clientFileId` (UUIDv7) across different submissions.
   - Admin middleware ordering previously ran `UseFunctionsMiddleware()` ahead of `AdminSecurityHeadersMiddleware`, leaving 413/500 responses without browser security headers, while `style-src` retained `'unsafe-inline'`.
   - Application-layer rate limiting, trusted reverse-proxy `X-Forwarded-Proto` CIDR boundaries, cryptographic double-submit CSRF tokens, opt-in fail-closed legacy unowned-submission gating (`ActorPolicyOptions`), and expired-upload cleanup were required for production defence-in-depth.

2. **Query scalability & single-pass validation efficiency:**
   - `BlobSubmissionQueryRepository.ListSubmissionsAsync` previously performed serial $N+1$ `session.json` downloads after scanning all payload blobs, and `BlobIdentifierIndexRepository` performed redundant `ExistsAsync` checks and serial sibling chunk downloads without schema-defined `KeyedArrayMergeRule`s.
   - Validation pipelines parsed identical JSON payload strings up to four times and repeatedly deep-cloned read-only ambient context subtrees.

3. **CI/CD verification & operational readiness:**
   - Post-deploy smoke checks previously logged non-200 HTTP statuses without failing the pipeline, allowing broken builds to auto-promote across environments.
   - Third-party GitHub Actions and Azurite container references used floating tags rather than immutable commit SHAs and OCI digests, and collected Cobertura coverage was discarded.

4. **Maintainable application patterns:**
   - `ISubmissionInfrastructure.PromoteToProcessedAsync` accumulated four cascading overloads driving nested conditional dispatch in `FinaliseSubmissionUseCase`.
   - Request-scoped storage caches were stored on `ExecutionScope.Current` (`AsyncLocal`), conflating observability/audit telemetry with mutable persistence caching.
   - Post-finalisation event dispatch (`SubmissionFinalisedEvent`, `FilePromotedEvent`) and asynchronous identifier-index upserts lacked durable retry guarantees on transient failure, and resource-creating POST endpoints lacked HTTP `Idempotency-Key` replay safety.

---

## Decision

We adopt the following coordinated standards across the platform:

1. **Per-Submission Leases, Scoped Bookmarks, Strict CSP/CSRF & Rate Limiting:**
   - Introduce `ISubmissionLeaseProvider` (`BlobSubmissionLeaseProvider` leasing `session.json`, with `NullSubmissionLeaseProvider` fallback) to serialise concurrent file-upload quota reservation in `InitFileUploadUseCase`.
   - Scope `file-upload-preflight` bookmark correlation keys to `{submissionId}_{fileId}` via `FileAwaitExternalScanWorkflowStep.BuildCorrelationKey`, maintaining a `submissionId`-verified fallback for in-flight legacy bookmarks.
   - Register security headers and bounded-memory `RateLimitingMiddleware` (`System.Threading.RateLimiting`) ahead of `UseFunctionsMiddleware()` on both hosts; eliminate `'unsafe-inline'` from both `script-src` and `style-src` on Admin UI; add stateless HMAC double-submit anti-forgery tokens (`AdminCsrfTokenService`) and CIDR-aware `ForwardedProtoResolver`; gate legacy unowned submissions via `ActorPolicyOptions.AllowLegacyUnownedSubmissions`; and expose Admin Automation cleanup (`POST /api/files/cleanup-expired`) for expired `AwaitingUpload` envelopes and overdue bookmarks while preserving ADR 0023 Landing isolation.

2. **Metadata-Accelerated Querying, Read-Index Seam & Single-Pass Validation:**
   - Stamp full ASCII-safe v2 summary metadata (`meta_v=2`, `is_finalised`, `owner_org_key`, `identifier_type`, `identifier_value`, `finalised_at_utc`) on `session.json` so `BlobSubmissionQueryRepository.ListSubmissionsAsync` serves v2 sessions with zero `session.json` downloads and downloads legacy blobs with bounded parallelism (`MaxDegreeOfParallelism = 8`).
   - Introduce `ISubmissionReadIndex` (`NullSubmissionReadIndex` default) and `ListSubmissionsPageAsync(SubmissionQueryPageRequest)` as the clean plug-in seam for an Azure Table Storage or indexed read projection when submission volume outgrows container-level listing.
   - Cache lazily parsed `JsonDocument` and read-only `JsonNode` on `PayloadContextItem` (disposed with `WorkflowContext`), implement `IJsonElementSchemaValidator` on `JsonSchemaNetValidator` and `IPreparsedBusinessLogicValidator` on `QualityRuleCoordinator`, share read-only ambient context references without redundant `DeepClone()`, parallelize sibling chunk assembly with schema `KeyedArrayMergeRule`s, and adopt `System.Text.Json` source generation (`PersistenceJsonSerializerContext`) + `PublishReadyToRun=true`.

3. **Hard-Failing Readiness Probes & Supply-Chain Integrity:**
   - Expose anonymous readiness probes (`GET /api/health` on Public, `GET /manage/health` on Admin) verifying Blob Storage reachability and auth configuration posture, paired with a bounded-retry failing smoke gate and optional staging-slot swap in `.github/actions/deploy-function`.
   - Pin all third-party GitHub Actions to 40-character commit SHAs, pin Azurite by OCI sha256 digest, enforce `TreatWarningsAsErrors`, `EnforceCodeStyleInBuild`, and `NuGetAuditMode=all` in `Directory.Build.props`, publish CodeQL & build provenance attestations, parse Cobertura coverage into PR summaries, and maintain reproducible micro-benchmarks (`test/EstateDataCollection.Benchmarks`) plus seeded parser/merger fuzzing.

4. **Command Objects, Explicit Scoped Request Cache, Shared Draft Assembler, Durable Outbox & Idempotency:**
   - Introduce `SaveDraftCommand` / `PromoteSubmissionCommand` and `ICommandSubmissionInfrastructure` (implemented by `BlobSubmissionInfrastructure`) with backwards-compatible extension dispatch so use cases never branch across telescoping overloads.
   - Separate request-scoped caching from `ExecutionScope.Current` via DI-scoped `ISubmissionRequestCache` (`SubmissionRequestCache`), centralise draft assembly and `ServerEnvelopeNormaliser` orchestration in `ISubmissionDraftAssembler`, and share container bootstrap caching via singleton `IStorageContainerEnsurer`.
   - Persist durable `WorkflowOutboxEntry` records via `IWorkflowOutboxStore` (`BlobWorkflowOutboxStore`) whenever post-promotion event dispatch or identifier-index upserts fail transiently, replayed with exponential backoff and dead-lettering via `ProcessWorkflowOutboxUseCase` (`POST /api/workflows/outbox/process`).
   - Support HTTP `Idempotency-Key` replay protection (`IIdempotencyStore` / `BlobIdempotencyStore` with request-fingerprint conflict detection) on `POST /api/submissions/{schemaName}` and `POST /api/submissions/{submissionId}/files`, adopt `TimeProvider` across submission/file use cases, narrow JSON exception boundaries to `JsonException`, catalogue all error codes in `ErrorCodes`, and enforce layer/middleware/SHA-pin invariants via automated architecture fitness tests.

---

## Consequences

### Positive
- Eliminates silent broken-release promotions, concurrent file-quota races, cross-submission bookmark collisions, inline style CSP exceptions, and serial $N+1$ submission listing stalls.
- Cuts multi-MB validation parse/allocation overhead and Azure Functions cold-start latency (ReadyToRun + source-generated JSON).
- Guarantees at-least-once replay for post-finalisation events and safe retries for mobile/field clients via `Idempotency-Key`, while enforcing Clean Architecture boundaries continuously in unit tests.

### Trade-offs & Operational Notes
- Production deployments using multi-instance scale-out should configure `Security:AdminAuth:AntiForgeryKey` (shared secret via Key Vault / App Configuration) so stateless Admin CSRF tokens remain valid across instances, and set `Security:ActorPolicy:AllowLegacyUnownedSubmissions=false` once legacy submissions have `OwnerOrgKey` backfilled.
- Operators should schedule periodic calls to Admin Automation endpoints `POST /api/files/cleanup-expired` and `POST /api/workflows/outbox/process` (e.g., via Azure Logic Apps or Container Apps Job) to sweep abandoned uploads and replay any transient outbox entries.
