# Step 2: Identifier Extraction (`identifier-extraction`)

[← Step 1: JSON Schema](json-schema.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 3 — Identifier Access Check →](identifier-access-check.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `identifier-extraction` (`WorkflowStepIds.IdentifierExtraction`) |
| **Engine ID** | `identifier-extractor` |
| **Engine Kind** | `identifier-extraction` (`ValidationEngineKinds.IdentifierExtraction`) |
| **Pipeline Position** | Step 2 of 9 (`SubmissionDraftPipeline`, `SubmissionStatusPipeline`, `SubmissionFinalisePipeline`, `SchemaVerifyPipeline`) |
| **Default Binding** | `Required: true`, `DefaultEnabled: true` *(overridden to `false` by `qa-ingest` & `qa-results` group defaults)*, `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `IdentifierExtractionWorkflowStep` (`WorkflowStepBase`), `PayloadIdentifierExtractor`, `IdentifierSchemaValidator` |
| **Source Files** | `src/EstateDataCollection.Application/Workflow/Steps/IdentifierExtractionWorkflowStep.cs`<br/>`src/EstateDataCollection.Application/Validation/Identifiers/PayloadIdentifierExtractor.cs`<br/>`src/EstateDataCollection.Application/Validation/Identifiers/IdentifierSchemaValidator.cs` |

---

## What It Is For

Extracts and validates the submission's configured **establishment identifier** (such as `URN`, `LAEstab`, `UKPRN`, or a custom scalar field). It runs **before** [Step 3: Identifier Access Check](identifier-access-check.md) and the opt-in enrichment steps (`payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`) so organisation allocation checks, sibling correlation, CDE `$identifier.value` query filters, audit trails, and `processed/` blob folder partitioning all know which establishment the payload belongs to.

Schemas that do not belong to an establishment can opt out via `SchemaIdentifierConfig.Type = "None"` (routing finalised bundles to `unidentified/`) or belong to a contract group (such as `qa-ingest` or `qa-results`) whose `ContractGroupProfile.StepDefaults` disables `identifier-extraction` by default.

---

## Pipelines & Current Triggers

### Runtime Payload Pipeline (`WorkflowRunner`)
- **Draft save (`PUT /api/submissions/{submissionId}` → `SubmissionDraft`):**
  - Runs when enabled by layered step policy and `ValidationOptions.ValidateIdentifierOnDraftUpdate == true` (default).
  - If an identifier is extracted **and `cross-submission-enrichment` is effectively enabled**, `UpdateSubmissionUseCase` upserts a `Draft` entry into `payloads/identifier-index/{type}/{value}.json` (otherwise zero index writes occur).
  - If `ValidateIdentifierOnDraftUpdate == false`, `CanRun(...)` skips the step and records a `Skipped` trace.
- **Status / readiness check (`GET /api/submissions/{submissionId}` & `/check` → `SubmissionFinalise`):** Always runs (unless disabled by schema) and surfaces missing/invalid identifier errors in `pendingErrors`.
- **Finalisation (`POST /api/submissions/{submissionId}/finalise` → `SubmissionFinalise`):** Always runs (unless disabled by schema). A missing required or invalid identifier blocks promotion (`422 Unprocessable Entity`); a valid identifier determines the promoted bundle partition (`{idType}={identifierValue}/schema={name}/v={v}/{submissionId}/`).
- **Admin submission inspection (`GET /manage/submissions/{submissionId}` → `SubmissionFinalise`):** Runs on unfinalised drafts to show resolved identifier and pending errors.

### Contract Verification Pipeline (`SchemaVerificationService`)
- Verifies alignment between `SchemaIdentifierConfig.JsonPointer` and the JSON Schema AST (`IdentifierSchemaValidator`) according to the contract group's `ContractAnalyserProfile.IdentifierAlignment` severity (`Error` for `submission`, `Off` for `qa-ingest` / `qa-results`).
- Evaluates valid/invalid fixtures through `IWorkflowRunnerFactory` (`SchemaVerify` → `IdentifierExtractionWorkflowStep`).

---

## How It Works

1. **Layered Activation & `CanRun` Gate:** `WorkflowStepBase.CanRun(...)` enforces layered step enablement (disabled by default for `qa-ingest` / `qa-results` via `ContractGroupProfile.StepDefaults`), and `IdentifierExtractionWorkflowStep.CanRun(...)` skips cleanly during `SubmissionDraft` when `ValidationOptions.ValidateIdentifierOnDraftUpdate == false`.
2. **Schema Opt-Out:** If `schema.Metadata.IdentifierConfig?.IsDisabled == true` (`Type == "None"`), stores an `IsEnabled = false, IsValid = true` evaluation in `IdentifierContextItem`, logs a `Skipped` trace (`IdentifierDisabledBySchema`), and returns `Succeeded: true`.
3. **Identifier Type & Path Resolution:**
   - **Type:** `IdentifierConfig.Type ?? ValidationOptions.DefaultIdentifierType` (default `"URN"`).
   - **Search paths:** `[IdentifierConfig.JsonPointer]` if explicitly configured; otherwise `ValidationOptions.DefaultIdentifierJsonPaths` (default `["school.urn", "urn"]`).
4. **Requiredness Resolution (Priority Order):**
   1. Schema-derived requiredness from `IdentifierSchemaValidator.TryResolveRequiredFromSchema(...)`
   2. `SchemaIdentifierConfig.Required`
   3. `ValidationOptions.RequireIdentifierOnFinalise` (default `true`)
5. **Payload Inspection:** Calls `SubmissionIdentifier.InspectPayload(rawPayloadJson, searchPaths, identifierType)`:
   - `Found` → valid; `IdentifierContextItem` (`context.IdentifierEvaluation` / `context.ExtractedIdentifier`) is populated for downstream steps.
   - `NotPresent` and `!isRequired` → valid with `Identifier = null`.
   - Missing when required, or malformed/non-scalar → invalid (`ErrorCodes.PayloadInvalidIdentifier`).
6. **Deduplication with Step 1:** Before appending a `ValidationError` to `context.AllIssues`, checks whether an earlier blocking issue (e.g. from `json-schema`) was already reported on the same normalised property path; if so, avoids duplicating the error.

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `IdentifierConfig.Type` | `SchemaMetadata` | `null` (falls back to `"URN"`) | Identifier label (e.g. `URN`, `LAEstab`, `UKPRN`, or `"None"` to disable). |
| `IdentifierConfig.JsonPointer` | `SchemaMetadata` | `null` | Explicit JSON Pointer to the identifier property in the payload. |
| `IdentifierConfig.Required` | `SchemaMetadata` | `null` | Whether missing identifier fails validation (overridden by schema AST `required` when present). |
| `Validation:ValidateIdentifierOnDraftUpdate` | `ValidationOptions` | `true` | Controls whether identifier extraction runs during `SubmissionDraft` updates. |
| `Validation:RequireIdentifierOnFinalise` | `ValidationOptions` | `true` | Fallback requiredness when neither schema AST nor `IdentifierConfig` specifies it. |
| `Validation:DefaultIdentifierType` | `ValidationOptions` | `"URN"` | Default type label when schema omits `IdentifierConfig.Type`. |
| `Validation:DefaultIdentifierJsonPaths` | `ValidationOptions` | `["school.urn", "urn"]` | Fallback search paths when schema omits `IdentifierConfig.JsonPointer`. |
| `Validation:DefaultIdentifierPointerFallback` | `ValidationOptions` | `"/urn"` | Diagnostic pointer used when no explicit or matched path exists. |

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.IdentifierExtractor`
- **Runtime Address:** `<pipeline>.identifier-extraction` (e.g. `Default.identifier-extraction`)
- **Timing:** Managed centrally by `WorkflowRunner` (`context.StepDurations["identifier-extraction"]`)
- **Trace Outcomes:**
  - `Succeeded` (summary `"{Type}={Value}"` or `"Not required by schema"`)
  - `Skipped` (disabled by schema or skipped during draft update)
  - `ValidationErrorsFound` (`ViolationCount: 1`, summary contains extraction error message)
