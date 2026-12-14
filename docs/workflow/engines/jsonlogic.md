# Engine: JsonLogic (`jsonlogic`)

[← Back to Validation Workflow Overview](../../VALIDATION-WORKFLOW.md) | [Step 7: Quality Rules](../quality-rules.md)

| Attribute | Value |
| :--- | :--- |
| **Engine ID** | `jsonlogic` |
| **Engine Kind** | `quality-rule` (`ValidationEngineKinds.QualityRule`) |
| **Interface** | `IQualityRuleEngine` (per-target evaluation) |
| **Orchestrated By** | Step 7 — `quality-rules` (`QualityRulesWorkflowStep` → `QualityRuleCoordinator`) |
| **Default Engine** | Yes (`ValidationOptions.DefaultEngine = "jsonlogic"`) |
| **Implementation** | `JsonLogicQualityEngine` |
| **Source File** | `src/EstateDataCollection.Infrastructure/Workflow/Engines/JsonLogicQualityEngine.cs` |

---

## What It Is For

Evaluates declarative JSON-AST business rules (`JsonLogic`) against resolved payload targets. It is the **default quality rule engine** whenever a rule in `.rules.json` or an ODCS contract omits an explicit `engine` property.

---

## Pipelines & Current Triggers

- **Runtime Payload Pipeline (`WorkflowRunner` → Step 7 `quality-rules`):** Runs on draft saves (`PUT /api/submissions/{id}`, when `RunQualityRulesOnDraftUpdate == true`), status/readiness checks (`GET /api/submissions/{id}` & `/check`), finalisation (`POST /api/submissions/{id}/finalise`), and Admin Submission Inspector (`GET /manage/submissions/{id}`).
- **Contract Verification Pipeline (`SchemaVerificationService`):**
  - `ValidateSyntax` executes during schema verify, submit, Event Grid draft ingestion (`draft-schemas/{blobPath}`), test updates, and regression test runs.
  - `Evaluate` executes against `.valid.json` and `.invalid.json` regression fixtures.

---

## How It Works

### 1. Syntax Validation (`ValidateSyntax`)
- Requires a non-null JSON object AST in `rule.EffectiveAssertion` (`assert` or `implementation`).
- Normalises the rule AST (`NormaliseRuleNode`, enforcing `MaxAstDepth = 64`) and verifies deserialisation into `Json.Logic.Rule`.

### 2. Payload Evaluation (`Evaluate`)
1. **AST Caching:** Retrieves or computes the normalised base AST in a thread-safe `_normalizedAstCache`.
2. **Context-Aware Binding (`BindContextAwareOperations`):** Resolves dynamic string/timestamp comparisons and `.length` properties against the enriched target node provided by `RuleTargetResolver` (which includes target fields, root fallback properties, `$parent`, `$ancestors`, `$root`, `$index`, opted-in `ambient.cross_submission`, `ambient.reference`, `ambient.cde`, `valid_site_ids`/`valid_block_ids`/`valid_evidence_ids`, and `IRuleContextEnricher` outputs).
3. **Numeric Tolerance Handlers:** Installs thread-safe global comparison wrappers (`==`, `===`, `!=`, `!==`, `<`, `<=`, `>`, `>=`) honouring `NumericToleranceScope.Current` (falling back to `CurrencyRoundingTolerance` or `FloatArtifactEpsilon = 1e-9`) to prevent IEEE-754 floating-point noise from causing false positives.
4. **Execution:** Evaluates via `Json.Logic.JsonLogic.Apply(boundAst, enrichedContextNode)` and converts the result with `IsTruthy(...)`. A `false` result emits a rule violation using the rule's `Id`, `Severity`, `Message`/`Description`, and resolved JSON Pointer path.

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `Validation:EnabledEngines` | `ValidationOptions` | Includes `"jsonlogic"` | Must include `"jsonlogic"` to permit execution. |
| `Validation:DefaultEngine` | `ValidationOptions` | `"jsonlogic"` | Selects `jsonlogic` when a rule omits `engine`. |
| `Validation:FloatArtifactEpsilon` | `ValidationOptions` | `1e-9` | Baseline numeric comparison tolerance. |
| `Validation:CurrencyRoundingTolerance` | `ValidationOptions` | `null` | Optional global financial comparison tolerance. |
| `NumericToleranceOverride` | `SchemaValidationPolicy` / ODCS | `null` | Per-schema comparison tolerance override (highest priority). |
