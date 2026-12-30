using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Submissions;

/// <summary>
/// Shared submission policy resolution helpers ensuring identical keyed-array merge,
/// server-envelope policy, and workflow operation checks across PUT, Status/Check, Admin Detail, and Finalise.
/// </summary>
internal static class SubmissionDraftPolicyHelper
{
    public static bool IsOperationPermittedForStep(
        SchemaValidationPolicy policy,
        string stepAddress,
        WorkflowOperationKind operationKind)
    {
        if (!policy.TryGetStepPolicy(stepAddress, out var stepPolicy) ||
            stepPolicy?.Operations is not { Count: > 0 } allowedOperations)
        {
            return true;
        }

        var operationName = operationKind.ToString();
        return allowedOperations.Any(op => string.Equals(op, operationName, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<KeyedArrayMergeRule>? ResolveKeyedMergeRules(
        SchemaValidationPolicy policy,
        IDialectPolicyProvider? policyProvider,
        ResolvedSchema schema)
    {
        if (policy.DraftMergeStrategy == DraftMergeStrategy.Rfc7396)
        {
            return null;
        }

        if (policy.KeyedArrayMergeRules is { Count: > 0 } explicitRules)
        {
            return explicitRules;
        }

        var dialectRules = policyProvider?.GetDefaultKeyedArrayMergeRules(schema);
        return dialectRules is { Count: > 0 } ? dialectRules : null;
    }

    public static ServerEnvelopePolicy? ResolveServerEnvelopePolicy(
        SchemaValidationPolicy policy,
        IDialectPolicyProvider? policyProvider,
        ResolvedSchema schema)
    {
        return policy.ServerEnvelope ?? policyProvider?.GetDefaultServerEnvelopePolicy(schema);
    }

    public static IDialectPolicyProvider? ResolvePolicyProvider(
        IContractDialectRegistry dialectRegistry,
        ResolvedSchema schema)
    {
        return dialectRegistry.ResolveResolvedSchema(schema).AsCapability<IDialectPolicyProvider>();
    }
}
