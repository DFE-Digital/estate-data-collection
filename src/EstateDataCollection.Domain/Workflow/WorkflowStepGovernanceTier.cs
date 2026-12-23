using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Workflow;

/// <summary>
/// Code-enforced governance restriction tier for a workflow step (ADR 0032).
/// Controls which configuration layers may disable the step or narrow its allowed operations.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<WorkflowStepGovernanceTier>))]
public enum WorkflowStepGovernanceTier
{
    /// <summary>
    /// Full layered activation precedence (code default -> instance -> contract group -> schema policy).
    /// </summary>
    SchemaConfigurable = 0,

    /// <summary>
    /// Governed by instance configuration and Contract Group policy.
    /// Individual schemas may only opt out or narrow operations when the Contract Group sets
    /// <c>AllowSchemaOptOut = true</c>.
    /// </summary>
    GroupGoverned = 1,

    /// <summary>
    /// Platform-owned security or operational step governed exclusively by instance and Contract Group policy.
    /// Individual schemas can never disable this step or narrow its allowed operations.
    /// </summary>
    PlatformGoverned = 2,

    /// <summary>
    /// Immutable platform/security invariant. Cannot be disabled or narrowed at any configuration layer.
    /// </summary>
    SecurityInvariant = 3
}
