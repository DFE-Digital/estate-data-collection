# Estate Data Collection (EDC) Service

Data ingestion, dynamic contract governance, pluggable validation workflow engine, and regression testing platform for the **Department for Education (DfE) Education Estates Directorate (EED)**.

## Key Capabilities

- **Dynamic Contract Validation & Dialect Plugins:** Evaluates survey and estate payloads against versioned **JSON Schema (Draft 2020-12 / Draft-07)** and **ODCS v3.2.0 YAML** contracts via a pluggable **Validation Workflow Pipeline** with isolated contract dialect plugin assemblies ([ADR 0035](docs/decisions/0035-contract-dialect-plugin-pattern.md)).
- **Quality Rule Engines:** Runs **JsonLogic**, **CEL**, and **`O(N)` `unique`** rules with 4-tier severity (`Critical`, `Error`, `Warning`, `Info`), runbook ordering (`Stage`/`Order`/`DependsOn`/`StopOnFailure`), nested traversal (`$parent`/`$ancestors`/`$root`/`$index`), automatic floating-point tolerance, and cross-submission / reference-data / CDE enrichment.
- **Dual-Storage File Management & Defender Triage:** Issues Entra User Delegation SAS tokens for direct-to-Landing uploads, runs Event Grid-triggered Microsoft Defender malware verdicts and composable file inspection pipelines (`PdfHeader`, `OoxmlMacro`, `MagicByte`, `CsvUtf8`), and promotes verified attachments into immutable `processed/` bundles ([ADR 0023](docs/decisions/0023-dual-storage-file-management-and-defender-triage.md), [ADR 0033](docs/decisions/0033-consolidated-file-configuration-composable-file-pipelines-and-oss-inspection.md)).
- **Multi-Tenant Security & Governance:** Enforces pluggable `IActorPolicy` / `ISecurityGuard` tenant isolation, `OrganisationEnvelope` allowlists, three-tier workflow governance (`SecurityInvariant`, `PlatformGoverned`, `GroupGoverned`), durable workflow bookmarks, and immutable submission audit trails ([ADR 0025](docs/decisions/0025-authentication-hardening-easyauth-and-actor-context.md), [ADR 0031](docs/decisions/0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), [ADR 0032](docs/decisions/0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md), [ADR 0034](docs/decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)).
- **Establishment Identifier Partitioning & CDE Bundles:** Extracts schema-verified establishment identifiers (`URN`, `LAEstab`, `UKPRN`, custom pointer, or `None`) and promotes finalised submissions into self-contained `processed/` bundle folders (`payload.json`, `session.json`, `manifest.json`, `files/*`, `audit/*.json`).
- **GOV.UK / DfE SSR Admin Portal:** Provides Always-200 contract verification, static consistency analysis, `Invalid`/`Unvalidated`/`Deleted` lifecycle governance, scheduling, submission & bookmark inspection, security alerts, and automated regression test execution at `/manage`.

---

## Documentation

| Guide | Contents |
| :--- | :--- |
| [System Architecture](ARCHITECTURE.md) | Clean Architecture layers, storage containers, validation pipeline, schema lifecycle state machine, and Admin Portal architecture |
| [Local Development](docs/LOCAL-DEVELOPMENT.md) | Prerequisites, Azurite & Docker Compose, `local.settings.json`, local Easy Auth proxy, running tests, `.http` files & Postman |
| [Configuration Reference](docs/CONFIGURATION.md) | Azure App Configuration bootstrap variables, fail-closed auth validation, all host/shared options tables, and initial JSON import template |
| [Observability & Middleware](docs/OBSERVABILITY.md) | Logging & OpenTelemetry pipeline, `IInstrumentation` source-generated logging, and Public/Admin security middleware |
| [Validation Workflow Guide](docs/VALIDATION-WORKFLOW.md) | Deep-dive into every workflow step, rule engine (`jsonlogic`, `cel`, `unique`), enricher, and static consistency analyser |
| [Deployment Guide](docs/DEPLOYMENT.md) | Azure Functions Flex Consumption packaging, multi-environment GitHub Actions CI/CD, and manual deployment |
| [Postman Kit](docs/POSTMAN.md) | Postman collection and local/dev environment walkthroughs |
| [Architecture Decision Records](docs/DECISIONS.md) | Index of all ADRs (`0001`–`0035`), including [ADR 0034: Actor Policies & CDE Access](docs/decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md) and [ADR 0035: Contract Dialect Plugin Pattern](docs/decisions/0035-contract-dialect-plugin-pattern.md) |

---

## Solution Topology

The solution uses Clean Architecture across two isolated **.NET 10 Azure Functions** hosts and a Razor Class Library for the SSR Admin UI:

| Project | Role | Local Port |
| :--- | :--- | :--- |
| `src/EstateDataCollection.Domain` | Core entities, lifecycle state machine, validation policy, identifier config, and domain invariants | — |
| `src/EstateDataCollection.Application` | `IUseCase<TResult, TRequest>` handlers, `IValidationWorkflowRunner` / `IWorkflowStep` pipeline, and `ContractConsistencyAnalyser` | — |
| `src/EstateDataCollection.Infrastructure` | `JsonSchema.Net`, `OdcsContractParser`, `QualityRuleCoordinator` (`jsonlogic`/`cel`/`unique`), file triage validators/inspectors, and Azure Blob Storage repositories | — |
| `src/EstateDataCollection.Dialects.EdcSurveyV1` | Isolated DfE EDC Survey Envelope v1.1.0 contract dialect plugin (`IContractDialect`, 21 EDC rule functions, companion reference-data & consistency checks; ADR 0035) | — |
| `src/EstateDataCollection.Common` & `Common.Web` | `Result<T>`, `RuleSeverity`, `Node<TEnum>`, centralised messages, CalVer versioning, `FunctionEndpointBase`, and shared JWT/worker middleware | — |
| `src/EstateDataCollection.Admin.UI` | Server-Side Rendered GOV.UK / DfE Razor pages, Zero-Logic Presentation ViewModels, and embedded static assets | — |
| `src/EstateDataCollection.AzureFunctions.Public` | Public M2M ingestion (`/api/submissions*`), active schema discovery (`/api/contracts*`), `/api/about`, and OpenAPI/Scalar docs | `http://localhost:7071` |
| `src/EstateDataCollection.AzureFunctions.Admin` | Admin API (`/api/contracts*`), SSR Admin Portal (`/manage/*`, `/assets/*`), and Event Grid draft ingestion | `http://localhost:7072` |

---

## Submission Lifecycle Flow

```mermaid
sequenceDiagram
    autonumber
    participant Client as Surveyor / M2M Client
    participant Func as Public Functions (port 7071)
    participant UC as Use Cases & WorkflowRunner
    participant Payloads as payloads Container
    participant Processed as processed Container

    Note over Client,Processed: Step 1 - Initialise Session (Pin Schema Version, Policy & Identifier Config)
    Client->>Func: POST /api/submissions/{schemaName}?version=x
    Func->>UC: CreateSubmissionSession(schemaName, version)
    UC->>Payloads: Create session.json (pins version, policy, identifier config, status Draft)
    Payloads-->>UC: SubmissionId (UUIDv7)
    UC-->>Func: Created (submissionId, pinnedVersion)
    Func-->>Client: 201 Created (submissionId, pinnedVersion)

    Note over Client,Processed: Step 2 - Upload Partial / Draft Payloads (5-Step Validation Workflow)
    loop Multiple Partial Saves
        Client->>Func: PUT /api/submissions/{submissionId} (Raw JSON)
        Func->>UC: SaveDraftPayload(submissionId, rawJson)
        UC->>Payloads: Load pinned contract & upsert identifier-index
        UC->>UC: Run WorkflowRunner (schema, identifier, cross-sub, ref-data, rules)
        UC->>Payloads: Save timestamped draft chunk & merged draft.json
        UC-->>Func: Validation Result (isSuccessful, issues, pendingErrors)
        Func-->>Client: 200 OK (isSuccessful, issues by severity, pendingErrors)
    end

    Note over Client,Processed: Step 3 - Finalise & Promote Self-Contained CDE Bundle
    Client->>Func: POST /api/submissions/{submissionId}/finalise
    Func->>UC: FinaliseSubmission(submissionId)
    UC->>Payloads: Load merged draft & pinned contract
    UC->>UC: Evaluate WorkflowRunner against FailOnMinimumSeverity & DraftPolicy
    alt Blocking Issues Present
        UC-->>Func: 422 Unprocessable Entity
        Func-->>Client: 422 Unprocessable Entity (validation errors)
    else Valid & Complete
        UC->>Processed: Promote bundle (payload.json, session.json, audit/)
        UC->>Payloads: Delete draft.json, keep session.json & mark index Finalised
        UC-->>Func: Finalised (processedBlobUri, finalisedAtUtc)
        Func-->>Client: 200 OK (submissionId, Finalised, processedBlobUri)
    end
```

---

## Admin Portal (`/manage`)

Browse to **`http://localhost:7072/manage`** when running `EstateDataCollection.AzureFunctions.Admin` (see [Architecture §5](ARCHITECTURE.md#5-admin-portal-architecture-adr-0017--adr-0018) and [ADR 0018](docs/decisions/0018-zero-logic-razor-views-and-presentation-viewmodels.md) for full details):

- **Schema Catalogue (`/manage`):** Version lifecycle tags (`Invalid`, `Unvalidated`, `Validated`, `Scheduled`, `Active`, `Deprecated`, `Retired`, `Deleted`), last regression test status, and one-click **Run All Schema Tests**.
- **Contract Workbench (`/manage/workbench`):** Always-200 dry-run verification and ingestion for ODCS v3.2.0 YAML or JSON Schema + rules, identifier auto-discovery, consistency findings, and fixture testing.
- **Schema Detail & Scheduling (`/manage/contracts/{name}/{version}/details` & `.../schedule`):** Field trees, rules, `.error.json` diagnostics, sign-off (`Unvalidated` → `Validated`), tombstoning/deletion, and Effective From/To windows.
- **Regression Test Editor (`.../tests`):** Edit and run stored `.valid.json` / `.invalid.json` suites with strict `"expectedErrors"` assertions and non-blocking soft warnings without mutating the immutable schema.
- **Submission Inspector (`/manage/submissions`):** Inspect sessions, severity-grouped issues, per-step workflow engine traces, processed bundle prefixes, and caller `actor` metadata.

---

## Quick Start

See [docs/LOCAL-DEVELOPMENT.md](docs/LOCAL-DEVELOPMENT.md) for prerequisites, storage container setup, Easy Auth emulation, and `.http`/Postman testing.

```bash
# 1. Start Azurite (and optional local Easy Auth proxy on :8080)
docker compose up -d

# 2. Copy local host settings
cp src/EstateDataCollection.AzureFunctions.Public/local.settings.example.json src/EstateDataCollection.AzureFunctions.Public/local.settings.json
cp src/EstateDataCollection.AzureFunctions.Admin/local.settings.example.json src/EstateDataCollection.AzureFunctions.Admin/local.settings.json

# 3. Run Public API (:7071) and Admin API + Portal (:7072) in separate terminals
func start --script-root src/EstateDataCollection.AzureFunctions.Public --port 7071
func start --script-root src/EstateDataCollection.AzureFunctions.Admin --port 7072

# 4. Run automated unit & isolated Azurite integration tests
dotnet test EstateDataCollection.slnx
```

---

## Azure Deployment (Flex Consumption)

See [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md), [docs/CONFIGURATION.md](docs/CONFIGURATION.md), and [ADR 0006](docs/decisions/0006-flex-consumption-self-contained-deployment.md):

- **Self-contained `linux-x64` packages:** Published via [`.github/actions/setup-and-test/action.yml`](.github/actions/setup-and-test/action.yml) as `edc-functions-public-linux-x64.zip` and `edc-functions-admin-linux-x64.zip`.
- **`FUNCTIONS_WORKER_RUNTIME`:** Do **not** set in Flex Consumption App Settings (managed at the platform `functionAppConfig` runtime level).
- **Storage auth:** Supports Managed Identity (`AzureWebJobsStorage__accountName`, `EDC_STORAGE_BLOB_ENDPOINT` / `EDC_STORAGE_ACCOUNT_NAME`) or connection strings (`ConnectionStrings__BlobStorage`).
