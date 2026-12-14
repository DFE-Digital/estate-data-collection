using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.AzureFunctions.Admin.PageBase;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Admin;

public sealed class GetWorkflowsPage(
    IUseCase<GetWorkflowCatalogResult, GetWorkflowCatalogRequest> getWorkflowCatalogUseCase,
    RazorComponentRenderer renderer,
    FunctionEndpointInstrumentation instrumentation
) : FunctionPageBase(renderer, instrumentation ?? throw new ArgumentNullException(nameof(instrumentation)))
{
    public const string EndpointName = "AdminUiWorkflowsPage";

    [Function(EndpointName)]
    public async Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, nameof(HttpMethods.Get), Route = AppRoutes.AdminUi.Templates.Workflows)]
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        var pipelineName = http.Query.TryGetValue("pipelineName", out var rawName) && !string.IsNullOrWhiteSpace(rawName)
            ? rawName.ToString().Trim()
            : http.Query.TryGetValue("pipelineKey", out var rawKey) && !string.IsNullOrWhiteSpace(rawKey)
                ? rawKey.ToString().Trim()
                : null;

        InstrumentInvoked(EndpointName, pipelineName ?? "all");

        var result = await getWorkflowCatalogUseCase.ExecuteAsync(
            new GetWorkflowCatalogRequest(pipelineName),
            cancellationToken);

        var meta = CreatePageMeta(http, AdminUiMessages.WorkflowsTitle, activeNav: "workflows");

        if (result.IsFailure)
        {
            var errModel = new WorkflowsViewModel(meta, Catalog: null, PageError: result.Error);
            return await RenderPageAsync<WorkflowsPage, WorkflowsViewModel>(
                EndpointName,
                errModel,
                MapErrorToStatusCode(result.Error));
        }

        var model = new WorkflowsViewModel(meta, result.Value);
        return await RenderPageAsync<WorkflowsPage, WorkflowsViewModel>(EndpointName, model);
    }
}
