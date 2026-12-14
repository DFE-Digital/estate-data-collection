# Step 4: Cross-Submission Enrichment (`cross-submission-enrichment`)

[← Step 3: Payload Entity Enrichment](payload-entity-enrichment.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 5 — Reference Data Enrichment →](reference-data-enrichment.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `cross-submission-enrichment` (`WorkflowStepIds.CrossSubmissionEnrichment`) |
| **Engine ID** | `cross-submission-enrichment` |
| **Engine Kind** | `context-enrichment` (`ValidationEngineKinds.ContextEnrichment`) |
| **Pipeline Position** | Step 4 of 7 (`WorkflowDefinition.DefaultSubmissionSteps` & `DefaultVerificationSteps`) |
| **Default Binding** | `Required: false`, `DefaultEnabled: false` (**opt-in**), `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `CrossSubmissionEnrichmentWorkflowStep` (`WorkflowStepBase`), `BlobIdentifierIndexRepository`, `NullIdentifierIndexRepository` |
| **Source Files** | `src/EstateDataCollection.Application/Workflow/Steps/CrossSubmissionEnrichmentWorkflowStep.cs`<br/>`src/EstateDataCollection.Infrastructure/Persistence/IdentifierIndexing/BlobIdentifierIndexRepository.cs`<br/>`src/EstateDataCollection.Infrastructure/Persistence/IdentifierIndexing/NullIdentifierIndexRepository.cs`<br/>`src/EstateDataCollection.Domain/Schema/CrossSubmissionDraftPolicy.cs` |

---

## What It Is For

Correlates **sibling submissions** belonging to the same establishment identifier (both `Draft` and `Finalised`) so downstream quality rules can validate cross-survey references—such as checking that a condition survey references a `siteId`, `blockId`, or `evidenceId` declared in another submission for the same school.

It also enforces **`CrossSubmissionDraftPolicy`** during finalisation to control whether a submission may finalise while sibling submissions for the same establishment are still unfinalised drafts.

### Default-Off Opt-In & Gated `identifier-index` Writes (ADR 0028)

`CrossSubmissionEnrichmentWorkflowStep` defaults to **Off** (`DefaultEnabled = false`). Schemas that participate in cross-submission correlation—**both** the consumer contract reading `ambient.cross_submission.*` and any prerequisite sibling contract whose submissions must be indexed—must opt in via layered activation (`Validation:WorkflowStepDefaults`, `ContractGroupProfile.StepDefaults`, or per-schema `workflow.steps` / `validationPolicy.steps`):

```yaml
customProperties:
  - property: workflow.steps
    value:
      cross-submission-enrichment:
        enabled: true
```

When `cross-submission-enrichment` is effectively disabled:
- `WorkflowStepBase.CanRun(...)` bypasses the step without reading blob storage.
- `UpdateSubmissionUseCase` and `FinaliseSubmissionUseCase` / `BlobSubmissionInfrastructure.PromoteToProcessedAsync` skip all `identifier-index` upserts, avoiding unnecessary blob I/O and ETag contention.
- When `IIdentifierIndexRepository` is not backed by blob storage, DI registers the pure Null Object **`NullIdentifierIndexRepository`** ([ADR 0030](../decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)) returning empty collections and no-op `Result.Success()` writes—eliminating nullable repository dependencies.

---

## Pipelines & Current Triggers

### Runtime Payload Pipeline (`WorkflowRunner`)
- **Draft save (`PUT /api/submissions/{submissionId}` → `SubmissionDraft`):**
  - Loads sibling `Draft` and `Finalised` submissions into `ambient.cross_submission.*`.
  - `CrossSubmissionDraftPolicy` is **not enforced** on draft saves so related surveys can be drafted concurrently.
  - After saving the draft, `UpdateSubmissionUseCase` upserts this submission as `Status = "Draft"` in the identifier index **only if `cross-submission-enrichment` is effectively enabled**.
- **Status / readiness check (`GET /api/submissions/{submissionId}` & `/check` → `SubmissionFinalise`):**
  - Loads siblings and **enforces `CrossSubmissionDraftPolicy`** so `isReadyToFinalise` accurately reflects whether unfinalised sibling drafts would block finalisation.
- **Finalisation (`POST /api/submissions/{submissionId}/finalise` → `SubmissionFinalise`):**
  - Loads siblings and **enforces `CrossSubmissionDraftPolicy`**.
  - On successful promotion, `FinaliseSubmissionUseCase` passes `updateIdentifierIndex: isCrossSubmissionEnabled` to `BlobSubmissionInfrastructure.PromoteToProcessedAsync`, updating this submission's index entry to `Status = "Finalised"` with its `PayloadPath` and `ProcessedBundlePrefix` **only when `cross-submission-enrichment` is effectively enabled**.
- **Admin submission inspection (`GET /manage/submissions/{submissionId}` → `SubmissionFinalise`):**
  - Evaluates unfinalised drafts under finalise rules, surfacing cross-submission and draft-policy diagnostics.

### Dry-Run / Verification Fixtures
- When `context.AmbientFixtures` provides `cross_submission` or `ambient.cross_submission` (e.g. during programmatic `SchemaVerify` or regression testing), the step injects the fixture directly and skips live blob storage lookups.

---

## How It Works

### 1. Identifier Index Maintenance (`BlobIdentifierIndexRepository`)
- Stored in the `payloads` container at `{IdentifierIndexPrefix}{type}/{value}.json` (default: `identifier-index/{type}/{value}.json`).
- Serialised as an `IdentifierIndexDocument` containing `IdentifierIndexEntry` records (`SubmissionId`, `SchemaName`, `SchemaVersion`, `Status`, `UpdatedAtUtc`, `PayloadPath`, `ProcessedBundlePrefix`).
- `UpsertEntryAsync` uses optimistic concurrency (`IfMatch` / `IfNoneMatch` ETag conditions) with up to `4` retries, deduplicating by `SubmissionId` and sorting entries newest-first by `UpdatedAtUtc`.

### 2. Execution Flow (`CanRun` → `ExecuteAsync`)
1. **`CanRun` Gate:** Checks layered step enablement via `WorkflowStepBase.CanRun(...)`. Allows execution immediately if `context.AmbientFixtures` provides `cross_submission` or `ambient.cross_submission`; otherwise skips cleanly (`SkippedNoIdentifierExtracted`) if Step 2 did not extract an identifier.
2. **Fixture short-circuit:** If `context.AmbientFixtures` contains `cross_submission` or `ambient.cross_submission`, injects it and extracts draft IDs via `ExtractDraftIdsFromFixture` (`draft_submission_ids`, `submissions[].status == "Draft"`, or `has_draft_references`).
3. **Index lookup & self-exclusion:** Calls non-null `_indexRepository.GetEntriesAsync(extractedId.Type, extractedId.Value)` (`BlobIdentifierIndexRepository` or `NullIdentifierIndexRepository`), excludes the current `context.SubmissionId`, and orders remaining siblings newest-first by `UpdatedAtUtc`.
4. **Sibling payload resolution (`ReadSiblingPayloadAsync`):**
   - **`Finalised` siblings:** Reads from the `processed` container using `ProcessedBundlePrefix/payload.json` (or `PayloadPath`).
   - **`Draft` siblings (or fallback):** Reads and merges timestamped chunks under `{submissionId}/drafts/*.json` via `DraftPayloadMerger.Merge`, falling back to `{submissionId}/draft.json`.
   - Unreadable or invalid JSON sibling payloads are skipped without failing the step.
5. **Entity harvesting (`HarvestEstateEntities`):** Tracks every sibling with `Status == "Draft"` in `draftIds`, and extracts deduplicated string IDs from:
   - `sites[]` (`id`, `siteId`, `site_id`, `name`) and nested `sites[].blocks[]`
   - Top-level `blocks[]` (`id`, `blockId`, `block_id`, `name`)
   - `evidence[]` (`id`, `evidenceId`, `evidence_id`)
6. **Ambient context injection & typed flow state:** Writes the enriched object to both `context.AmbientContext["cross_submission"]` and `context.AmbientContext["ambient"]["cross_submission"]`, and records `DraftCount` on the typed `SubmissionFlowContextItem`.
7. **Draft policy enforcement (`ApplyDraftPolicy`):** Evaluated only when `OperationKind == SubmissionFinalise` and `DraftIds.Count > 0`.

---

## Injected Context Shape (`ambient.cross_submission`)

```json
{
  "identifierType": "LAEstab",
  "identifierValue": "1234567",
  "known_site_ids": ["SITE-1", "SITE-2"],
  "known_block_ids": ["BLK-A", "BLK-B"],
  "known_evidence_ids": ["EV-001"],
  "has_draft_references": true,
  "draft_submission_ids": ["<guid>"],
  "submissions": [
    {
      "submissionId": "<guid>",
      "schemaName": "site_baseline",
      "schemaVersion": 1,
      "status": "Finalised",
      "updatedAtUtc": "2026-...",
      "siteIds": ["SITE-1"],
      "blockIds": ["BLK-A"],
      "payload": { "...full sibling JSON..." }
    }
  ],
  "by_schema": {
    "site_baseline": { "...newest sibling object for that schemaName..." }
  }
}
```

Example CEL rule consuming this context:
```cel
this.siteId in ambient.cross_submission.known_site_ids
```

---

## Draft Policy Modes (`CrossSubmissionDraftPolicy`)

Configured per schema version on `SchemaValidationPolicy.CrossSubmissionDraftPolicy` (or ODCS `customProperties` key `crossSubmissionDraftPolicy` / `validation.crossSubmissionDraftPolicy`):

| Mode | Enum Value | Issue Emitted on `/finalise` | Blocks Finalisation? |
| :--- | :---: | :--- | :--- |
| `AllowDraftReferences` | `0` | None | No |
| `WarnOnDraftReferences` *(default)* | `1` | `RuleSeverity.Warning`, `RuleId: "CrossSubmission.DraftReferenceWarning"`, `Action: "highlight_issue"` | Only if `FailOnMinimumSeverity <= Warning` |
| `BlockFinaliseOnDraftReferences` | `2` | `RuleSeverity.Error`, `RuleId: "CrossSubmission.DraftReferenceBlocked"`, `Action: "reject_submission"` | Yes (for any `FailOnMinimumSeverity` other than `Critical`) |

> Because neither mode emits `Critical`, Step 7 (`quality-rules`) still executes so the caller receives all rule violations alongside the draft-policy error before finalisation rejects with `422 Unprocessable Entity`.

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `workflow.steps.cross-submission-enrichment.enabled` | `SchemaValidationPolicy` / ODCS | `false` *(code default)* | Opts the schema into cross-submission enrichment and `identifier-index` writes (also configurable via `Validation:WorkflowStepDefaults` or `ContractGroupProfile.StepDefaults`). |
| `CrossSubmissionDraftPolicy` | `SchemaValidationPolicy` / ODCS | `WarnOnDraftReferences` | Controls draft-sibling enforcement on `/finalise`. |
| `FailOnMinimumSeverity` | `SchemaValidationPolicy` / ODCS | `Error` | Determines whether `WarnOnDraftReferences` warnings escalate to blocking. |
| `Blob:Submission:IdentifierIndexPrefix` | `BlobSubmissionRepositoryOptions` | `"identifier-index/"` | Blob path prefix for establishment identifier index files in `payloads`. |

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.CrossSubmissionEnrichment`
- **Runtime Address:** `<pipeline>.cross-submission-enrichment` (e.g. `Default.cross-submission-enrichment`)
- **Timing:** Managed centrally by `WorkflowRunner` (`context.StepDurations["cross-submission-enrichment"]`)
- **Trace Outcomes:**
  - `Succeeded` (`ItemsEvaluated`: sibling count; summary notes total siblings and draft count)
  - `Skipped` (step disabled by policy, or no identifier extracted)
  - `ValidationErrorsFound` (draft policy emitted a blocking issue on `/finalise`)
  - `Failed` (storage read failure from `GetEntriesAsync`, halting with `ErrorCodes.StorageReadFailed`)
