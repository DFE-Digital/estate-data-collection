using EstateDataCollection.Application.Abstraction.Dialects.Contexts;

namespace EstateDataCollection.Application.Abstraction.Dialects.Capabilities;

/// <summary>
/// Opt-in dialect capability for extracting payload entity lookup collections during
/// <c>PayloadEntityEnrichmentWorkflowStep</c>.
/// </summary>
public interface IDialectEntityExtractor
{
    void ExtractPayloadEntities(PayloadEntityExtractionContext context);
}
