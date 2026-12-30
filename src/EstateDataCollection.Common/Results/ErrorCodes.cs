using System.ComponentModel.DataAnnotations;
using EstateDataCollection.Common.Messages;

namespace EstateDataCollection.Common.Results;

public enum ErrorCodes
{
    None = 0,
    
    #region Schema Validation

    [Display(Name = "Schema.VerificationFailed", Description = ErrorMessages.SchemaVerificationFailed)]
    SchemaVerificationFailed = 1000,

    [Display(Name = "Schema.Retired", Description = ErrorMessages.SchemaRetired)]
    SchemaRetired = 1001,

    [Display(Name = "Schema.ContractViolation", Description = ErrorMessages.SchemaContractViolation)]
    SchemaContractViolation = 1002,
    
    [Display(Name = "Schema.NotFound", Description = ErrorMessages.SchemaNotFound)]
    SchemaNotFound = 1003,
    
    [Display(Name = "Schema.AlreadyExists", Description = ErrorMessages.SchemaAlreadyExists)]
    SchemaAlreadyExists = 1004,
    
    [Display(Name = "Schema.InvalidSchedule", Description = ErrorMessages.MessagePlaceholder)]
    SchemaInvalidSchedule = 1005,
    
    [Display(Name = "Schema.PersistFailed", Description = ErrorMessages.SchemaPersistFailed)]
    SchemaPersistFailed = 1006,
    
    [Display(Name = "Schema.NotActive", Description = ErrorMessages.SchemaNotActive)]
    SchemaNotActive = 1007,
    
    [Display(Name = "Schema.InvalidIdentifierConfig", Description = ErrorMessages.MessagePlaceholder)]
    SchemaInvalidIdentifierConfig = 1008,
    
    [Display(Name = "Schema.Invalid", Description = ErrorMessages.SchemaInvalid)]
    SchemaInvalid = 1009,
    
    [Display(Name = "Schema.Unvalidated", Description = ErrorMessages.SchemaUnvalidated)]
    SchemaUnvalidated = 1010,
    
    [Display(Name = "Schema.Deleted", Description = ErrorMessages.SchemaDeleted)]
    SchemaDeleted = 1011,
    
    [Display(Name = "Schema.SignOffInvalidState", Description = ErrorMessages.SchemaSignOffInvalidState)]
    SchemaSignOffInvalidState = 1012,

    [Display(Name = "Schema.ActivationRequiresConfirmation", Description = ErrorMessages.SchemaActivationRequiresConfirmation)]
    SchemaActivationRequiresConfirmation = 1013,

    [Display(Name = "Schema.ActiveVersionConflict", Description = ErrorMessages.SchemaActiveVersionConflict)]
    SchemaActiveVersionConflict = 1014,

    [Display(Name = "Schema.EffectiveDateRequired", Description = ErrorMessages.SchemaEffectiveDateRequired)]
    SchemaEffectiveDateRequired = 1015,

    [Display(Name = "Schema.VersionRejectedByPolicy", Description = ErrorMessages.SchemaVersionRejectedByPolicy)]
    SchemaVersionRejectedByPolicy = 1016,

    [Display(Name = "Schema.GroupConflict", Description = ErrorMessages.MessagePlaceholder)]
    SchemaGroupConflict = 1017,

    #endregion
    
    #region Payload Validation
    
    [Display(Name = "Payload.Empty", Description = ErrorMessages.PayloadEmpty)]
    PayloadEmpty = 2000,
    
    [Display(Name = "Payload.NotFound", Description = ErrorMessages.PayloadNotFound)]
    PayloadNotFound = 2002,
    
    [Display(Name = "Payload.InvalidIdentifier", Description = ErrorMessages.MessagePlaceholder)]
    PayloadInvalidIdentifier = 2003,

    [Display(Name = "Payload.TooManyDraftChunks", Description = ErrorMessages.MessagePlaceholder)]
    PayloadTooManyDraftChunks = 2004,
    
    #endregion
    
    #region Json Validation
    
    [Display(Name = "Json.Malformed", Description = ErrorMessages.MessagePlaceholder)]
    JsonMalformed = 3000,
    
    [Display(Name = "Json.Empty", Description = ErrorMessages.PayloadEmpty)]
    JsonEmptyPayload = 3001,
    
    #endregion
    
    #region Storage
    
    [Display(Name = "Storage.UploadFailed", Description = ErrorMessages.MessagePlaceholder)]
    StorageUploadFailed = 4000,
    
    [Display(Name = "Storage.ReadFailed", Description = ErrorMessages.MessagePlaceholder)]
    StorageReadFailed = 4001,
    
    [Display(Name = "Storage.SerialisationError", Description = ErrorMessages.MessagePlaceholder)]
    StorageSerialisationError = 4002,
    
    [Display(Name = "Storage.PromotionFailed", Description = ErrorMessages.MessagePlaceholder)]
    StoragePromotionFailed = 4003,
    
    #endregion
    
    #region Submission

    [Display(Name = "Submission.AlreadyFinalised", Description = ErrorMessages.SubmissionAlreadyFinalised)]
    SubmissionAlreadyFinalised = 5000,

    [Display(Name = "Submission.NotFound", Description = ErrorMessages.SubmissionNotFound)]
    SubmissionNotFound = 5001,

    [Display(Name = "Submission.AccessDenied", Description = ErrorMessages.SubmissionAccessDenied)]
    SubmissionAccessDenied = 5002,

    [Display(Name = "Submission.LeaseConflict", Description = ErrorMessages.MessagePlaceholder)]
    SubmissionLeaseConflict = 5003,

    [Display(Name = "Request.IdempotencyConflict", Description = ErrorMessages.IdempotencyKeyConflict)]
    IdempotencyKeyConflict = 5004,

    [Display(Name = "RateLimit.Exceeded", Description = ErrorMessages.RateLimitExceeded)]
    RateLimitExceeded = 5005,

    #endregion

    #region Files

    [Display(Name = "File.NotFound", Description = ErrorMessages.FileNotFound)]
    FileNotFound = 6000,

    [Display(Name = "File.TypeNotAllowed", Description = ErrorMessages.FileTypeNotAllowed)]
    FileTypeNotAllowed = 6001,

    [Display(Name = "File.TooLarge", Description = ErrorMessages.FileTooLarge)]
    FileTooLarge = 6002,

    [Display(Name = "File.QuotaExceeded", Description = ErrorMessages.FileQuotaExceeded)]
    FileQuotaExceeded = 6003,

    [Display(Name = "File.NameInvalid", Description = ErrorMessages.FileNameInvalid)]
    FileNameInvalid = 6004,

    [Display(Name = "File.UploadInitFailed", Description = ErrorMessages.FileUploadInitFailed)]
    FileUploadInitFailed = 6005,

    [Display(Name = "Submission.FilesStillProcessing", Description = ErrorMessages.SubmissionFilesStillProcessing)]
    SubmissionFilesStillProcessing = 6006,

    [Display(Name = "Submission.UnsafeOrInvalidFilesPresent", Description = ErrorMessages.SubmissionUnsafeOrInvalidFilesPresent)]
    SubmissionUnsafeOrInvalidFilesPresent = 6007,

    [Display(Name = "Submission.FilesNotAllowedForSchema", Description = ErrorMessages.SubmissionFilesNotAllowedForSchema)]
    SubmissionFilesNotAllowedForSchema = 6008,

    [Display(Name = "File.CategoryNotAllowed", Description = ErrorMessages.FileCategoryNotAllowed)]
    FileCategoryNotAllowed = 6009,

    [Display(Name = "File.DownloadDisabled", Description = ErrorMessages.FileDownloadDisabled)]
    FileDownloadDisabled = 6010,

    [Display(Name = "File.StorageNotConfigured", Description = ErrorMessages.FileStorageNotConfigured)]
    FileStorageNotConfigured = 6011,

    [Display(Name = "File.NotReady", Description = ErrorMessages.FileNotReady)]
    FileNotReady = 6012,

    #endregion

    #region Workflow

    [Display(Name = "Workflow.BookmarkNotFound", Description = ErrorMessages.MessagePlaceholder)]
    WorkflowBookmarkNotFound = 7000,

    [Display(Name = "Workflow.BookmarkConflict", Description = ErrorMessages.MessagePlaceholder)]
    WorkflowBookmarkConflict = 7001,

    [Display(Name = "Workflow.BookmarkExpired", Description = ErrorMessages.MessagePlaceholder)]
    WorkflowBookmarkExpired = 7002,

    [Display(Name = "Workflow.RehydratorNotRegistered", Description = ErrorMessages.MessagePlaceholder)]
    WorkflowRehydratorNotRegistered = 7003,

    [Display(Name = "Workflow.StepNotFoundInPipeline", Description = ErrorMessages.MessagePlaceholder)]
    WorkflowStepNotFoundInPipeline = 7004,

    #endregion

    #region Organisations

    [Display(Name = "Organisation.Suspended", Description = ErrorMessages.OrganisationSuspended)]
    OrganisationSuspended = 8000,

    [Display(Name = "Organisation.Revoked", Description = ErrorMessages.OrganisationRevoked)]
    OrganisationRevoked = 8001,

    [Display(Name = "Organisation.SchemaNotAllowed", Description = ErrorMessages.OrganisationSchemaNotAllowed)]
    OrganisationSchemaNotAllowed = 8002,

    [Display(Name = "Organisation.NotFound", Description = ErrorMessages.OrganisationNotFound)]
    OrganisationNotFound = 8003,

    [Display(Name = "Organisation.ActorPolicyUnrecognised", Description = ErrorMessages.ActorPolicyUnrecognised)]
    ActorPolicyUnrecognised = 8004,

    [Display(Name = "Organisation.ActorPolicyNotPermitted", Description = ErrorMessages.ActorPolicyNotPermitted)]
    ActorPolicyNotPermitted = 8005,

    [Display(Name = "Organisation.ContractGroupNotAllowed", Description = ErrorMessages.OrganisationContractGroupNotAllowed)]
    OrganisationContractGroupNotAllowed = 8006,

    [Display(Name = "Organisation.EstablishmentNotAllowed", Description = ErrorMessages.OrganisationEstablishmentNotAllowed)]
    OrganisationEstablishmentNotAllowed = 8007,

    #endregion
}
