# Engine: Contract Consistency Analyser (`contract-consistency-analyser`)

[← Back to Validation Workflow Overview](../../VALIDATION-WORKFLOW.md)

| Attribute | Value |
| :--- | :--- |
| **Engine ID** | `contract-consistency-analyser` (`WorkflowStepIds.ContractConsistency`) |
| **Engine Kind** | `contract-consistency` (`ValidationEngineKinds.ContractConsistency`) |
| **Pipeline** | Contract Verification & Regression Pipeline (`SchemaVerificationService`) |
| **Runs on Live Submissions?** | **No** — static contract-authoring & regression check only |
| **Implementation** | `ContractConsistencyAnalyser` |
| **Source Files** | `src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyser.cs`<br/>`src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyzer.SchemaAst.cs`<br/>`src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyzer.ExpressionInspectors.cs`<br/>`src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyzer.RunbookGraph.cs`<br/>`src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyzer.CrossRuleChecks.cs` |

---

## What It Is For

Performs **static cross-validation** between a contract's JSON Schema AST and its attached quality rules (`JsonLogic`, `CEL`, `unique`) at contract authoring, ingestion, and regression-test time.

It catches contract authoring bugs that JSON Schema compilation and rule syntax parsers cannot detect on their own—such as typos in field paths, invalid enum comparisons, circular `DependsOn` graphs, or contradictory severity thresholds—before a broken contract is activated for surveyors.

---

## Pipelines & Current Triggers

Invoked via `SchemaVerificationService.RunConsistencyCheck(...)` on every contract verification flow:
- **Dry-run verify:** `POST /api/schemas/verify` & `POST /manage/workbench/verify` (`VerifySchemaUseCase`) — returns Always-200 structured diagnostics including all analyser findings.
- **Schema submission:** `POST /api/schemas/{schemaName}/versions/{version}` & `POST /manage/workbench/submit` (`SubmitSchemaUseCase`).
- **Event Grid draft drop:** Blob created in `draft-schemas/{blobPath}` (`IngestDraftSchemaEvent` → `IngestDraftSchemaUseCase`).
- **Fixture updates:** `PUT /api/schemas/{schemaName}/versions/{version}/tests` & `POST /manage/schemas/{schemaName}/{version}/tests` (`UpdateSchemaTestsUseCase`).
- **Live regression test runs:** `POST /api/schemas/tests/run`, `POST /manage/tests/run`, and `POST /manage/schemas/{schemaName}/{version}/tests/run` (`RunSchemaTestsUseCase`).

---

## How It Works (The 5 Static Checks)

When `candidateRules` is non-empty, `ContractConsistencyAnalyser.Analyse(rawSchemaJson, rules)` runs:

1. **Runbook Dependency Graph (`AnalyseRunbookGraph`):**
   - **`missing_dependency` (`Error`):** A rule's `DependsOn` references a rule ID that does not exist in the contract.
   - **`later_stage_dependency` (`Error`):** A rule in an earlier `Stage` depends on a rule in a later `Stage`.
   - **`dependency_cycle` (`Error`):** Uses 3-color DFS to detect circular `DependsOn` cycles (non-DAG) and reports the cycle chain (e.g. `R1 -> R2 -> R1`).
2. **JSON Schema AST Path & Casing Alignment (`SchemaAst` + `ExpressionInspectors`):**
   - Parses the JSON Schema into a bounded AST (`MaxAstDepth = 12`).
   - Inspects rule `path` targets and referenced properties inside JsonLogic, CEL, and `unique` rules (ignoring reserved CEL words and ambient roots like `ambient`, `$ancestors`, `$index`, `valid_site_ids`, etc.).
   - Flags non-existent property paths and casing mismatches against schema properties.
3. **Enum & Literal Mismatches (`ExpressionInspectors`):**
   - Compares literal string/scalar values referenced in rule assertions against the JSON Schema's `enum` / `const` declarations on the corresponding field, catching impossible conditions or typos.
4. **Severity & Numeric Threshold Inversions (`CrossRuleChecks`):**
   - Collects numeric bounds across rules targeting the same canonical field and detects contradictory thresholds (such as a `Warning` threshold that is stricter than an `Error` threshold, or inverted min/max bounds).
5. **Required vs. Conditional-Optional Conflicts (`CrossRuleChecks`):**
   - Detects conflicts where one rule (or schema) enforces a field as unconditionally required while another rule treats it as conditionally optional.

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
