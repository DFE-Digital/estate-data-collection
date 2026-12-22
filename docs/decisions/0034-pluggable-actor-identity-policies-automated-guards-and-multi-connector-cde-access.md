---
status: "accepted"
sub-status: "implemented"
date: 2026-12-22
decision-makers: ["Chris Kelly"]
---

# 34. Pluggable Actor Identity Providers, Actor Policies, Automated Security Guards, and Multi-Connector CDE Identifier Access Checks

## Context and Problem Statement

[ADR 0025](0025-authentication-hardening-easyauth-and-actor-context.md) hardened authentication middleware and actor attribution across the Admin and Public hosts, while [ADR 0030](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md) introduced medal-agnostic `ICdeViewProvider` datasets. As EDC prepares for production Surveyor Organisation (SO) onboarding, credential rotation, establishment-level URN access checks, and future multi-actor / clustered-route expansion (`submission`, `batch`, `tqm-results`, QA reviewers, Trusts), four architectural limitations emerged:

1. **Manual Security Checks in Use Cases:** Every Public submission and file use case previously invoked `SubmissionOwnershipGuard.Authorise(...)` manually and duplicated `ExecutionScope.StepAsync(SubmissionProcessCatalog.GetSession, ...)` calls, risking accidental omissions on new endpoints and mixing tenant authorisation with use-case business logic.
2. **Tight Coupling Between Authentication & Authorisation:** `FaUApiActorResolver` hardcoded OAuth 2.0 and FaUAPI subscription key extraction in a single static class, and tenant ownership depended directly on raw rotating credentials (`ActorId`) rather than a canonical organisation identity (`OrgKey`) with an explicit `ActorType` and governing policy.
3. **No Automated Workflow `CanRun` Security Gate:** `WorkflowRunner` evaluated activation, operation, and condition rules during `CanRun`, but had no uniform mechanism to skip steps inapplicable to an actor type versus failing closed (`403`) on unauthorised actors or pipeline-level actor restrictions.
4. **Single-Backend CDE Provider & Post-Identifier Allocation Checks:** Before live CDE connectors (such as Databricks) are finalised, EDC needs to verify which establishment identifiers (e.g. URNs) an authenticated organisation may submit against using hosted CSV allocation views in Blob Storage, while keeping the CDE layer ready to route different views across multiple connectors simultaneously.

How should EDC automate request-level and workflow-level security enforcement, decouple authentication providers from actor authorisation policies, and support multi-connector CDE views including post-identifier access checks without introducing speculative bloat?

## Decision Drivers

* **Lean, Open-Closed Extensibility (YAGNI):** Implement only the identity providers (`OAuth2`, `FaUApiSubscriptionKey`) and actor policy (`SurveyorActorPolicy` + fail-closed `NullActorPolicy`) needed today, while keeping Scrutor-discovered extension seams ready for future auth providers, actor types, and CDE connectors.
* **Zero Manual Guard Boilerplate in Use Cases:** Requests should opt into automated pre-execution security via a single `IGuardedRequest` contract (independent of future clustered route names such as `submission`, `batch`, or `tqm-results`), with zero duplicate Blob Storage reads for loaded sessions.
* **Trait-Driven Automatic Policy Enforcement:** Avoid central resource-kind enums and `switch` dispatch in base policies; evaluate resolved security traits (`OwnerOrgKey`, `ContractGroup`, `SchemaName`) automatically while exposing the loaded domain `Entity` for custom policy overrides.
* **Fail-Closed Defaults Everywhere:** Unrecognised or suspended/revoked actors resolve to `NullActorPolicy` (`403`), workflow security denials halt pipelines fail-closed with audited `403` outcomes, and unavailable `identifier-access-check` views default to `OnUnavailable = Fail` (`503`).
* **Zero Premature External Dependencies:** Do not hardcode external identity systems that do not yet exist; keep organisation envelopes (`ExternalOrganisationId`) and multi-auth providers completely provider-agnostic.

## Considered Options

* **Option 1: Pluggable `IActorIdentityProvider` + Canonical `OrganisationEnvelope`/`ActorEnvelope` + `IActorPolicy` Strategy (`NullActorPolicy` Fallback) + `SecurityGuardDecorator<,>` (`IGuardedRequest` / `SecurityGuardBase<TTarget>` / `SecurityResource`) + `ExecutionScope.GetOrLoadAsync` + `IWorkflowSecurityEvaluator` + `CompositeCdeViewProvider` & `IdentifierAccessCheckWorkflowStep`**
* **Option 2: Keep Manual Per-UseCase Ownership Checks and Add Inline `if (actorType == ...)` Branching**
* **Option 3: Hardcode Single-Provider Auth and Defer Multi-Connector CDE Routing Until Databricks Is Live**

## Decision Outcome

Chosen option: **"Option 1"** — implemented in lean scope across Domain, Application, Infrastructure, Common.Web, and Public host:

1. **Pluggable Multi-Auth Identity Providers (`IActorIdentityProvider`):**
   - [`IActorIdentityProvider`](../../src/EstateDataCollection.AzureFunctions.Public/Security/Identity/IActorIdentityProvider.cs) defines priority-ordered, Scrutor-registered authentication providers (`Priority`, `ProviderName`, `IsEnabledForMode`, `TryResolve`).
   - Built-in providers today: [`OAuth2ActorIdentityProvider`](../../src/EstateDataCollection.AzureFunctions.Public/Security/Identity/OAuth2ActorIdentityProvider.cs) (`Priority = 10`) and [`FaUApiSubscriptionKeyIdentityProvider`](../../src/EstateDataCollection.AzureFunctions.Public/Security/Identity/FaUApiSubscriptionKeyIdentityProvider.cs) (`Priority = 20`), orchestrated by [`CompositeActorIdentityResolver`](../../src/EstateDataCollection.AzureFunctions.Public/Security/Identity/CompositeActorIdentityResolver.cs) (with [`FaUApiActorResolver`](../../src/EstateDataCollection.AzureFunctions.Public/Security/FaUApiActorResolver.cs) retained as a thin static facade).
   - Supports dual-factor modes (`OAuth2AndSubscriptionKey`), optional trusted gateway headers (`X-FaUAPI-Organisation-Id`, `X-FaUAPI-Actor-Type`), and config maps (`ActorOrganisationMap`, `ActorTypeMap`, `ActorNameMap`).

2. **Canonical `OrganisationEnvelope` / `ActorEnvelope` Resolution (`IActorEnvelopeResolver`):**
   - [`OrganisationEnvelope`](../../src/EstateDataCollection.Domain/Organisations/OrganisationEnvelope.cs) (stored under Core `organisations/envelopes/{orgKey}.json` via [`BlobOrganisationEnvelopeStore`](../../src/EstateDataCollection.Infrastructure/Persistence/Organisations/BlobOrganisationEnvelopeStore.cs) with [`NullOrganisationEnvelopeStore`](../../src/EstateDataCollection.Infrastructure/Persistence/Organisations/NullOrganisationEnvelopeStore.cs) fallback) decouples canonical `OrgKey` from rotating OAuth/FaUAPI `BoundActorIds` and records `ActorType`, `Status` (`Active` / `Suspended` / `Revoked`), `ExternalOrganisationId`, `AllowedSchemas`, `AllowedContractGroups`, and `AllowedEstablishmentIdentifiers`.
   - [`ActorEnvelopeResolver`](../../src/EstateDataCollection.Application/Organisations/ActorEnvelopeResolver.cs) resolves canonical `ActorEnvelope` and `ActorType` with deterministic precedence: persisted `OrganisationEnvelope.ActorType` → `ActorTypeMap` → identity metadata `actorType` → verified OAuth roles → `PublicAuthOptions.DefaultActorType` (defaults to `ActorType.Surveyor`; set to `ActorType.Unknown` for strict fail-closed onboarding).

3. **Priority-Ordered `IActorPolicy` Strategy & Trait-Based `SecurityResource` Authorisation:**
   - Adapted from the priority-ordered strategy + Null Object fallback pattern: [`IActorPolicy`](../../src/EstateDataCollection.Application/Abstraction/Security/IActorPolicy.cs) (`Priority`, `ActorType`, `PolicyName`, `IsMatch`, `CanAccessAsync`, `AuthoriseAsync`) is resolved by [`ActorPolicyResolver`](../../src/EstateDataCollection.Application/Security/Resolvers/ActorPolicyResolver.cs) with fail-closed [`NullActorPolicy.Instance`](../../src/EstateDataCollection.Application/Security/Policies/NullActorPolicy.cs) (`403 ActorPolicyUnrecognised` for unknown authenticated actors; `401` for unauthenticated callers).
   - [`ActorPolicyBase`](../../src/EstateDataCollection.Application/Security/Policies/ActorPolicyBase.cs) enforces baseline authentication, active organisation posture (`OrganisationSuspended` / `OrganisationRevoked`), and automatic trait checks over [`SecurityResource`](../../src/EstateDataCollection.Application/Security/Context/SecurityResource.cs) (`OwnerOrgKey` → same-org tenant isolation, `ContractGroup` → `AllowedContractGroups`, `SchemaName` → `AllowedSchemas`), without resource-kind enums or `switch` statements.
   - Lean concrete policy today: [`SurveyorActorPolicy`](../../src/EstateDataCollection.Application/Security/Policies/SurveyorActorPolicy.cs) (`Priority = 50`, `ActorType.Surveyor`). Future policies (e.g. Trust, QA Reviewer) drop in via Scrutor and may override `AuthoriseResourceAsync` or inspect `SecurityResource.Entity`.

4. **Automated Use-Case Security Guards & Single-Read Session Caching (`ExecutionScope.GetOrLoadAsync`):**
   - Requests opt into automated pre-execution security through a single unified interface: [`IGuardedRequest`](../../src/EstateDataCollection.Application/Abstraction/Security/IGuardedRequest.cs), declaring an optional [`SecurityGuardTarget`](../../src/EstateDataCollection.Application/Security/Targets/SecurityGuardTarget.cs) subtype ([`SubmissionGuardTarget`](../../src/EstateDataCollection.Application/Security/Targets/SubmissionGuardTarget.cs) or [`SchemaGuardTarget`](../../src/EstateDataCollection.Application/Security/Targets/SchemaGuardTarget.cs), both carrying optional `ContractGroup` for clustered route isolation) and optional `[RequireActorTypes]` / `[RequireActorPolicies]` attributes.
   - [`SecurityGuardDecorator<TResult, TRequest>`](../../src/EstateDataCollection.Application/Security/Decorators/SecurityGuardDecorator.cs) is registered inside [`ExecutionScopeDecorator<TResult, TRequest>`](../../src/EstateDataCollection.Application/Execution/ExecutionScopeDecorator.cs) so every guard executes within the ambient `ExecutionScope` and records durable `403` `Rejected` audit entries on denial.
   - Built-in Scrutor-discovered guards: [`FileDownloadEnabledGuard`](../../src/EstateDataCollection.Application/Security/Guards/FileDownloadEnabledGuard.cs) (`Priority = 5`), [`ActorPolicyRequirementGuard`](../../src/EstateDataCollection.Application/Security/Guards/ActorPolicyRequirementGuard.cs) (`Priority = 10`), [`SchemaAccessSecurityGuard`](../../src/EstateDataCollection.Application/Security/Guards/SchemaAccessSecurityGuard.cs) (`Priority = 20`, via [`SecurityGuardBase<TTarget>`](../../src/EstateDataCollection.Application/Security/Guards/SecurityGuardBase.cs)), and [`SubmissionAccessSecurityGuard`](../../src/EstateDataCollection.Application/Security/Guards/SubmissionAccessSecurityGuard.cs) (`Priority = 30`, verifying route-cluster `ContractGroup` match and policy authorisation).
   - [`ExecutionScope.GetOrLoadAsync`](../../src/EstateDataCollection.Application/Execution/ExecutionScope.cs) (generic `<T>` plus `SubmissionSession` overload) loads and caches the target entity on `ExecutionScope.Current` during the guard phase so the inner use case reuses it with **zero duplicate Blob Storage reads** and **zero duplicate `GetSession` trace steps**, while falling through transparently in direct unit tests.

5. **Automated Workflow `CanRun` Security Gate (`IGuardedWorkflowStep` & `IWorkflowSecurityEvaluator`):**
   - [`IGuardedWorkflowStep`](../../src/EstateDataCollection.Application/Workflow/Engine/Interfaces/IGuardedWorkflowStep.cs) (implemented by [`WorkflowStepBase`](../../src/EstateDataCollection.Application/Workflow/Engine/WorkflowStepBase.cs) and kept separate from `IWorkflowStep` so existing step mocks remain unaffected) separates two behaviours:
     - **Applicability skip (`SupportedActorTypes`):** if the authenticated caller's `ActorType` is not listed, `CanRun` returns `StepRunDecision.Disabled` and the pipeline continues cleanly.
     - **Hard fail-closed denial (`RequiredActorTypes`, `RequiredActorPolicies`, `[RequireActorTypes]`, `[RequireActorPolicies]`, `RequiresSubmissionAuthorisation`, `EvaluateSecurityAsync`, plus `WorkflowDefinition.RequiredActorTypes`/`RequiredActorPolicies`):** evaluated by [`WorkflowSecurityEvaluator`](../../src/EstateDataCollection.Application/Workflow/Engine/Resolvers/WorkflowSecurityEvaluator.cs) during `WorkflowRunner`'s `CanRun` gate; returns `StepRunDecision.Deny(Error)` which halts pipeline execution with `WorkflowFailedInfo` and a `403` audit outcome.
   - `PipelineDispatcher` automatically attaches `ActorContextItem` and any cached `SubmissionSessionContextItem` to `WorkflowContext`.

6. **Multi-Connector CDE Routing (`ICdeViewConnector` / `CompositeCdeViewProvider`) & `identifier-access-check`:**
   - [`ICdeViewConnector`](../../src/EstateDataCollection.Application/Abstraction/Cde/ICdeViewConnector.cs) enables multiple named CDE backends behind a single `ICdeViewProvider` via [`CompositeCdeViewProvider`](../../src/EstateDataCollection.Infrastructure/Workflow/Cde/CompositeCdeViewProvider.cs) (`CdeView:Provider = Composite`, or automatically when `CdeView:ViewRoutes` is populated). Resolution order: explicit URI scheme prefix (`blob-static://...`) or `CdeViewQueryRequest.Connector` → longest-match `CdeView:ViewRoutes` pattern → `CdeView:DefaultConnector` → `CanHandle` fallback.
   - [`BlobStaticCdeViewProvider`](../../src/EstateDataCollection.Infrastructure/Workflow/Cde/BlobStaticCdeViewProvider.cs) implements `ICdeViewConnector` as `"blob-static"`, enabling hosted CSV views in `cde-views` today while future live connectors (e.g. Databricks) plug in side-by-side with zero contract or step changes.
   - [`IdentifierAccessCheckWorkflowStep`](../../src/EstateDataCollection.Application/Workflow/Steps/IdentifierAccessCheckWorkflowStep.cs) (`identifier-access-check`, `PlatformGoverned`, `DefaultEnabled = false`, wired immediately after `identifier-extraction` in all 4 submission/verification pipelines) verifies that the authenticated organisation is allocated the extracted identifier (e.g. URN) against `OrganisationEnvelope.AllowedEstablishmentIdentifiers` and/or a configured CDE view (`CdeView:IdentifierAccessCheck` or per-schema `workflow.steps.identifier-access-check.settings`), short-circuiting on the first matching streamed row and failing closed (`403 Organisation.EstablishmentNotAllowed`, or `503` when view unavailable under default `OnUnavailable = Fail`).
   - Both `identifier-access-check` and `cde-view-enrichment` support `$actor.orgKey`, `$actor.actorId`, and `$actor.type` filter tokens alongside `$identifier.value` and `$identifier.type`.

### Consequences

* Good, because Public use cases contain zero manual ownership checks and zero `IActorContext` security boilerplate, while architectural tests ([`PublicSecurityArchitectureTests`](../../test/EstateDataCollection.Tests.Unit/Security/PublicSecurityArchitectureTests.cs)) guarantee no protected Public submission/schema-creation endpoint can bypass `IGuardedRequest`.
* Good, because `IGuardedRequest` + `SecurityGuardTarget` + `SecurityResource` stay completely decoupled from any single route name, making future clustered routes (`submission`, `batch`, `tqm-results`) and future actor types (`Trust`, `QA Reviewer`) additive rather than invasive.
* Good, because `ExecutionScope.GetOrLoadAsync` guarantees a single Blob Storage read per request across security guard and use case.
* Good, because hosted CSV allocation views work immediately via `blob-static` and can migrate view-by-view to live CDE connectors via `CdeView:ViewRoutes` without modifying schemas or workflow steps.
* Neutral, because `Security:PublicAuth:DefaultActorType` defaults to `ActorType.Surveyor` for backwards-compatible migration; operators wanting strict pre-registration enforcement should set it to `Unknown` once organisation envelopes or identity claims are provisioned.

### Confirmation

Compliance is confirmed via:
- Unit tests in [`ActorIdentityAndPolicyTests.cs`](../../test/EstateDataCollection.Tests.Unit/Security/ActorIdentityAndPolicyTests.cs), [`SecurityGuardDecoratorAndWorkflowCanRunTests.cs`](../../test/EstateDataCollection.Tests.Unit/Security/SecurityGuardDecoratorAndWorkflowCanRunTests.cs), [`IdentifierAccessCheckAndCdeConnectorsTests.cs`](../../test/EstateDataCollection.Tests.Unit/Security/IdentifierAccessCheckAndCdeConnectorsTests.cs), [`PublicSecurityArchitectureTests.cs`](../../test/EstateDataCollection.Tests.Unit/Security/PublicSecurityArchitectureTests.cs), and [`ActorEnvelopeAndTenantIsolationTests.cs`](../../test/EstateDataCollection.Tests.Unit/Organisations/ActorEnvelopeAndTenantIsolationTests.cs).
- Architecture and auth pipeline integration tests in [`FunctionEndpointAndEventArchitectureTests.cs`](../../test/EstateDataCollection.Tests.Integration/FunctionEndpointAndEventArchitectureTests.cs) (`ValidateOnBuild = true`, `ValidateScopes = true`), [`AuthPipelineIntegrationTests.cs`](../../test/EstateDataCollection.Tests.Integration/AuthPipelineIntegrationTests.cs), and [`BlobOrganisationEnvelopeStoreAndIsolationIntegrationTests.cs`](../../test/EstateDataCollection.Tests.Integration/Organisations/BlobOrganisationEnvelopeStoreAndIsolationIntegrationTests.cs).

## More Information

Related ADRs:
* [ADR 0011: Architectural Marker Interfaces and Assembly-Anchored Scrutor Scanning](0011-architectural-marker-interfaces-and-assembly-scanning.md)
* [ADR 0025: Fail-Closed Authentication Hardening, Entra ID / Easy Auth Boundaries, Local Emulation, and Actor Context](0025-authentication-hardening-easyauth-and-actor-context.md)
* [ADR 0027: Decorator-Based Submission Execution Audit Trail in Blob Storage](0027-decorator-based-submission-audit-trail.md)
* [ADR 0028: Standardised `WorkflowStepBase`, Runner Factory, Typed Context Items, Runtime Addresses, and Layered Default-Off Switches](0028-standardised-workflow-step-base-runner-factory-and-context-items.md)
* [ADR 0029: Contract Group Namespacing, SemVer Schema Update Policies, and Profile-Driven Contract Analysis](0029-contract-groups-semver-update-policies-and-analyser-profiles.md)
* [ADR 0030: Medal-Agnostic `ICdeViewProvider` Streaming Datasets and Pure Null Object Providers](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)
* [ADR 0032: Workflow Step Governance Tiers, Monotonic Policy Ceilings, and Dual-Gate Static/Runtime Enforcement](0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md)
