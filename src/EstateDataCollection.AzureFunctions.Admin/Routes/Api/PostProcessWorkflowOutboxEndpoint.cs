using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Workflow.ProcessWorkflowOutbox;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Api;

/// <summary>
/// Admin Automation endpoint that replays pending durable workflow outbox entries
/// (<c>SubmissionFinalisedEvent</c>, <c>FilePromotedEvent</c>, <c>IdentifierIndexUpsert</c>).
/// Route: POST /api/workflows/outbox/process
/// </summary>
[RequireRoles(AdminRoleKeys.Automation)]
public sealed class PostProcessWorkflowOutboxEndpoint(
    IUseCase<ProcessWorkflowOutboxResult, ProcessWorkflowOutboxRequest> useCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "ProcessWorkflowOutbox";

    [Function(EndpointName)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Post), Route = AppRoutes.AdminApi.Templates.ProcessWorkflowOutbox)]
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        var maxItems = int.TryParse(http.Query["maxItems"].ToString(), out var parsed) && parsed > 0
            ? parsed
            : 100;

        return ExecuteAsync(
            EndpointName,
            useCase,
            () => Task.FromResult(Result<ProcessWorkflowOutboxRequest>.Success(new ProcessWorkflowOutboxRequest(maxItems))),
            StatusCodes.Status200OK,
            context: "workflow-outbox-process",
            cancellationToken: cancellationToken);
    }
}
