using System.Net;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.Common.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using msOptions = Microsoft.Extensions.Options.Options;
using Xunit;

namespace EstateDataCollection.Tests.Unit.AdminUi;

public sealed class AuthUxPagesRenderingTests
{
    private static RazorComponentRenderer CreateRenderer()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new RazorComponentRenderer(services, NullLoggerFactory.Instance);
    }

    [Fact]
    public async Task DashboardPage_With_SignedInUser_And_SignOutUrl_Should_Render_Header_SignOut_Link()
    {
        var renderer = CreateRenderer();
        var meta = new AdminPageMeta(
            Title: "Schema Contracts & Lifecycle",
            ActiveNav: "schemas",
            SignedInUser: "jane.doe@education.gov.uk",
            AppVersion: "2026.11.1",
            SignOutUrl: "/.auth/logout?post_logout_redirect_uri=%2Fmanage%2Fsigned-out");

        var html = await renderer.RenderComponentAsync<DashboardPage>(new Dictionary<string, object?>
        {
            ["Model"] = new DashboardViewModel(meta, [])
        });

        var decoded = WebUtility.HtmlDecode(html);
        decoded.Should().Contain("jane.doe@education.gov.uk");
        decoded.Should().Contain("Sign out");
        decoded.Should().Contain("href=\"/.auth/logout?post_logout_redirect_uri=%2Fmanage%2Fsigned-out\"");
        decoded.Should().Contain("class=\"dfe-service-nav\"");
    }

    [Fact]
    public async Task SignedOutPage_Should_Render_Confirmation_SignIn_Button_And_Hide_ServiceNav()
    {
        var renderer = CreateRenderer();
        var meta = new AdminPageMeta(
            Title: "Signed out",
            ActiveNav: string.Empty,
            SignedInUser: null,
            AppVersion: "2026.11.1",
            SignOutUrl: null,
            ShowServiceNav: false);

        var html = await renderer.RenderComponentAsync<SignedOutPage>(new Dictionary<string, object?>
        {
            ["Model"] = new SignedOutViewModel(meta, "/.auth/login/aad?post_login_redirect_uri=%2Fmanage")
        });

        var decoded = WebUtility.HtmlDecode(html);
        decoded.Should().Contain("You have signed out");
        decoded.Should().Contain("Sign in with DfE account");
        decoded.Should().Contain("href=\"/.auth/login/aad?post_login_redirect_uri=%2Fmanage\"");
        decoded.Should().NotContain("class=\"dfe-service-nav\"");
        decoded.Should().NotContain("dfe-header__sign-out");
    }

    [Fact]
    public async Task AccessDeniedPage_Should_Render_Heading_Reason_Account_Guidance_And_SignOut_Button()
    {
        var renderer = CreateRenderer();
        var signOutUrl = "/.auth/logout?post_logout_redirect_uri=%2Fmanage%2Fsigned-out";
        var meta = new AdminPageMeta(
            Title: "Access denied",
            ActiveNav: string.Empty,
            SignedInUser: "no.role@education.gov.uk",
            AppVersion: "2026.11.1",
            SignOutUrl: signOutUrl,
            ShowServiceNav: false);

        var html = await renderer.RenderComponentAsync<AccessDeniedPage>(new Dictionary<string, object?>
        {
            ["Model"] = new AccessDeniedViewModel(
                Page: meta,
                Heading: "You do not have permission to access this service",
                ReasonSummary: "Your Microsoft Entra ID account does not hold the required Estate Data Collection administrator role.",
                SignedInAccount: "no.role@education.gov.uk",
                SignOutUrl: signOutUrl)
        });

        var decoded = WebUtility.HtmlDecode(html);
        decoded.Should().Contain("You do not have permission to access this service");
        decoded.Should().Contain("does not hold the required Estate Data Collection administrator role");
        decoded.Should().Contain("You are currently signed in as");
        decoded.Should().Contain("no.role@education.gov.uk");
        decoded.Should().Contain("Sign out and switch account");
        decoded.Should().Contain($"href=\"{signOutUrl}\"");
        decoded.Should().NotContain("class=\"dfe-service-nav\"");
    }

    [Fact]
    public async Task GetSignedOutPage_When_EasyAuth_Enabled_Should_Link_To_Entra_Login()
    {
        var renderer = CreateRenderer();
        var endpoint = new GetSignedOutPage(
            renderer,
            msOptions.Create(new AdminAuthOptions { Mode = AdminAuthMode.EasyAuth }));

        var context = new DefaultHttpContext();
        var result = await endpoint.HandleAsync(context.Request, CancellationToken.None);

        var content = result.Should().BeOfType<ContentResult>().Subject;
        content.StatusCode.Should().Be(StatusCodes.Status200OK);
        content.ContentType.Should().Be("text/html; charset=utf-8");
        content.Content.Should().Contain("You have signed out");
        content.Content.Should().Contain("/.auth/login/aad?post_login_redirect_uri=%2Fmanage");
    }

    [Fact]
    public async Task GetSignedOutPage_When_Auth_Disabled_Should_Link_Directly_To_Dashboard()
    {
        var renderer = CreateRenderer();
        var endpoint = new GetSignedOutPage(
            renderer,
            msOptions.Create(new AdminAuthOptions { Mode = AdminAuthMode.Disabled }));

        var context = new DefaultHttpContext();
        var result = await endpoint.HandleAsync(context.Request, CancellationToken.None);

        var content = result.Should().BeOfType<ContentResult>().Subject;
        content.StatusCode.Should().Be(StatusCodes.Status200OK);
        content.Content.Should().Contain($"href=\"{AppRoutes.AdminUi.Dashboard}\"");
    }
}
