---
status: "accepted"
sub-status: "implemented"
date: 2026-12-10
decision-makers: ["Chris Kelly"]
---

# 26. Composable Validation Workflow Pipeline, Ambient Enrichment, Static Contract Analysis, and Schema Sign-Off Governance

## Context and Problem Statement

ADR 0002 established dynamic JSON Schema validation plus JsonLogic and CEL quality rules. As real-world DfE estate collection contracts matured (e.g. multi-contract Condition Data Collection suites spanning school sites, survey elements, and evidence/answers), single-payload structural and rule checks were no longer sufficient:
1. Rules needed to cross-reference **sibling submissions** for the same establishment identifier (e.g. verifying an element references a valid block declared in the school-site submission) and **versioned reference datasets** (e.g. NRM3 codes, DfE lookup tables).
2. Complex quality rule suites required deterministic execution ordering (`Stage`, `Order`, `DependsOn`, `StopOnFailure`), high-performance uniqueness checks (`unique` engine), and per-schema severity/policy overrides (`SchemaValidationPolicy`).
3. Subtle authoring bugs — such as a CEL/JsonLogic rule referencing a mistyped JSON property path, comparing against a value absent from a schema `enum`, creating a circular rule dependency, or writing an inverted numeric threshold — could slip past individual syntax checks if the schema AST and rules were never statically cross-checked together.
4. Operators needed a safe governance mechanism to review static warnings (`Unvalidated` → human sign-off → `Validated`) and delete broken draft/invalid versions without destroying `.error.json` diagnostic history (`Deleted` tombstone).

How should payload validation, ambient context enrichment, static contract analysis, and schema governance transitions be structured?

## Decision Drivers

* **Ordered, Extensible Pipeline Execution:** Validation stages must run in a deterministic, inspectable sequence with explicit dependencies, skip semantics, and per-step trace records (`SchemaEngineTraceRecord`) rather than tangled conditional code inside `PayloadValidationService`.
* **Cross-Submission & Reference Data Integrity:** Quality rules must be able to read sibling submissions (`ambient.cross_submission.*`) and versioned reference data (`ambient.reference.*`) while controlling whether unfinalised sibling drafts block finalisation (`CrossSubmissionDraftPolicy`).
* **Shift-Left Contract Quality:** Catch schema-vs-rule mismatches, DAG cycles, path typos, and threshold inversions statically at verify/ingest time before contracts reach live submissions.
* **Human-in-the-Loop Governance & Auditability:** Warnings from static analysis should gate contracts into `Unvalidated` for explicit named sign-off rather than silently passing or permanently blocking legitimate edge cases; deleting invalid/unused versions must preserve tombstone metadata and error reports.

## Considered Options

* **Option 1: Composable `WorkflowRunner` (`IWorkflowStep`) + Ambient Enrichment Steps + DAG Runbook Quality Coordinator + Static `ContractConsistencyAnalyser` + `Unvalidated`/Tombstone Governance**
* **Option 2: Monolithic `PayloadValidationService` with Hardcoded Enrichment Calls and Warning-Only Logging**
* **Option 3: External Rule/Workflow Orchestration Service (e.g. Durable Functions / External Rules Engine)**

## Decision Outcome

Chosen option: **"Option 1: Composable `WorkflowRunner` (`IWorkflowStep`) + Ambient Enrichment Steps + DAG Runbook Quality Coordinator + Static `ContractConsistencyAnalyser` + `Unvalidated`/Tombstone Governance"**:

1. **Composable Runtime Pipeline (`WorkflowRunner` & `IWorkflowStep`):**
   - [`WorkflowRunner`](../../src/EstateDataCollection.Application/Validators/Workflow/WorkflowRunner.cs) resolves a `WorkflowDefinition` keyed by `(WorkflowOperationKind, PipelineKey)` (defaulting to `"Default"`, overridable per schema via `SchemaValidationPolicy.WorkflowPipelineKey` and extensible via DI).
   - Default ordered steps (`WorkflowDefinition.DefaultSubmissionSteps`):
     1. `json-schema` (`JsonSchemaWorkflowStep`) — structural/type/format validation.
     2. `identifier-extraction` (`IdentifierExtractionWorkflowStep`) — schema-verified identifier extraction (ADR 0019).
     3. `cross-submission-enrichment` (`CrossSubmissionEnrichmentWorkflowStep`) — queries `IIdentifierIndexRepository` to load sibling `Draft`/`Finalised` submissions into `ambient.cross_submission.*` and enforces [`CrossSubmissionDraftPolicy`](../../src/EstateDataCollection.Domain/Schema/SchemaValidationPolicy.cs) (`WarnOnDraftReferences`, `AllowDraftReferences`, `RequireFinalisedReferences`).
     4. `reference-data-enrichment` (`ReferenceDataEnrichmentWorkflowStep`) — loads cached versioned datasets from `IReferenceDataProvider` (or dry-run `ambientFixtures`) into `ambient.reference.*`.
     5. `quality-rules` (`QualityRulesWorkflowStep`) — executes the `QualityRuleCoordinator` runbook (`Stage`, `Order`, `DependsOn`, `StopOnFailure`) across registered `IQualityRuleEngine` implementations (`jsonlogic`, `cel`, and built-in $O(N)$ `unique` composite uniqueness engine) with `SchemaValidationPolicy.FailOnMinimumSeverity` and `NumericToleranceOverride`.
   - Every step emits structured execution traces (`SubmissionProcessOutcome`: `Succeeded`, `Failed`, `Skipped`) surfaced in the Admin Workbench, schema verification reports, and engine diagnostics (`GET /api/schemas/engines`).
2. **Static Schema-vs-Rule Cross-Checking (`ContractConsistencyAnalyser`):**
   - [`ContractConsistencyAnalyser`](../../src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyser.cs) runs during pre-flight verification (`SchemaVerificationService`) to parse the JSON Schema AST and statically inspect attached rules for runbook DAG cycles/missing dependencies, invalid property paths/casing typos, enum value mismatches, required-vs-optional conflicts, and threshold inversions.
3. **Human Sign-Off & Tombstone Lifecycle States (`SchemaLifecycleState`):**
   - [`SchemaLifecycleState`](../../src/EstateDataCollection.Domain/Schema/SchemaLifecycleState.cs) includes `Invalid` (hard syntax/fixture/consistency errors with persisted `.error.json`), `Unvalidated` (passed hard checks but raised static consistency warnings), and `Deleted` (tombstone).
   - `SignOffSchemaUseCase` transitions an `Unvalidated` schema to `Validated` while recording `SignedOffBy` (from `IUserContext`) and `SignedOffAtUtc`.
   - `DeleteSchemaVersionUseCase` transitions removable schema versions to `Deleted` as an immutable tombstone while preserving `.error.json` reports for auditability.

### Consequences

* Good, because new validation or enrichment steps can be added cleanly as `IWorkflowStep` implementations discovered via Scrutor assembly scanning (ADR 0011) without rewriting orchestration logic.
* Good, because cross-submission and reference-data checks remain fully deterministic and testable in offline dry-runs via `ambientFixtures`.
* Good, because `ContractConsistencyAnalyser` catches entire classes of silent rule bugs before a schema can be scheduled or activated.
* Good, because `Unvalidated` sign-off and `Deleted` tombstones preserve clear DfE governance accountability.
* Bad, because contract authors and operators have a richer pipeline model to understand (mitigated by [`docs/VALIDATION-WORKFLOW.md`](../VALIDATION-WORKFLOW.md) and live Admin UI engine diagnostics).

### Confirmation

Compliance is confirmed via:
- Comprehensive unit and integration tests covering workflow step isolation (`ValidationEngineIsolationTests`), cross-submission enrichment (`CrossSubmissionEnrichmentTests`, `CrossSubmissionAndReferenceDataIntegrationTests`), reference data enrichment (`ReferenceDataEnrichmentTests`), runbook severity/execution (`RunbookSeverityAndExecutionTests`), static consistency analysis (`ContractConsistencyPathAndEnumTests`), and governance transitions (`SignOffAndDeleteSchemaUseCaseTests`, `UnvalidatedSignOffLifecycleTests`, `InvalidSchemaAndTombstoneLifecycleTests`).
- Live engine catalogue exposure via `GET /api/schemas/engines` and Admin UI diagnostics.

## More Information

Artifacts:
* [`docs/VALIDATION-WORKFLOW.md`](../VALIDATION-WORKFLOW.md)
* [`src/EstateDataCollection.Application/Validators/Workflow/WorkflowRunner.cs`](../../src/EstateDataCollection.Application/Validators/Workflow/WorkflowRunner.cs)
* [`src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyser.cs`](../../src/EstateDataCollection.Application/Validators/ContractConsistencyAnalyser.cs)
* [`src/EstateDataCollection.Domain/Schema/SchemaValidationPolicy.cs`](../../src/EstateDataCollection.Domain/Schema/SchemaValidationPolicy.cs)
* [`src/EstateDataCollection.Domain/Schema/SchemaLifecycleState.cs`](../../src/EstateDataCollection.Domain/Schema/SchemaLifecycleState.cs)

Related ADRs:
* [ADR 0002: Dynamic JSON Schema and Dual YAML/JSON Contract Validation](0002-dynamic-json-schema-contract-validation.md)
* [ADR 0011: Architectural Marker Interfaces and Assembly-Anchored Scrutor Scanning](0011-architectural-marker-interfaces-and-assembly-scanning.md)
* [ADR 0019: Configurable Schema-Verified Identifier Extraction and Blob Partitioning](0019-configurable-schema-verified-identifier-partitioning.md)
* [ADR 0020: Stored Schema Regression Test Suites and Soft Warnings](0020-schema-regression-test-suites-and-soft-warnings.md)
