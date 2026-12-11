using System.Diagnostics;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validators.Workflow.Steps;

public sealed class ReferenceDataEnrichmentWorkflowStep(
    IReferenceDataProvider? referenceDataProvider = null
) : WorkflowStepBase
{
    public const string Address = "reference-data-enrichment";

    public override string StepName => Address;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.ReferenceDataEnrichment;

    public override WorkflowEngineDescriptor EngineDescriptor =>
        new(
            Address,
            WorkflowMessages.ReferenceDataDisplayName,
            ValidationEngineKinds.ContextEnrichment,
            WorkflowMessages.ReferenceDataDescription);

    public override StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
        var baseDecision = base.CanRun(context, stepContext);
        if (!baseDecision.Allowed)
        {
            return baseDecision;
        }

        if (referenceDataProvider is null && !TryExtractFixtureReferenceData(context.AmbientFixtures, out _))
        {
            return StepRunDecision.Skip(WorkflowMessages.SkippedProviderNotConfigured);
        }

        return StepRunDecision.Allow();
    }

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        TryExtractFixtureReferenceData(context.AmbientFixtures, out var fixtureDatasets);
        var swStart = Stopwatch.GetTimestamp();

        var stepResult = await SubmissionExecutionScope.StepAsync(
            ProcessDescriptor,
            async () =>
            {
                var merged = new JsonObject();

                if (referenceDataProvider is not null)
                {
                    var loaded = await referenceDataProvider.GetReferenceDatasetsAsync(context.Schema.Metadata, cancellationToken);
                    if (loaded.IsFailure)
                    {
                        return Result<int>.Failure(loaded.Error);
                    }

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
                ErrorCode: err.Code));

        var elapsedMs = (long)Stopwatch.GetElapsedTime(swStart).TotalMilliseconds;

        if (stepResult.IsFailure)
        {
            context.EngineTraces.Add(new ValidationEngineTrace(
                Descriptor: EngineDescriptor,
                Outcome: SubmissionProcessOutcome.Failed,
                ItemsEvaluated: 0,
                ViolationCount: 1,
                DurationMs: elapsedMs,
                Summary: stepResult.Error.Description ?? stepResult.Error.Code,
                RuntimeAddress: stepContext.RuntimeAddress));
            return stepResult.Error;
        }

        var count = stepResult.Value;
        context.EngineTraces.Add(new ValidationEngineTrace(
            Descriptor: EngineDescriptor,
            Outcome: SubmissionProcessOutcome.Succeeded,
            ItemsEvaluated: count,
            ViolationCount: 0,
            DurationMs: elapsedMs,
            Summary: count == 0
                ? WorkflowMessages.NoReferenceDatasetsRegistered
                : WorkflowMessages.LoadedReferenceDatasetsIntoAmbient(count),
            RuntimeAddress: stepContext.RuntimeAddress));

        return new WorkflowStepOutcome(Succeeded: true, Summary: WorkflowMessages.LoadedReferenceDatasetsShort(count));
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

        if (fixtures.TryGetValue("reference", out var direct) && direct is JsonObject directObj)
        {
            refObj = directObj.DeepClone().AsObject();
            return true;
        }

        if (fixtures.TryGetValue("ambient", out var ambientNode) &&
            ambientNode is JsonObject ambientObj &&
            ambientObj.TryGetPropertyValue("reference", out var nested) &&
            nested is JsonObject nestedObj)
        {
            refObj = nestedObj.DeepClone().AsObject();
            return true;
        }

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
