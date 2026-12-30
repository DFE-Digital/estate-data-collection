namespace EstateDataCollection.Common.Messages;

public static class ErrorMessages
{
    public const string MessagePlaceholder = "{Message}";

    public const string SchemaVerificationFailed = "Candidate schema failed pre-flight tests.";
    public const string SchemaRetired = "Schema '{SchemaName}' v{Version} is retired.";
    public const string SchemaContractViolation = "Payload failed schema validation.";
    public const string SchemaNotFound = "Schema '{SchemaName}' v{Version} does not exist.";
    public const string SchemaAlreadyExists = "Schema '{SchemaName}' version {Version} already exists and is immutable.";
    public const string SchemaPersistFailed = "Could not save schema to blob container: {Message}";
    public const string SchemaNotActive = "Schema '{SchemaName}' v{Version} is not active or has not been scheduled yet.";
    public const string SchemaInvalid = "Schema '{SchemaName}' v{Version} is Invalid and cannot be scheduled or activated. Push a fixed contract to a new version.";
    public const string SchemaUnvalidated = "Schema '{SchemaName}' v{Version} is Unvalidated and requires explicit sign-off before scheduling or activating.";
    public const string SchemaDeleted = "Schema '{SchemaName}' v{Version} has been deleted and its version key is reserved. Push fixes to a new version.";
    public const string SchemaSignOffInvalidState = "Schema '{SchemaName}' v{Version} cannot be signed off from state '{State}'. Only Unvalidated schemas can be signed off.";
    public const string SchemaActivationRequiresConfirmation = "Activating schema '{SchemaName}' v{Version} requires explicit confirmation: {Reason}";
    public const string SchemaActiveVersionConflict = "Schema '{SchemaName}' v{Version} cannot be activated while another version is active under group '{Group}' policy.";
    public const string SchemaEffectiveDateRequired = "An explicit EffectiveFromUtc date is required to activate or schedule schema '{SchemaName}' v{Version} under group '{Group}' policy.";
    public const string SchemaVersionRejectedByPolicy = "Schema '{SchemaName}' ({SemanticVersion}) was rejected by group '{Group}' update policy ({BumpKind}).";

    public const string PayloadEmpty = "Payload cannot be empty.";
    public const string PayloadNotFound = "Payload not found.";
    public const string PayloadTooManyDraftChunks = "Submission has reached the maximum permitted number of draft chunks: {Message}";
    public const string SubmissionAlreadyFinalised = "This submission has already been finalised and cannot be modified.";
    public const string SubmissionNotFound = "Submission \"{SubmissionId}\" not found.";
    public const string SubmissionAccessDenied = "The authenticated organisation is not authorised to access this submission.";
    public const string SubmissionLeaseConflict = "Another concurrent operation holds an exclusive lock on this submission: {Message}";
    public const string IdempotencyKeyConflict = "Idempotency-Key was already used with different request parameters.";
    public const string RateLimitExceeded = "Too many requests. Please retry later.";

    public const string OrganisationSuspended = "This organisation account is currently suspended and cannot submit or access data.";
    public const string OrganisationRevoked = "This organisation account has been revoked and cannot submit or access data.";
    public const string OrganisationSchemaNotAllowed = "The authenticated organisation is not authorised to submit against schema '{SchemaName}'.";
    public const string OrganisationNotFound = "Organisation envelope '{OrgKey}' was not found.";
    public const string ActorPolicyUnrecognised = "The authenticated actor does not match any recognised actor policy.";
    public const string ActorPolicyNotPermitted = "The authenticated actor type is not permitted to perform this operation.";
    public const string OrganisationContractGroupNotAllowed = "The authenticated organisation is not authorised to submit against contract group '{ContractGroup}'.";
    public const string OrganisationEstablishmentNotAllowed = "The authenticated organisation is not authorised to submit data for identifier '{Identifier}'.";

    public const string FileNotFound = "File \"{FileId}\" was not found on submission \"{SubmissionId}\".";
    public const string FileTypeNotAllowed = "File type or extension is not permitted: {Message}";
    public const string FileTooLarge = "File size exceeds the maximum permitted limit: {Message}";
    public const string FileQuotaExceeded = "Submission file quota exceeded: {Message}";
    public const string FileNameInvalid = "File name is invalid: {Message}";
    public const string FileUploadInitFailed = "Could not initialise file upload: {Message}";
    public const string SubmissionFilesStillProcessing = "Submission cannot be finalised while file attachments are still awaiting upload or security scanning.";
    public const string SubmissionUnsafeOrInvalidFilesPresent = "Submission cannot be finalised while rejected (unsafe or invalid) file attachments remain undismissed.";
    public const string SubmissionFilesNotAllowedForSchema = "File attachments are not enabled for schema '{SchemaName}' v{Version}.";
    public const string FileCategoryNotAllowed = "File category '{Category}' is not permitted for schema '{SchemaName}' v{Version}.";
    public const string FileDownloadDisabled = "File content download is not enabled for this submission.";
    public const string FileStorageNotConfigured = "File storage is not configured or unavailable for this operation: {Message}";
    public const string FileNotReady = "File content can only be downloaded once malware scanning and validation have completed (Ready).";

    public const string InvalidInitFileUploadRequestBody = "Invalid file upload initialisation request JSON body.";

    public const string PayloadTooLargeTitle = "Payload Too Large";
    public static string RequestBodyExceedsLimitMb(int maxSizeMb) =>
        $"The request payload exceeds the configured maximum limit of {maxSizeMb} MB.";
    public static string RequestBodyTooLarge(long maxSizeBytes) =>
        $"The request payload exceeds the configured maximum limit of {Math.Max(1, maxSizeBytes / (1024 * 1024))} MB.";

    public const string InvalidScheduleRequestBody = "Invalid schedule request JSON body.";
    public const string InvalidSignOffRequestBody = "Invalid sign-off request JSON body.";
    public const string InvalidRunSchemaTestsRequestBody = "Invalid run schema tests request JSON body.";
    public const string InvalidSubmitSchemaRequestBody = "Invalid submit schema request JSON body.";
    public const string InvalidUpdateSchemaTestsRequestBody = "Invalid update schema tests request JSON body.";
}
