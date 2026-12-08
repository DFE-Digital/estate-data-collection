# Step 2: Identifier Extraction (`identifier-extraction`)

[← Step 1: JSON Schema](01-json-schema.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 3 — Cross-Submission Enrichment →](03-cross-submission-enrichment.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `identifier-extraction` (`WorkflowStepIds.IdentifierExtraction`) |
| **Engine ID** | `identifier-extractor` |
| **Engine Kind** | `identifier-extraction` (`ValidationEngineKinds.IdentifierExtraction`) |
| **Pipeline Position** | Step 2 of 5 (`WorkflowDefinition.DefaultSubmissionSteps`) |
| **Default Binding** | `Required: true`, `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `IdentifierExtractionWorkflowStep`, `PayloadIdentifierExtractor`, `IdentifierSchemaValidator` |
| **Source Files** | `src/EstateDataCollection.Application/Validators/Workflow/Steps/IdentifierExtractionWorkflowStep.cs`<br/>`src/EstateDataCollection.Application/Validators/PayloadIdentifierExtractor.cs`<br/>`src/EstateDataCollection.Application/Validators/IdentifierSchemaValidator.cs` |

---

## What It Is For

Extracts and validates the submission's configured **establishment identifier** (such as `URN`, `LAEstab`, `UKPRN`, or a custom scalar field). It runs **before** Step 3 (`cross-submission-enrichment`) and Step 4 (`reference-data-enrichment`) so sibling correlation, audit trails, and `processed/` blob folder partitioning all know which establishment the payload belongs to.

Schemas that do not belong to an establishment can explicitly opt out via `SchemaIdentifierConfig.Type = "None"`, routing finalised bundles to `unidentified/`.

---

## Pipelines & Current Triggers

### Runtime Payload Pipeline (`WorkflowRunner`)
- **Draft save (`PUT /api/submissions/{submissionId}` → `SubmissionDraft`):**
  - Runs when `ValidationOptions.ValidateIdentifierOnDraftUpdate == true` (default).
  - If an identifier is extracted, `UpdateSubmissionUseCase` upserts a `Draft` entry into `payloads/identifier-index/{type}/{value}.json`.
  - If `ValidateIdentifierOnDraftUpdate == false`, the step records a `Skipped` trace and succeeds.
- **Status / readiness check (`GET /api/submissions/{submissionId}` & `/check` → `SubmissionFinalise`):** Always runs (unless disabled by schema) and surfaces missing/invalid identifier errors in `pendingErrors`.
- **Finalisation (`POST /api/submissions/{submissionId}/finalise` → `SubmissionFinalise`):** Always runs (unless disabled by schema). A missing required or invalid identifier blocks promotion (`422 Unprocessable Entity`); a valid identifier determines the promoted bundle partition (`{idType}={identifierValue}/schema={name}/v={v}/{submissionId}/`).
- **Admin submission inspection (`GET /manage/submissions/{submissionId}` → `SubmissionFinalise`):** Runs on unfinalised drafts to show resolved identifier and pending errors.

### Contract Verification Pipeline (`SchemaVerificationService`)
- Verifies alignment between `SchemaIdentifierConfig.JsonPointer` and the JSON Schema AST (`IdentifierSchemaValidator`) so misconfigured pointers or non-scalar targets are caught at contract ingestion time.
- Evaluates valid/invalid fixtures through `PayloadIdentifierExtractor` to verify required identifier extraction.

---

## How It Works

1. **Draft-Update Switch:** If `context.IsDraftUpdate && !context.Options.ValidateIdentifierOnDraftUpdate`, skips cleanly and returns `Succeeded: true`.
2. **Schema Opt-Out:** If `schema.Metadata.IdentifierConfig?.IsDisabled == true` (`Type == "None"`), stores an `IsEnabled = false, IsValid = true` evaluation, logs a `Skipped` trace (`IdentifierDisabledBySchema`), and returns `Succeeded: true`.
3. **Identifier Type & Path Resolution:**
   - **Type:** `IdentifierConfig.Type ?? ValidationOptions.DefaultIdentifierType` (default `"URN"`).
   - **Search paths:** `[IdentifierConfig.JsonPointer]` if explicitly configured; otherwise `ValidationOptions.DefaultIdentifierJsonPaths` (default `["school.urn", "urn"]`).
4. **Requiredness Resolution (Priority Order):**
   1. Schema-derived requiredness from `IdentifierSchemaValidator.TryResolveRequiredFromSchema(...)`
   2. `SchemaIdentifierConfig.Required`
   3. `ValidationOptions.RequireIdentifierOnFinalise` (default `true`)
5. **Payload Inspection:** Calls `SubmissionIdentifier.InspectPayload(rawPayloadJson, searchPaths, identifierType)`:
   - `Found` → valid; `context.ExtractedIdentifier` is populated for downstream steps.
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
- **Trace Outcomes:**
  - `Succeeded` (summary `"{Type}={Value}"` or `"Not required by schema"`)
  - `Skipped` (disabled by schema or skipped during draft update)
  - `ValidationErrorsFound` (`ViolationCount: 1`, summary contains extraction error message)
