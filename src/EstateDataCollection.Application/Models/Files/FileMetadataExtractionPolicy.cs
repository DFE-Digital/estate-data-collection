namespace EstateDataCollection.Application.Models.Files;

public sealed record FileMetadataExtractionPolicy(
    bool AllowGpsCoordinates = false);