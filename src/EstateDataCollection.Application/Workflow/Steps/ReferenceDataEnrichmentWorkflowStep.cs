using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Workflow.Steps;

public sealed class ReferenceDataEnrichmentWorkflowStep(
    IReferenceDataProvider referenceDataProvider
) : WorkflowStepBase
{
    public const string Address = "reference-data-enrichment";

    private readonly IReferenceDataProvider _referenceDataProvider =
        referenceDataProvider ?? throw new ArgumentNullException(nameof(referenceDataProvider));

    public override string StepName => Address;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.ReferenceDataEnrichment;

    public override WorkflowEngineDescriptor EngineDescriptor =>
        new(
            Address,
            WorkflowMessages.ReferenceDataDisplayName,
            ValidationEngineKinds.ContextEnrichment,
            WorkflowMessages.ReferenceDataDescription);

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        TryExtractFixtureReferenceData(context.AmbientFixtures, out var fixtureDatasets);

        var stepResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            async () =>
            {
                var merged = new JsonObject();

                // Live/local datasets load first so explicit offline fixtures below override them by key.
                // During offline SchemaVerify with explicit reference fixtures, tolerate live provider failures
                // so verification still succeeds deterministically using the supplied fixtures.
                var loaded = await _referenceDataProvider.GetReferenceDatasetsAsync(context.Schema.Metadata, cancellationToken);
                if (loaded.IsFailure)
                {
                    if (context.OperationKind != WorkflowOperationKind.SchemaVerify || fixtureDatasets is null)
                    {
                        return Result<int>.Failure(loaded.Error);
                    }
                }
                else
                {
                    foreach (var (key, value) in loaded.Value)
                    {
                        merged[key] = value?.DeepClone();
                    }
                }

                if (fixtureDatasets is not null)
                {
                    foreach (var (key, value) in fixtureDatasets)
                    {
                        merged[key] = value?.DeepClone();
                        var underscoreKey = key.Replace('-', '_');
                        if (!string.Equals(underscoreKey, key, StringComparison.OrdinalIgnoreCase))
                        {
                            merged[underscoreKey] = value?.DeepClone();
                        }
                    }
                }

                InjectReferenceAmbient(context, merged);
                return Result<int>.Success(merged.Count);
            },
            count => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Succeeded,
                ItemCount: count,
                Summary: count == 0
                    ? WorkflowMessages.NoReferenceDatasetsRegistered
                    : WorkflowMessages.LoadedReferenceDatasetsIntoAmbient(count)),
            err => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (stepResult.IsFailure)
        {
            return stepResult.Error;
        }

        var count = stepResult.Value;
        var traceSummary = count == 0
            ? WorkflowMessages.NoReferenceDatasetsRegistered
            : WorkflowMessages.LoadedReferenceDatasetsIntoAmbient(count);

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: WorkflowMessages.LoadedReferenceDatasetsShort(count),
            ItemsEvaluated: count,
            ViolationCount: 0,
            TraceSummary: traceSummary);
    }

    private static bool TryExtractFixtureReferenceData(
        IReadOnlyDictionary<string, JsonNode?>? fixtures,
        out JsonObject? refObj)
    {
        refObj = null;
        if (fixtures is null)
        {
            return false;
        }

        if (TryGetFixtureValueIgnoreCase(fixtures, "reference", out var direct) && direct is JsonObject directObj)
        {
            refObj = directObj.DeepClone().AsObject();
            return true;
        }

        if (TryGetFixtureValueIgnoreCase(fixtures, "ambient", out var ambientNode) &&
            ambientNode is JsonObject ambientObj &&
            TryGetPropertyIgnoreCase(ambientObj, "reference", out var nested) &&
            nested is JsonObject nestedObj)
        {
            refObj = nestedObj.DeepClone().AsObject();
            return true;
        }

        return false;
    }

    private static bool TryGetFixtureValueIgnoreCase(
        IReadOnlyDictionary<string, JsonNode?> fixtures,
        string targetKey,
        out JsonNode? value)
    {
        if (fixtures.TryGetValue(targetKey, out value))
        {
            return true;
        }

        foreach (var (key, node) in fixtures)
        {
            if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                value = node;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonObject obj, string name, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            return true;
        }

        foreach (var (key, node) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = node;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static void InjectReferenceAmbient(WorkflowContext context, JsonObject refObj)
    {
        context.AmbientContext["reference"] = refObj.DeepClone();

        var ambientRoot = context.AmbientContext.TryGetValue("ambient", out var existingAmbient) && existingAmbient is JsonObject existingObj
            ? existingObj
            : new JsonObject();
        ambientRoot["reference"] = refObj;
        context.AmbientContext["ambient"] = ambientRoot;
    }
}
