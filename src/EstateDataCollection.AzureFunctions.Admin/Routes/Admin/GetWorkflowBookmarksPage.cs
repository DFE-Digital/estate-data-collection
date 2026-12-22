using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.AzureFunctions.Admin.PageBase;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Domain.Workflow;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Admin;

public sealed class GetWorkflowBookmarksPage(
    IUseCase<GetWorkflowBookmarksResult, GetWorkflowBookmarksRequest> getWorkflowBookmarksUseCase,
    RazorComponentRenderer renderer,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionPageBase(renderer, instrumentation)
{
    public const string EndpointName = "AdminUiWorkflowBookmarksPage";

    [Function(EndpointName)]
    public async Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, nameof(HttpMethods.Get), Route = AppRoutes.AdminUi.Templates.WorkflowBookmarks)]
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        var pipelineName = http.Query.TryGetValue("pipelineName", out var rawPipeline) && !string.IsNullOrWhiteSpace(rawPipeline)
            ? rawPipeline.ToString().Trim()
            : null;

        WorkflowBookmarkStatus? status = null;
        if (http.Query.TryGetValue("status", out var rawStatus) &&
            !string.IsNullOrWhiteSpace(rawStatus) &&
            Enum.TryParse<WorkflowBookmarkStatus>(rawStatus.ToString().Trim(), ignoreCase: true, out var parsedStatus) &&
            Enum.IsDefined(parsedStatus))
        {
            status = parsedStatus;
        }

        var overdueOnly = http.Query.TryGetValue("overdueOnly", out var rawOverdue) &&
                          (string.Equals(rawOverdue.ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(rawOverdue.ToString().Trim(), "1", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(rawOverdue.ToString().Trim(), "on", StringComparison.OrdinalIgnoreCase));

        var query = http.Query.TryGetValue("q", out var rawQuery) && !string.IsNullOrWhiteSpace(rawQuery)
            ? rawQuery.ToString().Trim()
            : null;

        InstrumentInvoked(EndpointName, pipelineName ?? "all");

        var result = await getWorkflowBookmarksUseCase.ExecuteAsync(
            new GetWorkflowBookmarksRequest(pipelineName, status, overdueOnly, query),
            cancellationToken);

        var meta = CreatePageMeta(http, AdminUiMessages.WorkflowBookmarksTitle, activeNav: "bookmarks");

        if (result.IsFailure)
        {
            var errModel = new WorkflowBookmarksViewModel(meta, Result: null, PageError: result.Error);
            return await RenderPageAsync<WorkflowBookmarksPage, WorkflowBookmarksViewModel>(
                EndpointName,
                errModel,
                MapErrorToStatusCode(result.Error));
        }

        var model = new WorkflowBookmarksViewModel(meta, result.Value);
        return await RenderPageAsync<WorkflowBookmarksPage, WorkflowBookmarksViewModel>(EndpointName, model);
    }
}
