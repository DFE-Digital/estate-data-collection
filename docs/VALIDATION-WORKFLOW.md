# Validation Workflow Steps, Engines & Pipelines

This guide documents the Estate Data Collection (EDC) validation pipelines, step lifecycle architecture, layered activation rules, current triggers, policies, and dedicated deep-dive pages for every **workflow step** and **validation engine**.

> **Live Workflow & Engine Discovery:**
> - **Workflow & Engine Catalog API:** `GET /api/workflows` (optional `?pipelineName=submission-finalise`, `GetWorkflowCatalogEndpoint` → `GetWorkflowCatalogUseCase`) returns all registered pipelines with their execution mode (`Direct` / `Queued`), bound triggers (`on:`), ordered step bindings with `<pipeline>.<step>` runtime addresses, layered activation defaults, live engine statuses, and per-schema step overrides.
> - **Admin Portal View:** `/manage/workflows` (`GetWorkflowsPage`) renders the same catalog interactively.
> - **Registered Engines API:** `GET /api/contracts/engines` (`GetValidationEnginesEndpoint` → `PayloadValidationService.GetRegisteredEngines()`) returns flat engine descriptors.

---

## 1. Workflow Steps & Validation Engines Index

### Runtime Workflow Steps (Built-In Submission Pipelines — 9 Steps)

| Order | Step | Step ID (`WorkflowStepIds`) | Engine ID(s) | Kind (`ValidationEngineKinds`) | Governance Tier | Code Default | Purpose |
| :---: | :--- | :--- | :--- | :--- | :--- | :---: | :--- |
| 1 | [Step 1: JSON Schema](workflow/json-schema.md) | `json-schema` | `json-schema` | `structural-schema` | `GroupGoverned` | **On** (`true`) | Validates JSON payload structure, types, closed-schema constraints, and formats against compiled JSON Schema (Draft 2020-12 / Draft-07). |
| 2 | [Step 2: Identifier Extraction](workflow/identifier-extraction.md) | `identifier-extraction` | `identifier-extractor` | `identifier-extraction` | `GroupGoverned` | **On** (`true`) | Extracts and validates the schema-configured establishment identifier (`URN`, `LAEstab`, `UKPRN`, custom pointer, or disabled via `None`). |
| 3 | [Step 3: Identifier Access Check](workflow/identifier-access-check.md) | `identifier-access-check` | `identifier-access-check` | `security-guard` | `PlatformGoverned` | **Off** (`false`) | Opt-in post-identifier guard verifying the authenticated organisation is allocated the extracted identifier via a configured CDE view (hosted CSV or live connector) or `OrganisationEnvelope.AllowedEstablishmentIdentifiers`. |
| 4 | [Step 4: Payload Entity Enrichment](workflow/payload-entity-enrichment.md) | `payload-entity-enrichment` | `payload-entity-enrichment` | `context-enrichment` | `SchemaConfigurable` | **Off** (`false`) | Opt-in extraction of payload-wide estate lookup collections (`valid_site_ids`, `valid_block_ids`, `valid_evidence_ids`) into `PayloadEntitiesContextItem` and ambient rule context. |
| 5 | [Step 5: Cross-Submission Enrichment](workflow/cross-submission-enrichment.md) | `cross-submission-enrichment` | `cross-submission-enrichment` | `context-enrichment` | `SchemaConfigurable` | **Off** (`false`) | Opt-in correlation of sibling `Draft` and `Finalised` submissions sharing the extracted identifier into `ambient.cross_submission.*`, enforcing `CrossSubmissionDraftPolicy` on finalisation and gating `identifier-index` writes. |
| 6 | [Step 6: Reference Data Enrichment](workflow/reference-data-enrichment.md) | `reference-data-enrichment` | `reference-data-enrichment` | `context-enrichment` | `SchemaConfigurable` | **Off** (`false`) | Opt-in loading of cached versioned JSON reference datasets from local disk / `reference-data` blob container (or dry-run fixtures) into `ambient.reference.*`. |
| 7 | [Step 7: CDE View Enrichment](workflow/cde-view-enrichment.md) | `cde-view-enrichment` | `cde-view-enrichment` | `context-enrichment` | `SchemaConfigurable` | **Off** (`false`) | Opt-in querying of medal-agnostic Common Data Environment (CDE) tabular views via `ICdeViewProvider` / `CompositeCdeViewProvider` (or `ambientFixtures.cde`) into `CdeViewResultsContextItem` and `ambient.cde.<alias>`. |
| 8 | Step 8: Submission Files Enrichment | `submission-files-enrichment` | `submission-files-enrichment` | `context-enrichment` | `SchemaConfigurable` | **Off** *(Auto-On when `SchemaFilePolicy.Enabled`)* | Projects submission attachment envelopes (`summary`, `items[]`, `byId`, `byCategory`, plain-string `status`, and `extractedMetadata`) into `ambient.files.*` and shorthand `files.*` (or `ambientFixtures.files`). |
| 9 | [Step 9: Quality Rules](workflow/quality-rules.md) | `quality-rules` | `jsonlogic`, `cel`, `unique` | `quality-rule` | `GroupGoverned` | **On** (`true`) | Orchestrates ordered runbook evaluation (`Stage`, `Order`, `DependsOn`, `StopOnFailure`), context enrichment (`RuleTargetResolver` + `IRuleContextEnricher`), and severity gating. |

### File Ingestion & Triage Pipelines (ADRs 0031–0033)

| Pipeline | Domain | Trigger Event | Ordered Steps (Governance Tier) |
| :--- | :--- | :--- | :--- |
| `file-upload-preflight` | `FileIngestion` | `FileUploadRequestedEvent` | `file-policy-validation` (`PlatformGoverned`) → `file-quota-check` (`PlatformGoverned`) → `file-await-external-scan` (`SecurityInvariant`, suspends with durable bookmark) |
| `file-clean-triage` | `FileTriage` | `FileScanCleanEvent` | `file-stream-integrity` (`SecurityInvariant`, ETag `IfMatch` + SHA-256) → `file-content-validation` (`PlatformGoverned`, `IFileValidatorCoordinator` running `magic-byte-validator`, `ooxml-macro-validator`, `pdf-header-validator`, `csv-encoding-validator`, `cad-gis-header-validator`) → `file-metadata-inspection` (`SchemaConfigurable`, Default: Off, `IFileInspectorCoordinator` running `image-metadata-inspector` & `pdf-metadata-inspector`) |
| `file-malicious-triage` | `FileTriage` | `FileScanMaliciousEvent` | `file-malicious-quarantine` (`PlatformGoverned`, skips unless `Blob:Landing:QuarantineContainerName` configured) → `file-landing-cleanup` (`SecurityInvariant`, `Always`) → `org-security-flag-recording` (`PlatformGoverned`, `Always`) |
| `file-scan-failed-triage` | `FileTriage` | `FileScanFailedEvent` | `file-landing-cleanup` (`SecurityInvariant`, `Always`) |

### Quality & Static Analysis Engines

| Engine | Engine ID | Kind (`ValidationEngineKinds`) | Pipeline | Role |
| :--- | :--- | :--- | :--- | :--- |
| [JsonLogic Quality Engine](workflow/engines/jsonlogic.md) | `jsonlogic` | `quality-rule` | Payload & Contract Verify | Default per-target declarative JSON-AST rule engine with automatic floating-point tolerance. |
| [CEL Quality Engine](workflow/engines/cel.md) | `cel` | `quality-rule` | Payload & Contract Verify | Per-target Common Expression Language engine (Celly) with `$parent`/`$ancestors`/`$root`/`$index` support, numeric tolerance, and iteration caps. |
| [Unique Combination Engine](workflow/engines/unique.md) | `unique` | `quality-rule` | Payload & Contract Verify | Built-in $O(N)$ batch composite uniqueness engine across target collections and ancestor fields. |
| [Contract Consistency Analyser](workflow/engines/contract-consistency-analyser.md) | `contract-consistency-analyser` | `contract-consistency` | Contract Verify only | Profile-driven static cross-check between JSON Schema AST, attached rules, and effective workflow step activation (6 checks with per-group `Off`/`Warning`/`Error` severities). |

---

## 2. Standardised Architecture (ADRs 0028–0034)

### 2.1 `WorkflowStepBase`, Automated `CanRun` Security Gate, and Runner-Managed Timing

Every composable workflow step inherits from `WorkflowStepBase : IWorkflowStep, IGuardedWorkflowStep` (`src/EstateDataCollection.Application/Workflow/Engine/WorkflowStepBase.cs`):

- **Canonical Address (`StepName` / `Address`):** Each step exposes a `public const string Address` (e.g. `"json-schema"`, `"identifier-access-check"`, `"cde-view-enrichment"`), referenced by `WorkflowStepIds` and workflow definitions.
- **Two-Phase Runner Lifecycle (`CanRun` + Security Gate → `ExecuteAsync`):**
  1. `WorkflowRunner` evaluates pipeline-level actor requirements (`WorkflowDefinition.RequiredActorTypes` / `RequiredActorPolicies`) via `IWorkflowSecurityEvaluator`, resolves effective enablement, and builds a `WorkflowStepExecutionContext` stamped with a structured `WorkflowStepAddress` (`<pipeline>.<step>`, extensible to `<pipeline>.<step>@<version><runtime>`).
  2. The runner invokes `step.CanRun(context, stepContext)` first. Base `CanRun` evaluates binding enablement, `EffectiveEnabled`, `SupportedOperations` / per-schema `Operations`, **`SupportedActorTypes`** (skipping cleanly with `StepRunDecision.Disabled` when the authenticated caller's `ActorType` is not listed), prerequisite `DependsOnSteps`, and `WorkflowStepCondition`. Steps may override `CanRun` to add preconditions (e.g. skipping when no views are configured or no identifier was extracted).
  3. When `CanRun` passes, `WorkflowRunner` runs `IWorkflowSecurityEvaluator.EvaluateStepAsync(...)` to enforce hard step security constraints (`[RequireActorTypes]`, `[RequireActorPolicies]`, `RequiredActorTypes`, `RequiredActorPolicies`, `RequiresSubmissionAuthorisation`, and `EvaluateSecurityAsync`). A security failure returns `StepRunDecision.Deny(Error)`, which **halts the pipeline fail-closed** with `WorkflowFailedInfo` and a `403` audit outcome.
  4. If `CanRun` returns a non-denial skip (`Disabled` / `Skip`), the runner invokes `step.RecordSkipped(...)` (when `RecordTrace == true`) and records a skipped `WorkflowStepOutcome` without executing step logic.
  5. Otherwise, the runner captures `StartedTimestamp = Stopwatch.GetTimestamp()` on `WorkflowStepExecutionContext` (and `WorkflowContext.StartedTimestamp` at pipeline start), invokes `step.ExecuteAsync(...)`, records `context.StepDurations[step.StepId]` (and `WorkflowContext.Elapsed`), and emits a runner-managed `ValidationEngineTrace` stamped with `RuntimeAddress` (unless `outcome.SuppressRunnerTrace == true`, as used by `QualityRulesWorkflowStep` which emits per-rule-engine traces).

### 2.2 `IBuiltInPipeline`, `IPipelineRegistry`, `IPipelineDispatcher` & Typed `IWorkflowContextItem`

Endpoints, events, and validation services (`PayloadValidationService` and `SchemaVerificationService`) execute pipelines through **`IPipelineDispatcher`** rather than letting schema metadata pick arbitrary pipelines:

1. Each built-in pipeline lives in its own self-contained file implementing **`IBuiltInPipeline`** (`SubmissionDraftPipeline`, `SubmissionStatusPipeline`, `SubmissionFinalisePipeline`, `SchemaVerifyPipeline`), declaring its canonical `Name`, `Mode` (`WorkflowExecutionMode.Direct` or `WorkflowExecutionMode.Queued`), `ErrorPolicy` (`WorkflowErrorPolicy.Soft` or `WorkflowErrorPolicy.Hard`), event `Triggers` (`WorkflowTriggerBinding.ForEvent<TEvent>()`), and inline `Steps`.
2. Scrutor discovers all `IBuiltInPipeline` implementations via DI (ADR 0011), and `BuiltInWorkflowDefinitionProvider` constructs immutable `WorkflowDefinition` records once at startup for `IPipelineRegistry` (future `.yml` workflow loaders plug into the same `IWorkflowDefinitionProvider` contract).
3. `IPipelineDispatcher` routes **`IEvent`** instances (typed `IEvent` records whose class/file name is the event name — e.g. `SubmissionDraftValidatingEvent`, `SubmissionFinaliseValidatingEvent`, `SchemaVerificationRequestedEvent`, and `SubmissionFinalisedEvent` — or dynamic `PipelineEvent` envelopes) by event name: `RunDirectForEventAsync(...)` executes the matching `Direct` pipeline inline inside an ambient **`ExecutionScope`** (tagging `workflow.trigger_event` plus run-specific metadata such as `schema.name`, `schema.version`, `fixture.id`), `RunDirectAsync(pipelineName, ...)` remains available for explicit pipeline invocation, and `DispatchEventAsync(...)` fans out `Queued` event subscribers via `IPipelineQueue`.
4. `WorkflowContext` is seeded with strongly-typed **`IWorkflowContextItem`** objects accessed via `SetItem<T>`, `TryGetItem<T>`, `GetItem<T>`, and `GetRequiredItem<T>`:
   - `PayloadContextItem` — raw JSON submission payload.
   - `SubmissionFlowContextItem` — submission ID, `IsDraftUpdate` flag, and sibling draft count.
   - `ActorContextItem` — active `IActorContext` and resolved `IActorPolicy` auto-attached by `PipelineDispatcher` for `CanRun` security gating and `$actor.*` CDE filter tokens.
   - `SubmissionSessionContextItem` — active cached `SubmissionSession` auto-attached by `PipelineDispatcher` when present on `ExecutionScope`.
   - `IdentifierContextItem` — `PayloadIdentifierExtractor.ExtractionEvaluation` produced by Step 2.
   - `PayloadEntitiesContextItem` — payload-wide `ValidSiteIds`, `ValidBlockIds`, `ValidEvidenceIds` produced by Step 4 (`payload-entity-enrichment`).
   - `CdeViewResultsContextItem` — loaded CDE view metadata, status, columns, truncation flags, and rows produced by Step 7 (`cde-view-enrichment`).

### 2.3 Layered Default-Off Step Activation Precedence

Optional enrichment steps default to **Off** (`DefaultEnabled = false`) so schemas that do not need them pay zero unnecessary I/O or index contention ([ADR 0028](decisions/0028-standardised-workflow-step-base-runner-factory-and-context-items.md)). Effective activation is resolved by `WorkflowStepActivationResolver.IsStepEnabled(...)` from lowest to highest precedence:

1. **Step code default** (`WorkflowStepBase.DefaultEnabled`: `true` for `json-schema`, `identifier-extraction`, `quality-rules`; `false` for `payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`).
2. **Instance configuration default** (`Validation:WorkflowStepDefaults:<stepName>` in `ValidationOptions`).
3. **Contract Group default** (`ContractGroups:Groups:<name>:StepDefaults:<stepName>` in `ContractGroupProfile`; `submission` is the built-in default, and custom internal groups are configured via `ContractGroups` — see [QA & Non-Submission Pipelines Spike](spikes/workflows/qa-and-non-submission-pipelines.md)).
4. **Per-schema / proforma override** (`SchemaValidationPolicy.Steps[stepName]`, configured via ODCS `customProperties` key `workflow.steps` or Admin API `validationPolicy.steps`; optional—omitting it falls back cleanly to layers 1–3).
5. **Runtime `step.CanRun(...)` gate** (binding enabled, operation filter, `DependsOnSteps`, `WorkflowStepCondition`, and step-specific guards).

> **Gated `identifier-index` Writes:** `UpdateSubmissionUseCase` (draft saves) and `FinaliseSubmissionUseCase` / `BlobSubmissionInfrastructure.PromoteToProcessedAsync` (finalisation) evaluate `WorkflowStepActivationResolver.IsStepEnabled("cross-submission-enrichment", ...)` before writing to `payloads/identifier-index/{type}/{value}.json`. Schemas that do not opt in to `cross-submission-enrichment` incur zero `identifier-index` reads or ETag writes.

### 2.4 Pure Null Object Providers (ADR 0030)

Optional infrastructure providers are always registered as non-null dependencies using the Pure Null Object pattern—never nullable (`= null`) constructor parameters or boolean `IsAvailable` checks:

| Abstraction | Production / Static Implementation | Pure Null Object Fallback | Behaviour When Unconfigured |
| :--- | :--- | :--- | :--- |
| `IIdentifierIndexRepository` | `BlobIdentifierIndexRepository` (`Infrastructure/Persistence/IdentifierIndexing/`) | `NullIdentifierIndexRepository` | Returns empty entry list / `null` sibling payload and no-op `Result.Success()` on upsert. |
| `IReferenceDataProvider` | `BlobReferenceDataProvider` (`Infrastructure/Workflow/ReferenceData/`) | `NullReferenceDataProvider` | Returns an empty dataset dictionary (`Result.Success`). |
| `ICdeViewProvider` | `BlobStaticCdeViewProvider` or multi-connector `CompositeCdeViewProvider` (`Infrastructure/Workflow/Cde/`) | `NullCdeViewProvider` | Returns `CdeViewResponse.Unconfigured(...)`, handled per query's `OnUnavailable` policy (`Skip`, `Warn`, `Fail`). |
| `IPipelineQueue` | Concrete queue transport (future Azure Storage Queue / Service Bus) | `NullPipelineQueue` | No-op `Result.Success()` when no asynchronous queue transport is configured. |

---

## 3. Pipelines & Execution Orchestration

The service runs **event-triggered validation pipelines** orchestrated through `IEvent`, `IPipelineDispatcher`, and `WorkflowRunner`:

1. **`submission-draft` (`SubmissionDraftPipeline`)** — `Direct` / `Soft` pipeline triggered by `SubmissionDraftValidatingEvent`, evaluating incremental draft payloads (`WorkflowOperationKind.SubmissionDraft`) with `QualityRules` gated on `NoCriticalIssues` and `DependsOnSteps: ["json-schema"]`.
2. **`submission-status` (`SubmissionStatusPipeline`)** — `Direct` / `Soft` pipeline triggered by `SubmissionStatusCheckingEvent`, evaluating merged draft payloads (`WorkflowOperationKind.SubmissionStatus`) for read-only readiness checks and Admin UI inspection with `CrossSubmissionDraftPolicy` parity and independent step/operation targeting.
3. **`submission-finalise` (`SubmissionFinalisePipeline`)** — `Direct` / `Hard` pipeline triggered by `SubmissionFinaliseValidatingEvent`, enforcing full strict validation (`WorkflowOperationKind.SubmissionFinalise`) and `CrossSubmissionDraftPolicy` prior to promoting the submission (followed by emitting `SubmissionFinalisedEvent` to queued subscribers).
4. **`schema-verify` (`SchemaVerifyPipeline`)** — `Direct` / `Soft` pipeline triggered by `SchemaVerificationRequestedEvent`, evaluating `.valid.json` / `.invalid.json` regression fixtures (`WorkflowOperationKind.SchemaVerify`) with `QualityRules` set to `RunCondition: Always`.

> **Pipeline `ErrorPolicy` vs. UseCase Enforcement:** Each pipeline declares `WorkflowErrorPolicy` (`Soft` or `Hard`), which flows onto `PayloadValidationReport` (`HasBlockingErrors` / `ShouldReject`) and `GET /api/workflows`. The pipeline controls step composition, operation kind, and declarative error posture, while the invoking UseCase enforces HTTP responses, persistence, and audit outcomes (e.g. `FinaliseSubmissionUseCase` rejects with `422` when `ShouldReject` is `true`, whereas `UpdateSubmissionUseCase`, `GetSubmissionStatusUseCase`, and `GetSubmissionDetailUseCase` return `200 OK` with pending errors).

### 3.1 Built-In Pipeline Definitions (`IBuiltInPipeline`)

Each built-in pipeline lives in its own `.cs` file under `src/EstateDataCollection.Application/Workflow/Pipelines/` and declares its `Name`, `Mode` (`Direct` / `Queued`), `ErrorPolicy` (`Soft` / `Hard`), `Triggers`, and inline `Steps`. New code pipelines are added by implementing `IBuiltInPipeline` (auto-discovered via Scrutor DI scanning); future declarative `.yml` pipelines plug into `IWorkflowDefinitionProvider`.

| # | Step | `Required` | `DefaultEnabled` | `submission-draft` / `submission-status` / `submission-finalise` | `schema-verify` |
| :---: | :--- | :---: | :---: | :--- | :--- |
| 1 | [`json-schema`](workflow/json-schema.md) | `true` | `true` | `Always` / — | `Always` / — |
| 2 | [`identifier-extraction`](workflow/identifier-extraction.md) | `true` | `true` | `Always` / — | `Always` / — |
| 3 | [`identifier-access-check`](workflow/identifier-access-check.md) | `false` | `false` *(PlatformGoverned)* | `Always` / — | `Always` / — |
| 4 | [`payload-entity-enrichment`](workflow/payload-entity-enrichment.md) | `false` | `false` | `Always` / — | `Always` / — |
| 5 | [`cross-submission-enrichment`](workflow/cross-submission-enrichment.md) | `false` | `false` | `Always` / — | `Always` / — |
| 6 | [`reference-data-enrichment`](workflow/reference-data-enrichment.md) | `false` | `false` | `Always` / — | `Always` / — |
| 7 | [`cde-view-enrichment`](workflow/cde-view-enrichment.md) | `false` | `false` | `Always` / — | `Always` / — |
| 8 | `submission-files-enrichment` | `false` | `false` *(auto-on if `filePolicy.enabled`)* | `Always` / — | `Always` / — |
| 9 | [`quality-rules`](workflow/quality-rules.md) | `true` | `true` | `NoCriticalIssues` / `["json-schema"]` | `Always` / — |

```mermaid
flowchart TD
    Start["IPipelineDispatcher.RunDirectForEventAsync(IEvent, input)"] --> S1["Step 1: json-schema (Default On)"]
    S1 --> S2["Step 2: identifier-extraction (Default On)"]
    S2 --> S3["Step 3: identifier-access-check (Opt-In, PlatformGoverned)"]
    S3 --> S4["Step 4: payload-entity-enrichment (Opt-In)"]
    S4 --> S5["Step 5: cross-submission-enrichment (Opt-In)"]
    S5 --> S6["Step 6: reference-data-enrichment (Opt-In)"]
    S6 --> S7["Step 7: cde-view-enrichment (Opt-In)"]
    S7 --> S8["Step 8: submission-files-enrichment (Auto-On if filePolicy.enabled)"]
    S8 --> Gate{"Submission pipeline: json-schema succeeded AND no Critical issues?"}
    Gate -- "No" --> Skip9["Record Skipped trace for quality-rules engines"]
    Gate -- "Yes (or SchemaVerify)" --> S9["Step 9: quality-rules (QualityRuleCoordinator)"]
    S9 --> Report["WorkflowContext.BuildReport() — Group issues by RuleSeverity and compute blocking errors"]
    Skip9 --> Report
```

#### Step Binding Conditions (`WorkflowStepCondition`)
Custom `WorkflowDefinition` pipelines can configure each `WorkflowStepBinding` with:
- `Always` — run unless a `DependsOnSteps` prerequisite failed.
- `NoCriticalIssues` — skip if any prior step recorded a `RuleSeverity.Critical` issue.
- `NoBlockingIssues` — skip if any prior step recorded an issue at or above `SchemaValidationPolicy.FailOnMinimumSeverity`.
- `PreviousStepSucceeded` — skip if the immediately preceding step returned `Succeeded: false`.

### 3.2 Contract Verification & Regression Pipeline (`SchemaVerificationService`)

Orchestrated by `SchemaVerificationService` (`src/EstateDataCollection.Application/Validation/Schemas/SchemaVerificationService.cs`) using the resolved `ContractGroupProfile`:

```mermaid
flowchart TD
    In["Candidate Contract (ODCS YAML or JSON Schema + Rules + Fixtures + Group)"] --> P1["1. Schema Compilation & Meta-Schema Check (JsonSchemaCompiler)"]
    P1 --> P2["2. Group-Profile Identifier Alignment Check (IdentifierSchemaValidator)"]
    P2 --> P3["3. Quality Rule Syntax Check (QualityRuleCoordinator.ValidateRulesSyntax)"]
    P3 --> P4["4. Profile-Driven Static Contract Analysis (ContractConsistencyAnalyser)"]
    P4 --> P5["5. Unified Fixture Evaluation via IPipelineDispatcher (schema-verify)"]
    P5 --> Out["Structured Verification Report (Errors, Warnings, Analyser Findings, Fixture Results & Engine Traces)"]
```

---

## 4. Current Triggers Matrix

### 4.1 Runtime Payload Validation Triggers (`IPipelineDispatcher` → `WorkflowRunner`)

| Surface | Trigger / Route | Use Case | Operation Kind | Pipeline & Notable Behaviour |
| :--- | :--- | :--- | :--- | :--- |
| **Public API** | `PUT /api/submissions/{submissionId}` | `UpdateSubmissionUseCase` | `SubmissionDraft` | Runs `submission-draft` (`Soft`). Merges timestamped draft chunks + incoming payload, runs `WorkflowRunner`, saves draft chunk/snapshot, and upserts `Draft` entry in `identifier-index` **only when `cross-submission-enrichment` is effectively enabled**. Non-blocking (`200 OK`). `CrossSubmissionDraftPolicy` is **not** enforced. |
| **Public API** | `GET /api/submissions/{submissionId}` | `GetSubmissionStatusUseCase` | `SubmissionStatus` | Runs `submission-status` (`Soft`). If session is still `Draft` and has payload, re-evaluates merged draft to compute `isReadyToFinalise` and `pendingErrors` (including `CrossSubmissionDraftPolicy`). (If already `Finalised`, skips validation.) |
| **Public API** | `GET /api/submissions/{submissionId}/check` | `GetSubmissionStatusUseCase` | `SubmissionStatus` | Runs `submission-status` (`Soft`). Same pre-finalise readiness check as status, tagged with `ActionName: "CheckSubmission"` in the audit trail. |
| **Public API** | `POST /api/submissions/{submissionId}/finalise` | `FinaliseSubmissionUseCase` | `SubmissionFinalise` | Runs `submission-finalise` (`Hard`). Runs full `WorkflowRunner` including `CrossSubmissionDraftPolicy` and `FailOnMinimumSeverity` gating. Returns `422 Unprocessable Entity` if `ShouldReject` is true; otherwise promotes bundle to `processed/` and updates `identifier-index` to `Finalised` **only when `cross-submission-enrichment` is effectively enabled**. |
| **Admin UI** | `GET /manage/submissions/{submissionId}` | `GetSubmissionDetailUseCase` | `SubmissionStatus` | Runs `submission-status` (`Soft`). For unfinalised submissions with a draft payload, evaluates the merged draft to render live pending issues and readiness state in the Submission Inspector. |

### 4.2 Contract Verification, Regression & Introspection Triggers

| Surface | Trigger / Route | Use Case | What Runs |
| :--- | :--- | :--- | :--- |
| **Admin API** | `GET /api/workflows` | `GetWorkflowCatalogUseCase` | Returns registered pipelines (`Name`, `Mode`, `ErrorPolicy`, `Triggers`), ordered step bindings (`<pipeline>.<step>`), layered activation defaults, live engine statuses, and per-schema step overrides (optional `?pipelineName=`). |
| **Admin UI** | `GET /manage/workflows` | `GetWorkflowCatalogUseCase` | Interactive Workflows & Engines inspector page. |
| **Admin UI** | `GET /manage/workflow/bookmarks` | `GetWorkflowBookmarksUseCase` | Read-only Async Workflow Bookmarks diagnostics (`Suspended`, overdue, `TimedOut`, `Failed`, `Cancelled`, `Resumed`) with submission links and copyable W3C Trace IDs. |
| **Admin UI** | `GET /manage/alerts` & `GET /manage/alerts/{orgKey}` | `GetSecurityAlertsUseCase` | Read-only Security Alerts dashboard over Core `organisations/security-flags/**` joined with `OrganisationEnvelope` metadata (zero Landing Storage access). |
| **Admin API** | `GET /api/contracts/engines` | `GetValidationEnginesUseCase` | Returns flat list of registered validation engine descriptors. |
| **Admin API** | `POST /api/contracts/verify` | `VerifySchemaUseCase` | Always-200 dry-run verification: schema compile, group-profile identifier alignment, rule syntax, `ContractConsistencyAnalyser`, and unified workflow fixture evaluation (with optional `ambientFixtures`, `validationPolicy`, and `group`). |
| **Admin UI** | `POST /manage/workbench/verify` | `VerifySchemaUseCase` | Workbench dry-run verification form submission. |
| **Admin API** | `POST /api/contracts/{schemaName}/versions/{version}` | `SubmitSchemaUseCase` | Full verification before persisting `Validated`, `Unvalidated` (warnings only), or `Invalid` (hard errors) schema metadata and error reports. |
| **Admin UI** | `POST /manage/workbench/submit` | `SubmitSchemaUseCase` | Workbench contract submission. |
| **Event Grid / Blob** | Blob created in `draft-schemas/{group}/[version/]{schemaName}.{ext}` (`IngestDraftSchemaEvent`) | `IngestDraftSchemaUseCase` | Event-driven ingestion applying `ContractGroupProfile` SemVer update policies, full verification, and automatic promotion/activation to `schemas/`. |
| **Admin API** | `PUT /api/contracts/{schemaName}/versions/{version}/tests` | `UpdateSchemaTestsUseCase` | Re-verifies updated `.valid.json` / `.invalid.json` suites against the immutable schema before saving fixtures (with rollback on write failure). |
| **Admin UI** | `POST /manage/contracts/{schemaName}/{version}/tests` | `UpdateSchemaTestsUseCase` | Regression Test Suite Editor save action. |
| **Admin API** | `POST /api/contracts/tests/run` | `RunSchemaTestsUseCase` | Executes live regression verification across all non-retired/non-deleted schemas (or a targeted schema version) and persists `LastTestRun*` diagnostics and engine traces onto `SchemaMetadata`. |
| **Admin UI** | `POST /manage/tests/run` & `POST /manage/contracts/{schemaName}/{version}/tests/run` | `RunSchemaTestsUseCase` | Dashboard "Run All Schema Tests" and per-version "Run Tests" buttons. |

---

## 5. Policy & Configuration Reference

### Per-Schema Policy (`SchemaValidationPolicy`)
Configured via Admin API (`validationPolicy` body property on verify/submit/schedule) or ODCS `customProperties` (parsed by `OdcsContractParser`; explicit API request `validationPolicy` takes precedence over ODCS `customProperties`):

| Property | ODCS `customProperties` Keys | Default | Effect |
| :--- | :--- | :--- | :--- |
| `FailOnMinimumSeverity` | `failOnMinimumSeverity`, `validation.failOnMinimumSeverity` | `Error` | Minimum `RuleSeverity` treated as blocking for `IsSuccessful` / `IsReadyToFinalise` (`Critical`, `Error`, `Warning`, `Info`). |
| `CrossSubmissionDraftPolicy` | `crossSubmissionDraftPolicy`, `validation.crossSubmissionDraftPolicy` | `WarnOnDraftReferences` | Governs `/finalise` behaviour when sibling drafts exist (`AllowDraftReferences`, `WarnOnDraftReferences`, `BlockFinaliseOnDraftReferences`). |
| `NumericToleranceOverride` | `numericToleranceOverride`, `validation.numericToleranceOverride` | `null` | Per-schema numeric comparison epsilon override (must be `>= 0`). |
| `Steps` | `workflow.steps`, `validation.workflow.steps`, `workflowSteps` | `{}` | Map of `<stepName>` → `{ enabled, operations?, settings? }` overriding instance and group defaults for individual workflow steps (e.g. enabling `cross-submission-enrichment`, `reference-data-enrichment`, `payload-entity-enrichment`, or `cde-view-enrichment` with `settings.views`). |

### Global & Group Options (`Validation`, `ContractGroups`, `CdeView`)

See [CONFIGURATION.md](CONFIGURATION.md) for the complete reference and App Configuration JSON seed. Key settings used by workflow steps:

| Setting | Default | Used By |
| :--- | :--- | :--- |
| `Validation:EnabledEngines` | `["jsonlogic", "cel", "unique"]` | `QualityRuleCoordinator` |
| `Validation:DefaultEngine` | `"jsonlogic"` | `QualityRuleCoordinator`, `QualityRulesWorkflowStep` |
| `Validation:UnknownEngineBehavior` | `Fail` | `QualityRuleCoordinator` (`Fail` or `Skip`) |
| `Validation:WorkflowStepDefaults:<stepName>` | `{}` (all opt-in steps `false`) | `WorkflowStepActivationResolver` (Layer 2 instance default) |
| `Validation:RunQualityRulesOnDraftUpdate` | `true` | [`quality-rules.md`](workflow/quality-rules.md) |
| `Validation:ValidateIdentifierOnDraftUpdate` | `true` | [`identifier-extraction.md`](workflow/identifier-extraction.md) |
| `Validation:RequireFormatValidation` | `true` | [`json-schema.md`](workflow/json-schema.md) |
| `Validation:AllowedMetaSchemas` | Draft 2020-12 & Draft-07 URIs | [`json-schema.md`](workflow/json-schema.md) / `SchemaVerificationService` |
| `Validation:RequireIdentifierOnFinalise` | `true` | [`identifier-extraction.md`](workflow/identifier-extraction.md) |
| `Validation:DefaultIdentifierType` / `DefaultIdentifierJsonPaths` | `"URN"` / `["school.urn", "urn"]` | [`identifier-extraction.md`](workflow/identifier-extraction.md) |
| `Validation:CelMaxIterations` | `10000` | [`engines/cel.md`](workflow/engines/cel.md) |
| `Validation:FloatArtifactEpsilon` / `CurrencyRoundingTolerance` | `1e-9` / `null` | [`engines/jsonlogic.md`](workflow/engines/jsonlogic.md), [`engines/cel.md`](workflow/engines/cel.md) |
| `Validation:ReferenceDataLocalPath` / `ReferenceDataCacheSeconds` | `null` / `300` | [`reference-data-enrichment.md`](workflow/reference-data-enrichment.md) |
| `ContractGroups:Groups:<name>:StepDefaults` / `AnalyserProfile` | Per-group (`submission` built-in; additional groups via configuration) | `WorkflowStepActivationResolver` (Layer 3), [`engines/contract-consistency-analyser.md`](workflow/engines/contract-consistency-analyser.md) |
| `CdeView:Provider` / `DefaultConnector` / `ViewRoutes` / `ContainerName` / `LocalPath` / `DefaultCacheSeconds` / `MaxMaterializedRows` / `IdentifierAccessCheck` | `Null` / `null` / `{}` / `"cde-views"` / `null` / `300` / `10000` / `null` | [`cde-view-enrichment.md`](workflow/cde-view-enrichment.md), [`identifier-access-check.md`](workflow/identifier-access-check.md) |
