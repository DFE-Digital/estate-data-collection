# Estate Data Collection (EDC) Platform
### Technical Architecture, Dynamic Contracts, Validation Workflow Engine & Infrastructure Guide

The **Estate Data Collection (EDC)** platform is a data ingestion and contract governance service built on **.NET 10** for the **Department for Education (DfE) Education Estates Directorate (EED)**. It ingests condition surveys and school estate returns, validates payloads through a pluggable **Validation Workflow Engine** against dynamic versioned contracts (**JSON Schema Draft 2020-12 / Draft-07**, **ODCS v3.2.0 YAML**, plus **JsonLogic**, **CEL**, and **`O(N)` `unique`** quality rule engines with 4-tier `RuleSeverity`), extracts schema-verified establishment identifiers, enriches rule contexts from cross-submission sibling indices and external reference datasets, promotes verified submissions as self-contained bundle folders for downstream **Common Data Environment (CDE)** ingestion, and provides a **DfE / GOV.UK SSR Admin Portal** for schema inspection, workbench verification, sign-off/tombstone lifecycle management, and automated regression testing.

---

## 1. High-Level System Architecture

The service follows **Clean Architecture** organized around generic **Use Cases** (`IUseCase<TResult, TRequest>`). Domain invariants and business orchestration are completely isolated from transport hosts (`AzureFunctions.Public` and `AzureFunctions.Admin`) and UI rendering (`EstateDataCollection.Admin.UI`).

```mermaid
flowchart TD
    classDef input stroke:#0288d1,stroke-width:4px;
    classDef host stroke:#512da8,stroke-width:4px;
    classDef ui stroke:#00695c,stroke-width:4px;
    classDef app stroke:#388e3c,stroke-width:4px;
    classDef domain stroke:#c2185b,stroke-width:4px;
    classDef infra stroke:#f57c00,stroke-width:4px;
    classDef storage stroke:#5d4037,stroke-width:4px;

    M2M["External Surveyors / M2M Clients"]:::input
    Operator["DfE Data / Estates Operators"]:::input
    EG["Azure Event Grid<br/>(BlobCreated on draft-schemas)"]:::input

    subgraph Hosts["Azure Functions v4 (.NET 10 Isolated Worker)"]
        F_PUB["<b>AzureFunctions.Public</b> (:7071)<br/>• /api/contracts* (active default + upcoming/retired filters)<br/>• /api/submissions* &amp; /api/submissions/{id}/files*<br/>• /api/about &amp; /api/openapi/*<br/>• Defender Scan Event Grid Handlers"]:::host
        F_ADM["<b>AzureFunctions.Admin</b> (:7072)<br/>• /api/contracts* &amp; /api/contracts/verify (Always 200)<br/>• /api/contracts/.../signoff &amp; DELETE .../versions/{v}<br/>• /api/contracts/tests/run &amp; .../tests &amp; /contracts/engines<br/>• /manage/* (SSR HTML) &amp; /assets/*<br/>• IngestDraftSchemaEvent"]:::host
    end

    subgraph Dialects["Contract Dialect Plugins (ADR 0035)"]
        DIA["EstateDataCollection.Dialects.EdcSurveyV1<br/>Isolated IContractDialect + Built-in Rule Functions<br/>&amp; Companion Reference-Data Parsing"]:::app
    end

    subgraph AdminUI["EstateDataCollection.Admin.UI (Razor Class Library)"]
        RCR["RazorComponentRenderer<br/>Zero-Logic .razor Pages &amp; Components<br/>Presentation ViewModels (Models/ViewModels)"]:::ui
    end

    subgraph Application["Application Layer (IUseCase + Workflow Pipeline)"]
        UC_SUB["CreateSubmission / UpdateSubmission<br/>GetSubmissionStatus / FinaliseSubmission"]:::app
        UC_SCH["GetSchemas / GetSchemaDetail / VerifySchema<br/>SubmitSchema / ScheduleSchema / SignOffSchema<br/>DeleteSchemaVersion / IngestDraftSchema"]:::app
        UC_TST["UpdateSchemaTests / RunSchemaTests<br/>IValidationWorkflowRunner + IWorkflowStep<br/>ContractConsistencyAnalyser"]:::app
    end

    subgraph Domain["Domain Layer (Enterprise Invariants)"]
        D_SCH["SchemaMetadata &amp; Lifecycle State Machine<br/>SchemaIdentifierConfig &amp; SchemaValidationPolicy<br/>SchemaErrorReport &amp; InvalidFixtureParser"]:::domain
        D_SUB["SubmissionSession &amp; DraftPayloadMerger<br/>SubmissionIdentifier &amp; Audit Entries"]:::domain
    end

    subgraph Infrastructure["Infrastructure Layer (Adapters & Engines)"]
        VAL["JsonSchemaNetValidator &amp; OdcsContractParser (v3.2.0)<br/>QualityRuleCoordinator (Stage/Order/DependsOn)<br/>JsonLogic, CEL &amp; UniqueCombination Engines<br/>RuleTargetResolver ($parent/$ancestors/$root/$index)"]:::infra
        REG["BlobSchemaRegistry (IMemoryCache + Blob)<br/>BlobSubmissionInfrastructure &amp; BlobSubmissionAuditStore<br/>BlobIdentifierIndexRepository &amp; BlobReferenceDataProvider"]:::infra
    end

    subgraph Storage["Azure Blob Storage / Azurite"]
        C_DRF[("draft-schemas<br/>Staging Dropzone")]:::storage
        C_SCH[("schemas<br/>Contracts, Rules, Fixtures, Meta &amp; Error Reports")]:::storage
        C_PAY[("payloads<br/>Sessions, Drafts, Audit &amp; identifier-index/")]:::storage
        C_PRO[("processed<br/>Self-Contained CDE Bundle Folders")]:::storage
        C_REF[("reference-data<br/>Versioned Lookup Datasets")]:::storage
    end

    M2M --> F_PUB
    Operator --> F_ADM
    M2M --> F_ADM
    EG --> F_ADM

    F_ADM --> AdminUI
    F_PUB --> Application
    F_ADM --> Application
    F_PUB --> Dialects
    F_ADM --> Dialects
    Dialects --> Application

    Application --> Domain
    Application --> Infrastructure
    Infrastructure --> Storage
```

---

## 2. Infrastructure & Storage Topology

Persistence is decoupled across five Azure Blob Storage containers separating draft staging, immutable contract artefacts, active survey scratchpads (with sibling identifier indices), versioned reference datasets, and sealed CDE-ready submission bundle folders:

```mermaid
graph LR
    classDef draft stroke:#6a1b9a,stroke-width:4px;
    classDef schemas stroke:#fbc02d,stroke-width:4px;
    classDef payloads stroke:#f57c00,stroke-width:4px;
    classDef processed stroke:#00796b,stroke-width:4px;
    classDef refdata stroke:#0277bd,stroke-width:4px;

    subgraph D_Container["Container: draft-schemas"]
        D1["{schemaName}/v{version}/{file}.odcs.yaml|.schema.json|.rules.json<br/>(JSON overrides YAML; + {blob}.error.json on parse/conflict failure)"]:::draft
    end

    subgraph S_Container["Container: schemas"]
        S1["{schemaName}/v{version}.schema.json (JSON Schema)<br/>{schemaName}/v{version}.rules.json (JsonLogic, CEL &amp; Unique)<br/>{schemaName}/v{version}.odcs.yaml (Source ODCS YAML)"]:::schemas
        S2["{schemaName}/v{version}.meta.json (State, Policy, IdentifierConfig, SignOff/Delete)<br/>{schemaName}/v{version}.error.json (Invalid/Unvalidated/Tombstone Diagnostics)<br/>{schemaName}/v{version}.valid.json &amp; .invalid.json (Test Fixtures)"]:::schemas
    end

    subgraph P_Container["Container: payloads (Working Zone & Index)"]
        P1["{submissionId}/session.json (Lookup Pointer + ProcessedBundlePrefix)<br/>{submissionId}/draft.json, drafts/*.json, audit/*.json<br/>identifier-index/{idType}/{idValue}.json (Cross-Submission Index)"]:::payloads
    end

    subgraph R_Container["Container: reference-data"]
        R1["{schemaOrDomain}/{dataset}.json<br/>(Cached Reference Lookup Tables)"]:::refdata
    end

    subgraph Pr_Container["Container: processed (Canonical CDE Bundle)"]
        Pr1["{idType}={establishmentId}/schema={name}/v={v}/{submissionId}/<br/>├── payload.json (SHA-256 + ReadyForCde)<br/>├── session.json (Finalised Envelope)<br/>└── audit/{ts}_{eventId}.json (Full Mirrored Audit Trail)"]:::processed
    end
```

### Container Directory Conventions & Responsibilities

| Container | Blob Path Pattern(s) | Responsibility | Lifecycle |
| :--- | :--- | :--- | :--- |
| **`draft-schemas`** | `{file}.odcs.yaml`, `{file}.schema.json`, `{file}.rules.json`, `{file}.error.json` | Event Grid-watched dropzone for dual YAML/JSON draft ingestion (with JSON-over-YAML precedence and companion cleanup). | **Staging** |
| **`schemas`** | `{schemaName}/v{version}.schema.json`<br/>`{schemaName}/v{version}.rules.json`<br/>`{schemaName}/v{version}.odcs.yaml`<br/>`{schemaName}/v{version}.meta.json`<br/>`{schemaName}/v{version}.error.json`<br/>`{schemaName}/v{version}.valid.json`<br/>`{schemaName}/v{version}.invalid.json` | Immutable schema contracts, compiled quality rules, `SchemaValidationPolicy`, identifier metadata, diagnostic `.error.json` reports, test run telemetry, and mutable golden regression test fixture arrays. On `DELETE`, contract/fixture blobs are removed while `.meta.json` (`State = Deleted`) and `.error.json` remain as permanent version-reservation tombstones (`409 Conflict` on version reuse). | **Contracts Immutable**; **Test fixtures mutable** via verified `UpdateSchemaTests` |
| **`payloads`** | `{submissionId}/session.json`<br/>`{submissionId}/draft.json`<br/>`{submissionId}/drafts/*.json`<br/>`{submissionId}/audit/*.json`<br/>`identifier-index/{type}/{value}.json` | Holding workspace for active survey sessions, timestamped draft chunks, audit trail, lookup pointers (`ProcessedBundlePrefix`), and the lightweight cross-submission establishment identifier index. | **Working / Lookup**. `draft.json` deleted on promotion; `session.json` retained as O(1) lookup pointer |
| **`reference-data`** | `{schemaOrDomain}/{dataset}.json` | Versioned reference lookup datasets (e.g. `ccd-elemental-v3/product-types.json`, `repair-items-by-product-type.json`) injected into `ambient.reference.*` with in-memory TTL caching. | **Reference Store** |
| **`processed`** | `urn={establishmentIdentifier}/schema={name}/v={v}/{submissionId}/payload.json`<br/>`{idType}={establishmentIdentifier}/.../session.json`<br/>`{idType}={establishmentIdentifier}/.../audit/*.json`<br/>`unidentified/schema={name}/v={v}/{submissionId}/...` | Self-contained finalised submission bundle folder containing the merged payload (`ReadyForCde` + SHA-256), finalised session envelope, and complete mirrored audit trail, partitioned by configured `SchemaIdentifierConfig` ([ADR 0019](docs/decisions/0019-configurable-schema-verified-identifier-partitioning.md)). | **Permanent Canonical Record** |

---

## 3. Pluggable Validation Workflow Pipeline, Governance & File Triage

> For a complete breakdown of every workflow step, validation engine, enricher, trigger, governance tier, and pipeline, see [Validation Workflow Steps, Engines & Pipelines](docs/VALIDATION-WORKFLOW.md).

Payloads, file uploads, and contract verification fixtures share a modular, context-item-driven workflow engine (`IValidationWorkflowRunner` / `WorkflowStepBase` / `WorkflowContext`) governed by three security tiers (`SecurityInvariant`, `PlatformGoverned`, `GroupGoverned` — [ADR 0032](docs/decisions/0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md)), durable workflow bookmarks ([ADR 0031](docs/decisions/0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md)), and automated `IGuardedRequest` / `IActorPolicy` multi-tenant guards ([ADR 0034](docs/decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)):

1. **Step 1 — `json-schema` (`JsonSchemaWorkflowStep` → `JsonSchemaNetValidator`):** Evaluates JSON Schema Draft 2020-12 or Draft-07 using isolated per-compile registries (`JsonSchemaCompiler`) so repeated `$id` URIs across versions never collide.
2. **Step 2 — `identifier-extraction` & `identifier-access-check` (`IdentifierExtractionWorkflowStep`, `IdentifierAccessCheckWorkflowStep`):** Extracts the submission's establishment identifier (`SchemaIdentifierConfig`, supporting direct or indirect pointer lookup) and verifies organisation allocation against multi-connector CDE views (`CompositeCdeViewProvider`, `PlatformGoverned`).
3. **Step 3 — `cross-submission-enrichment` (`CrossSubmissionEnrichmentWorkflowStep` → `BlobIdentifierIndexRepository`):** Reads tenant-isolated (`OwnerOrgKey`) sibling draft and finalised payloads for the same establishment, injecting `ambient.cross_submission.*` and enforcing `CrossSubmissionDraftPolicy` on `/finalise`.
4. **Step 4 — `reference-data-enrichment`, `payload-entity-enrichment` & `submission-files-enrichment`:** Injects cached reference datasets (`ambient.reference.*`), extracted payload entities, and verified uploaded file metadata (`ambient.files.*`).
5. **Step 5 — `quality-rules` (`QualityRulesWorkflowStep` → `QualityRuleCoordinator`):**
   - Evaluates **all four `RuleSeverity` tiers** (`Critical`, `Error`, `Warning`, `Info`), topologically sorted by `(Stage, Order)` honoring `DependsOn` and `StopOnFailure`.
   - Dispatches uniformly across **`jsonlogic`** (`JsonLogicQualityEngine`), **`cel`** (`CelQualityEngine`), **`O(N)` `unique`** (`UniqueCombinationQualityEngine`), **`file-manifest`** cross-verification, and pluggable **`IContractDialect`** dynamic rule evaluators ([ADR 0035](docs/decisions/0035-contract-dialect-plugin-pattern.md)).
6. **File Upload & Defender Triage Pipelines ([ADR 0023](docs/decisions/0023-dual-storage-file-management-and-defender-triage.md), [ADR 0033](docs/decisions/0033-consolidated-file-configuration-composable-file-pipelines-and-oss-inspection.md)):** Direct-to-Landing uploads via Entra User Delegation SAS trigger Event Grid handlers (`MarkFileScanning`, `ProcessFileScanVerdict`) that verify ETag integrity, run pluggable validators/inspectors (`MagicByte`, `PdfHeader`, `OoxmlMacro`, `CsvUtf8`, `PdfFileInspector`), and promote verified files into `processed/{bundlePrefix}files/` alongside `manifest.json`.

```mermaid
flowchart TD
    classDef route stroke:#0288d1,stroke-width:4px;
    classDef check stroke:#f57c00,stroke-width:4px;
    classDef blob stroke:#7b1fa2,stroke-width:4px;
    classDef action stroke:#388e3c,stroke-width:4px;

    subgraph Step1["Step 1: Session Handshake & Version Pinning"]
        R1["POST /api/submissions/{schemaName}?version=x"]:::route --> A1["Resolve Active or Explicit Version"]:::action
        A1 --> B1[("payloads/{submissionId}/session.json<br/>(Pins Version, Policy &amp; IdentifierConfig)")]:::blob
        B1 --> RESP1["201 Created (submissionId, pinnedVersion)"]:::action
    end

    subgraph Step2["Step 2: Iterative Draft Saves (Non-blocking)"]
        R2["PUT /api/submissions/{submissionId}"]:::route --> A2["Merge drafts &amp; upsert identifier-index (Draft)"]:::action
        A2 --> V2["Run WorkflowRunner (5 steps)<br/>Schema → Identifier → Cross-Sub → RefData → QualityRules"]:::action
        V2 --> B2[("payloads/{submissionId}/drafts/*.json + draft.json")]:::blob
        B2 --> RESP2["200 OK (isSuccessful, issues{}, pendingErrors[])"]:::action
    end

    subgraph Step3["Step 3: Strict Finalisation & Bundle Promotion"]
        R3["POST /api/submissions/{submissionId}/finalise"]:::route --> C3{"No issues &lt;= FailOnMinimumSeverity<br/>&amp; DraftPolicy satisfied?"}:::check
        C3 -- "NO" --> ERR3["422 Unprocessable Entity<br/>(Draft remains in payloads/)"]:::check
        C3 -- "YES" --> A3["Compute SHA-256, promote bundle &amp; update identifier-index (Finalised)"]:::action
        A3 --> B3[("processed/{partition}/schema=.../{id}/<br/>payload.json, session.json, audit/*.json")]:::blob
        B3 --> DEL3["Delete draft.json &amp; mirror Finalise audit entry"]:::action
        DEL3 --> RESP3["200 OK (Finalised / ReadyForCde)"]:::action
    end

    Step1 --> Step2 --> Step3
```

---

## 4. Schema Lifecycle, Verification, Contract Consistency & Stored Regression Tests

Schemas support ODCS v3.2.0 YAML contracts or raw JSON Schema + companion `.rules.json` arrays. `POST /api/contracts/verify` **always returns `200 OK`** with a full structured diagnostic report (`issues` grouped by severity, `ContractConsistencyAnalyser` findings covering path/casing mismatches, enum/literal mismatches, runbook dependency cycles, severity threshold inversions, and required-vs-conditional conflicts, plus fixture outcomes and per-engine traces).

```mermaid
stateDiagram-v2
    direction TB

    [*] --> Ingesting : HTTP Submit or Event Grid Draft Drop
    Ingesting --> Conflict409 : Version key exists (incl. Deleted tombstone)
    Ingesting --> Invalid : Hard errors (.meta.json + .error.json persisted)
    Ingesting --> Unvalidated : Warnings only (.meta.json + .error.json persisted)
    Ingesting --> Validated : 0 hard errors &amp; 0 warnings

    Invalid --> Deleted : DELETE version (retains .meta.json + .error.json)
    Unvalidated --> Validated : PATCH .../signoff (records SignedOffBy/AtUtc)
    Unvalidated --> Deleted : DELETE version (retains .meta.json + .error.json)
    Validated --> Deleted : DELETE version (retains .meta.json + .error.json)
    Validated --> Scheduled : ScheduleSchema (EffectiveFromUtc > Now)
    Validated --> Active : ScheduleSchema (EffectiveFromUtc <= Now)

    Scheduled --> Active : System clock passes EffectiveFromUtc
    Active --> Deprecated : Superseded or Deprecated via ScheduleSchema
    Deprecated --> Retired : Cut-off date reached or Retired (409 on edits)
    Deleted --> Conflict409 : Subsequent v drop rejected (must push v+1)
```

### Stored Regression Test Suites & Soft Warnings ([ADR 0020](docs/decisions/0020-schema-regression-test-suites-and-soft-warnings.md) & [ADR 0022](docs/decisions/0022-authoring-schema-test-fixtures-and-expected-errors.md))

- **Live Test Runs (`RunSchemaTestsUseCase` / `POST /api/contracts/tests/run`):** Evaluates all non-retired/non-deleted schemas (or a single schema version) through the verification pipeline and persists `LastTestRunAtUtc`, `LastTestRunAppVersion`, `LastTestRunPassed`, `LastTestRunErrors`, `LastTestRunInvalidFixtures`, `LastTestRunWarnings`, and `LastTestRunEngineTraces` onto `SchemaMetadata`.
- **Fixture Mutability (`UpdateSchemaTestsUseCase` / `PUT /api/contracts/{schemaName}/versions/{version}/tests`):** Allows teams to add or update `.valid.json` and `.invalid.json` test suites for existing schema versions after passing full verification—with automatic blob rollback on write failure—without altering the immutable contract.
- **Expected-Error Assertions & Soft Warnings (`InvalidFixtureParser`):**
  - Negative test entries support an annotated wrapper: `{"description": "...", "payload": {...}, "expectedErrors": ["RULE-..."]}`.
  - Assertions match case-insensitive substrings against runtime diagnostics (`[Rule:<Id>]`, `[Schema]`, `[Identifier]`, `[JSON]`). Every token in `expectedErrors` must match.
  - Bare negative payloads without `expectedErrors` remain non-blocking: they pass if they fail validation and emit a **soft warning** (`"Failed — unknown if expected"`) surfacing all triggered error strings so authors can promote them to explicit assertions.

---

## 5. Admin Portal Architecture ([ADR 0017](docs/decisions/0017-ssr-admin-portal-and-proxy-boundary.md) & [ADR 0018](docs/decisions/0018-zero-logic-razor-views-and-presentation-viewmodels.md))

- **Pure Static SSR + Progressive Enhancement:** [`EstateDataCollection.AzureFunctions.Admin`](src/EstateDataCollection.AzureFunctions.Admin) hosts the SSR portal routes (`/manage/*`, `/assets/*`), rendering compliant GOV.UK Frontend / DfE Branding HTML via [`RazorComponentRenderer`](src/EstateDataCollection.Admin.UI/Rendering/RazorComponentRenderer.cs) (`HtmlRenderer`) and serving embedded CSS, fonts, images, and minimal vanilla JS (`workbench.js`) directly from `EstateDataCollection.Admin.UI` via `StaticAssetEndpoint`.
- **Unified In-Process Host (`"routePrefix": ""`):** Admin UI endpoints resolve `IUseCase<TResult, TRequest>` directly in-process inside `EstateDataCollection.AzureFunctions.Admin` (protected by `[RequireRoles(AdminRoleKeys.Operator)]` via `FunctionPageBase`), while JSON API routes retain explicit `api/...` route prefixes with `AuthorizationLevel.Function` and `[RequireRoles(AdminRoleKeys.Automation)]`.
- **Zero-Logic `.razor` Templates:** Every `.razor` page and component binds exclusively to precomputed properties, boolean flags, and child projection records in `EstateDataCollection.Admin.UI/Models/ViewModels/*.cs`. No `@{ ... }` blocks, helper methods, LINQ, URL encoding, or date/JSON formatting exist inside `.razor` templates.
- **Portal Routes:**
  - `GET /manage` — Schema catalogue dashboard with `SchemaSectionCard` lifecycle/test status badges (`Invalid`, `Unvalidated`, `Validated`, `Scheduled`, `Active`, `Deprecated`, `Retired`, `Deleted`) and global `POST /manage/tests/run` trigger.
  - `GET/POST /manage/workbench` & `POST /manage/workbench/verify` — Interactive ODCS/JSON Schema authoring, auto-discovered identifier selection, severity-grouped `issues` & consistency analyser diagnostics, and dry-run verification.
  - `GET /manage/contracts/{schemaName}/` & `.../details` — Version overview, `.error.json` diagnostics panel, interactive schema field tree, quality rules viewer, `Unvalidated` sign-off (`POST .../signoff`), `Deleted` tombstone action (`POST .../delete`), and raw contract preview.
  - `GET/POST /manage/contracts/{schemaName}/{version}/schedule` — Lifecycle window, validation policy, and identifier configuration management.
  - `GET/POST /manage/contracts/{schemaName}/{version}/tests` & `.../tests/run` — Stored fixture viewer, inline test editor, and per-version test execution.
  - `GET /manage/submissions` & `GET /manage/submissions/{submissionId}` — Submission inspector displaying severity-grouped pending/audit issues, per-step workflow traces, processed bundle path, and caller actor metadata.
  - `GET /manage/workflows`, `GET /manage/workflows/bookmarks`, `GET /manage/alerts` — Workflow/engine/dialect catalogue, durable workflow bookmarks, and organisation security alerts.

---

## 6. Unified API Response Envelope

Every HTTP API endpoint returns a consistent `ApiResponse<T>` contract (`Successful`, `Data`, and RFC 7807 `ProblemDetails` on failure):

#### Success Pattern (`200 OK` / `201 Created`):
```json
{
  "successful": true,
  "data": {
    "submissionId": "0192e2b4-7f12-7000-a549-39f826bc5411",
    "schemaName": "cdc_survey",
    "version": 1
  }
}
```

#### Failure Pattern (`422 Unprocessable Entity` / `404 Not Found`):
```json
{
  "successful": false,
  "problem": {
    "status": 422,
    "title": "Schema.ContractViolation",
    "detail": "Payload failed schema validation.",
    "errors": {
      "urn": ["Value is 'string' but should be 'integer'"],
      "school_address": ["Required property 'school_address' not found"]
    }
  }
}
```

---

## 7. Key Design Decisions & Guarantees

1. **Zero-Code Contract Evolution ([ADR 0002](docs/decisions/0002-dynamic-json-schema-contract-validation.md)):** Payloads and quality rules (`JsonLogic` / `CEL` / `unique` / ODCS v3.2.0) are evaluated dynamically at runtime without C# DTO redeployments, using isolated schema compilation (`JsonSchemaCompiler`) so repeated `$id` URIs across versions never collide.
2. **Version Pinning, Immutability & Tombstone Reservation ([ADR 0004](docs/decisions/0004-session-based-draft-ingestion-and-schema-pinning.md)):** In-flight survey sessions remain pinned to the schema version, `SchemaValidationPolicy`, and `SchemaIdentifierConfig` active at creation; committed contracts are immutable and deleted versions keep `.meta.json` + `.error.json` tombstones (`409 Conflict` on reuse) while regression test suites remain maintainable (`UpdateSchemaTestsUseCase`).
3. **Schema-Verified Identifier Partitioning ([ADR 0019](docs/decisions/0019-configurable-schema-verified-identifier-partitioning.md)):** Identifier pointers and requiredness are verified against the schema AST up front so processed bundle folders stay consistent and explicitly opt-out schemas (`Type = "None"`) route cleanly to `unidentified/`.
4. **Zero-Pollution Integration Testing ([ADR 0021](docs/decisions/0021-isolated-ephemeral-azurite-test-containers.md)):** Automated integration suites execute inside unique ephemeral Azurite containers (`test-{runId}-*`) and clean up on disposal.
5. **Landing Zone Defense ([ADR 0003](docs/decisions/0003-multi-container-blob-storage-landing-zone.md)):** Downstream CDE pipelines subscribe strictly to `processed/`; unfinalised drafts remain isolated in `payloads/` and each finalised submission is promoted as a self-contained `{submissionId}/` bundle folder (`payload.json`, `session.json`, `audit/*.json`).
