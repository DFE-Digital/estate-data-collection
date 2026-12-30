using System.Security.Cryptography;
using System.Text;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.Common.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Security;

/// <summary>
/// Stateless HMAC-SHA256 double-submit anti-forgery token service for Admin <c>/manage/*</c> HTML forms.
/// Issues an <c>HttpOnly; SameSite=Strict</c> cookie containing a random nonce on GET/HEAD requests,
/// renders a matching HMAC-signed token in hidden <c>__RequestVerificationToken</c> form inputs,
/// and verifies both in constant time on state-changing POST requests.
/// </summary>
public sealed class AdminCsrfTokenService(IOptions<AdminAuthOptions>? options = null)
{
    public const string FormFieldName = "__RequestVerificationToken";
    public const string HeaderName = "X-CSRF-Token";
    public const string TokenItemKey = "Edc.Admin.CsrfToken";
    public const string SecureCookieName = "__Host-EdcCsrf";
    public const string PlainCookieName = "EdcCsrf";

    private readonly byte[] _signingKey = DeriveSigningKey(options?.Value?.AntiForgeryKey);

    public string EnsureCookieAndGetToken(HttpContext httpContext, IReadOnlyList<string>? trustedProxies = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (httpContext.Items.TryGetValue(TokenItemKey, out var existingObj) &&
            existingObj is string existingToken &&
            !string.IsNullOrWhiteSpace(existingToken))
        {
            return existingToken;
        }

        var isHttps = ForwardedProtoResolver.IsEffectiveHttps(httpContext.Request, trustedProxies);
        var cookieName = isHttps ? SecureCookieName : PlainCookieName;
        var nonce = TryReadNonceFromCookies(httpContext.Request.Cookies);

        if (string.IsNullOrWhiteSpace(nonce))
        {
            nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');

            httpContext.Response.Cookies.Append(
                cookieName,
                nonce,
                new CookieOptions
                {
                    HttpOnly = true,
                    IsEssential = true,
                    Path = "/",
                    SameSite = SameSiteMode.Strict,
                    Secure = isHttps
                });
        }

        var token = ComputeSignedToken(nonce);
        httpContext.Items[TokenItemKey] = token;
        return token;
    }

    public async Task<(bool IsValid, bool TokenOrCookiePresent, string FailureReason)> ValidateRequestAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var cookieNonce = TryReadNonceFromCookies(httpContext.Request.Cookies);
        var submittedToken = await TryReadSubmittedTokenAsync(httpContext.Request, cancellationToken);

        var hasCookie = !string.IsNullOrWhiteSpace(cookieNonce);
        var hasSubmitted = !string.IsNullOrWhiteSpace(submittedToken);

        if (!hasCookie && !hasSubmitted)
        {
            return (false, false, "Anti-forgery cookie and request verification token are missing.");
        }

        if (!hasCookie)
        {
            return (false, true, "Anti-forgery cookie is missing.");
        }

        if (!hasSubmitted)
        {
            return (false, true, $"Anti-forgery token ({FormFieldName} or {HeaderName}) is missing.");
        }

        var expectedToken = ComputeSignedToken(cookieNonce!);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        var actualBytes = Encoding.UTF8.GetBytes(submittedToken!.Trim());

        if (expectedBytes.Length != actualBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            return (false, true, "Anti-forgery token does not match the session cookie.");
        }

        return (true, true, string.Empty);
    }

    public string ComputeSignedToken(string nonce)
    {
        var nonceBytes = Encoding.UTF8.GetBytes(nonce);
        var mac = HMACSHA256.HashData(_signingKey, nonceBytes);
        var macEncoded = Convert.ToBase64String(mac)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        return $"{nonce}.{macEncoded}";
    }

    private static string? TryReadNonceFromCookies(IRequestCookieCollection cookies)
    {
        if (cookies.TryGetValue(SecureCookieName, out var secureVal) && !string.IsNullOrWhiteSpace(secureVal))
        {
            return secureVal.Trim();
        }

        if (cookies.TryGetValue(PlainCookieName, out var plainVal) && !string.IsNullOrWhiteSpace(plainVal))
        {
            return plainVal.Trim();
        }

        return null;
    }

    private static async Task<string?> TryReadSubmittedTokenAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Headers.TryGetValue(HeaderName, out var headerValues))
        {
            var headerToken = headerValues.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(headerToken))
            {
                return headerToken;
            }
        }

        if (request.HasFormContentType)
        {
            request.EnableBuffering();
            var form = await request.ReadFormAsync(cancellationToken);
            if (request.Body.CanSeek)
            {
                request.Body.Position = 0;
            }

            if (form.TryGetValue(FormFieldName, out var formValues))
            {
                var formToken = formValues.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(formToken))
                {
                    return formToken;
                }
            }
        }

        return null;
    }

    private static byte[] DeriveSigningKey(string? configuredKey)
    {
        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey.Trim()));
        }

        return RandomNumberGenerator.GetBytes(32);
    }
}
