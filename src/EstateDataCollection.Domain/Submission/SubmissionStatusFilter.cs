using System.Text.Json.Serialization;

namespace EstateDataCollection.Domain.Submission;

[JsonConverter(typeof(JsonStringEnumConverter<SubmissionStatusFilter>))]
public enum SubmissionStatusFilter
{
    All = 0,
    Draft = 1,
    DraftWithPayload = 2,
    AwaitingPayload = 3,
    Finalised = 4
}
