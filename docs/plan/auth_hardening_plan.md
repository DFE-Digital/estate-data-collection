# Authentication Hardening & Dual Key/OAuth Implementation Plan

> **Scope:** Production-hardening the authentication, authorisation, and startup validation pipelines for [`EstateDataCollection.AzureFunctions.Public`](../../src/EstateDataCollection.AzureFunctions.Public/EstateDataCollection.AzureFunctions.Public.csproj) and [`EstateDataCollection.AzureFunctions.Admin`](../../src/EstateDataCollection.AzureFunctions.Admin/EstateDataCollection.AzureFunctions.Admin.csproj).
> **Explicitly deferred:** Submitting Organisation (SO) key management UI and FaUAPI Platform subscription API automation (`APISubscriptionTask` / `eapim-platform-api`).
> **IaC ownership:** Application code, host middleware, config validation, and example APIM policy updates live in this repo; Azure Bicep/Terraform provisioning and network lockdown are owned by the Infrastructure team (see [Section 8 — Infrastructure Team Handoff](#8-infrastructure-team-handoff)).

---

## 1. Locked-In Design Decisions

1. **Admin Host Auth Architecture (Option A):** Keep Azure App Service Easy Auth (hardened, pass-through mode) for the browser UI (`/manage/*`) and validate Entra ID Bearer JWTs in-worker via `JwtAuthMiddleware` on `/api/*` Automation endpoints alongside `AuthorizationLevel.Function`. Support both Entra **App Roles** (`roles`) and **Group GUIDs** (`groups`).
2. **Public API Auth Mode (`SubscriptionKeyOrOAuth2`):** Support both FaUAPI Subscription Keys and FaUAPI OAuth 2.0 `client_credentials` concurrently, **prioritising OAuth 2.0** when both are present and **explicitly flagging which auth mechanic** (`OAuth2` vs `SubscriptionKey`) authenticated the request in telemetry, logs, and submission audit records.
3. **Edge & Network Security:** Infrastructure team will lock the Public Function App ingress down to the FaUAPI / APIM network (Private Link / APIM IP restriction). Application code still hardens against header spoofing and fails closed if production configuration is missing.

---

## 2. Current State & Security Gaps (Including Extra Pre-Implementation Checks)

| Surface | Current Behaviour | Risk / Gap | Target State |
| :--- | :--- | :--- | :--- |
| **Public Config** | [`PublicAuthOptions.Enabled`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs#L18) defaults to `false`. | Hosted environments silently boot unauthenticated if config is missing. | Replace/augment with `PublicAuthMode`; `ValidateOnStart` fails startup in non-`Development`/`Testing` if `Disabled` or OAuth prerequisites are missing. |
| **Public OAuth 2.0** | [`FaUApiActorResolver`](../../src/EstateDataCollection.AzureFunctions.Public/Security/FaUApiActorResolver.cs#L57-L59) reads `httpContext.User`, but no JWT validation middleware exists. | `Authorization: Bearer ...` tokens are not validated; malformed/invalid Bearer tokens silently fall back to headers. | Shared `JwtAuthMiddleware` validates OIDC/JWKS (`iss`, `aud`, `exp`, optional `RequiredScopes` & `RequiredRoles`) and immediately rejects bad/insufficient Bearer tokens (`401`/`403`) with zero fallback. |
| **Public Priority & Flagging** | [`FaUApiActorResolver`](../../src/EstateDataCollection.AzureFunctions.Public/Security/FaUApiActorResolver.cs#L100-L107) puts `subscriptionName` ahead of `oauthName`, and doesn't tag a primary mechanic flag. | When migrating via `SubscriptionKeyOrOAuth2`, display identity can be shadowed by APIM subscription name and logs/audits lack a single clean `authMechanic` dimension. | OAuth claims/mappings take priority over subscription headers for `ActorId`/`ActorName`; explicitly record `authMechanic` (`OAuth2` vs `SubscriptionKey`) in `Metadata`, OTel tags, logs, and audit details. |
| **Scalar / OpenAPI** | [`GetScalarDocsEndpoint`](../../src/EstateDataCollection.AzureFunctions.Public/Routes/GetScalarDocsEndpoint.cs#L41) defaults to `!(IsProduction())`; [`FaUApiOpenApiDocumentFilter`](../../src/EstateDataCollection.AzureFunctions.Public/OpenApi/FaUApiOpenApiDocumentFilter.cs#L175-L201) lacks standalone `FaUApiOAuth2`. | Staging/PreProd expose Scalar Try-It-Out unless manually disabled; OpenAPI security spec doesn't match standalone OAuth2. | Default Scalar to `IsDevelopment()` only; fail `Production` startup if `EnableScalarUi == true`; drive OpenAPI security blocks from `PublicAuthMode`. |
| **Admin Easy Auth & Spoofing** | [`AdminAuthOptions.Enabled`](../../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs#L17) defaults `false`; [`AdminAuthMiddleware`](../../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs#L217-L232) and [`FunctionPageBase.CreatePageMeta`](../../src/EstateDataCollection.AzureFunctions.Admin/PageBase/FunctionPageBase.cs#L40-L43) read `X-MS-CLIENT-PRINCIPAL*` unconditionally. | Trivial header spoofing (`X-MS-CLIENT-PRINCIPAL` / `X-MS-CLIENT-PRINCIPAL-NAME`) if Easy Auth is off/bypassed; no `tid` tenant restriction. | Require `WEBSITE_AUTH_ENABLED=True` in hosted env, delete `X-MS-CLIENT-PRINCIPAL-NAME` fallback everywhere, enforce `AllowedTenantIds` (`tid`), and add `/api/*` Bearer JWT validation. |
| **Admin Role & Group Claims** | [`EasyAuthPrincipalParser.RoleClaimTypes`](../../src/EstateDataCollection.AzureFunctions.Admin/Security/EasyAuthPrincipalParser.cs#L52-L58) checks `roles`/`role`, not `groups`. | If Infra configures Entra Security Group GUIDs instead of App Roles, role matching fails silently. | Support both Entra App Roles (`roles`/`role`) and Security Group GUIDs (`"groups"`) in `EasyAuthPrincipalParser` & `UserContext.Roles`. |
| **Admin UI CSRF & Headers** | Custom HTML form `POST` endpoints under `/manage/*` have no Origin/Referer or antiforgery check and no security/no-store headers. | Cross-site form `POST` risk and browser caching of authenticated Admin pages. | Add Admin UI security headers (`Cache-Control: no-store`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, CSP) + Same-Origin validation on `/manage/*` `POST` routes. |
| **Local Environment Flag** | Neither `local.settings.json` declares `AZURE_FUNCTIONS_ENVIRONMENT`. | Non-Core-Tools runs (`dotnet run`) or [`GetVersionAboutEndpoint`](../../src/EstateDataCollection.AzureFunctions.Public/Routes/GetVersionAboutEndpoint.cs#L67) see `UNDECLARED`. | Add `"AZURE_FUNCTIONS_ENVIRONMENT": "Development"` to both `local.settings.json` files. |

---

## 3. Target Auth Architecture Overview

```mermaid
flowchart LR
    Consumer["Surveyor / Consumer App"] -->|"Subscription Key and/or OAuth 2.0 Bearer"| FaUAPI["DfE FaUAPI (APIM)"]
    FaUAPI -->|"VNet / Private Link + x-functions-key + X-FaUAPI-* (overridden) + Bearer"| PubHost["Public Functions Host"]
    PubHost --> PubJwt["JwtAuthMiddleware (OIDC JWKS + Scopes/Roles)"]
    PubJwt --> ActorMw["ActorContextMiddleware (OAuth-first + authMechanic flag)"]
    ActorMw --> PubFn["Public Endpoints -> IActorContext & Submission Audit"]

    Operator["DfE Operator Browser"] -->|"Entra ID Easy Auth (Pass-through / AllowAnonymous)"| AdminHost["Admin Functions Host"]
    CiCd["GitHub Actions / Automation"] -->|"x-functions-key + Entra Bearer JWT"| AdminHost
    AdminHost --> AdminJwt["JwtAuthMiddleware (/api/* Bearer)"]
    AdminJwt --> AdminMw["AdminAuthMiddleware (WEBSITE_AUTH_ENABLED + tid + Roles/Groups + CSRF)"]
    AdminMw --> AdminFn["Admin UI (/manage/*) & API (/api/*) -> IUserContext"]
```

---

## 4. Phased Implementation Plan

### Phase 1 — Fail-Closed Config, Admin EasyAuth Guardrails & Docs Hardening
*Zero new NuGet dependencies. Closes immediate spoofing and silent-bypass risks while keeping local `Development` and existing tests green.*

1. **Auth Mode Enums & Options (`Common.Web`, `Public`, `Admin`):**
   - [`PublicAuthOptions`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs): add `PublicAuthMode Mode` (`Disabled`, `GatewaySubscriptionKey`, `OAuth2`, `SubscriptionKeyOrOAuth2`, `OAuth2AndSubscriptionKey`), `AllowSubscriptionKeyQueryParam` (default `false` in hosted environments), `TrustGatewayIdentityHeaders` (`true` for key/dual modes), `RequiredScopes` (`string[]`), `RequiredRoles` (`string[]`), and `ActorNameMap` (compatibly merged with `SubscriptionKeySurveyorMap`). Keep `Enabled` derived/backwards-compatible during transition (`Mode != PublicAuthMode.Disabled`, or setting `Enabled = true` in legacy config maps safely).
   - [`AdminAuthOptions`](../../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs): add `AdminAuthMode Mode` (`Disabled`, `EasyAuth`), `AllowedTenantIds` (`string[]`), `RequirePlatformEasyAuthEnvVar` (`bool = true`), and `AllowSyntheticEasyAuthHeaders` (`bool = false`, dev/test-only).
   - Add `"AZURE_FUNCTIONS_ENVIRONMENT": "Development"` to [`Public/local.settings.json`](../../src/EstateDataCollection.AzureFunctions.Public/local.settings.json) and [`Admin/local.settings.json`](../../src/EstateDataCollection.AzureFunctions.Admin/local.settings.json).

2. **`IValidateOptions<T>` Startup Validators (`ValidateOnStart` via [`ConfigOptionsExtensions`](../../src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs#L9-L37)):**
   - **`PublicAuthOptionsValidator`:**
     - If `!env.IsDevelopment() && !env.IsEnvironment("Testing")`: fail startup when `Mode == Disabled`.
     - If `Mode` includes OAuth (`OAuth2`, `SubscriptionKeyOrOAuth2`, `OAuth2AndSubscriptionKey`): require non-empty `Issuer` (or `ValidIssuers`), `Audience` (or `ValidAudiences`), and HTTPS `OidcDiscoveryUrl` (`RequireHttpsMetadata == true`).
     - In `OAuth2`-only mode: reject `TrustGatewayIdentityHeaders == true`.
   - **`AdminAuthOptionsValidator`:**
     - If `!env.IsDevelopment() && !env.IsEnvironment("Testing")`: fail startup when `Mode == Disabled`, when `AllowedTenantIds` is empty, when `AllowSyntheticEasyAuthHeaders == true`, or when `RequirePlatformEasyAuthEnvVar == true` and `WEBSITE_AUTH_ENABLED != "True"`.
   - **`OpenApiDocsOptionsValidator` + Scalar Default Fix:**
     - Update [`GetScalarDocsEndpoint`](../../src/EstateDataCollection.AzureFunctions.Public/Routes/GetScalarDocsEndpoint.cs#L41) default to `options?.Value.EnableScalarUi ?? (hostEnvironment?.IsDevelopment() ?? false)`.
     - Reject `EnableScalarUi == true` in `Production`.

3. **Immediate Admin Header, Group & Tenant Hardening:**
   - Remove `ClientPrincipalNameHeader` (`X-MS-CLIENT-PRINCIPAL-NAME`) fallback from [`EasyAuthPrincipalParser.ParseFromHeaders`](../../src/EstateDataCollection.AzureFunctions.Admin/Security/EasyAuthPrincipalParser.cs#L74-L81) and [`EasyAuthPrincipalParser.ResolveDisplayName`](../../src/EstateDataCollection.AzureFunctions.Admin/Security/EasyAuthPrincipalParser.cs#L153-L175).
   - Add `"groups"` to [`EasyAuthPrincipalParser.RoleClaimTypes`](../../src/EstateDataCollection.AzureFunctions.Admin/Security/EasyAuthPrincipalParser.cs#L52-L58) so both Entra App Roles (`roles`) and Entra Security Group GUIDs (`groups`) work seamlessly with `RoleMappings` and `UserContext.Roles`.
   - Update [`FunctionPageBase.CreatePageMeta`](../../src/EstateDataCollection.AzureFunctions.Admin/PageBase/FunctionPageBase.cs#L40-L43) to read display name exclusively from `IUserContext` / `httpContext.User`.
   - Update [`AdminAuthMiddleware`](../../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs#L217-L232) to parse `X-MS-CLIENT-PRINCIPAL` **only** when `WEBSITE_AUTH_ENABLED=True` (or `AllowSyntheticEasyAuthHeaders` in `Development`/`Testing`) and validate the principal's `tid` claim against `AllowedTenantIds` (returning `403` on mismatch).

4. **Phase 1 Tests:**
   - `PublicAuthOptionsValidatorTests`, `AdminAuthOptionsValidatorTests`, `OpenApiDocsOptionsValidatorTests`.
   - Updated `AdminAuthMiddlewareTests` & `EasyAuthPrincipalParserTests` (`X-MS-CLIENT-PRINCIPAL-NAME` rejected, `WEBSITE_AUTH_ENABLED` guard enforced, tenant mismatch `403`, Entra `"groups"` GUID claim matching alongside `"roles"`).
   - Integration check verifying [`FunctionEndpointAndEventArchitectureTests`](../../test/EstateDataCollection.Tests.Integration/FunctionEndpointAndEventArchitectureTests.cs) stays green in `Development` and fails closed when built as `Production` without valid auth config.

---

### Phase 2 — Shared `JwtAuthMiddleware` & Public `SubscriptionKeyOrOAuth2` (OAuth-First + Mechanic Flagging)
*Adds `System.IdentityModel.Tokens.Jwt` and `Microsoft.IdentityModel.Protocols.OpenIdConnect` in [`Directory.Packages.props`](../../Directory.Packages.props).*

1. **Shared OIDC / JWT Engine (`EstateDataCollection.Common.Web`):**
   - `JwtValidationOptions` model (`Issuer`, `ValidIssuers`, `Audience`, `ValidAudiences`, `OidcDiscoveryUrl`, `RequiredScopes`, `RequiredRoles`, `ClockSkewSeconds`, `RequireHttpsMetadata`).
   - `[RequiredScopes(...)]` attribute + extend [`EndpointAuthMetadata`](../../src/EstateDataCollection.Common.Web/Security/EndpointAuthMetadata.cs) & [`FunctionAuthMetadataResolver`](../../src/EstateDataCollection.Common.Web/Security/FunctionAuthMetadataResolver.cs) for optional endpoint-level scope requirements alongside `[RequireRoles(...)]`.
   - `JwtAuthMiddleware` (configured via a per-host `IJwtAuthPolicy` / options adapter so `Public` and `Admin` can supply their own enablement & mode rules):
     - Skips non-HTTP triggers and `[AllowAnonymous]` routes.
     - Reads `Authorization` header:
       - If present and malformed or not `Bearer <token>`: return HTTP `401` (`ApiResponse<object>.Failure(ProblemDetails)`, `application/problem+json`, `WWW-Authenticate: Bearer`) **immediately — never fall back to subscription keys**.
       - Validates signature via cached `IConfigurationManager<OpenIdConnectConfiguration>` (retries JWKS refresh once on `SecurityTokenSignatureKeyNotFoundException` for key rotation), `iss`, `aud`, `exp`/`nbf`, and `RequireSignedTokens = true`.
       - **Permission Claim Resolution (`scp`/`scope` vs `roles`):**
         - Parses delegated scope tokens from space-delimited `scp` / `scope` / `http://schemas.microsoft.com/identity/claims/scope` claims.
         - Parses M2M `client_credentials` app roles from multi-valued `roles` / `role` / `ClaimTypes.Role` / `http://schemas.microsoft.com/ws/2008/06/identity/claims/role` claims.
         - If `RequiredScopes` is configured (or `[RequiredScopes]` on endpoint), verifies scope match; if `RequiredRoles` is configured (or `[RequireRoles]` on endpoint), verifies app role match. Returns HTTP `403` (`Auth.Forbidden`) if either check fails.
         - If both `RequiredScopes` and `RequiredRoles` are empty (typical for pure M2M `client_credentials` gated by Entra App Assignment + APIM product subscription + exact `aud`), any validly signed token matching `Issuer` + `Audience` succeeds without failing on an empty `scp` claim.
       - Populates `httpContext.User`.
     - If `Authorization` header is absent: rejects with `401` when the active policy requires a Bearer token (`OAuth2`, `OAuth2AndSubscriptionKey`, or Admin `/api/*`), otherwise continues to the next middleware (`SubscriptionKeyOrOAuth2`, `GatewaySubscriptionKey`).

2. **Public Pipeline Wiring & OAuth-First [`FaUApiActorResolver`](../../src/EstateDataCollection.AzureFunctions.Public/Security/FaUApiActorResolver.cs):**
   - Register `JwtAuthMiddleware` in [`Public/Program.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Program.cs) immediately before `ActorContextMiddleware`.
   - Enforce mode rules in `FaUApiActorResolver.Resolve`:
     - **`OAuth2`-only:** ignore `Ocp-Apim-Subscription-Key`, `subscription-key`, `X-FaUAPI-Subscription-Id`, `X-FaUAPI-Subscription-Name`, and `X-FaUAPI-Client-Id`.
     - **`SubscriptionKeyOrOAuth2` (Target Prod Mode):**
       - **Prioritise OAuth:** When `httpContext.User` is authenticated, resolve `ActorId` from validated OAuth claims (`azp` -> `appid` -> `client_id` -> `oid` -> `sub`) and `ActorName` from `ActorNameMap[oauthClientId]` -> `oauthName` **first** (before falling back to `SubscriptionName`), and never override `oauthClientId` with spoofable `X-FaUAPI-Client-Id`.
       - **Flag the Auth Mechanic explicitly:**
         - `AuthenticationType`: `"FaUApiOAuth2"` (OAuth only), `"FaUApiOAuth2+SubscriptionKey"` (OAuth primary + gateway subscription metadata), or `"FaUApiSubscriptionKey"` (subscription key / gateway only).
         - `ActorContext.Metadata["authMechanic"]`: `"OAuth2"` whenever a validated OAuth principal is used (prioritised over subscription key), or `"SubscriptionKey"` when authenticated via key/gateway only.
         - Additional non-secret telemetry metadata: `"oauthPresent"` (`true`/`false`), `"subscriptionPresent"` (`true`/`false`), `"oauthClientId"` (when present), `"keyFingerprint"` (`fauapi-key:<12hex>` when raw key header seen).
       - In [`ActorContextMiddleware`](../../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs), emit `actor.auth_mechanic` + `actor.auth_type` tags on `Activity.Current` and `"ActorAuthMechanic"` in `logger.BeginScope(...)` — and [`SubmissionExecutionScope`](../../src/EstateDataCollection.Application/UseCases/Submissions/Audit/SubmissionExecutionScope.cs#L525-L553) automatically persists `actor.authType` and `actor.meta.authMechanic` in submission audit logs.
     - Query-string subscription keys (`?subscription-key=`): disabled unless `AllowSubscriptionKeyQueryParam == true` (false in Staging/Prod).

3. **OpenAPI & Example Policy Alignment:**
   - Update [`FaUApiOpenApiDocumentFilter`](../../src/EstateDataCollection.AzureFunctions.Public/OpenApi/FaUApiOpenApiDocumentFilter.cs#L78-L201) to reflect `PublicAuthOptions.Mode`:
     - `SubscriptionKeyOrOAuth2`: emit both `FaUApiSubscriptionKey` and `FaUApiOAuth2` security requirements cleanly as alternatives (OR), plus optional combined scheme if configured.
     - `OAuth2`: emit standalone `FaUApiOAuth2` without requiring `FaUApiSubscriptionKey`.
   - Update [`docs/fauapi/apim-inbound-policy.example.xml`](../fauapi/apim-inbound-policy.example.xml) with Phase 2 `<validate-azure-ad-token>` / `<validate-jwt>` guidance (ensuring `Authorization` is preserved upstream and `x-functions-key` + `X-FaUAPI-*` use `exists-action="override"`).

4. **Phase 2 Tests:**
   - `JwtAuthMiddlewareTests` (valid RSA JWT with `roles` and without `scp`, delegated JWT with `scp`, expired, wrong `iss`/`aud`, invalid sig, missing required scope/role -> `403`, bad `Bearer` + valid subscription key -> `401` with no fallback, JWKS rotation refresh).
   - `FaUApiActorResolverTests` & updated `ActorContextMiddlewareTests` (OAuth prioritisation over `X-FaUAPI-Subscription-Name`, `authMechanic` flag verification across OAuth-only, dual OAuth+SubscriptionKey, and Key-only requests).
   - `AuthPipelineIntegrationTests` using an ephemeral RSA `JsonWebKey` + mocked `HttpMessageHandler` serving `.well-known/openid-configuration` and JWKS through the full Public middleware pipeline.

---

### Phase 3 — Admin `/api/*` Bearer JWT Support + UI Security Headers & CSRF Guard

1. **Admin `/api/*` Automation Bearer JWTs (`EstateDataCollection.AzureFunctions.Admin`):**
   - Wire `JwtAuthMiddleware` in [`Admin/Program.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/Program.cs) scoped to `/api/*` routes (`AppRoutes.AdminApi.Root`):
     - Require a valid Entra ID Bearer JWT (`AutomationJwt` config) with `tid` in `AllowedTenantIds` alongside `AuthorizationLevel.Function`.
     - Populate `httpContext.User` -> `AdminAuthMiddleware` populates `IUserContext` and enforces `[RequireRoles(AdminRoleKeys.Automation)]` (`Edc.Admin.Automation`).
   - Keep `/manage/*` UI routes protected by Easy Auth (`X-MS-CLIENT-PRINCIPAL` when `WEBSITE_AUTH_ENABLED=True` + `tid` check + `[RequireRoles(AdminRoleKeys.Operator)]`).

2. **Admin Browser Security Headers & CSRF Guard:**
   - Add lightweight `AdminSecurityHeadersMiddleware` in `Admin`:
     - Add `Cache-Control: no-store`, `Pragma: no-cache`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: strict-origin-when-cross-origin`, and a baseline `Content-Security-Policy` on `/manage/*` HTML responses.
     - Enforce Same-Origin (`Origin` / `Referer` host match against `Request.Host`, rejecting mismatches with `403`) on authenticated `/manage/*` `POST` endpoints (`PostWorkbenchVerifyEndpoint`, fixture/schema save/publish routes).

3. **Phase 3 Tests:**
   - Admin `/api/*` RSA Bearer JWT integration tests (missing Bearer -> `401`, wrong `tid` or wrong App Role -> `403`, valid `Edc.Admin.Automation` JWT -> `200`).
   - Admin UI security headers & cross-origin `POST` rejection (`403`) unit tests.

---

## 5. Local Development & Testing Strategy

- **Zero-Friction Local Default (`Mode = Disabled`):** `Development` allows `Disabled` for everyday schema/submission work with `func start` + Azurite, **while non-`Development`/`Testing` environments fail closed on startup**.
- **Local Auth Testing Profile:** Developers can flip `Security:PublicAuth:Mode` (`GatewaySubscriptionKey`, `OAuth2`, `SubscriptionKeyOrOAuth2`) or `Security:AdminAuth:Mode` (`EasyAuth` + `AllowSyntheticEasyAuthHeaders=true`) locally via `local.settings.json` / user secrets to exercise real middleware enforcement.
- **No Silent Bypasses in Tests:** Unit and integration tests use real RSA-signed JWTs against an in-memory OIDC/JWKS handler rather than stubbing middleware out.

---

## 6. Explicit Non-Goals (Deferred)

- Admin UI for manual Submitting Organisation (SO) subscription key creation/rotation.
- Integration with FaUAPI Platform Management APIs (`APISubscriptionTask` / `eapim-platform-api`).

---

## 7. File Impact Summary

| File | Phase | Change |
| :--- | :--- | :--- |
| [`Directory.Packages.props`](../../Directory.Packages.props) | 2 | Add `System.IdentityModel.Tokens.Jwt`, `Microsoft.IdentityModel.Protocols.OpenIdConnect` |
| [`src/EstateDataCollection.Common.Web`](../../src/EstateDataCollection.Common.Web/DependencyInjection.cs) | 1–2 | `JwtValidationOptions`, `[RequiredScopes]`, shared `JwtAuthMiddleware` |
| [`PublicAuthOptions.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs) | 1 | `PublicAuthMode`, OIDC/gateway options + `PublicAuthOptionsValidator` |
| [`OpenApiDocsOptions.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptions.cs) & [`GetScalarDocsEndpoint.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Routes/GetScalarDocsEndpoint.cs) | 1 | Default Scalar to `IsDevelopment()`, `OpenApiDocsOptionsValidator` |
| [`FaUApiActorResolver.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Security/FaUApiActorResolver.cs) & [`ActorContextMiddleware.cs`](../../src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs) | 2 | Mode-gated parsing, OAuth-first priority, `authMechanic` flag/telemetry |
| [`FaUApiOpenApiDocumentFilter.cs`](../../src/EstateDataCollection.AzureFunctions.Public/OpenApi/FaUApiOpenApiDocumentFilter.cs) | 2 | Emit `security` schemes driven by `PublicAuthMode` |
| [`AdminAuthOptions.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs) | 1 | `AdminAuthMode`, `AllowedTenantIds`, EasyAuth guard options + validator |
| [`EasyAuthPrincipalParser.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/Security/EasyAuthPrincipalParser.cs) & [`FunctionPageBase.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/PageBase/FunctionPageBase.cs) | 1 | Remove `X-MS-CLIENT-PRINCIPAL-NAME` fallback, add `"groups"` claim matching |
| [`AdminAuthMiddleware.cs`](../../src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs) | 1, 3 | Gate EasyAuth on `WEBSITE_AUTH_ENABLED`, enforce `AllowedTenantIds`, UI headers/CSRF |
| [`docs/fauapi/apim-inbound-policy.example.xml`](../fauapi/apim-inbound-policy.example.xml) | 2 | Add Phase 2 OAuth + gateway header override example |

---

## 8. Infrastructure Team Handoff (What IaC & Azure Config Must Provide)

Share these exact requirements with the Infrastructure team for Staging / PreProd / Production environments:

### 8.1 Network Isolation & Azure Functions Edge
1. **Public Function App ingress lockdown (already in progress):**
   - Restrict inbound HTTP traffic to the FaUAPI / APIM subnet or VIP (`ipSecurityRestrictions` or Private Endpoint + VNet integration) so external callers cannot hit `*.azurewebsites.net` directly and forge `X-FaUAPI-*` headers.
   - **Important OpenAPI side-effect ([`fauapi-public.example.json`](../fauapi/fauapi-public.example.json)):** Once direct public ingress is blocked, FaUAPI `publishMode: "Automatic"` polling `schemaURL` (`.../api/openapi/v1.json`) will fail unless APIM/FaUAPI can reach that URL internally — otherwise CI/CD should push the generated OpenAPI spec to FaUAPI instead of relying on automatic scraping.
2. **Admin Function App ingress lockdown:**
   - Restrict to DfE internal network / VPN / Private Link or Azure Front Door / App Gateway as appropriate for internal operators and GitHub Actions runners (via self-hosted VNet runners or controlled runner egress for `/api/*`).

### 8.2 FaUAPI / APIM Configuration (Public API)
1. **Always inject `x-functions-key`:** Every forwarded Public API operation (whether caller used Subscription Key or OAuth 2.0) must override `x-functions-key` from an APIM Key Vault-backed Named Value (`{{edc-public-function-key}}`), matching [`apim-inbound-policy.example.xml`](../fauapi/apim-inbound-policy.example.xml).
2. **Always `override` forwarded metadata headers:** Set `exists-action="override"` on `X-FaUAPI-Subscription-Id`, `X-FaUAPI-Subscription-Name`, and `Authorization` pass-through so clients cannot inject fake headers.
3. **OAuth 2.0 policy in APIM:** Configure FaUAPI OAuth 2.0 `client_credentials` validation (`<validate-azure-ad-token>` / `<validate-jwt>`) for the Public API Entra App Registration/audience and preserve the `Authorization: Bearer ...` header to the backend so the worker validates it independently (defence in depth + `ActorContext` identity).
4. **Rate limiting:** Enforce APIM `<rate-limit-by-key>` per subscription / `azp` client ID.

### 8.3 Entra ID App Registrations & App Settings

**Public Function App App Settings (non-Development):**
- `AZURE_FUNCTIONS_ENVIRONMENT` = `Staging` / `Production`
- `Security:PublicAuth:Mode` = `SubscriptionKeyOrOAuth2`
- `Security:PublicAuth:Issuer` = `<Entra / FaUAPI issuer URI>`
- `Security:PublicAuth:Audience` = `<Public API Entra App ID URI / client ID>`
- `Security:PublicAuth:OidcDiscoveryUrl` = `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration` (HTTPS required)
- `Security:PublicAuth:RequiredScopes:0` = *(optional; leave unset for pure M2M `client_credentials` tokens that omit `scp`)*
- `Security:PublicAuth:RequiredRoles:0` = *(optional; set if Entra App Registration defines M2M app roles such as `Edc.Public.Consume`)*
- `Security:PublicAuth:AllowSubscriptionKeyQueryParam` = `false`
- `OpenApi:Docs:EnableScalarUi` = `false` (and `OpenApi:Docs:EnableSpecEndpoints` = `false` in Production if using CI-pushed specs)

**Admin Function App App Settings & Easy Auth Configuration (non-Development):**
- **Easy Auth (`WEBSITE_AUTH_ENABLED=True`):**
  - Configure App Service Authentication v2 with the Admin Entra App Registration (`clientId`, tenant issuer).
  - **CRITICAL:** Set Easy Auth unauthenticated action to **`AllowAnonymous` / "Allow unauthenticated requests" (pass-through)** rather than global `RedirectToLoginPage` — OR exclude `/api/*` and `/assets/*` from Easy Auth redirect. Why:
    - In pass-through mode (`WEBSITE_AUTH_ENABLED=True`), Easy Auth **still strips client-supplied `X-MS-CLIENT-PRINCIPAL*` headers**, validates browser session cookies on `/manage/*`, and lets our worker middleware issue `302 -> /.auth/login/aad` for browsers while allowing CI/CD `Authorization: Bearer` JWTs to reach `/api/*` `JwtAuthMiddleware` cleanly instead of getting `302` HTML redirects.
- **Entra App Roles or Security Groups:**
  - Preferred: Define App Roles (`Edc.Admin.Operator`, `Edc.Admin.Automation`) on the Admin Entra App Registration.
  - Supported alternative: Map `Security:AdminAuth:RoleMappings:Operator` (and/or `Automation`) to Entra Security Group GUIDs (`groups` claim).
- **Required Admin App Settings:**
  - `AZURE_FUNCTIONS_ENVIRONMENT` = `Staging` / `Production`
  - `Security:AdminAuth:Mode` = `EasyAuth`
  - `Security:AdminAuth:AllowedTenantIds:0` = `<DfE Entra Tenant GUID>`
  - `Security:AdminAuth:AutomationJwt:Issuer` = `https://login.microsoftonline.com/<tenant-id>/v2.0`
  - `Security:AdminAuth:AutomationJwt:Audience` = `<Admin API Entra App ID URI / client ID>`
  - `Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl` = `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration`
