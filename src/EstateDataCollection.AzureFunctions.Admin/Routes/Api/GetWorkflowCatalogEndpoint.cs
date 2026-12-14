using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Api;

/// <summary>
/// Introspection endpoint returning all registered workflow pipelines, ordered step bindings,
/// workflow step activation defaults, validation/quality engines with live status, and schema overrides.
/// Route: GET /api/workflows
/// </summary>
[RequireRoles(AdminRoleKeys.Automation)]
public sealed class GetWorkflowCatalogEndpoint(
    IUseCase<GetWorkflowCatalogResult, GetWorkflowCatalogRequest> getWorkflowCatalogUseCase,
    FunctionEndpointInstrumentation instrumentation
) : FunctionEndpointBase(instrumentation ?? throw new ArgumentNullException(nameof(instrumentation)))
{
    public const string EndpointName = "GetWorkflowCatalog";

    [Function(EndpointName)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Get),
            Route = AppRoutes.AdminApi.Templates.Workflows)]
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        var pipelineName = http.Query.TryGetValue("pipelineName", out var rawName) && !string.IsNullOrWhiteSpace(rawName)
            ? rawName.ToString().Trim()
            : http.Query.TryGetValue("pipelineKey", out var rawKey) && !string.IsNullOrWhiteSpace(rawKey)
                ? rawKey.ToString().Trim()
                : null;

        return ExecuteAsync(
            EndpointName,
            getWorkflowCatalogUseCase,
            () => Task.FromResult(Result<GetWorkflowCatalogRequest>.Success(new GetWorkflowCatalogRequest(pipelineName))),
            StatusCodes.Status200OK,
            cancellationToken: cancellationToken);
    }
}
