using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.Security;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Extensions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.PageBase;

[RequireRoles(AdminRoleKeys.Operator)]
public abstract class FunctionPageBase(
    RazorComponentRenderer renderer,
    FunctionEndpointInstrumentation? instrumentation = null
) : IFunctionEndpoint
{
    private readonly FunctionEndpointInstrumentation _instrumentation =
        instrumentation ?? new FunctionEndpointInstrumentation(NullLogger<FunctionEndpointInstrumentation>.Instance);

    protected void InstrumentInvoked(string endpointName, string context = "ui")
    {
        _instrumentation.EndpointInvoked(endpointName, context);
    }

    protected void InstrumentCompleted(string endpointName, int statusCode)
    {
        _instrumentation.EndpointCompleted(endpointName, statusCode);
    }

    protected AdminPageMeta CreatePageMeta(
        HttpRequest http,
        string title,
        string activeNav = "schemas",
        bool showServiceNav = true)
    {
        var userContext = http.HttpContext?.RequestServices?.GetService<IUserContext>();
        var signedInUser = userContext is { IsAuthenticated: true }
            ? userContext.DisplayName ?? userContext.Email ?? userContext.UserId
            : EasyAuthPrincipalParser.ResolveDisplayName(http);

        string? signOutUrl = null;
        if (!string.IsNullOrWhiteSpace(signedInUser))
        {
            var authOptions = http.HttpContext?.RequestServices?.GetService<IOptions<AdminAuthOptions>>()?.Value;
            signOutUrl = (authOptions ?? new AdminAuthOptions()).BuildLogoutUrl();
        }

        string? csrfToken = null;
        if (http.HttpContext is { } ctx)
        {
            if (ctx.Items.TryGetValue(AdminCsrfTokenService.TokenItemKey, out var rawToken) &&
                rawToken is string existingToken &&
                !string.IsNullOrWhiteSpace(existingToken))
            {
                csrfToken = existingToken;
            }
            else if (ctx.RequestServices?.GetService<AdminCsrfTokenService>() is { } csrfService)
            {
                var authOpts = ctx.RequestServices.GetService<IOptions<AdminAuthOptions>>()?.Value;
                csrfToken = csrfService.EnsureCookieAndGetToken(ctx, authOpts?.TrustedProxyAddresses);
            }
        }

        return new AdminPageMeta(
            Title: title,
            ActiveNav: activeNav,
            SignedInUser: signedInUser,
            AppVersion: AppVersionProvider.Version,
            SignOutUrl: signOutUrl,
            ShowServiceNav: showServiceNav,
            CsrfToken: csrfToken);
    }

    protected async Task<IActionResult> RenderPageAsync<TComponent, TViewModel>(
        string endpointName,
        TViewModel model,
        int statusCode = StatusCodes.Status200OK)
        where TComponent : IComponent
    {
        var html = await renderer.RenderComponentAsync<TComponent>(new Dictionary<string, object?>
        {
            ["Model"] = model
        });

        _instrumentation.EndpointCompleted(endpointName, statusCode);

        return new ContentResult
        {
            Content = html,
            ContentType = "text/html; charset=utf-8",
            StatusCode = statusCode
        };
    }

    protected static int MapErrorToStatusCode(Error error)
    {
        return error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status422UnprocessableEntity,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.ServiceUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest
        };
    }

    protected static async Task<IFormCollection> ReadFormSafeAsync(
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        if (http.HasFormContentType)
        {
            if (http.HttpContext?.Items.TryGetValue(HttpRequestExtensions.MaxBodySizeItemKey, out var rawMax) == true &&
                rawMax is long maxBytes && maxBytes > 0)
            {
                var formFeature = http.HttpContext.Features.Get<IFormFeature>();
                if (formFeature is null || formFeature.Form is null)
                {
                    var boundedOptions = new FormOptions
                    {
                        MultipartBodyLengthLimit = maxBytes,
                        ValueLengthLimit = (int)Math.Min(maxBytes, int.MaxValue),
                        KeyLengthLimit = 2048
                    };
                    http.HttpContext.Features.Set<IFormFeature>(new FormFeature(http, boundedOptions));
                }
            }

            return await http.ReadFormAsync(cancellationToken);
        }

        return FormCollection.Empty;
    }
}
