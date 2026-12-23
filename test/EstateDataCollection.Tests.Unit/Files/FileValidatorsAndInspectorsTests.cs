using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Infrastructure.Files;
using EstateDataCollection.Infrastructure.Files.Inspectors;
using EstateDataCollection.Infrastructure.Files.Validators;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Files;

public sealed class FileValidatorsAndInspectorsTests
{
    private static FileValidatorCoordinator CreateValidatorCoordinator() =>
        new([
            new MagicByteFileValidator(),
            new OoxmlMacroFileValidator(),
            new PdfHeaderFileValidator(),
            new CsvEncodingFileValidator(),
            new CadGisHeaderFileValidator()
        ]);

    private static FileInspectorCoordinator CreateInspectorCoordinator() =>
        new([
            new ImageFileInspector(),
            new PdfFileInspector()
        ]);

    [Fact]
    public async Task MagicByteValidator_Should_Reject_Exe_Renamed_To_Jpg_And_Svg_Renamed_To_Png()
    {
        var coordinator = CreateValidatorCoordinator();

        var exeBytes = Encoding.ASCII.GetBytes("MZ\x90\x00\x03\x00\x00\x00This program cannot be run in DOS mode");
        var exeInput = new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "photo.jpg", ".jpg", "image/jpeg", exeBytes.Length, exeBytes);

        var exeRes = await coordinator.ValidateAsync(exeInput);
        exeRes.IsSuccess.Should().BeTrue();
        exeRes.Value.IsValid.Should().BeFalse();
        exeRes.Value.FailureCode.Should().Be(FilePublicFailureCode.FileRejectedInvalidType);
        exeRes.Value.InternalDetail.Should().Contain("PE/MZ");

        var svgBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
        var svgInput = new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "diagram.png", ".png", "image/png", svgBytes.Length, svgBytes);

        var svgRes = await coordinator.ValidateAsync(svgInput);
        svgRes.IsSuccess.Should().BeTrue();
        svgRes.Value.IsValid.Should().BeFalse();
        svgRes.Value.FailureCode.Should().Be(FilePublicFailureCode.FileRejectedInvalidType);
        svgRes.Value.InternalDetail.Should().Contain("SVG");
    }

    [Fact]
    public async Task OoxmlMacroValidator_Should_Accept_Clean_Docx_And_Reject_VbaProject_And_ZipBomb()
    {
        var coordinator = CreateValidatorCoordinator();

        // 1. Clean .docx
        var cleanDocx = BuildZipBytes(
            ("[Content_Types].xml", "<Types/>"),
            ("word/document.xml", "<w:document/>"));
        var cleanInput = new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "report.docx", ".docx",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            cleanDocx.Length, cleanDocx);

        var cleanRes = await coordinator.ValidateAsync(
            cleanInput,
            _ => Task.FromResult(Result<Stream>.Success(new MemoryStream(cleanDocx))));
        cleanRes.IsSuccess.Should().BeTrue();
        cleanRes.Value.IsValid.Should().BeTrue();
        cleanRes.Value.Traces.Should().HaveCount(2);

        // 2. Macro-embedded .docx (vbaProject.bin)
        var macroDocx = BuildZipBytes(
            ("[Content_Types].xml", "<Types/>"),
            ("word/document.xml", "<w:document/>"),
            ("word/vbaProject.bin", "MACRO_PAYLOAD"));
        var macroInput = cleanInput with
        {
            SanitisedFileName = "macro.docx",
            ActualSizeBytes = macroDocx.Length,
            HeaderBytes = macroDocx
        };

        var macroRes = await coordinator.ValidateAsync(
            macroInput,
            _ => Task.FromResult(Result<Stream>.Success(new MemoryStream(macroDocx))));
        macroRes.IsSuccess.Should().BeTrue();
        macroRes.Value.IsValid.Should().BeFalse();
        macroRes.Value.FailureCode.Should().Be(FilePublicFailureCode.FileRejectedMacroDetected);

        // 3. Entry-count ZIP bomb exceeding MaxOfficeZipEntries
        var bombInput = cleanInput with { MaxOfficeZipEntries = 1 };
        var bombRes = await coordinator.ValidateAsync(
            bombInput,
            _ => Task.FromResult(Result<Stream>.Success(new MemoryStream(cleanDocx))));
        bombRes.IsSuccess.Should().BeTrue();
        bombRes.Value.IsValid.Should().BeFalse();
        bombRes.Value.InternalDetail.Should().Contain("exceeds platform ceiling");
    }

    [Fact]
    public async Task ValidatorCoordinator_Should_Not_Open_Seekable_Stream_For_Csv_Or_GeoJson()
    {
        var coordinator = CreateValidatorCoordinator();
        coordinator.RequiresSeekableStream(".csv", "text/csv").Should().BeFalse();
        coordinator.RequiresSeekableStream(".geojson", "application/geo+json").Should().BeFalse();
        coordinator.RequiresSeekableStream(".docx", null).Should().BeTrue();

        var seekableOpened = false;
        var csvBytes = Encoding.UTF8.GetBytes("urn,school_name\n100001,St Marys\n");
        var csvInput = new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "data.csv", ".csv", "text/csv", csvBytes.Length, csvBytes);

        var csvRes = await coordinator.ValidateAsync(
            csvInput,
            _ =>
            {
                seekableOpened = true;
                return Task.FromResult(Result<Stream>.Success(new MemoryStream(csvBytes)));
            });
        csvRes.IsSuccess.Should().BeTrue();
        csvRes.Value.IsValid.Should().BeTrue();
        seekableOpened.Should().BeFalse();

        // CSV with NUL byte rejected
        var binaryCsv = new byte[] { (byte)'a', (byte)',', 0x00, (byte)'b' };
        var badCsvRes = await coordinator.ValidateAsync(csvInput with { HeaderBytes = binaryCsv, ActualSizeBytes = binaryCsv.Length });
        badCsvRes.IsSuccess.Should().BeTrue();
        badCsvRes.Value.IsValid.Should().BeFalse();

        // Valid GeoJSON accepted without opening seekable stream
        var geoJson = Encoding.UTF8.GetBytes("""{"type":"FeatureCollection","features":[]}""");
        var geoRes = await coordinator.ValidateAsync(
            new FileInspectionInput(Guid.CreateVersion7(), Guid.CreateVersion7(), "site.geojson", ".geojson", "application/geo+json", geoJson.Length, geoJson),
            _ =>
            {
                seekableOpened = true;
                return Task.FromResult(Result<Stream>.Success(new MemoryStream(geoJson)));
            });
        geoRes.IsSuccess.Should().BeTrue();
        geoRes.Value.IsValid.Should().BeTrue();
        seekableOpened.Should().BeFalse();
    }

    [Fact]
    public async Task CadGisValidators_Should_Validate_Dwg_Ifc_And_Dxf_Headers()
    {
        var coordinator = CreateValidatorCoordinator();

        var dwg = Encoding.ASCII.GetBytes("AC1032\x00\x00\x00\x00");
        var dwgRes = await coordinator.ValidateAsync(new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "plan.dwg", ".dwg", "application/acad", dwg.Length, dwg));
        dwgRes.Value.IsValid.Should().BeTrue();

        var ifc = Encoding.UTF8.GetBytes("ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('ViewDefinition'),'2;1');\nENDSEC;\n");
        var ifcRes = await coordinator.ValidateAsync(new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "model.ifc", ".ifc", "application/x-step", ifc.Length, ifc));
        ifcRes.Value.IsValid.Should().BeTrue();

        var dxf = Encoding.UTF8.GetBytes("0\nSECTION\n2\nHEADER\n0\nENDSEC\n0\nEOF\n");
        var dxfRes = await coordinator.ValidateAsync(new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "floor.dxf", ".dxf", "image/vnd.dxf", dxf.Length, dxf));
        dxfRes.Value.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ImageFileInspector_Should_Extract_Png_Dimensions_Using_MetadataExtractor()
    {
        var coordinator = CreateInspectorCoordinator();
        var pngBytes = BuildMinimalValidPng(width: 640, height: 480);

        var input = new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "site.png", ".png", "image/png", pngBytes.Length, pngBytes);

        var result = await coordinator.InspectAsync(
            input,
            new FileMetadataExtractionPolicy(AllowGpsCoordinates: false),
            _ => Task.FromResult(Result<Stream>.Success(new MemoryStream(pngBytes))));

        result.IsSuccess.Should().BeTrue();
        result.Value.Metadata.Should().NotBeNull();
        result.Value.Metadata!.Width.Should().Be(640);
        result.Value.Metadata.Height.Should().Be(480);
        result.Value.Metadata.Latitude.Should().BeNull();
        result.Value.Metadata.Longitude.Should().BeNull();
        result.Value.Traces.Should().ContainSingle(t => t.Descriptor.EngineId == ImageFileInspector.Id);
    }

    [Fact]
    public async Task PdfFileInspector_Should_Extract_PageCount_Using_PdfPig()
    {
        var coordinator = CreateInspectorCoordinator();
        var pdfBytes = BuildMinimalTwoPagePdf();

        var input = new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "survey.pdf", ".pdf", "application/pdf", pdfBytes.Length, pdfBytes);

        var result = await coordinator.InspectAsync(
            input,
            new FileMetadataExtractionPolicy(AllowGpsCoordinates: false),
            _ => Task.FromResult(Result<Stream>.Success(new MemoryStream(pdfBytes))));

        result.IsSuccess.Should().BeTrue();
        result.Value.Metadata.Should().NotBeNull();
        result.Value.Metadata!.PageCount.Should().Be(2);
        result.Value.Metadata.IsEncrypted.Should().BeFalse();
        result.Value.Traces.Should().ContainSingle(t => t.Descriptor.EngineId == PdfFileInspector.Id);
    }

    [Fact]
    public async Task InspectorCoordinator_Should_Enforce_Gps_DualGate_Strip_DefenceInDepth()
    {
        var leakyInspector = new LeakyGpsStubInspector();
        var coordinator = new FileInspectorCoordinator([leakyInspector]);
        var input = new FileInspectionInput(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "photo.jpg", ".jpg", "image/jpeg", 16, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });

        var blocked = await coordinator.InspectAsync(input, new FileMetadataExtractionPolicy(AllowGpsCoordinates: false));
        blocked.Value.Metadata!.Width.Should().Be(1920);
        blocked.Value.Metadata.Latitude.Should().BeNull();
        blocked.Value.Metadata.Longitude.Should().BeNull();

        var allowed = await coordinator.InspectAsync(input, new FileMetadataExtractionPolicy(AllowGpsCoordinates: true));
        allowed.Value.Metadata!.Latitude.Should().Be(51.5074);
        allowed.Value.Metadata.Longitude.Should().Be(-0.1278);
    }

    private sealed class LeakyGpsStubInspector : IFileInspector
    {
        public string InspectorId => "stub-gps-inspector";
        public IReadOnlyCollection<string> SupportedExtensions => [".jpg"];
        public IReadOnlyCollection<string> SupportedContentTypes => ["image/jpeg"];
        public bool RequiresSeekableStream => false;
        public WorkflowEngineDescriptor Descriptor { get; } = new("stub-gps-inspector", "Stub GPS", ValidationEngineKinds.FileInspector, "Test");

        public Task<Result<FileExtractedMetadata?>> InspectAsync(
            FileInspectionInput input,
            Stream? seekableStream,
            FileMetadataExtractionPolicy policy,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Result<FileExtractedMetadata?>.Success(new FileExtractedMetadata
            {
                Width = 1920,
                Height = 1080,
                Latitude = 51.5074,
                Longitude = -0.1278
            }));
        }
    }

    private static byte[] BuildZipBytes(params (string EntryName, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private static byte[] BuildMinimalValidPng(int width, int height)
    {
        using var ms = new MemoryStream();
        // PNG signature
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        // IHDR chunk (13 bytes data)
        var ihdr = new byte[13];
        WriteBigEndianInt32(ihdr, 0, width);
        WriteBigEndianInt32(ihdr, 4, height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // RGB color type
        WritePngChunk(ms, "IHDR", ihdr);
        // IEND chunk
        WritePngChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteBigEndianInt32(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)((value >> 24) & 0xFF);
        buf[offset + 1] = (byte)((value >> 16) & 0xFF);
        buf[offset + 2] = (byte)((value >> 8) & 0xFF);
        buf[offset + 3] = (byte)(value & 0xFF);
    }

    private static void WritePngChunk(Stream ms, string type, byte[] data)
    {
        var lenBytes = new byte[4];
        WriteBigEndianInt32(lenBytes, 0, data.Length);
        ms.Write(lenBytes);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        ms.Write(typeBytes);
        ms.Write(data);
        // Dummy 4-byte CRC (MetadataExtractor reads IHDR dimensions without rejecting CRC)
        ms.Write([0, 0, 0, 0]);
    }

    private static byte[] BuildMinimalTwoPagePdf()
    {
        var sb = new StringBuilder();
        var offsets = new List<int>();
        sb.Append("%PDF-1.4\n");

        void AddObj(int num, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{num} 0 obj\n{body}\nendobj\n");
        }

        AddObj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        AddObj(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>");
        AddObj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        AddObj(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");

        var xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {offsets.Count + 1}\n");
        sb.Append("0000000000 65535 f \n");
        foreach (var off in offsets)
        {
            sb.Append($"{off:D10} 00000 n \n");
        }

        sb.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
