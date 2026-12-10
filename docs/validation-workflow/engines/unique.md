# Engine: Unique Combination (`unique`)

[← Back to Validation Workflow Overview](../../VALIDATION-WORKFLOW.md) | [Step 5: Quality Rules](../05-quality-rules.md)

| Attribute | Value |
| :--- | :--- |
| **Engine ID** | `unique` |
| **Engine Kind** | `quality-rule` (`ValidationEngineKinds.QualityRule`) |
| **Interface** | `IBatchQualityRuleEngine` (batch collection evaluation) |
| **Orchestrated By** | Step 5 — `quality-rules` (`QualityRulesWorkflowStep` → `QualityRuleCoordinator`) |
| **Implementation** | `UniqueCombinationQualityEngine` |
| **Source File** | `src/EstateDataCollection.Infrastructure/Workflow/Engines/UniqueCombinationQualityEngine.cs` |

---

## What It Is For

Provides built-in **$O(N)$ composite uniqueness checking** across resolved target arrays (`engine: "unique"` or `type: "unique"`). This avoids writing expensive $O(N^2)$ CEL comprehensions when verifying that combinations of fields—including ancestor fields like `$parent.productType`—are unique within a payload.

---

## Pipelines & Current Triggers

- **Runtime Payload Pipeline (`WorkflowRunner` → Step 5 `quality-rules`):** Runs on draft saves (`PUT /api/submissions/{id}`, when `RunQualityRulesOnDraftUpdate == true`), status/readiness checks (`GET /api/submissions/{id}` & `/check`), finalisation (`POST /api/submissions/{id}/finalise`), and Admin Submission Inspector (`GET /manage/submissions/{id}`).
- **Contract Verification Pipeline (`SchemaVerificationService`):**
  - `ValidateSyntax` ensures at least one field is declared in `fields` / `implementation`.
  - `EvaluateBatch` executes against `.valid.json` and `.invalid.json` regression fixtures.

---

## How It Works

### 1. Syntax Validation (`ValidateSyntax`)
- Extracts `UniqueConfig` (`fields`, `caseInsensitive`, `ignoreNulls`, `ignoreAllNull`) from the rule definition.
- Fails verification (`UniqueRuleRequiresField`) if `fields` is empty.

### 2. Batch Evaluation (`EvaluateBatch`)
1. `QualityRuleCoordinator` detects that `UniqueCombinationQualityEngine` implements `IBatchQualityRuleEngine` and passes the entire resolved target list in one call (instead of calling `Evaluate` per item).
2. Short-circuits with `0` violations if `targets.Count <= 1`.
3. Iterates through every target once, constructing a canonical composite key separated by ASCII Unit Separator (`\u001F`) using a reusable `StringBuilder`:
   - Resolves dot paths relative to each target, with fast zero-clone support for `$parent.*` (including chained `$parent.$parent.*`), `$root.*`, and `$index`.
   - Applies `caseInsensitive` normalisation when configured.
   - Skips an item if `ignoreNulls` is `true` and any key field is null, or if `ignoreAllNull` is `true` and all key fields are null.
4. Inserts the key into a `HashSet<string>` (`StringComparer.Ordinal`). Whenever `seen.Add(key)` returns `false`, records a `BatchRuleViolation` at the exact JSON Pointer path of the duplicate item (`target.TargetPath`).

### Example Rule Configuration
```json
{
  "id": "UNIQ-BLOCK-CODE",
  "engine": "unique",
  "path": "sites[].blocks[]",
  "fields": ["$parent.id", "code"],
  "severity": "Error",
  "description": "Block code must be unique within each site"
}
```

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `Validation:EnabledEngines` | `ValidationOptions` | Includes `"unique"` | Must include `"unique"` to permit execution. |
| `fields` | Rule definition | *(required)* | One or more dot paths forming the composite uniqueness key. |
| `caseInsensitive` | Rule implementation config | `false` | Case-insensitive string key comparison. |
| `ignoreNulls` | Rule implementation config | `false` | Skip targets where any key field is null/missing. |
| `ignoreAllNull` | Rule implementation config | `false` | Skip targets where all key fields are null/missing. |
