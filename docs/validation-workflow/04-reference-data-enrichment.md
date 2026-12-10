# Step 4: Reference Data Enrichment (`reference-data-enrichment`)

[← Step 3: Cross-Submission Enrichment](03-cross-submission-enrichment.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 5 — Quality Rules →](05-quality-rules.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `reference-data-enrichment` (`WorkflowStepIds.ReferenceDataEnrichment`) |
| **Engine ID** | `reference-data-enrichment` |
| **Engine Kind** | `context-enrichment` (`ValidationEngineKinds.ContextEnrichment`) |
| **Pipeline Position** | Step 4 of 5 (`WorkflowDefinition.DefaultSubmissionSteps`) |
| **Default Binding** | `Required: false`, `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `ReferenceDataEnrichmentWorkflowStep`, `BlobReferenceDataProvider` |
| **Source Files** | `src/EstateDataCollection.Application/Validators/Workflow/Steps/ReferenceDataEnrichmentWorkflowStep.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/Enrichment/BlobReferenceDataProvider.cs` |

---

## What It Is For

Loads external, versioned JSON reference datasets (e.g. permitted product types, repair item catalogues, lookup tables) into `ambient.reference.*` so quality rules can validate domain values dynamically without embedding large static lists inside the schema contract.

---

## Pipelines & Current Triggers

### Runtime Payload Pipeline (`WorkflowRunner`)
Runs on every payload validation operation (`SubmissionDraft` and `SubmissionFinalise`):
- `PUT /api/submissions/{submissionId}` (`UpdateSubmissionUseCase`)
- `GET /api/submissions/{submissionId}` & `/check` (`GetSubmissionStatusUseCase`)
- `POST /api/submissions/{submissionId}/finalise` (`FinaliseSubmissionUseCase`)
- `GET /manage/submissions/{submissionId}` (`GetSubmissionDetailUseCase`)

### Dry-Run / Verification Fixtures
- During `POST /api/schemas/verify`, workbench verification, and regression test runs, callers can supply `ambientFixtures` containing `reference` or `ambient.reference`.
- When fixtures are present alongside `BlobReferenceDataProvider`, fixture keys overlay any loaded storage datasets so offline tests can deterministically override reference data.

---

## How It Works

1. **Skip Check:** If `IReferenceDataProvider` is `null` and no `reference` / `ambient.reference` fixtures were supplied, records a `Skipped` trace and returns `Succeeded: true`.
2. **In-Memory Caching (`BlobReferenceDataProvider`):**
   - Caches loaded datasets in `IMemoryCache` under `refdata:{schemaName}:v{version}` for `ValidationOptions.ReferenceDataCacheSeconds` (default `300` seconds; caching disabled when `<= 0`).
3. **Layered Resolution Precedence** (higher priority overwrites lower priority for identically named datasets):
   1. **Local filesystem** (optional, when `ValidationOptions.ReferenceDataLocalPath` exists):
      - `{rootDir}/*.json`
      - `{rootDir}/{schemaName}/*.json`
      - `{rootDir}/{schemaName}/v{version}/*.json`
      - `{rootDir}/{schemaName}-v{version}/*.json`
   2. **Azure Blob Storage `reference-data` container** (overlays local files, ordered by priority `0` → `3`):
      - Priority `0`: `{dataset}.json` (container root / global)
      - Priority `1`: `{schemaName}/{dataset}.json` (schema-wide)
      - Priority `2`: `{schemaName}-v{version}/{dataset}.json` (flat versioned folder)
      - Priority `3`: `{schemaName}/v{version}/{dataset}.json` (nested versioned folder)
   3. **Dry-run `ambientFixtures`** (highest precedence, overlays both local and blob datasets).
4. **Key Aliasing:** Every dataset is registered under its filename without extension (e.g. `product-types`) **and** an underscore alias if it contains hyphens (e.g. `product_types`) so both CEL property access (`ambient.reference.product_types`) and bracket/JsonLogic access work cleanly.
5. **Ambient Context Injection:** Writes the merged `JsonObject` into both `context.AmbientContext["reference"]` and `context.AmbientContext["ambient"]["reference"]`.

Example CEL rule consuming reference data:
```cel
this.productType in ambient.reference.product_types
```

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `Blob:Submission:ReferenceDataContainerName` | `BlobSubmissionRepositoryOptions` | `"reference-data"` | Blob container name for versioned reference datasets. |
| `Validation:ReferenceDataLocalPath` | `ValidationOptions` | `null` | Optional local directory searched for `*.json` reference files (useful in offline dev/tests). |
| `Validation:ReferenceDataCacheSeconds` | `ValidationOptions` | `300` | In-memory cache TTL in seconds per `{schemaName}:v{version}`. |

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.ReferenceDataEnrichment`
- **Trace Outcomes:**
  - `Succeeded` (`ItemsEvaluated`: number of dataset keys injected; summary notes key count or `"No reference datasets registered for schema"`)
  - `Skipped` (provider not configured and no reference fixtures supplied)
  - `Failed` (storage read failure, halting the workflow with `ErrorCodes.StorageReadFailed`)
