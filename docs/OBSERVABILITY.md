# Observability, Logging & Host Middleware

The solution implements zero-allocation structured logging using compile-time `[LoggerMessage]` source generators, OpenTelemetry telemetry export, and a layered Functions middleware pipeline ([ADR 0005](decisions/0005-source-generated-instrumentation-and-opentelemetry.md), [ADR 0015](decisions/0015-calendar-versioning-calver-and-log-enrichment.md), [ADR 0025](decisions/0025-authentication-hardening-easyauth-and-actor-context.md)).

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
  - [`ActorContextMiddleware`](../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs) — FaUAPI / OAuth actor extraction and fail-closed enforcement.
- **Admin host (`EstateDataCollection.AzureFunctions.Admin`):**
  - [`AdminSecurityHeadersMiddleware`](../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminSecurityHeadersMiddleware.cs) — CSP, `nosniff`, and Same-Origin CSRF guard on `/manage/*`.
  - [`JwtAuthMiddleware`](../src/EstateDataCollection.Common.Web/Middleware/JwtAuthMiddleware.cs) — Bearer JWT validation for `/api/*` automation calls.
  - [`AdminAuthMiddleware`](../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs) — App Service Easy Auth principal parsing, tenant allow-list, Entra role/group enforcement, and fail-closed HTTP 503 handling.
