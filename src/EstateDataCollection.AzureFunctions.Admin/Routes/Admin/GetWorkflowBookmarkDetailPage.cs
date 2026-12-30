using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarkDetail;
using EstateDataCollection.AzureFunctions.Admin.PageBase;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Admin;

public sealed class GetWorkflowBookmarkDetailPage(
    IUseCase<GetWorkflowBookmarkDetailResult, GetWorkflowBookmarkDetailRequest> getWorkflowBookmarkDetailUseCase,
    RazorComponentRenderer renderer,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionPageBase(renderer, instrumentation)
{
    public const string EndpointName = "AdminUiWorkflowBookmarkDetailPage";

    [Function(EndpointName)]
    public async Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, nameof(HttpMethods.Get), Route = AppRoutes.AdminUi.Templates.WorkflowBookmarkDetail)]
        HttpRequest http,
        string pipelineName,
        string correlationKey,
        CancellationToken cancellationToken)
    {
        var decodedPipeline = string.IsNullOrWhiteSpace(pipelineName)
            ? string.Empty
            : Uri.UnescapeDataString(pipelineName).Trim();
        var decodedCorrelationKey = string.IsNullOrWhiteSpace(correlationKey)
            ? string.Empty
            : Uri.UnescapeDataString(correlationKey).Trim();

        InstrumentInvoked(EndpointName, $"{decodedPipeline}/{decodedCorrelationKey}");

        var result = await getWorkflowBookmarkDetailUseCase.ExecuteAsync(
            new GetWorkflowBookmarkDetailRequest(decodedPipeline, decodedCorrelationKey),
            cancellationToken);

        if (result.IsFailure)
        {
            var errMeta = CreatePageMeta(http, AdminUiMessages.WorkflowBookmarksTitle, activeNav: "bookmarks");
            var errModel = new WorkflowBookmarkDetailViewModel(errMeta, Result: null, PageError: result.Error);
            return await RenderPageAsync<WorkflowBookmarkDetailPage, WorkflowBookmarkDetailViewModel>(
                EndpointName,
                errModel,
                MapErrorToStatusCode(result.Error));
        }

        var heading = WorkflowBookmarkDetailViewModel.ResolveHeading(result.Value.Item);
        var meta = CreatePageMeta(http, AdminUiMessages.WorkflowBookmarkDetailTitle(heading), activeNav: "bookmarks");
        var model = new WorkflowBookmarkDetailViewModel(meta, result.Value);
        return await RenderPageAsync<WorkflowBookmarkDetailPage, WorkflowBookmarkDetailViewModel>(EndpointName, model);
    }
}
