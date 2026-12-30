using EstateDataCollection.Application;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.AzureFunctions.Public.Middleware;
using EstateDataCollection.AzureFunctions.Public.OpenApi;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.Common.Web;
using EstateDataCollection.Common.Web.Middleware;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Web.Security.Interfaces;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Monitoring;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

// Defense-in-depth ReDoS guard for all .NET Regex evaluations (including JsonSchema.Net pattern checks).
AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromMilliseconds(250));

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();
builder.UseMiddleware<PublicSecurityHeadersMiddleware>();
builder.UseMiddleware<RateLimitingMiddleware>();
builder.UseFunctionsMiddleware();
builder.UseMiddleware<JwtAuthMiddleware>();
builder.UseMiddleware<ActorContextMiddleware>();

builder.Services.AddLogging(builder.Configuration, builder.Logging);
builder.Services.AddFunctions(typeof(Program).Assembly);
builder.Services.TryAddSingleton<IJwtAuthPolicy, PublicJwtAuthPolicy>();
builder.Services.AddPublicActorIdentityProviders();
builder.Services.AddPublicOpenApiDocs(builder.Configuration);
builder.Services.AddApplication();
builder.Services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>();
builder.Services.AddDomain();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddPublicFileStorage(builder.Configuration);
builder.Services.AddMonitoring(
    builder.Configuration,
    builder.Logging,
    new MonitoringOptions { ServiceName = "estate-data-collection-public" });

var app = builder.Build();
app.Run();
