namespace EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;

public sealed record GetSecurityAlertsRequest(
    string? OrgKey = null,
    string? Query = null);
