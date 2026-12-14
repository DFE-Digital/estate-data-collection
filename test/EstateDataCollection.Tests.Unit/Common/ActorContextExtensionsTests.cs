using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Common.Security;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Common;

public sealed class ActorContextExtensionsTests
{
    [Fact]
    public void ToDto_When_Null_Or_Unauthenticated_Should_Return_Null()
    {
        IActorContext? nullActor = null;
        var anonymousActor = new ActorContext();

        nullActor.ToDto().Should().BeNull();
        nullActor.ToDto(a => a.ActorId).Should().BeNull();

        anonymousActor.ToDto().Should().BeNull();
        anonymousActor.ToDto(a => a.ActorId).Should().BeNull();
    }

    [Fact]
    public void ToDto_When_Authenticated_Should_Project_To_ActorContextDto_And_Custom_Shape()
    {
        var actor = new ActorContext();
        actor.SetActor(
            actorId: "client-01",
            authenticationType: "FaUApiOAuth2+SubscriptionKey",
            actorName: "Acme Estates",
            subscriptionId: "sub-99",
            subscriptionName: "Acme Subscription",
            metadata: new Dictionary<string, string>
            {
                ["authMechanic"] = "OAuth2",
                ["keyFingerprint"] = "fauapi-key:abcdef012345"
            },
            roles: ["Edc.Public.Consume", "Edc.Public.Read"],
            scopes: ["edc.submit"]);

        var dto = actor.ToDto();
        dto.Should().NotBeNull();
        dto!.ActorId.Should().Be("client-01");
        dto.ActorName.Should().Be("Acme Estates");
        dto.AuthenticationType.Should().Be("FaUApiOAuth2+SubscriptionKey");
        dto.AuthMechanic.Should().Be("OAuth2");
        dto.SubscriptionId.Should().Be("sub-99");
        dto.SubscriptionName.Should().Be("Acme Subscription");
        dto.Roles.Should().Equal("Edc.Public.Consume", "Edc.Public.Read");
        dto.Scopes.Should().Equal("edc.submit");

        var projected = actor.ToDto(a => $"{a.ActorId}:{a.AuthMechanic}");
        projected.Should().Be("client-01:OAuth2");
    }
}
