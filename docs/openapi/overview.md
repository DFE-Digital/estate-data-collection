Public machine-to-machine API for discovering Education Estates Directorate (EED) survey data contracts and submitting validated estate data returns.

## Authentication

All contract discovery and submission endpoints require a **DfE Find and Use an API (FaUAPI)** subscription key passed in the `Ocp-Apim-Subscription-Key` header.

- Subscription keys identify the calling organisation / surveyor context and are recorded on submission audit trails.
- `GET /about` is intentionally anonymous for readiness and health monitoring.
- When OAuth 2.0 application flow (`client_credentials`) is enabled on the FaUAPI product, callers may also supply a bearer token as configured in the `securitySchemes` section.

## Submission Lifecycle

1. **Discover active contracts** using `GET /contracts` or `GET /contracts/{schemaName}` to find the active `version` and inspect fields.
2. **Inspect contract rules** using `GET /contracts/{schemaName}/versions/{version}` (pass `includeRawJsonSchema=true` if you need the full JSON Schema document).
3. **Create a submission session** using `POST /submissions/{schemaName}` to pin a `submissionId` to the active (or explicitly requested) contract version.
4. **Upload incremental drafts** using `PUT /submissions/{submissionId}` with full or partial JSON payloads. Draft updates merge chronologically (deep-merge or declarative keyed-array merge depending on the contract policy) and return soft validation feedback (`pendingErrors`) without blocking intermediate saves. Platform-managed envelope headers (such as `submissionId`, `status`, timestamps, and authenticated `submittedBy` identity) are stamped automatically by the server where declared by the contract policy.
5. **Check readiness** using `GET /submissions/{submissionId}/check` to merge uploaded drafts, evaluate quality rules, identifier extraction, and attachment readiness (`filesSummary`), and review `isReadyToFinalise` and `nextSteps`.
6. **Attach supporting files (optional, contract opt-in)** using `POST /submissions/{submissionId}/files` (optionally supplying a client-generated RFC 9562 UUIDv7 `clientFileId` so payload evidence references match before upload) to obtain a short-lived direct-to-storage SAS `PUT` URL (`202 Accepted` + `Location` + `Retry-After`), upload bytes directly to Landing Storage with `x-ms-blob-type: BlockBlob`, and poll `GET /submissions/{submissionId}/files/{fileId}` (supporting `ETag` / `If-None-Match` -> `304 Not Modified`) until `status` reaches `Ready`. Use `DELETE /submissions/{submissionId}/files/{fileId}` on a `Draft` submission to remove or dismiss a file.
7. **Finalise** using `POST /submissions/{submissionId}/finalise` to run strict schema, quality-rule, identifier, and attachment readiness validation and promote the canonical payload and clean attachments to the processed landing zone.

## Contract Versioning, Contract Groups & In-Flight Pinning

Contract discovery responses expose monotonic integer `version` numbers, while contract version detail responses (`GET /contracts/{schemaName}/versions/{version}`) also expose contract metadata (`group`, defaulting to `submission`, and `semanticVersion` when declared by the contract).

When a submission session is created via `POST /submissions/{schemaName}`, its contract pinning behaviour is governed by the contract group's configured `InFlightPinning` strategy:

- **`ExactVersion`** *(default for `submission`)*: Pins the session to the exact contract version active at creation (or explicitly requested via `?version=`).
- **`FloatPatch`** (`<Major>.<Minor>.*`): Automatically resolves newer active `Patch` versions within the same `Major.Minor` series while insulating in-flight sessions from `Minor` or `Major` changes.
- **`FloatMinor`** (`<Major>.*`): Automatically resolves newer active `Minor` or `Patch` versions within the same `Major` series.
- **`FloatLatestActive`** (`*`): Resolves the current active version on each evaluation and finalisation.

In all modes, the session records both its pinned pattern and the exact resolved contract version evaluated on finalisation so audit trails and processed bundles remain fully deterministic.

## Response Envelope & Errors

All responses use the `ApiResponse<T>` envelope:

- **Success (`200` / `201`)**: `successful: true` with payload in `data`.
- **Failure (`400` / `404` / `409` / `422`)**: `successful: false` with an RFC 9457 `ProblemDetails` object in `problem` (including machine-readable `title` error codes and optional per-field `errors` extensions).
