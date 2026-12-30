using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Schemas.SignOffSchema;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Api;

/// <summary>
/// Explicitly signs off an Unvalidated schema version (warnings-only) so it transitions to Validated and can be scheduled.
/// Route: PATCH /api/contracts/{schemaName}/versions/{version:int}/signoff
/// </summary>
[RequireRoles(AdminRoleKeys.Automation)]
public sealed class PatchSignOffSchemaEndpoint(
    IUseCase<SignOffSchemaResult, SignOffSchemaRequest> signOffUseCase,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionEndpointBase(instrumentation)
{
    public const string EndpointName = "SignOffSchema";

    [Function(EndpointName)]
    public Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Function, nameof(HttpMethods.Patch),
            Route = AppRoutes.AdminApi.Templates.SignOffSchema)]
        HttpRequest http,
        string schemaName,
        int version,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(
            EndpointName,
            signOffUseCase,
            () => BindAsync(http, schemaName, version, cancellationToken),
            StatusCodes.Status200OK,
            context: $"{schemaName} v{version}",
            cancellationToken: cancellationToken);
    }

    private static async Task<Result<SignOffSchemaRequest>> BindAsync(
        HttpRequest http,
        string schemaName,
        int version,
        CancellationToken cancellationToken)
    {
        // Security (M-02): Derive sign-off identity from authenticated Entra principal when present
        // so automation callers cannot forge arbitrary SignedOffBy attribution in audit metadata.
        var userContext = http.HttpContext?.RequestServices?.GetService<IUserContext>();
        var authenticatedIdentity = userContext is { IsAuthenticated: true }
            ? !string.IsNullOrWhiteSpace(userContext.Email) ? userContext.Email.Trim()
                : !string.IsNullOrWhiteSpace(userContext.DisplayName) ? userContext.DisplayName.Trim()
                : !string.IsNullOrWhiteSpace(userContext.UserId) ? userContext.UserId.Trim()
                : null
            : null;

        var rawBody = await http.ReadRequestBodyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return new SignOffSchemaRequest(schemaName, version, authenticatedIdentity ?? string.Empty);
        }

        var dtoResult = DeserialiseJson<SignOffSchemaBodyDto>(rawBody, ErrorMessages.InvalidSignOffRequestBody);
        if (dtoResult.IsFailure)
        {
            return dtoResult.Error;
        }

        return new SignOffSchemaRequest(schemaName, version, authenticatedIdentity ?? dtoResult.Value.SignedOffBy ?? string.Empty);
    }
}
