namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record AccessDeniedViewModel(
    AdminPageMeta Page,
    string Heading,
    string ReasonSummary,
    string? SignedInAccount = null,
    string? SignOutUrl = null,
    bool ShowAccessRequestGuidance = true)
{
    public bool HasSignedInAccount
    {
        get { return !string.IsNullOrWhiteSpace(SignedInAccount); }
    }

    public bool HasSignOutUrl
    {
        get { return !string.IsNullOrWhiteSpace(SignOutUrl); }
    }
}
