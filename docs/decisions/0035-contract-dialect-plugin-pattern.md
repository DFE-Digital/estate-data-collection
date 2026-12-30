---
status: "accepted"
sub-status: "implemented"
date: 2026-12-23
decision-makers: ["Chris Kelly"]
---

# 35. Contract Dialect Plugin Pattern: Segregated Capabilities, Typed Attachment Bags, Priority Resolution, Null Object Fallback, and Assembly-Anchored Discovery

## Context and Problem Statement

EDC's core platform layers (`Common`, `Domain`, `Application`, `Infrastructure`) are designed to remain domain-agnostic: Tier-1 capabilities such as keyed array merging, server envelope stamping, indirect identifier lookup, file-manifest cross-verification, and ODCS `primaryKey` inference work purely declaratively on any contract.

However, specialised domain contract families — starting with DfE's shared **EDC Survey Envelope v1.1.0** (`urn:dfe:edc:submission-schema:1.*`, covering Non-CCD, Pre-Survey, and future CCD-Core collections) — require richer domain-specific behaviour across multiple pipeline stages: ODCS schema enrichment, companion reference-data YAML parsing, static pre-promotion consistency checks, entity-scoped executable rule passes, custom CEL functions, and payload entity extraction.

While isolating DfE survey logic into a standalone plugin project (`src/EstateDataCollection.Dialects.EdcSurveyV1`) removed all DfE coupling from core layers, an initial monolithic `IContractDialect` interface revealed five architectural weaknesses:

1. **Monolithic Fat Interface (ISP Violation):** A single 25-member interface mixed parsing, policy defaults, static analysis, runtime rule execution, and entity extraction via default interface methods. Lightweight future dialects (e.g., supplying only policy defaults or static checks) were forced to navigate the entire surface.
2. **Untyped String-Keyed Attachments & Redundant Matching:** Passing raw `IReadOnlyDictionary<string, object>?` forced every dialect to manage raw string keys and re-implement matching logic across six different entry points, with no O(1) owning-dialect fast path.
3. **Non-Deterministic Resolution & Missing Null Object:** Dialects had no `Priority` ordering (relying on arbitrary DI registration order), no shared `ContractDialectBase`, and no `NullContractDialect.Instance` fallback (unlike `ActorPolicyBase` / `NullActorPolicy` in ADR 0034 and `WorkflowStepBase` in ADR 0028).
4. **Raw Delegate Callbacks & Manual Plugin Registration:** Context objects exposed positional `Action<...>` / `Func<...>` delegates instead of self-documenting methods, and dialect plugins manually registered every `IContractDialect`, `IBuiltInRuleFunction`, and `IRuleFunctionContextInitializer` while duplicating unit-test registry builders.
5. **No Dialect Introspection:** `GET /api/contracts/engines` and `GET /api/workflows` exposed registered engines, steps, and pipelines, but did not surface which contract dialect plugins or capabilities were active in the host.

How should contract dialects be formalised into a repeatable, first-class plugin pattern consistent with EDC's existing architecture?

## Decision Drivers

* **Zero Core Coupling:** `Common`, `Domain`, `Application`, and `Infrastructure` must have zero compile-time or assembly references to any `EstateDataCollection.Dialects.*` project, enforced by automated architecture tests.
* **Interface Segregation & Progressive Opt-In:** Core `IContractDialect` should cover only identity, priority, metadata, matching, and companion attachment merging; specialised hooks must be opt-in capability interfaces (`IDialect*`).
* **Consistent Platform Idioms:** Follow the established base-class + Null Object + priority-ordered resolver + assembly-anchored registration conventions from ADRs 0011, 0028, 0030, and 0034.
* **Type-Safe Opaque Attachments:** Replace raw string-keyed dictionaries with strongly-typed, dialect-namespaced `DialectAttachmentKey<T>` and immutable `DialectAttachmentBag`.
* **Zero-Boilerplate Plugin Authoring:** Adding a new dialect assembly should require one extension call (`services.AddContractDialectFromAssembly(...)`) with automatic, idempotent discovery of dialects, rule functions, and context initialisers.
* **Operational Introspection:** Registered dialects, versions, priorities, capabilities, and default check severities must be visible through existing introspection endpoints.

## Considered Options

* **Option 1: Contract Dialect Plugin Pattern (`ContractDialectBase` + `NullContractDialect` + 5 Opt-In `IDialect*` Capabilities + `DialectAttachmentBag` / `DialectAttachmentKey<T>` + Priority `IContractDialectRegistry` + Assembly-Anchored Registration + Introspection)**
* **Option 2: Single `ContractDialectBase` with Virtual Methods and Raw `IReadOnlyDictionary<string, object>` Attachments**
* **Option 3: Dynamic Runtime Assembly Loading (`AssemblyLoadContext`) from External Plugin Directories**

## Decision Outcome

Chosen option: **"Option 1: Contract Dialect Plugin Pattern"** — formalised across `Application`, `Infrastructure`, and `EstateDataCollection.Dialects.EdcSurveyV1`:

1. **Lean Core `IContractDialect` & Segregated Opt-In Capability Interfaces:**
   - [`IContractDialect`](../../src/EstateDataCollection.Application/Abstraction/Dialects/IContractDialect.cs) defines strictly `DialectId`, `Priority`, `Descriptor`, `Matches*`, and `MergeCompanionAttachments`.
   - Five focused, opt-in capability interfaces live under [`Abstraction/Dialects/Capabilities/`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Capabilities/):
     - [`IDialectSchemaParser`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Capabilities/IDialectSchemaParser.cs) — ODCS schema-node enrichment, non-nullable optional semantics, contract attachment extraction, companion reference-data YAML parsing, file-policy enrichment, and external schema metadata precedence.
     - [`IDialectPolicyProvider`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Capabilities/IDialectPolicyProvider.cs) — declarative Tier-1 defaults (identifier config, keyed array merge rules, server envelope policy, server binding tokens, file manifest binding).
     - [`IDialectContractAnalyser`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Capabilities/IDialectContractAnalyser.cs) — CEL scope aliases, default check severities, and pre-promotion static consistency checks.
     - [`IDialectRuleEvaluator`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Capabilities/IDialectRuleEvaluator.cs) — additional runtime rules beyond `schema.Rules` and policy-gated severity downgrades.
     - [`IDialectEntityExtractor`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Capabilities/IDialectEntityExtractor.cs) — payload entity lookup extraction during `PayloadEntityEnrichmentWorkflowStep`.
   - Core consumers query capabilities cleanly via `dialect.AsCapability<IDialect*>()` / `dialect.TryGetCapability<IDialect*>(out ...)`.

2. **Named-Method Context Objects:**
   - [`ContractDialectAnalysisContext`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Contexts/ContractDialectAnalysisContext.cs) (`AddFinding(...)`, `ValidateCelFunctionCalls(...)`),
   - [`ContractDialectRuleEvaluationContext`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Contexts/ContractDialectRuleEvaluationContext.cs) (`ResolveEngine(...)`, `RecordEngineMetrics(...)`, `RecordRuleViolation(...)`), and
   - [`PayloadEntityExtractionContext`](../../src/EstateDataCollection.Application/Abstraction/Dialects/Contexts/PayloadEntityExtractionContext.cs) (`AddSiteId(...)`, `AddBlockId(...)`, `AddEvidenceId(...)`) replace positional delegate properties with strongly-typed, self-documenting methods.

3. **`ContractDialectBase`, `NullContractDialect`, and Priority-Ordered `ContractDialectRegistry`:**
   - [`ContractDialectBase`](../../src/EstateDataCollection.Application/Validation/Dialects/ContractDialectBase.cs) supplies default `Priority` (`100`), default O(1) attachment matching (`dialectAttachments?.ContainsDialect(DialectId)`), default companion attachment merging, and automatic `ContractDialectDescriptor` capability discovery from implemented `IDialect*` interfaces.
   - [`NullContractDialect.Instance`](../../src/EstateDataCollection.Application/Validation/Dialects/NullContractDialect.cs) provides a pure Null Object fallback (`Priority = int.MaxValue`, zero capabilities) returned by `IContractDialectRegistry.Resolve*` methods and excluded from active registration.
   - [`ContractDialectRegistry`](../../src/EstateDataCollection.Application/Validation/Dialects/ContractDialectRegistry.cs) sorts dialects deterministically by ascending `Priority` (then `DialectId`), deduplicates by case-insensitive `DialectId`, performs O(1) `PrimaryDialectId` lookup before predicate scanning, and exposes `GetDescriptors()`.

4. **Strongly-Typed `DialectAttachmentKey<T>` & Immutable `DialectAttachmentBag`:**
   - [`DialectAttachmentBag`](../../src/EstateDataCollection.Application/Abstraction/Dialects/DialectAttachmentBag.cs) replaces `IReadOnlyDictionary<string, object>?` across `ResolvedSchema`, `ParsedOdcsContract`, `ResolvedContractInputs`, `ContractConsistencyAnalysisRequest`, `BusinessRuleValidationOptions`, `SchemaVerificationExtras`, `RuleFunctionExecutionContext`, and `IOdcsContractParser.ParseReferenceData`.
   - Each plugin declares strongly-typed `DialectAttachmentKey<T>.Create(dialectId, name)` keys (e.g., [`EdcDialectAttachments`](../../src/EstateDataCollection.Dialects.EdcSurveyV1/EdcDialectAttachments.cs)), eliminating key-string collisions and enabling O(1) owning-dialect lookup via `PrimaryDialectId`.

5. **Assembly-Anchored Idempotent Plugin Registration:**
   - [`ContractDialectServiceCollectionExtensions`](../../src/EstateDataCollection.Application/Validation/Dialects/ContractDialectRegistration.cs) provides `services.AddContractDialectFromAssembly(Assembly)` and `services.AddContractDialect<TDialect>()`, automatically and idempotently (`TryAddEnumerable`) registering every `IContractDialect` (excluding `NullContractDialect`), `IBuiltInRuleFunction`, and `IRuleFunctionContextInitializer` in the dialect assembly.
   - [`ContractDialectAssemblyLoader`](../../src/EstateDataCollection.Application/Validation/Dialects/ContractDialectRegistration.cs) provides `CreateDialectRegistry(params Assembly[])` and `CreateFunctionRegistry(params Assembly[])` so unit tests never hand-wire dialect function lists.

6. **Introspection API Exposure:**
   - [`ContractDialectDescriptor`](../../src/EstateDataCollection.Application/Abstraction/Dialects/ContractDialectDescriptor.cs) (`DialectId`, `DisplayName`, `Version`, `Description`, `Priority`, `Capabilities`, `DefaultCheckSeverities`) is surfaced on [`GetValidationEnginesResult`](../../src/EstateDataCollection.Application/UseCases/Workflow/GetValidationEngines/GetValidationEnginesResult.cs) (`GET /api/contracts/engines`) and [`GetWorkflowCatalogResult`](../../src/EstateDataCollection.Application/UseCases/Workflow/GetWorkflowCatalog/GetWorkflowCatalogResult.cs) (`GET /api/workflows`), as well as on the Admin UI Workflows page (`/manage/workflows`).

### Authoring a New Dialect Plugin (Playbook)

To add a new contract dialect (e.g., `MyOrgSurveyV2`):

1. **Create a standalone project** under `/dialect/` in `EstateDataCollection.slnx`:
   `src/EstateDataCollection.Dialects.<Name>/EstateDataCollection.Dialects.<Name>.csproj` referencing `Common`, `Domain`, and `Application` (zero NuGet dependencies and zero per-dialect `DependencyInjection.cs` boilerplate). Never reference dialect projects from core layers.
2. **Define strongly-typed attachment keys** (if the dialect carries parsed contract or companion metadata):
   ```csharp
   public static class MyDialectAttachments
   {
       public static readonly DialectAttachmentKey<MyContractModel> ContractKey =
           DialectAttachmentKey<MyContractModel>.Create(MyDialect.Id, "contract");
   }
   ```
3. **Implement a dialect class** inheriting `ContractDialectBase` and implementing only the `IDialect*` capability interfaces required:
   ```csharp
   public sealed class MyDialect : ContractDialectBase, IDialectPolicyProvider, IDialectContractAnalyser
   {
       public const string Id = "my-org-survey-v2";
       public override string DialectId => Id;
       public override int Priority => 60;
       public override string DisplayName => "My Org Survey v2";
       public override string Version => "2.0.0";
       // Override MatchesOdcsContract / MatchesJsonSchema and implement opted-in capability methods.
   }
   ```
4. **Add any custom CEL/JsonLogic functions or context initialisers** as concrete classes implementing `IBuiltInRuleFunction` or `IRuleFunctionContextInitializer` anywhere in the dialect assembly.
5. **Compose at host startup** (`AzureFunctions.Public/Program.cs` and `AzureFunctions.Admin/Program.cs`) via `builder.Services.AddContractDialect<MyDialect>()` (or `AddContractDialectFromAssembly(...)`). No per-dialect `DependencyInjection.cs` is needed. Removing the project reference and that single line cleanly removes the dialect with zero core changes.

### Consequences

* Good, because core platform layers stay 100% domain-agnostic and deployable with zero dialects, one dialect, or many side-by-side dialects.
* Good, because lightweight dialects implement only the `IDialect*` capabilities they need instead of a 25-method monolithic interface.
* Good, because strongly-typed `DialectAttachmentKey<T>` / `DialectAttachmentBag` prevents string-key collisions and accelerates dialect matching via `PrimaryDialectId`.
* Good, because assembly-anchored `AddContractDialectFromAssembly` eliminates manual function/initialiser registration boilerplate and is idempotent across duplicate calls.
* Good, because `GET /api/contracts/engines` and `GET /api/workflows` surface active dialect plugins and their capabilities for operators and tooling.
* Neutral, because dialect plugins remain compile-time host project references rather than dynamically loaded external DLLs — keeping Azure Functions Flex Consumption startup fast, AOT/trim-friendly, and deterministically verifiable by `ValidateOnBuild = true` DI tests.

### Confirmation

Compliance is confirmed via:
- Architecture and behavioural unit tests in [`ContractDialectPatternTests.cs`](../../test/EstateDataCollection.Tests.Unit/Dialects/ContractDialectPatternTests.cs) verifying zero core-to-dialect assembly references, strict DI validation (`ValidateOnBuild = true`, `ValidateScopes = true`), idempotent registration, priority ordering, `NullContractDialect` fallback, `DialectAttachmentBag` type safety/immutability, auto-discovered capability descriptors, and introspection use case output.
- Agnostic generic capability tests in [`GenericSchemaCapabilitiesAndDialectTests.cs`](../../test/EstateDataCollection.Tests.Unit/Agnostic/GenericSchemaCapabilitiesAndDialectTests.cs).
- Full DfE Non-CCD v2.0 golden 29-fixture suite, parser/reference-data tests, gated consistency tests, and end-to-end integration tests under `test/EstateDataCollection.Tests.Unit/Edc/` and `test/EstateDataCollection.Tests.Integration/EndToEnd/EdcNonCcdEndToEndIntegrationTests.cs`.

## Pros and Cons of the Options

### Option 1: Formal Contract Dialect Plugin Pattern (Chosen)

* Good, because it aligns dialects directly with EDC's proven base-class, Null Object, priority-resolver, and assembly-anchored registration idioms.
* Good, because segregated capability interfaces keep small dialects concise and make dialect capabilities self-describing in introspection APIs.
* Neutral, because existing dialect code needed a one-time migration to `ContractDialectBase`, `IDialect*`, and `DialectAttachmentBag`.

### Option 2: Single `ContractDialectBase` with Raw Dictionary Attachments

* Good, because fewer interface types exist.
* Bad, because `ContractDialectBase` remains a 25-method god class mixing unrelated concerns, capability introspection must be hand-maintained, and raw `IReadOnlyDictionary<string, object>` retains string-key fragility.

### Option 3: Dynamic External Plugin Loading via `AssemblyLoadContext`

* Good, because plugins could theoretically be dropped into a folder without rebuilding hosts.
* Bad, because Azure Functions Flex Consumption favours immutable, self-contained builds (ADR 0006); dynamic plugin loading adds security surface, versioning complexity, and breaks compile-time DI verification.

## More Information

Related ADRs:
* [ADR 0002: Dynamic JSON Schema and Dual YAML/JSON Contract Validation](0002-dynamic-json-schema-contract-validation.md)
* [ADR 0011: Architectural Marker Interfaces and Assembly-Anchored Scrutor Scanning](0011-architectural-marker-interfaces-and-assembly-scanning.md)
* [ADR 0026: Composable Validation Workflow Pipeline, Ambient Enrichment, Static Contract Analysis, and Schema Sign-Off Governance](0026-composable-validation-workflow-and-contract-consistency.md)
* [ADR 0028: Standardised `WorkflowStepBase`, Runner Factory, Typed Context Items, Runtime Addresses, and Layered Default-Off Switches](0028-standardised-workflow-step-base-runner-factory-and-context-items.md)
* [ADR 0030: Medal-Agnostic `ICdeViewProvider` Streaming Datasets and Pure Null Object Providers](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)
* [ADR 0031: Context-Item-Driven `WorkflowContext`, Typed `IWorkflowInfoState` Outcomes, and Lightweight Durable Workflow Bookmarks](0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md)
* [ADR 0034: Pluggable Actor Identity Providers, Actor Policies, Automated Security Guards, and Multi-Connector CDE Identifier Access Checks](0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)
