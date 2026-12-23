# Step 7: CDE View Enrichment (`cde-view-enrichment`)

[← Step 6: Reference Data Enrichment](reference-data-enrichment.md) | [Overview](../VALIDATION-WORKFLOW.md) | [Next: Step 9 — Quality Rules →](quality-rules.md)

| Attribute | Value |
| :--- | :--- |
| **Step ID** | `cde-view-enrichment` (`WorkflowStepIds.CdeViewEnrichment`) |
| **Engine ID** | `cde-view-enrichment` |
| **Engine Kind** | `context-enrichment` (`ValidationEngineKinds.ContextEnrichment`) |
| **Pipeline Position** | Step 7 of 9 (`SubmissionDraftPipeline`, `SubmissionStatusPipeline`, `SubmissionFinalisePipeline`, `SchemaVerifyPipeline`) |
| **Default Binding** | `Required: false`, `DefaultEnabled: false` (**opt-in**), `RunCondition: Always`, `DependsOnSteps: none` |
| **Implementation** | `CdeViewEnrichmentWorkflowStep` (`WorkflowStepBase`), `ICdeViewProvider`, `ICdeViewConnector`, `CompositeCdeViewProvider`, `BlobStaticCdeViewProvider`, `NullCdeViewProvider` |
| **Source Files** | `src/EstateDataCollection.Application/Workflow/Steps/CdeViewEnrichmentWorkflowStep.cs`<br/>`src/EstateDataCollection.Application/Abstraction/Cde/ICdeViewProvider.cs`<br/>`src/EstateDataCollection.Application/Abstraction/Cde/ICdeViewConnector.cs`<br/>`src/EstateDataCollection.Application/Abstraction/Cde/ICdeDataset.cs`<br/>`src/EstateDataCollection.Application/Workflow/ContextItems/CdeViewResultsContextItem.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/Cde/CompositeCdeViewProvider.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/Cde/BlobStaticCdeViewProvider.cs`<br/>`src/EstateDataCollection.Infrastructure/Workflow/Cde/NullCdeViewProvider.cs` |

---

## What It Is For

Queries configured **Common Data Environment (CDE)** tabular views through the medal-agnostic `ICdeViewProvider` abstraction ([ADR 0030](../decisions/0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)) and projects filtered rows into `ambient.cde.<alias>` (and the typed `CdeViewResultsContextItem`) so quality rules can validate incoming submissions against authoritative CDE datasets (Bronze, Silver, or Gold) without coupling contracts or workflow steps to a specific storage engine or Databricks connector.

---

## Activation & Query Specification

`CdeViewEnrichmentWorkflowStep` defaults to **Off** (`DefaultEnabled = false`) and is opted in via `WorkflowStepActivationResolver` (instance defaults, group defaults, or per-schema `workflow.steps`). View queries are declared under `workflow.steps.cde-view-enrichment.settings.views` (`CdeViewQuerySpec`):

```yaml
customProperties:
  - property: workflow.steps
    value:
      cde-view-enrichment:
        enabled: true
        settings:
          views:
            - alias: estate_sites
              viewAddress: cde.gold.estate_sites
              filters:
                urn: "$identifier.value"
              mapping:
                site_code: siteId
                site_name: name
              cacheSeconds: 300
              onUnavailable: Warn
```

### `CdeViewQuerySpec` Fields

| Field | Required | Default | Description |
| :--- | :---: | :--- | :--- |
| `alias` | Yes | — | Logical alias exposed under `ambient.cde.<alias>` (and `cde.<alias>`). Hyphenated aliases also receive an underscore alias for CEL access. |
| `viewAddress` | Yes | — | Medal-agnostic view or static table address (e.g. `cde.gold.estate_sites`, `static/estate_sites`, or scheme-prefixed `blob-static://so-allocations`). |
| `connector` | No | `null` | Optional explicit `ICdeViewConnector` name (e.g. `blob-static`) when using `CompositeCdeViewProvider`. |
| `filters` | No | `null` | Column equality filters. Values may be literal strings or dynamic tokens: `$identifier.value`, `$identifier.type`, `$actor.orgKey`, `$actor.actorId`, `$actor.type`, JSONPath-style dot paths (`$.school.urn`), or JSON Pointers (`/school/urn`). |
| `mapping` | No | `null` | Optional source-column → output-field rename map. Defaults to 1:1 column passthrough when omitted. |
| `cacheSeconds` | No | `CdeView:DefaultCacheSeconds` (`300`) | Per-view cache TTL override in seconds (`0` disables caching). |
| `onUnavailable` | No | `Skip` | Behaviour when the provider returns `Unconfigured`, `Unavailable`, or an error: `Skip` (ignore silently), `Warn` (emit `RuleSeverity.Warning`), or `Fail` (emit `RuleSeverity.Error`). |

---

## Providers & Graceful Failover (Pure Null Object Pattern)

`ICdeViewProvider` is always registered as a non-null service (`CdeView:Provider` in `CdeViewOptions`):

- **`NullCdeViewProvider`** *(default when `CdeView:Provider = Null`)*: Always returns `CdeViewResponse.Unconfigured(...)` without throwing or exposing `IsAvailable` flags. `CdeViewEnrichmentWorkflowStep` handles `Unconfigured` via each query's `onUnavailable` policy (`Skip`, `Warn`, or `Fail`), while offline `ambientFixtures.cde` continues to work seamlessly during dry-run verification and regression tests.
- **`BlobStaticCdeViewProvider`** *(when `CdeView:Provider = BlobStatic`, or registered as `"blob-static"` connector under `Composite`)*: Resolves static tabular files in priority order `.csv` → `.ndjson` → `.jsonl` → `.json` from the `CdeView:ContainerName` Blob container (default `cde-views`), with optional local filesystem fallback (`CdeView:LocalPath`). Supports dotted view addresses (`cde.gold.estate_sites` → `cde/gold/estate_sites.csv`) and strips optional `"blob-static://"` prefixes, caches resolved static view path/blob locations in `IMemoryCache` for `CacheSeconds ?? CdeView:DefaultCacheSeconds` (bypassed when `<= 0`, evicting stale entries if a cached file disappears; rows themselves are streamed on demand rather than cached with a configured `SizeLimit`), and applies filter evaluation and column mapping over streaming `ICdeDataset` readers (`DelimitedCsvCdeDataset`, `JsonCdeDataset`).
- **`CompositeCdeViewProvider`** *(when `CdeView:Provider = Composite` or `CdeView:ViewRoutes` is non-empty; [ADR 0034](../decisions/0034-pluggable-actor-identity-policies-automated-guards-and-multi-connector-cde-access.md))*: Routes each query across any number of registered `ICdeViewConnector` implementations in precedence order: explicit URI prefix (`<connector>://...`) or `request.Connector` → longest-match `CdeView:ViewRoutes` pattern (e.g. `"so-allocations": "blob-static"`, `"cde.gold.*": "databricks"`) → `CdeView:DefaultConnector` → first connector returning `CanHandle(request) == true`.
- **Future Databricks / SQL / API connectors:** Register as additional `ICdeViewConnector` implementations alongside `"blob-static"` so individual views can migrate incrementally via `CdeView:ViewRoutes` with zero changes to workflow steps or contracts.

---

## How It Works

1. **`CanRun` Gate:** After standard `WorkflowStepBase.CanRun(...)` checks, skips cleanly (`CdeViewNoViewsConfigured`) if neither `settings.views` nor `ambientFixtures.cde` are present.
2. **Offline Fixture Seeding:** If `context.AmbientFixtures` contains `cde` or `ambient.cde`, seeds those aliases first. Offline `ambientFixtures.cde` entries unconditionally take precedence and skip live `ICdeViewProvider` queries for supplied aliases (even when `BlobStaticCdeViewProvider` is active), suppressing unavailable warnings/errors for those aliases.
3. **Streaming Query & Row Cap:** For each `CdeViewQuerySpec`, resolves filter tokens, calls `await _cdeViewProvider.QueryViewAsync(...)`, disposes `CdeViewResponse` via `await using`, and streams rows from `response.Dataset.ReadRowsAsync(...)` up to `CdeView:MaxMaterializedRows` (default `10,000`). If exceeded, stops materialisation, sets `WasTruncated = true`, and emits a structured warning via `CdeViewEnrichmentInstrumentation`.
4. **Unavailable Policy Handling (`OnUnavailable`):**
   - `Skip` — increments skipped count, no validation issue.
   - `Warn` — emits `RuleSeverity.Warning` (`RuleId: "CdeView.Unavailable.<alias>"`, `PropertyPath: "ambient.cde.<alias>"`, `Action: "highlight_issue"`).
   - `Fail` — emits `RuleSeverity.Error` (`RuleId: "CdeView.Unavailable.<alias>"`, `PropertyPath: "ambient.cde.<alias>"`, `Action: "reject_submission"`).
5. **Context Publication:** Stores typed `CdeViewResultsContextItem` (`Views` dictionary of `CdeViewLoadedDataset`) on `WorkflowContext` and writes the `JsonObject` to both `context.AmbientContext["cde"]` and `context.AmbientContext["ambient"]["cde"]`.

Example CEL rule consuming a CDE view:
```cel
ambient.cde.estate_sites.exists(s, s.siteId == this.siteId)
```

---

## Configuration & Options (`CdeViewOptions`)

| Setting | Default | Effect |
| :--- | :--- | :--- |
| `CdeView:Provider` | `Null` | Active `ICdeViewProvider` (`Null`, `BlobStatic`, or `Composite`). |
| `CdeView:DefaultConnector` | `null` | Default `ICdeViewConnector` name (e.g. `blob-static`) when using `CompositeCdeViewProvider` without an explicit connector or matching `ViewRoutes` rule. |
| `CdeView:ViewRoutes:<pattern>` | `{}` | Exact or prefix wildcard (`cde.gold.*`) mapping from view address to connector name (longest match wins). |
| `CdeView:ContainerName` | `"cde-views"` | Blob container storing static tabular view files when `Provider = BlobStatic` or the `blob-static` connector is active. |
| `CdeView:LocalPath` | `null` | Optional local filesystem fallback directory for static view files in local dev/test. |
| `CdeView:DefaultCacheSeconds` | `300` | Default `IMemoryCache` TTL in seconds for caching resolved static view path/blob locations in `BlobStaticCdeViewProvider` (`0`–`86400`; values `<= 0` bypass caching, and stale entries are evicted if a cached file disappears). |
| `CdeView:MaxMaterializedRows` | `10000` | Maximum rows materialised per view into `ambient.cde.<alias>` (`1`–`1000000`). |
| `CdeView:IdentifierAccessCheck:*` | `null` | Platform default view/column configuration for [`identifier-access-check`](identifier-access-check.md). |

---

## Trace & Audit Output

- **Process Descriptor:** `SubmissionProcessCatalog.CdeViewEnrichment` (`"cde-view-enrichment"`)
- **Runtime Address:** `<pipeline>.cde-view-enrichment` (e.g. `Default.cde-view-enrichment`)
- **Timing:** Managed centrally by `WorkflowRunner` (`context.StepDurations["cde-view-enrichment"]`)
- **Trace Outcomes:**
  - `Succeeded` (`ItemsEvaluated`: number of loaded view aliases; summary reports view count, total rows, and skipped views)
  - `Skipped` (disabled by policy, or no views/fixtures configured)
  - `ValidationErrorsFound` (at least one unavailable view emitted a blocking issue at or above `FailOnMinimumSeverity`)
  - `Failed` (invalid `settings.views` specification or unexpected provider error)
