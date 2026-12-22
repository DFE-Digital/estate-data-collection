# Step 3: Identifier Access Check (`identifier-access-check`)

[← Step 2: Identifier Extraction](identifier-extraction.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 4 — Payload Entity Enrichment →](payload-entity-enrichment.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `identifier-access-check` (`WorkflowStepIds.IdentifierAccessCheck`) |
| **Engine ID** | `identifier-access-check` |
| **Engine Kind** | `security-guard` (`ValidationEngineKinds.SecurityGuard`) |
| **Governance Tier** | `PlatformGoverned` (`WorkflowStepGovernanceTier.PlatformGoverned`) |
| **Pipeline Position** | Step 3 of 9 (`SubmissionDraftPipeline`, `SubmissionStatusPipeline`, `SubmissionFinalisePipeline`, `SchemaVerifyPipeline`) |
| **Default Binding** | `Required: false`, `DefaultEnabled: false` (**opt-in**), `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `IdentifierAccessCheckWorkflowStep` (`WorkflowStepBase`), `ICdeViewProvider`, `CompositeCdeViewProvider`, `BlobStaticCdeViewProvider` |
| **Source Files** | `src/EstateDataCollection.Application/Workflow/Steps/IdentifierAccessCheckWorkflowStep.cs`<br/>`src/EstateDataCollection.Application/Models/Options/IdentifierAccessCheckOptions.cs`<br/>`src/EstateDataCollection.Application/Abstraction/Cde/ICdeViewConnector.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/Cde/CompositeCdeViewProvider.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/Cde/BlobStaticCdeViewProvider.cs` |

---

## What It Is For

Verifies immediately after [Step 2: Identifier Extraction](identifier-extraction.md) that the **authenticated organisation (`ActorEnvelope.OrgKey`)** is authorised to submit data for the extracted establishment/submission identifier (for example a school `URN` or `LAEstab`) ([ADR 0034](../decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md)).

Because the step is **`PlatformGoverned`**, external ODCS contract authors can never disable it or narrow its `operations` once enabled by platform or contract-group configuration ([ADR 0032](../decisions/0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md)).

It supports two authorisation sources (evaluated in order):

1. **Organisation Envelope Allowlist (`OrganisationEnvelope.AllowedEstablishmentIdentifiers`):** When non-empty on the caller's resolved `ActorEnvelope`, the extracted identifier must appear in the allowlist.
2. **Configured CDE View (`ICdeViewProvider`):** Queries a tabular allocation view — backed by a hosted CSV in Core Blob Storage (`cde-views/so-allocations.csv` via `BlobStaticCdeViewProvider` / `"blob-static"`) today, and seamlessly routable to future live CDE connectors via `CompositeCdeViewProvider` without changing schemas or steps.

---

## Activation & Configuration

`IdentifierAccessCheckWorkflowStep` defaults to **Off** (`DefaultEnabled = false`) and is enabled via `Validation:WorkflowStepDefaults:identifier-access-check = true` or `ContractGroups:Groups:<name>:StepDefaults:identifier-access-check = true`.

### Platform Default Configuration (`CdeView:IdentifierAccessCheck`)

```json
{
  "CdeView": {
    "Provider": "Composite",
    "DefaultConnector": "blob-static",
    "ContainerName": "cde-views",
    "ViewRoutes": {
      "so-allocations": "blob-static"
    },
    "IdentifierAccessCheck": {
      "ViewAddress": "so-allocations",
      "Connector": null,
      "IdentifierColumn": "urn",
      "ActorOrgColumn": "org_key",
      "IdentifierTypeColumn": null,
      "Filters": {
        "active": "true"
      },
      "CacheSeconds": 300,
      "OnUnavailable": "Fail"
    }
  }
}
```

Example hosted CSV (`cde-views/so-allocations.csv`):

```csv
org_key,urn,active
so-acme-estates,100001,true
so-acme-estates,100002,true
so-beta-surveyors,100003,true
```

### Per-Schema Step Settings Override (`workflow.steps.identifier-access-check.settings`)

Individual schemas may point the step at a contract-specific allocation view while still being prevented from disabling the `PlatformGoverned` step:

```yaml
customProperties:
  - property: workflow.steps
    value:
      identifier-access-check:
        settings:
          viewAddress: cde.gold.surveyor_urn_allocations
          connector: blob-static
          identifierColumn: urn
          actorOrgColumn: org_key
          identifierTypeColumn: identifier_type
          filters:
            active: "true"
          cacheSeconds: 300
          onUnavailable: Fail
```

### Settings Reference

| Setting | Platform Key (`CdeView:IdentifierAccessCheck:*`) | Default | Description |
| :--- | :--- | :--- | :--- |
| `viewAddress` | `ViewAddress` | `null` | CDE view or hosted CSV address (e.g. `so-allocations` or `blob-static://so-allocations`). |
| `connector` | `Connector` | `null` | Optional explicit `ICdeViewConnector` name (e.g. `blob-static`). |
| `identifierColumn` | `IdentifierColumn` | `"urn"` | Column matched against the extracted identifier value (`$identifier.value`). |
| `actorOrgColumn` | `ActorOrgColumn` | `"org_key"` | Column matched against the caller's canonical `OrgKey` (`$actor.orgKey`). |
| `identifierTypeColumn` | `IdentifierTypeColumn` | `null` | Optional column matched against the identifier type (`$identifier.type`). |
| `filters` | `Filters` | `null` | Additional column equality predicates supporting literal values and tokens: `$identifier.value`, `$identifier.type`, `$actor.orgKey`, `$actor.actorId`, `$actor.type`. |
| `cacheSeconds` | `CacheSeconds` | `CdeView:DefaultCacheSeconds` (`300`) | Optional static view path cache TTL override in seconds. |
| `onUnavailable` | `OnUnavailable` | `Fail` | Behaviour when the configured view is `Unconfigured`, `Unavailable`, or errors: `Fail` (**HTTP `503`**, fail-closed default), `Warn` (non-blocking `RuleSeverity.Warning`), or `Skip`. |

---

## How It Works

1. **`CanRun` Gate:** After standard `WorkflowStepBase.CanRun(...)` checks, skips cleanly when:
   - no submission identifier was extracted by Step 2,
   - no authenticated `ActorContextItem` is present on `WorkflowContext` (e.g. offline Admin verification without a Public actor), or
   - neither a `ViewAddress` nor `ActorEnvelope.AllowedEstablishmentIdentifiers` is configured.
2. **Organisation Envelope Allowlist Check:** If `ActorEnvelope.AllowedEstablishmentIdentifiers` is populated and does not contain `identifier.Value`, halts fail-closed with **HTTP `403`** (`ErrorCodes.OrganisationEstablishmentNotAllowed` / `Organisation.EstablishmentNotAllowed`) and records a `Rejected` audit outcome on `ExecutionScope`.
3. **Offline Fixture Check (`SchemaVerify` / Unit Tests):** Checks `context.AmbientFixtures` under `cde.<viewAddress>` (with `-` → `_` fallback) or `identifierAccess` (including under `ambient.*`).
4. **Streaming CDE View Check:** Queries `ICdeViewProvider.QueryViewAsync(...)` with case-insensitive equality filters and **short-circuits on the first matching row** (`break` immediately — no full table materialisation).
   - Match found → `Succeeded` (`ItemsEvaluated: 1`).
   - Zero matching rows → halts fail-closed with **HTTP `403`** (`Organisation.EstablishmentNotAllowed`) and records `identifierType`, `identifierValue`, `organisationKey`, and `accessSource` onto the audit outcome.
   - Provider `Unconfigured` / `Unavailable` → handled via `OnUnavailable` (`Fail` → **HTTP `503 CdeView.IdentifierAccessUnavailable`**, `Warn`, or `Skip`).

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.IdentifierAccessCheck` (`"identifier-access-check"`)
- **Runtime Address:** `<pipeline>.identifier-access-check` (e.g. `submission-draft.identifier-access-check`)
- **Trace Outcomes:**
  - `Succeeded` (organisation authorised for `{Type}={Value}`)
  - `Skipped` (disabled by policy, no extracted identifier, no authenticated actor, or no view/allowlist configured)
  - `Failed` (denied with `403 Organisation.EstablishmentNotAllowed` or view unavailable with `503 CdeView.IdentifierAccessUnavailable`)
