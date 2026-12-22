using System.Security.Claims;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.Security.Requirements;
using EstateDataCollection.Application.Security.Resolvers;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Security.Identity;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Security;

public sealed class ActorIdentityAndPolicyTests
{
    private sealed class CustomExternalIdentityProvider : IActorIdentityProvider
    {
        public int Priority => 5;
        public string ProviderName => "CustomExternalIdp";
        public bool IsEnabledForMode(PublicAuthMode mode) => true;

        public ActorIdentityMatch? TryResolve(HttpContext httpContext, PublicAuthOptions options, IHostEnvironment? hostEnvironment = null)
        {
            if (!httpContext.Request.Headers.TryGetValue("X-External-Actor", out var actorId) ||
                string.IsNullOrWhiteSpace(actorId))
            {
                return null;
            }

            return new ActorIdentityMatch(
                ProviderName: ProviderName,
                AuthMechanic: "ExternalToken",
                AuthenticationType: "CustomExternal",
                ActorId: actorId.ToString().Trim(),
                ActorName: "External Caller",
                OrganisationId: "ext-org-42",
                ActorTypeHint: "Surveyor");
        }
    }

    private sealed class HighPriorityTestPolicy : ActorPolicyBase
    {
        public override int Priority => 10;
        public override ActorType ActorType => ActorType.Surveyor;
        public override string PolicyName => "custom-high-priority";

        public override bool IsMatch(IActorContext actor) =>
            actor.IsAuthenticated && actor.Roles.Contains("EDC.ElevatedSurveyor", StringComparer.OrdinalIgnoreCase);

        protected override Task<Result> AuthoriseResourceAsync(
            IActorContext actor,
            SecurityResource resource,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success());
    }

    [Fact]
    public void CompositeActorIdentityResolver_Should_Support_Multiple_Auth_Providers_Priority_And_Dual_Mode()
    {
        var resolver = new CompositeActorIdentityResolver(
        [
            new FaUApiSubscriptionKeyIdentityProvider(),
            new OAuth2ActorIdentityProvider(),
            new CustomExternalIdentityProvider()
        ]);

        // 1. Custom higher-priority provider (Priority 5) wins over OAuth2 (10) & FaUAPI (20)
        var customHttp = new DefaultHttpContext();
        customHttp.Request.Headers["X-External-Actor"] = "ext-user-1";
        customHttp.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-1";

        var customActor = resolver.Resolve(customHttp, new PublicAuthOptions { Mode = PublicAuthMode.SubscriptionKeyOrOAuth2 });
        customActor.IsAuthenticated.Should().BeTrue();
        customActor.AuthProvider.Should().Be("CustomExternalIdp");
        customActor.ActorId.Should().Be("ext-user-1");
        customActor.Metadata["authProviders"].Should().Be("CustomExternalIdp,FaUApiSubscriptionKey");
        customActor.Metadata["organisationId"].Should().Be("ext-org-42");

        // 2. OAuth2AndSubscriptionKey enforces BOTH providers present
        var dualResolver = CompositeActorIdentityResolver.CreateDefault();
        var oauthOnlyHttp = new DefaultHttpContext();
        oauthOnlyHttp.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("azp", "client-1")], "Bearer"));

        var missingSub = dualResolver.Resolve(oauthOnlyHttp, new PublicAuthOptions { Mode = PublicAuthMode.OAuth2AndSubscriptionKey });
        missingSub.IsAuthenticated.Should().BeFalse();

        oauthOnlyHttp.Request.Headers["Ocp-Apim-Subscription-Key"] = "secret-key-abc";
        var bothPresent = dualResolver.Resolve(oauthOnlyHttp, new PublicAuthOptions { Mode = PublicAuthMode.OAuth2AndSubscriptionKey });
        bothPresent.IsAuthenticated.Should().BeTrue();
        bothPresent.AuthenticationType.Should().Be("FaUApiOAuth2+SubscriptionKey");
        bothPresent.AuthProvider.Should().Be("OAuth2");
        bothPresent.Metadata["oauthPresent"].Should().Be("true");
        bothPresent.Metadata["subscriptionPresent"].Should().Be("true");
        bothPresent.Metadata["keyFingerprint"].Should().StartWith("fauapi-key:");
    }

    [Fact]
    public async Task ActorPolicyResolver_Should_Order_By_Priority_And_Fallback_To_FailClosed_NullActorPolicy()
    {
        var resolver = new ActorPolicyResolver([new SurveyorActorPolicy(), new HighPriorityTestPolicy()]);

        // 1. Unauthenticated -> NullActorPolicy (fail-closed)
        var unauth = new ActorContext();
        var unauthPolicy = resolver.Resolve(unauth);
        unauthPolicy.Should().BeSameAs(NullActorPolicy.Instance);
        (await unauthPolicy.CanAccessAsync(unauth)).IsFailure.Should().BeTrue();

        // 2. Unknown ActorType -> NullActorPolicy (403 ActorPolicyUnrecognised)
        var unknownActor = new ActorContext();
        unknownActor.SetActor("client-unknown", "FaUApiOAuth2");
        unknownActor.SetActorEnvelope(new ActorEnvelope("org-x", "Org X", OrganisationStatus.Active, false, "ActorIdFallback", ActorType: ActorType.Unknown));
        var unknownPolicy = resolver.Resolve(unknownActor);
        unknownPolicy.Should().BeSameAs(NullActorPolicy.Instance);

        var unknownAccess = await unknownPolicy.CanAccessAsync(unknownActor);
        unknownAccess.IsFailure.Should().BeTrue();
        unknownAccess.Error.Type.Should().Be(ErrorType.Forbidden);
        unknownAccess.Error.Code.Should().Be(ErrorCodes.ActorPolicyUnrecognised.GetName());

        // 3. Elevated role matches Priority 10 before Priority 50 SurveyorActorPolicy
        var elevatedActor = new ActorContext();
        elevatedActor.SetActor("client-elevated", "FaUApiOAuth2", roles: ["EDC.ElevatedSurveyor"]);
        elevatedActor.SetActorEnvelope(new ActorEnvelope("so-elevated", "Elevated SO", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));
        resolver.Resolve(elevatedActor).Should().BeOfType<HighPriorityTestPolicy>();

        // 4. Standard Surveyor resolves to SurveyorActorPolicy
        var standardSurveyor = new ActorContext();
        standardSurveyor.SetActor("client-std", "FaUApiOAuth2");
        standardSurveyor.SetActorEnvelope(new ActorEnvelope("so-std", "Standard SO", OrganisationStatus.Active, true, "EnvelopeStore", ActorType: ActorType.Surveyor));
        resolver.Resolve(standardSurveyor).Should().BeOfType<SurveyorActorPolicy>();
    }

    [Fact]
    public async Task ActorEnvelopeResolver_Should_Resolve_ActorType_Precedence_From_Envelope_Map_Claim_Role_And_Default()
    {
        var resolver = new ActorEnvelopeResolver(NullOrganisationEnvelopeStore.Instance);

        // 1. Role extraction ("EDC.Surveyor")
        var roleActor = new ActorContext();
        roleActor.SetActor("client-role", "FaUApiOAuth2", roles: ["EDC.Surveyor"]);
        var fromRole = await resolver.ResolveAsync(roleActor, defaultActorType: ActorType.Unknown);
        fromRole.IsSuccess.Should().BeTrue();
        fromRole.Value.ActorType.Should().Be(ActorType.Surveyor);

        // 2. ActorTypeMap overrides Unknown default
        var mappedActor = new ActorContext();
        mappedActor.SetActor("client-mapped", "FaUApiSubscriptionKey");
        var typeMap = new Dictionary<string, string>(StringComparer.Ordinal) { ["client-mapped"] = "Surveyor" };
        var fromMap = await resolver.ResolveAsync(mappedActor, configuredActorTypeMap: typeMap, defaultActorType: ActorType.Unknown);
        fromMap.IsSuccess.Should().BeTrue();
        fromMap.Value.ActorType.Should().Be(ActorType.Surveyor);

        // 3. Metadata actorType claim ("so" alias)
        var claimActor = new ActorContext();
        claimActor.SetActor("client-claim", "FaUApiSubscriptionKey", metadata: new Dictionary<string, string> { ["actorType"] = "so" });
        var fromClaim = await resolver.ResolveAsync(claimActor, defaultActorType: ActorType.Unknown);
        fromClaim.IsSuccess.Should().BeTrue();
        fromClaim.Value.ActorType.Should().Be(ActorType.Surveyor);

        // 4. No hint + strict Unknown default -> ActorType.Unknown (fail-closed)
        var bareActor = new ActorContext();
        bareActor.SetActor("client-bare", "FaUApiSubscriptionKey");
        var strict = await resolver.ResolveAsync(bareActor, defaultActorType: ActorType.Unknown);
        strict.IsSuccess.Should().BeTrue();
        strict.Value.ActorType.Should().Be(ActorType.Unknown);
    }

    [Fact]
    public void ActorPolicyRequirement_Should_Reject_NullActorPolicy_And_Match_Declared_Policies_Or_Types()
    {
        var surveyorPolicy = new SurveyorActorPolicy();
        var elevatedPolicy = new HighPriorityTestPolicy();

        var reqByPolicy = ActorPolicyRequirement.ForPolicies(typeof(SurveyorActorPolicy));
        reqByPolicy.IsPolicyAllowed(surveyorPolicy).Should().BeTrue();
        reqByPolicy.IsPolicyAllowed(elevatedPolicy).Should().BeFalse();
        reqByPolicy.IsPolicyAllowed(NullActorPolicy.Instance).Should().BeFalse();

        var reqByType = ActorPolicyRequirement.ForActorTypes(ActorType.Surveyor);
        reqByType.IsPolicyAllowed(surveyorPolicy).Should().BeTrue();
        reqByType.IsPolicyAllowed(elevatedPolicy).Should().BeTrue();
        reqByType.Evaluate(NullActorPolicy.Instance).Error.Code.Should().Be(ErrorCodes.ActorPolicyUnrecognised.GetName());
    }
}
