# Step 3: Cross-Submission Enrichment (`cross-submission-enrichment`)

[← Step 2: Identifier Extraction](02-identifier-extraction.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 4 — Reference Data Enrichment →](04-reference-data-enrichment.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `cross-submission-enrichment` (`WorkflowStepIds.CrossSubmissionEnrichment`) |
| **Engine ID** | `cross-submission-enrichment` |
| **Engine Kind** | `context-enrichment` (`ValidationEngineKinds.ContextEnrichment`) |
| **Pipeline Position** | Step 3 of 5 (`WorkflowDefinition.DefaultSubmissionSteps`) |
| **Default Binding** | `Required: false`, `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `CrossSubmissionEnrichmentWorkflowStep`, `BlobIdentifierIndexRepository` |
| **Source Files** | `src/EstateDataCollection.Application/Validators/Workflow/Steps/CrossSubmissionEnrichmentWorkflowStep.cs`<br/>`src/EstateDataCollection.Infrastructure/Persistence/BlobIdentifierIndexRepository.cs`<br/>`src/EstateDataCollection.Domain/Schema/CrossSubmissionDraftPolicy.cs` |

---

## What It Is For

Correlates **sibling submissions** belonging to the same establishment identifier (both `Draft` and `Finalised`) so downstream quality rules can validate cross-survey references—such as checking that a condition survey references a `siteId`, `blockId`, or `evidenceId` declared in another submission for the same school.

It also enforces **`CrossSubmissionDraftPolicy`** during finalisation to control whether a submission may finalise while sibling submissions for the same establishment are still unfinalised drafts.

---

## Pipelines & Current Triggers

### Runtime Payload Pipeline (`WorkflowRunner`)
- **Draft save (`PUT /api/submissions/{submissionId}` → `SubmissionDraft`):**
  - Loads sibling `Draft` and `Finalised` submissions into `ambient.cross_submission.*`.
  - `CrossSubmissionDraftPolicy` is **not enforced** on draft saves so related surveys can be drafted concurrently.
  - After saving the draft, `UpdateSubmissionUseCase` upserts this submission as `Status = "Draft"` in the identifier index.
- **Status / readiness check (`GET /api/submissions/{submissionId}` & `/check` → `SubmissionFinalise`):**
  - Loads siblings and **enforces `CrossSubmissionDraftPolicy`** so `isReadyToFinalise` accurately reflects whether unfinalised sibling drafts would block finalisation.
- **Finalisation (`POST /api/submissions/{submissionId}/finalise` → `SubmissionFinalise`):**
  - Loads siblings and **enforces `CrossSubmissionDraftPolicy`**.
  - On successful promotion, `BlobSubmissionInfrastructure.PromoteToProcessedAsync` updates this submission's index entry to `Status = "Finalised"` with its `PayloadPath` and `ProcessedBundlePrefix`.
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

### 2. Execution Flow (`CrossSubmissionEnrichmentWorkflowStep.ExecuteAsync`)
1. **Fixture short-circuit:** If `context.AmbientFixtures` contains `cross_submission` or `ambient.cross_submission`, injects it and extracts draft IDs via `ExtractDraftIdsFromFixture` (`draft_submission_ids`, `submissions[].status == "Draft"`, or `has_draft_references`).
2. **Clean skips:** Skips cleanly (`Succeeded: true`, trace `Skipped`) if `IIdentifierIndexRepository` is not configured or if Step 2 did not extract an identifier.
3. **Index lookup & self-exclusion:** Calls `GetEntriesAsync(extractedId.Type, extractedId.Value)`, excludes the current `context.SubmissionId`, and orders remaining siblings newest-first by `UpdatedAtUtc`.
4. **Sibling payload resolution (`ReadSiblingPayloadAsync`):**
   - **`Finalised` siblings:** Reads from the `processed` container using `ProcessedBundlePrefix/payload.json` (or `PayloadPath`).
   - **`Draft` siblings (or fallback):** Reads and merges timestamped chunks under `{submissionId}/drafts/*.json` via `DraftPayloadMerger.Merge`, falling back to `{submissionId}/draft.json`.
   - Unreadable or invalid JSON sibling payloads are skipped without failing the step.
5. **Entity harvesting (`HarvestEstateEntities`):** Tracks every sibling with `Status == "Draft"` in `draftIds`, and extracts deduplicated string IDs from:
   - `sites[]` (`id`, `siteId`, `site_id`, `name`) and nested `sites[].blocks[]`
   - Top-level `blocks[]` (`id`, `blockId`, `block_id`, `name`)
   - `evidence[]` (`id`, `evidenceId`, `evidence_id`)
6. **Ambient context injection:** Writes the enriched object to both `context.AmbientContext["cross_submission"]` and `context.AmbientContext["ambient"]["cross_submission"]`.
7. **Draft policy enforcement (`ApplyDraftPolicyAndTrace`):** Evaluated only when `OperationKind == SubmissionFinalise` and `DraftIds.Count > 0`.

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

> Because neither mode emits `Critical`, Step 5 (`quality-rules`) still executes so the caller receives all rule violations alongside the draft-policy error before finalisation rejects with `422 Unprocessable Entity`.

---

## Configuration & Options

| Setting | Source | Default | Effect |
| :--- | :--- | :--- | :--- |
| `CrossSubmissionDraftPolicy` | `SchemaValidationPolicy` / ODCS | `WarnOnDraftReferences` | Controls draft-sibling enforcement on `/finalise`. |
| `FailOnMinimumSeverity` | `SchemaValidationPolicy` / ODCS | `Error` | Determines whether `WarnOnDraftReferences` warnings escalate to blocking. |
| `Blob:Submission:IdentifierIndexPrefix` | `BlobSubmissionRepositoryOptions` | `"identifier-index/"` | Blob path prefix for establishment identifier index files in `payloads`. |

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.CrossSubmissionEnrichment`
- **Trace Outcomes:**
  - `Succeeded` (`ItemsEvaluated`: sibling count; summary notes total siblings and draft count)
  - `Skipped` (no index repository configured, or no identifier extracted)
  - `ValidationErrorsFound` (draft policy emitted a blocking issue on `/finalise`)
  - `Failed` (storage read failure from `GetEntriesAsync`, halting with `ErrorCodes.StorageReadFailed`)
