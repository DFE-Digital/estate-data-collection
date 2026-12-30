# Step 1: JSON Schema (`json-schema`)

[← Back to Validation Workflow Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 2 — Identifier Extraction →](identifier-extraction.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `json-schema` (`WorkflowStepIds.JsonSchema`) |
| **Engine ID** | `json-schema` |
| **Engine Kind** | `structural-schema` (`ValidationEngineKinds.StructuralSchema`) |
| **Pipeline Position** | Step 1 of 7 (`WorkflowDefinition.DefaultSubmissionSteps` & `DefaultVerificationSteps`) |
| **Default Binding** | `Required: true`, `DefaultEnabled: true`, `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `JsonSchemaWorkflowStep` (`WorkflowStepBase`), `JsonSchemaNetValidator`, `JsonSchemaCompiler` |
| **Source Files** | `src/EstateDataCollection.Application/Workflow/Steps/JsonSchemaWorkflowStep.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/Engines/JsonSchemaNetValidator.cs`<br/>`src/EstateDataCollection.Application/Validation/Schemas/JsonSchemaCompiler.cs` |

---

## What It Is For

Validates that an incoming JSON payload is well-formed and conforms structurally to the pinned JSON Schema contract (types, required properties, enums, closed-schema constraints, and format annotations) **before** downstream quality rules run.

Because `quality-rules` (Step 7) declares `DependsOnSteps: ["json-schema"]` in `DefaultSubmissionSteps`, a structural failure here automatically prevents noisy or crashing business-rule evaluations on malformed live submission payloads. (During `SchemaVerify`, `DefaultVerificationSteps` omits `DependsOnSteps` so verification surfaces rule diagnostics alongside schema issues.)

---

## Pipelines & Current Triggers

### Runtime Payload Pipeline (`WorkflowRunner`)
Runs as Step 1 on **every** `WorkflowRunner` invocation (never skipped):
- **Draft save:** `PUT /api/submissions/{submissionId}` → `UpdateSubmissionUseCase` (`SubmissionDraft`) — non-blocking `200 OK` with structural issues returned in `pendingErrors` and `issues`.
- **Status / readiness check:** `GET /api/submissions/{submissionId}` and `GET /api/submissions/{submissionId}/check` → `GetSubmissionStatusUseCase` (`SubmissionFinalise`).
- **Finalisation:** `POST /api/submissions/{submissionId}/finalise` → `FinaliseSubmissionUseCase` (`SubmissionFinalise`) — structural errors reject finalisation with `422 Unprocessable Entity`.
- **Admin submission inspection:** `GET /manage/submissions/{submissionId}` → `GetSubmissionDetailUseCase` (`SubmissionFinalise`).

### Contract Verification Pipeline (`SchemaVerificationService`)
During schema verification, submission, Event Grid draft drop (`draft-schemas/{blobPath}`), test fixture updates, and live regression test runs (`POST /api/contracts/tests/run`):
- Compiles the candidate schema using `JsonSchemaCompiler.Compile(...)`.
- Checks the `$schema` URI against `ValidationOptions.AllowedMetaSchemas` (Draft 2020-12 and Draft-07).
- Evaluates `.valid.json` and `.invalid.json` regression fixtures via `IWorkflowRunnerFactory` (`WorkflowOperationKind.SchemaVerify` → `DefaultVerificationSteps`).

---

## How It Works

1. **Isolated Compilation (`JsonSchemaCompiler`):** Each schema is compiled with a fresh `SchemaRegistry` instance (`new BuildOptions { SchemaRegistry = new SchemaRegistry() }`) so schemas sharing identical `$id` URIs across versions, cache reloads, or repeated verification runs never collide in `SchemaRegistry.Global`.
2. **Input Guard (`JsonSchemaNetValidator.ValidateAsync`):**
   - Empty or whitespace payloads return `ErrorCodes.JsonEmptyPayload`.
   - Literal JSON `null` returns `ErrorCodes.JsonEmptyPayload`.
   - Unparseable JSON returns `ErrorCodes.JsonMalformed`.
3. **Evaluation:** Evaluates the parsed `JsonDocument.RootElement` with `OutputFormat.List` and `RequireFormatValidation = ValidationOptions.RequireFormatValidation`.
4. **Error Aggregation:** Combines root `result.Errors` and nested `result.Details` errors, deduplicates them, tags each with `EngineId = "json-schema"`, and appends them to `context.AllIssues`.
5. **Step Outcome:** Returns `Succeeded = (schemaErrorCount == 0)`.
   - Downstream steps 2–6 (`identifier-extraction`, and opted-in `payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`) still execute (`RunCondition: Always`), while Step 7 (`quality-rules`) is skipped on submission pipelines when `json-schema` fails.

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `Validation:RequireFormatValidation` | `ValidationOptions` | `true` | Enforces JSON Schema `format` keywords (`email`, `date-time`, `uri`, etc.). |
| `Validation:AllowedMetaSchemas` | `ValidationOptions` | Draft 2020-12 & Draft-07 URIs (6 entries) | Allowed `$schema` URIs during contract verification. |

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.JsonSchemaValidator`
- **Runtime Address:** `<pipeline>.json-schema` (e.g. `Default.json-schema`)
- **Timing:** Managed centrally by `WorkflowRunner` (`context.StepDurations["json-schema"]`)
- **Trace Outcomes:**
  - `Succeeded` (`ViolationCount: 0`, summary `"Schema structure valid"`)
  - `ValidationErrorsFound` (`ViolationCount: N`, summary `"{N} schema error(s)"`)
- **Fatal Error Short-Circuit:** If `JsonSchemaNetValidator` returns a `Result.Failure` (e.g. malformed or empty JSON), the workflow halts immediately and propagates the error.
