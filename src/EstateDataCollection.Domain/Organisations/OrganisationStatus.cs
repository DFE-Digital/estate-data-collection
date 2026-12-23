namespace EstateDataCollection.Domain.Organisations;

/// <summary>
/// Lifecycle status of a registered Surveyor / Consumer Organisation envelope
/// persisted under Core <c>organisations/envelopes/{orgKey}.json</c>.
/// </summary>
public enum OrganisationStatus
{
    Active = 0,
    Suspended = 1,
    Revoked = 2
}
