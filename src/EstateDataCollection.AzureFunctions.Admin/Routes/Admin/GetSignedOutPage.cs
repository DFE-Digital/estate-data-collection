using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.PageBase;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Admin;

[AllowAnonymous]
public sealed class GetSignedOutPage(
    RazorComponentRenderer renderer,
    IOptions<AdminAuthOptions>? authOptions = null,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionPageBase(renderer, instrumentation)
{
    public const string EndpointName = "AdminUiSignedOutPage";

    [Function(EndpointName)]
    public async Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, nameof(HttpMethods.Get), Route = AppRoutes.AdminUi.Templates.SignedOut)]
        HttpRequest http,
        CancellationToken cancellationToken)
    {
        InstrumentInvoked(EndpointName, "signed-out");

        var options = authOptions?.Value;
        var signInUrl = options is { Mode: AdminAuthMode.Disabled }
            ? AppRoutes.AdminUi.Dashboard
            : (options ?? new AdminAuthOptions()).BuildLoginUrl(AppRoutes.AdminUi.Dashboard);

        var meta = new AdminPageMeta(
            Title: "Signed out",
            ActiveNav: string.Empty,
            SignedInUser: null,
            AppVersion: AppVersionProvider.Version,
            SignOutUrl: null,
            ShowServiceNav: false);

        var model = new SignedOutViewModel(meta, signInUrl);
        return await RenderPageAsync<SignedOutPage, SignedOutViewModel>(EndpointName, model);
    }
}
