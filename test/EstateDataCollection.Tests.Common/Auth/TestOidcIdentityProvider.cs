using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EstateDataCollection.Tests.Common.Auth;

/// <summary>
/// Ephemeral RSA-2048 OIDC & JWKS test identity provider for exercising real JWT signing,
/// discovery metadata fetching, and signing key rotation without external network calls.
/// </summary>
public sealed class TestOidcIdentityProvider : IDisposable
{
    private readonly List<RsaKeyEntry> _keys = [];
    private readonly Lock _gate = new();
    private readonly JsonWebTokenHandler _tokenHandler = new();

    public string Issuer { get; }
    public string DiscoveryUrl { get; }
    public string JwksUrl { get; }
    public HttpMessageHandler MessageHandler { get; }

    public TestOidcIdentityProvider(
        string issuer = "https://login.microsoftonline.com/9c7d9dd3-840c-4b3f-818e-552865082e16/v2.0",
        string baseUrl = "https://idp.test.local")
    {
        Issuer = issuer.TrimEnd('/');
        var normalizedBase = baseUrl.TrimEnd('/');
        DiscoveryUrl = $"{normalizedBase}/.well-known/openid-configuration";
        JwksUrl = $"{normalizedBase}/.well-known/jwks.json";
        MessageHandler = new OidcTestHttpMessageHandler(this);

        RotateKey("key-1", retainPreviousKeys: false);
    }

    public string ActiveKeyId
    {
        get
        {
            lock (_gate)
            {
                return _keys[^1].SecurityKey.KeyId!;
            }
        }
    }

    public int DiscoveryFetchCount { get; private set; }
    public int JwksFetchCount { get; private set; }

    public string RotateKey(string? keyId = null, bool retainPreviousKeys = true)
    {
        lock (_gate)
        {
            var rsa = RSA.Create(2048);
            var kid = string.IsNullOrWhiteSpace(keyId) ? $"key-{_keys.Count + 1}" : keyId;
            var securityKey = new RsaSecurityKey(rsa) { KeyId = kid };

            if (!retainPreviousKeys)
            {
                foreach (var old in _keys)
                {
                    old.Rsa.Dispose();
                }

                _keys.Clear();
            }

            _keys.Add(new RsaKeyEntry(rsa, securityKey));
            return kid;
        }
    }

    public string IssueToken(
        string? audience = "api://edc-public",
        string? issuer = null,
        IEnumerable<Claim>? claims = null,
        DateTime? expires = null,
        DateTime? notBefore = null,
        RsaSecurityKey? overrideSigningKey = null)
    {
        RsaSecurityKey signingKey;
        lock (_gate)
        {
            signingKey = overrideSigningKey ?? _keys[^1].SecurityKey;
        }

        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer ?? Issuer,
            Audience = audience,
            NotBefore = notBefore ?? now.AddMinutes(-1),
            Expires = expires ?? now.AddMinutes(30),
            IssuedAt = now,
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256),
            Claims = BuildClaimsDictionary(claims)
        };

        return _tokenHandler.CreateToken(descriptor);
    }

    public static RsaSecurityKey CreateUntrustedSigningKey(string keyId = "untrusted-key")
    {
        var rsa = RSA.Create(2048);
        return new RsaSecurityKey(rsa) { KeyId = keyId };
    }

    private static Dictionary<string, object> BuildClaimsDictionary(IEnumerable<Claim>? claims)
    {
        var dict = new Dictionary<string, object>(StringComparer.Ordinal);
        if (claims is null)
        {
            return dict;
        }

        foreach (var group in claims.GroupBy(c => c.Type, StringComparer.Ordinal))
        {
            var values = group.Select(c => c.Value).ToArray();
            dict[group.Key] = values.Length == 1 ? values[0] : values;
        }

        return dict;
    }

    private string BuildDiscoveryJson()
    {
        return JsonSerializer.Serialize(new
        {
            issuer = Issuer,
            jwks_uri = JwksUrl
        });
    }

    private string BuildJwksJson()
    {
        lock (_gate)
        {
            var exportedKeys = _keys.Select(entry =>
            {
                var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(entry.SecurityKey);
                return new
                {
                    kty = jwk.Kty,
                    use = "sig",
                    kid = jwk.Kid,
                    alg = SecurityAlgorithms.RsaSha256,
                    n = jwk.N,
                    e = jwk.E
                };
            }).ToArray();

            return JsonSerializer.Serialize(new { keys = exportedKeys });
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var entry in _keys)
            {
                entry.Rsa.Dispose();
            }

            _keys.Clear();
        }
    }

    private sealed record RsaKeyEntry(RSA Rsa, RsaSecurityKey SecurityKey);

    private sealed class OidcTestHttpMessageHandler(TestOidcIdentityProvider owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri?.ToString();
            if (string.Equals(uri, owner.DiscoveryUrl, StringComparison.OrdinalIgnoreCase))
            {
                owner.DiscoveryFetchCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(owner.BuildDiscoveryJson(), Encoding.UTF8, "application/json")
                });
            }

            if (string.Equals(uri, owner.JwksUrl, StringComparison.OrdinalIgnoreCase))
            {
                owner.JwksFetchCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(owner.BuildJwksJson(), Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
