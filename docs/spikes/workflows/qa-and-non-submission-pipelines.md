# Spike: QA & Non-Submission Contract Groups and Trigger-Driven Pipelines

> **Context:** During the initial workflow standardisation work (ADRs 0028–0030), two illustrative contract groups (`qa-ingest` and `qa-results`) were prototyped directly in Domain and Application defaults to validate non-submission schemas, internal SemVer update governance, and multi-pipeline routing. Rather than hardcoding example groups into production code, this spike preserves the design findings, policy presets, and sample ODCS contracts for future QA and non-submission workloads.

---

## 1. Key Findings from Prototyping `qa-ingest` and `qa-results`

### 1.1 Internal Contracts Do Not Share Public Submission Assumptions
Public surveyor submission schemas assume an establishment identifier (`URN` / `LAEstab` / `UKPRN`), cross-submission sibling lookup, and strict manual sign-off before activation. Internal/non-submission contracts (such as QA ingestion batches or QA check results) differ in three important ways:

1. **No Establishment Identifier Required:**
   - Static contract analysis must not fail when no URN/identifier pointer is present. Setting `ContractAnalyserProfile.IdentifierAlignment = AnalyserCheckSeverity.Off` (available via `ContractAnalyserProfile.CreateInternalContractDefault()`) keeps all rule/schema AST checks active without false-positive identifier failures.
   - Default group step switches can opt out of identifier and submission-centric enrichment steps:
     ```json
     "StepDefaults": {
       "identifier-extraction": false,
       "cross-submission-enrichment": false,
       "cde-view-enrichment": false
     }
     ```
2. **Tiered SemVer Governance & In-Flight Pinning Policies:**
   Two distinct internal update postures proved useful depending on contract blast radius:

   | Policy Setting | Governed Internal Ingest (`qa-ingest` pattern) | Rapid Internal Output (`qa-results` pattern) | Public Submissions (`submission` default) |
   | :--- | :--- | :--- | :--- |
   | `InitialVersion` | `StageAsValidated` | `AutoActivate` | `StageAsValidated` |
   | `Patch` | `AutoActivate` | `AutoActivate` | `StageAsValidated` |
   | `Minor` | `StageAsValidated` | `AutoActivate` | `StageAsValidated` |
   | `Major` | `StageAsValidated` | `StageAsValidated` | `StageAsValidated` |
   | `SameOrLower` | `Reject` | `AutoActivate` (`AutoIncrementPatchWhenSameOrLower = true`) | `Reject` |
   | `MissingEffectiveDate` | `WarnAndPrompt` | `DefaultToImmediateUtcNow` | `WarnAndPrompt` |
   | `ExistingActiveVersion` | `WarnAndPrompt` | `AutoRetirePrevious` | `WarnAndPrompt` |
   | `InFlightPinning` | `FloatPatch` (`<Major>.<Minor>.*`) | `FloatLatestActive` (`*`) | `ExactVersion` |

3. **Pipeline Ownership Must Belong to Triggers, Not Schemas:**
   - Initially, `ContractGroupProfile.DefaultPipelineKey` and `SchemaValidationPolicy.WorkflowPipelineKey` allowed schema metadata to select which pipeline an endpoint ran, and `WorkflowRunner` cross-producted `Default`, `qa-ingest`, and `qa-results` across all four `WorkflowOperationKind` values.
   - This inverted control: an HTTP endpoint or event trigger should explicitly define **which pipeline(s)** it runs (`Direct`) or dispatches (`Queued`), while contract groups and schemas should strictly govern **step toggles/settings (`workflow.steps`), static analyser profiles, and SemVer lifecycle policies**.

---

## 2. How Future QA / Non-Submission Groups Are Configured

Because `ContractGroupOptions` is configuration-driven (`ContractGroups:Groups:<groupName>`), adding a new group requires **zero hardcoded Domain constants**. Example configuration for an internal group:

```json
{
  "ContractGroups": {
    "DefaultGroup": "submission",
    "Groups": {
      "qa-ingest": {
        "StepDefaults": {
          "identifier-extraction": false,
          "cross-submission-enrichment": false,
          "cde-view-enrichment": false
        },
        "AnalyserProfile": {
          "IdentifierAlignment": "Off"
        },
        "UpdatePolicy": {
          "AutoIncrementInternalVersion": true,
          "AutoIncrementPatchWhenSameOrLower": false,
          "InitialVersion": "StageAsValidated",
          "Patch": "AutoActivate",
          "Minor": "StageAsValidated",
          "Major": "StageAsValidated",
          "SameOrLower": "Reject",
          "MissingEffectiveDate": "WarnAndPrompt",
          "ExistingActiveVersion": "WarnAndPrompt",
          "InFlightPinning": "FloatPatch"
        }
      },
      "qa-results": {
        "StepDefaults": {
          "identifier-extraction": false,
          "cross-submission-enrichment": false,
          "cde-view-enrichment": false
        },
        "AnalyserProfile": {
          "IdentifierAlignment": "Off"
        },
        "UpdatePolicy": {
          "AutoIncrementInternalVersion": true,
          "AutoIncrementPatchWhenSameOrLower": true,
          "InitialVersion": "AutoActivate",
          "Patch": "AutoActivate",
          "Minor": "AutoActivate",
          "Major": "StageAsValidated",
          "SameOrLower": "AutoActivate",
          "MissingEffectiveDate": "DefaultToImmediateUtcNow",
          "ExistingActiveVersion": "AutoRetirePrevious",
          "InFlightPinning": "FloatLatestActive"
        }
      }
    }
  }
}
```

Draft contracts dropped under `draft-schemas/qa-ingest/{schemaName}.odcs.yaml` or `draft-schemas/qa-results/{schemaName}.odcs.yaml` are automatically associated with the matching group by `DraftSchemaBlobPathParser`.

---

## 3. How Future QA Pipelines Plug Into the Trigger-Driven Engine

When real QA or non-submission runtime endpoints/events are introduced, they plug in via:

1. **Dedicated `IBuiltInPipeline` (or future `.yml` workflow) + Typed `IEvent`:**
   - Declare a self-contained pipeline file (e.g., `QaIngestPipeline.cs : IBuiltInPipeline`) specifying its `Name`, `Mode` (`WorkflowExecutionMode.Direct` for synchronous HTTP validation or `WorkflowExecutionMode.Queued` for asynchronous event fan-out), event `Triggers` (`WorkflowTriggerBinding.ForEvent<QaIngestValidatingEvent>()`), and exact inline `Steps`.
2. **Event Dispatch via `IPipelineDispatcher`:**
   - The UseCase or Azure Function handler emits the typed `IEvent` into `IPipelineDispatcher.RunDirectForEventAsync(...)` or `IPipelineDispatcher.DispatchEventAsync(...)` — keeping callers decoupled from pipeline names and underlying trigger mechanics.
3. **Run-Specific Context via `ExecutionScope`:**
   - Pass domain-appropriate context keys (e.g., `batch.id`, `source.system`, `qa.run_id`, `schema.name`, `schema.group`) into `ExecutionScope` so OpenTelemetry spans, `edc.execution.*` metrics, and structured logs carry meaningful correlation tags without requiring a `SubmissionSession` or `SubmissionId`.

---

## 4. Reference ODCS v3.2.0 Contract Examples

### 4.1 `qa-ingest-demo.odcs.yaml` (CEL Quality Rule, No URN)

```yaml
apiVersion: v3.2.0
kind: DataContract
id: qa-ingest-demo
name: qa-ingest-demo
version: "1.0.0"
status: draft
domain: qa-platform
tenant: DfE
schema:
  - name: qa_ingest_batch
    logicalType: object
    properties:
      - name: batch_id
        physicalType: string
        logicalType: string
        required: true
      - name: source_system
        physicalType: string
        logicalType: string
        required: true
      - name: record_count
        physicalType: integer
        logicalType: integer
        required: true
    quality:
      - id: QA-INGEST-001
        type: custom
        engine: cel
        severity: ERROR
        path: "/"
        description: record_count must be zero or greater.
        message: record_count cannot be negative.
        implementation: "this.record_count >= 0"
```

Sample fixtures:
- Valid: `{"batch_id": "BATCH-2026-001", "source_system": "cde-qa", "record_count": 42}`
- Invalid: `{"payload": {"batch_id": "BATCH-2026-002", "source_system": "cde-qa", "record_count": -5}, "expectedErrors": [{"ruleId": "QA-INGEST-001"}]}`

### 4.2 `qa-results-demo.odcs.yaml` (Enum + CEL Range Rule, Rapid Auto-Activation)

```yaml
apiVersion: v3.2.0
kind: DataContract
id: qa-results-demo
name: qa-results-demo
version: "1.0.0"
status: active
domain: qa-platform
tenant: DfE
schema:
  - name: qa_result
    logicalType: object
    properties:
      - name: check_code
        physicalType: string
        logicalType: string
        required: true
      - name: score
        physicalType: integer
        logicalType: integer
        required: true
      - name: status
        physicalType: string
        logicalType: string
        required: true
        enum:
          - value: Pass
          - value: Warn
          - value: Fail
    quality:
      - id: QA-RES-001
        type: custom
        engine: cel
        severity: ERROR
        path: "/"
        description: QA score must be between 0 and 100 inclusive.
        message: score must be between 0 and 100.
        implementation: "this.score >= 0 && this.score <= 100"
```

Sample valid fixture:
- `{"check_code": "CHK-001", "score": 96, "status": "Pass"}`
