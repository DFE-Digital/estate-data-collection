# Postman Development & Test Kit

This directory contains the official Postman collection and environment configurations for testing, debugging, and automating requests against the **Estate Data Collection (EDC)** platform across both the **Public/External Function App** (`baseUrl`) and the **Internal Admin Function App** (`adminBaseUrl`).

## Files in This Kit

| File | Description |
| :--- | :--- |
| **[`EstateDataCollection.postman_collection.json`](./postman/EstateDataCollection.postman_collection.json)** | Main Postman collection (Format v2.1.0) with automated test scripts, multi-engine verification (`jsonlogic`, `cel`, `unique`), ODCS v3.2.0 contracts, CCD Elemental v3 workflow, schema lifecycle (`Invalid`/`Unvalidated`/`Deleted`), authentication verification, and state chaining. |
| **[`EstateDataCollection.Local.postman_environment.json`](./postman/EstateDataCollection.Local.postman_environment.json)** | Environment for local development (`http://localhost:7071/api` for Public API, `http://localhost:7072/api` for Admin API). |
| **[`EstateDataCollection.Dev.postman_environment.json`](./postman/EstateDataCollection.Dev.postman_environment.json)** | Environment for Azure Development Function Apps. |

## Collection Structure & Features

The collection is organized into ten logical folders reflecting the EDC Public, Admin, Validation Workflow, Security, and Local Schema Authoring domains:

### `0. Diagnostics & Health (Public API)`
- **`0.1 Get About & Service Version`** (`GET {{baseUrl}}/about`):
  - Anonymous health check.
  - Verifies service name, CalVer version (`version` / `informativeVersion`), Git commit `sha`, runtime `environment`, and optional verified caller `actor`.

### `1. Admin Verification & Dry-Run (Admin API)`
- **`1.1 Verify Schema Candidate (Draft 2020-12 & Fixtures)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Tests schema syntax against JSON Schema Draft 2020-12 / Draft-07 and executes validation assertions against sample valid and invalid fixtures without writing to Azure Blob Storage.
- **`1.2 Verify Standalone Quality Rules (Direct Array - JsonLogic & CEL)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Validates standalone `jsonlogic` and `cel` quality rule definitions posted as a raw JSON array.
- **`1.3 Verify Multi-Engine Quality Rules with Fixtures (JsonLogic + CEL)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Evaluates both `jsonlogic` and `cel` quality rules against valid and invalid golden fixtures in a dry-run.
- **`1.4 Verify Paired Draft-07 Schema & Quality Rules (Route A)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Tests Route A (`schemaJson` + `rulesJson`) exported from ODCS contracts alongside sample fixtures.
- **`1.5 Verify ODCS v3.2.0 Contract via Raw YAML (Route B)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Posts a raw ODCS v3.2.0 YAML `DataContract` (`Content-Type: application/yaml`), compiling it to Draft-07 JSON Schema and extracting embedded quality rules.
- **`1.6 Verify ODCS v3.2.0 Contract via JSON Envelope & Fixtures (Route B)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Verifies an `odcsYaml` contract wrapped in JSON alongside `sampleValidFixtures` and `sampleInvalidFixtures`.
- **`1.7 Get Registered Validation Engines`** (`GET {{adminBaseUrl}}/contracts/engines`):
  - Lists all active validation workflow engines registered on the host (`json-schema`, `jsonlogic`, `cel`, `unique`, `identifier-extractor`, `payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`, `contract-consistency-analyser`).
- **`1.8 Verify Schema with Multi-Severity Analyser Findings (Always 200 OK)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Demonstrates Always-200 diagnostic verification returning grouped `issues` (`critical`, `error`, `warning`, `info`), `analyserFindings`, and per-engine traces even when contract errors/warnings exist.
- **`1.9 Verify CCD Elemental v3 ODCS v3.2.0 Contract & Ambient Fixtures`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Dry-run verifies the CCD Elemental v3 ODCS contract with explicit `workflow.steps` opt-in (`cross-submission-enrichment`, `reference-data-enrichment`) and offline `ambientFixtures` without touching blob storage.
- **`1.10 Get Workflow & Engine Catalog`** (`GET {{adminBaseUrl}}/workflows`):
  - Introspects all registered workflow pipelines (`submission-draft`, `submission-status`, `submission-finalise`, `schema-verify`, `file-upload-preflight`, `file-clean-triage`, `file-malicious-triage`, `file-scan-failed-triage`), ordered step bindings (`<pipeline>.<step>` runtime addresses), layered step activation defaults, live engine/validator/inspector plugins, and per-schema workflow overrides (mirrors the Admin Portal `/manage/workflows` view).
- **`1.11 Get Workflow Catalog Filtered by Pipeline Name`** (`GET {{adminBaseUrl}}/workflows?pipelineName=submission-finalise`):
  - Filters the workflow catalog to a single built-in pipeline (`submission-finalise`) and verifies every bound step carries its canonical `<pipeline>.<step>` `runtimeAddress`.
- **`1.12 Verify Schema with CDE View Enrichment & Offline Ambient Fixtures (ADR 0030)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Dry-run verifies a contract opting in to `cde-view-enrichment` via `validationPolicy.steps["cde-view-enrichment"]` with a `CdeViewQuerySpec` (`views`) and offline `ambientFixtures.cde` datasets — deterministic even when `CdeView:Provider` is `Null`.
- **`1.13 Verify Schema with Ambient Files Rules & Offline Fixtures (Phase 2)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - Dry-run verifies a contract with `filePolicy`, `submission-files-enrichment`, `file-metadata-inspection`, CEL assertions over `ambient.files.*` (including `extractedMetadata.pageCount`), and offline `ambientFixtures.files`.

### `2. Admin Schema Ingestion, Scheduling & Catalogue (Admin API)`
- **`2.1 Submit Schema v1 with Companion Rules (Unscheduled 'Validated')`** (`POST {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1`):
  - Commits Schema v1 and companion `rulesJson` to the `schemas` container in `Validated` (unscheduled) state.
- **`2.2 Submit Schema v2 (Evolution - Unscheduled 'Validated')`** (`POST {{adminBaseUrl}}/contracts/{{schemaName}}/versions/2`):
  - Demonstrates schema evolution (`school_capacity` removed) stored initially as `Validated` (unscheduled).
- **`2.3 Submit ODCS v3.2.0 Contract via Raw YAML (edc-survey-sites v1)`** (`POST {{adminBaseUrl}}/contracts/{{odcsSiteSchemaName}}/versions/1`):
  - Directly ingests an ODCS v3.2.0 YAML contract (`Content-Type: application/yaml`), persisting `.schema.json`, `.rules.json`, `.odcs.yaml`, and `.meta.json`.
- **`2.4 Get Admin Schema Catalogue (Includes Unscheduled & Retired)`** (`GET {{adminBaseUrl}}/contracts?includeUnscheduled=true&includeFields=true`):
  - Lists all schemas in the registry, including `Invalid`, `Unvalidated`, `Validated`, `Scheduled`, `Active`, `Deprecated`, `Retired`, and `Deleted` tombstones.
- **`2.5 Get Admin Schema Version Detail (Includes Raw JSON Schema & Rules)`** (`GET {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1?includeUnscheduled=true&includeRawJsonSchema=true`):
  - Returns full version metadata, extracted field descriptors and constraints, quality rule summaries, `validationPolicy`, `.error.json` report (when present), and raw JSON Schema.
- **`2.6 Schedule / Activate Schema v1 (edc_payload)`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1/schedule`):
  - Assigns `effectiveFromUtc` and `effectiveToUtc` (`lifecycleAction: "Schedule"`) so Schema v1 transitions to `Active`.
- **`2.7 Schedule / Activate ODCS Schema v1 (edc-survey-sites)`** (`PATCH {{adminBaseUrl}}/contracts/{{odcsSiteSchemaName}}/versions/1/schedule`):
  - Activates the `edc-survey-sites` v1 contract.
- **`2.8 Schedule Schema v2 for Future Window`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/2/schedule`):
  - Schedules Schema v2 for a future effective window.
- **`2.9 Deprecate Schema v2 (Lifecycle Action)`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/2/schedule`):
  - Transitions Schema v2 to `Deprecated` via `lifecycleAction: "Deprecate"` (also supports `"Retire"`).
- **`2.10 Submit Invalid Schema v1 (.error.json Recorded)`** (`POST {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/1`):
  - Submits a broken contract and verifies it is persisted in `Invalid` state with a diagnostic `.error.json` report.
- **`2.11 Inspect Invalid Schema v1 Detail & .error.json Report`** (`GET {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/1?includeUnscheduled=true`):
  - Confirms `hasErrorReport: true` and inspects the persisted severity-grouped error report.
- **`2.12 Delete Schema v1 (Preserve .meta.json & .error.json Tombstones)`** (`DELETE {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/1`):
  - Transitions v1 to `Deleted`, deleting contract/fixture blobs while retaining `.meta.json` and `.error.json` as audit tombstones.
- **`2.13 Attempt Reuse of Deleted Schema v1 Key (409 Conflict Guard)`** (`POST {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/1`):
  - Verifies that re-uploading to a consumed/deleted version key returns `409 Conflict` (forcing fixes to advance to `v2`).
- **`2.14 Submit Fixed Schema v2 with Non-Blocking Warning (Unvalidated)`** (`POST {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/2`):
  - Submits v2 with warning-only findings and confirms it lands in `Unvalidated` state awaiting sign-off.
- **`2.15 Sign Off Unvalidated Schema v2 (Promote to Validated)`** (`PATCH {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/2/signoff`):
  - Records explicit business sign-off (`signedOffBy`, `signedOffAtUtc`) and transitions v2 from `Unvalidated` to `Validated`.
- **`2.16 Activate Lifecycle Schema v2 (Explicit Effective Date)`** (`PATCH {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/2/schedule`):
  - Activates the signed-off v2 with an explicit `effectiveFromUtc` so the subsequent v3 activation demonstrates the active-version conflict guardrail.
- **`2.17 Submit Lifecycle Schema v3 (Validated — Ready for Conflict Prompt)`** (`POST {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/3`):
  - Submits a clean `Validated` v3 (`semanticVersion: "1.1.0"`) while v2 is `Active`.
- **`2.18 Activate Schema v3 Over Active v2 (Expect 409 Confirmation Prompt)`** (`PATCH {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/3/schedule`):
  - Calls `{"lifecycleAction": "Activate"}` without `effectiveFromUtc`, `conflictResolution`, or `confirmMissingEffectiveDate` while v2 is `Active`, demonstrating the `409 Conflict` (`Schema.ActivationRequiresConfirmation`) response containing structured warnings, active version details, and `allowedResolutions` (`RetirePreviousImmediately`, `DeprecatePrevious`, `RunInParallel`, `ScheduleInstead`).
- **`2.19 Confirm Activation of Schema v3 (Conflict Resolution + Missing Date Flag)`** (`PATCH {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/3/schedule`):
  - Completes the two-step activation flow with `"conflictResolution": "RetirePreviousImmediately"` and `"confirmMissingEffectiveDate": true`, activating v3 immediately and retiring v2.
- **`2.20 Reject SameOrLower SemVer Bump (409 Schema.VersionRejectedByPolicy)`** (`POST {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/4`):
  - Attempts to submit v4 at `semanticVersion: "1.0.0"` after v3 was registered at `"1.1.0"`, verifying the default `submission` group's `SameOrLower = Reject` guardrail (`409 Conflict`, `Schema.VersionRejectedByPolicy`, ADR 0029).
- **`2.21 Reject Conflicting Contract Group Ownership (409 Schema.GroupConflict)`** (`POST {{adminBaseUrl}}/contracts/{{lifecycleSchemaName}}/versions/4`):
  - Attempts to submit v4 under `"group": "other-group"` for a schema already owned by `"submission"`, verifying ADR 0029 group-ownership enforcement (`409 Conflict`, `Schema.GroupConflict`).
- **`2.22 Update Schema Details (File Policy, Validation Policy & Identifier Config)`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1/schedule`):
  - Updates `filePolicy`, `validationPolicy` (including `file-metadata-inspection` and `submission-files-enrichment`), and `identifierConfig` on an existing schema version without changing its lifecycle state.
- **`2.23 Update Schema File Policy Only (Enable / Configure Attachments)`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1/schedule`):
  - Focused `filePolicy`-only update to enable/disable attachments, narrow `allowedExtensions`, configure per-file/submission limits, rejected-file finalisation posture, or named `categories`.
- **`2.24 Update Schema File Policy — Strict BlockUntilDismissed & Required Category`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1/schedule`):
  - Configures `BlockUntilDismissed` for both `Unsafe` and `Invalid` files, enables `file-metadata-inspection`, and marks `supporting-evidence` as `required: true` (`minFiles: 1`).
- **`2.25 Reject Invalid File Policy Update — Platform Ceilings & Governance Violations (422)`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1/schedule`):
  - Negative governance check verifying `422` rejection when requesting always-denied extensions (`.exe`, `.xlsm`), limits above platform ceilings, forbidden GPS extraction, or disabling `PlatformGoverned` steps.
- **`2.26 Disable File Policy on Schema (filePolicy.enabled = false)`** (`PATCH {{adminBaseUrl}}/contracts/{{schemaName}}/versions/1/schedule`):
  - Disables binary file attachments on `{{schemaName}}` v1 without changing lifecycle state.

### `3. Public Contract Discovery & Catalogue (Public API)`
- **`3.1 List Publicly Visible Schemas`** (`GET {{baseUrl}}/contracts?includeFields=true`):
  - Returns only publicly visible schemas (`Active`, `Scheduled`, `Deprecated`; hides `Invalid`, `Unvalidated`, `Deleted`) with their `activeVersion`, version summaries, and extracted `activeVersionFields`.
- **`3.2 Get Public Schema Catalogue Entry by Name`** (`GET {{baseUrl}}/contracts/{{schemaName}}?includeFields=true`):
  - Retrieves a single schema's public catalogue entry and active version field tree.
- **`3.3 Get Public Schema Version Detail (Fields, Constraints & Quality Rules)`** (`GET {{baseUrl}}/contracts/{{schemaName}}/versions/1?includeRawJsonSchema=true`):
  - Retrieves extracted field descriptors, validation constraints, quality rule summaries, and optional `rawJsonSchema` for a publicly visible schema version.
- **`3.4 Get Public ODCS Schema Version Detail (edc-survey-sites v1)`** (`GET {{baseUrl}}/contracts/{{odcsSiteSchemaName}}/versions/1?includeRawJsonSchema=true`):
  - Retrieves the compiled ODCS schema fields and extracted `CDC-DQ1-JSONLogic` quality rule summary.

### `4. Submission Lifecycle - CDC Survey (Public API)`
- **`4.1 Create Submission Session (Auto Schedule - cdc_survey)`** (`POST {{baseUrl}}/submissions/{{cdcSchemaName}}`):
  - Automatically resolves the active `cdc_survey` schema schedule and captures `submissionId` (and `cdcSubmissionId`) into Postman variables.
- **`4.2 Create Submission Session (Explicitly Pin Version 1 - cdc_survey)`** (`POST {{baseUrl}}/submissions/{{cdcSchemaName}}?version=1`):
  - Explicitly pins the `cdc_survey` session to Schema v1 and updates `submissionId` (and `cdcSubmissionId`).
- **`4.3 Get Submission Status (Initial Draft - Awaiting Payload)`** (`GET {{baseUrl}}/submissions/{{submissionId}}`):
  - Checks the newly created session status (`Draft`, `hasDraftPayload: false`, `isReadyToFinalise: false`).
- **`4.4 Upload Draft 1 (Incomplete CDC Survey - Fails Step 1 JSON Schema)`** (`PUT {{baseUrl}}/submissions/{{submissionId}}`):
  - Persists partial `cdc_survey` draft to `payloads` container and returns HTTP 200 with `isSuccessful: false`, `issues`, and `pendingErrors`.
- **`4.5 Upload Draft 2 (Passes Step 1, Fails Step 2 RULE-CONDITION-GRADE-D)`** (`PUT {{baseUrl}}/submissions/{{submissionId}}`):
  - Tests business rule diagnostics (`condition_grade: "D"` with empty `repairs`) on partial/draft saves.
- **`4.6 Check Submission Readiness (Not Ready)`** (`GET {{baseUrl}}/submissions/{{submissionId}}/check`):
  - Merges timestamped draft chunks and confirms `isReadyToFinalise: false` with actionable `nextSteps`.
- **`4.7 Attempt Finalise While Invalid (422 Unprocessable Entity)`** (`POST {{baseUrl}}/submissions/{{submissionId}}/finalise`):
  - Verifies that invalid drafts are rejected with HTTP 422 on finalisation.
- **`4.8 Upload Draft 3 (Complete & Valid CDC Survey)`** (`PUT {{baseUrl}}/submissions/{{submissionId}}`):
  - Complete `cdc_survey` payload meeting all Schema v1 and quality rule requirements (`isSuccessful: true`, `pendingErrors: []`).
- **`4.9 Check Submission Readiness (Ready to Finalise)`** (`GET {{baseUrl}}/submissions/{{submissionId}}/check`):
  - Confirms `isReadyToFinalise: true` and zero blocking issues prior to finalisation.
- **`4.10 Finalise Submission (Success - Promote to Processed)`** (`POST {{baseUrl}}/submissions/{{submissionId}}/finalise`):
  - Verifies payload integrity, stamps SHA-256 hash, and promotes the submission into a self-contained `processed/{idType}={establishmentIdentifier}/schema={schemaName}/v={schemaVersion}/{submissionId}/` bundle folder (`payload.json`, `session.json`, `audit/*.json`).
- **`4.11 Get Submission Status (Finalised)`** (`GET {{baseUrl}}/submissions/{{submissionId}}`):
  - Confirms the submission status has transitioned to `Finalised`.

### `5. ODCS v3.2.0 Survey Sites Workflow (edc-survey-sites)`
- **`5.1 Create ODCS Survey Sites Submission Session`** (`POST {{baseUrl}}/submissions/{{odcsSiteSchemaName}}?version=1`)
- **`5.2 Upload Invalid ODCS Draft (Fails CDC-DQ1-JSONLogic: updated_at < created_at)`** (`PUT {{baseUrl}}/submissions/{{odcsSubmissionId}}`)
- **`5.3 Upload Valid ODCS Draft (Conforms to Draft-07 Schema & CDC-DQ1-JSONLogic)`** (`PUT {{baseUrl}}/submissions/{{odcsSubmissionId}}`)
- **`5.4 Finalise ODCS Survey Sites Submission`** (`POST {{baseUrl}}/submissions/{{odcsSubmissionId}}/finalise`)

### `6. CDC Survey Two-Step Validation Pipeline (10 Quality Rules)`
- **`6.1 Submit CDC Survey Schema v1 + 10 Quality Rules`** (`POST {{adminBaseUrl}}/contracts/{{cdcSchemaName}}/versions/1`) — opts in to `payload-entity-enrichment` via `validationPolicy.steps` so rules referencing `valid_site_ids`, `valid_block_ids`, and `valid_evidence_ids` pass verification and live CDC Survey submissions (`4.8`, `4.10`, `6.6`, `6.7`) under ADR 0028's default-off cutover.
- **`6.2 Schedule / Activate CDC Survey Schema v1`** (`PATCH {{adminBaseUrl}}/contracts/{{cdcSchemaName}}/versions/1/schedule`)
- **`6.3 Create CDC Survey Submission Session`** (`POST {{baseUrl}}/submissions/{{cdcSchemaName}}`)
- **`6.4 Upload CDC Draft 1 (Fails Step 1 JSON Schema)`** (`PUT {{baseUrl}}/submissions/{{cdcSubmissionId}}`)
- **`6.5 Upload CDC Draft 2 (Passes Step 1, Fails Step 2 RULE-CONDITION-GRADE-D)`** (`PUT {{baseUrl}}/submissions/{{cdcSubmissionId}}`)
- **`6.6 Upload Complete & Valid CDC Survey Payload`** (`PUT {{baseUrl}}/submissions/{{cdcSubmissionId}}`)
- **`6.7 Finalise CDC Survey Submission`** (`POST {{baseUrl}}/submissions/{{cdcSubmissionId}}/finalise`)

### `7. CCD Elemental Dataset v3 Workflow (ccd-elemental-v3)`
Exercises the full 7-step Validation Workflow Engine end-to-end with explicit default-off opt-in (`workflow.steps` / `validationPolicy.steps` enabling `cross-submission-enrichment` on `7.1` so `identifier-index` writes are active, and both `cross-submission-enrichment` and `reference-data-enrichment` on `7.6`), 4-tier `RuleSeverity`, stage-halting `Critical` rules, `$parent`/`$ancestors` context, automatic float tolerance, `O(N)` `unique` engine, and processed bundle folder layout:
- **`7.1 Submit Baseline Sites Schema v1 (Cross-Submission Prerequisite)`** (`POST {{adminBaseUrl}}/contracts/{{ccdBaselineSchemaName}}/versions/1`) — opts in to `cross-submission-enrichment` and `reference-data-enrichment` via `validationPolicy.steps` so baseline submissions index sites/blocks in `identifier-index`.
- **`7.2 Schedule / Activate Baseline Sites Schema v1`** (`PATCH {{adminBaseUrl}}/contracts/{{ccdBaselineSchemaName}}/versions/1/schedule`)
- **`7.3 Create Baseline Sites Submission Session`** (`POST {{baseUrl}}/submissions/{{ccdBaselineSchemaName}}`)
- **`7.4 Upload & Finalise Baseline Sites Payload (SITE-MAIN / BLK-A, BLK-B)`** (`PUT {{baseUrl}}/submissions/{{ccdBaselineSubmissionId}}`)
- **`7.5 Finalise Baseline Sites Submission`** (`POST {{baseUrl}}/submissions/{{ccdBaselineSubmissionId}}/finalise`)
- **`7.6 Submit CCD Elemental v3 ODCS Contract (v1)`** (`POST {{adminBaseUrl}}/contracts/{{ccdV3SchemaName}}/versions/1`) — declares `workflow.steps` opt-in for `cross-submission-enrichment` and `reference-data-enrichment` in both ODCS `customProperties` and `validationPolicy.steps`.
- **`7.7 Schedule / Activate CCD Elemental v3 Contract`** (`PATCH {{adminBaseUrl}}/contracts/{{ccdV3SchemaName}}/versions/1/schedule`)
- **`7.8 Create CCD Elemental v3 Submission Session`** (`POST {{baseUrl}}/submissions/{{ccdV3SchemaName}}`)
- **`7.9 Upload Invalid CCD Elemental v3 Draft (Stage-Halting Critical Violation)`** (`PUT {{baseUrl}}/submissions/{{ccdV3SubmissionId}}`)
- **`7.10 Upload Valid CCD Elemental v3 Draft`** (`PUT {{baseUrl}}/submissions/{{ccdV3SubmissionId}}`)
- **`7.11 Finalise CCD Elemental v3 Submission (Processed Bundle Layout)`** (`POST {{baseUrl}}/submissions/{{ccdV3SubmissionId}}/finalise`)

### `8. Authentication Mechanics & Verification`
Dedicated step-by-step requests for testing every authentication and hardening control across the Public and Admin hosts (each request sets explicit headers without automatic injection):

- **`8.1 Acquire Public API OAuth 2.0 Token (Entra client_credentials)`** (`POST https://login.microsoftonline.com/{{entraTenantId}}/oauth2/v2.0/token`):
  - Exchanges `publicOAuthClientId` / `publicOAuthClientSecret` / `publicOAuthScope` for a Bearer JWT and stores it in `publicAccessToken` (automatically picked up by Folders 3–7 and Steps 8.5–8.6).
- **`8.2 Acquire Admin Automation OAuth 2.0 Token (Entra client_credentials)`** (`POST https://login.microsoftonline.com/{{entraTenantId}}/oauth2/v2.0/token`):
  - Exchanges `adminOAuthClientId` / `adminOAuthClientSecret` / `adminOAuthScope` for an Entra Bearer JWT holding `Edc.Admin.Automation` (or mapped Entra Group GUID) and stores it in `adminAccessToken` (automatically picked up by Folders 1–2, 6–7, and Step 8.10).
- **`8.3 Public API — Unauthenticated Request Rejected (401)`** (`GET {{baseUrl}}/contracts`):
  - Verifies HTTP `401` (`application/problem+json`) when no Bearer JWT or subscription key is supplied.
- **`8.4 Public API — Subscription Key Authentication (FaUAPI)`** (`GET {{baseUrl}}/contracts`):
  - Authenticates with `Ocp-Apim-Subscription-Key` (and optional `X-FaUAPI-Subscription-Id` / `X-FaUAPI-Subscription-Name` when simulating APIM locally).
- **`8.5 Public API — OAuth 2.0 Bearer JWT Authentication`** (`GET {{baseUrl}}/contracts`):
  - Authenticates with `Authorization: Bearer {{publicAccessToken}}` (`authMechanic = OAuth2`).
- **`8.6 Public API — Dual Mode (OAuth 2.0 + Subscription Key, OAuth Prioritised)`** (`GET {{baseUrl}}/contracts`):
  - Sends both credentials together; verifies OAuth-first priority (`FaUApiOAuth2+SubscriptionKey`, `authMechanic = OAuth2`).
- **`8.7 Public API — Invalid Bearer Token + Valid Subscription Key Rejected (401, No Fallback)`** (`GET {{baseUrl}}/contracts`):
  - Verifies a forged/expired Bearer token fails closed (`401`, `WWW-Authenticate: Bearer error="invalid_token"`) and never falls back to subscription keys.
- **`8.8 Public API — Spoofed X-FaUAPI-Client-Id Alone Rejected (401)`** (`GET {{baseUrl}}/contracts`):
  - Verifies `X-FaUAPI-Client-Id` is never trusted as a credential.
- **`8.9 Admin API — Missing Bearer Token Rejected (401)`** (`GET {{adminBaseUrl}}/contracts`):
  - Verifies `/api/*` requires a Bearer JWT even when `x-functions-key` is supplied, and returns `Cache-Control: no-store`.
- **`8.10 Admin API — Valid Automation Bearer JWT (200)`** (`GET {{adminBaseUrl}}/contracts`):
  - Verifies `x-functions-key` + valid Entra Bearer JWT (`Edc.Admin.Automation` / mapped Group) returns `200 OK` with security headers.
- **`8.11 Admin UI — Unauthenticated GET Redirects to Entra Login (302)`** (`GET {{adminManageBaseUrl}}/manage`, `followRedirects: false`):
  - Verifies `302` redirect to `/.auth/login/aad` + `Content-Security-Policy` and `X-Frame-Options: DENY`.
- **`8.12 Admin UI — Authenticated GET with Synthetic Easy Auth Header (Local Dev Only)`** (`GET {{adminManageBaseUrl}}/manage`):
  - Auto-generates a Base64 `X-MS-CLIENT-PRINCIPAL` header in its pre-request script (requires `Security:AdminAuth:AllowSyntheticEasyAuthHeaders=true` in local `Development`).
- **`8.13 Admin UI — Cross-Origin POST Blocked by CSRF Guard (403)`** (`POST {{adminManageBaseUrl}}/manage/workbench/verify`):
  - Sends `Origin: https://evil.example` + `Sec-Fetch-Site: cross-site` and verifies `AdminSecurityHeadersMiddleware` blocks with `403`.
- **`8.14 Admin UI — Same-Origin POST Allowed by CSRF Guard`** (`POST {{adminManageBaseUrl}}/manage/workbench/verify`):
  - Sends matching `Origin: {{adminManageBaseUrl}}` + `Sec-Fetch-Site: same-origin` and verifies the CSRF guard passes.

### `9. Local Schema Upload & Activation (Admin API)`
Interactive helper folder for verifying, uploading, inspecting, signing off, and activating any local **ODCS v3.2.0 YAML** file or **JSON Schema** contract without editing collection URLs. Configure `localSchemaName`, `localSchemaVersion`, and optional `localSchema*` metadata variables in your Postman environment first (a folder pre-request script injects optional headers only when non-empty):

- **`9.1 Verify Local ODCS YAML File (Dry-Run)`** (`POST {{adminBaseUrl}}/contracts/verify`):
  - `Content-Type: application/yaml` with Postman **Body → binary → Select File** (or switch to `raw` to paste YAML). Dry-runs your local `.odcs.yaml` without persisting to Blob Storage.
- **`9.2 Submit Local ODCS YAML File (Upload as Validated)`** (`POST {{adminBaseUrl}}/contracts/{{localSchemaName}}/versions/{{localSchemaVersion}}`):
  - Uploads your selected local `.odcs.yaml` file (or pasted raw YAML) via `Content-Type: application/yaml`, compiling and persisting `.schema.json`, `.rules.json`, `.odcs.yaml`, and `.meta.json`.
- **`9.3 Submit Local JSON Schema Envelope (JSON Schema + Rules + Policy)`** (`POST {{adminBaseUrl}}/contracts/{{localSchemaName}}/versions/{{localSchemaVersion}}`):
  - Ready-to-edit JSON template (`schemaJson`, `rulesJson`, `identifierConfig`, `validationPolicy.steps`, `sampleValidFixtures`, `sampleInvalidFixtures`) for submitting a local JSON Schema contract.
- **`9.4 Inspect Local Schema Version Detail`** (`GET {{adminBaseUrl}}/contracts/{{localSchemaName}}/versions/{{localSchemaVersion}}?includeUnscheduled=true&includeRawJsonSchema=true`):
  - Inspects lifecycle state, `group`, `semanticVersion`, extracted fields, quality rules, `validationPolicy`, `identifierConfig`, and any `.error.json` diagnostics.
- **`9.5 Sign Off Local Schema (Unvalidated -> Validated)`** (`PATCH {{adminBaseUrl}}/contracts/{{localSchemaName}}/versions/{{localSchemaVersion}}/signoff`):
  - Optional step if your local schema landed in `Unvalidated` state due to non-blocking warnings.
- **`9.6 Activate / Schedule Local Schema Version`** (`PATCH {{adminBaseUrl}}/contracts/{{localSchemaName}}/versions/{{localSchemaVersion}}/schedule`):
  - Activates `{{localSchemaName}}` v`{{localSchemaVersion}}` immediately using `confirmMissingEffectiveDate: true` and `conflictResolution: "{{localSchemaConflictResolution}}"` (handles both initial v1 activation and replacing an existing active version). Add `effectiveFromUtc` and change `lifecycleAction` to `"Schedule"` for future-dated windows.
- **`9.7 Update Local Schema Details (File Policy, Validation Policy & Identifier Config)`** (`PATCH {{adminBaseUrl}}/contracts/{{localSchemaName}}/versions/{{localSchemaVersion}}/schedule`):
  - Updates `filePolicy`, `validationPolicy`, and/or `identifierConfig` on your local uploaded schema version without changing its lifecycle state.

### `10. Submission File Attachments & Phase 2 Triage (Public API)`
Self-contained end-to-end file attachment & local Event Grid triage test suite (requires Public host on `7071`, Admin host on `7072`, and Azurite; `Files:Provider` defaults to `AzureBlob`):
- **Setup (`10.0`–`10.0b`):** Enables `filePolicy` (`BlockUntilDismissed` + required `supporting-evidence` PDF category) and `file-metadata-inspection` on `{{schemaName}}` v1, creates a fresh draft submission (`submissionId`), and uploads a valid JSON draft payload.
- **Happy Path (`10.1`–`10.9`):** Initiates a valid 2-page PDF upload (`202` + SAS URL), directly `PUT`s the PDF bytes to Landing Storage (`201`, captures `landingBlobETag`), simulates `MarkFileScanningOnBlobCreated` (`AwaitingUpload` → `Scanning`), verifies `409 Submission.FilesStillProcessing` on premature finalisation (`10.4`), simulates Defender `No threats found` (`ProcessFileScanVerdictOnDefenderResult`), verifies `Ready` + SHA-256 + `PdfPig` `extractedMetadata.pageCount = 2` + redacted internals (`10.6`), verifies `304 Not Modified` conditional polling (`10.7`), lists attachments (`10.8`), and tests config-gated clean content download (`10.9`).
- **Spoofed Magic Bytes (`10.10`–`10.15`):** Declares `.pdf` but `PUT`s plain text bytes → Defender `No threats found` still rejects as `Invalid` (`FileRejectedInvalidType`) before touching Core Storage → verifies `422` finalisation block under `BlockUntilDismissed` → dismisses via `DELETE`.
- **Malicious Verdict (`10.16`–`10.20`):** Simulates Defender `Malicious` verdict with `malwareNamesFound` → transitions to `Unsafe` (`FileRejectedUnsafe`), records Organisation Security Flag, deletes Landing blob, verifies malware names & quarantine paths are strictly redacted from Public responses, then dismisses via `DELETE`.
- **TOCTOU Tampered ETag (`10.21`–`10.25`):** Uploads valid PDF then delivers Clean verdict with a mismatched `eTag` → `FileStreamIntegrityWorkflowStep` detects HTTP 412 mismatch and rejects as `Invalid` → dismisses via `DELETE`.
- **Scan Failed (`10.26`–`10.29`):** Simulates Defender `Error` verdict → fails closed to `ScanFailed` (`SecurityScanFailed`) → dismisses via `DELETE`.
- **Pre-Flight Guardrails (`10.30`–`10.32`):** Verifies `422` rejections for path traversal + denied extension (`../evil-script.exe`), category/MIME mismatch (`.pdf` in `site-photo`), and oversized file exceeding category ceiling.
- **Ordered Finalisation Promotion & Post-Finalise Lock (`10.33`–`10.35`):** Finalises with the `Ready` PDF (`200`), verifies `Promoted` status in `GET .../files`, and confirms `DELETE` after finalisation returns `403 Submission.AlreadyFinalised`.

## Environment Variables Reference

| Variable | Description | Local Default | Azure Cloud Example |
| :--- | :--- | :--- | :--- |
| `baseUrl` | Public API base URL (use FaUAPI gateway URL without `/api` in Azure) | `http://localhost:7071/api` | `https://pp-api.education.gov.uk/edc-public-submissions` |
| `publicHostUrl` | Public Function host root (without `/api`), used by Folder 10 local Event Grid webhook triggers (`/runtime/webhooks/EventGrid?functionName=...`) | `http://localhost:7071` | *(Local testing only)* |
| `adminBaseUrl` | Internal Admin API base URL | `http://localhost:7072/api` | `https://func-edc-admin-dev-uksouth.azurewebsites.net/api` |
| `adminManageBaseUrl` | Admin UI root URL (without `/api`) | `http://localhost:7072` | `https://func-edc-admin-dev-uksouth.azurewebsites.net` |
| `schemaName` | Generic schema partition key | `edc_payload` | `edc_payload` |
| `cdcSchemaName` | CDC full survey schema key | `cdc_survey` | `cdc_survey` |
| `odcsSiteSchemaName` | ODCS v3.2.0 survey sites schema key | `edc-survey-sites` | `edc-survey-sites` |
| `ccdV3SchemaName` | CCD Elemental Dataset v3 schema key (Folder 7) | `ccd-elemental-v3` | `ccd-elemental-v3` |
| `ccdBaselineSchemaName` | Cross-submission baseline sites schema key (Folder 7) | `edc-sites-baseline` | `edc-sites-baseline` |
| `lifecycleSchemaName` | Schema key used for `Invalid`/`Deleted`/`Unvalidated` lifecycle, 409 activation conflict & SemVer/group guardrails (Steps 2.10–2.21) | `edc-lifecycle-demo` | `edc-lifecycle-demo` |
| `localSchemaName` | Schema key used by Folder 9 (`9.2`–`9.6`) when uploading your own local schema | `my-local-schema` | `my-local-schema` |
| `localSchemaVersion` | Integer version used by Folder 9 (`9.2`–`9.6`) | `1` | `1` |
| `localSchemaFileName` | Optional `X-File-Name` hint injected on Folder 9 `POST` requests | `local-contract.odcs.yaml` | `local-contract.odcs.yaml` |
| `localSchemaGroup` | Optional `X-Contract-Group` override for Folder 9 (blank defaults to `submission`) | *(Empty)* | *(Empty)* |
| `localSchemaSemanticVersion` | Optional `X-Semantic-Version` override for Folder 9 (auto-extracted from ODCS/JSON Schema `version` when blank) | *(Empty)* | *(Empty)* |
| `localSchemaIdentifierType` | Optional `X-Identifier-Type` override for Folder 9 (e.g. `URN`, `LAEstab`, `None`; blank auto-detects) | *(Empty)* | *(Empty)* |
| `localSchemaIdentifierPointer` | Optional `X-Identifier-Pointer` override for Folder 9 (e.g. `/school/urn`; defaults type to `URN` if type is blank) | *(Empty)* | *(Empty)* |
| `localSchemaConflictResolution` | Conflict resolution used by `9.6` when activating over an existing active version (`RetirePreviousImmediately`, `DeprecatePrevious`, `RunInParallel`, `ScheduleInstead`) | `RetirePreviousImmediately` | `RetirePreviousImmediately` |
| `adminFunctionKey` | Admin Azure Function key (`x-functions-key` on Admin API requests) | *(Empty locally)* | `YW5vdGhlci1hZG1pbi1rZXk=` |
| `entraTenantId` | Microsoft Entra ID tenant GUID | *(Empty for `Disabled`)* | `9c7d9dd3-840c-4b3f-818e-552865082e16` |
| `publicOAuthClientId` | Public consumer OAuth 2.0 `client_id` | *(Empty)* | `<so-client-id>` |
| `publicOAuthClientSecret` | Public consumer OAuth 2.0 `client_secret` | *(Empty)* | `<so-client-secret>` |
| `publicOAuthScope` | Public API OAuth 2.0 scope | *(Empty)* | `api://<edc-public-app-id>/.default` |
| `publicAccessToken` | Auto-populated by **Step 8.1** (used across Folders 3–7) | *(Managed dynamically)* | *(Managed dynamically)* |
| `fauapiVersion` | FaUAPI / APIM `X-Version` routing header injected on all Public API requests when populated (required by FaUAPI; omitted locally) | *(Empty)* | `1` |
| `fauapiSubscriptionKey` | FaUAPI `Ocp-Apim-Subscription-Key` sent on Public API requests (Folders 3–7, plus `0.1 /about` when populated; omitted when empty) | *(Empty)* | `<fauapi-subscription-key>` |
| `fauapiSubscriptionId` | Simulated `X-FaUAPI-Subscription-Id` (local testing only) | `sub-local-surveyor-01` | *(Empty — APIM overrides this)* |
| `fauapiSubscriptionName` | Simulated `X-FaUAPI-Subscription-Name` (local testing only) | `Local Pilot Surveyor` | *(Empty — APIM overrides this)* |
| `adminOAuthClientId` | Admin Automation Service Principal `client_id` | *(Empty)* | `<admin-automation-client-id>` |
| `adminOAuthClientSecret` | Admin Automation Service Principal `client_secret` | *(Empty)* | `<admin-automation-client-secret>` |
| `adminOAuthScope` | Admin API OAuth 2.0 scope | *(Empty)* | `api://<edc-admin-app-id>/.default` |
| `adminAccessToken` | Auto-populated by **Step 8.2** (used across Folders 1–2, 6–7) | *(Managed dynamically)* | *(Managed dynamically)* |
| `adminSyntheticTenantId` | `tid` claim embedded in synthetic local Easy Auth header (Steps 8.12–8.14) | `local-tenant-1` | *(Unused in Azure)* |
| `adminSyntheticEasyAuthPrincipal` | Optional custom Base64 `X-MS-CLIENT-PRINCIPAL` override (local only) | *(Auto-generated if blank)* | *(Unused in Azure)* |
| `submissionId` | Auto-populated by 4.1 / 4.2 / 6.3 | *(Managed dynamically)* | *(Managed dynamically)* |
| `odcsSubmissionId` | Auto-populated by 5.1 | *(Managed dynamically)* | *(Managed dynamically)* |
| `cdcSubmissionId` | Auto-populated by 4.1 / 4.2 / 6.3 | *(Managed dynamically)* | *(Managed dynamically)* |
| `ccdBaselineSubmissionId` | Auto-populated by 7.3 | *(Managed dynamically)* | *(Managed dynamically)* |
| `ccdV3SubmissionId` | Auto-populated by 7.8 | *(Managed dynamically)* | *(Managed dynamically)* |
| `fileId` | Auto-populated by 10.1 (`POST /submissions/{id}/files`) | *(Managed dynamically)* | *(Managed dynamically)* |
| `fileUploadUrl` | Auto-populated by 10.1 (short-lived Landing Storage SAS `PUT` URL) | *(Managed dynamically)* | *(Managed dynamically)* |
| `fileETag` | Auto-populated by 10.1 / 10.6 for `If-None-Match` (`304`) polling | *(Managed dynamically)* | *(Managed dynamically)* |
| `landingBlobETag` | Auto-populated from Landing Storage `PUT {{fileUploadUrl}}` response `ETag` header for Defender triage simulation | *(Managed dynamically)* | *(Managed dynamically)* |

> [!TIP]
> **Quick start with Authentication enabled (Local or Azure Dev):**
> 1. Fill in `entraTenantId`, `publicOAuth*`, `adminOAuth*`, and/or `fauapiSubscriptionKey` + `adminFunctionKey` in your selected Postman environment.
> 2. Run **Step 8.1** (Public OAuth token) and/or **Step 8.2** (Admin OAuth token) once — Postman stores the tokens automatically in `publicAccessToken` and `adminAccessToken`.
> 3. Run **Steps 8.3–8.14** to verify every positive and negative auth control, or jump straight into **Folders 1–7** (the collection pre-request script injects the active credentials automatically).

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

> [!NOTE]
> **Folder 9 (`9. Local Schema Upload & Activation (Admin API)`)** is an interactive folder for uploading your own local `.odcs.yaml` / JSON Schema contracts. Attach a local file in `9.1` / `9.2` (or paste your schema JSON in `9.3`) before running Folder 9 in Postman GUI, and target specific folders with `--folder` when running via Newman.

```bash
# Install Newman if not already installed
npm install -g newman

# Execute verification & schema governance folders locally
newman run docs/postman/EstateDataCollection.postman_collection.json \
  -e docs/postman/EstateDataCollection.Local.postman_environment.json \
  --folder "1. Admin Verification & Dry-Run (Admin API)" \
  --folder "2. Admin Schema Ingestion, Scheduling & Catalogue (Admin API)" \
  --reporters cli

# Execute only the CCD Elemental Dataset v3 workflow folder
newman run docs/postman/EstateDataCollection.postman_collection.json \
  -e docs/postman/EstateDataCollection.Local.postman_environment.json \
  --folder "7. CCD Elemental Dataset v3 Workflow (ccd-elemental-v3)" \
  --reporters cli

# Execute only the Authentication Mechanics folder (when auth modes are enabled)
newman run docs/postman/EstateDataCollection.postman_collection.json \
  -e docs/postman/EstateDataCollection.Dev.postman_environment.json \
  --folder "8. Authentication Mechanics & Verification" \
  --reporters cli
```
