---
status: "accepted"
sub-status: "implemented"
date: 2026-12-10
decision-makers: ["Chris Kelly"]
---

# 25. Fail-Closed Authentication Hardening, Entra ID / Easy Auth Boundaries, Local Emulation, and Actor Context

## Context and Problem Statement

EDC exposes two separately deployed Azure Functions hosts with distinct callers and threat models:
1. **Admin Function App (`EstateDataCollection.AzureFunctions.Admin`)**: serves both an interactive GOV.UK SSR portal (`/manage/*`) for DfE operators and privileged schema-management automation APIs (`/api/*`).
2. **Public Function App (`EstateDataCollection.AzureFunctions.Public`)**: receives survey submissions from external surveying organisations through DfE Find and Use an API (FaUAPI / APIM) using subscription keys, OAuth 2.0 Bearer tokens, or both.

Relying solely on perimeter/host keys without worker-level enforcement leaves tenant/role authorisation, actor attribution in audit trails, CSRF protection on browser POSTs, and misconfiguration detection fragile. Conversely, crashing the Functions host on startup when auth settings are incomplete prevents Azure Functions trigger synchronisation and blocks anonymous health/OpenAPI routes. Furthermore, disabling auth entirely during local development hides Easy Auth login/logout, role-gating, and access-denied bugs until deployment.

How should authentication, authorisation, actor attribution, browser security headers, and local authentication testing be architected across the Admin and Public hosts?

## Decision Drivers

* **Fail-Closed by Default in Hosted Environments:** Non-Development/Testing environments must never silently accept unauthenticated or misconfigured requests, while still allowing Azure Functions deployment and trigger sync (`ValidateOnStart => false`).
* **Clear Separation of Human Operator vs Machine Automation Flows:** Admin browser users authenticate via Azure App Service Easy Auth (Microsoft Entra ID), while `/api/*` automation callers use Entra ID OAuth 2.0 Bearer JWTs (alongside Functions host keys), and Public API callers use FaUAPI subscription credentials and/or OAuth 2.0 Bearer JWTs.
* **Attribute-Driven Route Protection:** Endpoints should be protected by default (`EndpointAuthMetadata.DefaultProtected`) and explicitly declare `[AllowAnonymous]` or `[RequireRoles(...)]` with logical role keys mapped to Entra ID App Roles or Security Groups.
* **End-to-End Actor Attribution:** Every authenticated request must populate a scoped identity (`IUserContext` on Admin, `IActorContext` on Public) that flows automatically into OpenTelemetry spans, structured logs, and immutable submission audit records.
* **High-Fidelity Local Development:** Developers must be able to exercise real Easy Auth redirects, claims, roles, sign-out, and access-denied flows locally without an Azure tenant.

## Considered Options

* **Option 1: Attribute-Driven Fail-Closed Worker Middleware (`AdminAuthMiddleware` & `ActorContextMiddleware`) + Scoped Identity Contexts + Browser CSRF/Security Headers + Local Easy Auth Emulator**
* **Option 2: Perimeter-Only Authentication (APIM / Easy Auth / Function Keys Only, No Worker Middleware)**
* **Option 3: Fail-Fast Startup Crashes (`ValidateOnStart => true`) with Disabled Auth Locally**

## Decision Outcome

Chosen option: **"Option 1: Attribute-Driven Fail-Closed Worker Middleware + Scoped Identity Contexts + Browser CSRF/Security Headers + Local Easy Auth Emulator"**:

1. **Runtime Fail-Closed Validation Without Breaking Deployments:**
   - Both [`AdminAuthOptions`](../../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs) (`Security:AdminAuth`) and [`PublicAuthOptions`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs) (`Security:PublicAuth`) set `ValidateOnStart => false` so Azure Functions deployments, trigger sync, and `[AllowAnonymous]` health/OpenAPI routes remain operational even before secrets are provisioned.
   - At request time, `IRuntimeOptionsValidator<T>` (`AdminAuthOptionsValidator` / `PublicAuthOptionsValidator`) validates configuration on every protected route; misconfiguration (e.g. `Disabled` mode outside `Development`/`Testing`, missing `AllowedTenantIds`, missing `WEBSITE_AUTH_ENABLED=True`, or incomplete JWT config) **fails closed with HTTP `503 Service Unavailable`** (HTML error view for `/manage/*`, RFC 7807 `application/problem+json` for `/api/*`).
2. **Admin Host Enforcement (`AdminAuthMiddleware` & `AdminSecurityHeadersMiddleware`):**
   - [`AdminAuthMiddleware`](../../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs) enforces [`AdminAuthMode`](../../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthMode.cs) (`Disabled` for Dev/Test only, `EasyAuth` for hosted environments), verifies Entra ID tenant (`tid` against `AllowedTenantIds`), parses forwarded `X-MS-CLIENT-PRINCIPAL` headers via [`EasyAuthPrincipalParser`](../../src/EstateDataCollection.AzureFunctions.Admin/Security/EasyAuthPrincipalParser.cs) for `/manage/*`, validates Entra Bearer JWTs via [`AdminJwtAuthPolicy`](../../src/EstateDataCollection.AzureFunctions.Admin/Security/AdminJwtAuthPolicy.cs) for `/api/*`, and evaluates logical `[RequireRoles]` mappings (`Operator`, `Automation`) failing closed on empty role mappings.
   - Interactive unauthenticated `GET`/`HEAD` requests redirect to `/.auth/login/aad`; authenticated users lacking required roles render the GOV.UK `AccessDeniedPage`; sign-out routes through `/.auth/logout` and `SignedOutPage`.
   - [`AdminSecurityHeadersMiddleware`](../../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminSecurityHeadersMiddleware.cs) applies baseline defensive headers (`Content-Security-Policy`, `X-Content-Type-Options: nosniff`, `Referrer-Policy`, `frame-ancestors 'none'`) and enforces Same-Origin (`Origin` / `Referer` / `Sec-Fetch-Site`) CSRF checks on unsafe `/manage/*` HTTP methods when auth is enabled.
   - Populates scoped `IUserContext` (used for schema sign-off attribution, UI chrome, and telemetry).
3. **Public Host Enforcement (`ActorContextMiddleware`):**
   - [`ActorContextMiddleware`](../../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs) supports explicit [`PublicAuthMode`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthMode.cs) modes (`Disabled`, `GatewaySubscriptionKey`, `OAuth2`, `SubscriptionKeyOrOAuth2`, `OAuth2AndSubscriptionKey`) via `FaUApiActorResolver`.
   - Disallows `?subscription-key=` query-string credentials by default outside `Development`/`Testing` to prevent secret leakage in access logs.
   - Populates scoped `IActorContext` and enriches active OpenTelemetry spans (`actor.id`, `actor.auth_type`, `actor.auth_mechanic`, `actor.subscription_id`) and submission audit trails.
4. **Local Easy Auth / Entra ID Emulation (`tools/easyauth-emulator`):**
   - A lightweight reverse-proxy emulator ([`tools/easyauth-emulator/server.mjs`](../../tools/easyauth-emulator/server.mjs), wired into [`docker-compose.yml`](../../docker-compose.yml)) mimics Azure App Service Easy Auth (`/.auth/login/aad`, `/.auth/logout`, `X-MS-CLIENT-PRINCIPAL` injection, persona/role switching) so developers can run `AdminAuthMode.EasyAuth` end-to-end locally with `AllowSyntheticEasyAuthHeaders = true` (explicitly blocked in non-Development/Testing environments).

### Consequences

* Good, because protected Admin and Public routes fail closed with explicit `503` / `401` / `403` diagnostics if misconfigured or unauthorised, while never breaking Azure Functions host startup or trigger sync.
* Good, because `IActorContext` and `IUserContext` provide uniform, testable attribution across logs, OpenTelemetry traces, schema sign-offs, and submission audit entries.
* Good, because developers can validate real Easy Auth login, logout, CSRF, and role-denial paths locally before deploying to Azure.
* Bad, because auth options and validators introduce configuration surface area across both hosts that must be carefully aligned with Azure Bicep/App Settings (`WEBSITE_AUTH_ENABLED`, `AllowedTenantIds`, `RoleMappings`, `AutomationJwt`).

### Confirmation

Compliance is confirmed via:
- Unit tests covering `AdminAuthMiddleware`, `AdminAuthOptionsValidator`, `AdminSecurityHeadersMiddleware`, `EasyAuthPrincipalParser`, `ActorContextMiddleware`, and `PublicAuthOptionsValidator`.
- Integration and local smoke testing against `tools/easyauth-emulator` via `docker-compose.yml`.
- Endpoint inspection confirming only explicitly intended routes (health, OpenAPI, static assets, signed-out) carry `[AllowAnonymous]`.

## More Information

Artifacts:
* [`src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs)
* [`src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminSecurityHeadersMiddleware.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminSecurityHeadersMiddleware.cs)
* [`src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs)
* [`src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs)
* [`src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs)
* [`tools/easyauth-emulator/server.mjs`](../../tools/easyauth-emulator/server.mjs)

Related ADRs:
* [ADR 0005: Source-Generated Instrumentation and OpenTelemetry](0005-source-generated-instrumentation-and-opentelemetry.md)
* [ADR 0007: Centralised Configuration and Strongly-Typed Options](0007-centralised-configuration-and-strongly-typed-options.md)
* [ADR 0017: Server-Side Rendered Admin Portal and Consolidated Admin Host Boundary](0017-ssr-admin-portal-and-proxy-boundary.md)
* [ADR 0027: Decorator-Based Submission Audit Trail in Blob Storage](0027-decorator-based-submission-audit-trail.md)
