using AwesomeAssertions;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Routes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using Scalar.Azure.Functions;
using msOptions = Microsoft.Extensions.Options.Options;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Public;

public sealed class OpenApiDocsOptionsValidatorTests
{
    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void Validate_In_Production_Should_Fail_When_EnableScalarUi_True()
    {
        var validator = new OpenApiDocsOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new OpenApiDocsOptions { EnableScalarUi = true });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("EnableScalarUi");
    }

    [Fact]
    public void Validate_In_Production_Should_Fail_When_OAuthTokenUrl_Uses_Http()
    {
        var validator = new OpenApiDocsOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new OpenApiDocsOptions
        {
            EnableScalarUi = false,
            FaUApiOAuthTokenUrl = "http://login.education.gov.uk/oauth2/token"
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("HTTPS");
    }

    [Fact]
    public void Validate_In_Production_With_ScalarDisabled_Should_Succeed()
    {
        var validator = new OpenApiDocsOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new OpenApiDocsOptions
        {
            EnableScalarUi = false,
            FaUApiGatewayUrl = "https://api.education.gov.uk/estate-data-collection/v1"
        });

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("Staging", false)]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    public async Task GetScalarDocsEndpoint_When_Unconfigured_Should_Only_Serve_In_Development(
        string environmentName,
        bool expectedServed)
    {
        var scalar = Substitute.For<IScalarApiReference>();
        scalar.HandleAsync(Arg.Any<HttpContext>(), Arg.Any<Action<ScalarOptions, HttpContext>?>())
            .Returns(callInfo =>
            {
                callInfo.ArgAt<HttpContext>(0).Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            });

        var endpoint = new GetScalarDocsEndpoint(
            scalar,
            msOptions.Create(new OpenApiDocsOptions { EnableScalarUi = null }),
            new TestHostEnvironment(environmentName));

        var context = new DefaultHttpContext();
        await endpoint.HandleAsync(context.Request, null);

        if (expectedServed)
        {
            await scalar.Received(1).HandleAsync(context, Arg.Any<Action<ScalarOptions, HttpContext>?>());
            context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        }
        else
        {
            await scalar.DidNotReceive().HandleAsync(Arg.Any<HttpContext>(), Arg.Any<Action<ScalarOptions, HttpContext>?>());
            context.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        }
    }
}
