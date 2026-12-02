namespace EstateDataCollection.AzureFunctions.Public.Options;

/// <summary>
/// Supported authentication enforcement modes for the Public Functions host.
/// </summary>
public enum PublicAuthMode
{
    /// <summary>
    /// Disables worker-level authentication enforcement. Permitted only in Development and Testing environments.
    /// </summary>
    Disabled = 0,

    /// <summary>
    /// Relies on DfE FaUAPI / APIM subscription key validation, Function Key injection, and forwarded APIM headers.
    /// </summary>
    GatewaySubscriptionKey = 1,

    /// <summary>
    /// Requires in-worker OAuth 2.0 Bearer JWT validation and ignores raw subscription keys and X-FaUAPI-* headers.
    /// </summary>
    OAuth2 = 2,

    /// <summary>
    /// Accepts either FaUAPI subscription keys/gateway headers or a validated OAuth 2.0 Bearer JWT, prioritising OAuth 2.0.
    /// </summary>
    SubscriptionKeyOrOAuth2 = 3,

    /// <summary>
    /// Requires both a validated OAuth 2.0 Bearer JWT and FaUAPI gateway subscription credentials.
    /// </summary>
    OAuth2AndSubscriptionKey = 4
}
