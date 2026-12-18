using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Infrastructure.Files.Validators;

/// <summary>
/// Structural header validator for building/CAD/GIS formats: DWG (<c>AC10xx</c>), IFC (<c>ISO-10303-21;</c>),
/// DXF (ASCII section/EOF markers or AutoCAD Binary DXF), and GeoJSON (UTF-8 JSON object with GeoJSON <c>type</c>).
/// </summary>
public sealed class CadGisHeaderFileValidator : IFileValidator
{
    public const string Id = "cad-gis-header-validator";

    private static readonly IReadOnlyCollection<string> Extensions = [".dwg", ".dxf", ".ifc", ".geojson"];

    private static readonly IReadOnlyCollection<string> ContentTypes =
    [
        "application/acad",
        "image/vnd.dwg",
        "image/vnd.dxf",
        "application/x-step",
        "application/geo+json"
    ];

    private static readonly FrozenSet<string> ValidGeoJsonTypes = new[]
    {
        "FeatureCollection",
        "Feature",
        "Point",
        "MultiPoint",
        "LineString",
        "MultiLineString",
        "Polygon",
        "MultiPolygon",
        "GeometryCollection"
    }.ToFrozenSet(StringComparer.Ordinal);

    public string ValidatorId => Id;

    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public IReadOnlyCollection<string> SupportedContentTypes => ContentTypes;

    public int Order => 20;

    public bool RequiresSeekableStream => false;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "CAD & GIS Header Validator",
        Kind: ValidationEngineKinds.FileValidator,
        Description: "Validates structural headers for AutoCAD DWG/DXF, BIM IFC STEP, and GeoJSON files.");

    public Task<Result<FileValidationOutcome>> ValidateAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        CancellationToken cancellationToken = default)
    {
        var ext = input.Extension.Trim().ToLowerInvariant();
        var header = input.HeaderBytes.Span;

        var outcome = ext switch
        {
            ".dwg" => ValidateDwg(header),
            ".ifc" => ValidateIfc(header),
            ".dxf" => ValidateDxf(header),
            ".geojson" => ValidateGeoJson(header, input.ActualSizeBytes),
            _ => FileValidationOutcome.Valid()
        };

        return Task.FromResult(Result<FileValidationOutcome>.Success(outcome));
    }

    private static FileValidationOutcome ValidateDwg(ReadOnlySpan<byte> header)
    {
        var ok = header.Length >= 6 &&
                 header[0] == (byte)'A' && header[1] == (byte)'C' &&
                 header[2] == (byte)'1' && header[3] == (byte)'0' &&
                 char.IsAsciiDigit((char)header[4]) && char.IsAsciiDigit((char)header[5]);

        return ok
            ? FileValidationOutcome.Valid("application/acad")
            : FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "DWG header does not start with a valid AutoCAD 'AC10xx' version marker.");
    }

    private static FileValidationOutcome ValidateIfc(ReadOnlySpan<byte> header)
    {
        var text = Encoding.UTF8.GetString(header[..Math.Min(header.Length, 4096)]).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        var ok = text.StartsWith("ISO-10303-21;", StringComparison.Ordinal) &&
                 text.Contains("HEADER;", StringComparison.Ordinal);

        return ok
            ? FileValidationOutcome.Valid("application/x-step")
            : FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "IFC file is missing 'ISO-10303-21;' and 'HEADER;' STEP markers.");
    }

    private static FileValidationOutcome ValidateDxf(ReadOnlySpan<byte> header)
    {
        // Binary DXF starts with "AutoCAD Binary DXF\r\n\x1A\0"
        if (header.Length >= 22 && header[..18].SequenceEqual("AutoCAD Binary DXF"u8))
        {
            return FileValidationOutcome.Valid("image/vnd.dxf");
        }

        if (header.IndexOf((byte)0x00) >= 0)
        {
            return FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "DXF file contains unexpected NUL bytes and is not AutoCAD Binary DXF.");
        }

        var text = Encoding.UTF8.GetString(header[..Math.Min(header.Length, 4096)]);
        var hasDxfStructure = text.Contains("SECTION", StringComparison.Ordinal) ||
                              text.Contains("HEADER", StringComparison.Ordinal) ||
                              text.Contains("ENTITIES", StringComparison.Ordinal) ||
                              text.Contains("EOF", StringComparison.Ordinal);

        return hasDxfStructure
            ? FileValidationOutcome.Valid("image/vnd.dxf")
            : FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "ASCII DXF header does not contain expected DXF group/section markers.");
    }

    private static FileValidationOutcome ValidateGeoJson(ReadOnlySpan<byte> header, long actualSizeBytes)
    {
        if (header.IndexOf((byte)0x00) >= 0)
        {
            return FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "GeoJSON file contains binary NUL bytes.");
        }

        // Skip optional UTF-8 BOM
        if (header.Length >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
        {
            header = header[3..];
        }

        var text = Encoding.UTF8.GetString(header).TrimStart();
        if (!text.StartsWith('{'))
        {
            return FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "GeoJSON payload must begin with a JSON object ('{').");
        }

        // When the entire file fits inside the header window, parse and verify the root GeoJSON "type" strictly.
        if (actualSizeBytes <= header.Length + 3)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("type", out var typeEl) &&
                    typeEl.ValueKind == JsonValueKind.String &&
                    ValidGeoJsonTypes.Contains(typeEl.GetString() ?? string.Empty))
                {
                    return FileValidationOutcome.Valid("application/geo+json");
                }

                return FileValidationOutcome.Invalid(
                    FilePublicFailureCode.FileRejectedInvalidType,
                    FileMessages.GenericInvalidFailureReason,
                    "GeoJSON root object is missing a valid GeoJSON 'type' member.");
            }
            catch (JsonException ex)
            {
                return FileValidationOutcome.Invalid(
                    FilePublicFailureCode.FileRejectedInvalidType,
                    FileMessages.GenericInvalidFailureReason,
                    $"GeoJSON payload is not valid JSON: {ex.Message}");
            }
        }

        // For large GeoJSON files exceeding the header window, check that a valid GeoJSON "type" appears near the start.
        var hasKnownType = ValidGeoJsonTypes.Any(t => text.Contains($"\"{t}\"", StringComparison.Ordinal));
        return hasKnownType
            ? FileValidationOutcome.Valid("application/geo+json")
            : FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "Large GeoJSON file header does not declare a recognised GeoJSON 'type'.");
    }
}
