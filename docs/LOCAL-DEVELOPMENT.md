# Local Development Guide

This guide covers setting up, running, and testing the **Estate Data Collection (EDC)** platform locally using Docker, Azurite, and Azure Functions Core Tools.

---

## 1. Prerequisites

- **.NET 10 SDK**
- **Azure Functions Core Tools v4** (`brew install azure-functions-core-tools@4` on macOS)
- **Docker** (for Azurite local storage emulator and optional Easy Auth proxy)
- **Azure CLI** (optional, for creating local containers via `az` or cloud deployments)

---

## 2. Running Azurite (and Optional Easy Auth Proxy) with Docker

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

Create the local containers (`schemas`, `draft-schemas`, `payloads`, `processed`, `reference-data`, `cde-views`):

```bash
AZURITE_CONN="DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;"

az storage container create --name schemas --connection-string "$AZURITE_CONN"
az storage container create --name draft-schemas --connection-string "$AZURITE_CONN"
az storage container create --name payloads --connection-string "$AZURITE_CONN"
az storage container create --name processed --connection-string "$AZURITE_CONN"
az storage container create --name reference-data --connection-string "$AZURITE_CONN"
az storage container create --name cde-views --connection-string "$AZURITE_CONN"
```

---

## 3. Local Configuration (`local.settings.json`)

Copy each host's `local.settings.example.json` to `local.settings.json` (git-ignored):

```bash
cp src/EstateDataCollection.AzureFunctions.Public/local.settings.example.json src/EstateDataCollection.AzureFunctions.Public/local.settings.json
cp src/EstateDataCollection.AzureFunctions.Admin/local.settings.example.json src/EstateDataCollection.AzureFunctions.Admin/local.settings.json
```

Both example files set `"AZURE_FUNCTIONS_ENVIRONMENT": "Development"`, which allows `Security:PublicAuth:Mode = "Disabled"` and `Security:AdminAuth:Mode = "Disabled"` locally and enables the interactive Scalar UI at `http://localhost:7071/api/scalar/`.

For full cloud and App Configuration settings, see [Configuration Reference](CONFIGURATION.md).

---

## 4. Running Locally

Run either or both hosts in separate terminals:

```bash
# Public Ingestion & Schema Discovery API (http://localhost:7071/api)
func start --script-root src/EstateDataCollection.AzureFunctions.Public --port 7071

# Admin API (http://localhost:7072/api) & SSR Admin Portal UI (http://localhost:7072/manage)
func start --script-root src/EstateDataCollection.AzureFunctions.Admin --port 7072
```

Once running, inspect registered validation pipelines, step defaults, live engine status, and per-schema workflow overrides in the Admin Portal at **`http://localhost:7072/manage/workflows`** (or via **`GET http://localhost:7072/api/workflows`**), monitor suspended/overdue asynchronous runs at **`http://localhost:7072/manage/workflow/bookmarks`**, and review organisation malware security flags at **`http://localhost:7072/manage/alerts`**.

### Emulating Azure Easy Auth Locally (`docker-compose.yml`)

When testing the Admin Portal with `Security:AdminAuth:Mode = "EasyAuth"` and `WEBSITE_AUTH_ENABLED = "True"`, `docker compose up -d` starts [`tools/easyauth-emulator/server.mjs`](../tools/easyauth-emulator/server.mjs) on **`http://localhost:8080`** proxying to your local Admin Function App on `:7072`:

- Browse **`http://localhost:8080/manage`** — unauthenticated requests follow the `302` redirect to `/.auth/login/aad`, where you can sign in as an authorised **DfE Admin Operator**, a **No-Role user (403)**, an **External Tenant user (403)**, or supply **custom Entra roles / Security Group GUIDs**.
- Preserves the `Host` header so Same-Origin CSRF checks in `AdminSecurityHeadersMiddleware` work on `POST` forms, strips inbound `X-MS-CLIENT-PRINCIPAL*` headers, supports `/.auth/logout` and `/.auth/me`, and forwards `/assets/*` in `AllowAnonymous` pass-through mode.
- Override tenant/role defaults via `EDC_LOCAL_TENANT_ID`, `EDC_LOCAL_OPERATOR_ROLE`, or `EDC_EASYAUTH_UNAUTHENTICATED_ACTION` (`AllowAnonymous` or `RedirectToLoginPage`).

---

## 5. Running Automated Tests

Run the full automated solution suite (Unit + isolated Azurite Integration tests):

```bash
dotnet test EstateDataCollection.slnx
```

> **Storage Isolation ([ADR 0021](decisions/0021-isolated-ephemeral-azurite-test-containers.md)):** `AzuriteFixture` connects to the running Azurite instance (`AZURE_STORAGE_CONNECTION_STRING`, `ConnectionStrings__BlobStorage`, or default `127.0.0.1:10000` — local Docker, Dev Container, or CI service container), executes integration tests inside unique `test-{runId}-*` containers, and deletes them on teardown—leaving local development containers untouched.

---

## 6. Manual Testing with `.http` Files & Postman

Use [EstateDataCollection.Admin.http](../src/EstateDataCollection.AzureFunctions.Admin/EstateDataCollection.Admin.http), [EstateDataCollection.http](../src/EstateDataCollection.AzureFunctions.Public/EstateDataCollection.http), or the [Postman Development & Test Kit](POSTMAN.md) to walk through:

1. ODCS YAML / JSON Schema verification (`Always 200 OK`), workflow catalog introspection (`GET /api/workflows`), and JsonLogic/CEL/`unique` quality rules verification across contract groups (`submission`, `qa-ingest`, `qa-results`).
2. Schema submission, `Invalid`/`Unvalidated`/`Deleted` lifecycle & sign-off, scheduling (`Schedule` / `Activate` / `Deprecate` / `Retire`), activation conflict prompts (`409 Conflict` requiring `conflictResolution` and/or `confirmMissingEffectiveDate` in API calls, or the interactive confirmation prompt in `/manage/contracts/{schemaName}/{version}/schedule`), and identifier config (`URN`, `LAEstab`, `None`).
3. Multi-step survey submission sessions, opt-in enrichment steps (`payload-entity-enrichment`, `cross-submission-enrichment`, `reference-data-enrichment`, `cde-view-enrichment`), draft saves, and promotion to `processed/` bundle folders.
