using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Common.Security;

/// <summary>
/// Default scoped implementation of <see cref="IActorContext"/> populated per HTTP invocation
/// by the Public API authentication/actor middleware.
/// </summary>
public sealed class ActorContext : IActorContext
{
    private Dictionary<string, string> _metadata = new(StringComparer.Ordinal);
    private string[] _roles = [];
    private string[] _scopes = [];

    public bool IsAuthenticated { get; private set; }
    public string? ActorId { get; private set; }
    public string? ActorName { get; private set; }
    public string? SubscriptionId { get; private set; }
    public string? SubscriptionName { get; private set; }
    public string AuthenticationType { get; private set; } = "Anonymous";
    public ActorEnvelope? ActorEnvelope { get; private set; }
    public string? OrganisationKey => ActorEnvelope?.OrgKey;
    public ActorType ActorType => ActorEnvelope?.ActorType ?? ActorPolicy?.ActorType ?? ActorType.Unknown;
    public IActorPolicy? ActorPolicy { get; private set; }
    public string? AuthProvider => _metadata.TryGetValue("authProvider", out var provider) && !string.IsNullOrWhiteSpace(provider)
        ? provider
        : _metadata.TryGetValue("authMechanic", out var mechanic) && !string.IsNullOrWhiteSpace(mechanic)
            ? mechanic
            : null;

    public IReadOnlyList<string> Roles
    {
        get { return _roles; }
    }

    public IReadOnlyList<string> Scopes
    {
        get { return _scopes; }
    }

    public IReadOnlyDictionary<string, string> Metadata
    {
        get { return _metadata; }
    }

    public string? AuditActorDisplay
    {
        get
        {
            if (!IsAuthenticated)
            {
                return null;
            }

            var displayName = !string.IsNullOrWhiteSpace(ActorName)
                ? ActorName
                : ActorEnvelope?.DisplayName;

            if (!string.IsNullOrWhiteSpace(displayName) &&
                !string.IsNullOrWhiteSpace(ActorId) &&
                !string.Equals(displayName, ActorId, StringComparison.Ordinal))
            {
                return $"{displayName} ({ActorId})";
            }

            return !string.IsNullOrWhiteSpace(displayName)
                ? displayName
                : ActorId;
        }
    }

    public void SetActor(
        string actorId,
        string authenticationType,
        string? actorName = null,
        string? subscriptionId = null,
        string? subscriptionName = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        IEnumerable<string>? roles = null,
        IEnumerable<string>? scopes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        ArgumentException.ThrowIfNullOrWhiteSpace(authenticationType);

        IsAuthenticated = true;
        ActorId = actorId.Trim();
        AuthenticationType = authenticationType.Trim();
        ActorName = string.IsNullOrWhiteSpace(actorName) ? null : actorName.Trim();
        SubscriptionId = string.IsNullOrWhiteSpace(subscriptionId) ? null : subscriptionId.Trim();
        SubscriptionName = string.IsNullOrWhiteSpace(subscriptionName) ? null : subscriptionName.Trim();
        _roles = roles is null
            ? []
            : roles
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        _scopes = scopes is null
            ? []
            : scopes
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();
        _metadata = metadata is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(metadata, StringComparer.Ordinal);
    }

    public void SetActorEnvelope(ActorEnvelope? envelope)
    {
        ActorEnvelope = envelope;
    }

    public void SetActorPolicy(IActorPolicy? policy)
    {
        ActorPolicy = policy;
    }

    public void Reset()
    {
        IsAuthenticated = false;
        ActorId = null;
        ActorName = null;
        SubscriptionId = null;
        SubscriptionName = null;
        AuthenticationType = "Anonymous";
        ActorEnvelope = null;
        ActorPolicy = null;
        _roles = [];
        _scopes = [];
        _metadata = new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
