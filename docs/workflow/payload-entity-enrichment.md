# Step 4: Payload Entity Enrichment (`payload-entity-enrichment`)

[← Step 3: Identifier Access Check](identifier-access-check.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 5 — Cross-Submission Enrichment →](cross-submission-enrichment.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `payload-entity-enrichment` (`WorkflowStepIds.PayloadEntityEnrichment`) |
| **Engine ID** | `payload-entity-enrichment` |
| **Engine Kind** | `context-enrichment` (`ValidationEngineKinds.ContextEnrichment`) |
| **Pipeline Position** | Step 4 of 9 (`SubmissionDraftPipeline`, `SubmissionStatusPipeline`, `SubmissionFinalisePipeline`, `SchemaVerifyPipeline`) |
| **Default Binding** | `Required: false`, `DefaultEnabled: false` (**opt-in**), `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `PayloadEntityEnrichmentWorkflowStep` (`WorkflowStepBase`), `PayloadEntitiesContextItem` |
| **Source Files** | `src/EstateDataCollection.Application/Workflow/Steps/PayloadEntityEnrichmentWorkflowStep.cs`<br/>`src/EstateDataCollection.Application/Workflow/ContextItems/PayloadEntitiesContextItem.cs` |

---

## What It Is For

Extracts payload-wide estate entity identifier lists (`valid_site_ids`, `valid_block_ids`, and `valid_evidence_ids`) from the **current submission payload** so downstream quality rules can validate intra-payload referential integrity (for example, verifying that an element's `siteId` or `blockId` exists in the payload's own `sites[]` / `sites[].blocks[]` tree, or that a reference points to an entry in `evidence[]`).

This opt-in workflow step replaces the legacy always-on `EstateAmbientReferenceEnricher` ([ADR 0028](../decisions/0028-standardised-workflow-step-base-runner-factory-and-context-items.md)), ensuring contracts that do not use estate-entity lookup collections pay zero JSON DOM scanning overhead.

---

## Activation & Opt-In Behaviour

`PayloadEntityEnrichmentWorkflowStep` inherits `DefaultEnabled = false` from `WorkflowStepBase`. It only runs when enabled by one of the higher-precedence activation layers (`WorkflowStepActivationResolver`):

1. **Instance default:** `Validation:WorkflowStepDefaults:payload-entity-enrichment = true`
2. **Contract group default:** `ContractGroups:Groups:<group>:StepDefaults:payload-entity-enrichment = true`
3. **Per-schema override (recommended):**
   - **ODCS YAML `customProperties`:**
     ```yaml
     customProperties:
       - property: workflow.steps
         value:
           payload-entity-enrichment:
             enabled: true
     ```
   - **Admin API `validationPolicy`:**
     ```json
     {
       "validationPolicy": {
         "steps": {
           "payload-entity-enrichment": { "enabled": true }
         }
       }
     }
     ```

When disabled, `WorkflowStepBase.CanRun(...)` returns `StepRunDecision.Disabled(...)` and the step is bypassed without parsing or walking the payload.

> **Static Analyser Guard:** When `ContractAnalyserProfile.DisabledStepAmbientReferences` is `Warning` or `Error`, `ContractConsistencyAnalyser` warns contract authors if a quality rule references `valid_site_ids`, `valid_block_ids`, or `valid_evidence_ids` while `payload-entity-enrichment` is effectively disabled.

---

## Pipelines & Current Triggers

- **Runtime Payload Pipeline (`WorkflowRunner` → `SubmissionDraft` & `SubmissionFinalise`):** Runs on draft saves (`PUT /api/submissions/{id}`), status/readiness checks (`GET /api/submissions/{id}` & `/check`), finalisation (`POST /api/submissions/{id}/finalise`), and Admin Submission Inspector (`GET /manage/submissions/{id}`) when enabled.
- **Contract Verification Pipeline (`SchemaVerificationService` → `SchemaVerify`):** Runs identically during fixture verification (`POST /api/contracts/verify`, workbench verify, schema submit, draft drop, and `POST /api/contracts/tests/run`) when enabled.

---

## How It Works

1. **Payload Resolution:** Reads the raw JSON payload from the typed `PayloadContextItem` (falling back to `WorkflowContext.RawPayloadJson`) and parses the root `JsonNode`.
2. **Entity Extraction (`ExtractEntities`):** Walks top-level estate arrays and collects deduplicated, insertion-ordered string values:
   - `sites[]` → harvests `id` and `name` into `ValidSiteIds`.
   - `sites[].blocks[]` → harvests `id` and `name` into `ValidBlockIds`.
   - `evidence[]` → harvests `id` into `ValidEvidenceIds`.
3. **Typed Context Item Storage:** Publishes a `PayloadEntitiesContextItem(ValidSiteIds, ValidBlockIds, ValidEvidenceIds)` onto `WorkflowContext` (`context.SetItem(...)`) for downstream C# steps.
4. **Ambient Rule Context Injection:** Writes JSON arrays to `context.AmbientContext` under:
   - `valid_site_ids`
   - `valid_block_ids`
   - `valid_evidence_ids`

Example JsonLogic / CEL usage:
```cel
this.siteId in valid_site_ids
```

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.PayloadEntityEnrichment` (`"payload-entity-enrichment"`)
- **Runtime Address:** `<pipeline>.payload-entity-enrichment` (e.g. `Default.payload-entity-enrichment`)
- **Timing:** Managed centrally by `WorkflowRunner` (`context.StepDurations["payload-entity-enrichment"]`)
- **Trace Outcomes:**
  - `Succeeded` (`ItemsEvaluated`: total distinct site + block + evidence IDs extracted; summary reports counts for each)
  - Disabled (bypassed by `WorkflowStepBase.CanRun` with no wasted work)
