using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

/// <summary>
/// Convenience facade applying <see cref="EdcSurveyEnvelopeV1Dialect.DefaultServerEnvelopePolicy"/>
/// through the generic <see cref="ServerEnvelopeNormaliser"/>.
/// </summary>
public static class EdcEnvelopeNormaliser
{
    private static readonly EdcSurveyEnvelopeV1Dialect Dialect = new();

    public static Result<string> NormaliseForLiveSubmission(
        string rawPayloadJson,
        SubmissionSession session,
        ResolvedSchema schema,
        IActorContext? actorContext,
        bool isFinalise,
        DateTimeOffset? utcNow = null)
    {
        if (schema.DialectAttachments.GetEdcContract() is null)
        {
            return rawPayloadJson;
        }

        var policy = schema.Metadata.EffectiveValidationPolicy.ServerEnvelope
                     ?? Dialect.GetDefaultServerEnvelopePolicy(schema);
        var extraTokens = Dialect.GetServerBindingTokens(schema);

        return ServerEnvelopeNormaliser.Normalise(
            rawPayloadJson,
            policy,
            session,
            schema,
            actorContext,
            isFinalise,
            extraTokens,
            utcNow);
    }
}
