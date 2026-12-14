using EstateDataCollection.Application.Abstraction.Cde;

namespace EstateDataCollection.Application.Models.Data;

/// <summary>
/// Metadata describing a single column exposed by an <see cref="ICdeDataset"/>.
/// </summary>
public sealed record CdeViewColumn(
    string Name,
    string DataType = "string");
