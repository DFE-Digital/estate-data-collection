# Estate Data Collection (EDC) — Configuration, ODCS Overrides & Workflow Extensions Work Manual

> **Scope & Accuracy:** Verified directly against the current codebase on branch `feat/workflow-foundation-governance-bookmarks` (ADRs [0007](decisions/0007-centralised-configuration-and-strongly-typed-options.md), [0023](decisions/0023-dual-storage-file-management-and-defender-triage.md), [0025](decisions/0025-authentication-hardening-easyauth-and-actor-context.md), [0026](decisions/0026-composable-validation-workflow-and-contract-consistency.md), [0028](decisions/0028-standardised-workflow-step-base-runner-factory-and-context-items.md), [0029](decisions/0029-contract-groups-semver-update-policies-and-analyser-profiles.md), [0030](decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md), [0031](decisions/0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), [0032](decisions/0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md), [0033](decisions/0033-consolidated-file-configuration-composable-file-pipelines-and-oss-inspection.md), and [0034](decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)).
>
> **Audience:** Platform / DevOps engineers configuring Azure App Configuration, Data Contract authors authoring ODCS v3.2.0 YAML contracts, and engineers designing upcoming declarative `workflow.yml` / `pipeline.yml` extensions.

---

## Executive Overview: The Three-Layer Control Model

EDC separates **platform security and operations**, **per-contract validation tuning**, and **pipeline orchestration** into three distinct layers with strict ownership boundaries:

```mermaid
flowchart TD
    L1["Layer 1: Azure App Configuration & Host Env Vars\n(Platform / Infra Engineers)\nAuth, Storage Isolation, File Ceilings, Contract Groups, Instance Defaults"]
    L2["Layer 2: ODCS v3.2.0 Contracts & Admin API\n(Data Contract Authors / Admin Operators)\nSchema, Rules, Severity Floor, Opt-In Steps, CDE Views, Narrower File Policies"]
    L3["Layer 3: Built-In Pipelines & Upcoming workflow.yml\n(Platform / Workflow Engineers)\nEvent Triggers (on:), Execution Mode (Direct/Queued), Step Graphs, Continuations"]

    L1 -->|"Sets hard ceilings, floors,\nContract Group policies & defaults"| L2
    L3 -->|"Owns which pipeline runs\nfor each endpoint / IEvent"| RUN["WorkflowRunner & Coordinators\nDual-Gate Enforcement (Static + Runtime)"]
    L1 -->|"Provider wiring &\nGovernance Tier clamps"| RUN
    L2 -->|"Tighten-only policy &\nSchemaConfigurable step toggles"| RUN
```

### Ownership & Precedence Cheat Sheet

| Concern | Configured In | Can ODCS Override? | Enforcement |
| :--- | :--- | :---: | :--- |
| Host auth, storage accounts, containers, SAS lifetime, quarantine, Event Grid triggers, downloads, read auditing | **App Configuration / Env Vars** | **Never** | Startup or Fail-Closed HTTP `503` |
| Contract Group `UpdatePolicy` (SemVer promotion/pinning) & `AnalyserProfile` | **App Configuration** (`ContractGroups`) | **Never** | Startup validation + ingestion/activation gates |
| Pipeline selection, execution mode (`Direct`/`Queued`), step order, `ErrorPolicy` | **Built-in Pipelines / Upcoming `workflow.yml`** | **Never** | `WorkflowDefinitionIntegrityValidator` |
| `SecurityInvariant` steps (`file-await-external-scan`, `file-stream-integrity`, `file-landing-cleanup`) | **Code (Immutable)** | **Never** | Static `Error` + Runtime clamp |
| `PlatformGoverned` steps (`identifier-access-check`, `file-policy-validation`, `file-quota-check`, `file-content-validation`, `file-malicious-quarantine`, `org-security-flag-recording`) | **App Configuration** (`Validation:WorkflowStepDefaults` → `ContractGroups`) | **Never** *(view settings may be supplied for `identifier-access-check`, but disable/operations narrowing is blocked)* | Static `Error` + Runtime clamp |
| `GroupGoverned` steps (`json-schema`, `identifier-extraction`, `quality-rules`) | **App Configuration** (`Validation` → `ContractGroups`) | **Only if group sets `AllowSchemaOptOut: true`** *(default `false`)* | Static `Error` + Runtime clamp |
| `SchemaConfigurable` steps (`payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`, `submission-files-enrichment`, `file-metadata-inspection`) | **App Configuration** → **ODCS `workflow.steps`** | **Yes** (enable/disable, `operations`, `settings`/`with`) | Layered precedence + `CanRun` |
| File attachment limits, extensions, rejected-file finalisation policy | **App Configuration** (`Files:*`) → **ODCS `filePolicy`** | **Tighten-only** (strict subset / lower cap / stricter floor) | Static `GOVERNANCE-FILE-*` + Runtime clamp |
| EXIF GPS extraction | **App Configuration** (`Files:AllowGpsMetadataExtraction`) **AND** **ODCS** (`filePolicy.extractGpsCoordinates`) | **Dual Opt-In AND Gate** *(both default `false`)* | Static `GOVERNANCE-FILE-GPS-FORBIDDEN` + Runtime AND gate |
| Validation severity floor, cross-submission draft policy, numeric tolerance | **App Configuration** defaults → **ODCS `customProperties`** (or Admin API) | **Yes** (Admin API wins over ODCS) | `SchemaValidationPolicy.ValidateDefinition()` |
| Establishment `identifierConfig` (`Type`, `JsonPointer`) | **Admin API / Admin UI** (persisted in `.meta.json`; platform fallback in `Validation:*`) | **No** *(ODCS stays partitioning-agnostic; `Required` is inferred from schema AST)* | `IdentifierSchemaValidator` |

---

## Part 1: Everything Configurable via Azure App Configuration & Host Settings

Both `EstateDataCollection.AzureFunctions.Public` and `EstateDataCollection.AzureFunctions.Admin` load configuration through [`AzureAppConfigurationExtensions.AddAppConfiguration`](../src/EstateDataCollection.Infrastructure/Configuration/AzureAppConfigurationExtensions.cs) (wired in [`Common.Web/DependencyInjection.cs`](../src/EstateDataCollection.Common.Web/DependencyInjection.cs)) and bind strongly-typed `IOption<T>` classes via [`ConfigOptionsExtensions.AddConfigOptions`](../src/EstateDataCollection.Infrastructure/Configuration/ConfigOptionsExtensions.cs).

### 1.1 Bootstrap, Authentication, Refresh & Validation Lifecycle

#### Host Bootstrap Environment Variables (Set on Function App / `local.settings.json`)

| Variable | Host(s) | Required | Purpose |
| :--- | :--- | :---: | :--- |
| `AZURE_APPCONFIGURATION_ENDPOINT` | Public, Admin | To enable App Config | Store URI (e.g. `https://appcs-edc-dev.azconfig.io`). Also checks fallbacks `AZURE_APP_CONFIGURATION_ENDPOINT` then `EDC_APPCONFIG_ENDPOINT`. |
| `AZURE_CLIENT_ID` | Public, Admin | Only for User-Assigned MI | Client ID passed to `DefaultAzureCredential` for Core/Landing Storage Managed Identity authentication. |
| `AZURE_FUNCTIONS_ENVIRONMENT` | Public, Admin | Recommended | Controls environment profile (`Development`, `Testing`, `Staging`, `Production`). Any value other than `Development` or `Testing` activates hardened production validation rules. |
| `WEBSITE_AUTH_ENABLED` | Admin | Non-Dev/Testing with `EasyAuth` | Must be `"True"` (set by Azure App Service Easy Auth) before trusting `X-MS-CLIENT-PRINCIPAL`. Configure Easy Auth unauthenticated action as **`AllowAnonymous` (pass-through)** so `/assets/*` and `/api/*` Bearer JWT requests are not redirected. |
| `FUNCTIONS_WORKER_RUNTIME` | Public, Admin | Yes | Must be `dotnet-isolated`. |
| `AzureWebJobsStorage` | Public, Admin | Yes | Azure Functions host storage; also serves as local Azurite fallback when `EDC_STORAGE_*` and `ConnectionStrings:BlobStorage` are unset. |

#### App Configuration Connection & Refresh Mechanics

- **Auth & Key Vault:** Uses `DefaultAzureCredential` (`KeyFilter: *`, `LabelFilter: Null`), resolves Azure Key Vault references with the same credential, and connects with `optional: true`. Grant each Function App MI **App Configuration Data Reader** (and **Key Vault Secrets User** for referenced secrets).
- **Operational Caveat on `Edc:Sentinel` Dynamic Refresh:** `AddAppConfiguration` registers `Edc:Sentinel` with `refreshAll: true` on a **5-minute** refresh interval. However, in the current codebase:
  1. `UseAzureAppConfiguration()` refresh middleware is not wired into the Functions middleware pipeline.
  2. Services inject singleton `IOptions<T>` (not `IOptionsSnapshot<T>` or `IOptionsMonitor<T>`).
  3. Provider wiring (`Files:Provider`, `CdeView:Provider`, Core/Landing `BlobServiceClient`, OpenTelemetry exporters) is evaluated **once at host startup**.
  - **Operator Action:** After updating App Configuration (and bumping `Edc:Sentinel`), **restart / recycle the Function App** whenever immediate, deterministic pickup is required.

#### Eager Startup Validation vs. Fail-Closed Runtime Validation

| Validation Mode | Options Sections | Behaviour When Misconfigured |
| :--- | :--- | :--- |
| **Fail-Closed Runtime** (`ValidateOnStart => false`, `IRuntimeOptionsValidator<T>` + `RuntimeOptionsValidationLogger<T>`) | `Security:PublicAuth` (Public), `Security:AdminAuth` (Admin), `Blob:Landing` (Public) | Host boots cleanly (preserving deployment & Functions trigger sync), logs structured error at startup, and fails closed with **HTTP `503`** at runtime (`Auth.ConfigurationError` / branded 503 HTML on `/manage/*` / `File.StorageNotConfigured` on Public file endpoints). Anonymous routes (`/api/about`, `/api/openapi/*`, `/manage/signed-out`, `/assets/*`) remain reachable. |
| **Eager Startup** (`ValidateOnStart => true`) | `Blob:Schema`, `Blob:Submission`, `Files`, `Validation`, `ContractGroups`, `CdeView`, `Security:RequestSizeLimit`, `OpenApi:Docs` | Fails host startup immediately if DataAnnotations or `IValidateOptions<T>` checks fail (e.g. `OpenApi:Docs:EnableScalarUi = true` in `Production`, or an `AlwaysDenied` extension inside `Files:AllowedFileTypes`). |

#### Host Isolation Matrix

When Public and Admin share a single App Configuration store, host-specific sections are bound **only** by the host that registers that `IOption<T>`:

| Host | Bound Sections | Deliberately Excluded |
| :--- | :--- | :--- |
| **Shared (Public & Admin)** | `Blob:Schema`, `Blob:Submission`, `Files`, `Validation`, `ContractGroups`, `CdeView`, `Security:RequestSizeLimit`, shared Storage & Telemetry env/keys | — |
| **Public Host Only** | `Blob:Landing` (`LandingBlobStorageOptions`), `Security:PublicAuth`, `OpenApi:Docs` | `Security:AdminAuth` |
| **Admin Host Only** | `Security:AdminAuth` | `Blob:Landing` *(zero Landing Storage config, DI, or RBAC by design)*, `Security:PublicAuth`, `OpenApi:Docs` |

---

### 1.2 Shared Infrastructure, Storage & Telemetry Keys (Public & Admin)

| Key | Type | Default | Notes & Precedence |
| :--- | :--- | :--- | :--- |
| `Edc:Sentinel` | String | `1` | Sentinel key watched by App Configuration refresh registration (`refreshAll: true`, 5 min interval). |
| `EDC_STORAGE_BLOB_ENDPOINT` | URI | *(unset)* | **Priority 1** for Core `BlobServiceClient` (Entra ID / Managed Identity, e.g. `https://<core-account>.blob.core.windows.net`). |
| `EDC_STORAGE_ACCOUNT_NAME` | String | *(unset)* | **Priority 2** for Core `BlobServiceClient` (expands to `https://<name>.blob.core.windows.net` with Managed Identity). |
| `ConnectionStrings:BlobStorage` | Conn String | *(unset)* | **Priority 3** for Core `BlobServiceClient`. Falls back to `AzureWebJobsStorage` / `UseDevelopmentStorage=true` locally (pins `ServiceVersion.V2025_11_05` for Azurite). |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Key Vault Ref / String | *(unset)* | Enables Azure Monitor OpenTelemetry Trace, Metric, and Log exporters (authenticates with `DefaultAzureCredential`). |
| `APPLICATIONINSIGHTS_INCLUDE_VERSION` | Boolean | `false` | Appends `:<InformativeVersion>` to OpenTelemetry `service.name` (`estate-data-collection-public` / `estate-data-collection-admin`). |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | URI | *(unset)* | Optional OTLP gRPC collector endpoint (e.g. local Aspire Dashboard `http://localhost:18889`). |

---

### 1.3 Schema Registry (`Blob:Schema` — `BlobSchemaRegistryOptions`, Public & Admin)

*Startup-validated (`ValidateOnStart => true`). All fields `[Required, MinLength(1)]`.*

| Key | Default Value | Purpose |
| :--- | :--- | :--- |
| `Blob:Schema:ContainerName` | `schemas` | Container for published/verified schema versions. |
| `Blob:Schema:DraftContainerName` | `draft-schemas` | Event Grid ingestion drop container (`draft-schemas/{group}/[version/]{schemaName}.{ext}`). |
| `Blob:Schema:DraftErrorBlobSuffix` | `.error.json` | Suffix written alongside failed draft drops in `draft-schemas`. |
| `Blob:Schema:CacheKey` | `schema:{schemaName}:v{version}` | `IMemoryCache` key template for compiled schemas. |
| `Blob:Schema:SchemaBlobDirectory` | `{schemaName}/v{version}.schema.json` | Compiled JSON Schema blob path template. |
| `Blob:Schema:MetaBlobDirectory` | `{schemaName}/v{version}.meta.json` | `SchemaMetadata` blob path template (stores `Group`, `SemanticVersion`, `IdentifierConfig`, `ValidationPolicy`, `FilePolicy`, lifecycle state). |
| `Blob:Schema:ErrorBlobDirectory` | `{schemaName}/v{version}.error.json` | Diagnostic error/warning report (preserved even after tombstone deletion). |
| `Blob:Schema:RulesBlobDirectory` | `{schemaName}/v{version}.rules.json` | Companion or ODCS-extracted quality rules JSON. |
| `Blob:Schema:OdcsBlobDirectory` | `{schemaName}/v{version}.odcs.yaml` | Raw ODCS v3.2.0 YAML source artifact. |
| `Blob:Schema:ValidFixturesBlobDirectory` | `{schemaName}/v{version}.valid.json` | Stored valid regression test fixtures. |
| `Blob:Schema:InvalidFixturesBlobDirectory` | `{schemaName}/v{version}.invalid.json` | Stored invalid regression test fixtures (with optional `expectedErrors`). |

---

### 1.4 Core Submission, Audit, Bookmarks & Organisations Storage (`Blob:Submission` — `BlobSubmissionRepositoryOptions`, Public & Admin)

*Startup-validated (`ValidateOnStart => true`). Core file paths (`files/meta/{fileId}.json`, `files/content/{fileId}`, `{bundlePrefix}files/*`, `{bundlePrefix}manifest.json`, `security-flags/{orgKey}/*`) are derived centrally by `SubmissionBlobPathResolver` rather than duplicated as config keys.*

| Key | Default Value | Purpose |
| :--- | :--- | :--- |
| `Blob:Submission:PayloadContainerName` | `payloads` | Active draft sessions, chunks, merged drafts, Core file envelopes/binaries, audit logs, and identifier index. |
| `Blob:Submission:ProcessedContainerName` | `processed` | Finalised CDE submission bundles (strict write order: `files/*` → `manifest.json` → `audit/*` → `session.json` → `payload.json` last). |
| `Blob:Submission:SessionBlobNameFormat` | `{submissionId}/session.json` | Submission session state blob. |
| `Blob:Submission:PayloadBlobNameFormat` | `{submissionId}/draft.json` | Merged draft JSON payload blob. |
| `Blob:Submission:DraftBlobPrefixFormat` | `{submissionId}/drafts/` | Timestamped incremental draft chunks. |
| `Blob:Submission:AuditBlobPrefixFormat` | `{submissionId}/audit/` | Immutable submission audit trail (automatically mirrored into `processed/{bundlePrefix}audit/` after finalisation). |
| `Blob:Submission:ProcessedBlobNameFormat` | `urn={establishmentIdentifier}/schema={schemaName}/v={schemaVersion}/{submissionId}/payload.json` | Partitioned processed bundle path format. |
| `Blob:Submission:IdentifierIndexPrefix` | `identifier-index/` | Cross-submission lookup index (only read/written when `cross-submission-enrichment` is effectively enabled). |
| `Blob:Submission:ReferenceDataContainerName` | `reference-data` | Versioned JSON reference datasets for `reference-data-enrichment`. |
| `Blob:Submission:WorkflowBookmarksContainerName` | `workflow-bookmarks` | Lightweight durable `WorkflowSuspensionBookmark` records (`{pipelineName}/{correlationKey}.json`, retained 14–30 days via Storage Lifecycle rule). |
| `Blob:Submission:OrganisationsContainerName` | `organisations` | Canonical organisation envelopes (`envelopes/{orgKey}.json`), immutable malware security flags, and ETag-guarded summary rollups (`security-flags/{orgKey}/...`). |

---

### 1.5 File Attachment Management (`Files` — `FileManagementOptions`, Public & Admin)

*Startup-validated (`ValidateOnStart => true`) by [`FileManagementOptionsValidator`](../src/EstateDataCollection.Application/Models/Options/FileManagementOptionsValidator.cs). Sets global kill-switches and **monotonic platform ceilings/floors** that ODCS contracts can only tighten, never weaken.*

| Key | Type / Range | Default | Operational Effect & Governance Role |
| :--- | :--- | :--- | :--- |
| `Files:Provider` | Enum (`AzureBlob`, `Null`) | `AzureBlob` | Read at DI boot. `AzureBlob` wires Core `BlobSubmissionFileStore` / `BlobOrganisationSecurityFlagStore` on both hosts and Landing blob/SAS services on Public. `Null` wires pure Null Object fallbacks (upload init fails closed with HTTP `503`). |
| `Files:Enabled` | Boolean | `true` | Global kill-switch for `POST /api/submissions/{id}/files`. Setting `false` blocks new uploads without stopping triage of in-flight files. |
| `Files:EnableEventGridTriggers` | Boolean | `true` | Kill-switch for Public Event Grid triage triggers (`MarkFileScanningEvent`, `ProcessFileScanVerdictEvent`). |
| `Files:DefaultSchemaFilesEnabled` | Boolean | `false` | Default enablement when a schema has no `FilePolicy`. Keep `false` so schemas must explicitly opt in. |
| `Files:MaxFileSizeMb` | Int (`1`–`2048`) | `50` | **Monotonic ceiling** per file (must be `<= MaxSubmissionTotalSizeMb`). Protects Defender per-GB scan spend. |
| `Files:MaxSubmissionTotalSizeMb` | Int (`1`–`20480`) | `500` | **Monotonic ceiling** for cumulative ready + pending file bytes per submission. |
| `Files:MaxFilesPerSubmission` | Int (`1`–`10000`) | `100` | **Monotonic ceiling** for active attachment count per submission (must be `<= MaxTotalEnvelopesPerSubmission`). |
| `Files:MaxTotalEnvelopesPerSubmission` | Int (`1`–`50000`) | `500` | Hard anti-flooding cap across **all** permanent envelopes (`Ready`, `Deleted`, `Expired`, `Unsafe`, `Invalid`, `ScanFailed`) per submission. Not overridable by ODCS. |
| `Files:SasExpiryMinutes` | Int (`5`–`60`) | `15` | Direct-upload write-only SAS lifetime on Landing Storage (`StartsOn = now - 2m`). |
| `Files:UserDelegationKeyCacheMinutes` | Int (`5`–`110`) | `45` | `IMemoryCache` TTL for Entra User Delegation Keys used to sign Landing SAS URLs. |
| `Files:ScanTimeoutMinutes` | Int (`1`–`1440`) | `30` | Elapsed minutes after upload before a `Scanning` file is flagged `isScanStale = true` in status/readiness responses. |
| `Files:AllowClientMetadata` | Boolean | `true` | Enables caller-supplied key/value `metadata` on upload initiation. |
| `Files:MaxClientMetadataEntries` | Int (`0`–`100`) | `20` | Maximum caller-supplied metadata key/value entries per file. |
| `Files:MaxOfficeZipEntries` | Int (`10`–`100000`) | `10000` | Central-directory entry limit in `OoxmlMacroFileValidator` (ZIP-bomb protection for `.docx`/`.xlsx`/`.pptx`). |
| `Files:AllowGpsMetadataExtraction` | Boolean | `false` | **Platform half of dual opt-in AND gate** for EXIF GPS (`Latitude`/`Longitude`). Stripped unless both this **and** schema `filePolicy.extractGpsCoordinates` are `true`. |
| `Files:BlockOnPendingFiles` | Boolean | `true` | Blocks `POST /api/submissions/{id}/finalise` (`409 Conflict`) while any file is `AwaitingUpload` (unexpired), `Scanning`, or `PostProcessing`. |
| `Files:DefaultUnsafeFilePolicy` | Enum (`AllowAutoDeleted`, `BlockUntilDismissed`) | `AllowAutoDeleted` | **Monotonic floor** for `Unsafe` (malicious) files at finalisation. When set to `BlockUntilDismissed`, schemas cannot weaken it. |
| `Files:DefaultInvalidFilePolicy` | Enum (`AllowAutoDeleted`, `BlockUntilDismissed`) | `AllowAutoDeleted` | **Monotonic floor** for `Invalid` and `ScanFailed` files at finalisation. |
| `Files:IncludeRejectedMentionsInManifest` | Boolean | `true` | Includes redacted rejected/deleted/expired file records in `processed/.../manifest.json` (never includes malware names or internal paths). |
| `Files:ReadAuditMode` | Enum (`None`, `ResponsesOnly`, `All`) | `ResponsesOnly` | Controls audit-entry persistence on read-only file endpoints (`GET .../files`, `GET .../files/{fileId}`): `ResponsesOnly` audits `200` and suppresses `304 Not Modified`. Mutations and Event Grid triage runs are **always** audited. |
| `Files:Download:Enabled` | Boolean | `false` | Enables proxy-streamed download (`GET /api/submissions/{id}/files/{fileId}/content`) for `Ready` files (returns `403 FileDownloadDisabled` when `false`). |
| `Files:Download:DraftOnly` | Boolean | `true` | Restricts proxy-streamed downloads to non-finalised draft submissions only. |
| `Files:Download:MaxStreamSizeMb` | Int? (`> 0`) | `null` | Optional ceiling (MB) for proxy-streamed downloads; inherits `Files:MaxFileSizeMb` when `null`. |
| `Files:AllowedFileTypes:<ext>:<index>` | Map `<ext> -> string[]` | *(16 built-in types below)* | Optional full replacement map of permitted lowercase extensions to allowed MIME types. **Startup fails** if any extension is blank, has no MIME types, or belongs to `AlwaysDeniedExtensions`. |

#### Built-In Platform File Allowlist (`DefaultAllowedFileTypes`) & Immutable Denylist (`AlwaysDeniedExtensions`)

| Category | Built-In Extensions | Allowed MIME Types |
| :--- | :--- | :--- |
| **Images** | `.jpg`, `.jpeg`, `.png`, `.webp`, `.heic`, `.heif`, `.tif`, `.tiff` | `image/jpeg`, `image/png`, `image/webp`, `image/heic`, `image/heif`, `image/tiff` |
| **Documents** | `.pdf` | `application/pdf` |
| **Office / Tabular** | `.docx`, `.xlsx`, `.pptx`, `.csv` | Standard OOXML MIME types; `.csv` allows `text/csv`, `application/csv`, `text/plain` |
| **Building / CAD / GIS** | `.dwg`, `.dxf`, `.ifc`, `.geojson` | `.dwg`: `application/acad`, `image/vnd.dwg`, `application/x-acad`, `application/octet-stream`; `.dxf`: `image/vnd.dxf`, `application/dxf`, `text/plain`; `.ifc`: `application/x-step`, `model/ifc`, `text/plain`; `.geojson`: `application/geo+json`, `application/json` |
| **Always Denied (Immutable — 62 Extensions)** | Executables (`.exe`, `.dll`, `.com`, `.scr`, `.pif`, `.msi`, `.msp`, `.msu`, `.cpl`, `.ocx`, `.sys`, `.drv`, `.apk`, `.dmg`, `.pkg`, `.app`), Scripts (`.bat`, `.cmd`, `.ps1`, `.psm1`, `.psd1`, `.sh`, `.bash`, `.zsh`, `.vbs`, `.vbe`, `.js`, `.jse`, `.mjs`, `.cjs`, `.wsf`, `.wsh`, `.hta`, `.reg`, `.inf`, `.lnk`), Macro Office (`.docm`, `.dotm`, `.xlsm`, `.xltm`, `.xlam`, `.pptm`, `.potm`, `.ppam`, `.ppsm`, `.sldm`), Active Web/SVG (`.svg`, `.svgz`, `.html`, `.htm`, `.xhtml`, `.mhtml`, `.mht`), Archives (`.zip`, `.rar`, `.7z`, `.tar`, `.gz`, `.tgz`, `.bz2`, `.xz`, `.cab`, `.iso`, `.jar`, `.war`, `.ear`) | **Blocked at startup if configured in App Configuration, blocked statically in ODCS verification, and blocked at runtime.** |

---

### 1.6 Landing Storage (`Blob:Landing` — `LandingBlobStorageOptions`, Public Host ONLY)

*Fail-closed runtime-validated (`ValidateOnStart => false`, `LandingBlobStorageOptionsValidator`). Registered exclusively via `AddPublicFileStorage` on `AzureFunctions.Public`. **Never configure or register on `AzureFunctions.Admin`.***

| Key | Type | Default | Constraints & Notes |
| :--- | :--- | :--- | :--- |
| `EDC_LANDING_STORAGE_BLOB_ENDPOINT` | URI | *(unset)* | Preferred Managed Identity Landing Storage URI (e.g. `https://<landing-account>.blob.core.windows.net`). **Required** (or Account Name) outside Dev/Testing when `Files:Provider = AzureBlob`; must use `https://`. |
| `EDC_LANDING_STORAGE_ACCOUNT_NAME` | String | *(unset)* | Alternative Managed Identity account name (expands to `https://<name>.blob.core.windows.net`). |
| `ConnectionStrings:LandingBlobStorage` | Conn String | *(unset)* | `Development`/`Testing` Azurite override only. **Rejected outside Dev/Testing** (Shared Key access is disabled on Landing Storage). |
| `Blob:Landing:BlobEndpoint` | URI | `null` | Options-section fallback for `EDC_LANDING_STORAGE_BLOB_ENDPOINT`. |
| `Blob:Landing:AccountName` | String | `null` | Options-section fallback for `EDC_LANDING_STORAGE_ACCOUNT_NAME`. |
| `Blob:Landing:ConnectionString` | Conn String | `null` | Options-section fallback for `ConnectionStrings:LandingBlobStorage` (Dev/Testing only). |
| `Blob:Landing:ContainerName` | String | `landing` | Required non-empty ephemeral dropzone container name. |
| `Blob:Landing:QuarantineContainerName` | String | `""` *(disabled)* | **Explicit gate for forensic quarantine:** when blank/omitted, `file-malicious-quarantine` skips cleanly in `CanRun` and malicious blobs are simply deleted from `landing`. |
| `Blob:Landing:ExpectedEventGridTopic` | String | `""` | Optional Event Grid topic resource ID verified by `MarkFileScanningEvent` and `ProcessFileScanVerdictEvent` in hosted environments. |

---

### 1.7 Dynamic Validation, Rule Engines & Step Defaults (`Validation` — `ValidationOptions`, Public & Admin)

*Startup-validated (`ValidateOnStart => true`).*

| Key | Type | Default | Notes |
| :--- | :--- | :--- | :--- |
| `Validation:EnabledEngines:<n>` | `string[]` | `["jsonlogic", "cel", "unique"]` | Quality rule engines allowed at verification and runtime. |
| `Validation:DefaultEngine` | String | `jsonlogic` | Engine used when a rule omits `engine`. |
| `Validation:UnknownEngineBehavior` | Enum (`Fail`, `Skip`) | `Fail` | Action when a rule references an unknown or disabled engine. |
| `Validation:RunQualityRulesOnDraftUpdate` | Boolean | `true` | Evaluates quality rules during `PUT /api/submissions/{id}`. |
| `Validation:ValidateIdentifierOnDraftUpdate` | Boolean | `true` | Checks establishment identifier extraction during draft updates. |
| `Validation:TreatWarningsAsErrors` | Boolean | `false` | Retained option property; runtime blocking threshold is governed by `SchemaValidationPolicy.FailOnMinimumSeverity` (default `Error`). |
| `Validation:RequireFormatValidation` | Boolean | `true` | Enforces JSON Schema `format` keywords (`email`, `date`, `date-time`, etc.). |
| `Validation:AllowedMetaSchemas:<n>` | `string[]` | 6 Draft 2020-12 & Draft-07 URIs | Permitted `$schema` URIs during contract verification. |
| `Validation:RequireIdentifierOnFinalise` | Boolean | `true` | Fallback identifier requirement when schema omits explicit `IdentifierConfig` and schema AST cannot infer requiredness. |
| `Validation:DefaultIdentifierType` | String | `URN` | Fallback identifier type label when `IdentifierConfig.Type` is omitted. |
| `Validation:DefaultIdentifierJsonPaths:<n>` | `string[]` | `["school.urn", "urn"]` | Fallback JSON paths searched when no explicit `JsonPointer` is configured. |
| `Validation:DefaultIdentifierPointerFallback` | String | `/urn` | Fallback JSON Pointer reported in identifier diagnostics. |
| `Validation:CelMaxIterations` | Int | `10000` | Maximum comprehension/loop iterations per CEL rule evaluation. |
| `Validation:FloatArtifactEpsilon` | Double | `1e-9` | Baseline floating-point equality tolerance (lowest priority in `EffectiveNumericTolerance`). |
| `Validation:CurrencyRoundingTolerance` | Decimal? | `null` | Optional global tolerance override (e.g. `0.005`) sitting between `FloatArtifactEpsilon` and per-schema `NumericToleranceOverride`. |
| `Validation:ReferenceDataLocalPath` | String? | `null` | Optional local filesystem directory searched for reference datasets before/alongside `reference-data` blob container. |
| `Validation:ReferenceDataCacheSeconds` | Int | `300` | `IMemoryCache` TTL (seconds) for reference datasets (`<= 0` disables caching). |
| `Validation:WorkflowStepDefaults:<stepId>` | Map `<string, bool>` | `{}` | **Layer 2 instance default** on/off switch per canonical step address (e.g. `cross-submission-enrichment`, `cde-view-enrichment`, `file-metadata-inspection`). Cannot disable `SecurityInvariant` steps. |

---

### 1.8 Contract Groups, SemVer Policies & Static Analyser Profiles (`ContractGroups` — `ContractGroupOptions`, Public & Admin)

*Startup-validated (`ValidateOnStart => true`) by [`ContractGroupOptionsValidator`](../src/EstateDataCollection.Application/Models/Options/ContractGroupOptionsValidator.cs) and normalised by `ContractGroupOptionsPostConfigure`. **Strictly platform-owned** — ODCS contracts can never override `UpdatePolicy`, `AnalyserProfile`, or `AllowSchemaOptOut`.*

> **Important Code Reality:** Only **`submission`** is hardcoded as a built-in default group in `ContractGroupOptions`. Additional groups (such as internal `qa-ingest` or `qa-results` profiles documented in [QA & Non-Submission Pipelines Spike](spikes/workflows/qa-and-non-submission-pipelines.md)) are added purely through `ContractGroups:Groups:<name>` in App Configuration. Note also that `DefaultPipelineKey` was removed in ADRs 0028–0029 — **triggers/endpoints own pipeline selection**, not contract groups.

| Key Pattern | Type / Allowed Values | Built-In `submission` Default | Notes |
| :--- | :--- | :--- | :--- |
| `ContractGroups:DefaultGroup` | String | `submission` | Default group assigned when a contract drop or API request omits a group. |
| `ContractGroups:Groups:<name>:Name` | String | `<name>` | Optional; auto-populated from dictionary key if omitted. Must match key if supplied. |
| `ContractGroups:Groups:<name>:PermissionPolicy` | String? | `null` | Reserved metadata for future per-group RBAC (enforcement deferred per ADR 0029). |
| `ContractGroups:Groups:<name>:AllowSchemaOptOut` | Boolean | `false` | **ADR 0032 gate:** When `false` (default, fail-closed), schemas in this group cannot disable or narrow `Operations` on `GroupGoverned` steps (`json-schema`, `identifier-extraction`, `quality-rules`). |
| `ContractGroups:Groups:<name>:StepDefaults:<stepId>` | Map `<string, bool>` | `{}` | **Layer 3 group default** step toggles (e.g. an internal QA group can set `identifier-extraction: false` without enabling `AllowSchemaOptOut`). Cannot disable `SecurityInvariant` steps. |
| **Analyser Profile** (`ContractGroups:Groups:<name>:AnalyserProfile:*`) | `Off`, `Warning`, `Error` | — | Controls static `ContractConsistencyAnalyser` severity per check. *(Note: `GovernancePolicyViolations` is hardcoded non-downgradable `Error` and has no toggle here.)* |
| `...:IdentifierAlignment` | Enum | `Error` | Checks identifier pointer aligns with schema AST (`Off` recommended for non-URN internal groups). |
| `...:RuleFieldExistence` | Enum | `Error` | Missing property references in rule expressions. |
| `...:RuleFieldCasing` | Enum | `Error` | Property casing typos in rule expressions. |
| `...:RuleTargetPaths` | Enum | `Error` | Invalid or mis-cased `rule.path` targets. |
| `...:RuleDependencies` | Enum | `Error` | Missing, later-stage, or cyclic `dependsOn` runbook graphs. |
| `...:EnumLiterals` | Enum | `Error` | Rule literal comparisons contradicting schema `enum`/`const`. |
| `...:ThresholdInversions` | Enum | `Warning` | Inverted numeric bounds or severity threshold contradictions. |
| `...:RequiredVsOptionalConflicts` | Enum | `Warning` | Contradictions between required schema properties and conditional-optional rules. |
| `...:DisabledStepAmbientReferences` | Enum | `Warning` | Rules reading `ambient.*` roots (including `extractedMetadata.*`) whose producer step is disabled. |
| **Update Policy** (`ContractGroups:Groups:<name>:UpdatePolicy:*`) | — | — | Governs SemVer classification, draft ingestion, activation prompts, and session pinning. |
| `...:AutoIncrementInternalVersion` | Boolean | `true` | Allocates monotonic internal integer version (`v1`, `v2`, ...) on accepted ingestion. |
| `...:AutoIncrementPatchWhenSameOrLower` | Boolean | `false` | If `true`, auto-bumps SemVer patch instead of rejecting `SameOrLower`. |
| `...:InitialVersion` / `Patch` / `Minor` / `Major` | `StageAsValidated`, `AutoActivate`, `Reject` | `StageAsValidated` (all four) | Action taken on pre-flight verified draft ingestion per `SemVerBumpKind`. |
| `...:SameOrLower` | `StageAsValidated`, `AutoActivate`, `Reject` | `Reject` | Action when incoming SemVer `<=` current latest version. |
| `...:MissingEffectiveDate` | `WarnAndPrompt`, `DefaultToImmediateUtcNow`, `RequireExplicitDate` | `WarnAndPrompt` | Policy on `Validated -> Active` when `EffectiveFromUtc` is omitted. |
| `...:ExistingActiveVersion` | `WarnAndPrompt`, `AutoRetirePrevious`, `AutoDeprecatePrevious`, `AllowParallel`, `Block` | `WarnAndPrompt` | Policy on `Validated -> Active` when another version is already `Active` (surfaces `409 Conflict` prompt with resolutions `RetirePreviousImmediately`, `DeprecatePrevious`, `RunInParallel`, `ScheduleInstead`). |
| `...:InFlightPinning` | `ExactVersion`, `FloatPatch`, `FloatMinor`, `FloatLatestActive` | `ExactVersion` | Determines whether in-flight `Draft` sessions lock to the exact initial version or float across newer active Patch / Minor / Latest versions. |

---

### 1.9 CDE View Providers (`CdeView` — `CdeViewOptions`, Public & Admin)

*Startup-validated (`ValidateOnStart => true`).*

| Key | Type / Range | Default | Notes |
| :--- | :--- | :--- | :--- |
| `CdeView:Provider` | Enum (`Null`, `BlobStatic`, `Composite`) | `Null` | Read at DI boot. `Null` registers `NullCdeViewProvider` (graceful failover handled by each view's `onUnavailable` policy); `BlobStatic` registers `BlobStaticCdeViewProvider` (`.csv`, `.ndjson`, `.jsonl`, `.json`); `Composite` (or non-empty `ViewRoutes`) registers `CompositeCdeViewProvider` routing across named `ICdeViewConnector` backends (ADR 0034). |
| `CdeView:DefaultConnector` | String? | `null` | Default `ICdeViewConnector` name (e.g. `blob-static`) used by `CompositeCdeViewProvider` when neither an explicit connector/prefix nor a `ViewRoutes` rule matches. |
| `CdeView:ViewRoutes:<pattern>` | Map `<string, string>` | `{}` | Exact or prefix wildcard (`cde.gold.*`) mapping from view address to `ICdeViewConnector` name (longest match wins; e.g. `"so-allocations": "blob-static"`). |
| `CdeView:ContainerName` | String (`MinLength(1)`) | `cde-views` | Core Blob Storage container hosting static CDE view files (`BlobStatic` or `blob-static` connector). |
| `CdeView:LocalPath` | String? | `null` | Optional local directory fallback for static views in local dev/test. |
| `CdeView:DefaultCacheSeconds` | Int (`0`–`86400`) | `300` | Default `IMemoryCache` TTL for resolved static view file locations (`0` bypasses caching). Overridable per view via ODCS `cacheSeconds`. |
| `CdeView:MaxMaterializedRows` | Int (`1`–`1000000`) | `10000` | Hard cap on rows materialised per view into `ambient.cde.<alias>` (truncates + logs structured warning if exceeded). |
| `CdeView:IdentifierAccessCheck:ViewAddress` | String? | `null` | Platform default CDE view or hosted CSV address for [`identifier-access-check`](workflow/identifier-access-check.md) (e.g. `so-allocations`). |
| `CdeView:IdentifierAccessCheck:Connector` | String? | `null` | Optional explicit `ICdeViewConnector` name for `identifier-access-check`. |
| `CdeView:IdentifierAccessCheck:IdentifierColumn` / `ActorOrgColumn` / `IdentifierTypeColumn` | String / String / String? | `"urn"` / `"org_key"` / `null` | Column names matched against `$identifier.value`, `$actor.orgKey`, and optionally `$identifier.type`. |
| `CdeView:IdentifierAccessCheck:Filters:<col>` | Map `<string, string>` | `null` | Additional literal or token (`$identifier.*`, `$actor.*`) filter predicates for `identifier-access-check`. |
| `CdeView:IdentifierAccessCheck:CacheSeconds` / `OnUnavailable` | Int? / Enum (`Skip`, `Warn`, `Fail`) | `null` / `Fail` | Optional cache TTL override and fail-closed unavailable posture (`Fail` returns HTTP `503`). |

---

### 1.10 Request Security (`Security:RequestSizeLimit` — `RequestSizeLimitOptions`, Public & Admin)

*Startup-validated (`ValidateOnStart => true`). Applies to JSON HTTP API bodies (independent of direct-to-Landing SAS binary file uploads).*

| Key | Type / Range | Default | Notes |
| :--- | :--- | :--- | :--- |
| `Security:RequestSizeLimit:MaxSizeMb` | Int (`1`–`100`) | `15` | Maximum HTTP request payload size in MB enforced by `RequestSizeLimitMiddleware`. |

---

### 1.11 Public API Authentication (`Security:PublicAuth` — `PublicAuthOptions`, Public Host ONLY)

*Fail-closed runtime-validated (`ValidateOnStart => false`, [`PublicAuthOptionsValidator`](../src/EstateDataCollection.AzureFunctions.Public/Options/PublicAuthOptionsValidator.cs)).*

| Key | Type | Default | Non-Dev/Testing Hardening Rules & Notes |
| :--- | :--- | :--- | :--- |
| `Security:PublicAuth:Mode` | Enum (`Disabled`, `GatewaySubscriptionKey`, `OAuth2`, `SubscriptionKeyOrOAuth2`, `OAuth2AndSubscriptionKey`) | `Disabled` | Cannot be `Disabled` outside Dev/Testing. Recommended transition mode: `SubscriptionKeyOrOAuth2`. Legacy `Enabled` boolean still maps `true -> SubscriptionKeyOrOAuth2`, but `Mode=Disabled` + `Enabled=true` is rejected. |
| `Security:PublicAuth:RequireActorOnAuthenticatedRoutes` | Boolean | `true` | Must remain `true` outside Dev/Testing (rejects unidentifiable callers with HTTP `401`). |
| `Security:PublicAuth:TrustGatewayIdentityHeaders` | Boolean? | `null` *(auto)* | Defaults `true` unless `Mode = OAuth2`. Cannot be `true` when `Mode = OAuth2`. |
| `Security:PublicAuth:AllowSubscriptionKeyQueryParam` | Boolean? | `null` *(auto)* | Defaults `true` in Dev/Testing, `false` elsewhere. Cannot be `true` outside Dev/Testing. |
| `Security:PublicAuth:Issuer` / `ValidIssuers:<n>` | String / `string[]` | `null` / `[]` | Required when OAuth 2.0 is active. Multi-tenant Entra paths (`/common`, `/organizations`, `/consumers`) are rejected outside Dev/Testing. |
| `Security:PublicAuth:Audience` / `ValidAudiences:<n>` | String / `string[]` | `null` / `[]` | Required when OAuth 2.0 is active (e.g. `api://<public-client-id>`). |
| `Security:PublicAuth:OidcDiscoveryUrl` | URI | `null` | Required when OAuth 2.0 is active; must use HTTPS outside Dev/Testing. |
| `Security:PublicAuth:RequiredScopes:<n>` | `string[]` | `[]` | Optional delegated `scp`/`scope` claims (leave empty for pure M2M `client_credentials`). |
| `Security:PublicAuth:RequiredRoles:<n>` | `string[]` | `[]` | Optional app `roles`/`role` claims (e.g. `Edc.Public.Consume`). |
| `Security:PublicAuth:ClockSkewSeconds` | Int (`0`–`600`) | `60` | Allowed JWT clock skew. |
| `Security:PublicAuth:RequireHttpsMetadata` | Boolean | `true` | Must remain `true` outside Dev/Testing. |
| `Security:PublicAuth:SubscriptionKeyHeader` | String | `Ocp-Apim-Subscription-Key` | Primary APIM/FaUAPI subscription key header. |
| `Security:PublicAuth:SubscriptionKeyQueryParam` | String | `subscription-key` | Query param name (Dev/Testing only). |
| `Security:PublicAuth:SubscriptionIdHeader` | String | `X-FaUAPI-Subscription-Id` | APIM-forwarded subscription ID header. |
| `Security:PublicAuth:SubscriptionNameHeader` | String | `X-FaUAPI-Subscription-Name` | APIM-forwarded display name header. |
| `Security:PublicAuth:ClientIdHeader` | String | `X-FaUAPI-Client-Id` | APIM-forwarded OAuth client ID header. |
| `Security:PublicAuth:OrganisationIdHeader` | String | `X-FaUAPI-Organisation-Id` | Optional APIM-forwarded canonical organisation ID header (honoured only when `TrustGatewayIdentityHeaders` is effectively `true`). |
| `Security:PublicAuth:ActorTypeHeader` | String | `X-FaUAPI-Actor-Type` | Optional APIM-forwarded `ActorType` header (e.g. `Surveyor`; honoured only when `TrustGatewayIdentityHeaders` is effectively `true`). |
| `Security:PublicAuth:DefaultActorType` | Enum (`Unknown`, `Surveyor`) | `Surveyor` | Fallback `ActorType` when neither a persisted `OrganisationEnvelope`, `ActorTypeMap`, nor identity claims declare one. Set to `Unknown` to enforce strict fail-closed onboarding via `NullActorPolicy`. |
| `Security:PublicAuth:ActorOrganisationMap:<id-or-fingerprint>` | Map `<string, string>` | `{}` | Maps OAuth client ID, subscription ID, or `fauapi-key:<12hex>` fingerprint to a canonical `OrgKey` across credential rotations. |
| `Security:PublicAuth:ActorTypeMap:<org-or-actor-id>` | Map `<string, string>` | `{}` | Maps canonical `OrgKey`, OAuth client ID, subscription ID, or fingerprint to an `ActorType` name (e.g. `Surveyor`). |
| `Security:PublicAuth:ActorNameMap:<id-or-fingerprint>` | Map `<string, string>` | `{}` | Maps OAuth client ID, subscription ID, or `fauapi-key:<12hex>` fingerprint to friendly display name. Legacy alias `SubscriptionKeySurveyorMap` is also checked. |

---

### 1.12 Public OpenAPI & Scalar Docs (`OpenApi:Docs` — `OpenApiDocsOptions`, Public Host ONLY)

*Startup-validated (`ValidateOnStart => true`, [`OpenApiDocsOptionsValidator`](../src/EstateDataCollection.AzureFunctions.Public/Options/OpenApiDocsOptionsValidator.cs)).*

| Key | Type | Default | Constraints & Notes |
| :--- | :--- | :--- | :--- |
| `OpenApi:Docs:EnableSpecEndpoints` | Boolean | `true` | Serves `/api/openapi/{documentName}.json` and `.yaml`. |
| `OpenApi:Docs:EnableScalarUi` | Boolean? | `null` | Interactive Scalar UI at `/api/scalar/`. Auto-enabled outside Production when `null`; **setting `true` in `Production` fails host startup**. |
| `OpenApi:Docs:EnableTryItOut` | Boolean | `true` | Enables Scalar interactive request execution. |
| `OpenApi:Docs:SpecVersion` | String | `3.0` | Must be `"3.0"` (FaUAPI/APIM compatible) or `"3.1"`. |
| `OpenApi:Docs:FaUApiGatewayUrl` | URI? | `null` | Optional FaUAPI gateway URL added to `servers` (HTTPS required outside Dev/Testing). |
| `OpenApi:Docs:FaUApiOAuthTokenUrl` | URI? | `null` | Optional OAuth 2.0 token URL (HTTPS required outside Dev/Testing). |
| `OpenApi:Docs:FaUApiOAuthScope` | String? | `null` | Optional OAuth 2.0 scope documented on `FaUApiOAuth2`. |
| `OpenApi:Docs:IncludeOAuth2SecurityScheme` | Boolean? | `null` | Auto-enabled when token URL or scope is set. |
| `OpenApi:Docs:RequireOAuth2WithSubscriptionKey` | Boolean | `false` | Documents Subscription Key AND OAuth 2.0 as jointly required when `true`. |
| `OpenApi:Docs:WikiBaseUrl` | URI? | `null` | Optional base URL for OpenAPI `externalDocs` links. |
| `OpenApi:Docs:ExternalDocsDescription` | String | `Estate Data Collection API Wiki & Integration Guides` | Root `externalDocs` label. |

---

### 1.13 Admin Portal & Automation API Authentication (`Security:AdminAuth` — `AdminAuthOptions`, Admin Host ONLY)

*Fail-closed runtime-validated (`ValidateOnStart => false`, [`AdminAuthOptionsValidator`](../src/EstateDataCollection.AzureFunctions.Admin/Options/AdminAuthOptionsValidator.cs)).*

| Key | Type | Default | Non-Dev/Testing Hardening Rules & Notes |
| :--- | :--- | :--- | :--- |
| `Security:AdminAuth:Mode` | Enum (`Disabled`, `EasyAuth`) | `Disabled` | Must be `EasyAuth` outside Dev/Testing. Legacy `Enabled` boolean accepted, but `Mode=Disabled` + `Enabled=true` is rejected. |
| `Security:AdminAuth:AllowedTenantIds:<n>` | `string[]` | `[]` | **Required** (at least one Entra tenant GUID) outside Dev/Testing. |
| `Security:AdminAuth:RequirePlatformEasyAuthEnvVar` | Boolean | `true` | Must remain `true` outside Dev/Testing (requires `WEBSITE_AUTH_ENABLED=True`). |
| `Security:AdminAuth:AllowSyntheticEasyAuthHeaders` | Boolean | `false` | Dev/Testing only; **must be `false`** outside Dev/Testing. |
| `Security:AdminAuth:EnforceUiSameOriginCsrf` | Boolean | `true` | Must remain `true` outside Dev/Testing (enforces `Origin`/`Referer`/`Sec-Fetch-Site` on `/manage/*` mutations). |
| `Security:AdminAuth:RoleMappings:Operator` | String | `Edc.Admin.Operator` | Comma/semicolon-separated Entra App Role names or Security Group GUIDs for `/manage/*`. Blank fails closed (denies all). |
| `Security:AdminAuth:RoleMappings:Automation` | String | `Edc.Admin.Automation` | Comma/semicolon-separated Entra App Role names or Security Group GUIDs for `/api/*`. Blank fails closed. |
| `Security:AdminAuth:LoginPath` | String | `/.auth/login/aad` | Easy Auth browser login entry point. |
| `Security:AdminAuth:LogoutPath` | String | `/.auth/logout` | Easy Auth logout path (redirects to `/manage/signed-out`). |
| `Security:AdminAuth:AutomationJwt:Issuer` / `ValidIssuers:<n>` | String / `string[]` | `null` / `[]` | **Required** outside Dev/Testing for `/api/*` Bearer JWTs; single-tenant only. |
| `Security:AdminAuth:AutomationJwt:Audience` / `ValidAudiences:<n>` | String / `string[]` | `null` / `[]` | **Required** outside Dev/Testing. |
| `Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl` | URI | `null` | **Required** outside Dev/Testing (HTTPS absolute URI). |
| `Security:AdminAuth:AutomationJwt:RequiredScopes:<n>` | `string[]` | `[]` | Optional global scopes on Admin `/api/*` tokens. |
| `Security:AdminAuth:AutomationJwt:RequiredRoles:<n>` | `string[]` | `[]` | Optional global roles in addition to `RoleMappings:Automation`. |
| `Security:AdminAuth:AutomationJwt:ClockSkewSeconds` | Int (`0`–`600`) | `60` | Allowed JWT clock skew. |
| `Security:AdminAuth:AutomationJwt:RequireHttpsMetadata` | Boolean | `true` | Must remain `true` outside Dev/Testing. |

---

## Part 2: Individual Items Overridable by ODCS v3.2.0 Contracts

Parsed by [`OdcsContractParser`](../src/EstateDataCollection.Infrastructure/Registry/OdcsContractParser.cs) and resolved via [`OdcsContractParserExtensions.ResolveInputs`](../src/EstateDataCollection.Application/Extensions/OdcsContractParserExtensions.cs).

### 2.1 How ODCS `customProperties` & Input Precedence Work

1. **Both ODCS `customProperties` syntaxes are supported:**
   - Standard ODCS array form: `- property: <key>` (also accepts `name:` or `key:`) + `value: <any>`.
   - Key-value map form: `<key>: <any>`.
2. **Scope merging inside an ODCS file:** `OdcsContractParser` collects `customProperties` from the **contract root** first and then merges `customProperties` from the **selected `schema[i]` entry**. If both declare the same key, the `schema[i]` entry wins.
3. **API / Companion File Precedence:**
   - **Admin API (`POST /api/contracts/verify`, `POST /api/contracts/{name}/versions/{v}`):** Explicit JSON request properties (`validationPolicy`, `filePolicy`, `rulesJson`, `schemaJson`, `semanticVersion`) **always take precedence** over values extracted from `odcsYaml`.
   - **Draft Blob Ingestion (`draft-schemas/{group}/[version/]{schemaName}.{ext}`):** Companion `.schema.json` / `.rules.json` take precedence over ODCS-compiled JSON Schema / rules (ADR 0002 JSON-over-YAML precedence), and the folder `{group}` determines the Contract Group.
4. **Hard Limits:** Maximum YAML/JSON nesting depth is `64`.

---

### 2.2 Complete Catalogue of ODCS-Overridable Items

#### A. Contract Identity, Version & Structural Schema Compilation

| ODCS Field | Compiled / Stored Effect | Platform Default Overridden |
| :--- | :--- | :--- |
| `id`, `name` | Contract identifier / schema name fallback (when filename doesn't specify one). | — |
| `version` | Embedded Semantic Version (`Major.Minor.Patch`) evaluated against `ContractGroups:Groups:<group>:UpdatePolicy`. | Monotonic integer-only versioning |
| `schema[].name`, `logicalType` / `physicalType`, `properties[]`, `required`, `enum`, `items`, `description` | Compiled to Draft-07 JSON Schema (`$schema: http://json-schema.org/draft-07/schema#`). Non-required child properties become nullable (`["<type>", "null"]`). `timestamp` → `format: date-time`; `date` → `format: date`. | — |
| `logicalTypeOptions.pattern`, `logicalTypeOptions.format` | Emitted as JSON Schema `pattern` and `format` constraints (enforced when `Validation:RequireFormatValidation = true`). | — |

#### B. Embedded Quality Rules (`schema[].quality[]` or property-level `quality[]`)

Rules may be attached to the root `schema[i]` node or any nested property node (inheriting the node's dotted path if `path` is omitted). All metadata properties below are read from the rule object **or** from rule-level `customProperties`:

| Rule Field | Default | Effect / Override |
| :--- | :--- | :--- |
| `id` | `ODCS-RULE-<n>` | Unique rule identifier used in errors, `dependsOn`, and regression `expectedErrors`. |
| `type` | `custom` | Rule classification metadata. |
| `engine` | `Validation:DefaultEngine` (`jsonlogic`) | Overrides default engine per rule (`jsonlogic`, `cel`, `unique`). Must be in `Validation:EnabledEngines`. |
| `severity` | `Error` | `Critical`, `Error`, `Warning`, or `Info`. Compared against `FailOnMinimumSeverity` to decide blocking status. |
| `path` | Current schema node path (or `"/"`) | Target resolution path (supports nested array traversal `sites[].blocks[]`). |
| `stage` | `100` | Runbook execution stage (ascending integer order). |
| `order` | `0` | Execution order within a `stage`. |
| `dependsOn` | `null` | List of upstream rule IDs; rule is skipped if any dependency failed (validated as a DAG by `ContractConsistencyAnalyser`). |
| `stopOnFailure` | `null` *(auto-`true` for `Critical`)* | Halts evaluation of subsequent `stage`s when this rule fails. |
| `action` | Severity-derived | Advisory/rejection action label (e.g. `reject_submission`, `highlight_issue`). |
| `fields` | `null` | Composite uniqueness key list used by the `unique` batch engine. |
| `description` / `message` | `message` falls back to `description` | Human-readable rule description and violation message. |
| `implementation` / `assert` | `null` | Rule expression (JsonLogic AST object or CEL expression string). Advisory `Info` rules may omit it. |

#### C. Per-Schema Validation Policy (`SchemaValidationPolicy` via `customProperties`)

| Policy Property | Accepted ODCS `customProperties` Keys | Default | What It Overrides |
| :--- | :--- | :--- | :--- |
| `FailOnMinimumSeverity` | `failOnMinimumSeverity`, `validation.failOnMinimumSeverity` | `Error` | Minimum `RuleSeverity` (`Critical`, `Error`, `Warning`, `Info`) considered blocking for `IsSuccessful` / `IsReadyToFinalise`. Setting `Warning` promotes warnings to blocking errors for this contract only. |
| `CrossSubmissionDraftPolicy` | `crossSubmissionDraftPolicy`, `validation.crossSubmissionDraftPolicy` | `WarnOnDraftReferences` | Governs `/status`, `/check`, and `/finalise` when `cross-submission-enrichment` finds unfinalised sibling drafts: `AllowDraftReferences`, `WarnOnDraftReferences`, or `BlockFinaliseOnDraftReferences`. |
| `NumericToleranceOverride` | `numericToleranceOverride`, `validation.numericToleranceOverride` | `null` | Non-negative decimal (`>= 0`). Highest priority in `WorkflowContext.EffectiveNumericTolerance`: **Schema `NumericToleranceOverride` → App Config `Validation:CurrencyRoundingTolerance` → App Config `Validation:FloatArtifactEpsilon` (`1e-9`)**. |

#### D. Per-Schema Workflow Step Toggles, Operations & Settings (`workflow.steps` via `customProperties`)

Accepted `customProperties` containers:
- Direct object keys: **`workflow.steps`**, **`validation.workflow.steps`**, **`workflowSteps`**
- Nested under **`workflow`** or **`validation.workflow`** → `steps:`

Each step entry supports **two formats**:
1. **Boolean shorthand:** `cross-submission-enrichment: true`
2. **Full policy object:**
   - `enabled`: `bool` *(defaults to `false` if omitted in object form!)*
   - `operations`: `string[]` *(optional `WorkflowOperationKind` names: `SubmissionDraft`, `SubmissionStatus`, `SubmissionFinalise`, `SchemaVerify`, `SchemaIngest`, `FileUploadPreflight`, `FileTriage`)*
   - `settings` **or** `with`: key-value map of step-specific configuration *(both `settings:` and GitHub Actions-style `with:` are parsed identically by `OdcsContractParser`!)*

##### Exact 5-Layer Step Activation Precedence (`WorkflowStepActivationResolver`)

```text
Layer 1: Step Code DefaultEnabled
   ↓ overridden by
Layer 2: App Config — Validation:WorkflowStepDefaults:<stepId>
   ↓ overridden by
Layer 3: App Config — ContractGroups:Groups:<group>:StepDefaults:<stepId>
   ↓ overridden by (submission-files-enrichment ONLY)
Layer 4: Auto-Enable — true when effective SchemaFilePolicy.Enabled == true
   ↓ overridden by
Layer 5: ODCS / Admin API — SchemaValidationPolicy.Steps[<stepId>]
         (CLAMPED BY WorkflowStepGovernanceTier — see table below!)
   ↓ gated at execution time by
Layer 6: WorkflowStepBase.CanRun(...) — binding Enabled, Operations, DependsOnSteps, RunCondition, step guards
```

##### All 17 Built-In Workflow Steps & What ODCS Contracts Can Override

| Step ID (`WorkflowStepIds`) | Pipelines | Code Default | Governance Tier (ADR 0032) | Can ODCS Toggle `enabled`? | Can ODCS Narrow `operations`? | `settings` / `with` Keys Consumed | Ambient Output |
| :--- | :--- | :---: | :--- | :---: | :---: | :--- | :--- |
| `json-schema` | All 4 submission/verify | `true` | **`GroupGoverned`** | Only if group `AllowSchemaOptOut = true` *(default: **No**)* | Only if `AllowSchemaOptOut = true` | None | — |
| `identifier-extraction` | All 4 submission/verify | `true` | **`GroupGoverned`** | Only if group `AllowSchemaOptOut = true` *(default: **No**)* | Only if `AllowSchemaOptOut = true` | None *(uses `.meta.json` `IdentifierConfig`)* | `IdentifierContextItem` |
| `quality-rules` | All 4 submission/verify | `true` | **`GroupGoverned`** | Only if group `AllowSchemaOptOut = true` *(default: **No**)* | Only if `AllowSchemaOptOut = true` | None | Rule violations & engine traces |
| `payload-entity-enrichment` | All 4 submission/verify | `false` | **`SchemaConfigurable`** | **Yes** | **Yes** | None | `valid_site_ids`, `valid_block_ids`, `valid_evidence_ids` |
| `cross-submission-enrichment` | All 4 submission/verify | `false` | **`SchemaConfigurable`** | **Yes** *(also gates `identifier-index` writes!)* | **Yes** | None *(policy via `crossSubmissionDraftPolicy`)* | `ambient.cross_submission.*` & `cross_submission.*` |
| `reference-data-enrichment` | All 4 submission/verify | `false` | **`SchemaConfigurable`** | **Yes** | **Yes** | None *(loads from `reference-data` container / local path)* | `ambient.reference.*` & `reference.*` |
| `cde-view-enrichment` | All 4 submission/verify | `false` | **`SchemaConfigurable`** | **Yes** | **Yes** | **`views[]`** (`CdeViewQuerySpec` — see below) | `ambient.cde.<alias>` & `cde.<alias>` |
| `submission-files-enrichment` | All 4 submission/verify | `false` *(Auto-`true` if `filePolicy.enabled`)* | **`SchemaConfigurable`** | **Yes** *(can explicitly disable even when files enabled)* | **Yes** | None | `ambient.files.*` & `files.*` |
| `file-metadata-inspection` | `file-clean-triage` | `false` | **`SchemaConfigurable`** | **Yes** *(required if rules read `extractedMetadata.*`)* | **Yes** (`FileTriage` only) | None *(GPS gated by `filePolicy.extractGpsCoordinates`)* | `FileExtractedMetadata` on envelope → `ambient.files.*.extractedMetadata` |
| `file-policy-validation` | `file-upload-preflight` | `true` | **`PlatformGoverned`** | **Never** | **Never** | None | — |
| `file-quota-check` | `file-upload-preflight` | `true` | **`PlatformGoverned`** | **Never** | **Never** | None | — |
| `file-content-validation` | `file-clean-triage` | `true` | **`PlatformGoverned`** | **Never** | **Never** | None | — |
| `file-malicious-quarantine` | `file-malicious-triage` | `true` *(skips unless `QuarantineContainerName` set)* | **`PlatformGoverned`** | **Never** | **Never** | None | — |
| `org-security-flag-recording` | `file-malicious-triage` | `true` | **`PlatformGoverned`** | **Never** | **Never** | None | — |
| `file-await-external-scan` | `file-upload-preflight` | `true` | **`SecurityInvariant`** | **Never** *(even App Config cannot disable)* | **Never** | None | Suspends & writes `WorkflowSuspensionBookmark` |
| `file-stream-integrity` | `file-clean-triage` | `true` | **`SecurityInvariant`** | **Never** *(even App Config cannot disable)* | **Never** | None | Pins Defender `IfMatch` ETag + SHA-256 |
| `file-landing-cleanup` | `file-malicious-triage`, `file-scan-failed-triage` | `true` | **`SecurityInvariant`** | **Never** *(even App Config cannot disable)* | **Never** | None | Unconditional `landing` blob deletion |

##### Deep Dive: `cde-view-enrichment` `settings.views[]` (`CdeViewQuerySpec`)

Configured inside `workflow.steps.cde-view-enrichment.settings.views` (or `with.views`):

| Property | Required | Default | Description & Supported Tokens |
| :--- | :---: | :--- | :--- |
| `alias` | Yes | — | Logical alias exposed at `ambient.cde.<alias>` and `cde.<alias>` (hyphenated aliases also register an underscore alias for CEL). |
| `viewAddress` | Yes | — | Medal-agnostic view or static table path (e.g. `cde.gold.estate_sites` → `cde/gold/estate_sites.csv` in `BlobStatic`). |
| `filters` | No | `null` | Map of `<column>: <expr>`. Dynamic tokens: `$identifier.value`, `$identifier.type`, `$.dot.path`, `/json/pointer`, or literal string. |
| `mapping` | No | `null` | Source-column → output-property rename map (defaults to 1:1 passthrough). |
| `cacheSeconds` | No | `CdeView:DefaultCacheSeconds` (`300`) | Per-view cache TTL override in seconds (`<= 0` disables caching). |
| `onUnavailable` | No | `Skip` | Behaviour when provider returns `Unconfigured`, `Unavailable`, or errors: `Skip`, `Warn` (`RuleSeverity.Warning`), or `Fail` (`RuleSeverity.Error`). |

#### E. Per-Schema File Attachment Policy (`SchemaFilePolicy` via `customProperties`)

Accepted `customProperties` keys: **`filePolicy`**, **`files`**, **`files.policy`**, **`attachments.policy`**.

Every property below is subject to **monotonic ("tighten-only") platform enforcement** in both `ContractConsistencyAnalyser` (static verification) and `FileManagementOptions.ResolveEffectivePolicy` (runtime):

| ODCS `filePolicy` Property | Type | Default | Platform Reference (`Files:*`) | Effective Resolution / Clamp Rule |
| :--- | :--- | :--- | :--- | :--- |
| `enabled` | Boolean | `Files:DefaultSchemaFilesEnabled` (`false`) | `Files:Enabled` (global kill-switch) | Opts schema into binary attachments. Also auto-enables `submission-files-enrichment`. Still blocked if `Files:Enabled == false`. |
| `allowedExtensions` | `string[]` | Inherit platform allowlist | `Files:AllowedFileTypes` & `AlwaysDeniedExtensions` | **Strict subset only.** Static error `GOVERNANCE-FILE-EXTENSION-DENIED` / `GOVERNANCE-FILE-EXTENSION-NOT-ALLOWED` if any extension is denied or outside platform allowlist. Leading `.` optional (normalised lowercase). |
| `maxFileSizeMb` | Int (`> 0`) | `Files:MaxFileSizeMb` (`50`) | `Files:MaxFileSizeMb` | `Math.Min(schema, platform)` (also `<= maxSubmissionTotalSizeMb`). Static error `GOVERNANCE-FILE-MAX-SIZE` if exceeding platform ceiling. |
| `maxSubmissionTotalSizeMb` | Int (`> 0`) | `Files:MaxSubmissionTotalSizeMb` (`500`) | `Files:MaxSubmissionTotalSizeMb` | `Math.Min(schema, platform)`. Static error `GOVERNANCE-FILE-TOTAL-SIZE` if exceeding ceiling. |
| `maxFilesPerSubmission` | Int (`> 0`) | `Files:MaxFilesPerSubmission` (`100`) | `Files:MaxFilesPerSubmission` | `Math.Min(schema, platform)`. Static error `GOVERNANCE-FILE-MAX-COUNT` if exceeding ceiling. |
| `unsafeFileFinalisationPolicy` | `AllowAutoDeleted`, `BlockUntilDismissed` | `Files:DefaultUnsafeFilePolicy` | `Files:DefaultUnsafeFilePolicy` | **Tighten-only floor:** may escalate `AllowAutoDeleted -> BlockUntilDismissed`; static error `GOVERNANCE-FILE-UNSAFE-POLICY` if attempting to weaken a `BlockUntilDismissed` platform floor. |
| `invalidFileFinalisationPolicy` | `AllowAutoDeleted`, `BlockUntilDismissed` | `Files:DefaultInvalidFilePolicy` | `Files:DefaultInvalidFilePolicy` | **Tighten-only floor:** governs both `Invalid` and `ScanFailed` files. Static error `GOVERNANCE-FILE-INVALID-POLICY` if attempting to weaken platform floor. |
| `extractGpsCoordinates` | Boolean | `false` | `Files:AllowGpsMetadataExtraction` (`false`) | **Dual Opt-In AND Gate:** `platform && schema`. Static error `GOVERNANCE-FILE-GPS-FORBIDDEN` if schema requests `true` while platform is `false`. *(Requires `file-metadata-inspection` enabled to actually extract EXIF.)* |
| `categories[]` | Array of objects | `null` | Platform + schema ceilings | Named attachment buckets (rejects unknown categories with `422 FileCategoryNotAllowed` when non-empty):<br>• `name` *(required, unique case-insensitively)*<br>• `description` *(optional)*<br>• `allowedExtensions` *(must be within platform allowlist; narrows per category)*<br>• `maxFileSizeMb` *(must be `<= platform` and `<= schema maxFileSizeMb`; static error `GOVERNANCE-FILE-CATEGORY-MAX-SIZE`)*<br>• `maxFiles` *(int `> 0`; enforced on preflight quota check)*<br>• `minFiles` *(int `>= 0`, `<= maxFiles`; enforced on readiness/finalise)*<br>• `required` *(bool; if `true` and `minFiles` omitted, requires at least `1` `Ready` file on finalise)* |

> **Static Analyser Cross-Check for File Metadata:** If a quality rule references `ambient.files.*.extractedMetadata.*` (or `f.extractedMetadata.*` inside a CEL lambda) while `file-metadata-inspection` is not enabled in effective step activation, `ContractConsistencyAnalyser` emits a `disabled_step_ambient_reference` warning (`DisabledStepAmbientReferences`).

---

### 2.3 Hard Boundaries: What ODCS Contracts Can NEVER Override

Violations are rejected **at schema verification time** by `ContractConsistencyAnalyser` (non-downgradable `RuleSeverity.Error`, `check = "governance_policy_violation"`, immune to `ContractAnalyserProfile` overrides, executed **even when a schema has zero quality rules**) **and** re-clamped **fail-closed at runtime** (emitting `WorkflowStepGovernanceOverrideBlocked` telemetry):

| Blocked Attempt in ODCS | Static Rule ID / Error | Runtime Fail-Closed Fallback |
| :--- | :--- | :--- |
| Unknown step key in `workflow.steps` | `GOVERNANCE-UNKNOWN-STEP` | Ignored |
| Setting `enabled: false` on `SecurityInvariant`, `PlatformGoverned`, or `GroupGoverned` (when `AllowSchemaOptOut = false`) | `GOVERNANCE-STEP-DISABLE` | Step forced `Enabled = true`; `GovernanceOverrideBlocked = true` |
| Setting `operations: [...]` on a protected step (closing the `operations: ["SchemaVerify"]` bypass) | `GOVERNANCE-STEP-OPERATIONS` | Schema `Operations` list ignored (`AllowSchemaOperationNarrowing = false`) |
| Permitting an `AlwaysDenied` extension or extension absent from `Files:AllowedFileTypes` | `GOVERNANCE-FILE-EXTENSION-DENIED` / `GOVERNANCE-FILE-EXTENSION-NOT-ALLOWED` | Rejected at preflight (`422 FileTypeNotAllowed`) |
| Setting `maxFileSizeMb`, `maxSubmissionTotalSizeMb`, `maxFilesPerSubmission`, or category `maxFileSizeMb` above platform ceiling | `GOVERNANCE-FILE-MAX-SIZE`, `GOVERNANCE-FILE-TOTAL-SIZE`, `GOVERNANCE-FILE-MAX-COUNT`, `GOVERNANCE-FILE-CATEGORY-MAX-SIZE` | Clamped via `Math.Min(schema, platform)` |
| Weakening `unsafeFileFinalisationPolicy` / `invalidFileFinalisationPolicy` from `BlockUntilDismissed` to `AllowAutoDeleted` | `GOVERNANCE-FILE-UNSAFE-POLICY` / `GOVERNANCE-FILE-INVALID-POLICY` | Clamped to `BlockUntilDismissed` |
| Setting `extractGpsCoordinates: true` when `Files:AllowGpsMetadataExtraction == false` | `GOVERNANCE-FILE-GPS-FORBIDDEN` | Evaluated via `platform && schema` → `false` |
| Overriding `ContractGroups` (`UpdatePolicy`, `AnalyserProfile`, `AllowSchemaOptOut`) or switching `Group` on an existing `SchemaName` | Ignored / `GroupConflict` rejection | Platform `ContractGroupOptions` exclusively authoritative |
| Selecting, skipping, or reordering a workflow pipeline | Not parsed | Triggers / `IPipelineDispatcher` exclusively own pipeline routing |
| Configuring `identifierConfig` (`Type`, `JsonPointer`) inside ODCS | Not parsed | Configured via Admin API / Admin UI (stored in `.meta.json`; falls back to `Validation:DefaultIdentifier*`) |
| Overriding `Files:MaxTotalEnvelopesPerSubmission`, `Files:MaxOfficeZipEntries`, `Files:BlockOnPendingFiles`, `Files:Download:*`, `Files:SasExpiryMinutes`, `Blob:Landing:*`, or auth/storage settings | Not parsed | Platform App Configuration exclusively authoritative |

---

### 2.4 Annotated ODCS v3.2.0 Reference Contract Example

```yaml
apiVersion: v3.2.0
kind: DataContract
id: estate-condition-survey
name: estate-condition-survey
version: "2.1.0"
status: draft
domain: capital-delivery
tenant: DfE

customProperties:
  # 1. Validation Policy Overrides (SchemaValidationPolicy)
  - property: failOnMinimumSeverity
    value: Error                              # Critical | Error | Warning | Info
  - property: crossSubmissionDraftPolicy
    value: BlockFinaliseOnDraftReferences     # AllowDraftReferences | WarnOnDraftReferences | BlockFinaliseOnDraftReferences
  - property: numericToleranceOverride
    value: "0.005"                            # Overrides CurrencyRoundingTolerance & FloatArtifactEpsilon

  # 2. Opt-In Workflow Step Overrides (SchemaConfigurable steps only unless group sets AllowSchemaOptOut: true)
  - property: workflow.steps
    value:
      payload-entity-enrichment: true
      cross-submission-enrichment:
        enabled: true
        operations:
          - SubmissionDraft
          - SubmissionStatus
          - SubmissionFinalise
          - SchemaVerify
      reference-data-enrichment:
        enabled: true
      cde-view-enrichment:
        enabled: true
        with:                                 # Accepts either 'settings' or 'with'
          views:
            - alias: estate_sites
              viewAddress: cde.gold.estate_sites
              filters:
                urn: "$identifier.value"      # Also supports $identifier.type, $.path, /pointer, or literal
              mapping:
                site_code: siteId
                site_name: name
              cacheSeconds: 300               # Overrides CdeView:DefaultCacheSeconds
              onUnavailable: Warn             # Skip | Warn | Fail
      file-metadata-inspection:
        enabled: true                         # Opt-in post-scan image/PDF metadata inspection (FileTriage)
      # Note: submission-files-enrichment auto-enables because filePolicy.enabled == true below.

  # 3. File Attachment Policy Overrides (SchemaFilePolicy — strictly tighten-only vs Files:*)
  - property: filePolicy
    value:
      enabled: true
      allowedExtensions: [".jpg", ".jpeg", ".png", ".pdf"]
      maxFileSizeMb: 25                       # Must be <= Files:MaxFileSizeMb (50)
      maxSubmissionTotalSizeMb: 250           # Must be <= Files:MaxSubmissionTotalSizeMb (500)
      maxFilesPerSubmission: 50               # Must be <= Files:MaxFilesPerSubmission (100)
      unsafeFileFinalisationPolicy: BlockUntilDismissed
      invalidFileFinalisationPolicy: BlockUntilDismissed
      extractGpsCoordinates: false            # Requires Files:AllowGpsMetadataExtraction == true to set true
      categories:
        - name: site-photo
          description: Exterior photographs of surveyed blocks
          allowedExtensions: [".jpg", ".jpeg", ".png"]
          maxFileSizeMb: 15
          minFiles: 1
          maxFiles: 30
          required: true
        - name: asbestos-report
          description: Supporting asbestos survey PDF
          allowedExtensions: [".pdf"]
          maxFileSizeMb: 25
          maxFiles: 5
          required: false

schema:
  - name: submission
    logicalType: object
    quality:
      - id: SURVEY-CDE-001
        type: custom
        engine: cel
        severity: ERROR
        stage: 20
        order: 1
        path: "sites[]"
        description: Every submitted site must exist in the authoritative CDE estate_sites view.
        message: Site ID was not found in CDE estate_sites for this establishment.
        implementation: "ambient.cde.estate_sites.exists(s, s.siteId == this.id)"

      - id: SURVEY-PHOTO-001
        type: custom
        engine: cel
        severity: WARNING
        stage: 30
        order: 1
        path: "/"
        description: Uploaded site photos should have minimum width of 800px.
        message: One or more site-photo attachments are lower than 800px wide.
        implementation: >
          ambient.files.byCategory['site-photo'].all(f,
            f.status != 'Ready' || (has(f.extractedMetadata.width) && f.extractedMetadata.width >= 800))

    properties:
      - name: school
        logicalType: object
        required: true
        properties:
          - name: urn
            logicalType: string
            required: true
            logicalTypeOptions:
              pattern: "^[0-9]{6}$"
      - name: sites
        logicalType: array
        required: true
        items:
          logicalType: object
          required: true
          properties:
            - name: id
              logicalType: string
              required: true
```

---

## Part 3: Built-In Pipelines Today & Upcoming `pipeline` / `workflow.yml` Extensions

### 3.1 Current Built-In Pipeline, Event & Plugin Inventory (Implemented Today)

#### Registered Built-In Pipelines (`IBuiltInPipeline` → `BuiltInWorkflowDefinitionProvider`)

All 8 pipelines are auto-discovered by Scrutor and inspectable live via `GET /api/workflows` and `/manage/workflows`:

| Pipeline (`PipelineNames`) | Domain (`WorkflowPipelineDomain`) | Mode | OperationKind | ErrorPolicy | Trigger `IEvent` | Ordered Steps (Required / Condition / DependsOn) | Continuations |
| :--- | :--- | :---: | :--- | :---: | :--- | :--- | :--- |
| `submission-draft` | `SubmissionPayload` | `Direct` | `SubmissionDraft` | `Soft` | `SubmissionDraftValidatingEvent` | 1. `json-schema` (Req)<br>2. `identifier-extraction` (Req)<br>3. `identifier-access-check` (Opt, `PlatformGoverned`)<br>4. `payload-entity-enrichment` (Opt)<br>5. `cross-submission-enrichment` (Opt)<br>6. `reference-data-enrichment` (Opt)<br>7. `cde-view-enrichment` (Opt)<br>8. `submission-files-enrichment` (Opt)<br>9. `quality-rules` (Req, `NoCriticalIssues`, needs `json-schema`) | — |
| `submission-status` | `SubmissionPayload` | `Direct` | `SubmissionStatus` | `Soft` | `SubmissionStatusCheckingEvent` | Same 9 steps as `submission-draft` | — |
| `submission-finalise` | `SubmissionPayload` | `Direct` | `SubmissionFinalise` | `Hard` | `SubmissionFinaliseValidatingEvent` | Same 9 steps as `submission-draft` | — |
| `schema-verify` | `SchemaGovernance` | `Direct` | `SchemaVerify` | `Soft` | `SchemaVerificationRequestedEvent` | Same 9 steps, except `quality-rules` has `RunCondition: Always` and no `DependsOnSteps` | — |
| `file-upload-preflight` | `FileIngestion` | `Direct` | `FileUploadPreflight` | `Hard` | `FileUploadRequestedEvent` | 1. `file-policy-validation` (Req)<br>2. `file-quota-check` (Req, needs `file-policy-validation`)<br>3. `file-await-external-scan` (Req, needs `file-quota-check`, **Suspends**) | `FileScanVerdictReceived` → `file-clean-triage`, `file-malicious-triage`, `file-scan-failed-triage` |
| `file-clean-triage` | `FileTriage` | `Direct` | `FileTriage` | `Hard` | `FileScanCleanEvent` | 1. `file-stream-integrity` (Req)<br>2. `file-content-validation` (Req, needs `file-stream-integrity`)<br>3. `file-metadata-inspection` (Opt, `NoBlockingIssues`, needs `file-content-validation`) | — |
| `file-malicious-triage` | `FileTriage` | `Direct` | `FileTriage` | `Soft` | `FileScanMaliciousEvent` | 1. `file-malicious-quarantine` (Opt, `Always`)<br>2. `file-landing-cleanup` (Req, `Always`)<br>3. `org-security-flag-recording` (Opt, `Always`) | — |
| `file-scan-failed-triage` | `FileTriage` | `Direct` | `FileTriage` | `Soft` | `FileScanFailedEvent` | 1. `file-landing-cleanup` (Req, `Always`) | — |

#### Registered `IEvent` Catalogue (12 Typed Events)

| Category | Event Class Name | Purpose |
| :--- | :--- | :--- |
| **Direct Pipeline Triggers (8)** | `SubmissionDraftValidatingEvent`, `SubmissionStatusCheckingEvent`, `SubmissionFinaliseValidatingEvent`, `SchemaVerificationRequestedEvent`, `FileUploadRequestedEvent`, `FileScanCleanEvent`, `FileScanMaliciousEvent`, `FileScanFailedEvent` | Invoked inline via `IPipelineDispatcher.RunDirectForEventAsync` / `RunDirectContextForEventAsync`. |
| **Domain / Queued Fan-Out Events (4)** | `SubmissionFinalisedEvent`, `FileTriagedEvent`, `FilePromotedEvent`, `DraftSchemaUploadedEvent` | Dispatched via `IPipelineDispatcher.DispatchEventAsync` (fan-out to `Mode: Queued` pipelines once a concrete `IPipelineQueue` transport replaces `NullPipelineQueue`) or event ingestion triggers. |

#### Scrutor-Discovered Coordinator Plugins (Zero-Pipeline-Change Extensibility)

| Coordinator / Step | Plugin Interface | Built-In Plugins (`Id`, Order / Scope, Seekable Stream) |
| :--- | :--- | :--- |
| `QualityRuleCoordinator` (`quality-rules`) | `IQualityRuleEngine` | `jsonlogic`, `cel`, `unique` |
| `FileValidatorCoordinator` (`file-content-validation`) | `IFileValidator` | `magic-byte-validator` (`Order: 10`, `*`, non-seekable), `ooxml-macro-validator` (`Order: 20`, `.docx`/`.xlsx`/`.pptx`, seekable), `pdf-header-validator` (`Order: 20`, `.pdf`, non-seekable), `csv-encoding-validator` (`Order: 20`, `.csv`, non-seekable), `cad-gis-header-validator` (`Order: 20`, `.dwg`/`.dxf`/`.ifc`/`.geojson`, non-seekable) |
| `FileInspectorCoordinator` (`file-metadata-inspection`) | `IFileInspector` | `image-metadata-inspector` (`.jpg`/`.jpeg`/`.png`/`.webp`/`.heic`/`.heif`/`.tif`/`.tiff`, seekable), `pdf-metadata-inspector` (`.pdf`, seekable) |
| Static Verification | `IContractConsistencyAnalyser` | `contract-consistency-analyser` |
| Public Auth Resolution (`CompositeActorIdentityResolver`) | `IActorIdentityProvider` | `OAuth2` (`Priority: 10`), `FaUApiSubscriptionKey` (`Priority: 20`) |
| Actor Policy Resolution (`ActorPolicyResolver`) | `IActorPolicy` | `SurveyorActorPolicy` (`Priority: 50`, `ActorType.Surveyor`) + fail-closed `NullActorPolicy.Instance` |
| Automated Use-Case Guards (`SecurityGuardDecorator<,>`) | `ISecurityGuard` | `FileDownloadEnabledGuard` (`5`), `ActorPolicyRequirementGuard` (`10`), `SchemaAccessSecurityGuard` (`20`), `SubmissionAccessSecurityGuard` (`30`) |
| Multi-Connector CDE Routing (`CompositeCdeViewProvider`) | `ICdeViewConnector` | `blob-static` (`BlobStaticCdeViewProvider`, `Priority: 100`) |

---

### 3.2 Architecture Seam Already Built for Declarative `workflow.yml` / `pipeline.yml`

ADRs [0028](decisions/0028-standardised-workflow-step-base-runner-factory-and-context-items.md), [0031](decisions/0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), and [0032](decisions/0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md) deliberately designed the C# workflow engine as a **1-to-1 AST mirror** of a future GitHub Actions-style declarative YAML pipeline specification:

| Existing Engine Primitive (Implemented Today) | Future `workflow.yml` / `pipeline.yml` Key | Current Status & Extension Seam |
| :--- | :--- | :--- |
| `IWorkflowDefinitionProvider` | YAML file loader (`YamlWorkflowDefinitionProvider`) | **Seam Ready:** `PipelineRegistry` accepts `IEnumerable<IWorkflowDefinitionProvider>`. Adding a YAML provider (loading from bundled files, Git, or Blob Storage) registers YAML pipelines alongside `BuiltInWorkflowDefinitionProvider` with zero `WorkflowRunner` or `IPipelineDispatcher` changes. |
| `WorkflowDefinition.Name` | `name:` | Canonical pipeline identifier (e.g. `qa-ingest`, `file-triaged-webhook`). |
| `WorkflowDefinition.Domain` | `domain:` | `SubmissionPayload`, `FileIngestion`, `FileTriage`, `SchemaGovernance`, `General`. Groups pipelines in `GET /api/workflows` and `/manage/workflows`. |
| `WorkflowDefinition.Mode` | `mode:` | `Direct` (inline HTTP/Event Grid execution) or `Queued` (asynchronous fan-out via `IPipelineQueue`). |
| `WorkflowDefinition.OperationKind` | `operation:` | Optional semantic stage tag (`SubmissionDraft`, `SubmissionStatus`, `SubmissionFinalise`, `SchemaVerify`, `SchemaIngest`, `FileUploadPreflight`, `FileTriage`). |
| `WorkflowDefinition.ErrorPolicy` | `errorPolicy:` | `Soft` (report issues non-blockingly) or `Hard` (reject on blocking issues). |
| `WorkflowTriggerBinding` (`EventName`) | `on:` | Subscribes to any typed `IEvent` class name or dynamic `PipelineEvent` name. Multiple `Queued` pipelines may subscribe to the same event; only one `Direct` pipeline may own a given event. |
| `WorkflowStepBinding` | `steps:` | Maps `id:` / `uses:` → `StepId`, `needs:` → `DependsOnSteps`, `if:` → `RunCondition` (`Always`, `NoCriticalIssues`, `NoBlockingIssues`, `PreviousStepSucceeded`), `enabled:` → `Enabled`, `required:` → `Required`. |
| `WorkflowStepPolicy.Settings` (`with` / `settings`) | `steps[].with:` | **Extension Ready:** `OdcsContractParser` already accepts `with:` as an alias for `settings:`. Upcoming YAML pipelines will attach pipeline-level step defaults (`with:`) layered underneath per-schema `workflow.steps.<step>.with`. |
| `WorkflowStepAddress` (`PipelineName`, `StepName`, `Version`, `Runtime`) | `uses: <step>@<version><runtime>` | **Struct Ready:** Already formats `{pipeline}.{step}` and `{pipeline}.{step}@{version}{runtime}` across traces, audit entries, and OpenTelemetry tags to support versioned or out-of-process/remote steps (e.g. CDE / Databricks / HTTP steps). |
| `WorkflowContinuationBinding` | `continuations:` | Declares downstream pipelines awakened after `WorkflowStepOutcome.Suspend(...)` (`waitingForEvent`, `targetPipelines`, `description`) for `/manage/workflows` visualisation. |
| `IWorkflowBookmarkStore` + `IWorkflowContextRehydrator` + `IPipelineDispatcher.ResumeAsync` | Mid-pipeline suspend / resume | **Engine Ready:** Lightweight JSON bookmarks (`workflow-bookmarks/{pipelineName}/{correlationKey}.json`, ETag-guarded, W3C `TraceId` linked, 14–30d lifecycle retention) already support both linear mid-pipeline resume (`ResumeAtStepId`) and branching event continuations. |
| `IPipelineQueue` (`PipelineRunMessage`) | Async `mode: Queued` execution | **Contract Ready:** `PipelineDispatcher.DispatchEventAsync` / `EnqueueAsync` already serialise `PipelineRunMessage` (with `ExecutionId`, `OriginExecutionId`, `ParentTraceParent`, `ScopeContext`, `ActorDisplay`). Replace `NullPipelineQueue` with Azure Storage Queue / Service Bus + worker trigger to activate `Queued` YAML pipelines. |
| `WorkflowDefinitionIntegrityValidator` | Load-time YAML verification gate | **Validator Ready:** Automatically validates any `WorkflowDefinition` (C# or YAML) before activation. |

---

### 3.3 Illustrative Upcoming `workflow.yml` / `pipeline.yml` Blueprints

> [!NOTE]
> **Upcoming Extension (Not Yet Parsed at Runtime):** Today all 8 pipelines are compiled C# `IBuiltInPipeline` definitions. The YAML blueprints below show the exact planned declarative syntax derived directly from the existing `WorkflowDefinition`, `WorkflowStepBinding`, `WorkflowTriggerBinding`, `WorkflowContinuationBinding`, `WorkflowStepAddress`, and ADR 0028/0031/0032 contracts.

#### Blueprint 1: Direct Internal QA Ingestion Pipeline (`qa-ingest.workflow.yml`)

```yaml
apiVersion: edc.workflow/v1
kind: WorkflowPipeline
name: qa-ingest
domain: General
mode: Direct
operation: SubmissionFinalise
errorPolicy: Hard

on:
  - QaIngestValidatingEvent

steps:
  - id: schema-check
    uses: json-schema
    required: true
    if: Always

  - id: reference-data
    uses: reference-data-enrichment
    required: false
    if: Always

  - id: cde-views
    uses: cde-view-enrichment
    required: false
    if: Always

  - id: rules
    uses: quality-rules
    required: true
    needs: [json-schema]
    if: NoCriticalIssues
```

#### Blueprint 2: Queued Post-Triage Outbound Webhook / SOC Alert Pipeline (`file-triaged-notifications.workflow.yml`)

*(Activates once a concrete `IPipelineQueue` transport such as Azure Service Bus / Storage Queues replaces `NullPipelineQueue` and Phase 3 webhook/notification steps are registered.)*

```yaml
apiVersion: edc.workflow/v1
kind: WorkflowPipeline
name: file-triaged-notifications
domain: FileTriage
mode: Queued
errorPolicy: Soft

on:
  - FileTriagedEvent
  - FilePromotedEvent

steps:
  - id: dispatch-webhook
    uses: outbound-cloudevents-webhook@v1      # Illustrative future versioned step -> WorkflowStepAddress
    required: false
    if: Always
    with:
      signingAlgorithm: hmac-sha256
      maxRetries: 5
```

#### Blueprint 3: Suspend & Branching Continuation Pipeline (`file-upload-preflight` Declarative Equivalent)

```yaml
apiVersion: edc.workflow/v1
kind: WorkflowPipeline
name: file-upload-preflight
domain: FileIngestion
mode: Direct
operation: FileUploadPreflight
errorPolicy: Hard

on:
  - FileUploadRequestedEvent

steps:
  - uses: file-policy-validation
    required: true
  - uses: file-quota-check
    required: true
    needs: [file-policy-validation]
  - uses: file-await-external-scan              # SecurityInvariant: validator rejects enabled:false or required:false
    required: true
    needs: [file-quota-check]

continuations:
  - waitingForEvent: FileScanVerdictReceived
    targetPipelines:
      - file-clean-triage
      - file-malicious-triage
      - file-scan-failed-triage
    description: Continues into clean, malicious, or scan-failed triage upon Defender for Storage Event Grid verdict.
```

---

### 3.4 Governance Invariants & Roadmap for `workflow.yml` Extensions

#### Non-Negotiable Rules Enforced on Every YAML Pipeline

1. **Platform-Owned Only (Never Inside ODCS Contracts):** `workflow.yml` / `pipeline.yml` files live in platform-controlled repositories or platform-governed storage — external schema/ODCS authors can never author, select, reorder, or replace pipelines.
2. **Load-Time Integrity Validation (`WorkflowDefinitionIntegrityValidator`):**
   - **No ambiguous `Direct` triggers:** Binding the same `Direct` event name to two pipelines fails validation.
   - **`SecurityInvariant` protection:** Any `SecurityInvariant` step referenced in a pipeline **must** be `enabled: true` and `required: true`.
   - **Operation compatibility:** Every bound step's `SupportedOperations` (if non-null) must include the pipeline's `OperationKind`.
   - **Step registry check (recommended for YAML loader):** Reject unknown `uses:` step IDs and cyclic `needs:` graphs at load time (mirroring `ContractConsistencyAnalyser`).
3. **Immutable Precedence Preservation:** Even when pipelines are defined in YAML, runtime execution still applies the full `WorkflowStepActivationResolver` hierarchy and `WorkflowStepGovernanceTier` clamps so ODCS contracts can still only configure `SchemaConfigurable` steps (or `GroupGoverned` when `AllowSchemaOptOut: true`).
4. **Live Observability Parity:** Every YAML-loaded `WorkflowDefinition` automatically appears in `GET /api/workflows`, `/manage/workflows`, `ExecutionScope` audit trails, and OpenTelemetry spans with structured `WorkflowStepAddress` tags.

#### Upcoming Phase 3 & Declarative Workflow Extension Roadmap

| Extension | Building Block Already in Code | What Remains to Wire |
| :--- | :--- | :--- |
| **Declarative `workflow.yml` Loader** | `IWorkflowDefinitionProvider`, `WorkflowDefinition`, `WorkflowStepBinding`, `WorkflowStepAddress` (`@version`/`runtime`), `WorkflowDefinitionIntegrityValidator` | Implement `YamlWorkflowDefinitionProvider` (+ YAML schema validation, cyclic `needs:` check, and pipeline-level `with:` step defaults). |
| **Queued Async Fan-Out Pipelines** | `WorkflowExecutionMode.Queued`, `IPipelineQueue`, `PipelineRunMessage`, `DispatchEventAsync` (`SubmissionFinalisedEvent`, `FileTriagedEvent`, `FilePromotedEvent`) | Concrete Azure Storage Queue / Service Bus `IPipelineQueue` implementation + queue consumer Function trigger. |
| **Outbound M2M Webhooks & SOC Alerts** | `FileTriagedEvent`, `FilePromotedEvent`, `OrganisationSecurityFlag` | CloudEvents 1.0 + HMAC-SHA256 webhook step subscribed via `Mode: Queued`. |
| **Optional Lossless File Optimisation** | `FileCleanTriagePipeline` + `IFileInspector`/`IFileValidator` coordinator pattern | New `file-lossless-optimisation` step (`SchemaConfigurable`, `DefaultEnabled: false`). |
| **Per-Category Client Metadata Schemas** | `SchemaFileCategoryPolicy`, `FileManagementOptions.AllowClientMetadata` | Optional JSON Schema attachment per category in `SchemaFilePolicy`. |
| **Bookmark Timeout Sweeper & Admin Forensics** | `workflow-bookmarks/` container, `IWorkflowBookmarkStore`, `OriginTraceId` / `ResumedTraceId` | Scheduled sweeper transitioning expired `Suspended` bookmarks → `TimedOut`, plus Admin UI views for Security Alerts (`organisations/security-flags/**`) and Bookmarks/DLQ replay. |
| **Dedicated `AzureFunctions.FileWorker` Split** | `Files:EnableEventGridTriggers`, Application/Infrastructure-owned triage pipelines | Optional host extraction moving only `MarkFileScanningEvent` and `ProcessFileScanVerdictEvent` with zero pipeline changes. |

---

## Appendix: Minor Drift Spotted Between Existing `docs/CONFIGURATION.md` and Current Code

During verification for this manual, a few small documentation drifts were identified in [`docs/CONFIGURATION.md`](CONFIGURATION.md) relative to the current branch code (this manual reflects the verified code):

1. **`ContractGroups:Groups:<name>:DefaultPipelineKey`:** Still listed in `docs/CONFIGURATION.md`, but removed from [`ContractGroupProfile.cs`](../src/EstateDataCollection.Domain/Schema/ContractGroupProfile.cs) (triggers/endpoints own pipeline routing per ADRs 0028–0029).
2. **Built-in Contract Groups (`qa-ingest`, `qa-results`):** Still shown in `docs/CONFIGURATION.md` as built-in defaults, whereas [`ContractGroupOptions.cs`](../src/EstateDataCollection.Application/Models/Options/ContractGroupOptions.cs) now seeds **only `submission`** by default; `qa-ingest` and `qa-results` are custom configuration profiles ([spike doc](spikes/workflows/qa-and-non-submission-pipelines.md)).
3. **`Validation:TreatWarningsAsErrors`:** Exists on [`ValidationOptions.cs`](../src/EstateDataCollection.Application/Models/Options/ValidationOptions.cs#L44), but runtime blocking severity is currently controlled solely by `SchemaValidationPolicy.FailOnMinimumSeverity`.
4. **`Edc:Sentinel` live reload:** `AddAppConfiguration` registers the 5-minute sentinel watch, but `UseAzureAppConfiguration()` middleware and `IOptionsSnapshot`/`IOptionsMonitor` are not currently wired, so operators should recycle the Function App when immediate config pickup is needed.
