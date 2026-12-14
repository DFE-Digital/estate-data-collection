---
status: "accepted"
sub-status: "implemented"
date: 2026-12-10
decision-makers: ["Chris Kelly"]
---

# 29. Contract Group Namespacing, SemVer Schema Update Policies, and Profile-Driven Contract Analysis

## Context and Problem Statement

Today the schema registry (`draft-schemas/` and `schemas/`), `ContractConsistencyAnalyser`, and `ScheduleSchemaUseCase` treat every contract as a public surveyor submission schema with a single governance lifecycle and a single set of static consistency rules. Furthermore, `ScheduleSchemaUseCase` activates a `Validated` schema immediately with `EffectiveFromUtc ?? DateTimeOffset.UtcNow` without checking whether another version is already `Active` or warning the operator when no effective date was set.

As Estate Data Collection introduces additional data contracts for new endpoints and internal workflows (for example `submission`, `qa-ingest`, `qa-results`, and CDE-aligned schemas) and adopts Semantic Versioning (`SemVer`) inside ODCS YAML and JSON Schema contracts, different contract groups require different pipeline mappings, permission policies, analyser profiles, and promotion/activation behaviours depending on whether an update is a `Patch`, `Minor`, or `Major` change.

How should schema contracts be grouped, versioned with SemVer, statically analysed per group, and governed during ingestion and `Validated → Active` transitions?

## Decision Drivers

* **Preserve Existing YAML/JSON Contract Mechanics:** Existing ODCS YAML and JSON Schema parsing, validation, and storage logic must remain intact; grouping should map schemas to pipelines and policies without duplicating parser logic.
* **Group-Driven Pipelines, Permissions & Analyser Profiles:** Dropping a contract under `draft-schemas/{group}/[optional-version/]{schemaName}.{ext}` should cleanly determine its target workflow pipeline, permission policy, default workflow steps, and `ContractConsistencyAnalyser` check profile.
* **SemVer-Aware Promotion Policies:** Contracts embedding SemVer (`Major.Minor.Patch`) should support distinct policies per bump level (`Initial`, `Patch`, `Minor`, `Major`, `SameOrLower`) while continuing to auto-increment internal monotonic integer versions (`v1`, `v2`, `v3`) for immutable audit storage.
* **Safe `Validated → Active` Governance:** Activating a `Validated` schema when an existing version is already `Active` or when no effective date is set must be policy-driven—warning and asking the operator what action to take (`RetirePreviousImmediately`, `DeprecatePrevious`, `RunInParallel`, or `ScheduleInstead`) rather than silently activating or creating unintended overlaps.

## Considered Options

* **Option 1: `ContractGroupProfile` Namespacing (`draft-schemas/{group}/...`) + Embedded SemVer `SchemaUpdatePolicy` + `Validated → Active` Warning/Prompt Evaluator + Profile-Driven `ContractConsistencyAnalyser`**
* **Option 2: Separate Blob Containers and Separate Admin Services per Contract Type**
* **Option 3: Single Global Lifecycle Policy with Ad-Hoc Flags per Endpoint**

## Decision Outcome

Chosen option: **"Option 1: `ContractGroupProfile` Namespacing + Embedded SemVer `SchemaUpdatePolicy` + `Validated → Active` Warning/Prompt Evaluator + Profile-Driven `ContractConsistencyAnalyser`"**:

1. **Contract Group Namespacing (`Group`):**
   - `DraftSchemaBlobPathParser` is extended to recognise `draft-schemas/{group}/[optional-version/]{schemaName}.{ext}` (defaulting to `submission` when no group segment is present). The path `{version}` segment becomes optional when a contract embeds its version internally.
   - `SchemaMetadata` records `Group` (defaulting to `"submission"`) and optional `SemanticVersion` alongside the existing monotonic `int Version`.
   - **Group-Ownership Enforcement per `SchemaName`:** Each `SchemaName` is owned by the contract `Group` under which its initial version is registered. Subsequent submissions or draft drops targeting an existing `SchemaName` under a conflicting `Group` are rejected to preserve unambiguous policy, pipeline, and SemVer governance per schema family.
   - All existing ODCS YAML and JSON Schema parsing/storage logic remains unchanged; `Group` maps each schema to its configured `ContractGroupProfile` (registered via `IOption<ContractGroupOptions>` per ADR 0007).
2. **Contract Group Profile (`ContractGroupProfile`):**
   - `submission` is the built-in default group; additional custom groups are declared via `ContractGroups:Groups:<name>` configuration (see [QA & Non-Submission Pipelines Spike](../spikes/workflows/qa-and-non-submission-pipelines.md) for illustrative internal group profiles).
   - Each group configures:
     - `PermissionPolicy` *(reserved metadata on `ContractGroupProfile`; per-group RBAC enforcement is deferred to a follow-up phase while existing host-level Admin Operator/Automation role policies remain in effect)*
     - `StepDefaults` (layering group-level default on/off step switches between instance defaults and per-schema overrides)
     - `AnalyserProfile` (selecting `Error` / `Warning` / `Off` severity for composable `ContractConsistencyAnalyser` checks such as identifier alignment and rule-vs-disabled-step references)
     - `UpdatePolicy` (`SchemaUpdatePolicy`)
   - Pipeline selection belongs exclusively to endpoints/triggers (`IPipelineDispatcher` per ADR 0028), not `ContractGroupProfile` or `SchemaValidationPolicy`.
3. **Platform-Owned SemVer `SchemaUpdatePolicy` & `ISchemaUpdatePolicyEvaluator`:**
   - `SchemaUpdatePolicy` is strictly owned by `ContractGroupProfile` configuration—individual ODCS/JSON schema files are **not** permitted to specify or override update/promotion policies.
   - **Ingestion policy (by `SemVerBumpKind`: `Initial`, `Patch`, `Minor`, `Major`, `SameOrLower`):**
     - Classifies incoming embedded SemVer (extracted from ODCS YAML `version` or JSON Schema `version`/`x-version`) against the active/latest version for `(Group, SchemaName)`.
     - Always auto-increments internal `int Version` on accepted publish (`AutoIncrementInternalVersion = true`) to preserve immutable version history; optionally auto-increments patch on `SameOrLower` for rapid non-governed groups (`AutoIncrementPatchWhenSameOrLower`).
     - Determines `SchemaIngestionAction`: `StageAsValidated`, `AutoActivate`, or `Reject` per bump kind.
   - **Activation policy (`Validated → Active` in `ScheduleSchemaUseCase`):**
     - `MissingEffectiveDatePolicy`: `WarnAndPrompt`, `DefaultToImmediateUtcNow`, or `RequireExplicitDate`.
     - `ActiveVersionConflictPolicy`: `WarnAndPrompt`, `AutoRetirePrevious`, `AutoDeprecatePrevious`, `AllowParallel`, or `Block`.
     - When `WarnAndPrompt` triggers (e.g. activating a `Validated` schema with no `EffectiveFromUtc` set, or while another version is currently `Active`), `ISchemaUpdatePolicyEvaluator` returns a structured `RequiresConfirmation` determination listing warnings, active versions, and allowed `ActiveVersionConflictResolution` choices (`RetirePreviousImmediately`, `DeprecatePrevious`, `RunInParallel`, `ScheduleInstead`).
     - Admin API surfaces this as `409 Conflict` with typed `Node<TEnum>` fields (ADR 0024); Admin UI renders an explicit warning/confirmation prompt asking the operator how to proceed.
   - **Configurable In-Flight Submission Pinning (`InFlightPinningStrategy`, extending ADR 0004):**
     - Each `ContractGroupProfile` configures how in-flight sessions resolve schema versions when a newer version activates:
       - `ExactVersion` (locked to exact version at session creation — legacy ADR 0004 behaviour)
       - `FloatPatch` (`<Major>.<Minor>.*` — automatically resolves newer active `Patch` versions within the same `Major.Minor` while insulating in-flight submissions from `Minor`/`Major` changes)
       - `FloatMinor` (`<Major>.*` — automatically resolves newer active `Minor`/`Patch` versions within the same `Major`)
       - `FloatLatestActive` (`*` — always resolves the current active version)
     - `SubmissionSession` records both the `PinnedVersionPattern` (and initial version) and the exact `ResolvedSchemaVersion` / `ResolvedSemanticVersion` evaluated on finalisation so processed bundles and audit logs (ADR 0027) remain 100% deterministic.
4. **Unified Verification Execution:**
   - `SchemaVerificationService` fixture evaluation is unified onto `IPipelineDispatcher` (`schema-verify` pipeline) so contract verification uses the exact same group profile, step toggles, and runtime execution pipeline as live endpoints.

### Consequences

* Good, because new contract families (`qa-ingest`, `qa-results`, future CDE contracts) plug into existing ingestion, verification, and registry infrastructure simply by defining a `ContractGroupProfile`.
* Good, because operators are explicitly warned and prompted before activating a schema without an effective date or conflicting with an active version.
* Good, because SemVer `Patch`/`Minor`/`Major` policies allow fast automated updates where low risk (e.g. `qa-results` or internal patches) while maintaining strict sign-off and scheduling for breaking `Major` or public `submission` changes.
* Good, because `ContractConsistencyAnalyser` checks no longer produce false positives for non-submission schemas (e.g. contracts that have no establishment identifier).
* Bad, because `ScheduleSchemaUseCase` and Admin UI must support a two-step confirmation flow when `WarnAndPrompt` triggers.

### Confirmation

Compliance will be confirmed via:
- Unit tests for `DraftSchemaBlobPathParser` group + optional-version path parsing and SemVer bump classification (`Initial`, `Patch`, `Minor`, `Major`, `SameOrLower`).
- Unit and integration tests for `ISchemaUpdatePolicyEvaluator` and `ScheduleSchemaUseCase` covering missing-date warnings, existing active-version prompts, and each `ActiveVersionConflictResolution` outcome.
- Unit tests for profile-driven `ContractConsistencyAnalyser` across `submission`, `qa-ingest`, and `qa-results` profiles.

## Pros and Cons of the Options

### Option 1: `ContractGroupProfile` Namespacing + SemVer `SchemaUpdatePolicy` + Profile-Driven Analyser (Chosen)

* Good, because it reuses all existing ODCS YAML, JSON Schema, and Blob Registry machinery with minimal duplication.
* Good, because policies are declarative and configurable per environment via `IOption<T>` / Azure App Configuration (ADR 0007).
* Neutral, because existing schemas without an explicit group or SemVer default cleanly to `submission` and monotonic integer versioning.

### Option 2: Separate Blob Containers and Services per Contract Type

* Good, because each contract type is physically isolated.
* Bad, because it multiplies infrastructure provisioning, Event Grid subscriptions, Admin UI surfaces, and code duplication.

### Option 3: Single Global Lifecycle Policy with Ad-Hoc Endpoint Flags

* Good, because it avoids introducing group profiles initially.
* Bad, because governance rules, analyser exceptions, and active-version checks quickly fragment across endpoints and become error-prone.

## More Information

Related ADRs:
* [ADR 0002: Dynamic JSON Schema and Dual YAML/JSON Contract Validation](0002-dynamic-json-schema-contract-validation.md)
* [ADR 0004: Session-Based Draft Ingestion, Schema Version Pinning & UUIDv7](0004-session-based-draft-ingestion-and-schema-pinning.md)
* [ADR 0007: Centralised Configuration with Strongly-Typed Options](0007-centralised-configuration-and-strongly-typed-options.md)
* [ADR 0020: Stored Schema Regression Test Suites and Soft Warnings](0020-schema-regression-test-suites-and-soft-warnings.md)
* [ADR 0024: Strict Domain Enums Internally and Typed `Node<TEnum>` at API and ViewModel Boundaries](0024-strict-domain-enums-and-typed-node-boundaries.md)
* [ADR 0026: Composable Validation Workflow Pipeline, Ambient Enrichment, Static Contract Analysis, and Schema Sign-Off Governance](0026-composable-validation-workflow-and-contract-consistency.md)
* [ADR 0027: Decorator-Based Submission Execution Audit Trail in Blob Storage](0027-decorator-based-submission-audit-trail.md)
* [ADR 0028: Standardised WorkflowStepBase, Runner Factory, Typed Context Items, Runtime Addresses, and Layered Default-Off Switches](0028-standardised-workflow-step-base-runner-factory-and-context-items.md)
