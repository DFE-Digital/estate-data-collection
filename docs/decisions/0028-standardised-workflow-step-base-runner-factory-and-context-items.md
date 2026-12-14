---
status: "accepted"
sub-status: "implemented"
date: 2026-12-10
decision-makers: ["Chris Kelly"]
---

# 28. Standardised WorkflowStepBase, Runner Factory, Typed Context Items, Runtime Addresses, and Layered Default-Off Switches

## Context and Problem Statement

ADR 0026 introduced the composable `WorkflowRunner` and `IWorkflowStep` pipeline for submission payload validation. As Estate Data Collection expands to support multiple schema groups (public submissions, QA ingestion, QA results, and future CDE-backed endpoints), four limitations in the current pipeline design have emerged:

1. **Always-on optional enrichment steps:** `WorkflowDefinition.DefaultSubmissionSteps` unconditionally enables `cross-submission-enrichment` and `reference-data-enrichment` for every schema, causing unnecessary Azure Blob Storage I/O and `identifier-index` ETag writes even for proformas that never reference `ambient.cross_submission.*` or `ambient.reference.*`.
2. **Duplicated step gating and skip plumbing:** Step skip checks are split between `WorkflowRunner.ShouldRunBinding` and ad-hoc guards inside each `IWorkflowStep.ExecuteAsync`, while `RecordSkipped` boilerplate is repeated across step implementations.
3. **Submission-coupled context and single runner:** `WorkflowContext` mixes shared workflow state with submission-specific properties (`SubmissionId`, `IsDraftUpdate`, `IdentifierEvaluation`) and an untyped `Items` bag, and callers depend directly on a single `IWorkflowRunner` rather than resolving context-specific runners.
4. **Unscoped step identifiers:** Flat step IDs (`json-schema`, `quality-rules`) do not encode which pipeline executed a step in diagnostics/traces, nor establish a clean address contract for future declarative workflow YAML definitions (GitHub Actions style) authored by EDC or CDE.

How should the workflow engine be standardised so steps are opt-in by default, cleanly reusable across multiple flows and runners, and ready for future declarative workflow definitions?

## Decision Drivers

* **Zero Wasted Work (Default-Off Optional Steps):** Heavy enrichment and external lookup steps must default to off unless explicitly enabled by instance configuration, Contract Group policy, or schema/proforma configuration, and `identifier-index` writes must only occur when cross-submission enrichment is active.
* **Single Reusable Step Lifecycle:** Shared activation, dependency, operation, and condition checks should live in one base class (`WorkflowStepBase`) while letting any step override `CanRun` or return `false`.
* **Multi-Runner & Multi-Flow Reusability:** Runners—not steps—should orchestrate `CanRun` vs. `ExecuteAsync`, and `IWorkflowRunnerFactory` + typed `IWorkflowContextItem` objects should allow new endpoints/flows to plug in specialised runners and flow state without bloating `WorkflowContext`.
* **Debuggable Runtime Addresses & Declarative Future:** Traces and audit logs should clearly identify `<pipelineName>.<stepName>` (extensible to `<pipelineName>.<stepName>@<version><runtime>`) using `const` step addresses that map cleanly to future GitHub Actions-style `workflow.yml` specifications.
* **Non-Enforced Progressive Schema Adoption:** Schemas may declare `workflow.steps` immediately, but omitting `workflow.steps` must remain valid and fall back cleanly to instance/group defaults.

## Considered Options

* **Option 1: `WorkflowStepBase` (Runner-Invoked `CanRun` + `ExecuteAsync`) + `IWorkflowRunnerFactory` + Typed `IWorkflowContextItem` + Runtime `WorkflowStepAddress` + Layered Default-Off Switches (Clean Cutover)**
* **Option 2: Add Boolean Feature Flags Directly to `ValidationOptions` Without Refactoring `IWorkflowStep` or `WorkflowContext`**
* **Option 3: Replace `WorkflowRunner` with an External Workflow Engine (e.g. Elsa / Durable Functions)**

## Decision Outcome

Chosen option: **"Option 1: `WorkflowStepBase` + `IWorkflowRunnerFactory` + Typed `IWorkflowContextItem` + Runtime `WorkflowStepAddress` + Layered Default-Off Switches (Clean Cutover)"**:

1. **Abstract `WorkflowStepBase` with Runner-Invoked `CanRun`:**
   - Every workflow step inherits from `WorkflowStepBase : IWorkflowStep` and defines:
     - `abstract string StepName` (backed by a canonical `public const string Address` on the step, referenced via `const`/`nameof` in workflow definitions).
     - `abstract SubmissionProcessDescriptor ProcessDescriptor` and `abstract WorkflowEngineDescriptor EngineDescriptor`.
     - `abstract Task<Result<WorkflowStepOutcome>> ExecuteAsync(WorkflowContext context, WorkflowStepExecutionContext stepContext, CancellationToken cancellationToken)`.
     - `virtual bool DefaultEnabled => false` (core steps such as `JsonSchemaWorkflowStep` override to `true`; optional/enrichment steps remain `false`).
     - `virtual StepRunDecision CanRun(WorkflowContext context, WorkflowStepExecutionContext stepContext)` running standard activation, operation-filter, prerequisite-dependency, and `WorkflowStepCondition` checks (overridable or short-circuitable to `false`).
     - `virtual void RecordSkipped(WorkflowContext context, WorkflowStepExecutionContext stepContext, string reason)` providing standardised audit and engine-trace skip recording.
   - Runners invoke `step.CanRun(...)` before calling `step.ExecuteAsync(...)`, avoiding `ExecuteCoreAsync` wrapper naming and enabling specialised runners (e.g. dry-run explain-plan runners, QA runners, or query runners).
2. **Declarative Per-File `IBuiltInPipeline`, `IEvent`, `IPipelineRegistry`, `IPipelineDispatcher` & Composable `IWorkflowContextItem`:**
   - Each built-in pipeline lives in its own `.cs` file implementing `IBuiltInPipeline` (`SubmissionDraftPipeline`, `SubmissionStatusPipeline`, `SubmissionFinalisePipeline`, `SchemaVerifyPipeline`), declaring its `Name`, `Mode` (`Direct` / `Queued`), event `Triggers` (`WorkflowTriggerBinding.ForEvent<TEvent>()`), and inline `Steps` (removing shared static default step arrays from `WorkflowDefinition`).
   - Scrutor discovers all `IBuiltInPipeline` classes via DI (ADR 0011), and `BuiltInWorkflowDefinitionProvider` constructs immutable `WorkflowDefinition` instances once at startup for `IPipelineRegistry` (future `.yml` workflow providers plug into `IWorkflowDefinitionProvider`).
   - Callers emit `IEvent` instances (typed `IEvent` records whose class/file name is the event name, or ad-hoc `PipelineEvent` envelopes) into `IPipelineDispatcher` (`RunDirectForEventAsync`, `RunDirectAsync`, `DispatchEventAsync`, `EnqueueAsync` backed by `IPipelineQueue` / `NullPipelineQueue`) rather than allowing schema metadata to hijack pipeline selection.
   - `WorkflowContext` provides strongly-typed `SetItem<T>`, `TryGetItem<T>`, `GetItem<T>`, and `GetRequiredItem<T>` methods so steps depend only on the context items they consume.
3. **Structured Runtime Execution Addresses (`WorkflowStepAddress`):**
   - Runners stamp a `WorkflowStepAddress` onto `WorkflowStepExecutionContext`, `ValidationEngineTrace`, audit records, and OpenTelemetry tags.
   - Initial format: `<pipelineName>.<stepName>` (built-in runtime addresses: `submission-draft.<step>`, `submission-finalise.<step>`, and `schema-verify.<step>`), with optional `Version` and `Runtime` fields prepared for `<pipelineName>.<stepName>@<version><runtime>` and future GH Actions-style `workflow.yml` (`name`, `on`, `mode`, `steps`, `id`/`uses`, `needs`, `if`/`enabled`, `with`).
4. **Layered Step Activation Precedence (Clean Cutover):**
   - Effective step enablement resolves from lowest to highest precedence:
     1. Step code default (`WorkflowStepBase.DefaultEnabled`)
     2. Instance configuration default (`ValidationOptions.WorkflowStepDefaults`)
     3. Contract Group default (`ContractGroupProfile.StepDefaults`, see ADR 0029)
     4. Schema / proforma override (`SchemaValidationPolicy.Steps[stepName]`, optional in ODCS `customProperties` and Admin API; not enforced on schemas)
     5. Runtime `step.CanRun(...)` gate
   - `identifier-index` writes in `UpdateSubmissionUseCase` and `BlobSubmissionInfrastructure` are gated on `cross-submission-enrichment` being effectively enabled.
   - Existing unit/integration tests and contract builders (e.g. `CcdElementalV3ContractBuilder`) perform a clean cutover without legacy implicit-enrichment fallback shims.
   - `PayloadEntityEnrichmentWorkflowStep` is implemented as an opt-in workflow step (default `false`), replacing the always-on `EstateAmbientReferenceEnricher` so payload-wide estate entity IDs (`valid_site_ids`, `valid_block_ids`, `valid_evidence_ids`) are extracted only when enabled.

### Consequences

* Good, because schemas that do not need cross-submission or external enrichment pay zero unnecessary blob reads, index writes, or ETag contention.
* Good, because `WorkflowStepBase` eliminates duplicated skip/gating boilerplate across steps while keeping overrides concise and testable.
* Good, because `IWorkflowRunnerFactory` and typed `IWorkflowContextItem` allow new contract-backed endpoints and flows to reuse the engine without coupling to submission-specific models.
* Good, because `<pipelineName>.<stepName>` addresses make traces immediately attributable in logs and lay the groundwork for declarative `workflow.yml` pipelines.
* Bad, because existing contracts and tests that relied on implicit cross-submission or reference-data enrichment must explicitly opt in during cutover.

### Confirmation

Compliance will be confirmed via:
- Unit tests covering `WorkflowStepBase.CanRun` precedence (step default → instance default → group default → schema override → runtime veto), `IWorkflowRunnerFactory`, typed `IWorkflowContextItem` accessors, and `WorkflowStepAddress` formatting.
- Integration tests verifying zero `identifier-index` writes or reads when `cross-submission-enrichment` is off, and full end-to-end execution when opted in.
- Workflow and engine introspection via `GET /api/workflows` and the Admin Portal `/manage/workflows` view alongside `GET /api/schemas/engines`, exposing registered pipelines, canonical step addresses, default activation states, and per-schema overrides.

## Pros and Cons of the Options

### Option 1: `WorkflowStepBase` + `IWorkflowRunnerFactory` + Typed Context Items + Layered Default-Off Switches (Chosen)

* Good, because it solves both immediate cost/simplicity concerns and long-term multi-endpoint extensibility in one cohesive model.
* Good, because it remains 100% in-process, lightweight, and deterministic for Azure Functions Flex Consumption (ADR 0006).
* Neutral, because declarative YAML workflow loading is deferred until needed while the address and binding model aligns with it today.

### Option 2: Global Boolean Flags Only in `ValidationOptions`

* Good, because it requires fewer initial file changes.
* Bad, because it cannot vary per schema/proforma or Contract Group and leaves duplicated step gating and submission-only `WorkflowContext` coupling intact.

### Option 3: External Workflow Orchestration Engine

* Good, because it provides out-of-the-box visual/YAML workflow designers.
* Bad, because it introduces heavy external runtime dependencies, cold-start latency, and operational overhead disproportionate to in-process request validation.

## More Information

Related ADRs:
* [ADR 0007: Centralised Configuration with Strongly-Typed Options](0007-centralised-configuration-and-strongly-typed-options.md)
* [ADR 0019: Configurable Schema-Verified Identifier Extraction and Blob Partitioning](0019-configurable-schema-verified-identifier-partitioning.md)
* [ADR 0024: Strict Domain Enums Internally and Typed `Node<TEnum>` at API and ViewModel Boundaries](0024-strict-domain-enums-and-typed-node-boundaries.md)
* [ADR 0026: Composable Validation Workflow Pipeline, Ambient Enrichment, Static Contract Analysis, and Schema Sign-Off Governance](0026-composable-validation-workflow-and-contract-consistency.md)
* [ADR 0029: Contract Group Namespacing, SemVer Update Policies, and Profile-Driven Contract Analysis](0029-contract-groups-semver-update-policies-and-analyser-profiles.md)
* [ADR 0030: Medal-Agnostic `ICdeViewProvider` Streaming Datasets and Pure Null Object Providers](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)
