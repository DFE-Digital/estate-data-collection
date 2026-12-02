# Surveyor Organisation Envelopes, HybridCache & Session Ownership Plan

> **Scope:** Introduce a central, Blob-backed **Surveyor Organisation (SO) Envelope** registry with canonical `OrganisationId` (`Guid`), lock-free JIT provisioning, `HybridCache`-backed credential resolution, Public submission session ownership enforcement (closing Security Audit #3 / cross-SO IDOR), and Admin UI management (`/manage/organisations`).
> **Prerequisite:** Completion of [`auth_hardening_plan.md`](./auth_hardening_plan.md) (Phases 1–3 + security audit fixes).
> **Explicit non-goals (separate work):** Automated FaUAPI subscription key creation/rotation via `eapim-platform-api`, or replacing Entra ID as the identity provider.

---

## 1. Problem Statement & Goals

With [`auth_hardening_plan.md`](./auth_hardening_plan.md) complete, callers are cryptographically authenticated via FaUAPI Subscription Keys and/or Microsoft Entra ID OAuth 2.0 Bearer JWTs. Two architectural gaps remain:

1. **No canonical Submitting Organisation identity:** Today, an SO's `ActorId` is tied directly to whichever auth mechanic was used (`X-FaUAPI-Subscription-Id`, `fauapi-key:<hash>`, or OAuth `azp`/`oid`). Friendly names rely on static config maps (`ActorNameMap` / `SubscriptionKeySurveyorMap`), and migrating an SO from Subscription Key to OAuth 2.0 changes its `ActorId`.
2. **No submission session ownership check (Audit #3 — OWASP API1:2023 BOLA/IDOR):** [`SubmissionSession`](../../src/EstateDataCollection.Domain/Submission/SubmissionSession.cs) does not record which SO created the session. Although `SubmissionId` is a UUIDv7, any leaked `submissionId` allows another authenticated SO to read status, overwrite drafts, check, or finalise that submission.

### Design Goals
- **Zero-config onboarding:** New SOs provisioned in FaUAPI/Entra are registered automatically on their first authenticated call — no app settings edits or redeployments required.
- **Auth-mechanic independence:** One canonical `OrganisationId` (`Guid`) owns all of an SO's credentials (`SubscriptionId`, `OAuthClientId`, future auth types) and all of its `SubmissionSession`s.
- **Lock-free Blob persistence + `HybridCache`:** Zero Blob leases, zero deadlocks, built-in stampede protection on cold workers, and a zero-refactor upgrade path to Redis (L2) later.
- **Security-first linking:** Never auto-link or merge organisations on mutable display names (`Name`); link automatically **only** on cryptographically/gateway-verified credential IDs present together, or via explicit Admin operator action.

---

## 2. Target Architecture Overview

```mermaid
flowchart LR
    Consumer["Surveyor / Consumer App"] -->|"Sub Key and/or OAuth2 Bearer"| FaUAPI["DfE FaUAPI (APIM)"]
    FaUAPI --> PubJwt["JwtAuthMiddleware"]
    PubJwt --> ActorMw["ActorContextMiddleware"]
    ActorMw --> OrgResolver["ISurveyorOrganisationResolver (HybridCache L1 -> optional Redis L2)"]
    OrgResolver -->|"Cache miss / JIT create (If-None-Match: *)"| OrgBlob["Blob Storage: organisations container"]
    ActorMw -->|"Populates IActorContext (OrganisationId, Name, AuthMechanic)"| UseCases["Submission Use Cases + Ownership Guard"]
    UseCases -->|"Stamps & verifies OwnerOrganisationId"| SubBlob["Blob Storage: payloads container"]

    Operator["DfE Admin Operator (/manage/organisations)"] --> AdminUi["Admin UI (Easy Auth + CSRF)"]
    AdminUi -->|"Rename / Link Credential / Merge / Suspend"| OrgStore["ISurveyorOrganisationStore"]
    OrgStore --> OrgBlob
    OrgStore -->|"RemoveByTagAsync('org:{guid}')"| OrgResolver
```

---

## 3. Domain Model & Lock-Free Blob Storage Design

### 3.1 Domain Models (`EstateDataCollection.Domain/Organisations/`)

- **`SurveyorOrganisation` (Envelope):**
  - `Guid OrganisationId` (`Guid.CreateVersion7()`)
  - `string DisplayName` (human-readable label — display only, **never** used for identity matching)
  - `OrganisationStatus Status` (`Active`, `Suspended`, `Merged`)
  - `Guid? MergedIntoOrganisationId` (non-null tombstone when merged into another canonical envelope, allowing transparent redirect of historical sessions and cached pointers)
  - `IReadOnlyList<OrganisationCredential> Credentials`
  - `DateTimeOffset CreatedAtUtc`
  - `DateTimeOffset UpdatedAtUtc`
  - `string? CreatedBy` / `string? UpdatedBy`
  - `string? ETag` (runtime concurrency token, ignored in JSON or tracked via repository wrapper)
- **`OrganisationCredential`:**
  - `OrganisationCredentialType Type` (`FaUApiSubscriptionId`, `OAuthClientId`, `SubscriptionKeyFingerprint`)
  - `string ExternalId` (e.g., `sub-acme-01`, Entra `azp` GUID, or `fauapi-key:<12hex>`)
  - `string? ObservedName` (last name seen from APIM `X-FaUAPI-Subscription-Name` or JWT `name` claim — informational only)
  - `DateTimeOffset LinkedAtUtc`
  - `string LinkedBy` (`"AutoProvisioned"`, `"DualModeAutoLinked"`, or DfE Admin operator email/oid)
- **`OrganisationCredentialPointer`:**
  - `Guid OrganisationId`
  - `OrganisationCredentialType CredentialType`
  - `string ExternalId`
  - `DateTimeOffset BoundAtUtc`

### 3.2 Blob Storage Layout (`Blob:Organisation`)

Store in a dedicated Blob container (`organisations`, configured via `BlobOrganisationRepositoryOptions`, matching [`BlobSubmissionRepositoryOptions`](../../src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionRepositoryOptions.cs)):

```text
organisations/
  envelopes/
    {organisationId}.json                        # Canonical SurveyorOrganisation envelope
  identities/
    {credentialType}/{sha256(externalId)}.json   # Deterministic pointer -> { organisationId }
```

> **Why SHA-256 hash the `externalId` in the pointer blob path?**
> Eliminates path-traversal, casing, length, and special-character issues across arbitrary APIM subscription IDs, GUIDs, or future certificate thumbprints while remaining 100% deterministic (`O(1)` direct GET).

### 3.3 Lock-Free Concurrency Protocol (No Folder Leases)

Azure Blob Storage has no folder locks, and Blob Leases (15–60s) risk stalling callers if a Function worker crashes mid-write. Instead, use atomic conditional uploads:

1. **Lookup path (99.9% of requests):**
   - Query `HybridCache` by key `so:cred:{type}:{hash}`.
   - On cache miss, perform a single direct Blob GET on `identities/{type}/{hash}.json`, then load `envelopes/{organisationId}.json` (following `MergedIntoOrganisationId` if merged, max depth 5 to guard against cycles).
2. **JIT auto-provisioning path (first-ever authenticated request from a new credential):**
   - Only runs **after** `JwtAuthMiddleware` and credential extraction succeed — unauthenticated or rejected requests never touch storage.
   - Generate a candidate `newOrgId = Guid.CreateVersion7()`.
   - Upload `envelopes/{newOrgId}.json` with `IfNoneMatch = ETag.All`.
   - Upload `identities/{type}/{hash}.json` pointing to `newOrgId` with **`IfNoneMatch = ETag.All`**.
   - **If 20 parallel requests race on day 1:**
     - Exactly **1** pointer upload succeeds (`201 Created`).
     - The other 19 immediately receive `409 BlobAlreadyExists` / `412 PreconditionFailed`, delete their unused candidate `envelopes/{orphanId}.json` (best-effort), and re-read the winning `identities/{type}/{hash}.json`.
   - Zero leases, zero retry-spin loops, guaranteed convergence to a single `OrganisationId`.
3. **Envelope mutations (Admin rename / link / suspend / merge):**
   - Read envelope + its Azure Blob `ETag`.
   - Write updated envelope with `BlobRequestConditions { IfMatch = etag }`; on `412`, reload and retry up to 3 times.

### 3.4 Automatic Credential Linking Rules (Security-Strict)

| Scenario | Automatic Action | Rationale |
| :--- | :--- | :--- |
| Request has **only** `SubscriptionId` (new) | Create new SO envelope + pointer `identities/sub/{hash}` | Normal first-time onboarding |
| Request has **only** validated OAuth `azp` (new) | Create new SO envelope + pointer `identities/oauth/{hash}` | Normal OAuth-first onboarding |
| Request has **both** validated OAuth `azp` **and** trusted APIM `SubscriptionId`, where `SubscriptionId` already maps to `Org A` and `azp` is unbound | **Auto-link** `identities/oauth/{azpHash}` → `Org A` and append credential to `Org A`'s envelope (`LinkedBy = "DualModeAutoLinked"`) | Both credentials were cryptographically/gateway verified on the same request — seamless Subscription Key → OAuth migration |
| Request has both `azp` → `Org B` and `SubscriptionId` → `Org A` (conflict) | **Do not auto-merge.** Use OAuth `Org B` (OAuth-first priority) and log a warning for Admin review | Prevents accidental cross-org merging if credentials were misconfigured |
| Two separate requests share the same `DisplayName` / `SubscriptionName` | **Never auto-link.** Create/keep separate envelopes; Admin UI may surface a "Possible duplicate name" hint for manual review | Display names are mutable and non-unique; auto-linking by name would enable account takeover |

---

## 4. Caching Architecture (`HybridCache`)

### 4.1 Package & Registration
- Add `Microsoft.Extensions.Caching.Hybrid` to [`Directory.Packages.props`](../../Directory.Packages.props) and [`EstateDataCollection.Infrastructure.csproj`](../../src/EstateDataCollection.Infrastructure/EstateDataCollection.Infrastructure.csproj).
- Register `services.AddHybridCache(...)` in [`Infrastructure/DependencyInjection.cs`](../../src/EstateDataCollection.Infrastructure/DependencyInjection.cs):
  - `DefaultEntryOptions.LocalCacheExpiration = TimeSpan.FromMinutes(2)` (modest L1 TTL so Admin suspend/merge updates propagate promptly across Public Function workers even before L2 Redis is added).
  - `DefaultEntryOptions.Expiration = TimeSpan.FromMinutes(10)` (used once an L2 `IDistributedCache` such as Azure Cache for Redis is registered).
- Mark cached DTOs (`ResolvedOrganisation`) with `[ImmutableObject(true)]` so `HybridCache` skips defensive deserialisation clones on L1 hits.

### 4.2 Stampede Protection & Tag Invalidation
- All credential lookups go through `HybridCache.GetOrCreateAsync(cacheKey, ..., tags: [$"org:{orgId}"])`:
  - Concurrent cache misses on the same worker coalesce into **one** Blob read/provision operation.
  - Transient Blob Storage exceptions propagate without being cached (no negative-result caching).
- Admin mutations (`Rename`, `LinkCredential`, `Suspend`, `Reactivate`, `Merge`) call `HybridCache.RemoveByTagAsync($"org:{orgId}")` (plus remove affected credential keys).

### 4.3 Future L2 (Redis) Upgrade Path
- Today: L1-only (`IMemoryCache` under the hood) — zero new Azure infrastructure.
- Future: Register `AddStackExchangeRedisCache(...)` when scaling out or requiring sub-second cross-app suspension; zero code changes in `ISurveyorOrganisationResolver` or `BlobSurveyorOrganisationStore`.

---

## 5. `IActorContext`, `SubmissionSession` & Ownership Enforcement (Audit #3)

### 5.1 Extending [`IActorContext`](../../src/EstateDataCollection.Common/Security/IActorContext.cs)
Add canonical organisation properties while keeping existing properties backwards-compatible:

```csharp
Guid? OrganisationId { get; }
string? OrganisationName { get; }
```

- [`ActorContextMiddleware`](../../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs):
  1. Resolves raw auth credentials via [`FaUApiActorResolver`](../../src/EstateDataCollection.AzureFunctions.Public/Security/FaUApiActorResolver.cs) (unchanged).
  2. When authenticated (and `Mode != Disabled` — or optionally even in `Disabled` if credentials are present), calls `ISurveyorOrganisationResolver.ResolveOrProvisionAsync(...)`.
  3. If the resolved organisation's `Status == OrganisationStatus.Suspended`, immediately rejects with **`403 Forbidden`** (`Auth.OrganisationSuspended`, `application/problem+json`).
  4. Populates `ActorContext.OrganisationId` / `OrganisationName`, emits `actor.organisation_id` on `Activity.Current` and log scope, and persists it into [`SubmissionExecutionScope`](../../src/EstateDataCollection.Application/UseCases/Submissions/Audit/SubmissionExecutionScope.cs) audit entries.

### 5.2 Stamping & Checking Ownership on [`SubmissionSession`](../../src/EstateDataCollection.Domain/Submission/SubmissionSession.cs)
Add nullable, backwards-compatible ownership fields:

```csharp
public Guid? OwnerOrganisationId { get; init; }
public string? OwnerActorId { get; init; }
```

- **[`CreateSubmissionUseCase`](../../src/EstateDataCollection.Application/UseCases/Submissions/CreateSubmission/CreateSubmissionUseCase.cs):** Reads scoped `IActorContext` and stamps `OwnerOrganisationId` + `OwnerActorId` on `SubmissionSession.Create(...)`.
- **Shared `ISubmissionOwnershipGuard` (or helper on `ISubmissionEvaluationService`):** Invoked immediately after `infrastructure.GetSessionAsync(...)` in:
  - [`UpdateSubmissionUseCase`](../../src/EstateDataCollection.Application/UseCases/Submissions/UpdateSubmission/UpdateSubmissionUseCase.cs)
  - `GetSubmissionStatusUseCase`
  - `CheckSubmissionUseCase`
  - `FinaliseSubmissionUseCase`
- **Decision Matrix:**
  - `actorContext.IsAuthenticated == false` (`Disabled` local dev) → **Allow**.
  - `session.OwnerOrganisationId == null` (legacy pre-rollout session) → **Allow** while `Security:PublicAuth:AllowUnownedLegacySessions == true`; **Reject** once flipped to `false`.
  - `session.OwnerOrganisationId == actorContext.OrganisationId` → **Allow**.
  - `session.OwnerOrganisationId` was **merged into** `actorContext.OrganisationId` (checked via cached envelope/redirect lookup on mismatch only) → **Allow**.
  - Otherwise → log structured security warning (`CallerOrganisationId`, `OwnerOrganisationId`, `SubmissionId`), record denied audit telemetry, and return **`404 Not Found`** (`ErrorCodes.SubmissionNotFound`, anti-enumeration) — or `403 Forbidden` if preferred (see Section 8).
- **Admin UI unaffected:** Admin `/manage/submissions*` endpoints read blobs via `ISubmissionQueryRepository` under DfE operator `IUserContext`, not Public `IActorContext`.

---

## 6. Phased Implementation Plan

### Phase A — Domain, Lock-Free Blob Store & `HybridCache` Foundation
1. Add `Microsoft.Extensions.Caching.Hybrid` to [`Directory.Packages.props`](../../Directory.Packages.props) and `EstateDataCollection.Infrastructure.csproj`.
2. Add `SurveyorOrganisation`, `OrganisationCredential`, `OrganisationCredentialType`, `OrganisationStatus`, and `OrganisationCredentialPointer` under `EstateDataCollection.Domain/Organisations/`.
3. Add `ISurveyorOrganisationStore` & `ISurveyorOrganisationResolver` abstractions under `EstateDataCollection.Application/Abstraction/`.
4. Implement `BlobOrganisationRepositoryOptions` (`Blob:Organisation`), `BlobSurveyorOrganisationStore` (lock-free `If-None-Match: *` creation + ETag updates), and `CachedSurveyorOrganisationResolver` (backed by `HybridCache` + dual-mode auto-linking).
5. Unit tests (concurrency/race simulation on `409`/`412`, dual-mode auto-link, conflict non-merge, merge redirect chain, `HybridCache` stampede coalescing & tag eviction) + Azurite integration tests.

### Phase B — Public Middleware Integration & Session Ownership Enforcement (Closes Audit #3)
1. Add `OrganisationId` and `OrganisationName` to [`IActorContext`](../../src/EstateDataCollection.Common/Security/IActorContext.cs) & `ActorContext`.
2. Wire `ISurveyorOrganisationResolver` into [`ActorContextMiddleware`](../../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs), enforcing `Suspended` → `403` and emitting `actor.organisation_id` OTel/audit metadata.
3. Add `OwnerOrganisationId` + `OwnerActorId` to [`SubmissionSession`](../../src/EstateDataCollection.Domain/Submission/SubmissionSession.cs) and wire `ISubmissionOwnershipGuard` into all 5 submission use cases (`Create`, `Update`, `Status`, `Check`, `Finalise`).
4. Add `AllowUnownedLegacySessions` option to [`PublicAuthOptions`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs) (default `true` for initial rollout, configurable per environment).
5. Unit + full Public pipeline integration tests: same-SO access across Subscription Key → OAuth dual-mode auto-link, cross-SO IDOR rejection (`404`), suspended SO rejection (`403`), legacy `null`-owner session behaviour.

### Phase C — Admin UI (`/manage/organisations`) & Operational Controls
1. Add Admin UI routes under `/manage/organisations` (protected by `FunctionPageBase` → `[RequireRoles(AdminRoleKeys.Operator)]` + `AdminSecurityHeadersMiddleware` Same-Origin CSRF):
   - `GET /manage/organisations` — list SO envelopes (status, display name, linked credentials count, created/last-seen timestamps, optional "possible duplicate name" badge).
   - `GET /manage/organisations/{organisationId}` — detail view showing linked credentials (`SubscriptionId`, `OAuthClientId`), audit history, and link to filtered submissions.
   - `POST /manage/organisations/{organisationId}/rename` — update friendly display name.
   - `POST /manage/organisations/{organisationId}/credentials` — pre-link an Entra `azp` or APIM `SubscriptionId` (or unlink a revoked credential).
   - `POST /manage/organisations/{organisationId}/status` — suspend / reactivate an SO.
   - `POST /manage/organisations/{sourceId}/merge` — merge a duplicate envelope into a target canonical `OrganisationId` (re-points all `identities/*` blobs to `targetId`, appends credentials, marks `sourceId` as `Merged` with `MergedIntoOrganisationId = targetId`, evicts cache tags).
2. Enhance `/manage/submissions` and `/manage/submissions/{submissionId}` to display canonical `OrganisationName` (`OrganisationId`) and filter submissions by SO.

---

## 7. Migration Plan (From Current Auth Hardening to SO Envelopes)

Executing this cleanly with **zero downtime and zero disruption to in-flight submissions**:

### Step 1 — Infrastructure & Config Preparation
- **Azure Storage:** Provision the `organisations` container in the existing Storage Account (IaC / Bicep; auto-created in local Azurite/Development).
- **App Settings:** Add `Blob:Organisation:ContainerName=organisations` to both Public and Admin Function Apps (and update `local.settings.example.json` / `AzuriteFixture`).

### Step 2 — Seed Existing Friendly Names from `ActorNameMap` / `SubscriptionKeySurveyorMap`
- During initial deployment, if an SO authenticates with a credential present in [`PublicAuthOptions.ActorNameMap`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs#L156) or `SubscriptionKeySurveyorMap`, JIT provisioning seeds `SurveyorOrganisation.DisplayName` from that map automatically (falling back to `X-FaUAPI-Subscription-Name` or JWT `name`).
- No manual data entry is needed to preserve existing pilot surveyor names.

### Step 3 — Rolling Out Session Ownership Without Breaking Open Drafts
1. **Release 1 (Shadow / Soft-Enforce for Legacy Sessions):**
   - Deploy Phases A & B with `Security:PublicAuth:AllowUnownedLegacySessions = true`.
   - Every **new** submission created from this point forward is stamped with `OwnerOrganisationId` and strictly protected against cross-SO access immediately.
   - Any **pre-existing** open draft (`OwnerOrganisationId == null`) can still be updated and finalised without disruption.
2. **Optional Legacy Backfill (if long-lived drafts exist):**
   - Because [`BlobSubmissionAuditStore`](../../src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionAuditStore.cs) already persists `actor.actorId` and `actor.subscriptionId` inside `{submissionId}/audit/*.json`, an idempotent backfill utility (or Admin maintenance action) can scan open unfinalised sessions where `OwnerOrganisationId == null`, resolve the creator's `OrganisationId` from the `CreateSubmission` audit blob, and stamp `OwnerOrganisationId`.
3. **Release 2 (Strict Enforcement):**
   - Once all pre-rollout drafts are finalised (or backfilled), flip `Security:PublicAuth:AllowUnownedLegacySessions = false` in Production so even orphaned legacy sessions cannot be accessed cross-SO.

### Step 4 — Migrating SOs from Subscription Key → OAuth 2.0
Three supported paths, all preserving ownership of open drafts and submission history:
1. **Dual-mode auto-link (recommended, zero operator effort):** SO calls during `SubscriptionKeyOrOAuth2` sending both their existing Subscription Key + new Entra Bearer JWT → resolver verifies both and automatically attaches `OAuthClientId` to the existing SO envelope.
2. **Pre-link in Admin UI:** Before an SO switches straight to OAuth-only, a DfE operator pastes the SO's Entra `azp` client ID into `/manage/organisations/{id}` → first OAuth call immediately resolves to the existing envelope.
3. **Post-cutover merge in Admin UI:** If an SO switched cold and auto-provisioned a second envelope, an operator merges the duplicate into the original envelope in `/manage/organisations`; `identities/oauth/{hash}` is re-pointed and `MergedIntoOrganisationId` keeps all sessions owned by either GUID seamlessly accessible.

### Step 5 — Cleanup / Deprecation
- After one stable release cycle on SO envelopes, deprecate `Security:PublicAuth:ActorNameMap` and `SubscriptionKeySurveyorMap` (keep reading as seed fallback during transition, remove in a subsequent cleanup PR).

---

## 8. Open Decisions to Discuss Before Implementation

1. **Ownership mismatch HTTP status code:** Return **`404 Not Found`** (OWASP anti-enumeration default — hides whether a foreign `submissionId` exists) or **`403 Forbidden`**?
2. **Blob container topology:** Dedicated `organisations` container (cleanest RBAC/lifecycle separation) or a prefix inside an existing container?
3. **`HybridCache` scope:** Adopt `HybridCache` just for SO envelopes first, or also migrate the existing schema registry `IMemoryCache` usage to `HybridCache` for consistency?
4. **Scoped submission context:** Keep ownership validation in a lightweight `ISubmissionOwnershipGuard` alongside [`SubmissionExecutionScope`](../../src/EstateDataCollection.Application/UseCases/Submissions/Audit/SubmissionExecutionScope.cs), or unify them into a single `ISubmissionContext` abstraction?
5. **Audit #3 timing:** Ship the current Auth Hardening PR (`Phases 1–3`) first and implement this SO Envelopes plan as the next PR, or include a minimal Phase A+B before merging?
