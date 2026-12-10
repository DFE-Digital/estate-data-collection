# Validation Workflow Steps, Engines & Pipelines

This guide documents the Estate Data Collection (EDC) validation pipelines, current triggers, policies, and links to dedicated deep-dive pages for every **workflow step** and **validation engine**.

> **Live Engine Discovery:** At runtime, the Admin API exposes the registered engine catalogue via `GET /api/schemas/engines` (`GetValidationEnginesEndpoint` → `PayloadValidationService.GetRegisteredEngines()`).

---

## 1. Workflow Steps & Validation Engines Index

### Runtime Workflow Steps (`WorkflowDefinition.DefaultSubmissionSteps`)

| Order | Step | Step ID | Engine ID(s) | Kind (`ValidationEngineKinds`) | Purpose |
| :---: | :--- | :--- | :--- | :--- | :--- |
| 1 | [Step 1: JSON Schema](validation-workflow/01-json-schema.md) | `json-schema` | `json-schema` | `structural-schema` | Validates JSON payload structure, types, closed-schema constraints, and formats against compiled JSON Schema (Draft 2020-12 / Draft-07). |
| 2 | [Step 2: Identifier Extraction](validation-workflow/02-identifier-extraction.md) | `identifier-extraction` | `identifier-extractor` | `identifier-extraction` | Extracts and validates the schema-configured establishment identifier (`URN`, `LAEstab`, `UKPRN`, custom pointer, or disabled via `None`). |
| 3 | [Step 3: Cross-Submission Enrichment](validation-workflow/03-cross-submission-enrichment.md) | `cross-submission-enrichment` | `cross-submission-enrichment` | `context-enrichment` | Loads sibling `Draft` and `Finalised` submissions sharing the extracted identifier into `ambient.cross_submission.*` and enforces `CrossSubmissionDraftPolicy` on finalisation. |
| 4 | [Step 4: Reference Data Enrichment](validation-workflow/04-reference-data-enrichment.md) | `reference-data-enrichment` | `reference-data-enrichment` | `context-enrichment` | Loads cached versioned reference datasets from local disk / `reference-data` blob container (or dry-run fixtures) into `ambient.reference.*`. |
| 5 | [Step 5: Quality Rules](validation-workflow/05-quality-rules.md) | `quality-rules` | `jsonlogic`, `cel`, `unique` | `quality-rule` | Orchestrates ordered runbook evaluation (`Stage`, `Order`, `DependsOn`, `StopOnFailure`), context enrichment (`RuleTargetResolver` + `IRuleContextEnricher`), and severity gating. |

### Quality & Static Analysis Engines

| Engine | Engine ID | Kind (`ValidationEngineKinds`) | Pipeline | Role |
| :--- | :--- | :--- | :--- | :--- |
| [JsonLogic Quality Engine](validation-workflow/engines/jsonlogic.md) | `jsonlogic` | `quality-rule` | Payload & Contract Verify | Default per-target declarative JSON-AST rule engine with automatic floating-point tolerance. |
| [CEL Quality Engine](validation-workflow/engines/cel.md) | `cel` | `quality-rule` | Payload & Contract Verify | Per-target Common Expression Language engine (Celly) with `$parent`/`$ancestors`/`$root`/`$index` support, numeric tolerance, and iteration caps. |
| [Unique Combination Engine](validation-workflow/engines/unique.md) | `unique` | `quality-rule` | Payload & Contract Verify | Built-in $O(N)$ batch composite uniqueness engine across target collections and ancestor fields. |
| [Contract Consistency Analyser](validation-workflow/engines/contract-consistency-analyser.md) | `contract-consistency-analyser` | `contract-consistency` | Contract Verify only | Static cross-check between JSON Schema AST and attached rules (runbook DAG, path/casing typos, enum mismatches, threshold inversions, required-vs-optional conflicts). |

---

## 2. Pipelines & Execution Orchestration

The service runs **two distinct validation pipelines**:

1. **Runtime Payload Validation Pipeline (`WorkflowRunner`)** — evaluates submission payloads (draft updates, status/readiness checks, finalisation, and programmatic dry-run checks) through ordered `IWorkflowStep` bindings.
2. **Contract Verification & Regression Pipeline (`SchemaVerificationService`)** — validates candidate schema contracts, runs static consistency analysis, and executes stored `.valid.json` / `.invalid.json` regression suites.

### 2.1 Runtime Payload Validation Pipeline (`WorkflowRunner`)

Orchestrated by `WorkflowRunner` (`src/EstateDataCollection.Application/Validators/Workflow/WorkflowRunner.cs`), which resolves a `WorkflowDefinition` keyed by `(WorkflowOperationKind, PipelineKey)`:

- **`WorkflowOperationKind`**:
  - `SubmissionDraft` — draft payload saves (`isDraftUpdate: true`).
  - `SubmissionFinalise` — pre-finalise checks, admin submission inspection, and strict finalisation (`isDraftUpdate: false`).
  - `SchemaVerify` — registered for programmatic dry-run validation with `ambientFixtures`.
  - `SchemaIngest` — registered for programmatic ingestion validation.
- **`PipelineKey`**: Resolved from `SchemaValidationPolicy.WorkflowPipelineKey ?? "Default"`. All four `WorkflowOperationKind` values are registered by default under `"Default"` using `WorkflowDefinition.DefaultSubmissionSteps`. Custom named pipelines can be registered via DI (`IEnumerable<WorkflowDefinition>`); referencing an unregistered key fails with `SchemaVerificationFailed`.

#### Default Step Bindings (`WorkflowDefinition.DefaultSubmissionSteps`)

| # | Step | `Required` | `RunCondition` | `DependsOnSteps` | Skip Behaviour |
| :---: | :--- | :---: | :--- | :--- | :--- |
| 1 | [`json-schema`](validation-workflow/01-json-schema.md) | `true` | `Always` | — | Never skipped; returns error immediately on empty/malformed JSON. |
| 2 | [`identifier-extraction`](validation-workflow/02-identifier-extraction.md) | `true` | `Always` | — | Skipped on `SubmissionDraft` if `ValidateIdentifierOnDraftUpdate == false`, or if `SchemaIdentifierConfig.Type == "None"`. |
| 3 | [`cross-submission-enrichment`](validation-workflow/03-cross-submission-enrichment.md) | `false` | `Always` | — | Skipped cleanly if `IIdentifierIndexRepository` is not configured or no identifier was extracted (unless fixture-injected). |
| 4 | [`reference-data-enrichment`](validation-workflow/04-reference-data-enrichment.md) | `false` | `Always` | — | Skipped cleanly if neither `IReferenceDataProvider` nor reference `ambientFixtures` are present. |
| 5 | [`quality-rules`](validation-workflow/05-quality-rules.md) | `true` | `NoCriticalIssues` | `["json-schema"]` | Skipped if `json-schema` failed, if any earlier step emitted a `Critical` issue, if the schema has no rules, or on `SubmissionDraft` when `RunQualityRulesOnDraftUpdate == false`. |

```mermaid
flowchart TD
    Start["WorkflowRunner.RunAsync(context)"] --> S1["Step 1: json-schema<br/>(JsonSchemaWorkflowStep)"]
    S1 --> S2["Step 2: identifier-extraction<br/>(IdentifierExtractionWorkflowStep)"]
    S2 --> S3["Step 3: cross-submission-enrichment<br/>(CrossSubmissionEnrichmentWorkflowStep)"]
    S3 --> S4["Step 4: reference-data-enrichment<br/>(ReferenceDataEnrichmentWorkflowStep)"]
    S4 --> Gate{"json-schema succeeded<br/>AND no Critical issues?"}
    Gate -- "No" --> Skip5["Record Skipped trace for<br/>quality-rules engines"]
    Gate -- "Yes" --> S5["Step 5: quality-rules<br/>(QualityRulesWorkflowStep → QualityRuleCoordinator)"]
    S5 --> Report["WorkflowContext.BuildReport()<br/>Group issues by RuleSeverity &amp;<br/>compute blocking errors via FailOnMinimumSeverity"]
    Skip5 --> Report
```

#### Step Binding Conditions (`WorkflowStepCondition`)
Custom `WorkflowDefinition` pipelines can configure each `WorkflowStepBinding` with:
- `Always` — run unless a `DependsOnSteps` prerequisite failed.
- `NoCriticalIssues` — skip if any prior step recorded a `RuleSeverity.Critical` issue.
- `NoBlockingIssues` — skip if any prior step recorded an issue at or above `SchemaValidationPolicy.FailOnMinimumSeverity`.
- `PreviousStepSucceeded` — skip if the immediately preceding step returned `Succeeded: false`.

---

### 2.2 Contract Verification & Regression Pipeline (`SchemaVerificationService`)

Orchestrated by `SchemaVerificationService` (`src/EstateDataCollection.Application/Validators/SchemaVerificationService.cs`) when verifying, ingesting, or regression-testing contracts:

```mermaid
flowchart TD
    In["Candidate Contract<br/>(ODCS YAML or JSON Schema + Rules + Fixtures)"] --> P1["1. Schema Compilation &amp; Meta-Schema Check<br/>(JsonSchemaCompiler / Draft 2020-12 &amp; Draft-07)"]
    P1 --> P2["2. Identifier Alignment Check<br/>(IdentifierSchemaValidator)"]
    P2 --> P3["3. Quality Rule Syntax Check<br/>(QualityRuleCoordinator.ValidateRulesSyntax<br/>→ jsonlogic, cel, unique)"]
    P3 --> P4["4. Static Contract Consistency Analysis<br/>(ContractConsistencyAnalyser)"]
    P4 --> P5["5. Regression Fixture Evaluation<br/>.valid.json &amp; .invalid.json against Schema,<br/>Identifier Extractor &amp; Quality Rules<br/>(+ optional ambientFixtures &amp; expectedErrors)"]
    P5 --> Out["Structured Verification Report<br/>(Errors, Warnings, Analyser Findings,<br/>Fixture Results &amp; Engine Traces)"]
```

---

## 3. Current Triggers Matrix

### 3.1 Runtime Payload Validation Triggers (`WorkflowRunner`)

| Surface | Trigger / Route | Use Case | Operation Kind | Pipeline & Notable Behaviour |
| :--- | :--- | :--- | :--- | :--- |
| **Public API** | `PUT /api/submissions/{submissionId}` | `UpdateSubmissionUseCase` | `SubmissionDraft` | Merges timestamped draft chunks + incoming payload, runs `WorkflowRunner`, saves draft chunk/snapshot, and upserts `Draft` entry in `identifier-index`. Non-blocking (`200 OK` with `isSuccessful`, `issues`, `pendingErrors`). `CrossSubmissionDraftPolicy` is **not** enforced. |
| **Public API** | `GET /api/submissions/{submissionId}` | `GetSubmissionStatusUseCase` | `SubmissionFinalise` | If session is still `Draft` and has payload, re-evaluates merged draft under strict finalise rules (`isDraftUpdate: false`) to compute `isReadyToFinalise` and `pendingErrors`. (If already `Finalised`, skips validation.) |
| **Public API** | `GET /api/submissions/{submissionId}/check` | `GetSubmissionStatusUseCase` | `SubmissionFinalise` | Same strict pre-finalise readiness check as status, tagged with `ActionName: "CheckSubmission"` in the audit trail. |
| **Public API** | `POST /api/submissions/{submissionId}/finalise` | `FinaliseSubmissionUseCase` | `SubmissionFinalise` | Runs full `WorkflowRunner` including `CrossSubmissionDraftPolicy` and `FailOnMinimumSeverity` gating. Returns `422 Unprocessable Entity` if any blocking issues remain; otherwise promotes bundle to `processed/` and updates `identifier-index` to `Finalised`. |
| **Admin UI** | `GET /manage/submissions/{submissionId}` | `GetSubmissionDetailUseCase` | `SubmissionFinalise` | For unfinalised submissions with a draft payload, evaluates the merged draft (`isDraftUpdate: false`) to render live pending issues and readiness state in the Submission Inspector. |

### 3.2 Contract Verification & Regression Triggers (`SchemaVerificationService`)

| Surface | Trigger / Route | Use Case | What Runs |
| :--- | :--- | :--- | :--- |
| **Admin API** | `POST /api/schemas/verify` | `VerifySchemaUseCase` | Always-200 dry-run verification: schema compile, identifier alignment, rule syntax, `ContractConsistencyAnalyser`, and fixture evaluation (with optional `ambientFixtures` and `validationPolicy`). |
| **Admin UI** | `POST /manage/workbench/verify` | `VerifySchemaUseCase` | Workbench dry-run verification form submission. |
| **Admin API** | `POST /api/schemas/{schemaName}/versions/{version}` | `SubmitSchemaUseCase` | Full verification before persisting `Validated`, `Unvalidated` (warnings only), or `Invalid` (hard errors) schema metadata and error reports. |
| **Admin UI** | `POST /manage/workbench/submit` | `SubmitSchemaUseCase` | Workbench contract submission. |
| **Event Grid / Blob** | Blob created in `draft-schemas/{blobPath}` (`IngestDraftSchemaEvent`) | `IngestDraftSchemaUseCase` | Event-driven automatic ingestion of `.odcs.yaml`, `.schema.json`, `.rules.json`, and companion fixtures; runs full verification and promotes valid contracts to `schemas/`. |
| **Admin API** | `PUT /api/schemas/{schemaName}/versions/{version}/tests` | `UpdateSchemaTestsUseCase` | Re-verifies updated `.valid.json` / `.invalid.json` suites against the immutable schema before saving fixtures (with rollback on write failure). |
| **Admin UI** | `POST /manage/schemas/{schemaName}/{version}/tests` | `UpdateSchemaTestsUseCase` | Regression Test Suite Editor save action. |
| **Admin API** | `POST /api/schemas/tests/run` | `RunSchemaTestsUseCase` | Executes live regression verification across all non-retired/non-deleted schemas (or a targeted schema version) and persists `LastTestRun*` diagnostics and engine traces onto `SchemaMetadata`. |
| **Admin UI** | `POST /manage/tests/run` & `POST /manage/schemas/{schemaName}/{version}/tests/run` | `RunSchemaTestsUseCase` | Dashboard "Run All Schema Tests" and per-version "Run Tests" buttons. |

---

## 4. Policy & Configuration Reference

### Per-Schema Policy (`SchemaValidationPolicy`)
Configured via Admin API (`validationPolicy` body property on verify/submit/schedule) or ODCS `customProperties` (parsed by `OdcsContractParser`; explicit API request policy takes precedence):

| Property | ODCS `customProperties` Keys | Default | Effect |
| :--- | :--- | :--- | :--- |
| `FailOnMinimumSeverity` | `failOnMinimumSeverity`, `validation.failOnMinimumSeverity` | `Error` | Minimum `RuleSeverity` treated as blocking for `IsSuccessful` / `IsReadyToFinalise` (`Critical`, `Error`, `Warning`, `Info`). |
| `WorkflowPipelineKey` | `workflowPipelineKey`, `validation.workflowPipelineKey` | `null` (`"Default"`) | Selects the named `WorkflowDefinition` pipeline in `WorkflowRunner`. |
| `CrossSubmissionDraftPolicy` | `crossSubmissionDraftPolicy`, `validation.crossSubmissionDraftPolicy` | `WarnOnDraftReferences` | Governs `/finalise` behaviour when sibling drafts exist (`AllowDraftReferences`, `WarnOnDraftReferences`, `BlockFinaliseOnDraftReferences`). |
| `NumericToleranceOverride` | `numericToleranceOverride`, `validation.numericToleranceOverride` | `null` | Per-schema numeric comparison epsilon override (must be `>= 0`). |

### Global Options (`ValidationOptions` — `Validation` Config Section)

| Setting | Default | Used By |
| :--- | :--- | :--- |
| `EnabledEngines` | `["jsonlogic", "cel", "unique"]` | `QualityRuleCoordinator` |
| `DefaultEngine` | `"jsonlogic"` | `QualityRuleCoordinator`, `QualityRulesWorkflowStep` |
| `UnknownEngineBehavior` | `Fail` | `QualityRuleCoordinator` (`Fail` or `Skip`) |
| `RunQualityRulesOnDraftUpdate` | `true` | [`05-quality-rules.md`](validation-workflow/05-quality-rules.md) |
| `ValidateIdentifierOnDraftUpdate` | `true` | [`02-identifier-extraction.md`](validation-workflow/02-identifier-extraction.md) |
| `RequireFormatValidation` | `true` | [`01-json-schema.md`](validation-workflow/01-json-schema.md) |
| `AllowedMetaSchemas` | Draft 2020-12 & Draft-07 URIs | [`01-json-schema.md`](validation-workflow/01-json-schema.md) / `SchemaVerificationService` |
| `RequireIdentifierOnFinalise` | `true` | [`02-identifier-extraction.md`](validation-workflow/02-identifier-extraction.md) |
| `DefaultIdentifierType` / `DefaultIdentifierJsonPaths` | `"URN"` / `["school.urn", "urn"]` | [`02-identifier-extraction.md`](validation-workflow/02-identifier-extraction.md) |
| `CelMaxIterations` | `10000` | [`engines/cel.md`](validation-workflow/engines/cel.md) |
| `FloatArtifactEpsilon` / `CurrencyRoundingTolerance` | `1e-9` / `null` | [`engines/jsonlogic.md`](validation-workflow/engines/jsonlogic.md), [`engines/cel.md`](validation-workflow/engines/cel.md) |
| `ReferenceDataLocalPath` / `ReferenceDataCacheSeconds` | `null` / `300` | [`04-reference-data-enrichment.md`](validation-workflow/04-reference-data-enrichment.md) |
