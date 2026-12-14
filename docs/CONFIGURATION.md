# Azure App Configuration & Options Reference

Both `EstateDataCollection.AzureFunctions.Public` and `EstateDataCollection.AzureFunctions.Admin` share a single centralised configuration model ([ADR 0007](decisions/0007-centralised-configuration-and-strongly-typed-options.md)) wired via [`AzureAppConfigurationExtensions.AddAppConfiguration`](../src/EstateDataCollection.Infrastructure/Configuration/AzureAppConfigurationExtensions.cs) and registered via [`ConfigOptionsExtensions.AddConfigOptions`](../src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs).

---

## 1. Host Bootstrap Environment Variables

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
> - [`PublicAuthOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs) and [`AdminAuthOptions`](../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs) set `ValidateOnStart => false` so Function Apps remain deployable and trigger-syncable even before auth settings are provisioned. Invalid configuration is logged on startup via [`RuntimeOptionsValidationLogger<T>`](../src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs) and enforced **fail-closed (HTTP 503)** at runtime on protected routes (`Auth.ConfigurationError` `application/problem+json` for APIs; branded 503 HTML page for `/manage/*`). Anonymous endpoints (`/api/about`, `/api/openapi/*`, `/manage/signed-out`, `/assets/*`) remain reachable.
> - [`OpenApiDocsOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptions.cs) and all infrastructure/validation options validate **eagerly at startup** (`ValidateOnStart => true`). In `Production`, setting `OpenApi:Docs:EnableScalarUi = true` fails host startup.

---

## 2. Shared & Host-Specific App Configuration Key-Values

Default values in code are shown below so you only need to seed overrides or environment-specific values, though seeding the full initial set makes configuration explicit and dynamically tunable via `Edc:Sentinel`.

### Sentinel & Shared Infrastructure / Telemetry (Public & Admin)

| Key | Type / Format | Initial / Default Value | Notes |
| :--- | :--- | :--- | :--- |
| `Edc:Sentinel` | String | `1` | Increment/change to trigger a 5-minute `refreshAll` reload across hosts |
| `EDC_STORAGE_BLOB_ENDPOINT` | URI | - | Preferred Managed Identity blob endpoint (or set `EDC_STORAGE_ACCOUNT_NAME` or `ConnectionStrings:BlobStorage`) |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Key Vault Ref / String | *(Key Vault secret reference)* | Application Insights telemetry connection string |
| `APPLICATIONINSIGHTS_INCLUDE_VERSION` | Boolean | `false` | Set `true` to append `:<version>` to the OpenTelemetry `service.name` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | URI (Optional) | *(Leave unset in Azure)* | OTLP gRPC collector endpoint (used primarily for local dev, e.g. `http://localhost:18889`) |

### Schema Registry (`Blob:Schema` — [`BlobSchemaRegistryOptions`](../src/EstateDataCollection.Infrastructure/Registry/BlobSchemaRegistryOptions.cs), Public & Admin)

| Key | Initial / Default Value |
| :--- | :--- |
| `Blob:Schema:ContainerName` | `schemas` |
| `Blob:Schema:DraftContainerName` | `draft-schemas` |
| `Blob:Schema:DraftErrorBlobSuffix` | `.error.json` |
| `Blob:Schema:CacheKey` | `schema:{schemaName}:v{version}` |
| `Blob:Schema:SchemaBlobDirectory` | `{schemaName}/v{version}.schema.json` |
| `Blob:Schema:MetaBlobDirectory` | `{schemaName}/v{version}.meta.json` |
| `Blob:Schema:ErrorBlobDirectory` | `{schemaName}/v{version}.error.json` |
| `Blob:Schema:RulesBlobDirectory` | `{schemaName}/v{version}.rules.json` |
| `Blob:Schema:OdcsBlobDirectory` | `{schemaName}/v{version}.odcs.yaml` |
| `Blob:Schema:ValidFixturesBlobDirectory` | `{schemaName}/v{version}.valid.json` |
| `Blob:Schema:InvalidFixturesBlobDirectory` | `{schemaName}/v{version}.invalid.json` |

### Submission Landing Zone (`Blob:Submission` — [`BlobSubmissionRepositoryOptions`](../src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionRepositoryOptions.cs), Public & Admin)

| Key | Initial / Default Value |
| :--- | :--- |
| `Blob:Submission:PayloadContainerName` | `payloads` |
| `Blob:Submission:ProcessedContainerName` | `processed` |
| `Blob:Submission:SessionBlobNameFormat` | `{submissionId}/session.json` |
| `Blob:Submission:PayloadBlobNameFormat` | `{submissionId}/draft.json` |
| `Blob:Submission:DraftBlobPrefixFormat` | `{submissionId}/drafts/` |
| `Blob:Submission:AuditBlobPrefixFormat` | `{submissionId}/audit/` |
| `Blob:Submission:ProcessedBlobNameFormat` | `urn={establishmentIdentifier}/schema={schemaName}/v={schemaVersion}/{submissionId}/payload.json` |
| `Blob:Submission:IdentifierIndexPrefix` | `identifier-index/` |
| `Blob:Submission:ReferenceDataContainerName` | `reference-data` |

### Request Security (`Security:RequestSizeLimit` — [`RequestSizeLimitOptions`](../src/EstateDataCollection.Common.Web/Models/Options/RequestSizeLimitOptions.cs), Public & Admin)

| Key | Initial / Default Value | Constraints |
| :--- | :--- | :--- |
| `Security:RequestSizeLimit:MaxSizeMb` | `15` | Integer between `1` and `100` |

### Dynamic Validation & Rule Engines (`Validation` — [`ValidationOptions`](../src/EstateDataCollection.Application/Models/Options/ValidationOptions.cs), Public & Admin)

| Key | Initial / Default Value | Notes |
| :--- | :--- | :--- |
| `Validation:EnabledEngines:0` | `jsonlogic` | Indexed array (`0`, `1`, `2`, …) of enabled rule engines |
| `Validation:EnabledEngines:1` | `cel` | |
| `Validation:EnabledEngines:2` | `unique` | Built-in `O(N)` composite uniqueness rule engine |
| `Validation:DefaultEngine` | `jsonlogic` | Engine used when a rule omits `engine` |
| `Validation:UnknownEngineBehavior` | `Fail` | `Fail` or `Skip` |
| `Validation:RunQualityRulesOnDraftUpdate` | `true` | Evaluates quality rules on `PUT /api/submissions/{id}` |
| `Validation:ValidateIdentifierOnDraftUpdate` | `true` | Checks establishment identifier extraction during draft saves |
| `Validation:TreatWarningsAsErrors` | `false` | Promotes `Severity = "WARNING"` rule findings to blocking errors |
| `Validation:RequireFormatValidation` | `true` | Enforces JSON Schema `format` annotations (`email`, `date-time`, etc.) |
| `Validation:RequireIdentifierOnFinalise` | `true` | Default identifier requirement when a schema omits explicit `IdentifierConfig` |
| `Validation:DefaultIdentifierType` | `URN` | Default identifier type label when a schema omits explicit `IdentifierConfig.Type` |
| `Validation:DefaultIdentifierJsonPaths:0` | `school.urn` | Ordered fallback JSON paths searched when no explicit `JsonPointer` is configured |
| `Validation:DefaultIdentifierJsonPaths:1` | `urn` | |
| `Validation:DefaultIdentifierPointerFallback` | `/urn` | Fallback JSON Pointer reported in diagnostics when no explicit or matched pointer exists |
| `Validation:CelMaxIterations` | `10000` | Maximum loop/comprehension iterations per CEL evaluation |
| `Validation:FloatArtifactEpsilon` | `1e-9` | Automatic floating-point comparison tolerance to absorb IEEE-754 rounding noise |
| `Validation:CurrencyRoundingTolerance` | *(null)* | Optional global currency rounding tolerance override (e.g. `0.005`) |
| `Validation:ReferenceDataLocalPath` | *(null)* | Optional local directory searched for reference datasets during offline dev/test |
| `Validation:ReferenceDataCacheSeconds` | `300` | In-memory cache TTL (seconds) for loaded reference datasets |
| `Validation:WorkflowStepDefaults:<stepName>` | `{}` *(all optional steps `false`)* | Instance-level default on/off switches keyed by step address (e.g. `payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`). Overrides step code `DefaultEnabled`; overridden by `ContractGroups:Groups:<name>:StepDefaults` and per-schema `SchemaValidationPolicy.Steps` |
| `Validation:AllowedMetaSchemas:0`..`:5` | Draft `2020-12` & `draft-07` URIs | See [`ValidationOptions.cs`](../src/EstateDataCollection.Application/Models/Options/ValidationOptions.cs#L54-L62) for the 6 default URIs |

### Contract Groups (`ContractGroups` — [`ContractGroupOptions`](../src/EstateDataCollection.Application/Models/Options/ContractGroupOptions.cs), Public & Admin)

Platform-owned contract group profiles ([ADR 0029](decisions/0029-contract-groups-semver-update-policies-and-analyser-profiles.md)). Individual ODCS YAML or JSON Schema files cannot override group `UpdatePolicy` or `AnalyserProfile` settings.

| Key | Initial / Default Value | Notes |
| :--- | :--- | :--- |
| `ContractGroups:DefaultGroup` | `submission` | Default group assigned when a contract omits a group namespace |
| `ContractGroups:Groups:<name>:DefaultPipelineKey` | `submission` / `qa-ingest` / `qa-results` | Default workflow pipeline key for schemas in this group (unless overridden by `SchemaValidationPolicy.WorkflowPipelineKey`). For `submission`, the built-in `DefaultPipelineKey` is `"submission"`, which resolves to the `"Default"` built-in pipeline at runtime when no custom `"submission"` pipeline is registered |
| `ContractGroups:Groups:<name>:PermissionPolicy` | *(null)* | Reserved permission policy metadata (per-group RBAC enforcement is deferred to a follow-up phase per ADR 0029) |
| `ContractGroups:Groups:<name>:StepDefaults:<stepName>` | `{}` (`submission`) / `identifier-extraction`, `cross-submission-enrichment`, `cde-view-enrichment` = `false` (`qa-*`) | Group-level default on/off switches per workflow step address; layered between `Validation:WorkflowStepDefaults` and per-schema `workflow.steps` |
| `ContractGroups:Groups:<name>:AnalyserProfile:IdentifierAlignment` | `Error` (`submission`) / `Off` (`qa-*`) | Severity (`Off`, `Warning`, `Error`) for establishment identifier alignment checks |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleFieldExistence` | `Error` | Severity (`Off`, `Warning`, `Error`) for missing schema property references in rules |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleFieldCasing` | `Error` | Severity (`Off`, `Warning`, `Error`) for property casing typos in rules |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleTargetPaths` | `Error` | Severity (`Off`, `Warning`, `Error`) for invalid or mis-cased `rule.path` targets |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleDependencies` | `Error` | Severity (`Off`, `Warning`, `Error`) for missing, later-stage, or cyclic `DependsOn` graphs |
| `ContractGroups:Groups:<name>:AnalyserProfile:EnumLiterals` | `Error` | Severity (`Off`, `Warning`, `Error`) for rule literal comparisons violating schema `enum` / `const` |
| `ContractGroups:Groups:<name>:AnalyserProfile:ThresholdInversions` | `Warning` | Severity (`Off`, `Warning`, `Error`) for inverted numeric bounds or severity thresholds |
| `ContractGroups:Groups:<name>:AnalyserProfile:RequiredVsOptionalConflicts` | `Warning` | Severity (`Off`, `Warning`, `Error`) for required vs. conditional-optional rule contradictions |
| `ContractGroups:Groups:<name>:AnalyserProfile:DisabledStepAmbientReferences` | `Warning` | Severity (`Off`, `Warning`, `Error`) for rules referencing ambient roots whose producer step is disabled |
| `ContractGroups:Groups:<name>:UpdatePolicy:AutoIncrementInternalVersion` | `true` | Always allocates the next monotonic integer version (`v1`, `v2`, …) on accepted ingestion |
| `ContractGroups:Groups:<name>:UpdatePolicy:AutoIncrementPatchWhenSameOrLower` | `false` (`true` for `qa-results`) | Automatically bumps the incoming SemVer patch segment when `SameOrLower` instead of rejecting |
| `ContractGroups:Groups:<name>:UpdatePolicy:InitialVersion` | `StageAsValidated` (`AutoActivate` for `qa-results`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for the first version of a schema |
| `ContractGroups:Groups:<name>:UpdatePolicy:Patch` | `StageAsValidated` (`AutoActivate` for `qa-*`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for SemVer `Patch` bumps |
| `ContractGroups:Groups:<name>:UpdatePolicy:Minor` | `StageAsValidated` (`AutoActivate` for `qa-results`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for SemVer `Minor` bumps |
| `ContractGroups:Groups:<name>:UpdatePolicy:Major` | `StageAsValidated` | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for SemVer `Major` bumps |
| `ContractGroups:Groups:<name>:UpdatePolicy:SameOrLower` | `Reject` (`AutoActivate` for `qa-results`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) when incoming SemVer `<=` latest |
| `ContractGroups:Groups:<name>:UpdatePolicy:MissingEffectiveDate` | `WarnAndPrompt` (`DefaultToImmediateUtcNow` for `qa-results`) | Activation policy (`WarnAndPrompt`, `DefaultToImmediateUtcNow`, `RequireExplicitDate`) when `EffectiveFromUtc` is omitted |
| `ContractGroups:Groups:<name>:UpdatePolicy:ExistingActiveVersion` | `WarnAndPrompt` (`AutoRetirePrevious` for `qa-results`) | Conflict policy (`WarnAndPrompt`, `AutoRetirePrevious`, `AutoDeprecatePrevious`, `AllowParallel`, `Block`) when another version is already `Active` |
| `ContractGroups:Groups:<name>:UpdatePolicy:InFlightPinning` | `ExactVersion` (`FloatPatch` for `qa-ingest`, `FloatLatestActive` for `qa-results`) | Session schema pinning strategy (`ExactVersion`, `FloatPatch`, `FloatMinor`, `FloatLatestActive`) |

### CDE View Providers (`CdeView` — [`CdeViewOptions`](../src/EstateDataCollection.Application/Models/Options/CdeViewOptions.cs), Public & Admin)

Medal-agnostic Common Data Environment (CDE) tabular view configuration ([ADR 0030](decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)). When `CdeView:Provider` is unconfigured or set to an unsupported value, DI falls back to `NullCdeViewProvider`.

| Key | Initial / Default Value | Constraints & Notes |
| :--- | :--- | :--- |
| `CdeView:Provider` | `Null` | Selects the active `ICdeViewProvider`: `Null` (`NullCdeViewProvider`, default fail-safe) or `BlobStatic` (`BlobStaticCdeViewProvider`). Falls back to `NullCdeViewProvider` when unconfigured or unsupported |
| `CdeView:ContainerName` | `cde-views` | Non-empty Blob Storage container name hosting static `.csv` / `.ndjson` / `.jsonl` / `.json` view tables when `Provider = BlobStatic` |
| `CdeView:LocalPath` | *(null)* | Optional local filesystem directory searched as fallback for static view files during local development or offline testing |
| `CdeView:DefaultCacheSeconds` | `300` | Integer between `0` and `86400`; `BlobStaticCdeViewProvider` caches resolved static view path/blob locations in `IMemoryCache` for `CacheSeconds ?? DefaultCacheSeconds` (bypassed when `<= 0`, evicting stale entries if a cached file disappears; rows are streamed on demand without a configured `SizeLimit`) |
| `CdeView:MaxMaterializedRows` | `10000` | Integer between `1` and `1000000`; cap on rows materialised per view into `ambient.cde.<alias>` (emits structured warning and truncates when exceeded) |

### Public API Authentication (`Security:PublicAuth` — [`PublicAuthOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs), Public host only)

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

### Public OpenAPI & Scalar Documentation (`OpenApi:Docs` — [`OpenApiDocsOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptions.cs), Public host only)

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

### Admin Portal & Automation API Authentication (`Security:AdminAuth` — [`AdminAuthOptions`](../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs), Admin host only)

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

---

## 3. Initial JSON Import Template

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
      "ErrorBlobDirectory": "{schemaName}/v{version}.error.json",
      "RulesBlobDirectory": "{schemaName}/v{version}.rules.json",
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
      "ProcessedBlobNameFormat": "urn={establishmentIdentifier}/schema={schemaName}/v={schemaVersion}/{submissionId}/payload.json",
      "IdentifierIndexPrefix": "identifier-index/",
      "ReferenceDataContainerName": "reference-data"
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
    "EnabledEngines": ["jsonlogic", "cel", "unique"],
    "DefaultEngine": "jsonlogic",
    "UnknownEngineBehavior": "Fail",
    "RunQualityRulesOnDraftUpdate": true,
    "ValidateIdentifierOnDraftUpdate": true,
    "TreatWarningsAsErrors": false,
    "RequireFormatValidation": true,
    "RequireIdentifierOnFinalise": true,
    "DefaultIdentifierType": "URN",
    "DefaultIdentifierJsonPaths": ["school.urn", "urn"],
    "DefaultIdentifierPointerFallback": "/urn",
    "CelMaxIterations": 10000,
    "FloatArtifactEpsilon": 1e-9,
    "ReferenceDataCacheSeconds": 300,
    "WorkflowStepDefaults": {
      "payload-entity-enrichment": false,
      "cross-submission-enrichment": false,
      "reference-data-enrichment": false,
      "cde-view-enrichment": false
    },
    "AllowedMetaSchemas": [
      "https://json-schema.org/draft/2020-12/schema",
      "http://json-schema.org/draft/2020-12/schema",
      "http://json-schema.org/draft-07/schema#",
      "https://json-schema.org/draft-07/schema#",
      "http://json-schema.org/draft-07/schema",
      "https://json-schema.org/draft-07/schema"
    ]
  },
  "ContractGroups": {
    "DefaultGroup": "submission",
    "Groups": {
      "submission": {
        "DefaultPipelineKey": "submission",
        "PermissionPolicy": null,
        "StepDefaults": {},
        "AnalyserProfile": {
          "IdentifierAlignment": "Error",
          "RuleFieldExistence": "Error",
          "RuleFieldCasing": "Error",
          "RuleTargetPaths": "Error",
          "RuleDependencies": "Error",
          "EnumLiterals": "Error",
          "ThresholdInversions": "Warning",
          "RequiredVsOptionalConflicts": "Warning",
          "DisabledStepAmbientReferences": "Warning"
        },
        "UpdatePolicy": {
          "AutoIncrementInternalVersion": true,
          "AutoIncrementPatchWhenSameOrLower": false,
          "InitialVersion": "StageAsValidated",
          "Patch": "StageAsValidated",
          "Minor": "StageAsValidated",
          "Major": "StageAsValidated",
          "SameOrLower": "Reject",
          "MissingEffectiveDate": "WarnAndPrompt",
          "ExistingActiveVersion": "WarnAndPrompt",
          "InFlightPinning": "ExactVersion"
        }
      },
      "qa-ingest": {
        "DefaultPipelineKey": "qa-ingest",
        "PermissionPolicy": null,
        "StepDefaults": {
          "identifier-extraction": false,
          "cross-submission-enrichment": false,
          "cde-view-enrichment": false
        },
        "AnalyserProfile": {
          "IdentifierAlignment": "Off",
          "RuleFieldExistence": "Error",
          "RuleFieldCasing": "Error",
          "RuleTargetPaths": "Error",
          "RuleDependencies": "Error",
          "EnumLiterals": "Error",
          "ThresholdInversions": "Warning",
          "RequiredVsOptionalConflicts": "Warning",
          "DisabledStepAmbientReferences": "Warning"
        },
        "UpdatePolicy": {
          "AutoIncrementInternalVersion": true,
          "AutoIncrementPatchWhenSameOrLower": false,
          "InitialVersion": "StageAsValidated",
          "Patch": "AutoActivate",
          "Minor": "StageAsValidated",
          "Major": "StageAsValidated",
          "SameOrLower": "Reject",
          "MissingEffectiveDate": "WarnAndPrompt",
          "ExistingActiveVersion": "WarnAndPrompt",
          "InFlightPinning": "FloatPatch"
        }
      },
      "qa-results": {
        "DefaultPipelineKey": "qa-results",
        "PermissionPolicy": null,
        "StepDefaults": {
          "identifier-extraction": false,
          "cross-submission-enrichment": false,
          "cde-view-enrichment": false
        },
        "AnalyserProfile": {
          "IdentifierAlignment": "Off",
          "RuleFieldExistence": "Error",
          "RuleFieldCasing": "Error",
          "RuleTargetPaths": "Error",
          "RuleDependencies": "Error",
          "EnumLiterals": "Error",
          "ThresholdInversions": "Warning",
          "RequiredVsOptionalConflicts": "Warning",
          "DisabledStepAmbientReferences": "Warning"
        },
        "UpdatePolicy": {
          "AutoIncrementInternalVersion": true,
          "AutoIncrementPatchWhenSameOrLower": true,
          "InitialVersion": "AutoActivate",
          "Patch": "AutoActivate",
          "Minor": "AutoActivate",
          "Major": "StageAsValidated",
          "SameOrLower": "AutoActivate",
          "MissingEffectiveDate": "DefaultToImmediateUtcNow",
          "ExistingActiveVersion": "AutoRetirePrevious",
          "InFlightPinning": "FloatLatestActive"
        }
      }
    }
  },
  "CdeView": {
    "Provider": "Null",
    "ContainerName": "cde-views",
    "LocalPath": "",
    "DefaultCacheSeconds": 300,
    "MaxMaterializedRows": 10000
  }
}
```
