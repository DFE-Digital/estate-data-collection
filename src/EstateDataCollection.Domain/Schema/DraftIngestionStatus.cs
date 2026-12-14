namespace EstateDataCollection.Domain.Schema;

public enum DraftIngestionStatus
{
    IgnoredCompanionBlob = 0,
    StagedAwaitingSchema = 1,
    Invalid = 2,
    PromotedUnvalidated = 3,
    Promoted = 4,
    AutoActivated = 5,
    RejectedByPolicy = 6
}
