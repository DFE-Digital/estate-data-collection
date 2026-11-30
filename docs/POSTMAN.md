# Postman Development & Test Kit

This directory contains the official Postman collection and environment configurations for testing, debugging, and automating requests against the **Estate Data Collection (EDC)** platform across both the **Public/External Function App** (`baseUrl`) and the **Internal Admin Function App** (`adminBaseUrl` / `adminManageBaseUrl`).

## Files in This Kit

| File | Description |
| :--- | :--- |
| **[`EstateDataCollection.postman_collection.json`](./postman/EstateDataCollection.postman_collection.json)** | Main Postman collection (Format v2.1.0) with automated test scripts, multi-engine verification, ODCS v3.2.0 contracts, state chaining, and Folder 7 authentication verification steps. |
| **[`EstateDataCollection.Local.postman_environment.json`](./postman/EstateDataCollection.Local.postman_environment.json)** | Environment for local development (`http://localhost:7071/api` for Public API, `http://localhost:7072/api` for Admin API, `http://localhost:7072` for Admin UI). |
| **[`EstateDataCollection.Dev.postman_environment.json`](./postman/EstateDataCollection.Dev.postman_environment.json)** | Environment for Azure Development Function Apps (FaUAPI / Entra ID OAuth 2.0 + Function Keys). |

## Collection Structure & Features

The collection is organized into eight logical folders reflecting the EDC Public and Admin domains (plus a collection-level pre-request script that automatically attaches configured Bearer JWT / FaUAPI Subscription Key headers to Folders 1–6 when populated, while staying completely silent in local `Mode = Disabled` development):

### `0. Diagnostics & Health (Public API)`
- **`0.1 Get About & Service Version`** (`GET {{baseUrl}}/about`):
  - Anonymous health check.
  - Verifies service name, CalVer version (`version` / `informativeVersion`), Git commit `sha`, and runtime `environment`.

### `1. Admin Verification & Dry-Run (Admin API)`
- **`1.1 Verify Schema Candidate (Draft 2020-12 & Fixtures)`** (`POST {{adminBaseUrl}}/schemas/verify`):
  - Tests schema syntax against JSON Schema Draft 2020-12 / Draft-07 and executes validation assertions against sample valid and invalid fixtures without writing to Azure Blob Storage.
- **`1.2 Verify Standalone Quality Rules (Direct Array - JsonLogic & CEL)`** (`POST {{adminBaseUrl}}/schemas/verify`):
  - Validates standalone `jsonlogic` and `cel` quality rule definitions posted as a raw JSON array.
- **`1.3 Verify Multi-Engine Quality Rules with Fixtures (JsonLogic + CEL)`** (`POST {{adminBaseUrl}}/schemas/verify`):
  - Evaluates both `jsonlogic` and `cel` quality rules against valid and invalid golden fixtures in a dry-run.
- **`1.4 Verify Paired Draft-07 Schema & Quality Rules (Route A)`** (`POST {{adminBaseUrl}}/schemas/verify`):
  - Tests Route A (`schemaJson` + `rulesJson`) exported from ODCS contracts alongside sample fixtures.
- **`1.5 Verify ODCS v3.2.0 Contract via Raw YAML (Route B)`** (`POST {{adminBaseUrl}}/schemas/verify`):
  - Posts a raw ODCS v3.2.0 YAML `DataContract` (`Content-Type: application/yaml`), compiling it to Draft-07 JSON Schema and extracting embedded quality rules.
- **`1.6 Verify ODCS v3.2.0 Contract via JSON Envelope & Fixtures (Route B)`** (`POST {{adminBaseUrl}}/schemas/verify`):
  - Verifies an `odcsYaml` contract wrapped in JSON alongside `sampleValidFixtures` and `sampleInvalidFixtures`.

### `2. Admin Schema Ingestion, Scheduling & Catalogue (Admin API)`
- **`2.1 Submit Schema v1 with Companion Rules (Unscheduled 'Validated')`** (`POST {{adminBaseUrl}}/schemas/{{schemaName}}/versions/1`):
  - Commits Schema v1 and companion `rulesJson` to the `schemas` container in `Validated` (unscheduled) state.
- **`2.2 Submit Schema v2 (Evolution - Unscheduled 'Validated')`** (`POST {{adminBaseUrl}}/schemas/{{schemaName}}/versions/2`):
  - Demonstrates schema evolution (`school_capacity` removed) stored initially as `Validated` (unscheduled).
- **`2.3 Submit ODCS v3.2.0 Contract via Raw YAML (edc-survey-sites v1)`** (`POST {{adminBaseUrl}}/schemas/{{odcsSiteSchemaName}}/versions/1`):
  - Directly ingests an ODCS v3.2.0 YAML contract (`Content-Type: application/yaml`), persisting `.schema.json`, `.rules.json`, `.odcs.yaml`, and `.meta.json`.
- **`2.4 Get Admin Schema Catalogue (Includes Unscheduled & Retired)`** (`GET {{adminBaseUrl}}/schemas?includeUnscheduled=true&includeFields=true`):
  - Lists all schemas in the registry, including unscheduled (`Validated` / `Draft`) and `Retired` versions.
- **`2.5 Get Admin Schema Version Detail (Includes Raw JSON Schema & Rules)`** (`GET {{adminBaseUrl}}/schemas/{{schemaName}}/versions/1?includeUnscheduled=true&includeRawJsonSchema=true`):
  - Returns full version metadata, extracted field descriptors and constraints, quality rule summaries, and raw JSON Schema.
- **`2.6 Schedule / Activate Schema v1 (edc_payload)`** (`PATCH {{adminBaseUrl}}/schemas/{{schemaName}}/versions/1/schedule`):
  - Assigns `effectiveFromUtc` and `effectiveToUtc` (`lifecycleAction: "Schedule"`) so Schema v1 transitions to `Active`.
- **`2.7 Schedule / Activate ODCS Schema v1 (edc-survey-sites)`** (`PATCH {{adminBaseUrl}}/schemas/{{odcsSiteSchemaName}}/versions/1/schedule`):
  - Activates the `edc-survey-sites` v1 contract.
- **`2.8 Schedule Schema v2 for Future Window`** (`PATCH {{adminBaseUrl}}/schemas/{{schemaName}}/versions/2/schedule`):
  - Schedules Schema v2 for a future effective window.
- **`2.9 Deprecate Schema v2 (Lifecycle Action)`** (`PATCH {{adminBaseUrl}}/schemas/{{schemaName}}/versions/2/schedule`):
  - Transitions Schema v2 to `Deprecated` via `lifecycleAction: "Deprecate"` (also supports `"Retire"`).

### `3. Public Schema Discovery & Catalogue (Public API)`
- **`3.1 List Publicly Visible Schemas`** (`GET {{baseUrl}}/schemas?includeFields=true`):
  - Returns only scheduled/active schemas (`Active`, `Scheduled`, `Deprecated`) with their `activeVersion`, version summaries, and extracted `activeVersionFields`.
- **`3.2 Get Public Schema Catalogue Entry by Name`** (`GET {{baseUrl}}/schemas/{{schemaName}}?includeFields=true`):
  - Retrieves a single schema's public catalogue entry and active version field tree.
- **`3.3 Get Public Schema Version Detail (Fields, Constraints & Quality Rules)`** (`GET {{baseUrl}}/schemas/{{schemaName}}/versions/1?includeRawJsonSchema=true`):
  - Retrieves extracted field descriptors, validation constraints, quality rule summaries, and optional `rawJsonSchema` for a publicly visible schema version.
- **`3.4 Get Public ODCS Schema Version Detail (edc-survey-sites v1)`** (`GET {{baseUrl}}/schemas/{{odcsSiteSchemaName}}/versions/1?includeRawJsonSchema=true`):
  - Retrieves the compiled ODCS schema fields and extracted `CDC-DQ1-JSONLogic` quality rule summary.

### `4. Submission Lifecycle - CDC Survey (Public API)`
- **`4.1 Create Submission Session (Auto Schedule - cdc_survey)`** (`POST {{baseUrl}}/submissions/{{cdcSchemaName}}`):
  - Automatically resolves the active `cdc_survey` schema schedule and captures `submissionId` (and `cdcSubmissionId`) into Postman variables.
- **`4.2 Create Submission Session (Explicitly Pin Version 1 - cdc_survey)`** (`POST {{baseUrl}}/submissions/{{cdcSchemaName}}?version=1`):
  - Explicitly pins the `cdc_survey` session to Schema v1 and updates `submissionId` (and `cdcSubmissionId`).
- **`4.3 Get Submission Status (Initial Draft - Awaiting Payload)`** (`GET {{baseUrl}}/submissions/{{submissionId}}`):
  - Checks the newly created session status (`Draft`, `hasDraftPayload: false`, `isReadyToFinalise: false`).
- **`4.4 Upload Draft 1 (Incomplete CDC Survey - Fails Step 1 JSON Schema)`** (`PUT {{baseUrl}}/submissions/{{submissionId}}`):
  - Persists partial `cdc_survey` draft to `payloads` container and returns HTTP 200 with `isSuccessful: false` and `pendingErrors`.
- **`4.5 Upload Draft 2 (Passes Step 1, Fails Step 2 RULE-CONDITION-GRADE-D)`** (`PUT {{baseUrl}}/submissions/{{submissionId}}`):
  - Tests business rule diagnostics (`condition_grade: "D"` with empty `repairs`) on partial/draft saves.
- **`4.6 Check Submission Readiness (Not Ready)`** (`GET {{baseUrl}}/submissions/{{submissionId}}/check`):
  - Merges timestamped draft chunks and confirms `isReadyToFinalise: false` with actionable `nextSteps`.
- **`4.7 Attempt Finalise While Invalid (422 Unprocessable Entity)`** (`POST {{baseUrl}}/submissions/{{submissionId}}/finalise`):
  - Verifies that invalid drafts are rejected with HTTP 422 on finalisation.
- **`4.8 Upload Draft 3 (Complete & Valid CDC Survey)`** (`PUT {{baseUrl}}/submissions/{{submissionId}}`):
  - Complete `cdc_survey` payload meeting all Schema v1 and quality rule requirements (`isSuccessful: true`, `pendingErrors: []`).
- **`4.9 Check Submission Readiness (Ready to Finalise)`** (`GET {{baseUrl}}/submissions/{{submissionId}}/check`):
  - Confirms `isReadyToFinalise: true` and zero `pendingErrors` prior to finalisation.
- **`4.10 Finalise Submission (Success - Promote to Processed)`** (`POST {{baseUrl}}/submissions/{{submissionId}}/finalise`):
  - Verifies payload integrity, stamps SHA-256 hash, and promotes the blob from `payloads` to `processed`.
- **`4.11 Get Submission Status (Finalised)`** (`GET {{baseUrl}}/submissions/{{submissionId}}`):
  - Confirms the submission status has transitioned to `Finalised`.

### `5. ODCS v3.2.0 Survey Sites Workflow (edc-survey-sites)`
- **`5.1 Create ODCS Survey Sites Submission Session`** (`POST {{baseUrl}}/submissions/{{odcsSiteSchemaName}}?version=1`)
- **`5.2 Upload Invalid ODCS Draft (Fails CDC-DQ1-JSONLogic: updated_at < created_at)`** (`PUT {{baseUrl}}/submissions/{{odcsSubmissionId}}`)
- **`5.3 Upload Valid ODCS Draft (Conforms to Draft-07 Schema & CDC-DQ1-JSONLogic)`** (`PUT {{baseUrl}}/submissions/{{odcsSubmissionId}}`)
- **`5.4 Finalise ODCS Survey Sites Submission`** (`POST {{baseUrl}}/submissions/{{odcsSubmissionId}}/finalise`)

### `6. CDC Survey Two-Step Validation Pipeline (10 Quality Rules)`
- **`6.1 Submit CDC Survey Schema v1 + 10 Quality Rules`** (`POST {{adminBaseUrl}}/schemas/{{cdcSchemaName}}/versions/1`)
- **`6.2 Schedule / Activate CDC Survey Schema v1`** (`PATCH {{adminBaseUrl}}/schemas/{{cdcSchemaName}}/versions/1/schedule`)
- **`6.3 Create CDC Survey Submission Session`** (`POST {{baseUrl}}/submissions/{{cdcSchemaName}}`)
- **`6.4 Upload CDC Draft 1 (Fails Step 1 JSON Schema)`** (`PUT {{baseUrl}}/submissions/{{cdcSubmissionId}}`)
- **`6.5 Upload CDC Draft 2 (Passes Step 1, Fails Step 2 RULE-CONDITION-GRADE-D)`** (`PUT {{baseUrl}}/submissions/{{cdcSubmissionId}}`)
- **`6.6 Upload Complete & Valid CDC Survey Payload`** (`PUT {{baseUrl}}/submissions/{{cdcSubmissionId}}`)
- **`6.7 Finalise CDC Survey Submission`** (`POST {{baseUrl}}/submissions/{{cdcSubmissionId}}/finalise`)

### `7. Authentication Mechanics & Verification`
Dedicated step-by-step requests for testing every authentication and hardening control across the Public and Admin hosts (each request sets explicit headers without automatic injection):

- **`7.1 Acquire Public API OAuth 2.0 Token (Entra client_credentials)`** (`POST https://login.microsoftonline.com/{{entraTenantId}}/oauth2/v2.0/token`):
  - Exchanges `publicOAuthClientId` / `publicOAuthClientSecret` / `publicOAuthScope` for a Bearer JWT and stores it in `publicAccessToken` (automatically picked up by Folders 3–6 and Steps 7.5–7.6).
- **`7.2 Acquire Admin Automation OAuth 2.0 Token (Entra client_credentials)`** (`POST https://login.microsoftonline.com/{{entraTenantId}}/oauth2/v2.0/token`):
  - Exchanges `adminOAuthClientId` / `adminOAuthClientSecret` / `adminOAuthScope` for an Entra Bearer JWT holding `Edc.Admin.Automation` (or mapped Entra Group GUID) and stores it in `adminAccessToken` (automatically picked up by Folders 1–2 and Step 7.10).
- **`7.3 Public API — Unauthenticated Request Rejected (401)`** (`GET {{baseUrl}}/schemas`):
  - Verifies HTTP `401` (`application/problem+json`) when no Bearer JWT or subscription key is supplied.
- **`7.4 Public API — Subscription Key Authentication (FaUAPI)`** (`GET {{baseUrl}}/schemas`):
  - Authenticates with `Ocp-Apim-Subscription-Key` (and optional `X-FaUAPI-Subscription-Id` / `X-FaUAPI-Subscription-Name` when simulating APIM locally).
- **`7.5 Public API — OAuth 2.0 Bearer JWT Authentication`** (`GET {{baseUrl}}/schemas`):
  - Authenticates with `Authorization: Bearer {{publicAccessToken}}` (`authMechanic = OAuth2`).
- **`7.6 Public API — Dual Mode (OAuth 2.0 + Subscription Key, OAuth Prioritised)`** (`GET {{baseUrl}}/schemas`):
  - Sends both credentials together; verifies OAuth-first priority (`FaUApiOAuth2+SubscriptionKey`, `authMechanic = OAuth2`).
- **`7.7 Public API — Invalid Bearer Token + Valid Subscription Key Rejected (401, No Fallback)`** (`GET {{baseUrl}}/schemas`):
  - Verifies a forged/expired Bearer token fails closed (`401`, `WWW-Authenticate: Bearer error="invalid_token"`) and never falls back to subscription keys.
- **`7.8 Public API — Spoofed X-FaUAPI-Client-Id Alone Rejected (401)`** (`GET {{baseUrl}}/schemas`):
  - Verifies `X-FaUAPI-Client-Id` is never trusted as a credential.
- **`7.9 Admin API — Missing Bearer Token Rejected (401)`** (`GET {{adminBaseUrl}}/schemas`):
  - Verifies `/api/*` requires a Bearer JWT even when `x-functions-key` is supplied, and returns `Cache-Control: no-store`.
- **`7.10 Admin API — Valid Automation Bearer JWT (200)`** (`GET {{adminBaseUrl}}/schemas`):
  - Verifies `x-functions-key` + valid Entra Bearer JWT (`Edc.Admin.Automation` / mapped Group) returns `200 OK` with security headers.
- **`7.11 Admin UI — Unauthenticated GET Redirects to Entra Login (302)`** (`GET {{adminManageBaseUrl}}/manage`, `followRedirects: false`):
  - Verifies `302` redirect to `/.auth/login/aad` + `Content-Security-Policy` and `X-Frame-Options: DENY`.
- **`7.12 Admin UI — Authenticated GET with Synthetic Easy Auth Header (Local Dev Only)`** (`GET {{adminManageBaseUrl}}/manage`):
  - Auto-generates a Base64 `X-MS-CLIENT-PRINCIPAL` header in its pre-request script (requires `Security:AdminAuth:AllowSyntheticEasyAuthHeaders=true` in local `Development`).
- **`7.13 Admin UI — Cross-Origin POST Blocked by CSRF Guard (403)`** (`POST {{adminManageBaseUrl}}/manage/workbench/verify`):
  - Sends `Origin: https://evil.example` + `Sec-Fetch-Site: cross-site` and verifies `AdminSecurityHeadersMiddleware` blocks with `403`.
- **`7.14 Admin UI — Same-Origin POST Allowed by CSRF Guard`** (`POST {{adminManageBaseUrl}}/manage/workbench/verify`):
  - Sends matching `Origin: {{adminManageBaseUrl}}` + `Sec-Fetch-Site: same-origin` and verifies the CSRF guard passes.

## Environment Variables Reference

| Variable | Description | Local Default | Azure Cloud Example |
| :--- | :--- | :--- | :--- |
| `baseUrl` | Public API base URL (use FaUAPI gateway URL in Azure) | `http://localhost:7071/api` | `https://<fauapi-gateway>/api` |
| `adminBaseUrl` | Internal Admin API base URL | `http://localhost:7072/api` | `https://func-edc-admin-dev-uksouth.azurewebsites.net/api` |
| `adminManageBaseUrl` | Admin UI root URL (without `/api`) | `http://localhost:7072` | `https://func-edc-admin-dev-uksouth.azurewebsites.net` |
| `schemaName` | Generic schema partition key | `edc_payload` | `edc_payload` |
| `cdcSchemaName` | CDC full survey schema key | `cdc_survey` | `cdc_survey` |
| `odcsSiteSchemaName` | ODCS v3.2.0 survey sites schema key | `edc-survey-sites` | `edc-survey-sites` |
| `functionKey` | Public Azure Function key *(injected by APIM in Azure)* | *(Empty locally)* | *(Empty when calling via FaUAPI)* |
| `adminFunctionKey` | Admin Azure Function key | *(Empty locally)* | `YW5vdGhlci1hZG1pbi1rZXk=` |
| `entraTenantId` | Microsoft Entra ID tenant GUID | *(Empty for `Disabled`)* | `9c7d9dd3-840c-4b3f-818e-552865082e16` |
| `publicOAuthClientId` | Public consumer OAuth 2.0 `client_id` | *(Empty)* | `<so-client-id>` |
| `publicOAuthClientSecret` | Public consumer OAuth 2.0 `client_secret` | *(Empty)* | `<so-client-secret>` |
| `publicOAuthScope` | Public API OAuth 2.0 scope | *(Empty)* | `api://<edc-public-app-id>/.default` |
| `publicAccessToken` | Auto-populated by **Step 7.1** (used across Folders 3–6) | *(Managed dynamically)* | *(Managed dynamically)* |
| `fauapiSubscriptionKey` | FaUAPI `Ocp-Apim-Subscription-Key` | *(Empty)* | `<fauapi-subscription-key>` |
| `fauapiSubscriptionId` | Simulated `X-FaUAPI-Subscription-Id` (local testing only) | `sub-local-surveyor-01` | *(Empty — APIM overrides this)* |
| `fauapiSubscriptionName` | Simulated `X-FaUAPI-Subscription-Name` (local testing only) | `Local Pilot Surveyor` | *(Empty — APIM overrides this)* |
| `adminOAuthClientId` | Admin Automation Service Principal `client_id` | *(Empty)* | `<admin-automation-client-id>` |
| `adminOAuthClientSecret` | Admin Automation Service Principal `client_secret` | *(Empty)* | `<admin-automation-client-secret>` |
| `adminOAuthScope` | Admin API OAuth 2.0 scope | *(Empty)* | `api://<edc-admin-app-id>/.default` |
| `adminAccessToken` | Auto-populated by **Step 7.2** (used across Folders 1–2) | *(Managed dynamically)* | *(Managed dynamically)* |
| `adminSyntheticTenantId` | `tid` claim embedded in synthetic local Easy Auth header (Steps 7.12–7.14) | `local-tenant-1` | *(Unused in Azure)* |
| `adminSyntheticEasyAuthPrincipal` | Optional custom Base64 `X-MS-CLIENT-PRINCIPAL` override (local only) | *(Auto-generated if blank)* | *(Unused in Azure)* |
| `submissionId` | Auto-populated by 4.1 / 4.2 / 6.3 | *(Managed dynamically)* | *(Managed dynamically)* |
| `odcsSubmissionId` | Auto-populated by 5.1 | *(Managed dynamically)* | *(Managed dynamically)* |
| `cdcSubmissionId` | Auto-populated by 4.1 / 4.2 / 6.3 | *(Managed dynamically)* | *(Managed dynamically)* |

> [!TIP]
> **Quick start with Authentication enabled (Local or Azure Dev):**
> 1. Fill in `entraTenantId`, `publicOAuth*`, `adminOAuth*`, and/or `fauapiSubscriptionKey` + `adminFunctionKey` in your selected Postman environment.
> 2. Run **Step 7.1** (Public OAuth token) and/or **Step 7.2** (Admin OAuth token) once — Postman stores the tokens automatically in `publicAccessToken` and `adminAccessToken`.
> 3. Run **Steps 7.3–7.14** to verify every positive and negative auth control, or jump straight into **Folders 1–6** (the collection pre-request script injects the active credentials automatically).

## Running with Postman

### With Postman GUI

1. Open the **Postman** desktop app or Postman Web.
2. Click **Import** (top left).
3. Drag and drop the following files into the import dialog:
   - `EstateDataCollection.postman_collection.json`
   - `EstateDataCollection.Local.postman_environment.json`
   - `EstateDataCollection.Dev.postman_environment.json`
4. In the top-right environment selector, select **EstateDataCollection - Local** (or **Development**).

### With Newman CLI

You can execute the collection sequentially via **Newman** (Postman's CLI runner) in terminal or CI/CD pipelines:

```bash
# Install Newman if not already installed
npm install -g newman

# Execute standard workflow (Folders 0-6) locally
newman run docs/postman/EstateDataCollection.postman_collection.json \
  -e docs/postman/EstateDataCollection.Local.postman_environment.json \
  --reporters cli

# Execute only the Authentication Mechanics folder (when auth modes are enabled)
newman run docs/postman/EstateDataCollection.postman_collection.json \
  -e docs/postman/EstateDataCollection.Dev.postman_environment.json \
  --folder "7. Authentication Mechanics & Verification" \
  --reporters cli
```
