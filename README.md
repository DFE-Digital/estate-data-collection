# Estate Data Collection (EDC) Service

Data ingestion, dynamic contract governance, and regression testing platform for the **Department for Education (DfE) Education Estates Directorate (EED)**.

The service evaluates incoming survey and estate payloads against versioned **JSON Schema (Draft 2020-12 / Draft-07)** and **ODCS v3.2.0 YAML** contracts with attached **JsonLogic** and **CEL** business quality rules, performs configurable **schema-verified establishment identifier extraction** (`URN`, `LAEstab`, `UKPRN`, custom pointer, or omitted), orchestrates draft and finalised submissions across dedicated Azure Blob Storage containers (`schemas`, `draft-schemas`, `payloads`, `processed`), and provides a **DfE / GOV.UK Design System SSR Admin Portal** for contract verification, lifecycle scheduling, and automated regression test execution.

For full architectural deep-dives and design decisions, see:
- [System Architecture Guide](ARCHITECTURE.md)
- [Architecture Decision Records (ADRs)](docs/DECISIONS.md) (including [ADR 0022: Authoring Schema Test Fixtures & Expected Errors](docs/decisions/0022-authoring-schema-test-fixtures-and-expected-errors.md))
- [Deployment & Operations Guide](docs/DEPLOYMENT.md)

## Solution Topology

The solution splits responsibilities cleanly across Clean Architecture layers and two isolated **.NET 10 Azure Functions** hosts plus an SSR UI Razor Class Library:

| Project | Role | Default Local Port |
| :--- | :--- | :--- |
| `src/EstateDataCollection.Domain` | Core entities (`SchemaMetadata`, `SubmissionSession`, `SubmissionIdentifier`, `SchemaIdentifierConfig`, `InvalidFixtureParser`) and invariants | — |
| `src/EstateDataCollection.Application` | `IUseCase<TResult, TRequest>` handlers (`GetSchemas`, `GetSchemaDetail`, `VerifySchema`, `SubmitSchema`, `ScheduleSchema`, `IngestDraftSchema`, `UpdateSchemaTests`, `RunSchemaTests`, `CreateSubmission`, `UpdateSubmission`, `FinaliseSubmission`) | — |
| `src/EstateDataCollection.Infrastructure` | `JsonSchema.Net`, `OdcsContractParser`, `JsonLogic` & `CEL` engines, `IdentifierSchemaValidator`, and Azure Blob Storage repositories | — |
| `src/EstateDataCollection.Common` & `Common.Web` | `Result<T>`, `Error`, CalVer `AppVersionProvider`, Scrutor registration, `FunctionEndpointBase`, shared OIDC `JwtAuthMiddleware`, and worker middleware | — |
| `src/EstateDataCollection.Admin.UI` | Server-Side Rendered GOV.UK / DfE Razor pages, components, **Zero-Logic Presentation ViewModels**, and embedded static assets | — |
| `src/EstateDataCollection.AzureFunctions.Public` | Public M2M ingestion, schema discovery, and OpenAPI/Scalar docs API (`/api/schemas*` active-by-default with `includeUpcoming`/`includeRetired` filters, `/api/submissions*`, `/api/about` with optional verified caller `actor`, `/api/openapi/{documentName}.json|.yaml`, `/api/scalar/{*path}`) | `http://localhost:7071` |
| `src/EstateDataCollection.AzureFunctions.Admin` | Unified Admin API (`/api/schemas*`, `/api/schemas/verify`, `/api/schemas/tests/run`), SSR Admin Portal (`/manage`, `/manage/workbench`, `/manage/statistics`, `/manage/submissions`, `/manage/schemas/{name}/{v}/tests`, `/manage/signed-out`, `/assets/*`), & Event Grid draft ingestion (`IngestDraftSchemaEvent`, dual YAML/JSON with JSON precedence) | `http://localhost:7072` |

## Architecture Flow

```mermaid
sequenceDiagram
    autonumber
    participant Client as Surveyor / M2M Client
    participant Func as Public Functions Host (:7071)
    participant UC as Application Use Cases
    participant Payloads as "payloads" Container (Drafts)
    participant Processed as "processed" Container (CDE Ready)

    Note over Client,Processed: Step 1: Initialize Session (Pins Schema Version & Identifier Config)
    Client->>Func: POST /api/submissions/{schemaName}?version=x
    Func->>UC: CreateSubmissionSession(schemaName, version?)
    UC->>Payloads: Create session metadata (Pins SchemaName, Version, IdentifierConfig, Status: Draft)
    Payloads-->>UC: SubmissionId (UUIDv7)
    UC-->>Func: Created(SubmissionId, PinnedSchemaVersion)
    Func-->>Client: 201 Created { submissionId: "0192e...", pinnedVersion: 2 }

    Note over Client,Processed: Step 2: Upload Partial / Draft Payloads (Schema + Business Rules + Identifier)
    loop Multiple Partial Saves
        Client->>Func: PUT /api/submissions/{submissionId} (Raw JSON)
        Func->>UC: SaveDraftPayload(submissionId, rawJson)
        UC->>Payloads: Load pinned schema, quality rules, and identifier config
        UC->>UC: Validate JSON Schema + JsonLogic/CEL + Identifier extraction
        UC->>Payloads: Save payload draft to "payloads/"
        UC-->>Func: Result { isValid, validationErrors }
        Func-->>Client: 200 OK { status: "DraftSaved", isValid: false, pendingErrors: [...] }
    end

    Note over Client,Processed: Step 3: Finalise & Promote for CDE
    Client->>Func: POST /api/submissions/{submissionId}/finalise
    Func->>UC: FinaliseSubmission(submissionId)
    UC->>Payloads: Load draft & pinned contract
    UC->>UC: Strict 3-stage validation (Schema + Rules + Required Identifier)
    alt Still Invalid
        UC-->>Func: 422 Unprocessable Entity (Cannot finalise incomplete survey)
        Func-->>Client: 422 Unprocessable Entity { errors }
    else Valid & Complete
        UC->>Processed: Promote payload to "{idType}={idValue}/schema={name}/v={v}/{id}.json" (or "unidentified/...")
        UC->>Payloads: Delete draft from "payloads/"
        UC-->>Func: Result { status: "ReadyForCde", finalizedAt }
        Func-->>Client: 200 OK { submissionId, status: "ReadyForCde" }
    end
```

## Admin Portal & Schema Regression Testing

Navigate to **`http://localhost:7072/manage`** when running `EstateDataCollection.AzureFunctions.Admin`:

- **Schema Catalogue Dashboard (`/manage`)**: Displays schema families, version lifecycle tags (`Draft`, `Validated`, `Scheduled`, `Active`, `Deprecated`, `Retired`), **last regression test run state** (`Passed`, `Passed (warnings)`, `Failed`, `Not run` + UTC timestamp) on every version card, and a one-click **Run All Schema Tests** button.
- **Contract Workbench (`/manage/workbench`)**: Dry-run verify or ingest **ODCS v3.2.0 YAML** or **JSON Schema + JsonLogic/CEL rules**, auto-discover scalar identifier properties from the contract AST (`URN`, `LAEstab`, `UKPRN`, custom pointer, or `None`), and test candidate valid/invalid fixtures before saving.
- **Schema Detail (`/manage/schemas/{name}/{version}/details`) & Lifecycle Scheduling (`.../schedule`)**: Inspect extracted field trees, rule definitions, raw schema JSON, identifier settings, and manage Effective From / Effective To windows.
- **Stored Regression Test Suite Editor (`.../tests`)**: View stored `v{version}.valid.json` and `v{version}.invalid.json` fixtures, see triggered rule/schema/identifier diagnostics, configure strict `"expectedErrors"` assertions (with non-blocking `"Failed — unknown if expected"` soft warnings for legacy bare payloads), edit/save fixtures without mutating the immutable schema, and execute per-version test runs.
- **Zero-Logic Razor Architecture ([ADR 0018](docs/decisions/0018-zero-logic-razor-views-and-presentation-viewmodels.md))**: All `.razor` pages and GOV.UK components are purely declarative; formatting, CSS class resolution, error binding, and visibility flags live in `Models/ViewModels/*.cs`.

## Observability, Logging & Instrumentation

The solution implements zero-allocation structured logging using compile-time `[LoggerMessage]` source generators and OpenTelemetry:

```mermaid
flowchart TD
    App[Application Use Cases] -->|Typed Calls| IInst[IInstrumentation Classes]
    Infra[Infrastructure Adapters] -->|Typed Calls| IInst
    Routes[Function HTTP & Event Routes] -->|Typed Calls| IInst

    IInst -->|[LoggerMessage] Source Generator| MSLog[Microsoft.Extensions.Logging]

    MSLog --> Console[Console / Terminal Stream]
    MSLog --> OTEL[OpenTelemetry SDK]
    MSLog --> AppInsights[Application Insights Worker Service]

    OTEL -->|Traces & Metrics| AzureMon[Azure Monitor / App Insights]
    OTEL -->|OTLP Exporter| Aspire[OTLP Collector / Aspire Dashboard]
```

### 1. `IInstrumentation` Pattern
- **Marker Interface**: All instrumentation classes implement `IInstrumentation` (`EstateDataCollection.Common.Markers.IInstrumentation`) and are registered automatically via Scrutor.
- **Zero-Allocation Logging**: Includes instrumentation for use cases (`VerifySchema`, `SubmitSchema`, `ScheduleSchema`, `IngestDraftSchema`, `UpdateSchemaTests`, `RunSchemaTests`, `CreateSubmission`, `UpdateSubmission`, `FinaliseSubmission`), infrastructure (`BlobSchemaRegistry`, `BlobSubmissionInfrastructure`, `JsonSchemaNetValidator`, `OdcsContractParser`, `JsonLogicValidator`), and shared HTTP endpoints (`FunctionEndpointInstrumentation`).

### 2. Shared Web Host Setup (`EstateDataCollection.Common.Web`)
- [`DependencyInjection.AddLogging`](src/EstateDataCollection.Common.Web/DependencyInjection.cs#L48-L85) configures console logging (`Information`), removes the default Application Insights `< Warning` filter suppression, optionally binds Azure App Configuration, and wires `ConfigureFunctionsApplicationInsights()`.
- `UseFunctionsMiddleware()` registers `RequestSizeLimitMiddleware`, `GlobalExceptionMiddleware`, and `VersionLoggingMiddleware` (stamping CalVer `service.version` onto request log scopes and traces).
- Each host layers its authentication and security middleware on top:
  - **Public host**: [`JwtAuthMiddleware`](src/EstateDataCollection.Common.Web/Middleware/JwtAuthMiddleware.cs) (OIDC/JWKS Bearer JWT validation, plus best-effort non-blocking identity inspection on `[AllowAnonymous]` routes such as `/api/about`) and [`ActorContextMiddleware`](src/EstateDataCollection.AzureFunctions.Public/Middleware/ActorContextMiddleware.cs) (FaUAPI / OAuth actor extraction and fail-closed enforcement).
  - **Admin host**: [`AdminSecurityHeadersMiddleware`](src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminSecurityHeadersMiddleware.cs) (CSP, `nosniff`, Same-Origin CSRF guard on `/manage/*`), [`JwtAuthMiddleware`](src/EstateDataCollection.Common.Web/Middleware/JwtAuthMiddleware.cs) (Bearer JWT validation for `/api/*` automation calls), and [`AdminAuthMiddleware`](src/EstateDataCollection.AzureFunctions.Admin/Middleware/AdminAuthMiddleware.cs) (App Service Easy Auth principal parsing, tenant allow-list, Entra role/group enforcement, and fail-closed HTTP 503 handling).

## Local Development Setup

### 1. Prerequisites
- **.NET 10 SDK**
- **Azure Functions Core Tools v4** (`brew install azure-functions-core-tools@4` on macOS)
- **Docker** (for Azurite local storage emulator and optional Easy Auth proxy)
- **Azure CLI** (optional, for cloud deployments)

### 2. Running Azurite (and Optional Easy Auth Proxy) with Docker

Start Azurite (plus the local Easy Auth emulator proxy on `:8080`) with Docker Compose:

```bash
docker compose up -d
```

Or launch Azurite standalone exposing the default ports:

```bash
docker run -d -p 10000:10000 -p 10001:10001 -p 10002:10002 \
  --name azurite \
  mcr.microsoft.com/azure-storage/azurite
```

Create the four local containers (`schemas`, `draft-schemas`, `payloads`, `processed`):

```bash
AZURITE_CONN="DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;"

az storage container create --name schemas --connection-string "$AZURITE_CONN"
az storage container create --name draft-schemas --connection-string "$AZURITE_CONN"
az storage container create --name payloads --connection-string "$AZURITE_CONN"
az storage container create --name processed --connection-string "$AZURITE_CONN"
```

### 3. Local Configuration (`local.settings.json`)

Copy each host's `local.settings.example.json` to `local.settings.json` (git-ignored):

```bash
cp src/EstateDataCollection.AzureFunctions.Public/local.settings.example.json src/EstateDataCollection.AzureFunctions.Public/local.settings.json
cp src/EstateDataCollection.AzureFunctions.Admin/local.settings.example.json src/EstateDataCollection.AzureFunctions.Admin/local.settings.json
```

Both example files set `"AZURE_FUNCTIONS_ENVIRONMENT": "Development"`, which allows `Security:PublicAuth:Mode = "Disabled"` and `Security:AdminAuth:Mode = "Disabled"` locally and enables the interactive Scalar UI at `http://localhost:7071/api/scalar/`.

### 4. Running Locally

Run either or both hosts in separate terminals:

```bash
# Public Ingestion & Schema Discovery API (http://localhost:7071/api)
func start --script-root src/EstateDataCollection.AzureFunctions.Public --port 7071

# Admin API (http://localhost:7072/api) & SSR Admin Portal UI (http://localhost:7072/manage)
func start --script-root src/EstateDataCollection.AzureFunctions.Admin --port 7072
```

#### Emulating Azure Easy Auth Locally (`docker-compose.yml`)

When testing the Admin Portal with `Security:AdminAuth:Mode = "EasyAuth"` and `WEBSITE_AUTH_ENABLED = "True"`, `docker compose up -d` starts [`tools/easyauth-emulator/server.mjs`](tools/easyauth-emulator/server.mjs) on **`http://localhost:8080`** proxying to your local Admin Function App on `:7072`:

- Browse **`http://localhost:8080/manage`** — unauthenticated requests follow the `302` redirect to `/.auth/login/aad`, where you can sign in as an authorised **DfE Admin Operator**, a **No-Role user (403)**, an **External Tenant user (403)**, or supply **custom Entra roles / Security Group GUIDs**.
- Preserves the `Host` header so Same-Origin CSRF checks in `AdminSecurityHeadersMiddleware` work on `POST` forms, strips inbound `X-MS-CLIENT-PRINCIPAL*` headers, supports `/.auth/logout` and `/.auth/me`, and forwards `/assets/*` in `AllowAnonymous` pass-through mode.
- Override tenant/role defaults via `EDC_LOCAL_TENANT_ID`, `EDC_LOCAL_OPERATOR_ROLE`, or `EDC_EASYAUTH_UNAUTHENTICATED_ACTION` (`AllowAnonymous` or `RedirectToLoginPage`).

### 5. Running Automated Tests

Run the full automated solution suite (Unit + isolated Azurite Integration tests):

```bash
dotnet test EstateDataCollection.slnx
```

> **Storage Isolation ([ADR 0021](docs/decisions/0021-isolated-ephemeral-azurite-test-containers.md)):** `AzuriteFixture` connects to the running Azurite instance (`AZURE_STORAGE_CONNECTION_STRING`, `ConnectionStrings__BlobStorage`, or default `127.0.0.1:10000` — local Docker, Dev Container, or CI service container), executes integration tests inside unique `test-{runId}-*` containers, and deletes them on teardown—leaving local development containers untouched.

### 6. Testing with the `.http` File

Use [EstateDataCollection.Admin.http](src/EstateDataCollection.AzureFunctions.Admin/EstateDataCollection.Admin.http) or [EstateDataCollection.http](src/EstateDataCollection.AzureFunctions.Public/EstateDataCollection.http) directly inside JetBrains Rider or VS Code (REST Client) to walk through:
1. ODCS YAML / JSON Schema verification & JsonLogic/CEL quality rules verification.
2. Schema submission, lifecycle scheduling (`Schedule` / `Activate` / `Deprecate` / `Retire`), and identifier config (`URN`, `LAEstab`, `None`).
3. Two-step survey submission sessions, draft saves, and promotion to `processed/`.

## Azure App Configuration Setup (Shared & Host-Specific Keys)

Both `EstateDataCollection.AzureFunctions.Public` and `EstateDataCollection.AzureFunctions.Admin` share a single centralised configuration model ([ADR 0007](docs/decisions/0007-centralised-configuration-and-strongly-typed-options.md)) wired via [`AzureAppConfigurationExtensions.AddAppConfiguration`](src/EstateDataCollection.Infrastructure/Configuration/AzureAppConfigurationExtensions.cs) and registered via [`ConfigOptionsExtensions.AddConfigOptions`](src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs).

### 1. Host Bootstrap Environment Variables

Set these on each Function App (or in `local.settings.json` / shell when testing against cloud App Configuration) so the host can authenticate and connect before loading remote keys:

| Variable | Host(s) | Required | Purpose | Example |
| :--- | :--- | :--- | :--- | :--- |
| `AZURE_APPCONFIGURATION_ENDPOINT` | Public, Admin | Yes (to enable App Config) | Store URI (also accepts `AZURE_APP_CONFIGURATION_ENDPOINT` or `EDC_APPCONFIG_ENDPOINT`) | `https://appcs-edc-dev.azconfig.io` |
| `AZURE_CLIENT_ID` | Public, Admin | Only for User-Assigned MI | Client ID passed to `DefaultAzureCredential` when not using System-Assigned MI | `00000000-0000-0000-0000-000000000000` |
| `AZURE_FUNCTIONS_ENVIRONMENT` | Public, Admin | Recommended | Controls environment profile stamped on `/api/about` & telemetry; any value other than `Development` or `Testing` enforces hardened auth validation rules | `Development` / `Test` / `Production` |
| `WEBSITE_AUTH_ENABLED` | Admin | Yes (non-Dev/Testing with `EasyAuth`) | Set automatically to `True` by Azure App Service Authentication (Easy Auth). Required before trusting `X-MS-CLIENT-PRINCIPAL` headers. Configure Easy Auth unauthenticated action as **`AllowAnonymous` (pass-through)** so `/assets/*` (CSS/JS/fonts) and `/api/*` Bearer JWT requests are not redirected to login | `True` |

> [!NOTE]
> `AddAppConfiguration` authenticates using `DefaultAzureCredential`, loads unlabeled keys (`KeyFilter: *`, `LabelFilter: Null`), resolves Azure Key Vault references with the same credential, and watches `Edc:Sentinel` every **5 minutes** (`refreshAll: true`). Ensure each Function App's Managed Identity has **App Configuration Data Reader** on the store (and **Key Vault Secrets User** for referenced secrets).

> [!IMPORTANT]
> **Fail-Closed Runtime Auth Validation vs Startup Validation:**
> - [`PublicAuthOptions`](src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs) and [`AdminAuthOptions`](src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs) set `ValidateOnStart => false` so Function Apps remain deployable and trigger-syncable even before auth settings are provisioned. Invalid configuration is logged on startup via [`RuntimeOptionsValidationLogger<T>`](src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs) and enforced **fail-closed (HTTP 503)** at runtime on protected routes (`Auth.ConfigurationError` `application/problem+json` for APIs; branded 503 HTML page for `/manage/*`). Anonymous endpoints (`/api/about`, `/api/openapi/*`, `/manage/signed-out`, `/assets/*`) remain reachable.
> - [`OpenApiDocsOptions`](src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptions.cs) and all infrastructure/validation options validate **eagerly at startup** (`ValidateOnStart => true`). In `Production`, setting `OpenApi:Docs:EnableScalarUi = true` fails host startup.

### 2. Shared & Host-Specific App Configuration Key-Values

Default values in code are shown below so you only need to seed overrides or environment-specific values, though seeding the full initial set makes configuration explicit and dynamically tunable via `Edc:Sentinel`.

#### Sentinel & Shared Infrastructure / Telemetry (Public & Admin)

| Key | Type / Format | Initial / Default Value | Notes |
| :--- | :--- | :--- | :--- |
| `Edc:Sentinel` | String | `1` | Increment/change to trigger a 5-minute `refreshAll` reload across hosts |
| `EDC_STORAGE_BLOB_ENDPOINT` | URI | - | Preferred Managed Identity blob endpoint (or set `EDC_STORAGE_ACCOUNT_NAME` or `ConnectionStrings:BlobStorage`) |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Key Vault Ref / String | *(Key Vault secret reference)* | Application Insights telemetry connection string |
| `APPLICATIONINSIGHTS_INCLUDE_VERSION` | Boolean | `false` | Set `true` to append `:<version>` to the OpenTelemetry `service.name` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | URI (Optional) | *(Leave unset in Azure)* | OTLP gRPC collector endpoint (used primarily for local dev, e.g. `http://localhost:18889`) |

#### Schema Registry (`Blob:Schema` — [`BlobSchemaRegistryOptions`](src/EstateDataCollection.Infrastructure/Registry/BlobSchemaRegistryOptions.cs), Public & Admin)

| Key | Initial / Default Value |
| :--- | :--- |
| `Blob:Schema:ContainerName` | `schemas` |
| `Blob:Schema:DraftContainerName` | `draft-schemas` |
| `Blob:Schema:DraftErrorBlobSuffix` | `.error.json` |
| `Blob:Schema:CacheKey` | `schema:{schemaName}:v{version}` |
| `Blob:Schema:SchemaBlobDirectory` | `{schemaName}/v{version}.schema.json` |
| `Blob:Schema:MetaBlobDirectory` | `{schemaName}/v{version}.meta.json` |
| `Blob:Schema:RulesBlobDirectory` | `{schemaName}/v{version}.rules.json` |
| `Blob:Schema:LogicBlobDirectory` | `{schemaName}/v{version}.logic.json` |
| `Blob:Schema:OdcsBlobDirectory` | `{schemaName}/v{version}.odcs.yaml` |
| `Blob:Schema:ValidFixturesBlobDirectory` | `{schemaName}/v{version}.valid.json` |
| `Blob:Schema:InvalidFixturesBlobDirectory` | `{schemaName}/v{version}.invalid.json` |

#### Submission Landing Zone (`Blob:Submission` — [`BlobSubmissionRepositoryOptions`](src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionRepositoryOptions.cs), Public & Admin)

| Key | Initial / Default Value |
| :--- | :--- |
| `Blob:Submission:PayloadContainerName` | `payloads` |
| `Blob:Submission:ProcessedContainerName` | `processed` |
| `Blob:Submission:SessionBlobNameFormat` | `{submissionId}/session.json` |
| `Blob:Submission:PayloadBlobNameFormat` | `{submissionId}/draft.json` |
| `Blob:Submission:DraftBlobPrefixFormat` | `{submissionId}/drafts/` |
| `Blob:Submission:AuditBlobPrefixFormat` | `{submissionId}/audit/` |
| `Blob:Submission:ProcessedBlobNameFormat` | `urn={urn}/schema={schemaName}/v={schemaVersion}/{submissionId}.json` |

#### Request Security (`Security:RequestSizeLimit` — [`RequestSizeLimitOptions`](src/EstateDataCollection.Common.Web/Models/Options/RequestSizeLimitOptions.cs), Public & Admin)

| Key | Initial / Default Value | Constraints |
| :--- | :--- | :--- |
| `Security:RequestSizeLimit:MaxSizeMb` | `15` | Integer between `1` and `100` |

#### Dynamic Validation & Rule Engines (`Validation` — [`ValidationOptions`](src/EstateDataCollection.Application/Models/Options/ValidationOptions.cs), Public & Admin)

| Key | Initial / Default Value | Notes |
| :--- | :--- | :--- |
| `Validation:EnabledEngines:0` | `jsonlogic` | Indexed array (`0`, `1`, …) of enabled rule engines |
| `Validation:EnabledEngines:1` | `cel` | |
| `Validation:DefaultEngine` | `jsonlogic` | Engine used when a rule omits `engine` |
| `Validation:UnknownEngineBehavior` | `Fail` | `Fail` or `Skip` |
| `Validation:RunQualityRulesOnDraftUpdate` | `true` | Evaluates JsonLogic/CEL on `PUT /api/submissions/{id}` |
| `Validation:ValidateIdentifierOnDraftUpdate` | `true` | Checks establishment identifier extraction during draft saves |
| `Validation:TreatWarningsAsErrors` | `false` | Promotes `Severity = "WARNING"` rule findings to blocking errors |
| `Validation:RequireFormatValidation` | `true` | Enforces JSON Schema `format` annotations (`email`, `date-time`, etc.) |
| `Validation:RequireUrnOnFinalise` | `true` | Default identifier requirement when a schema omits explicit `IdentifierConfig` |
| `Validation:UrnJsonPaths:0` | `school.urn` | Fallback JSON paths searched when no explicit `JsonPointer` is configured |
| `Validation:UrnJsonPaths:1` | `urn` | |
| `Validation:CelMaxIterations` | `10000` | Maximum loop/comprehension iterations per CEL evaluation |
| `Validation:AllowedMetaSchemas:0`..`:5` | Draft `2020-12` & `draft-07` URIs | See [`ValidationOptions.cs`](src/EstateDataCollection.Application/Models/Options/ValidationOptions.cs#L57-L65) for the 6 default URIs |

#### Public API Authentication (`Security:PublicAuth` — [`PublicAuthOptions`](src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs), Public host only)

| Key | Initial / Default Value | Non-Dev/Testing Constraints & Notes |
| :--- | :--- | :--- |
| `Security:PublicAuth:Mode` | `Disabled` | Allowed values: `Disabled` *(Dev/Testing only)*, `GatewaySubscriptionKey`, `OAuth2`, `SubscriptionKeyOrOAuth2` *(recommended Prod transition mode; OAuth prioritised over subscription key)*, `OAuth2AndSubscriptionKey`. *(Legacy boolean `Enabled` is still accepted for backwards compatibility, but `Mode=Disabled` with `Enabled=true` is rejected.)* |
| `Security:PublicAuth:RequireActorOnAuthenticatedRoutes` | `true` | Must remain `true` in non-Dev/Testing environments; rejects unidentifiable callers with HTTP `401` |
| `Security:PublicAuth:TrustGatewayIdentityHeaders` | *(auto)* | Defaults to `true` unless `Mode = OAuth2`. Cannot be `true` when `Mode = OAuth2` |
| `Security:PublicAuth:AllowSubscriptionKeyQueryParam` | *(auto)* | Defaults to `true` in `Development`/`Testing`, `false` elsewhere. Cannot be `true` outside `Development`/`Testing` |
| `Security:PublicAuth:Issuer` | — | **Required** when OAuth 2.0 is active (`OAuth2`, `SubscriptionKeyOrOAuth2`, `OAuth2AndSubscriptionKey`). Must reference a specific tenant in hosted environments (`/common`, `/organizations`, `/consumers` are rejected) |
| `Security:PublicAuth:ValidIssuers:0`… | `[]` | Optional additional valid OAuth 2.0 `iss` values |
| `Security:PublicAuth:Audience` | — | **Required** (or `ValidAudiences`) when OAuth 2.0 is active (e.g. `api://<client-id>`) |
| `Security:PublicAuth:ValidAudiences:0`… | `[]` | Optional additional valid OAuth 2.0 `aud` values |
| `Security:PublicAuth:OidcDiscoveryUrl` | — | **Required** when OAuth 2.0 is active; must be an HTTPS absolute URI in hosted environments (e.g. `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration`) |
| `Security:PublicAuth:RequiredScopes:0`… | `[]` | Optional delegated scopes (`scp`/`scope`) required on Bearer tokens; leave empty for pure M2M `client_credentials` tokens that omit `scp` |
| `Security:PublicAuth:RequiredRoles:0`… | `[]` | Optional app roles (`roles`/`role`) required on M2M Bearer tokens (e.g. `Edc.Public.Consume`) |
| `Security:PublicAuth:ClockSkewSeconds` | `60` | Integer between `0` and `600` |
| `Security:PublicAuth:RequireHttpsMetadata` | `true` | Must remain `true` in non-Dev/Testing environments |
| `Security:PublicAuth:SubscriptionKeyHeader` | `Ocp-Apim-Subscription-Key` | Primary HTTP header carrying the FaUAPI / APIM subscription key |
| `Security:PublicAuth:SubscriptionKeyQueryParam` | `subscription-key` | Query parameter name used only when `AllowSubscriptionKeyQueryParam` is allowed |
| `Security:PublicAuth:SubscriptionIdHeader` | `X-FaUAPI-Subscription-Id` | APIM-forwarded subscription ID header |
| `Security:PublicAuth:SubscriptionNameHeader` | `X-FaUAPI-Subscription-Name` | APIM-forwarded subscription/surveyor display name header |
| `Security:PublicAuth:ClientIdHeader` | `X-FaUAPI-Client-Id` | APIM-forwarded OAuth client/consumer ID header |
| `Security:PublicAuth:ActorNameMap:<id-or-fingerprint>` | `{}` | Optional map from OAuth client ID, APIM subscription ID, or key fingerprint (`fauapi-key:<12hex>`) to a friendly display name *(legacy alias `SubscriptionKeySurveyorMap` is also read)* |

#### Public OpenAPI & Scalar Documentation (`OpenApi:Docs` — [`OpenApiDocsOptions`](src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptions.cs), Public host only)

| Key | Initial / Default Value | Constraints & Notes |
| :--- | :--- | :--- |
| `OpenApi:Docs:EnableSpecEndpoints` | `true` | Enables `/api/openapi/{documentName}.json` and `.yaml` |
| `OpenApi:Docs:EnableScalarUi` | *(null)* | Interactive Scalar UI at `/api/scalar/`. When unset, enabled only in `Development`. **Cannot be `true` in `Production`** (fails host startup) |
| `OpenApi:Docs:EnableTryItOut` | `true` | Enables Scalar's interactive "Try it out" request runner |
| `OpenApi:Docs:SpecVersion` | `3.0` | Must be `"3.0"` (default, broadest APIM/FaUAPI compatibility) or `"3.1"` |
| `OpenApi:Docs:FaUApiGatewayUrl` | — | Optional FaUAPI gateway base URL added to OpenAPI `servers` (must be HTTPS outside `Development`/`Testing`) |
| `OpenApi:Docs:FaUApiOAuthTokenUrl` | — | Optional FaUAPI OAuth 2.0 `client_credentials` token endpoint URL (must be HTTPS outside `Development`/`Testing`) |
| `OpenApi:Docs:FaUApiOAuthScope` | — | Optional OAuth 2.0 scope documented on the `FaUApiOAuth2` scheme |
| `OpenApi:Docs:IncludeOAuth2SecurityScheme` | *(null)* | Explicit toggle for `FaUApiOAuth2` in `components.securitySchemes` (auto-enabled when token URL or scope is set) |
| `OpenApi:Docs:RequireOAuth2WithSubscriptionKey` | `false` | When `true` and OAuth 2.0 is included, documents both Subscription Key AND OAuth 2.0 as required together |
| `OpenApi:Docs:WikiBaseUrl` | — | Optional base URL emitted as OpenAPI `externalDocs` links |
| `OpenApi:Docs:ExternalDocsDescription` | `Estate Data Collection API Wiki & Integration Guides` | Description shown alongside root `externalDocs` when `WikiBaseUrl` is set |

#### Admin Portal & Automation API Authentication (`Security:AdminAuth` — [`AdminAuthOptions`](src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs), Admin host only)

| Key | Initial / Default Value | Non-Dev/Testing Constraints & Notes |
| :--- | :--- | :--- |
| `Security:AdminAuth:Mode` | `Disabled` | Allowed values: `Disabled` *(Dev/Testing only)* or `EasyAuth` *(required in hosted environments)*. *(Legacy boolean `Enabled` is retained for backwards compatibility, but `Mode=Disabled` with `Enabled=true` is rejected.)* |
| `Security:AdminAuth:AllowedTenantIds:0`… | `[]` | **Required** in non-Dev/Testing environments: at least one Microsoft Entra ID tenant GUID (`tid` claim) |
| `Security:AdminAuth:RequirePlatformEasyAuthEnvVar` | `true` | Must remain `true` in non-Dev/Testing environments (requires `WEBSITE_AUTH_ENABLED=True` on the Function App) |
| `Security:AdminAuth:AllowSyntheticEasyAuthHeaders` | `false` | Dev/Testing-only escape hatch for synthetic `X-MS-CLIENT-PRINCIPAL` headers; **forbidden (`false` required)** in non-Dev/Testing environments |
| `Security:AdminAuth:EnforceUiSameOriginCsrf` | `true` | Must remain `true` in non-Dev/Testing environments; enforces `Origin`/`Referer`/`Sec-Fetch-Site` on state-changing `/manage/*` requests |
| `Security:AdminAuth:RoleMappings:Operator` | `Edc.Admin.Operator` | **Required non-empty** in non-Dev/Testing environments; comma/semicolon-separated Entra App Role names and/or Security Group GUIDs. Fails closed if blank |
| `Security:AdminAuth:RoleMappings:Automation` | `Edc.Admin.Automation` | **Required non-empty** in non-Dev/Testing environments; comma/semicolon-separated Entra App Role names and/or Security Group GUIDs for `/api/*` |
| `Security:AdminAuth:LoginPath` | `/.auth/login/aad` | App Service Easy Auth login callback path for browser redirects |
| `Security:AdminAuth:LogoutPath` | `/.auth/logout` | App Service Easy Auth logout entry point (redirects to `/manage/signed-out`) |
| `Security:AdminAuth:AutomationJwt:Issuer` | — | **Required** (or `ValidIssuers`) in non-Dev/Testing environments for `/api/*` Bearer JWT validation; must reference a specific tenant |
| `Security:AdminAuth:AutomationJwt:ValidIssuers:0`… | `[]` | Optional additional valid `iss` values for `/api/*` tokens |
| `Security:AdminAuth:AutomationJwt:Audience` | — | **Required** (or `ValidAudiences`) in non-Dev/Testing environments for `/api/*` Bearer JWT validation |
| `Security:AdminAuth:AutomationJwt:ValidAudiences:0`… | `[]` | Optional additional valid `aud` values for `/api/*` tokens |
| `Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl` | — | **Required** in non-Dev/Testing environments; must be an HTTPS absolute URI (e.g. `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration`) |
| `Security:AdminAuth:AutomationJwt:RequiredScopes:0`… | `[]` | Optional global scopes required on Admin `/api/*` Bearer tokens |
| `Security:AdminAuth:AutomationJwt:RequiredRoles:0`… | `[]` | Optional global roles required on Admin `/api/*` Bearer tokens (in addition to `RoleMappings:Automation`) |
| `Security:AdminAuth:AutomationJwt:ClockSkewSeconds` | `60` | Integer between `0` and `600` |
| `Security:AdminAuth:AutomationJwt:RequireHttpsMetadata` | `true` | Must remain `true` in non-Dev/Testing environments |

### 3. Initial JSON Import Template

To seed a new Azure App Configuration store in one step (e.g. via **Configuration explorer → Import/Export → JSON** or `az appconfig kv import --separator ":" --format json`), save and import the following initial template after replacing the `<...>` environment placeholders. When Public and Admin share one App Configuration store, host-specific sections (`OpenApi:Docs`, `Security:PublicAuth`, `Security:AdminAuth`) are only bound by the host that registers that option type:

```json
{
  "Edc": {
    "Sentinel": "1"
  },
  "EDC_STORAGE_BLOB_ENDPOINT": "https://<storage-account>.blob.core.windows.net",
  "APPLICATIONINSIGHTS_INCLUDE_VERSION": false,
  "Blob": {
    "Schema": {
      "ContainerName": "schemas",
      "DraftContainerName": "draft-schemas",
      "DraftErrorBlobSuffix": ".error.json",
      "CacheKey": "schema:{schemaName}:v{version}",
      "SchemaBlobDirectory": "{schemaName}/v{version}.schema.json",
      "MetaBlobDirectory": "{schemaName}/v{version}.meta.json",
      "RulesBlobDirectory": "{schemaName}/v{version}.rules.json",
      "LogicBlobDirectory": "{schemaName}/v{version}.logic.json",
      "OdcsBlobDirectory": "{schemaName}/v{version}.odcs.yaml",
      "ValidFixturesBlobDirectory": "{schemaName}/v{version}.valid.json",
      "InvalidFixturesBlobDirectory": "{schemaName}/v{version}.invalid.json"
    },
    "Submission": {
      "PayloadContainerName": "payloads",
      "ProcessedContainerName": "processed",
      "SessionBlobNameFormat": "{submissionId}/session.json",
      "PayloadBlobNameFormat": "{submissionId}/draft.json",
      "DraftBlobPrefixFormat": "{submissionId}/drafts/",
      "AuditBlobPrefixFormat": "{submissionId}/audit/",
      "ProcessedBlobNameFormat": "urn={urn}/schema={schemaName}/v={schemaVersion}/{submissionId}.json"
    }
  },
  "OpenApi": {
    "Docs": {
      "EnableSpecEndpoints": true,
      "EnableScalarUi": false,
      "EnableTryItOut": true,
      "SpecVersion": "3.0",
      "FaUApiGatewayUrl": "",
      "FaUApiOAuthTokenUrl": "",
      "FaUApiOAuthScope": "",
      "RequireOAuth2WithSubscriptionKey": false,
      "WikiBaseUrl": "",
      "ExternalDocsDescription": "Estate Data Collection API Wiki & Integration Guides"
    }
  },
  "Security": {
    "RequestSizeLimit": {
      "MaxSizeMb": 15
    },
    "PublicAuth": {
      "Mode": "SubscriptionKeyOrOAuth2",
      "RequireActorOnAuthenticatedRoutes": true,
      "AllowSubscriptionKeyQueryParam": false,
      "Issuer": "https://login.microsoftonline.com/<tenant-id>/v2.0",
      "Audience": "api://<public-api-client-id>",
      "OidcDiscoveryUrl": "https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration",
      "RequiredScopes": [],
      "RequiredRoles": ["Edc.Public.Consume"],
      "ClockSkewSeconds": 60,
      "RequireHttpsMetadata": true,
      "SubscriptionKeyHeader": "Ocp-Apim-Subscription-Key",
      "SubscriptionIdHeader": "X-FaUAPI-Subscription-Id",
      "SubscriptionNameHeader": "X-FaUAPI-Subscription-Name",
      "ClientIdHeader": "X-FaUAPI-Client-Id"
    },
    "AdminAuth": {
      "Mode": "EasyAuth",
      "AllowedTenantIds": ["<tenant-id>"],
      "RequirePlatformEasyAuthEnvVar": true,
      "AllowSyntheticEasyAuthHeaders": false,
      "EnforceUiSameOriginCsrf": true,
      "RoleMappings": {
        "Operator": "Edc.Admin.Operator",
        "Automation": "Edc.Admin.Automation"
      },
      "LoginPath": "/.auth/login/aad",
      "LogoutPath": "/.auth/logout",
      "AutomationJwt": {
        "Issuer": "https://login.microsoftonline.com/<tenant-id>/v2.0",
        "Audience": "api://<admin-api-client-id>",
        "OidcDiscoveryUrl": "https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration",
        "RequiredScopes": [],
        "RequiredRoles": [],
        "ClockSkewSeconds": 60,
        "RequireHttpsMetadata": true
      }
    }
  },
  "Validation": {
    "EnabledEngines": ["jsonlogic", "cel"],
    "DefaultEngine": "jsonlogic",
    "UnknownEngineBehavior": "Fail",
    "RunQualityRulesOnDraftUpdate": true,
    "ValidateIdentifierOnDraftUpdate": true,
    "TreatWarningsAsErrors": false,
    "RequireFormatValidation": true,
    "RequireUrnOnFinalise": true,
    "UrnJsonPaths": ["school.urn", "urn"],
    "CelMaxIterations": 10000,
    "AllowedMetaSchemas": [
      "https://json-schema.org/draft/2020-12/schema",
      "http://json-schema.org/draft/2020-12/schema",
      "http://json-schema.org/draft-07/schema#",
      "https://json-schema.org/draft-07/schema#",
      "http://json-schema.org/draft-07/schema",
      "https://json-schema.org/draft-07/schema"
    ]
  }
}
```

## Azure Deployment (Flex Consumption)

See the complete guide in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) and [ADR 0006](docs/decisions/0006-flex-consumption-self-contained-deployment.md).

- **Self-contained `linux-x64` packages:** Published via `.github/actions/setup-and-test/action.yml` for `EstateDataCollection.AzureFunctions.Public` (`edc-functions-public-linux-x64.zip`) and `EstateDataCollection.AzureFunctions.Admin` (`edc-functions-admin-linux-x64.zip`), which includes both the Admin API and SSR Admin Portal.
- **`FUNCTIONS_WORKER_RUNTIME`:** Do **not** set in Flex Consumption App Settings (managed at the platform `functionAppConfig` runtime level).
- **Storage auth:** Supports Managed Identity (`AzureWebJobsStorage__accountName`, `EDC_STORAGE_BLOB_ENDPOINT` / `EDC_STORAGE_ACCOUNT_NAME`) or connection strings (`ConnectionStrings__BlobStorage`).
