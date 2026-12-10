# Step 5: Quality Rules (`quality-rules`)

[← Step 4: Reference Data Enrichment](04-reference-data-enrichment.md) | [Overview](../VALIDATION-WORKFLOW.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `quality-rules` (`WorkflowStepIds.QualityRules`) |
| **Delegated Engine IDs** | `jsonlogic`, `cel`, `unique` |
| **Engine Kind** | `quality-rule` (`ValidationEngineKinds.QualityRule`) |
| **Pipeline Position** | Step 5 of 5 (`WorkflowDefinition.DefaultSubmissionSteps`) |
| **Default Binding** | `Required: true`, `RunCondition: NoCriticalIssues`, `DependsOnSteps: ["json-schema"]` |
| **Implementation** | `QualityRulesWorkflowStep`, `QualityRuleCoordinator`, `RuleTargetResolver`, `IRuleContextEnricher` |
| **Source Files** | `src/EstateDataCollection.Application/Validators/Workflow/Steps/QualityRulesWorkflowStep.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/QualityRuleCoordinator.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/QualityRuleCoordinator.Runbook.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/RuleTargetResolver.cs` |

---

## What It Is For

Evaluates domain and business quality rules attached to a schema contract (from `.rules.json` or ODCS v3.2.0 YAML `quality` blocks) across all enabled rule engines, enforcing runbook execution order, dependency skipping, stop-on-failure semantics, and severity-based gating.

For details on each individual rule engine dispatched by this step, see:
- [`jsonlogic` — JsonLogic Quality Engine](engines/jsonlogic.md)
- [`cel` — CEL Quality Engine](engines/cel.md)
- [`unique` — Unique Combination Quality Engine](engines/unique.md)

---

## Pipelines & Current Triggers

### Runtime Payload Pipeline (`WorkflowRunner`)
- **Draft save (`PUT /api/submissions/{submissionId}` → `SubmissionDraft`):**
  - Runs when `ValidationOptions.RunQualityRulesOnDraftUpdate == true` (default).
  - If `false`, records a `Skipped` trace for every distinct engine referenced by the schema's rules and succeeds.
- **Status / readiness check (`GET /api/submissions/{submissionId}` & `/check` → `SubmissionFinalise`):** Runs whenever Step 1 (`json-schema`) succeeded and no `Critical` issues were emitted.
- **Finalisation (`POST /api/submissions/{submissionId}/finalise` → `SubmissionFinalise`):** Runs whenever Step 1 succeeded and no `Critical` issues exist; any rule issue at or above `SchemaValidationPolicy.FailOnMinimumSeverity` blocks finalisation (`422 Unprocessable Entity`).
- **Admin submission inspection (`GET /manage/submissions/{submissionId}` → `SubmissionFinalise`):** Evaluates unfinalised drafts to show live pending issues and per-engine traces.

### Contract Verification Pipeline (`SchemaVerificationService`)
- **Rule syntax validation (`ValidateRulesSyntax`):** Checks required metadata (`id`, `description`, `path`, assertion/fields), resolves enabled engines, and calls each engine's `ValidateSyntax`.
- **Fixture evaluation:** Runs `QualityRuleCoordinator.ValidateAsync` on `.valid.json` and `.invalid.json` fixtures with optional `ambientFixtures` and `SchemaValidationPolicy.NumericToleranceOverride`.

---

## How It Works

### 1. Prerequisite & Skip Checks
- **WorkflowRunner gate:** Skipped automatically if Step 1 (`json-schema`) failed (`DependsOnSteps: ["json-schema"]`) or if any earlier step emitted a `RuleSeverity.Critical` issue (`RunCondition: NoCriticalIssues`).
- **No rules configured:** Returns `Succeeded: true` immediately if `context.Schema.Rules` is empty.
- **Draft toggle:** Skipped on `SubmissionDraft` when `ValidationOptions.RunQualityRulesOnDraftUpdate == false`.

### 2. Engine Resolution
- Each rule's engine is resolved via `rule.ResolveEngine(ValidationOptions.DefaultEngine)` (default `"jsonlogic"`).
- Checked against `ValidationOptions.EnabledEngines` (default `["jsonlogic", "cel", "unique"]`) and registered `IQualityRuleEngine` DI instances.
- Missing or disabled engines follow `ValidationOptions.UnknownEngineBehavior` (`Fail` by default, or `Skip`).

### 3. Runbook Topological Sorting (`SortRulesForRunbook`)
- Builds a directed dependency graph from each rule's `DependsOn` list.
- Enqueues ready rules (`inDegree == 0`) into a priority queue ordered by **`(Stage, Order, OriginalIndex)`**.
- **Dependency skipping:** If any rule ID listed in `DependsOn` failed during execution, the dependent rule is skipped (and recorded in `SkippedRunbookCount`).
- **Stage halting (`StopOnFailure`):** If a rule fails with `StopOnFailure` enabled (defaults to `true` for `RuleSeverity.Critical` rules), subsequent stages are halted.

### 4. Target Resolution & Context Enrichment (`RuleTargetResolver`)
- Expands dot/array `path` patterns (e.g. `/`, `sites[].blocks[]`, `elements[].occurrences[]`) into concrete `ResolvedRuleTarget` instances.
- For each target, builds an isolated enriched JSON object containing:
  1. Target node properties (and nested child focus properties when targeting an object property).
  2. Root top-level payload properties as fallback (without overwriting target-local fields).
  3. Hierarchical navigation keys: `$parent`, `$ancestors`, `$root`, and `$index`.
  4. Server-derived ambient context (`ambient.cross_submission`, `ambient.reference`, and enricher outputs) — **overwriting** any identically named client payload keys so callers cannot spoof server-derived lookups.
- **Built-in `IRuleContextEnricher` implementations:**
  - **`EstateAmbientReferenceEnricher`** (`src/EstateDataCollection.Infrastructure/Workflow/Enrichment/EstateAmbientReferenceEnricher.cs`): Populates payload-wide `valid_site_ids`, `valid_block_ids`, and `valid_evidence_ids` from the current submission's `sites[]`, `sites[].blocks[]`, and `evidence[]`.
  - **`SurveyAnswerContextEnricher`** (`src/EstateDataCollection.Infrastructure/Workflow/Enrichment/SurveyAnswerContextEnricher.cs`): Adds per-target helper flags `value_is_numeric`, `value_is_boolean`, and `question.expected_asset_type` for survey answer rules.

### 5. Dispatch & Numeric Tolerance
- Pushes `context.EffectiveNumericTolerance` onto `NumericToleranceScope` (priority: `SchemaValidationPolicy.NumericToleranceOverride` → `ValidationOptions.CurrencyRoundingTolerance` → `ValidationOptions.FloatArtifactEpsilon` (`1e-9`)).
- Dispatches batch engines (`IBatchQualityRuleEngine`, e.g. `unique`) once over the entire target collection (`EvaluateBatch`), and per-target engines (`jsonlogic`, `cel`) across each resolved target (`Evaluate`).

### 6. Severity Gating
- Collects all violations across all four `RuleSeverity` tiers (`Critical`, `Error`, `Warning`, `Info`) into `context.AllIssues`.
- Marks the step `Succeeded = !HasIssuesAtOrAbove(errors, context.Policy.FailOnMinimumSeverity)`.

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `FailOnMinimumSeverity` | `SchemaValidationPolicy` / ODCS | `Error` | Minimum severity considered blocking (`Critical`, `Error`, `Warning`, `Info`). |
| `NumericToleranceOverride` | `SchemaValidationPolicy` / ODCS | `null` | Per-schema numeric comparison epsilon override. |
| `Validation:EnabledEngines` | `ValidationOptions` | `["jsonlogic", "cel", "unique"]` | Whitelist of permitted rule engine IDs. |
| `Validation:DefaultEngine` | `ValidationOptions` | `"jsonlogic"` | Default engine when a rule omits `engine`. |
| `Validation:UnknownEngineBehavior` | `ValidationOptions` | `Fail` | `Fail` or `Skip` when a rule targets an unknown/disabled engine. |
| `Validation:RunQualityRulesOnDraftUpdate` | `ValidationOptions` | `true` | Controls whether quality rules run during `SubmissionDraft` updates. |
| `Validation:FloatArtifactEpsilon` | `ValidationOptions` | `1e-9` | Baseline floating-point comparison tolerance. |
| `Validation:CurrencyRoundingTolerance` | `ValidationOptions` | `null` | Optional global financial rounding tolerance override. |

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.QualityRulesValidator` (with `engineOverride` listing the distinct engines used by the schema).
- **Per-Engine Traces:** Emits one `ValidationEngineTrace` per invoked (or skipped) rule engine (`jsonlogic`, `cel`, `unique`), capturing rules evaluated, violations, skipped counts, advisory `Info` counts, and elapsed milliseconds.
