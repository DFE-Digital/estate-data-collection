using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Options;

/// <summary>
/// Startup validator ensuring interactive Scalar docs and OpenAPI settings stay hardened in Production.
/// </summary>
public sealed class OpenApiDocsOptionsValidator(
    IHostEnvironment? hostEnvironment = null
) : IValidateOptions<OpenApiDocsOptions>
{
    public ValidateOptionsResult Validate(string? name, OpenApiDocsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var isLocal = hostEnvironment is not null &&
                      (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));
        var isProduction = hostEnvironment?.IsProduction() ?? true;

        if (isProduction && options.EnableScalarUi == true)
        {
            errors.Add("OpenApi:Docs:EnableScalarUi cannot be true in Production.");
        }

        if (!string.Equals(options.SpecVersion, "3.0", StringComparison.Ordinal) &&
            !string.Equals(options.SpecVersion, "3.1", StringComparison.Ordinal))
        {
            errors.Add("OpenApi:Docs:SpecVersion must be '3.0' or '3.1'.");
        }

        ValidateOptionalUri(options.FaUApiGatewayUrl, "OpenApi:Docs:FaUApiGatewayUrl", requireHttps: !isLocal, errors);
        ValidateOptionalUri(options.FaUApiOAuthTokenUrl, "OpenApi:Docs:FaUApiOAuthTokenUrl", requireHttps: !isLocal, errors);
        ValidateOptionalUri(options.WikiBaseUrl, "OpenApi:Docs:WikiBaseUrl", requireHttps: false, errors);

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }

    private static void ValidateOptionalUri(
        string? rawValue,
        string settingName,
        bool requireHttps,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return;
        }

        if (!Uri.TryCreate(rawValue.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            errors.Add($"{settingName} must be a valid HTTP/HTTPS absolute URI.");
            return;
        }

        if (requireHttps && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{settingName} must use HTTPS in non-Development environments.");
        }
    }
}
