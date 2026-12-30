using AwesomeAssertions;
using EstateDataCollection.AzureFunctions.Admin.Middleware;
using EstateDataCollection.AzureFunctions.Admin.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Admin;

public sealed class AdminSecurityHeadersMiddlewareTests
{
    private static AdminSecurityHeadersMiddleware CreateMiddleware(AdminAuthOptions? options = null)
    {
        return new AdminSecurityHeadersMiddleware(
            msOptions.Create(options ?? new AdminAuthOptions { Mode = AdminAuthMode.EasyAuth }),
            NullLogger<AdminSecurityHeadersMiddleware>.Instance);
    }

    [Fact]
    public async Task InvokeHttpAsync_On_Manage_Get_Should_Apply_Ui_Security_Headers_And_Csp()
    {
        var middleware = CreateMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/manage";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
        context.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        context.Response.Headers["Referrer-Policy"].ToString().Should().Be("strict-origin-when-cross-origin");
        context.Response.Headers["Cache-Control"].ToString().Should().Be("no-store, no-cache, must-revalidate");
        context.Response.Headers["Pragma"].ToString().Should().Be("no-cache");
        context.Response.Headers["X-Frame-Options"].ToString().Should().Be("DENY");
        context.Response.Headers["Content-Security-Policy"].ToString()
            .Should().Be(AdminSecurityHeadersMiddleware.BaselineContentSecurityPolicy);
    }

    [Fact]
    public async Task InvokeHttpAsync_On_Api_Get_Should_Apply_NoStore_And_FrameDeny_Without_Ui_Csp()
    {
        var middleware = CreateMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/contracts";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
        context.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        context.Response.Headers["Referrer-Policy"].ToString().Should().Be("strict-origin-when-cross-origin");
        context.Response.Headers["Cache-Control"].ToString().Should().Be("no-store, no-cache, must-revalidate");
        context.Response.Headers["X-Frame-Options"].ToString().Should().Be("DENY");
        context.Response.Headers.ContainsKey("Content-Security-Policy").Should().BeFalse();
    }

    [Fact]
    public async Task InvokeHttpAsync_On_Assets_Get_Should_Not_Disable_Caching()
    {
        var middleware = CreateMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/assets/css/dfe-branding.css";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
        context.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        context.Response.Headers["Referrer-Policy"].ToString().Should().Be("strict-origin-when-cross-origin");
        context.Response.Headers.ContainsKey("Cache-Control").Should().BeFalse();
        context.Response.Headers.ContainsKey("Content-Security-Policy").Should().BeFalse();
    }

    [Fact]
    public async Task InvokeHttpAsync_Manage_Post_With_Matching_Origin_Should_Pass()
    {
        var middleware = CreateMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("admin.edc.education.gov.uk");
        context.Request.Path = "/manage/workbench/verify";
        context.Request.Headers["Origin"] = "https://admin.edc.education.gov.uk";
        context.Request.Headers["Sec-Fetch-Site"] = "same-origin";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeHttpAsync_Manage_Post_With_Matching_Referer_Fallback_Should_Pass()
    {
        var middleware = CreateMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("admin.edc.education.gov.uk");
        context.Request.Path = "/manage/workbench/verify";
        context.Request.Headers["Referer"] = "https://admin.edc.education.gov.uk/manage/workbench";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeHttpAsync_Manage_Post_Behind_TlsTerminatingProxy_With_XForwardedProto_Https_Should_Pass()
    {
        var middleware = CreateMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("admin.edc.education.gov.uk");
        context.Request.Path = "/manage/contracts/promote";
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        context.Request.Headers["Origin"] = "https://admin.edc.education.gov.uk";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
    }

    [Theory]
    [InlineData("https://evil.example", null, null)]
    [InlineData("http://admin.edc.education.gov.uk", null, null)]
    [InlineData("null", null, null)]
    [InlineData(null, "https://evil.example/form", null)]
    [InlineData(null, null, null)]
    [InlineData("https://admin.edc.education.gov.uk", null, "cross-site")]
    public async Task InvokeHttpAsync_Manage_Post_With_CrossOrigin_Or_Missing_Origin_Should_Return_403(
        string? origin,
        string? referer,
        string? secFetchSite)
    {
        var middleware = CreateMiddleware();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("admin.edc.education.gov.uk");
        context.Request.Path = "/manage/contracts/promote";
        context.Response.Body = new MemoryStream();

        if (origin is not null)
        {
            context.Request.Headers["Origin"] = origin;
        }

        if (referer is not null)
        {
            context.Request.Headers["Referer"] = referer;
        }

        if (secFetchSite is not null)
        {
            context.Request.Headers["Sec-Fetch-Site"] = secFetchSite;
        }

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task InvokeHttpAsync_Manage_Post_When_Auth_Disabled_Should_Bypass_Csrf_Check()
    {
        var middleware = CreateMiddleware(new AdminAuthOptions { Mode = AdminAuthMode.Disabled });
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost", 7072);
        context.Request.Path = "/manage/workbench/verify";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
    }
}
