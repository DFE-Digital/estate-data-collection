using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Tokens;

namespace EstateDataCollection.Infrastructure.Files.Inspectors;

/// <summary>
/// Pure managed PDF metadata inspector backed by <c>PdfPig</c> (Apache-2.0).
/// Extracts page count, encryption status, and digital signature presence without rendering pages.
/// </summary>
public sealed class PdfFileInspector : IFileInspector
{
    public const string Id = "pdf-metadata-inspector";

    private static readonly IReadOnlyCollection<string> Extensions = [".pdf"];
    private static readonly IReadOnlyCollection<string> ContentTypes = ["application/pdf"];

    public string InspectorId => Id;

    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public IReadOnlyCollection<string> SupportedContentTypes => ContentTypes;

    public bool RequiresSeekableStream => true;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "PDF Metadata Inspector (PdfPig)",
        Kind: ValidationEngineKinds.FileInspector,
        Description: "Extracts PDF page count, encryption flag, and digital signature presence using pure managed PdfPig.");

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
            using var document = PdfDocument.Open(seekableStream);

            var hasSignature = HasDigitalSignature(document);

            return Task.FromResult(Result<FileExtractedMetadata?>.Success(new FileExtractedMetadata
            {
                PageCount = document.NumberOfPages,
                IsEncrypted = document.IsEncrypted,
                HasDigitalSignature = hasSignature
            }));
        }
        catch (PdfDocumentEncryptedException)
        {
            return Task.FromResult(Result<FileExtractedMetadata?>.Success(new FileExtractedMetadata
            {
                IsEncrypted = true,
                HasDigitalSignature = false
            }));
        }
        catch (Exception)
        {
            // Non-destructive enrichment: fail-soft on unusual PDF structures that passed header validation.
            return Task.FromResult(Result<FileExtractedMetadata?>.Success(null));
        }
    }

    private static bool HasDigitalSignature(PdfDocument document)
    {
        try
        {
            var catalog = document.Structure?.Catalog?.CatalogDictionary;
            if (catalog is null || !catalog.TryGet(NameToken.AcroForm, out var acroFormToken))
            {
                return false;
            }

            if (acroFormToken is IndirectReferenceToken indirectRef &&
                document.Structure?.GetObject(indirectRef.Data)?.Data is DictionaryToken resolvedForm)
            {
                return AcroFormHasSignature(resolvedForm);
            }

            if (acroFormToken is DictionaryToken inlineForm)
            {
                return AcroFormHasSignature(inlineForm);
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool AcroFormHasSignature(DictionaryToken acroForm)
    {
        if (acroForm.TryGet(NameToken.Create("SigFlags"), out var sigFlagsToken) &&
            sigFlagsToken is NumericToken num &&
            num.Int > 0)
        {
            return true;
        }

        return false;
    }
}
