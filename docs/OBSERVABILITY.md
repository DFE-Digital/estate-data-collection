# Observability, Logging & Host Middleware

The solution implements zero-allocation structured logging using compile-time `[LoggerMessage]` source generators, OpenTelemetry telemetry export, and a layered Functions middleware and use-case decorator pipeline ([ADR 0005](decisions/0005-source-generated-instrumentation-and-opentelemetry.md), [ADR 0015](decisions/0015-calendar-versioning-calver-and-log-enrichment.md), [ADR 0025](decisions/0025-authentication-hardening-easyauth-and-actor-context.md), [ADR 0027](decisions/0027-decorator-based-submission-audit-trail.md), [ADR 0034](decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)).

---

## Telemetry & Logging Pipeline

```mermaid
flowchart TD
    App["Application Use Cases"] -- "Typed Calls" --> IInst["IInstrumentation Classes"]
    Infra["Infrastructure Adapters"] -- "Typed Calls" --> IInst
    Routes["Function HTTP &amp; Event Routes"] -- "Typed Calls" --> IInst

    IInst -- "LoggerMessage Source Generator" --> MSLog["Microsoft.Extensions.Logging"]

    MSLog --> Console["Console / Terminal Stream"]
    MSLog --> OTEL["OpenTelemetry SDK"]
    MSLog --> AppInsights["Application Insights Worker Service"]

    OTEL -- "Traces &amp; Metrics" --> AzureMon["Azure Monitor / App Insights"]
    OTEL -- "OTLP Exporter" --> Aspire["OTLP Collector / Aspire Dashboard"]
```

---

## 1. `IInstrumentation` Pattern

- **Marker Interface:** All instrumentation classes implement `IInstrumentation` (`EstateDataCollection.Common.Markers.IInstrumentation`) and are registered automatically via Scrutor ([ADR 0011](decisions/0011-architectural-marker-interfaces-and-assembly-scanning.md)).
- **Zero-Allocation Logging:** Covers:
  - **Use Cases:** `VerifySchema`, `SubmitSchema`, `ScheduleSchema`, `IngestDraftSchema`, `UpdateSchemaTests`, `RunSchemaTests`, `CreateSubmission`, `UpdateSubmission`, `FinaliseSubmission`.
  - **Infrastructure:** `BlobSchemaRegistry`, `BlobSubmissionInfrastructure`, `BlobSubmissionAuditStore`, `BlobSubmissionQueryRepository`, `JsonSchemaNetValidator`, `OdcsContractParser`, `QualityRuleCoordinator`.
  - **Shared HTTP Endpoints:** `FunctionEndpointInstrumentation`.

---

## 2. Shared Web Host Setup (`EstateDataCollection.Common.Web`)

- [`DependencyInjection.AddLogging`](../src/EstateDataCollection.Common.Web/DependencyInjection.cs#L59-L73) configures console logging (`Information`) and optionally binds Azure App Configuration.
- [`DependencyInjection.UseFunctionsMiddleware`](../src/EstateDataCollection.Common.Web/DependencyInjection.cs#L20-L26) registers:
  - `RequestSizeLimitMiddleware`
  - `GlobalExceptionMiddleware`
  - `VersionLoggingMiddleware` (stamping CalVer `service.version` onto request log scopes and traces)

---

## 3. Host-Specific Security & Auth Middleware

Each Functions host layers its authentication and security middleware on top of the shared pipeline:

- **Public host (`EstateDataCollection.AzureFunctions.Public`):**
  - [`JwtAuthMiddleware`](../src/EstateDataCollection.Common.Web/Middleware/JwtAuthMiddleware.cs) — OIDC/JWKS Bearer JWT validation, plus best-effort non-blocking identity inspection on `[AllowAnonymous]` routes such as `/api/about`.
  - [`ActorContextMiddleware`](../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs) — resolves callers via pluggable `IActorIdentityProvider` implementations (`OAuth2`, `FaUApiSubscriptionKey`), resolves canonical `ActorEnvelope` (`IActorEnvelopeResolver`) and governing `IActorPolicy` (`IActorPolicyResolver`, fail-closed `NullActorPolicy`), enforces endpoint `[RequireActorTypes]` / `[RequireActorPolicies]` and organisation status (`Active` vs `Suspended`/`Revoked`), and stamps OpenTelemetry span tags (`actor.id`, `actor.auth_type`, `actor.auth_provider`, `actor.auth_mechanic`, `actor.subscription_id`, `actor.type`, `actor.policy`, `actor.org_key`, `actor.org_status`, `actor.org_resolution_source`).
- **Admin host (`EstateDataCollection.AzureFunctions.Admin`):**
  - [`AdminSecurityHeadersMiddleware`](../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminSecurityHeadersMiddleware.cs) — CSP, `nosniff`, and Same-Origin CSRF guard on `/manage/*`.
  - [`JwtAuthMiddleware`](../src/EstateDataCollection.Common.Web/Middleware/JwtAuthMiddleware.cs) — Bearer JWT validation for `/api/*` automation calls.
  - [`AdminAuthMiddleware`](../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs) — App Service Easy Auth principal parsing, tenant allow-list, Entra role/group enforcement, and fail-closed HTTP 503 handling.

---

## 4. Ambient `ExecutionScope` & Automated Security Decorators

- **`ExecutionScopeDecorator<TResult, TRequest>` → `SecurityGuardDecorator<TResult, TRequest>` → UseCase:** Scrutor wraps every `IUseCase<TResult, TRequest>` in `SecurityGuardDecorator` (inner) and `ExecutionScopeDecorator` (outer) so pre-execution security rejections (`403`) on any `IGuardedRequest` are automatically captured in OpenTelemetry spans and persisted as `Rejected` submission audit entries.
- **Single-Read Scope Caching (`ExecutionScope.GetOrLoadAsync`):** `SubmissionAccessSecurityGuard` loads and caches `SubmissionSession` onto `ExecutionScope.Current` via `ExecutionScope.GetOrLoadAsync(...)` (recording a single `GetSession` trace step and Blob read), which the inner UseCase reuses without duplicating storage reads or audit trace entries.

---

## 5. Read-Only Admin Operational Dashboards (`AzureFunctions.Admin`)

All operational monitoring pages require `[RequireRoles(AdminRoleKeys.Operator)]` and read exclusively from Core Storage (zero Landing Storage configuration, RBAC, or binary downloads):

- **Security Alerts (`GET /manage/alerts`, `GET /manage/alerts/{orgKey}`):** Backed by `GetSecurityAlertsUseCase` (`IOrganisationSecurityFlagStore.ListSummariesAsync` / `ListFlagsAsync` joined with `IOrganisationEnvelopeStore`). Surfaces flagged organisation KPIs, O(1) `summary.json` rollups, per-organisation malware incident drill-downs with copyable Defender correlation IDs, links into `/manage/submissions/{id}#submission-files`, and non-clickable quarantine blob path references.
- **Workflow Bookmarks (`GET /manage/workflow/bookmarks`):** Backed by `GetWorkflowBookmarksUseCase` (`IWorkflowBookmarkStore.ListAsync`). Surfaces KPI status counts (`Suspended`, `Overdue`, `TimedOut`, `Failed`, `Cancelled`, `Resumed`), pipeline/status/overdue/search filtering, elapsed wait durations, `FailureSummary`, links into `/manage/submissions/{id}#submission-files`, and copyable W3C `OriginTraceId` / `ResumedTraceId` values for Application Insights trace correlation.
- **Submissions Organisation Visibility (`GET /manage/submissions`, `GET /manage/submissions/{id}`):** Supports filtering by `?orgKey=...` and cross-linking between submissions and `/manage/alerts/{orgKey}`.
