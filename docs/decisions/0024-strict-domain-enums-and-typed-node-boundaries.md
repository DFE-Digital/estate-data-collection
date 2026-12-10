---
status: "accepted"
sub-status: "implemented"
date: 2026-12-10
decision-makers: ["Chris Kelly"]
---

# 24. Strict Domain Enums Internally and Typed `Node<TEnum>` at API and ViewModel Boundaries

## Context and Problem Statement

Across the Estate Data Collection (EDC) platform, schemas, submissions, validation engines, quality rules, and audit records carry lifecycle states, statuses, severities, outcomes, filters, and actions (for example `SchemaLifecycleState`, `SubmissionLifecycleState`, `DraftIngestionStatus`, `SchemaLifecycleAction`, `SubmissionProcessOutcome`, `RuleSeverity`, `SubmissionAuditOutcomeStatus`, `ProcessedArtifactStatus`, and `SubmissionStatusFilter`).

Previously, several contracts, use-case results, repository queries, and Admin UI ViewModels represented these values either as raw strings (`"Finalised"`, `"Invalid"`, `"ERROR"`, `"activate"`) or as untyped `Node<int>` wrappers with explicit `(int)` casts. Passing magic strings across layers creates brittle case-sensitive comparisons, permits typos that only fail at runtime, obscures valid value sets from callers, and leaks string-switching logic into Razor ViewModels and tests.

How should enumerated domain states, outcomes, severities, and actions be typed internally, serialised at HTTP/ViewModel boundaries, parsed on ingress, and persisted in Blob Storage?

## Decision Drivers

* **Compile-Time Safety & Exhaustiveness:** Eliminating magic strings so invalid states, typos, and unhandled enum members are caught by the C# compiler rather than at runtime.
* **Self-Describing Wire Contracts:** HTTP JSON API consumers benefit from receiving both the stable numeric key and the human-readable name (`{ "key": 4, "name": "Active" }`) without having to hardcode integer lookup tables.
* **Clean Presentation ViewModels (ADR 0018):** Admin UI ViewModels should switch directly on strongly typed enum keys (`.Key`) when resolving GOV.UK tag modifiers, visibility flags, and labels.
* **Human-Readable Persistence:** Persisted Blob Storage JSON documents (session metadata, audit trails, identifier index entries) should remain inspectable and backwards-compatible as readable strings.
* **Fail-Fast Boundary Validation:** Untrusted HTTP query parameters, form fields, and JSON DTOs must reject unknown values explicitly rather than silently accepting arbitrary strings.

## Considered Options

* **Option 1: Strict Domain Enums Internally + `Node<TEnum>` at API/ViewModel Boundaries + Strict Edge Parsing**
* **Option 2: Raw Strings Across APIs, ViewModels, and Internal Services**
* **Option 3: `Node<int>` Everywhere with Explicit `(int)` Casts**
* **Option 4: Bare Enums Serialised as Integers Only Across All Boundaries**

## Decision Outcome

Chosen option: **"Option 1: Strict Domain Enums Internally + `Node<TEnum>` at API/ViewModel Boundaries + Strict Edge Parsing"**, establishing the following four boundary rules across the solution:

1. **Internal Code Uses Strict Domain Enums (`EstateDataCollection.Domain`):**
   - Domain entities, value objects, UseCase request models (`ScheduleSchemaRequest.LifecycleAction`, `GetSubmissionsRequest.StatusFilter`), repository interfaces (`ISubmissionQueryRepository`), and internal workflow/validation logic always use strict enum types:
     - Schema & Common: [`SchemaLifecycleState`](../../src/EstateDataCollection.Domain/Schema/SchemaLifecycleState.cs), [`SchemaLifecycleAction`](../../src/EstateDataCollection.Domain/Schema/SchemaLifecycleAction.cs), [`DraftIngestionStatus`](../../src/EstateDataCollection.Domain/Schema/DraftIngestionStatus.cs), [`RuleSeverity`](../../src/EstateDataCollection.Common/Results/RuleSeverity.cs), [`CrossSubmissionDraftPolicy`](../../src/EstateDataCollection.Domain/Schema/CrossSubmissionDraftPolicy.cs).
     - Submission: [`SubmissionLifecycleState`](../../src/EstateDataCollection.Domain/Submission/SubmissionLifecycleState.cs), [`SubmissionStatusFilter`](../../src/EstateDataCollection.Domain/Submission/SubmissionStatusFilter.cs), [`SubmissionProcessOutcome`](../../src/EstateDataCollection.Domain/Submission/SubmissionProcessOutcome.cs), [`SubmissionAuditOutcomeStatus`](../../src/EstateDataCollection.Domain/Submission/SubmissionAuditOutcomeStatus.cs), [`ProcessedArtifactStatus`](../../src/EstateDataCollection.Domain/Submission/ProcessedArtifactStatus.cs).
2. **API Results, Contracts, and ViewModels Use `Node<TEnum>` (`EstateDataCollection.Common`):**
   - Outbound UseCase results, Application contract DTOs, and Admin UI ViewModels wrap enumerated states/outcomes/severities in [`Node<TEnum>`](../../src/EstateDataCollection.Common/Node.cs) via [`enumValue.ToNode()`](../../src/EstateDataCollection.Common/NodeExtensions.cs) (never `Node<int>` and never bare `string`).
   - Serialised JSON preserves `{ "key": <int>, "name": "<EnumName>" }` wire compatibility while C# callers and ViewModels inspect `.Key` with full compiler type checking and exhaustive `switch` expressions.
3. **Strict Parsing at HTTP/Form/Query Ingress:**
   - Raw strings from HTTP routes, query strings, form posts, and inbound DTOs (e.g. [`PatchScheduleSchemaEndpoint`](../../src/EstateDataCollection.AzureFunctions.Admin/Routes/Api/PatchScheduleSchemaEndpoint.cs), [`PostScheduleSchemaSubmitEndpoint`](../../src/EstateDataCollection.AzureFunctions.Admin/Routes/Admin/PostScheduleSchemaSubmitEndpoint.cs), [`GetSubmissionsPage`](../../src/EstateDataCollection.AzureFunctions.Admin/Routes/Admin/GetSubmissionsPage.cs)) are parsed immediately at the edge with `Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)`.
   - Unrecognised inputs return explicit `Error.Validation(...)` responses rather than entering Application use cases.
4. **Readable Enum Persistence in Blob Storage:**
   - Domain models persisted directly to Blob Storage (`SubmissionAuditOutcome.Status`, `SubmissionProcessedArtifact.Status`, `IdentifierIndexEntry.Status`, `SchemaMetadata.State`) store strongly typed enums decorated/configured with `JsonStringEnumConverter`, preserving readable JSON blobs and seamless deserialisation of existing records.

### Consequences

* Good, because magic-string status comparisons and `(int)` enum casts are eliminated across `src/` and `test/`.
* Good, because adding a new enum value surfaces every ViewModel switch and handler that needs updating via compiler diagnostics.
* Good, because API consumers still receive both stable numeric `key` and descriptive `name` in JSON payloads without breaking existing clients.
* Good, because tests assert `.Key.Should().Be(EnumType.Value)` rather than fragile string literals (which can otherwise silently compile against `ObjectAssertions.Be(object)` and fail at runtime).
* Bad, because adding a new status concept requires defining a dedicated domain enum and explicit edge-parsing code at HTTP entry points instead of passing a string straight through.

### Confirmation

Compliance is confirmed via:
- Zero occurrences of `Node<int>` or string-typed status/state/outcome/severity properties across `src/` (auditable via `git grep`).
- Unit and integration test suites (`EstateDataCollection.Tests.Unit` and `EstateDataCollection.Tests.Integration`) asserting `.Key` against domain enums and verifying HTTP edge validation rejects invalid lifecycle actions and filters.
- Code review enforcement on new UseCase results, Application contracts, and Admin UI ViewModels.

## More Information

Artifacts:
* [`src/EstateDataCollection.Common/Node.cs`](../../src/EstateDataCollection.Common/Node.cs)
* [`src/EstateDataCollection.Common/NodeExtensions.cs`](../../src/EstateDataCollection.Common/NodeExtensions.cs)
* [`src/EstateDataCollection.Domain/Schema/`](../../src/EstateDataCollection.Domain/Schema)
* [`src/EstateDataCollection.Domain/Submission/`](../../src/EstateDataCollection.Domain/Submission)

Related ADRs:
* [ADR 0001: Clean Architecture & Generic Use Case Pattern](0001-clean-architecture-and-use-cases.md)
* [ADR 0018: Zero-Logic Razor Views and Presentation ViewModel Pattern](0018-zero-logic-razor-views-and-presentation-viewmodels.md)
