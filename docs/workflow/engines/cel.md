# Engine: CEL (`cel`)

[← Back to Validation Workflow Overview](../../VALIDATION-WORKFLOW.md) | [Step 7: Quality Rules](../quality-rules.md)

| Attribute | Value |
| :--- | :--- |
| **Engine ID** | `cel` |
| **Engine Kind** | `quality-rule` (`ValidationEngineKinds.QualityRule`) |
| **Interface** | `IQualityRuleEngine` (per-target evaluation) |
| **Orchestrated By** | Step 7 — `quality-rules` (`QualityRulesWorkflowStep` → `QualityRuleCoordinator`) |
| **Implementation** | `CelQualityEngine` (powered by **Celly**) |
| **Source File** | `src/EstateDataCollection.Infrastructure/Workflow/Engines/CelQualityEngine.cs` |

---

## What It Is For

Evaluates expressive, human-readable **Common Expression Language (CEL)** boolean expressions against resolved payload targets—ideal for cross-field arithmetic, comprehensions (`all`, `exists`, `filter`, `map`), cross-submission lookups (`ambient.cross_submission.*`), external reference-data checks (`ambient.reference.*`), and CDE view lookups (`ambient.cde.*`).

---

## Pipelines & Current Triggers

- **Runtime Payload Pipeline (`WorkflowRunner` → Step 7 `quality-rules`):** Runs on draft saves (`PUT /api/submissions/{id}`, when `RunQualityRulesOnDraftUpdate == true`), status/readiness checks (`GET /api/submissions/{id}` & `/check`), finalisation (`POST /api/submissions/{id}/finalise`), and Admin Submission Inspector (`GET /manage/submissions/{id}`).
- **Contract Verification Pipeline (`SchemaVerificationService`):**
  - `ValidateSyntax` compiles every CEL expression up front during schema verify, submit, Event Grid draft ingestion (`draft-schemas/{blobPath}`), test updates, and regression test runs.
  - `Evaluate` executes against `.valid.json` and `.invalid.json` regression fixtures (including optional `ambientFixtures`).

---

## How It Works

### 1. Environment Setup
- Creates a `CelEnv` with `EnableOptionalSyntax = true` and custom numeric tolerance / arithmetic operator overloads (`ConfigureToleranceAndArithmeticOperators`) backed by `NumericToleranceScope`.

### 2. Expression Normalisation & Compilation Caching
- Extracts the expression string from `rule.EffectiveAssertion` (`implementation` or `assert`).
- Normalises `$`-prefixed hierarchical variables into CEL-safe identifiers before compiling:
  - `$parent` → `__edc_parent`
  - `$ancestors` → `__edc_ancestors`
  - `$root` → `__edc_root`
  - `$index` → `__edc_index`
- Compiles and caches each normalised `CelProgram` in `_compiledCache` (`ConcurrentDictionary<string, CelProgram>`).

### 3. Evaluation Bindings & Guardrails
- Builds a `MapActivation` exposing:
  - `this`, `self`, and `item` (the enriched target object)
  - `root` (and `$root` / `__edc_root`)
  - `ambient` (including opted-in `ambient.cross_submission.*`, `ambient.reference.*`, and `ambient.cde.*`)
  - `$parent`, `$ancestors`, `$index`, and top-level properties of the enriched target
- Enforces comprehension/loop safety via `EvalLimits { MaxIterations = ValidationOptions.CelMaxIterations }` (default `10,000`).
- Pushes the effective numeric epsilon onto `NumericToleranceScope`.
- Requires a **boolean** return value (`CelMustReturnBool` validation failure if an expression evaluates to a non-boolean or `ErrorValue`).

### Example Expressions
```cel
// Cross-submission sibling site reference
this.siteId in ambient.cross_submission.known_site_ids

// External reference dataset lookup
this.productType in ambient.reference.product_types

// Hierarchical parent access
$parent.assetType == 'block' ? has(this.blockId) : true
```

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `Validation:EnabledEngines` | `ValidationOptions` | Includes `"cel"` | Must include `"cel"` to permit execution. |
| `Validation:CelMaxIterations` | `ValidationOptions` | `10000` | Maximum comprehension/loop iterations per CEL evaluation. |
| `Validation:FloatArtifactEpsilon` | `ValidationOptions` | `1e-9` | Baseline numeric comparison tolerance. |
| `Validation:CurrencyRoundingTolerance` | `ValidationOptions` | `null` | Optional global financial comparison tolerance. |
| `NumericToleranceOverride` | `SchemaValidationPolicy` / ODCS | `null` | Per-schema comparison tolerance override (highest priority). |
