---
status: "proposed"
sub-status: "in-progress"
date: 2026-12-15
decision-makers: ["Chris Kelly"]
---

# 32. Workflow Step Governance Tiers, Monotonic Policy Ceilings, and Dual-Gate Static/Runtime Enforcement

## Context and Problem Statement

[ADR 0028](0028-standardised-workflow-step-base-runner-factory-and-context-items.md) and [ADR 0029](0029-contract-groups-semver-update-policies-and-analyser-profiles.md) introduced layered workflow step activation (`code default -> instance config -> contract group -> schema policy`) where `SchemaValidationPolicy.Steps` holds the highest precedence. As EDC introduces security-critical file management steps (`file-stream-integrity`, `file-content-validation`, `file-landing-cleanup`, `file-malicious-quarantine`) alongside existing structural validation steps (`json-schema`, `identifier-extraction`, `quality-rules`), unrestricted schema-level overrides expose two bypass vectors:

1. **Disabling Security or Structural Steps:** A schema/ODCS author could configure `workflow.steps` with `enabled: false` on `json-schema`, `quality-rules`, or security triage steps.
2. **Operation-Narrowing Bypass:** A schema author could leave `enabled: true` on a protected step while setting `operations: ["SchemaVerify"]`, silently skipping structural or security checks during `SubmissionFinalise` or `FileTriageClean`.
3. **Silent Typo Acceptance:** Unknown step keys in `SchemaValidationPolicy.Steps` were not statically rejected during schema verification.

How should EDC restrict which configuration layers may disable or narrow workflow steps while preserving flexibility for opt-in enrichers and internal contract groups?

## Decision Drivers

* **Platform Security Invariants Cannot Be Weakened:** Individual ODCS contracts or JSON Schema submissions must never disable security invariants or platform-owned validation controls ([ADR 0029](0029-contract-groups-semver-update-policies-and-analyser-profiles.md)).
* **Close Both `Enabled` and `Operations` Bypass Vectors:** Governance must protect both boolean enablement and `WorkflowStepPolicy.Operations` narrowing.
* **Defence in Depth (Static + Runtime):** Violations must be rejected at schema verification time (non-downgradable `Error`) **and** clamped fail-closed at runtime in case legacy or out-of-band `.meta.json` blobs exist in storage.
* **Preserve Internal Contract Group Flexibility:** Internal groups (e.g. `qa-ingest` disabling `identifier-extraction` via `ContractGroupProfile.StepDefaults`) must continue working cleanly without weakening public `submission` governance.
* **Operational Transparency:** Governance restrictions should be directly visible in `GET /api/workflows` and the Admin Portal `/manage/workflows` view.

## Considered Options

* **Option 1: Four-Tier Code-Declared `WorkflowStepGovernanceTier` + Dual-Gate Static (`ContractConsistencyAnalyser`) & Runtime (`WorkflowStepActivationResolver` / `WorkflowStepBase`) Enforcement**
* **Option 2: Hardcoded Blocklist of Step Names in `SchemaVerificationService` Only**
* **Option 3: Remove `SchemaValidationPolicy.Steps` Overrides Entirely**

## Decision Outcome

Chosen option: **"Option 1: Four-Tier Code-Declared `WorkflowStepGovernanceTier` + Dual-Gate Static (`ContractConsistencyAnalyser`) & Runtime (`WorkflowStepActivationResolver` / `WorkflowStepBase`) Enforcement"**, because declaring governance directly on each `WorkflowStepBase` scales automatically to every new step (file validation, metadata inspection, future QA/CDE steps) and guarantees verify-time and run-time parity.

### Key Architectural Decisions

1. **Four-Tier `WorkflowStepGovernanceTier` on `IWorkflowStep` / `WorkflowStepBase`:**
   - **`SecurityInvariant`:** Immutable platform/security invariant (`file-stream-integrity`, `file-landing-cleanup`). Cannot be disabled or narrowed at **any** configuration layer or pipeline binding (`Enabled = true`, `Required = true`).
   - **`PlatformGoverned`:** Platform-owned security or operational step (`file-content-validation`, `file-malicious-quarantine`, `org-security-flag-recording`). Configurable by instance and Contract Group policy only; schemas can never disable it or narrow its `Operations`.
   - **`GroupGoverned`:** Structural/contract baseline steps (`json-schema`, `identifier-extraction`, `quality-rules`). Configurable by instance and Contract Group (`ContractGroupProfile.StepDefaults`); schemas may only opt out or narrow `Operations` when the group explicitly sets `ContractGroupProfile.AllowSchemaOptOut = true` (default `false` for `submission`).
   - **`SchemaConfigurable`:** Opt-in enrichment and optional processing steps (`payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`, `submission-files-enrichment`, `file-metadata-inspection`, future `file-lossless-optimisation`). Full layered precedence applies.

2. **Monotonic Policy Ceilings ("Schemas Can Only Tighten, Never Weaken"):**
   - Schemas may only tighten limits (allowed file extensions, size/count caps, finalisation policies) and may never weaken platform security controls.
   - Privacy-sensitive capabilities (such as EXIF GPS extraction) require dual opt-in (`PlatformAllowed == true && SchemaOptIn == true`, both `false` by default).

3. **Dual-Gate Static + Runtime Enforcement:**
   - **Static Gate (`ContractConsistencyAnalyser` + `SchemaVerificationService`):**
     - Runs workflow step governance analysis whenever `validationPolicy.Steps` is non-empty — **even when a schema has zero quality rules**.
     - Emits non-downgradable `RuleSeverity.Error` findings (`check = "governance_policy_violation"`, immune to `ContractAnalyserProfile` overrides) for: unknown step IDs, disabling protected steps, and narrowing `Operations` on protected steps.
   - **Runtime Fail-Closed Gate (`WorkflowStepActivationResolver`, `WorkflowRunner`, `WorkflowStepExecutionContext`):**
     - `WorkflowStepActivationResolver.ResolveStepActivation(...)` clamps unauthorised disables fail-closed and flags `GovernanceOverrideBlocked = true` (tagged onto `ExecutionScope`).
     - `WorkflowStepActivationResolver.CanSchemaRestrictOperations(...)` sets `WorkflowStepExecutionContext.AllowSchemaOperationNarrowing`, causing `IsOperationAllowed` to ignore unauthorised schema `Operations` lists fail-closed.
   - **Structural Pipeline Integrity (`WorkflowDefinitionIntegrityValidator`):**
     - Verifies that `SecurityInvariant` bindings are `Enabled = true && Required = true`, bound steps support the pipeline's `OperationKind`, and `Direct` trigger events are unambiguous.

4. **Admin Portal & Catalog Introspection:**
   - Surface `Node<WorkflowStepGovernanceTier>` on `WorkflowStepCatalogItem` and `WorkflowPipelineStepInfo` in `GET /api/workflows` and render GOV.UK Governance Tier tags on `/manage/workflows`.

### Consequences

* Good, because neither malicious nor misconfigured ODCS contracts can disable structural validation (`json-schema`, `quality-rules`) or file security steps, either via `enabled: false` or via `operations` narrowing.
* Good, because typos in `workflow.steps` keys fail fast during schema verification instead of being silently ignored.
* Good, because internal contract groups retain full control via `ContractGroupProfile.StepDefaults` and optional `AllowSchemaOptOut`.
* Neutral, because any schema previously relying on disabling `json-schema` or `quality-rules` inside a `submission` contract would now be rejected unless its contract group explicitly grants `AllowSchemaOptOut = true`.

### Confirmation

Compliance is verified via:
- Unit tests across all four `WorkflowStepGovernanceTier` levels covering `WorkflowStepActivationResolver.ResolveStepActivation`, `CanSchemaRestrictOperations`, `WorkflowStepBase.CanRun` (`Operations` narrowing), and `WorkflowRunner` runtime clamping.
- Unit tests verifying `ContractConsistencyAnalyser` rejects unknown step keys, protected-step disables, and protected-step `Operations` narrowing with non-downgradable `Error`s (both with and without quality rules, and regardless of `ContractAnalyserProfile`).
- Unit tests verifying `WorkflowDefinitionIntegrityValidator` catches disabled/optional `SecurityInvariant` bindings and mismatched `OperationKind` step bindings.

## More Information

* Extends: [ADR 0026](0026-composable-validation-workflow-and-contract-consistency.md), [ADR 0028](0028-standardised-workflow-step-base-runner-factory-and-context-items.md), [ADR 0029](0029-contract-groups-semver-update-policies-and-analyser-profiles.md)
* Paired with: [ADR 0031](0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md)
