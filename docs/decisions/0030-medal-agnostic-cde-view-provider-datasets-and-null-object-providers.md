---
status: "accepted"
sub-status: "implemented"
date: 2026-12-10
decision-makers: ["Chris Kelly"]
---

# 30. Medal-Agnostic CDE View Provider Streaming Datasets and Pure Null Object Providers

## Context and Problem Statement

Upcoming Estate Data Collection (EDC) contracts and endpoints will need to read data from Common Data Environment (CDE) views—initially backed by static dataset tables and later likely connected via a Databricks connector. The exact Databricks connectivity mechanism (SQL warehouse, REST API, Delta Sharing, or view medallion layer across Bronze, Silver, or Gold) has not yet been finalised.

At the same time, existing optional workflow providers (`IIdentifierIndexRepository` and `IReferenceDataProvider`) are currently wired as nullable constructor dependencies (`= null`) with repeated null-check branching scattered across `WorkflowRunner`, workflow steps, `UpdateSubmissionUseCase`, and `BlobSubmissionInfrastructure`.

How should EDC model CDE view access so workflow steps and future endpoints can consume tabular datasets cleanly today, experiment with static datasets ahead of Databricks decisions, and fail over gracefully without leaking `IsAvailable` flags or nullable dependencies across the codebase?

## Decision Drivers

* **Transport & Medallion Agnosticism:** Callers and workflow steps must depend only on a uniform dataset response contract—not on whether data comes from Bronze/Silver/Gold views, static Blob tables, Databricks, or dry-run fixtures.
* **Stream / Dataset First (Not Buffered `JsonNode`):** CDE views represent tabular datasets that may be queried with filters and column mappings or streamed directly by future endpoints; returning a streaming/tabular `ICdeDataset` avoids unnecessary JSON DOM buffering.
* **Pure Null Object Pattern (No `IsAvailable` Anti-Pattern):** Optional infrastructure dependencies (`ICdeViewProvider`, `IIdentifierIndexRepository`, `IReferenceDataProvider`) should always be non-null in DI, with Null Object implementations returning explicit, polymorphic empty/unconfigured responses rather than exposing boolean `IsAvailable` flags.
* **Offline Verifiability:** Dry-run schema verification and regression tests must remain 100% deterministic without live CDE connectivity via `ambientFixtures.cde`.

## Considered Options

* **Option 1: Medal-Agnostic `ICdeViewProvider` Returning Disposable `CdeViewResponse` (`ICdeDataset`) + Pure Null Object Providers (`NullCdeViewProvider`, `NullIdentifierIndexRepository`, `NullReferenceDataProvider`) + `BlobStaticCdeViewProvider` for Experimentation**
* **Option 2: Wait for Final Databricks Connector Specification Before Defining Any Workflow Integration**
* **Option 3: Expose `JsonNode`-Based `ICdeGoldViewProvider` with `bool IsAvailable` Check**

## Decision Outcome

Chosen option: **"Option 1: Medal-Agnostic `ICdeViewProvider` Returning Disposable `CdeViewResponse` (`ICdeDataset`) + Pure Null Object Providers + `BlobStaticCdeViewProvider`"**:

1. **Medal-Agnostic Query & Streaming Dataset Contract:**
   - Drop the `Gold` prefix in favour of `ICdeViewProvider : IInfrastructure` and `CdeViewEnrichmentWorkflowStep` (default **Off** per ADR 0028).
   - Queries are declared via `CdeViewQuerySpec`:
     - `Alias` (logical name exposed to rules/context, e.g. `ambient.cde.<Alias>`)
     - `ViewAddress` (medallion-agnostic table/view address, e.g. `cde.gold.estate_sites` or `static/estate_sites`)
     - `Filters` (key/expression filter properties resolved from payload or context items such as `$identifier.value`)
     - `Mapping` (optional column-to-field mapping; defaults to 1:1 passthrough for static dataset tables)
     - `CacheSeconds` and `OnUnavailable` (`Skip`, `Warn`, `Fail`)
   - `ICdeViewProvider.QueryViewAsync(...)` returns `Task<Result<CdeViewResponse>>`, where `CdeViewResponse : IAsyncDisposable` carries:
     - `CdeViewResponseStatus` (`Found`, `Empty`, `Unconfigured`, `Unavailable`) — will be surfaced via `Node<TEnum>` when exposed at API boundaries per ADR 0024.
     - `ICdeDataset? Dataset` exposing `IReadOnlyList<CdeViewColumn> Columns`, lazy `IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(...)`, and optional `OpenRawStreamAsync(...)` for streaming endpoints.
2. **Interchangeable Provider Implementations:**
   - **`NullCdeViewProvider`** *(default DI registration when no CDE backend is configured)*: Returns `CdeViewResponse.Unconfigured()`. `CdeViewEnrichmentWorkflowStep` handles `Unconfigured` according to `OnUnavailable` (`Skip` by default, `Warn`, or `Fail`), while `ambientFixtures.cde` continues to function in offline verify/regression tests.
   - **`BlobStaticCdeViewProvider`**: Resolves static dataset tables (`.csv`, `.ndjson`, `.jsonl`, `.json`) from Blob Storage (or an optional `CdeView:LocalPath` directory) by `ViewAddress`, caches resolved static view path/blob locations in `IMemoryCache` for `CacheSeconds ?? CdeViewOptions.DefaultCacheSeconds` (bypassed when `<= 0`, evicting stale entries if a cached file disappears; rows themselves are streamed on demand rather than cached with a configured `SizeLimit`), applies `Filters` and `Mapping`, and returns the same `ICdeDataset` abstraction.
   - **`DatabricksCdeViewProvider`** *(future)*: Drops into DI behind `ICdeViewProvider` once CDE finalises its Databricks connector—requiring zero changes to workflow steps, runners, or contracts.
3. **Consistent Pure Null Objects Across Optional Providers:**
   - Introduce `NullIdentifierIndexRepository : IIdentifierIndexRepository` and `NullReferenceDataProvider : IReferenceDataProvider` returning empty collections / no-op `Result.Success()`, eliminating nullable `IIdentifierIndexRepository? = null` and `IReferenceDataProvider? = null` constructor parameters across `WorkflowRunner`, steps, and persistence services without introducing `IsAvailable` properties.

### Consequences

* Good, because EDC can establish, test, and experiment with CDE-backed workflow steps and endpoints immediately using `NullCdeViewProvider` and `BlobStaticCdeViewProvider` without blocking on Databricks decisions.
* Good, because `ICdeDataset` supports both lazy row streaming for future read/export endpoints and targeted materialisation for rule evaluation without forcing large tables into `JsonNode` trees.
* Good, because eliminating `IsAvailable` flags and nullable provider parameters simplifies DI, improves testability, and adheres strictly to the Null Object Pattern.
* Bad, because `CdeViewResponse` / `ICdeDataset` implement `IAsyncDisposable`, requiring callers (`CdeViewEnrichmentWorkflowStep`, endpoints) to dispose responses properly (`await using`).

### Confirmation

Compliance will be confirmed via:
- Unit tests verifying `NullCdeViewProvider` graceful failover (`Skip`, `Warn`, `Fail`), `ambientFixtures.cde` offline injection, and `BlobStaticCdeViewProvider` filtering, column mapping, and row streaming.
- Unit tests verifying `NullIdentifierIndexRepository` and `NullReferenceDataProvider` remove nullable branches while keeping existing workflow and submission tests green.
- Architecture review ensuring zero Databricks-specific SDK types leak into `EstateDataCollection.Domain` or `EstateDataCollection.Application`.

## Pros and Cons of the Options

### Option 1: Medal-Agnostic `ICdeViewProvider` with `ICdeDataset` + Pure Null Objects (Chosen)

* Good, because any backing store (Null, static Blob table, Databricks SQL/Arrow) is completely transparent behind one uniform `CdeViewResponse`.
* Good, because it avoids prematurely coupling contracts to a single medallion layer (`Gold`) or buffered JSON DOM.
* Neutral, because `CdeViewEnrichmentWorkflowStep` adapts `ICdeDataset` rows into `CdeViewResultsContextItem` / `ambient.cde.<Alias>` when quality rules need ambient lookup collections.

### Option 2: Wait for Databricks Connector Specification

* Good, because no abstraction is designed before final connector details exist.
* Bad, because workflow standardisation, contract schemas, and QA/read-endpoint prototyping remain blocked on external CDE timelines.

### Option 3: `JsonNode`-Based `ICdeGoldViewProvider` with `bool IsAvailable`

* Good, because `JsonNode` plugs directly into `AmbientContext`.
* Bad, because `IsAvailable` breaks Null Object polymorphism, `Gold` hardcodes one medallion tier, and `JsonNode` does not scale cleanly to streaming datasets or tabular exports.

## More Information

Related ADRs:
* [ADR 0001: Clean Architecture & Generic Use Case Pattern](0001-clean-architecture-and-use-cases.md)
* [ADR 0011: Architectural Marker Interfaces and Assembly-Anchored Scrutor Scanning](0011-architectural-marker-interfaces-and-assembly-scanning.md)
* [ADR 0024: Strict Domain Enums Internally and Typed `Node<TEnum>` at API and ViewModel Boundaries](0024-strict-domain-enums-and-typed-node-boundaries.md)
* [ADR 0026: Composable Validation Workflow Pipeline, Ambient Enrichment, Static Contract Analysis, and Schema Sign-Off Governance](0026-composable-validation-workflow-and-contract-consistency.md)
* [ADR 0028: Standardised WorkflowStepBase, Runner Factory, Typed Context Items, Runtime Addresses, and Layered Default-Off Switches](0028-standardised-workflow-step-base-runner-factory-and-context-items.md)
* [ADR 0029: Contract Group Namespacing, SemVer Update Policies, and Profile-Driven Contract Analysis](0029-contract-groups-semver-update-policies-and-analyser-profiles.md)
