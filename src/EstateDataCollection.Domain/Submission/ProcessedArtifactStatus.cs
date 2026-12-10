using System.Text.Json.Serialization;

namespace EstateDataCollection.Domain.Submission;

[JsonConverter(typeof(JsonStringEnumConverter<ProcessedArtifactStatus>))]
public enum ProcessedArtifactStatus
{
    ReadyForCde = 0
}
