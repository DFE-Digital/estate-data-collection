# Azure App Configuration & Options Reference

Both `EstateDataCollection.AzureFunctions.Public` and `EstateDataCollection.AzureFunctions.Admin` share a single centralised configuration model ([ADR 0007](decisions/0007-centralised-configuration-and-strongly-typed-options.md)) wired via [`AzureAppConfigurationExtensions.AddAppConfiguration`](../src/EstateDataCollection.Infrastructure/Configuration/AzureAppConfigurationExtensions.cs) and registered via [`ConfigOptionsExtensions.AddConfigOptions`](../src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs).

---

## 1. Host Bootstrap Environment Variables

Set these on each Function App (or in `local.settings.json` / shell when testing against cloud App Configuration) so the host can authenticate and connect before loading remote keys:

| Variable | Consuming App | Required | Purpose | Example |
| :--- | :--- | :--- | :--- | :--- |
| `AZURE_APPCONFIGURATION_ENDPOINT` | `Shared` | Yes (to enable App Config) | Store URI (also accepts `AZURE_APP_CONFIGURATION_ENDPOINT` or `EDC_APPCONFIG_ENDPOINT`) | `https://appcs-edc-dev.azconfig.io` |
| `AZURE_CLIENT_ID` | `Shared` | Only for User-Assigned MI | Client ID passed to `DefaultAzureCredential` when not using System-Assigned MI | `00000000-0000-0000-0000-000000000000` |
| `AZURE_FUNCTIONS_ENVIRONMENT` | `Shared` | Recommended | Controls environment profile stamped on `/api/about` & telemetry; any value other than `Development` or `Testing` enforces hardened auth validation rules | `Development` / `Test` / `Production` |
| `WEBSITE_AUTH_ENABLED` | `Admin` | Yes (non-Dev/Testing with `EasyAuth`) | Set automatically to `True` by Azure App Service Authentication (Easy Auth). Required before trusting `X-MS-CLIENT-PRINCIPAL` headers. Configure Easy Auth unauthenticated action as **`AllowAnonymous` (pass-through)** so `/assets/*` (CSS/JS/fonts) and `/api/*` Bearer JWT requests are not redirected to login | `True` |

> [!NOTE]
> `AddAppConfiguration` authenticates using `DefaultAzureCredential`, loads unlabeled keys (`KeyFilter: *`, `LabelFilter: Null`), resolves Azure Key Vault references with the same credential, and watches `Edc:Sentinel` every **5 minutes** (`refreshAll: true`). Ensure each Function App's Managed Identity has **App Configuration Data Reader** on the store (and **Key Vault Secrets User** for referenced secrets).

> [!IMPORTANT]
> **Fail-Closed Runtime Validation vs Startup Validation:**
> - [`PublicAuthOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs), [`AdminAuthOptions`](../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs), and Public-only [`LandingBlobStorageOptions`](../src/EstateDataCollection.Infrastructure/Persistence/Files/LandingBlobStorageOptions.cs) set `ValidateOnStart => false` so Function Apps remain deployable and trigger-syncable even before auth or Landing Storage settings are provisioned. Invalid configuration is logged on startup via [`RuntimeOptionsValidationLogger<T>`](../src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs) and enforced **fail-closed (HTTP 503)** at runtime (`Auth.ConfigurationError` `application/problem+json` for APIs; branded 503 HTML page for `/manage/*`; `File.StorageNotConfigured` on Public file upload/delete endpoints when `Files:Provider = AzureBlob` and Landing Storage is unconfigured). Anonymous endpoints (`/api/about`, `/api/openapi/*`, `/manage/signed-out`, `/assets/*`) remain reachable.
> - [`OpenApiDocsOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptions.cs), [`FileManagementOptions`](../src/EstateDataCollection.Application/Models/Options/FileManagementOptions.cs), and all other infrastructure/validation options validate **eagerly at startup** (`ValidateOnStart => true`). In `Production`, setting `OpenApi:Docs:EnableScalarUi = true` fails host startup.

---

## 2. Shared & Host-Specific App Configuration Key-Values

Default values in code are shown below so you only need to seed overrides or environment-specific values, though seeding the full initial set makes configuration explicit and dynamically tunable via `Edc:Sentinel`.

> **Consuming App Legend:** `Shared` = consumed at runtime by both `Public` and `Admin`; `Public` = consumed at runtime by `EstateDataCollection.AzureFunctions.Public` only; `Admin` = consumed at runtime by `EstateDataCollection.AzureFunctions.Admin` only.

### Sentinel & Shared Infrastructure / Telemetry

| Key | Consuming App | Type / Format | Initial / Default Value | Notes |
| :--- | :--- | :--- | :--- | :--- |
| `Edc:Sentinel` | `Shared` | String | `1` | Increment/change to trigger a 5-minute `refreshAll` reload across hosts |
| `EDC_STORAGE_BLOB_ENDPOINT` | `Shared` | URI | - | Preferred Managed Identity blob endpoint (or set `EDC_STORAGE_ACCOUNT_NAME` or `ConnectionStrings:BlobStorage`) |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | `Shared` | Key Vault Ref / String | *(Key Vault secret reference)* | Application Insights telemetry connection string |
| `APPLICATIONINSIGHTS_INCLUDE_VERSION` | `Shared` | Boolean | `false` | Set `true` to append `:<version>` to the OpenTelemetry `service.name` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `Shared` | URI (Optional) | *(Leave unset in Azure)* | OTLP gRPC collector endpoint (used primarily for local dev, e.g. `http://localhost:18889`) |

### Schema Registry (`Blob:Schema` — [`BlobSchemaRegistryOptions`](../src/EstateDataCollection.Infrastructure/Registry/BlobSchemaRegistryOptions.cs))

| Key | Consuming App | Initial / Default Value |
| :--- | :--- | :--- |
| `Blob:Schema:ContainerName` | `Shared` | `schemas` |
| `Blob:Schema:DraftContainerName` | `Admin` | `draft-schemas` |
| `Blob:Schema:DraftErrorBlobSuffix` | `Admin` | `.error.json` |
| `Blob:Schema:CacheKey` | `Shared` | `schema:{schemaName}:v{version}` |
| `Blob:Schema:SchemaBlobDirectory` | `Shared` | `{schemaName}/v{version}.schema.json` |
| `Blob:Schema:MetaBlobDirectory` | `Shared` | `{schemaName}/v{version}.meta.json` |
| `Blob:Schema:ErrorBlobDirectory` | `Admin` | `{schemaName}/v{version}.error.json` |
| `Blob:Schema:RulesBlobDirectory` | `Shared` | `{schemaName}/v{version}.rules.json` |
| `Blob:Schema:OdcsBlobDirectory` | `Shared` | `{schemaName}/v{version}.odcs.yaml` |
| `Blob:Schema:ValidFixturesBlobDirectory` | `Admin` | `{schemaName}/v{version}.valid.json` |
| `Blob:Schema:InvalidFixturesBlobDirectory` | `Admin` | `{schemaName}/v{version}.invalid.json` |

### Submission Landing Zone (`Blob:Submission` — [`BlobSubmissionRepositoryOptions`](../src/EstateDataCollection.Infrastructure/Persistence/BlobSubmissionRepositoryOptions.cs))

| Key | Consuming App | Initial / Default Value |
| :--- | :--- | :--- |
| `Blob:Submission:PayloadContainerName` | `Shared` | `payloads` |
| `Blob:Submission:ProcessedContainerName` | `Shared` | `processed` |
| `Blob:Submission:SessionBlobNameFormat` | `Shared` | `{submissionId}/session.json` |
| `Blob:Submission:PayloadBlobNameFormat` | `Shared` | `{submissionId}/draft.json` |
| `Blob:Submission:DraftBlobPrefixFormat` | `Shared` | `{submissionId}/drafts/` |
| `Blob:Submission:AuditBlobPrefixFormat` | `Shared` | `{submissionId}/audit/` |
| `Blob:Submission:ProcessedBlobNameFormat` | `Shared` | `urn={establishmentIdentifier}/schema={schemaName}/v={schemaVersion}/{submissionId}/payload.json` |
| `Blob:Submission:IdentifierIndexPrefix` | `Shared` | `identifier-index/` |
| `Blob:Submission:ReferenceDataContainerName` | `Shared` | `reference-data` |
| `Blob:Submission:WorkflowBookmarksContainerName` | `Shared` | `workflow-bookmarks` |
| `Blob:Submission:OrganisationsContainerName` | `Shared` | `organisations` |

### File Attachment Management (`Files` — [`FileManagementOptions`](../src/EstateDataCollection.Application/Models/Options/FileManagementOptions.cs))

Consolidated platform configuration for binary file attachment management ([ADR 0023](decisions/0023-dual-storage-file-management-and-defender-triage.md), [ADR 0033](decisions/0033-consolidated-file-configuration-composable-file-pipelines-and-oss-inspection.md)). Bound and validated eagerly at startup (`ValidateOnStart => true`) on both hosts; keys marked `Public` govern upload/triage/download behaviour executed exclusively on the Public host, while keys marked `Shared` are also enforced by Admin during schema verification, policy scheduling, and monitoring. Core file envelopes (`payloads/{submissionId}/files/meta/{fileId}.json`), clean draft binaries (`payloads/{submissionId}/files/content/{fileId}`), processed bundles (`processed/.../files/*`, `manifest.json`), and organisation security flags (`organisations/security-flags/...`) are derived automatically under `Blob:Submission`.

| Key | Consuming App | Initial / Default Value | Constraints & Notes |
| :--- | :--- | :--- | :--- |
| `Files:Provider` | `Shared` | `AzureBlob` | `AzureBlob` (default; wires Core `BlobSubmissionFileStore` / `BlobOrganisationSecurityFlagStore` on both hosts and Landing `BlobLandingBlobStore` / SAS generator on Public) or `Null` (pure Null Object fallbacks; upload initiation fails closed with HTTP `503`) |
| `Files:Enabled` | `Public` | `true` | Global kill-switch for file upload initiation (`POST /api/submissions/{id}/files`). Setting `false` blocks new uploads across all schemas without disabling triage of in-flight files |
| `Files:EnableEventGridTriggers` | `Public` | `true` | Kill-switch for Public Event Grid triage triggers (`MarkFileScanningEvent` and `ProcessFileScanVerdictEvent`) |
| `Files:DefaultSchemaFilesEnabled` | `Shared` | `false` | Default file-attachment enablement when a schema omits `filePolicy.enabled`. Keep `false` so schemas must explicitly opt in via `filePolicy.enabled: true` |
| `Files:MaxFileSizeMb` | `Shared` | `50` | Integer `1`–`2048`; monotonic platform ceiling (cannot exceed `MaxSubmissionTotalSizeMb`; schemas may only narrow, never exceed) |
| `Files:MaxSubmissionTotalSizeMb` | `Shared` | `500` | Integer `1`–`20480`; monotonic total ready-attachment size ceiling per submission |
| `Files:MaxFilesPerSubmission` | `Shared` | `100` | Integer `1`–`10000`; monotonic active attachment count ceiling per submission (cannot exceed `MaxTotalEnvelopesPerSubmission`) |
| `Files:MaxTotalEnvelopesPerSubmission` | `Shared` | `500` | Integer `1`–`50000`; anti-flooding cap across all envelopes (including `Deleted`, `Expired`, `Unsafe`, `Invalid`) per submission |
| `Files:SasExpiryMinutes` | `Public` | `15` | Integer `5`–`60`; lifetime of write-only direct-upload SAS URLs minted for Landing Storage |
| `Files:UserDelegationKeyCacheMinutes` | `Public` | `45` | Integer `5`–`110`; in-memory cache TTL for Microsoft Entra User Delegation Keys used to sign Landing Storage SAS tokens |
| `Files:ScanTimeoutMinutes` | `Shared` | `30` | Integer `1`–`1440`; threshold after which a `Scanning` file is surfaced as stale in status/readiness diagnostics and Admin UI |
| `Files:AllowClientMetadata` | `Public` | `true` | Permits caller-supplied key/value `clientMetadata` on file upload initiation |
| `Files:MaxClientMetadataEntries` | `Public` | `20` | Integer `0`–`100`; maximum key/value pairs accepted in caller-supplied file metadata |
| `Files:MaxOfficeZipEntries` | `Public` | `10000` | Integer `10`–`100000`; maximum central-directory entries scanned by `OoxmlMacroFileValidator` before rejecting a DOCX/XLSX/PPTX as a ZIP-bomb / oversized archive |
| `Files:AllowGpsMetadataExtraction` | `Shared` | `false` | Platform half of the dual opt-in AND gate for EXIF GPS coordinate extraction; GPS is only retained when both this flag **and** schema `filePolicy.extractGpsCoordinates` are `true` (stripped by default) |
| `Files:BlockOnPendingFiles` | `Public` | `true` | Blocks `POST /api/submissions/{id}/finalise` (HTTP `409`) whenever any file envelope is `AwaitingUpload`, `Scanning`, or `PostProcessing` |
| `Files:DefaultUnsafeFilePolicy` | `Shared` | `AllowAutoDeleted` | Monotonic floor for `Unsafe` files on finalisation: `AllowAutoDeleted` or `BlockUntilDismissed` (when set to `BlockUntilDismissed`, schemas cannot weaken it) |
| `Files:DefaultInvalidFilePolicy` | `Shared` | `AllowAutoDeleted` | Monotonic floor for `Invalid` / `ScanFailed` files on finalisation: `AllowAutoDeleted` or `BlockUntilDismissed` |
| `Files:IncludeRejectedMentionsInManifest` | `Public` | `true` | Records rejected/deleted/expired file metadata entries in the finalised `manifest.json` audit trail |
| `Files:ReadAuditMode` | `Public` | `ResponsesOnly` | Controls audit-entry persistence for read-only file endpoints (`GET .../files`, `GET .../files/{fileId}`): `None`, `ResponsesOnly`, or `All`. Mutations and Event Grid triage runs are always audited |
| `Files:Download:Enabled` | `Public` | `false` | Enables proxy-streamed download (`GET /api/submissions/{id}/files/{fileId}/content`) for `Ready` files |
| `Files:Download:DraftOnly` | `Public` | `true` | When `true`, restricts `GET .../content` downloads to non-finalised draft submissions only |
| `Files:Download:MaxStreamSizeMb` | `Public` | *(null)* | Optional ceiling (MB, `> 0`) for proxy-streamed downloads; defaults to `Files:MaxFileSizeMb` when unset |
| `Files:AllowedFileTypes:<ext>:<index>` | `Shared` | *(built-in 16 safe types)* | Optional platform override mapping lowercase extensions (e.g. `.pdf`, `.jpg`) to arrays of permitted MIME types. Defaults to `FileManagementOptions.DefaultAllowedFileTypes` (images, PDF, macro-free OOXML, CSV, DWG/DXF/IFC/GeoJSON). Extensions in `AlwaysDeniedExtensions` (`.exe`, `.ps1`, `.docm`, `.xlsm`, `.svg`, `.zip`, etc.) are unconditionally rejected at startup |

### File Landing Storage (`Blob:Landing` — [`LandingBlobStorageOptions`](../src/EstateDataCollection.Infrastructure/Persistence/Files/LandingBlobStorageOptions.cs))

Public-only ephemeral dropzone Storage Account configuration ([ADR 0023](decisions/0023-dual-storage-file-management-and-defender-triage.md), [ADR 0033](decisions/0033-consolidated-file-configuration-composable-file-pipelines-and-oss-inspection.md)). Registered exclusively via `AddPublicFileStorage` on `EstateDataCollection.AzureFunctions.Public` (`ValidateOnStart => false`, runtime fail-closed HTTP `503 File.StorageNotConfigured`). **Never registered on `EstateDataCollection.AzureFunctions.Admin`.**

| Key | Consuming App | Type / Format | Initial / Default Value | Constraints & Notes |
| :--- | :--- | :--- | :--- | :--- |
| `EDC_LANDING_STORAGE_BLOB_ENDPOINT` | `Public` | URI | *(unset)* | Preferred Managed Identity Landing Storage blob endpoint (e.g. `https://<landing-account>.blob.core.windows.net`). **Required** (or `EDC_LANDING_STORAGE_ACCOUNT_NAME` / `Blob:Landing:BlobEndpoint` / `Blob:Landing:AccountName`) in non-Dev/Testing when `Files:Provider = AzureBlob`; must use `https://` |
| `EDC_LANDING_STORAGE_ACCOUNT_NAME` | `Public` | String | *(unset)* | Alternative Managed Identity Landing Storage account name (expands to `https://<name>.blob.core.windows.net`) |
| `ConnectionStrings:LandingBlobStorage` | `Public` | Connection String | *(unset)* | Local `Development`/`Testing` Azurite override only; **rejected outside Dev/Testing** because Shared Key access is disabled on Landing Storage |
| `Blob:Landing:BlobEndpoint` | `Public` | URI | *(null)* | Options-section fallback for `EDC_LANDING_STORAGE_BLOB_ENDPOINT` |
| `Blob:Landing:AccountName` | `Public` | String | *(null)* | Options-section fallback for `EDC_LANDING_STORAGE_ACCOUNT_NAME` |
| `Blob:Landing:ConnectionString` | `Public` | Connection String | *(null)* | Options-section fallback for `ConnectionStrings:LandingBlobStorage` (`Development`/`Testing` only; falls back to Core `ConnectionStrings:BlobStorage` / `AzureWebJobsStorage` / Azurite locally when omitted) |
| `Blob:Landing:ContainerName` | `Public` | String | `landing` | Required non-empty dropzone container name receiving direct SAS uploads and Defender for Storage scanning |
| `Blob:Landing:QuarantineContainerName` | `Public` | String | `""` *(disabled)* | Optional forensic quarantine container on Landing Storage. When blank/omitted, `file-malicious-quarantine` is skipped and malicious blobs are simply deleted from `ContainerName` |
| `Blob:Landing:ExpectedEventGridTopic` | `Public` | String | `""` | Optional Azure Event Grid topic resource ID verified by `MarkFileScanningEvent` and `ProcessFileScanVerdictEvent` in hosted environments |

### Request Security (`Security:RequestSizeLimit` — [`RequestSizeLimitOptions`](../src/EstateDataCollection.Common.Web/Models/Options/RequestSizeLimitOptions.cs))

| Key | Consuming App | Initial / Default Value | Constraints |
| :--- | :--- | :--- | :--- |
| `Security:RequestSizeLimit:MaxSizeMb` | `Shared` | `15` | Integer between `1` and `100` |

### Dynamic Validation & Rule Engines (`Validation` — [`ValidationOptions`](../src/EstateDataCollection.Application/Models/Options/ValidationOptions.cs))

| Key | Consuming App | Initial / Default Value | Notes |
| :--- | :--- | :--- | :--- |
| `Validation:EnabledEngines:0` | `Shared` | `jsonlogic` | Indexed array (`0`, `1`, `2`, …) of enabled rule engines |
| `Validation:EnabledEngines:1` | `Shared` | `cel` | |
| `Validation:EnabledEngines:2` | `Shared` | `unique` | Built-in `O(N)` composite uniqueness rule engine |
| `Validation:DefaultEngine` | `Shared` | `jsonlogic` | Engine used when a rule omits `engine` |
| `Validation:UnknownEngineBehavior` | `Shared` | `Fail` | `Fail` or `Skip` |
| `Validation:RunQualityRulesOnDraftUpdate` | `Public` | `true` | Evaluates quality rules on `PUT /api/submissions/{id}` |
| `Validation:ValidateIdentifierOnDraftUpdate` | `Public` | `true` | Checks establishment identifier extraction during draft saves |
| `Validation:TreatWarningsAsErrors` | `Shared` | `false` | Promotes `Severity = "WARNING"` rule findings to blocking errors |
| `Validation:RequireFormatValidation` | `Shared` | `true` | Enforces JSON Schema `format` annotations (`email`, `date-time`, etc.) |
| `Validation:RequireIdentifierOnFinalise` | `Shared` | `true` | Default identifier requirement when a schema omits explicit `IdentifierConfig` |
| `Validation:DefaultIdentifierType` | `Shared` | `URN` | Default identifier type label when a schema omits explicit `IdentifierConfig.Type` |
| `Validation:DefaultIdentifierJsonPaths:0` | `Shared` | `school.urn` | Ordered fallback JSON paths searched when no explicit `JsonPointer` is configured |
| `Validation:DefaultIdentifierJsonPaths:1` | `Shared` | `urn` | |
| `Validation:DefaultIdentifierPointerFallback` | `Shared` | `/urn` | Fallback JSON Pointer reported in diagnostics when no explicit or matched pointer exists |
| `Validation:CelMaxIterations` | `Shared` | `10000` | Maximum loop/comprehension iterations per CEL evaluation |
| `Validation:FloatArtifactEpsilon` | `Shared` | `1e-9` | Automatic floating-point comparison tolerance to absorb IEEE-754 rounding noise |
| `Validation:CurrencyRoundingTolerance` | `Shared` | *(null)* | Optional global currency rounding tolerance override (e.g. `0.005`) |
| `Validation:ReferenceDataLocalPath` | `Shared` | *(null)* | Optional local directory searched for reference datasets during offline dev/test |
| `Validation:ReferenceDataCacheSeconds` | `Shared` | `300` | In-memory cache TTL (seconds) for loaded reference datasets |
| `Validation:WorkflowStepDefaults:<stepName>` | `Shared` | `{}` *(all optional steps `false`)* | Instance-level default on/off switches keyed by step address (e.g. `payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`, `file-metadata-inspection`, `submission-files-enrichment`). Overrides step code `DefaultEnabled`; overridden by `ContractGroups:Groups:<name>:StepDefaults` and per-schema `SchemaValidationPolicy.Steps` (subject to ADR 0032 governance tiers — `SecurityInvariant` steps cannot be disabled; `submission-files-enrichment` auto-enables when effective `SchemaFilePolicy.Enabled == true`) |
| `Validation:AllowedMetaSchemas:0`..`:5` | `Shared` | Draft `2020-12` & `draft-07` URIs | See [`ValidationOptions.cs`](../src/EstateDataCollection.Application/Models/Options/ValidationOptions.cs#L54-L62) for the 6 default URIs |

### Contract Groups (`ContractGroups` — [`ContractGroupOptions`](../src/EstateDataCollection.Application/Models/Options/ContractGroupOptions.cs))

Platform-owned contract group profiles ([ADR 0029](decisions/0029-contract-groups-semver-update-policies-and-analyser-profiles.md)). Individual ODCS YAML or JSON Schema files cannot override group `UpdatePolicy` or `AnalyserProfile` settings.

| Key | Consuming App | Initial / Default Value | Notes |
| :--- | :--- | :--- | :--- |
| `ContractGroups:DefaultGroup` | `Shared` | `submission` | Default group assigned when a contract omits a group namespace |
| `ContractGroups:Groups:<name>:DefaultPipelineKey` | `Shared` | `submission` / `qa-ingest` / `qa-results` | Default workflow pipeline key for schemas in this group (unless overridden by `SchemaValidationPolicy.WorkflowPipelineKey`). For `submission`, the built-in `DefaultPipelineKey` is `"submission"`, which resolves to the `"Default"` built-in pipeline at runtime when no custom `"submission"` pipeline is registered |
| `ContractGroups:Groups:<name>:PermissionPolicy` | `Shared` | *(null)* | Reserved permission policy metadata (per-group RBAC enforcement is deferred to a follow-up phase per ADR 0029) |
| `ContractGroups:Groups:<name>:StepDefaults:<stepName>` | `Shared` | `{}` (`submission`) / `identifier-extraction`, `cross-submission-enrichment`, `cde-view-enrichment` = `false` (`qa-*`) | Group-level default on/off switches per workflow step address; layered between `Validation:WorkflowStepDefaults` and per-schema `workflow.steps` |
| `ContractGroups:Groups:<name>:AllowSchemaOptOut` | `Shared` | `false` | Controls whether schemas in this group may disable or narrow `Operations` on `GroupGoverned` steps (`json-schema`, `identifier-extraction`, `quality-rules`) per [ADR 0032](decisions/0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md). Defaults to `false` (fail-closed) |
| `ContractGroups:Groups:<name>:AnalyserProfile:IdentifierAlignment` | `Admin` | `Error` (`submission`) / `Off` (`qa-*`) | Severity (`Off`, `Warning`, `Error`) for establishment identifier alignment checks |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleFieldExistence` | `Admin` | `Error` | Severity (`Off`, `Warning`, `Error`) for missing schema property references in rules |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleFieldCasing` | `Admin` | `Error` | Severity (`Off`, `Warning`, `Error`) for property casing typos in rules |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleTargetPaths` | `Admin` | `Error` | Severity (`Off`, `Warning`, `Error`) for invalid or mis-cased `rule.path` targets |
| `ContractGroups:Groups:<name>:AnalyserProfile:RuleDependencies` | `Admin` | `Error` | Severity (`Off`, `Warning`, `Error`) for missing, later-stage, or cyclic `DependsOn` graphs |
| `ContractGroups:Groups:<name>:AnalyserProfile:EnumLiterals` | `Admin` | `Error` | Severity (`Off`, `Warning`, `Error`) for rule literal comparisons violating schema `enum` / `const` |
| `ContractGroups:Groups:<name>:AnalyserProfile:ThresholdInversions` | `Admin` | `Warning` | Severity (`Off`, `Warning`, `Error`) for inverted numeric bounds or severity thresholds |
| `ContractGroups:Groups:<name>:AnalyserProfile:RequiredVsOptionalConflicts` | `Admin` | `Warning` | Severity (`Off`, `Warning`, `Error`) for required vs. conditional-optional rule contradictions |
| `ContractGroups:Groups:<name>:AnalyserProfile:DisabledStepAmbientReferences` | `Admin` | `Warning` | Severity (`Off`, `Warning`, `Error`) for rules referencing ambient roots whose producer step is disabled |
| `ContractGroups:Groups:<name>:UpdatePolicy:AutoIncrementInternalVersion` | `Admin` | `true` | Always allocates the next monotonic integer version (`v1`, `v2`, …) on accepted ingestion |
| `ContractGroups:Groups:<name>:UpdatePolicy:AutoIncrementPatchWhenSameOrLower` | `Admin` | `false` (`true` for `qa-results`) | Automatically bumps the incoming SemVer patch segment when `SameOrLower` instead of rejecting |
| `ContractGroups:Groups:<name>:UpdatePolicy:InitialVersion` | `Admin` | `StageAsValidated` (`AutoActivate` for `qa-results`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for the first version of a schema |
| `ContractGroups:Groups:<name>:UpdatePolicy:Patch` | `Admin` | `StageAsValidated` (`AutoActivate` for `qa-*`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for SemVer `Patch` bumps |
| `ContractGroups:Groups:<name>:UpdatePolicy:Minor` | `Admin` | `StageAsValidated` (`AutoActivate` for `qa-results`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for SemVer `Minor` bumps |
| `ContractGroups:Groups:<name>:UpdatePolicy:Major` | `Admin` | `StageAsValidated` | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) for SemVer `Major` bumps |
| `ContractGroups:Groups:<name>:UpdatePolicy:SameOrLower` | `Admin` | `Reject` (`AutoActivate` for `qa-results`) | Ingestion action (`StageAsValidated`, `AutoActivate`, `Reject`) when incoming SemVer `<=` latest |
| `ContractGroups:Groups:<name>:UpdatePolicy:MissingEffectiveDate` | `Admin` | `WarnAndPrompt` (`DefaultToImmediateUtcNow` for `qa-results`) | Activation policy (`WarnAndPrompt`, `DefaultToImmediateUtcNow`, `RequireExplicitDate`) when `EffectiveFromUtc` is omitted |
| `ContractGroups:Groups:<name>:UpdatePolicy:ExistingActiveVersion` | `Admin` | `WarnAndPrompt` (`AutoRetirePrevious` for `qa-results`) | Conflict policy (`WarnAndPrompt`, `AutoRetirePrevious`, `AutoDeprecatePrevious`, `AllowParallel`, `Block`) when another version is already `Active` |
| `ContractGroups:Groups:<name>:UpdatePolicy:InFlightPinning` | `Shared` | `ExactVersion` (`FloatPatch` for `qa-ingest`, `FloatLatestActive` for `qa-results`) | Session schema pinning strategy (`ExactVersion`, `FloatPatch`, `FloatMinor`, `FloatLatestActive`) |

### CDE View Providers (`CdeView` — [`CdeViewOptions`](../src/EstateDataCollection.Application/Models/Options/CdeViewOptions.cs))

Medal-agnostic Common Data Environment (CDE) tabular view configuration ([ADR 0030](decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md), [ADR 0034](decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)). When `CdeView:Provider` is unconfigured or set to an unsupported value (and `ViewRoutes` is empty), DI falls back to `NullCdeViewProvider`.

| Key | Consuming App | Initial / Default Value | Constraints & Notes |
| :--- | :--- | :--- | :--- |
| `CdeView:Provider` | `Shared` | `Null` | Selects the active `ICdeViewProvider`: `Null` (`NullCdeViewProvider`, default fail-safe), `BlobStatic` (`BlobStaticCdeViewProvider`), or `Composite` (`CompositeCdeViewProvider`, also activated automatically whenever `ViewRoutes` is non-empty) |
| `CdeView:DefaultConnector` | `Shared` | *(null)* | Default `ICdeViewConnector` name (e.g. `blob-static`) used by `CompositeCdeViewProvider` when a query has no explicit connector/prefix or matching `ViewRoutes` entry |
| `CdeView:ViewRoutes:<pattern>` | `Shared` | `{}` | Exact or prefix wildcard (`cde.gold.*`) map from view address to connector name (longest match wins; e.g. `"so-allocations": "blob-static"`) |
| `CdeView:ContainerName` | `Shared` | `cde-views` | Non-empty Blob Storage container name hosting static `.csv` / `.ndjson` / `.jsonl` / `.json` view tables when `Provider = BlobStatic` or `blob-static` connector is active |
| `CdeView:LocalPath` | `Shared` | *(null)* | Optional local filesystem directory searched as fallback for static view files during local development or offline testing |
| `CdeView:DefaultCacheSeconds` | `Shared` | `300` | Integer between `0` and `86400`; `BlobStaticCdeViewProvider` caches resolved static view path/blob locations in `IMemoryCache` for `CacheSeconds ?? DefaultCacheSeconds` (bypassed when `<= 0`, evicting stale entries if a cached file disappears; rows are streamed on demand without a configured `SizeLimit`) |
| `CdeView:MaxMaterializedRows` | `Shared` | `10000` | Integer between `1` and `1000000`; cap on rows materialised per view into `ambient.cde.<alias>` (emits structured warning and truncates when exceeded) |
| `CdeView:IdentifierAccessCheck:ViewAddress` | `Shared` | *(null)* | Platform default CDE view or hosted CSV address checked by [`identifier-access-check`](workflow/identifier-access-check.md) (e.g. `so-allocations`) |
| `CdeView:IdentifierAccessCheck:Connector` | `Shared` | *(null)* | Optional explicit `ICdeViewConnector` name for `identifier-access-check` |
| `CdeView:IdentifierAccessCheck:IdentifierColumn` | `Shared` | `urn` | Column name matched against `$identifier.value` |
| `CdeView:IdentifierAccessCheck:ActorOrgColumn` | `Shared` | `org_key` | Column name matched against caller's canonical `$actor.orgKey` |
| `CdeView:IdentifierAccessCheck:IdentifierTypeColumn` | `Shared` | *(null)* | Optional column name matched against `$identifier.type` |
| `CdeView:IdentifierAccessCheck:Filters:<column>` | `Shared` | *(null)* | Optional extra column predicates supporting literals and `$identifier.*` / `$actor.*` tokens |
| `CdeView:IdentifierAccessCheck:CacheSeconds` | `Shared` | *(null)* | Optional static path cache TTL override in seconds |
| `CdeView:IdentifierAccessCheck:OnUnavailable` | `Shared` | `Fail` | Unavailable view handling (`Skip`, `Warn`, or `Fail` → HTTP `503` fail-closed default) |

### Public API Authentication (`Security:PublicAuth` — [`PublicAuthOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptions.cs))

| Key | Consuming App | Initial / Default Value | Non-Dev/Testing Constraints & Notes |
| :--- | :--- | :--- | :--- |
| `Security:PublicAuth:Mode` | `Public` | `Disabled` | Allowed values: `Disabled` *(Dev/Testing only)*, `GatewaySubscriptionKey`, `OAuth2`, `SubscriptionKeyOrOAuth2` *(recommended Prod transition mode; OAuth prioritised over subscription key)*, `OAuth2AndSubscriptionKey`. *(Legacy boolean `Enabled` is still accepted for backwards compatibility, but `Mode=Disabled` with `Enabled=true` is rejected.)* |
| `Security:PublicAuth:RequireActorOnAuthenticatedRoutes` | `Public` | `true` | Must remain `true` in non-Dev/Testing environments; rejects unidentifiable callers with HTTP `401` |
| `Security:PublicAuth:TrustGatewayIdentityHeaders` | `Public` | *(auto)* | Defaults to `true` unless `Mode = OAuth2`. Cannot be `true` when `Mode = OAuth2` |
| `Security:PublicAuth:AllowSubscriptionKeyQueryParam` | `Public` | *(auto)* | Defaults to `true` in `Development`/`Testing`, `false` elsewhere. Cannot be `true` outside `Development`/`Testing` |
| `Security:PublicAuth:Issuer` | `Public` | — | **Required** when OAuth 2.0 is active (`OAuth2`, `SubscriptionKeyOrOAuth2`, `OAuth2AndSubscriptionKey`). Must reference a specific tenant in hosted environments (`/common`, `/organizations`, `/consumers` are rejected) |
| `Security:PublicAuth:ValidIssuers:0`… | `Public` | `[]` | Optional additional valid OAuth 2.0 `iss` values |
| `Security:PublicAuth:Audience` | `Public` | — | **Required** (or `ValidAudiences`) when OAuth 2.0 is active (e.g. `api://<client-id>`) |
| `Security:PublicAuth:ValidAudiences:0`… | `Public` | `[]` | Optional additional valid OAuth 2.0 `aud` values |
| `Security:PublicAuth:OidcDiscoveryUrl` | `Public` | — | **Required** when OAuth 2.0 is active; must be an HTTPS absolute URI in hosted environments (e.g. `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration`) |
| `Security:PublicAuth:RequiredScopes:0`… | `Public` | `[]` | Optional delegated scopes (`scp`/`scope`) required on Bearer tokens; leave empty for pure M2M `client_credentials` tokens that omit `scp` |
| `Security:PublicAuth:RequiredRoles:0`… | `Public` | `[]` | Optional app roles (`roles`/`role`) required on M2M Bearer tokens (e.g. `Edc.Public.Consume`) |
| `Security:PublicAuth:ClockSkewSeconds` | `Public` | `60` | Integer between `0` and `600` |
| `Security:PublicAuth:RequireHttpsMetadata` | `Public` | `true` | Must remain `true` in non-Dev/Testing environments |
| `Security:PublicAuth:SubscriptionKeyHeader` | `Public` | `Ocp-Apim-Subscription-Key` | Primary HTTP header carrying the FaUAPI / APIM subscription key |
| `Security:PublicAuth:SubscriptionKeyQueryParam` | `Public` | `subscription-key` | Query parameter name used only when `AllowSubscriptionKeyQueryParam` is allowed |
| `Security:PublicAuth:SubscriptionIdHeader` | `Public` | `X-FaUAPI-Subscription-Id` | APIM-forwarded subscription ID header |
| `Security:PublicAuth:SubscriptionNameHeader` | `Public` | `X-FaUAPI-Subscription-Name` | APIM-forwarded subscription/surveyor display name header |
| `Security:PublicAuth:ClientIdHeader` | `Public` | `X-FaUAPI-Client-Id` | APIM-forwarded OAuth client/consumer ID header |
| `Security:PublicAuth:OrganisationIdHeader` | `Public` | `X-FaUAPI-Organisation-Id` | Optional APIM-forwarded canonical organisation identifier header (honoured only when `TrustGatewayIdentityHeaders` is effectively `true`) |
| `Security:PublicAuth:ActorTypeHeader` | `Public` | `X-FaUAPI-Actor-Type` | Optional APIM-forwarded `ActorType` header (e.g. `Surveyor`; honoured only when `TrustGatewayIdentityHeaders` is effectively `true`) |
| `Security:PublicAuth:DefaultActorType` | `Public` | `Surveyor` | Fallback `ActorType` (`Unknown` or `Surveyor`) when neither a persisted `OrganisationEnvelope`, `ActorTypeMap`, nor identity claims declare one; set to `Unknown` for strict fail-closed onboarding via `NullActorPolicy` |
| `Security:PublicAuth:ActorOrganisationMap:<id-or-fingerprint>` | `Public` | `{}` | Optional map from OAuth client ID, APIM subscription ID, or `fauapi-key:<12hex>` fingerprint to a canonical `OrgKey` across credential rotations |
| `Security:PublicAuth:ActorTypeMap:<org-or-actor-id>` | `Public` | `{}` | Optional map from canonical `OrgKey`, OAuth client ID, APIM subscription ID, or fingerprint to an `ActorType` name (e.g. `Surveyor`) |
| `Security:PublicAuth:ActorNameMap:<id-or-fingerprint>` | `Public` | `{}` | Optional map from OAuth client ID, APIM subscription ID, or key fingerprint (`fauapi-key:<12hex>`) to a friendly display name *(legacy alias `SubscriptionKeySurveyorMap` is also read)* |

### Public OpenAPI & Scalar Documentation (`OpenApi:Docs` — [`OpenApiDocsOptions`](../src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptions.cs))

| Key | Consuming App | Initial / Default Value | Constraints & Notes |
| :--- | :--- | :--- | :--- |
| `OpenApi:Docs:EnableSpecEndpoints` | `Public` | `true` | Enables `/api/openapi/{documentName}.json` and `.yaml` |
| `OpenApi:Docs:EnableScalarUi` | `Public` | *(null)* | Interactive Scalar UI at `/api/scalar/`. When unset, enabled only in `Development`. **Cannot be `true` in `Production`** (fails host startup) |
| `OpenApi:Docs:EnableTryItOut` | `Public` | `true` | Enables Scalar's interactive "Try it out" request runner |
| `OpenApi:Docs:SpecVersion` | `Public` | `3.0` | Must be `"3.0"` (default, broadest APIM/FaUAPI compatibility) or `"3.1"` |
| `OpenApi:Docs:FaUApiGatewayUrl` | `Public` | — | Optional FaUAPI gateway base URL added to OpenAPI `servers` (must be HTTPS outside `Development`/`Testing`) |
| `OpenApi:Docs:FaUApiOAuthTokenUrl` | `Public` | — | Optional FaUAPI OAuth 2.0 `client_credentials` token endpoint URL (must be HTTPS outside `Development`/`Testing`) |
| `OpenApi:Docs:FaUApiOAuthScope` | `Public` | — | Optional OAuth 2.0 scope documented on the `FaUApiOAuth2` scheme |
| `OpenApi:Docs:IncludeOAuth2SecurityScheme` | `Public` | *(null)* | Explicit toggle for `FaUApiOAuth2` in `components.securitySchemes` (auto-enabled when token URL or scope is set) |
| `OpenApi:Docs:RequireOAuth2WithSubscriptionKey` | `Public` | `false` | When `true` and OAuth 2.0 is included, documents both Subscription Key AND OAuth 2.0 as required together |
| `OpenApi:Docs:WikiBaseUrl` | `Public` | — | Optional base URL emitted as OpenAPI `externalDocs` links |
| `OpenApi:Docs:ExternalDocsDescription` | `Public` | `Estate Data Collection API Wiki & Integration Guides` | Description shown alongside root `externalDocs` when `WikiBaseUrl` is set |

### Admin Portal & Automation API Authentication (`Security:AdminAuth` — [`AdminAuthOptions`](../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptions.cs))

| Key | Consuming App | Initial / Default Value | Non-Dev/Testing Constraints & Notes |
| :--- | :--- | :--- | :--- |
| `Security:AdminAuth:Mode` | `Admin` | `Disabled` | Allowed values: `Disabled` *(Dev/Testing only)* or `EasyAuth` *(required in hosted environments)*. *(Legacy boolean `Enabled` is retained for backwards compatibility, but `Mode=Disabled` with `Enabled=true` is rejected.)* |
| `Security:AdminAuth:AllowedTenantIds:0`… | `Admin` | `[]` | **Required** in non-Dev/Testing environments: at least one Microsoft Entra ID tenant GUID (`tid` claim) |
| `Security:AdminAuth:RequirePlatformEasyAuthEnvVar` | `Admin` | `true` | Must remain `true` in non-Dev/Testing environments (requires `WEBSITE_AUTH_ENABLED=True` on the Function App) |
| `Security:AdminAuth:AllowSyntheticEasyAuthHeaders` | `Admin` | `false` | Dev/Testing-only escape hatch for synthetic `X-MS-CLIENT-PRINCIPAL` headers; **forbidden (`false` required)** in non-Dev/Testing environments |
| `Security:AdminAuth:EnforceUiSameOriginCsrf` | `Admin` | `true` | Must remain `true` in non-Dev/Testing environments; enforces `Origin`/`Referer`/`Sec-Fetch-Site` on state-changing `/manage/*` requests |
| `Security:AdminAuth:RoleMappings:Operator` | `Admin` | `Edc.Admin.Operator` | **Required non-empty** in non-Dev/Testing environments; comma/semicolon-separated Entra App Role names and/or Security Group GUIDs. Fails closed if blank |
| `Security:AdminAuth:RoleMappings:Automation` | `Admin` | `Edc.Admin.Automation` | **Required non-empty** in non-Dev/Testing environments; comma/semicolon-separated Entra App Role names and/or Security Group GUIDs for `/api/*` |
| `Security:AdminAuth:LoginPath` | `Admin` | `/.auth/login/aad` | App Service Easy Auth login callback path for browser redirects |
| `Security:AdminAuth:LogoutPath` | `Admin` | `/.auth/logout` | App Service Easy Auth logout entry point (redirects to `/manage/signed-out`) |
| `Security:AdminAuth:AutomationJwt:Issuer` | `Admin` | — | **Required** (or `ValidIssuers`) in non-Dev/Testing environments for `/api/*` Bearer JWT validation; must reference a specific tenant |
| `Security:AdminAuth:AutomationJwt:ValidIssuers:0`… | `Admin` | `[]` | Optional additional valid `iss` values for `/api/*` tokens |
| `Security:AdminAuth:AutomationJwt:Audience` | `Admin` | — | **Required** (or `ValidAudiences`) in non-Dev/Testing environments for `/api/*` Bearer JWT validation |
| `Security:AdminAuth:AutomationJwt:ValidAudiences:0`… | `Admin` | `[]` | Optional additional valid `aud` values for `/api/*` tokens |
| `Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl` | `Admin` | — | **Required** in non-Dev/Testing environments; must be an HTTPS absolute URI (e.g. `https://login.microsoftonline.com/<tenant-id>/v2.0/.well-known/openid-configuration`) |
| `Security:AdminAuth:AutomationJwt:RequiredScopes:0`… | `Admin` | `[]` | Optional global scopes required on Admin `/api/*` Bearer tokens |
| `Security:AdminAuth:AutomationJwt:RequiredRoles:0`… | `Admin` | `[]` | Optional global roles required on Admin `/api/*` Bearer tokens (in addition to `RoleMappings:Automation`) |
| `Security:AdminAuth:AutomationJwt:ClockSkewSeconds` | `Admin` | `60` | Integer between `0` and `600` |
| `Security:AdminAuth:AutomationJwt:RequireHttpsMetadata` | `Admin` | `true` | Must remain `true` in non-Dev/Testing environments |

---

## 3. Initial JSON Import Template

To seed a new Azure App Configuration store in one step (e.g. via **Configuration explorer → Import/Export → JSON** or `az appconfig kv import --separator ":" --format json`), save and import the following initial template after replacing the `<...>` environment placeholders. When Public and Admin share one App Configuration store, host-specific sections (`Blob:Landing`, `OpenApi:Docs`, `Security:PublicAuth`, `Security:AdminAuth`) are only bound by the host that registers that option type:

```json
{
  "Edc": {
    "Sentinel": "1"
  },
  "EDC_STORAGE_BLOB_ENDPOINT": "https://<storage-account>.blob.core.windows.net",
  "EDC_LANDING_STORAGE_BLOB_ENDPOINT": "https://<landing-storage-account>.blob.core.windows.net",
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
      "ReferenceDataContainerName": "reference-data",
      "WorkflowBookmarksContainerName": "workflow-bookmarks",
      "OrganisationsContainerName": "organisations"
    },
    "Landing": {
      "ContainerName": "landing",
      "QuarantineContainerName": "",
      "ExpectedEventGridTopic": ""
    }
  },
  "Files": {
    "Provider": "AzureBlob",
    "Enabled": true,
    "EnableEventGridTriggers": true,
    "DefaultSchemaFilesEnabled": false,
    "MaxFileSizeMb": 50,
    "MaxSubmissionTotalSizeMb": 500,
    "MaxFilesPerSubmission": 100,
    "MaxTotalEnvelopesPerSubmission": 500,
    "SasExpiryMinutes": 15,
    "UserDelegationKeyCacheMinutes": 45,
    "ScanTimeoutMinutes": 30,
    "AllowClientMetadata": true,
    "MaxClientMetadataEntries": 20,
    "MaxOfficeZipEntries": 10000,
    "AllowGpsMetadataExtraction": false,
    "BlockOnPendingFiles": true,
    "DefaultUnsafeFilePolicy": "AllowAutoDeleted",
    "DefaultInvalidFilePolicy": "AllowAutoDeleted",
    "IncludeRejectedMentionsInManifest": true,
    "ReadAuditMode": "ResponsesOnly",
    "Download": {
      "Enabled": false,
      "DraftOnly": true,
      "MaxStreamSizeMb": null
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
      "cde-view-enrichment": false,
      "file-metadata-inspection": false,
      "submission-files-enrichment": false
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
        "AllowSchemaOptOut": false,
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
        "AllowSchemaOptOut": false,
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
        "AllowSchemaOptOut": false,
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
    "DefaultConnector": "blob-static",
    "ViewRoutes": {},
    "ContainerName": "cde-views",
    "LocalPath": "",
    "DefaultCacheSeconds": 300,
    "MaxMaterializedRows": 10000,
    "IdentifierAccessCheck": {
      "ViewAddress": "",
      "Connector": "",
      "IdentifierColumn": "urn",
      "ActorOrgColumn": "org_key",
      "OnUnavailable": "Fail"
    }
  }
}
```
