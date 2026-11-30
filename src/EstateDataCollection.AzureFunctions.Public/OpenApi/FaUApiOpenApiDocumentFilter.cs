using System.Reflection;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Extensions;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace EstateDataCollection.AzureFunctions.Public.OpenApi;

/// <summary>
/// Enriches the generated OpenAPI document for DfE Find and Use an API (FaUAPI) ingestion:
/// - Configures server URLs (`/api` for direct Function host + optional FaUAPI gateway URL)
/// - Orders tags and operations in end-to-end integration workflow order (`Schema Discovery` -&gt; `Submissions` -&gt; `Diagnostics`)
/// - Configures `FaUApiSubscriptionKey` and/or `FaUApiOAuth2` (`client_credentials`) security schemes aligned with <see cref="PublicAuthOptions.Mode"/>
/// - Leaves `[AllowAnonymous]` operations unauthenticated while marking protected endpoints
/// - Populates root and tag `externalDocs` links when `OpenApi:Docs:WikiBaseUrl` is configured
/// - Removes unused `CancellationToken` / `WaitHandle` schemas leaked by Azure Functions method signatures
/// </summary>
public sealed class FaUApiOpenApiDocumentFilter(
    OpenApiDocsOptions docsOptions,
    PublicAuthOptions? authOptions = null
) : IDocumentFilter
{
    public const string SubscriptionKeySchemeId = "FaUApiSubscriptionKey";
    public const string OAuth2SchemeId = "FaUApiOAuth2";

    public void Apply(OpenApiDocument swaggerDoc, DocumentFilterContext context)
    {
        swaggerDoc.Servers ??= [];
        swaggerDoc.Servers.Clear();

        if (!string.IsNullOrWhiteSpace(docsOptions.FaUApiGatewayUrl))
        {
            swaggerDoc.Servers.Add(new OpenApiServer
            {
                Url = docsOptions.FaUApiGatewayUrl.TrimEnd('/'),
                Description = "DfE Find and Use an API (FaUAPI) Gateway"
            });
        }

        swaggerDoc.Servers.Add(new OpenApiServer
        {
            Url = "/api",
            Description = "Azure Functions Public Host"
        });

        var rootWikiUri = OpenApiOverviewLoader.TryBuildWikiUri(docsOptions.WikiBaseUrl);
        if (rootWikiUri is not null)
        {
            swaggerDoc.ExternalDocs = new OpenApiExternalDocs
            {
                Url = rootWikiUri,
                Description = docsOptions.ExternalDocsDescription
            };
        }

        swaggerDoc.Tags = new HashSet<OpenApiTag>
        {
            CreateTag(
                "Schema Discovery",
                "Step 1: Discover active, upcoming, and retired schema contracts before submitting data.",
                "Schema-Discovery",
                "Schema discovery and contract inspection guide"),
            CreateTag(
                "Submissions",
                "Step 2: Create a submission session, upload drafts, check validation readiness, and finalise.",
                "Submissions-Lifecycle",
                "Submission lifecycle, draft merging, and validation guide"),
            CreateTag(
                "Diagnostics",
                "Service health and build version metadata.",
                "Public-API-Health",
                "Health and diagnostics guide")
        };

        var authMode = authOptions?.Mode ?? PublicAuthMode.Disabled;
        var includeSubscriptionKey = authMode != PublicAuthMode.OAuth2;
        var modeEnablesOAuth2 = authMode is PublicAuthMode.OAuth2
            or PublicAuthMode.SubscriptionKeyOrOAuth2
            or PublicAuthMode.OAuth2AndSubscriptionKey;

        var includeOAuth2 = authMode == PublicAuthMode.OAuth2 ||
                            docsOptions.IncludeOAuth2SecurityScheme == true ||
                            (docsOptions.IncludeOAuth2SecurityScheme is null &&
                             (modeEnablesOAuth2 ||
                              !string.IsNullOrWhiteSpace(docsOptions.FaUApiOAuthTokenUrl) ||
                              !string.IsNullOrWhiteSpace(docsOptions.FaUApiOAuthScope)));

        swaggerDoc.Components ??= new OpenApiComponents();
        swaggerDoc.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();

        if (includeSubscriptionKey)
        {
            var headerName = string.IsNullOrWhiteSpace(authOptions?.SubscriptionKeyHeader)
                ? "Ocp-Apim-Subscription-Key"
                : authOptions.SubscriptionKeyHeader.Trim();

            swaggerDoc.Components.SecuritySchemes[SubscriptionKeySchemeId] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                Name = headerName,
                In = ParameterLocation.Header,
                Description = "DfE Find and Use an API (FaUAPI) subscription key identifying the calling surveyor/organisation."
            };
        }

        var scopes = new Dictionary<string, string>();
        if (includeOAuth2)
        {
            var tokenUrl = string.IsNullOrWhiteSpace(docsOptions.FaUApiOAuthTokenUrl)
                ? "https://login.education.gov.uk/oauth2/v2.0/token"
                : docsOptions.FaUApiOAuthTokenUrl.Trim();

            if (!string.IsNullOrWhiteSpace(docsOptions.FaUApiOAuthScope))
            {
                scopes[docsOptions.FaUApiOAuthScope.Trim()] = "Access Estate Data Collection Public API";
            }

            if (authOptions?.RequiredScopes is { Length: > 0 })
            {
                foreach (var scope in authOptions.RequiredScopes.Where(s => !string.IsNullOrWhiteSpace(s)))
                {
                    scopes.TryAdd(scope.Trim(), "Access Estate Data Collection Public API");
                }
            }

            swaggerDoc.Components.SecuritySchemes[OAuth2SchemeId] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Description = "DfE FaUAPI / Microsoft Entra ID OAuth 2.0 Application-flow (client_credentials).",
                Flows = new OpenApiOAuthFlows
                {
                    ClientCredentials = new OpenApiOAuthFlow
                    {
                        TokenUrl = new Uri(tokenUrl),
                        Scopes = scopes
                    }
                }
            };
        }

        if (swaggerDoc.Components.Schemas is not null)
        {
            var leakedKeys = swaggerDoc.Components.Schemas.Keys
                .Where(k =>
                    k.Contains("CancellationToken", StringComparison.Ordinal) ||
                    k.Contains("WaitHandle", StringComparison.Ordinal))
                .ToList();

            foreach (var key in leakedKeys)
            {
                swaggerDoc.Components.Schemas.Remove(key);
            }
        }

        if (swaggerDoc.Paths is null)
        {
            return;
        }

        var anonymousOperations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var operationOrders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var apiDesc in context.ApiDescriptions)
        {
            var operationKey = BuildOperationKey(apiDesc.HttpMethod, apiDesc.RelativePath);
            if (apiDesc.TryGetMethodInfo(out var methodInfo))
            {
                if (FunctionAuthMetadataResolver.IsAllowAnonymous(methodInfo.DeclaringType, methodInfo))
                {
                    anonymousOperations.Add(operationKey);
                }

                var order = methodInfo.GetCustomAttribute<OpenApiOrderAttribute>()?.Order
                            ?? methodInfo.DeclaringType?.GetCustomAttribute<OpenApiOrderAttribute>()?.Order;
                if (order.HasValue)
                {
                    operationOrders[operationKey] = order.Value;
                }
            }
        }

        foreach (var (pathKey, pathItem) in swaggerDoc.Paths)
        {
            if (pathItem.Operations is null)
            {
                continue;
            }

            foreach (var (httpMethod, operation) in pathItem.Operations)
            {
                if (anonymousOperations.Contains(BuildOperationKey(httpMethod.ToString(), pathKey)))
                {
                    operation.Security = [];
                    continue;
                }

                operation.Security ??= [];
                operation.Security.Clear();

                var oAuthRow = CreateSecurityReference(swaggerDoc, OAuth2SchemeId, [.. scopes.Keys]);
                var subscriptionRow = CreateSecurityReference(swaggerDoc, SubscriptionKeySchemeId);
                
                if (authMode == PublicAuthMode.OAuth2)
                {
                    // Standalone OAuth 2.0 Bearer JWT
                    operation.Security.Add(CreateSecurityRequirement(oAuthRow));
                }
                else if (authMode == PublicAuthMode.OAuth2AndSubscriptionKey ||
                         (includeOAuth2 && docsOptions.RequireOAuth2WithSubscriptionKey))
                {
                    // Combined security requirement (AND): Subscription key + OAuth 2.0 Bearer token
                    operation.Security.Add(CreateSecurityRequirement(subscriptionRow, oAuthRow));
                }
                else if (authMode == PublicAuthMode.SubscriptionKeyOrOAuth2)
                {
                    // Dual-mode alternatives (OR): Subscription key OR OAuth 2.0 Bearer token
                    operation.Security.Add(CreateSecurityRequirement(subscriptionRow));
                    operation.Security.Add(CreateSecurityRequirement(oAuthRow));
                }
                else
                {
                    // Legacy / GatewaySubscriptionKey default: SubscriptionKey standalone, with optional combined OAuth2 alternative
                    operation.Security.Add(CreateSecurityRequirement(subscriptionRow));

                    if (includeOAuth2)
                    {
                        operation.Security.Add(CreateSecurityRequirement(subscriptionRow, oAuthRow));
                    }
                }
            }

            if (pathItem.Operations.Count > 1)
            {
                var orderedOps = pathItem.Operations
                    .OrderBy(kvp => operationOrders.GetValueOrDefault(BuildOperationKey(kvp.Key.ToString(), pathKey), int.MaxValue))
                    .ThenBy(kvp => kvp.Key.ToString(), StringComparer.OrdinalIgnoreCase)
                    .ToList();

                pathItem.Operations.Clear();
                foreach (var (method, op) in orderedOps)
                {
                    pathItem.Operations.Add(method, op);
                }
            }
        }

        var orderedPaths = swaggerDoc.Paths
            .OrderBy(kvp =>
            {
                if (kvp.Value.Operations is null || kvp.Value.Operations.Count == 0)
                {
                    return int.MaxValue;
                }

                return kvp.Value.Operations.Min(op =>
                    operationOrders.GetValueOrDefault(BuildOperationKey(op.Key.ToString(), kvp.Key), int.MaxValue));
            })
            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        swaggerDoc.Paths.Clear();
        foreach (var (pathKey, pathItem) in orderedPaths)
        {
            swaggerDoc.Paths.Add(pathKey, pathItem);
        }
    }

    private OpenApiTag CreateTag(string name, string description, string wikiSlug, string wikiDescription)
    {
        var tag = new OpenApiTag
        {
            Name = name,
            Description = description
        };

        var tagWikiUri = OpenApiOverviewLoader.TryBuildWikiUri(docsOptions.WikiBaseUrl, wikiSlug);
        if (tagWikiUri is not null)
        {
            tag.ExternalDocs = new OpenApiExternalDocs
            {
                Url = tagWikiUri,
                Description = wikiDescription
            };
        }

        return tag;
    }

    private static string BuildOperationKey(string? httpMethod, string? relativePath)
    {
        var method = string.IsNullOrWhiteSpace(httpMethod) ? "GET" : httpMethod.Trim();
        var path = "/" + (relativePath ?? string.Empty).TrimStart('/');
        return $"{method}:{path}";
    }

    private static OpenApiSecurityRequirement CreateSecurityRequirement(
        params KeyValuePair<OpenApiSecuritySchemeReference, List<string>>[] items)
    {
        var requirement = new OpenApiSecurityRequirement();
        
        foreach (var keyValuePair in items)
        {
            requirement.Add(keyValuePair);
        }

        return requirement;
    }

    private static KeyValuePair<OpenApiSecuritySchemeReference, List<string>> CreateSecurityReference(
        OpenApiDocument doc, string referenceId, params string[] keys)
    {
        return KeyValuePair.Create(new OpenApiSecuritySchemeReference(referenceId, doc), keys.ToList());
    }
}
