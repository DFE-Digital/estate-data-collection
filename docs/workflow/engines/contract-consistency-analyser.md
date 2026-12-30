# Engine: Contract Consistency Analyser (`contract-consistency-analyser`)

[← Back to Validation Workflow Overview](../../VALIDATION-WORKFLOW.md)

| Attribute | Value |
| :--- | :--- |
| **Engine ID** | `contract-consistency-analyser` (`WorkflowStepIds.ContractConsistency`) |
| **Engine Kind** | `contract-consistency` (`ValidationEngineKinds.ContractConsistency`) |
| **Pipeline** | Contract Verification & Regression Pipeline (`SchemaVerificationService`) |
| **Runs on Live Submissions?** | **No** — static contract-authoring & regression check only |
| **Implementation** | `ContractConsistencyAnalyser`, `ContractAnalyserProfile` |
| **Source Files** | `src/EstateDataCollection.Application/Validation/Consistency/ContractConsistencyAnalyser.cs`<br/>`src/EstateDataCollection.Application/Validation/Consistency/ContractConsistencyAnalyser.SchemaAst.cs`<br/>`src/EstateDataCollection.Application/Validation/Consistency/ContractConsistencyAnalyser.ExpressionInspectors.cs`<br/>`src/EstateDataCollection.Application/Validation/Consistency/ContractConsistencyAnalyser.RunbookGraph.cs`<br/>`src/EstateDataCollection.Application/Validation/Consistency/ContractConsistencyAnalyser.CrossRuleChecks.cs`<br/>`src/EstateDataCollection.Domain/Schema/ContractAnalyserProfile.cs` |

---

## What It Is For

Performs **static cross-validation** between a contract's JSON Schema AST and its attached quality rules (`JsonLogic`, `CEL`, `unique`) at contract authoring, ingestion, and regression-test time.

It catches contract authoring bugs that JSON Schema compilation and rule syntax parsers cannot detect on their own—such as typos in field paths, invalid enum comparisons, circular `DependsOn` graphs, or contradictory severity thresholds—before a broken contract is activated for surveyors.

---

## Pipelines & Current Triggers

Invoked via `SchemaVerificationService.RunConsistencyCheck(...)` on every contract verification flow:
- **Dry-run verify:** `POST /api/contracts/verify` & `POST /manage/workbench/verify` (`VerifySchemaUseCase`) — returns Always-200 structured diagnostics including all analyser findings.
- **Schema submission:** `POST /api/contracts/{schemaName}/versions/{version}` & `POST /manage/workbench/submit` (`SubmitSchemaUseCase`).
- **Event Grid draft drop:** Blob created in `draft-schemas/{blobPath}` (`IngestDraftSchemaEvent` → `IngestDraftSchemaUseCase`).
- **Fixture updates:** `PUT /api/contracts/{schemaName}/versions/{version}/tests` & `POST /manage/contracts/{schemaName}/{version}/tests` (`UpdateSchemaTestsUseCase`).
- **Live regression test runs:** `POST /api/contracts/tests/run`, `POST /manage/tests/run`, and `POST /manage/contracts/{schemaName}/{version}/tests/run` (`RunSchemaTestsUseCase`).

---

## How It Works (The 6 Static Checks)

When `candidateRules` is non-empty, `ContractConsistencyAnalyser.Analyse(rawSchemaJson, rules, profile, validationPolicy, validationOptions, groupProfile)` resolves the active `ContractAnalyserProfile` and runs:

1. **Runbook Dependency Graph (`AnalyseRunbookGraph`):**
   - **`missing_dependency` (`RuleDependencies`):** A rule's `DependsOn` references a rule ID that does not exist in the contract.
   - **`later_stage_dependency` (`RuleDependencies`):** A rule in an earlier `Stage` depends on a rule in a later `Stage`.
   - **`dependency_cycle` (`RuleDependencies`):** Uses 3-color DFS to detect circular `DependsOn` cycles (non-DAG) and reports the cycle chain (e.g. `R1 -> R2 -> R1`).
2. **JSON Schema AST Path & Casing Alignment (`SchemaAst` + `ExpressionInspectors`):**
   - Parses the JSON Schema into a bounded AST (`MaxAstDepth = 12`).
   - Inspects rule `path` targets (`path_casing`, `missing_path` → `RuleTargetPaths`) and referenced properties inside JsonLogic, CEL, and `unique` rules (`field_casing` → `RuleFieldCasing`, `missing_field` → `RuleFieldExistence`), ignoring reserved CEL words and ambient roots (`ambient`, `$ancestors`, `$index`, `valid_site_ids`, etc.).
3. **Enum & Literal Mismatches (`ExpressionInspectors`):**
   - **`enum_literal_mismatch` (`EnumLiterals`):** Compares literal string/scalar values referenced in rule assertions against the JSON Schema's `enum` / `const` declarations on the corresponding field, catching impossible conditions or typos.
4. **Severity & Numeric Threshold Inversions (`CrossRuleChecks`):**
   - **`threshold_severity_inversion` / `schema_bound_conflict` (`ThresholdInversions`):** Collects numeric bounds across rules targeting the same canonical field and detects contradictory thresholds (such as a `Warning` threshold stricter than an `Error` threshold, or inverted min/max bounds).
5. **Required vs. Conditional-Optional Conflicts (`CrossRuleChecks`):**
   - **`required_vs_conditional_optional` (`RequiredVsOptionalConflicts`):** Detects conflicts where one rule (or schema) enforces a field as unconditionally required while another rule treats it as conditionally optional.
6. **Disabled-Step Ambient References (`AnalyseDisabledStepAmbientReferences` — ADR 0029):**
   - **`disabled_step_ambient_reference` (`DisabledStepAmbientReferences`):** Inspects JsonLogic `var` paths and CEL identifier chains against the effective layered activation state (`WorkflowStepActivationResolver.IsStepEnabled`) for opt-in enrichment steps, flagging rules that reference ambient context produced by a step that is currently disabled:
     - `ambient.cde.*` / `cde.*` → requires `cde-view-enrichment`
     - `ambient.reference.*` / `ambient.ref.*` / `reference.*` → requires `reference-data-enrichment`
     - `ambient.cross_submission.*` / `cross_submission.*` → requires `cross-submission-enrichment`
     - `valid_site_ids`, `valid_block_ids`, `valid_evidence_ids` → requires `payload-entity-enrichment`

---

## Per-Group `ContractAnalyserProfile` Severities (ADR 0029)

Every check can be configured per Contract Group under `ContractGroups:Groups:<group>:AnalyserProfile` using `AnalyserCheckSeverity`:
- **`Off`** — suppresses the check completely (no findings emitted).
- **`Warning`** — emits a non-blocking `RuleSeverity.Warning` (`highlight_issue`), transitioning submitted contracts to `Unvalidated` pending operator sign-off.
- **`Error`** — emits a blocking `RuleSeverity.Error` (`reject_schema`), transitioning submitted contracts to `Invalid`.

| Profile Property | Check Key(s) | `submission` Default | `qa-ingest` / `qa-results` Default (`CreateInternalContractDefault`) |
| :--- | :--- | :---: | :---: |
| `IdentifierAlignment` | *(enforced by `IdentifierSchemaValidator` during verify & schedule)* | `Error` | `Off` |
| `RuleFieldExistence` | `missing_field` | `Error` | `Error` |
| `RuleFieldCasing` | `field_casing` | `Error` | `Error` |
| `RuleTargetPaths` | `path_casing`, `missing_path` | `Error` | `Error` |
| `RuleDependencies` | `missing_dependency`, `later_stage_dependency`, `dependency_cycle` | `Error` | `Error` |
| `EnumLiterals` | `enum_literal_mismatch` | `Error` | `Error` |
| `ThresholdInversions` | `threshold_severity_inversion`, `schema_bound_conflict` | `Warning` | `Warning` |
| `RequiredVsOptionalConflicts` | `required_vs_conditional_optional` | `Warning` | `Warning` |
| `DisabledStepAmbientReferences` | `disabled_step_ambient_reference` | `Warning` | `Warning` |

---

## Severity Mapping & Lifecycle Impact

| Finding Severity | Action Tag | Effect on Schema Lifecycle |
| :--- | :--- | :--- |
| `Critical` / `Error` | `reject_schema` | Added to verification `Errors`; submission persists as **`Invalid`** (cannot be scheduled or activated). |
| `Warning` / `Info` | `highlight_issue` | Added to verification `Warnings`; submission persists as **`Unvalidated`** (requires explicit operator sign-off via `PATCH .../signoff` before scheduling). |

---

## Trace & Audit Output

- **Engine Descriptor:** `ContractConsistencyAnalyser.EngineDescriptor` (`EngineId: "contract-consistency-analyser"`, `Kind: "contract-consistency"`).
- Recorded in `SchemaVerificationResult.EngineTraces` (and persisted onto `SchemaMetadata.LastTestRunEngineTraces` during regression test runs), tracking `ItemsEvaluated` (rule count), `ViolationCount`, `WarningCount`, and elapsed duration.
