namespace EstateDataCollection.Common.Web.Security;

public sealed record JwtAuthPolicyDecision(
    JwtRequirementMode Mode,
    JwtValidationOptions ValidationOptions,
    bool EnforceEndpointRoleAttributes = false)
{
    public static JwtAuthPolicyDecision Skip { get; } = new(
        JwtRequirementMode.Disabled,
        new JwtValidationOptions());
}