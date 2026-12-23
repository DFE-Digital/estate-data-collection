using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.WebP;

namespace EstateDataCollection.Infrastructure.Files.Inspectors;

/// <summary>
/// Header-only managed image metadata inspector backed by <c>MetadataExtractor</c> (Apache-2.0).
/// Parses image headers/EXIF segments without pixel raster decoding (immune to decompression bombs)
/// and extracts GPS coordinates strictly under <see cref="FileMetadataExtractionPolicy.AllowGpsCoordinates"/>.
/// </summary>
public sealed class ImageFileInspector : IFileInspector
{
    public const string Id = "image-metadata-inspector";

    private static readonly IReadOnlyCollection<string> Extensions =
        [".jpg", ".jpeg", ".png", ".webp", ".heic", ".heif", ".tif", ".tiff"];

    private static readonly IReadOnlyCollection<string> ContentTypes =
        ["image/jpeg", "image/png", "image/webp", "image/heic", "image/heif", "image/tiff"];

    public string InspectorId => Id;

    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public IReadOnlyCollection<string> SupportedContentTypes => ContentTypes;

    public bool RequiresSeekableStream => true;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "Image Header & EXIF Inspector (MetadataExtractor)",
        Kind: ValidationEngineKinds.FileInspector,
        Description: "Extracts image dimensions, orientation, camera info, and dual-gated EXIF GPS coordinates without pixel decoding.");

    public Task<Result<FileExtractedMetadata?>> InspectAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        FileMetadataExtractionPolicy policy,
        CancellationToken cancellationToken = default)
    {
        if (seekableStream is null || !seekableStream.CanSeek)
        {
            return Task.FromResult(Result<FileExtractedMetadata?>.Success(null));
        }

        try
        {
            seekableStream.Position = 0;
            var directories = ImageMetadataReader.ReadMetadata(seekableStream);

            int? width = null;
            int? height = null;
            string? orientation = null;
            string? cameraMake = null;
            string? cameraModel = null;
            DateTimeOffset? capturedAtUtc = null;
            double? latitude = null;
            double? longitude = null;

            foreach (var dir in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (dir)
                {
                    case JpegDirectory jpeg:
                        width ??= TryGetInt(jpeg, JpegDirectory.TagImageWidth);
                        height ??= TryGetInt(jpeg, JpegDirectory.TagImageHeight);
                        break;

                    case PngDirectory png:
                        width ??= TryGetInt(png, PngDirectory.TagImageWidth);
                        height ??= TryGetInt(png, PngDirectory.TagImageHeight);
                        break;

                    case WebPDirectory webp:
                        width ??= TryGetInt(webp, WebPDirectory.TagImageWidth);
                        height ??= TryGetInt(webp, WebPDirectory.TagImageHeight);
                        break;

                    case ExifIfd0Directory ifd0:
                        width ??= TryGetInt(ifd0, ExifDirectoryBase.TagImageWidth);
                        height ??= TryGetInt(ifd0, ExifDirectoryBase.TagImageHeight);
                        orientation ??= ifd0.GetDescription(ExifDirectoryBase.TagOrientation);
                        cameraMake ??= CleanString(ifd0.GetString(ExifDirectoryBase.TagMake));
                        cameraModel ??= CleanString(ifd0.GetString(ExifDirectoryBase.TagModel));
                        break;

                    case ExifSubIfdDirectory subIfd:
                        width ??= TryGetInt(subIfd, ExifDirectoryBase.TagExifImageWidth);
                        height ??= TryGetInt(subIfd, ExifDirectoryBase.TagExifImageHeight);
                        if (!capturedAtUtc.HasValue &&
                            subIfd.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dt))
                        {
                            capturedAtUtc = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
                        }
                        break;

                    case GpsDirectory gps when policy.AllowGpsCoordinates:
                        if (!latitude.HasValue && !longitude.HasValue &&
                            gps.TryGetGeoLocation(out var geo) &&
                            !geo.IsZero)
                        {
                            latitude = Math.Round(geo.Latitude, 6);
                            longitude = Math.Round(geo.Longitude, 6);
                        }
                        break;

                    default:
                        // Fallback for HEIC/HEIF/TIFF or other image container directories.
                        foreach (var tag in dir.Tags)
                        {
                            if (width is null && string.Equals(tag.Name, "Image Width", StringComparison.OrdinalIgnoreCase))
                            {
                                width = TryGetInt(dir, tag.Type);
                            }
                            else if (height is null && string.Equals(tag.Name, "Image Height", StringComparison.OrdinalIgnoreCase))
                            {
                                height = TryGetInt(dir, tag.Type);
                            }
                        }
                        break;
                }
            }

            if (width is null && height is null && orientation is null &&
                cameraMake is null && cameraModel is null && capturedAtUtc is null &&
                latitude is null && longitude is null)
            {
                return Task.FromResult(Result<FileExtractedMetadata?>.Success(null));
            }

            return Task.FromResult(Result<FileExtractedMetadata?>.Success(new FileExtractedMetadata
            {
                Width = width,
                Height = height,
                Orientation = orientation,
                CameraMake = cameraMake,
                CameraModel = cameraModel,
                CapturedAtUtc = capturedAtUtc,
                Latitude = policy.AllowGpsCoordinates ? latitude : null,
                Longitude = policy.AllowGpsCoordinates ? longitude : null
            }));
        }
        catch (Exception)
        {
            // Non-destructive enrichment: malformed optional EXIF blocks must never reject an otherwise valid image.
            return Task.FromResult(Result<FileExtractedMetadata?>.Success(null));
        }
    }

    private static int? TryGetInt(MetadataExtractor.Directory directory, int tagType)
    {
        return directory.TryGetInt32(tagType, out var value) && value > 0 ? value : null;
    }

    private static string? CleanString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim().Trim('\0');
        return trimmed.Length == 0 ? null : trimmed[..Math.Min(trimmed.Length, 128)];
    }
}
