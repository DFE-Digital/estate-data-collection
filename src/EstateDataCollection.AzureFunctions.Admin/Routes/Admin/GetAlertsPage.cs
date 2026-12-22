using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;
using EstateDataCollection.AzureFunctions.Admin.PageBase;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Admin;

public sealed class GetAlertsPage(
    IUseCase<GetSecurityAlertsResult, GetSecurityAlertsRequest> getSecurityAlertsUseCase,
    RazorComponentRenderer renderer,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionPageBase(renderer, instrumentation)
{
    public const string EndpointName = "AdminUiAlertsPage";

    [Function(EndpointName)]
    public async Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, nameof(HttpMethods.Get), Route = AppRoutes.AdminUi.Templates.Alerts)]
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        var orgKey = http.Query.TryGetValue("orgKey", out var rawOrg) && !string.IsNullOrWhiteSpace(rawOrg)
            ? rawOrg.ToString().Trim()
            : null;

        var query = http.Query.TryGetValue("q", out var rawQuery) && !string.IsNullOrWhiteSpace(rawQuery)
            ? rawQuery.ToString().Trim()
            : null;

        InstrumentInvoked(EndpointName, orgKey ?? "all");

        var result = await getSecurityAlertsUseCase.ExecuteAsync(
            new GetSecurityAlertsRequest(orgKey, query),
            cancellationToken);

        var title = string.IsNullOrWhiteSpace(orgKey)
            ? AdminUiMessages.AlertsTitle
            : AdminUiMessages.AlertOrganisationTitle(orgKey);
        var meta = CreatePageMeta(http, title, activeNav: "alerts");

        if (result.IsFailure)
        {
            var errModel = new AlertsViewModel(meta, Result: null, PageError: result.Error);
            return await RenderPageAsync<AlertsPage, AlertsViewModel>(
                EndpointName,
                errModel,
                MapErrorToStatusCode(result.Error));
        }

        var model = new AlertsViewModel(meta, result.Value);
        return await RenderPageAsync<AlertsPage, AlertsViewModel>(EndpointName, model);
    }
}
