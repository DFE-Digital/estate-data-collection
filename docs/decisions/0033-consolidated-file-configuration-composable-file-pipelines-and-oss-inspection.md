---
status: "accepted"
sub-status: "implemented"
date: 2026-12-15
decision-makers: ["Chris Kelly"]
---

# 33. Consolidated File Configuration, Composable File Pipelines, Coordinator-Driven Inspection, and Zero-License OSS Libraries

## Context and Problem Statement

[ADR 0023](0023-dual-storage-file-management-and-defender-triage.md) established the dual-storage architecture (public-ingress Landing Storage + private-endpoint Core Storage), permanent `SubmissionFileEnvelope` lifecycle, and Public-owned Defender triage. As EDC evolved with [ADR 0028](0028-standardised-workflow-step-base-runner-factory-and-context-items.md), [ADR 0029](0029-contract-groups-semver-update-policies-and-analyser-profiles.md), [ADR 0030](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md), [ADR 0031](0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), and [ADR 0032](0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md), four concrete architectural questions emerged before implementing file management:

1. **Configuration Overlap:** Splitting file management across half a dozen options sections and path-format strings duplicated `Blob:Submission` conventions and risked leaking Landing Storage configuration into `AzureFunctions.Admin`.
2. **Pipeline & Plugin Reuse:** Implementing file ingestion and post-scan inspection as bespoke use-case monoliths or format-specific pipelines (separate Image/PDF/Office pipelines) would diverge from EDC's composable `WorkflowRunner` and `QualityRuleCoordinator` patterns.
3. **Host Startup Resilience:** Requiring Landing Storage credentials at eager startup (`ValidateOnStart => true`) would crash Functions trigger sync during staged rollouts or misconfigured environments, whereas silent fallback could weaken security.
4. **Licensing & Native Attack Surface:** Popular image libraries such as `SixLabors.ImageSharp` v3+ carry commercial split-license fees, and native C/C++ graphics toolkits (`Magick.NET`, `SkiaSharp`, `NetVips`) introduce unnecessary binary size and memory-safety risk when EDC only requires header/metadata verification.

## Decision Drivers

* **Minimal, Non-Overlapping Options:** Consolidate file settings cleanly under `Files` (`FileManagementOptions`) and Public-only `Blob:Landing` (`LandingBlobStorageOptions`), while deriving all Core Storage blob paths centrally in `SubmissionBlobPathResolver`.
* **Strict Host Isolation & Fail-Closed Runtime:** `AzureFunctions.Admin` must never register `LandingBlobStorageOptions`, Landing Storage clients, or SAS generators. `AzureFunctions.Public` must remain deployable and trigger-syncable while failing closed with HTTP `503 File.StorageNotConfigured` whenever Landing Storage is misconfigured.
* **Single Workflow & Coordinator Pattern:** Model file pre-flight (`file-upload-preflight`) and Defender triage (`file-clean-triage`, `file-malicious-triage`, `file-scan-failed-triage`) as built-in `IBuiltInPipeline` pipelines using `WorkflowStepBase`, `WorkflowStepGovernanceTier`, and `WorkflowSuspensionBookmark`, and structure format validators/inspectors as Scrutor-discovered `IFileValidator`/`IFileInspector` plugins coordinated identically to `IQualityRuleEngine`/`QualityRuleCoordinator`.
* **Zero Commercial Licensing Cost:** All third-party content inspection libraries must carry permissive OSI licenses (MIT, Apache-2.0, BSD-3-Clause) with pure managed C# execution.

## Decision Outcome

Chosen design:

1. **Consolidated Configuration (`IOption<T>`):**
   - **Core Storage Extension (`Blob:Submission`):** Add `OrganisationsContainerName = "organisations"` (alongside ADR 0031's `WorkflowBookmarksContainerName = "workflow-bookmarks"`). Derive all Core file meta, content, processed file, manifest, and security-flag paths inside `SubmissionBlobPathResolver`.
   - **Unified `FileManagementOptions` (`Files`, `ValidateOnStart => true`):** Single strongly-typed options section governing `Provider` (`AzureBlob` default | `Null`, matching `CdeView:Provider`), `Enabled`, `EnableEventGridTriggers`, `DefaultSchemaFilesEnabled = false`, monotonic limits (`MaxFileSizeMb`, `MaxSubmissionTotalSizeMb`, `MaxFilesPerSubmission`, `MaxTotalEnvelopesPerSubmission`), `SasExpiryMinutes`, `UserDelegationKeyCacheMinutes`, `ScanTimeoutMinutes`, `MaxOfficeZipEntries`, `AllowGpsMetadataExtraction = false` (dual opt-in), `ReadAuditMode = ResponsesOnly`, `Download` (`Enabled = false`, `DraftOnly = true`, `MaxStreamSizeMb?`), and `AllowedFileTypes` (with an un-overridable `AlwaysDeniedExtensions` set).
   - **Public-Only `LandingBlobStorageOptions` (`Blob:Landing`, `ValidateOnStart => false`):** Excluded from shared `AddInfrastructure` scanning and registered exclusively via `AddPublicFileStorage(...)` in `AzureFunctions.Public`. Validated via `IRuntimeOptionsValidator<LandingBlobStorageOptions>` + `RuntimeOptionsValidationLogger` (non-crashing startup diagnostic log, fail-closed HTTP `503 File.StorageNotConfigured` at runtime; rejects shared-key connection strings outside `Development`/`Testing`). `QuarantineContainerName` defaults to blank, explicitly gating optional forensic quarantine copying.
   - **Pure Null Object Fallbacks ([ADR 0030](0030-medal-agnostic-cde-view-provider-datasets-and-null-object-providers.md)):** `NullSubmissionFileStore`, `NullLandingBlobStore`, and `NullSasTokenGenerator` ensure `Admin` and `Files:Provider = Null` environments resolve cleanly with `ValidateOnBuild = true` while failing closed on upload initiation.

2. **Composable File Pipelines & `IEvent` Notifications:**
   - **`file-upload-preflight` (`WorkflowPipelineDomain.FileIngestion`):** `file-policy-validation` (`PlatformGoverned`) → `file-quota-check` (`PlatformGoverned`) → `file-await-external-scan` (`SecurityInvariant`, returning `WorkflowStepOutcome.Suspend("FileScanVerdictReceived", fileId)` and persisting a `WorkflowSuspensionBookmark` with `OriginExecutionId` & W3C `TraceId`).
   - **Phase 2 Triage Pipelines (`WorkflowPipelineDomain.FileTriage`):** `file-clean-triage`, `file-malicious-triage` (`file-malicious-quarantine` runs only when `Blob:Landing:QuarantineContainerName` is configured; `file-landing-cleanup` is `SecurityInvariant`), and `file-scan-failed-triage`.
   - Lifecycle notifications (`FileTriagedEvent`, `FilePromotedEvent`) dispatch via existing `IPipelineDispatcher.DispatchEventAsync` rather than introducing a bespoke `IFileLifecycleNotifier`.

3. **Common Coordinator Architecture for Validators & Inspectors (Phase 2):**
   - `file-content-validation` (`PlatformGoverned`) delegates to `FileValidatorCoordinator` over Scrutor-discovered `IFileValidator` implementations (`MagicByteFileValidator`, `OoxmlMacroFileValidator`, `PdfHeaderFileValidator`, `CsvEncodingFileValidator`, `CadGisHeaderFileValidator`).
   - `file-metadata-inspection` (`SchemaConfigurable`, Default: Off) delegates to `FileInspectorCoordinator` over Scrutor-discovered `IFileInspector` implementations (`ImageFileInspector`, `PdfFileInspector`) under a strict typed `FileExtractedMetadata` allowlist and dual-gated GPS policy.

4. **Permissive Zero-License Open-Source Inspection Candidates (Phase 2):**
   - **Image Headers & EXIF:** `MetadataExtractor` (`drewnoakes/metadata-extractor-dotnet`, Apache-2.0; transitive `XmpCore`, BSD-3-Clause) — pure managed C#, header-only parsing immune to pixel decompression bombs.
   - **PDF Inspection:** `UglyToad.PdfPig` (Apache-2.0) — pure managed C#, zero native binaries.
   - **Magic-Byte Detection:** `FileSignatures` (`neilharvey/FileSignatures`, MIT) or a zero-dependency internal `Span<byte>` verifier.
   - **Explicitly Excluded:** `SixLabors.ImageSharp` v3+ (commercial split license), `Magick.NET` / `SkiaSharp` (native C/C++ parser surface), `NetVips` (LGPL native library).

## Consequences

* Good, because configuration stays compact and discoverable with zero overlap between `Blob:Submission`, `Blob:Landing`, and `Files`.
* Good, because `AzureFunctions.Admin` holds zero Landing Storage options, DI bindings, or credentials by construction (enforced by tests).
* Good, because `file-upload-preflight` and triage workflows inherit governance tier enforcement, OpenTelemetry tracing, workflow catalog visibility, and durable support bookmarks for free.
* Good, because zero commercial licenses or native C/C++ graphics parsers are required on Flex Consumption Linux workers.
* Neutral, because `LandingBlobStorageOptions` requires explicit registration via `AddPublicFileStorage` on any host that owns direct upload or Event Grid triage (providing a clean seam if a dedicated `AzureFunctions.FileWorker` host is later extracted).

## More Information

* Governing foundation: [ADR 0023](0023-dual-storage-file-management-and-defender-triage.md)
* Workflow engine upgrades: [ADR 0031](0031-context-item-workflow-context-typed-info-state-and-durable-bookmarks.md), [ADR 0032](0032-workflow-step-governance-tiers-and-dual-gate-enforcement.md)
* Implementation plan: [`docs/plan/file_management_implementation_plan.md`](../plan/file_management_implementation_plan.md)
