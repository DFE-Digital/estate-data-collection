namespace EstateDataCollection.Admin.UI.Models;

public sealed record AdminPageMeta(
    string Title,
    string ActiveNav,
    string? SignedInUser = null,
    string AppVersion = "",
    string? SignOutUrl = null,
    bool ShowServiceNav = true,
    string? CsrfToken = null)
{
    public string DocumentTitle => $"{Title} - Estate Data Collection - Department for Education";

    public bool HasSignedInUser => !string.IsNullOrWhiteSpace(SignedInUser);

    public bool HasSignOutUrl => !string.IsNullOrWhiteSpace(SignOutUrl);

    public bool HasAppVersion => !string.IsNullOrWhiteSpace(AppVersion);

    public bool HasCsrfToken => !string.IsNullOrWhiteSpace(CsrfToken);

    public string SchemasNavLinkCssClass =>
        string.Equals(ActiveNav, "schemas", StringComparison.OrdinalIgnoreCase)
            ? "dfe-service-nav__link dfe-service-nav__link--active"
            : "dfe-service-nav__link";

    public string WorkbenchNavLinkCssClass =>
        string.Equals(ActiveNav, "workbench", StringComparison.OrdinalIgnoreCase)
            ? "dfe-service-nav__link dfe-service-nav__link--active"
            : "dfe-service-nav__link";

    public string StatisticsNavLinkCssClass =>
        string.Equals(ActiveNav, "statistics", StringComparison.OrdinalIgnoreCase)
            ? "dfe-service-nav__link dfe-service-nav__link--active"
            : "dfe-service-nav__link";

    public string SubmissionsNavLinkCssClass =>
        string.Equals(ActiveNav, "submissions", StringComparison.OrdinalIgnoreCase)
            ? "dfe-service-nav__link dfe-service-nav__link--active"
            : "dfe-service-nav__link";

    public string WorkflowsNavLinkCssClass =>
        string.Equals(ActiveNav, "workflows", StringComparison.OrdinalIgnoreCase)
            ? "dfe-service-nav__link dfe-service-nav__link--active"
            : "dfe-service-nav__link";

    public string WorkflowBookmarksNavLinkCssClass =>
        string.Equals(ActiveNav, "bookmarks", StringComparison.OrdinalIgnoreCase)
            ? "dfe-service-nav__link dfe-service-nav__link--active"
            : "dfe-service-nav__link";

    public string AlertsNavLinkCssClass =>
        string.Equals(ActiveNav, "alerts", StringComparison.OrdinalIgnoreCase)
            ? "dfe-service-nav__link dfe-service-nav__link--active"
            : "dfe-service-nav__link";
}
