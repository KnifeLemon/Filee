// Generic backup copies (.bak, #1085): format detection from the first bytes (plus bounded ZIP and OLE inspection),
// registration invariants, end-to-end conversion through JobQueue, output naming, and refusal of unknown files.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Formats;
using ImageMagick;
using PdfSharp.Pdf;

namespace Filee.Engines.Tests;

public sealed class BackupTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private string WriteBytes(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] MakeZip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }

    private static byte[] MakeGzip(string content)
    {
        using var stream = new MemoryStream();
        using (var gz = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            gz.Write(bytes, 0, bytes.Length);
        }
        return stream.ToArray();
    }

    private static byte[] MakeMinimalPdf()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    private static byte[] MakeBmpHeader(uint fileSize = 54, uint pixelOffset = 54, uint dibSize = 40)
    {
        var bytes = new byte[18];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), fileSize);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10), pixelOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14), dibSize);
        return bytes;
    }

    private static byte[] MakeFtyp(string majorBrand, params string[] compatibleBrands)
    {
        var size = 16 + compatibleBrands.Length * 4;
        var bytes = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0), (uint)size);
        Encoding.ASCII.GetBytes("ftyp", bytes.AsSpan(4, 4));
        Encoding.ASCII.GetBytes(majorBrand, bytes.AsSpan(8, 4));
        for (var i = 0; i < compatibleBrands.Length; i++)
            Encoding.ASCII.GetBytes(compatibleBrands[i], bytes.AsSpan(16 + i * 4, 4));
        return bytes;
    }

    private static byte[] MakeRiff(string formType)
    {
        var bytes = new byte[16];
        Encoding.ASCII.GetBytes("RIFF", bytes.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 8);
        Encoding.ASCII.GetBytes(formType, bytes.AsSpan(8, 4));
        return bytes;
    }

    private static byte[] MakeEbml(string? docType = null)
    {
        byte[] header = [0x1A, 0x45, 0xDF, 0xA3, 0x9F];
        if (docType is null)
            return header;
        var text = Encoding.ASCII.GetBytes(docType);
        return [.. header, 0x42, 0x82, (byte)(0x80 | text.Length), .. text];
    }

    private static void AssertDone(ConversionJob job) =>
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));

    [Fact]
    public void Converter_is_registered_and_every_edge_targets_a_registered_format()
    {
        var converter = Assert.IsType<BackupConverter>(fx.Catalog.All.Single(c => c.Id == "backup"));
        Assert.True(converter.Opens("bak"));
        Assert.True(converter.Opens("BAK"));
        Assert.False(converter.Opens("wbk"));
        Assert.False(converter.Opens("p7m"));
        Assert.True(converter.GetStatus().IsAvailable);
        Assert.NotEmpty(converter.Edges);

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var edge in converter.Edges)
        {
            Assert.Equal("bak", edge.From);
            Assert.NotEqual("bak", edge.To);
            Assert.NotNull(FormatRegistry.FindById(edge.To));
            Assert.True(targets.Add(edge.To), $"Duplicate edge bak -> {edge.To}");
        }
    }

    [Fact]
    public void DetectKind_recognises_flat_signatures_and_container_subtypes()
    {
        var realPng = EngineFixture.MakeImage(fx.NewFolder(), "real.bak", MagickFormat.Png, 64, 64);
        var realBmp = EngineFixture.MakeImage(fx.NewFolder(), "realbmp.bak", MagickFormat.Bmp, 64, 64);

        Assert.Equal("pdf", BackupConverter.DetectKind(WriteBytes("a.bak", MakeMinimalPdf())));
        Assert.Equal("png", BackupConverter.DetectKind(realPng));
        Assert.Equal("jpg", BackupConverter.DetectKind(WriteBytes("jpg.bak", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10])));
        Assert.Equal("gif", BackupConverter.DetectKind(WriteBytes("gif87.bak", "GIF87a\x01\x00\x01\x00"u8.ToArray())));
        Assert.Equal("gif", BackupConverter.DetectKind(WriteBytes("gif89.bak", "GIF89a\x01\x00\x01\x00"u8.ToArray())));
        Assert.Equal("bmp", BackupConverter.DetectKind(realBmp));
        Assert.Equal("bmp", BackupConverter.DetectKind(WriteBytes("bmp.bak", MakeBmpHeader())));
        Assert.Equal("tiff", BackupConverter.DetectKind(WriteBytes("tif-le.bak", [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00])));
        Assert.Equal("tiff", BackupConverter.DetectKind(WriteBytes("tif-be.bak", [0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x08])));

        Assert.Equal("webp", BackupConverter.DetectKind(WriteBytes("webp.bak", MakeRiff("WEBP"))));
        Assert.Equal("wav", BackupConverter.DetectKind(WriteBytes("wav.bak", MakeRiff("WAVE"))));
        Assert.Equal("avi", BackupConverter.DetectKind(WriteBytes("avi.bak", MakeRiff("AVI "))));

        Assert.Equal("rtf", BackupConverter.DetectKind(WriteBytes("rtf.bak", @"{\rtf1\ansi Hello}"u8.ToArray())));
        Assert.Equal("mp3", BackupConverter.DetectKind(WriteBytes("id3.bak", [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, 0x10])));
        Assert.Equal("mp3", BackupConverter.DetectKind(WriteBytes("mp3sync.bak", [0xFF, 0xFB, 0x90, 0x00])));
        Assert.Equal("mp3", BackupConverter.DetectKind(WriteBytes("mp3v2.bak", [0xFF, 0xF3, 0x40, 0x00])));
        Assert.Equal("flac", BackupConverter.DetectKind(WriteBytes("flac.bak", "fLaC\x00\x00\x00\x22"u8.ToArray())));
        Assert.Equal("ogg", BackupConverter.DetectKind(WriteBytes("ogg.bak", "OggS\x00\x02"u8.ToArray())));

        Assert.Equal("mp4", BackupConverter.DetectKind(WriteBytes("mp4.bak", MakeFtyp("isom", "isom", "mp41"))));
        Assert.Equal("mov", BackupConverter.DetectKind(WriteBytes("mov.bak", MakeFtyp("qt  ", "qt  "))));
        Assert.Equal("m4a", BackupConverter.DetectKind(WriteBytes("m4a.bak", MakeFtyp("M4A ", "M4A ", "isom"))));
        Assert.Equal("heic", BackupConverter.DetectKind(WriteBytes("heic.bak", MakeFtyp("heic", "mif1", "heic"))));
        Assert.Equal("heic", BackupConverter.DetectKind(WriteBytes("mif1.bak", MakeFtyp("mif1", "heic"))));
        Assert.Equal("avif", BackupConverter.DetectKind(WriteBytes("avif.bak", MakeFtyp("avif", "mif1"))));
        Assert.Equal("avif", BackupConverter.DetectKind(WriteBytes("mif1avif.bak", MakeFtyp("mif1", "avif"))));

        Assert.Equal("mkv", BackupConverter.DetectKind(WriteBytes("ebml.bak", MakeEbml())));
        Assert.Equal("mkv", BackupConverter.DetectKind(WriteBytes("mkv.bak", MakeEbml("matroska"))));
        Assert.Equal("webm", BackupConverter.DetectKind(WriteBytes("webm.bak", MakeEbml("webm"))));

        Assert.Equal("7z", BackupConverter.DetectKind(WriteBytes("7z.bak", [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04])));
        Assert.Equal("rar", BackupConverter.DetectKind(WriteBytes("rar4.bak", [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00, 0xCF])));
        Assert.Equal("rar", BackupConverter.DetectKind(WriteBytes("rar5.bak", [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00])));
        Assert.Equal("gz", BackupConverter.DetectKind(WriteBytes("gz.bak", MakeGzip("hello backup"))));
        Assert.Equal("dwg", BackupConverter.DetectKind(WriteBytes("dwg.bak", "AC1032\x00\x00"u8.ToArray())));
    }

    [Fact]
    public void DetectKind_recognises_zip_subtypes_and_plain_zip()
    {
        Assert.Equal("docx", BackupConverter.DetectKind(WriteBytes("d.bak", MakeZip(("word/document.xml", "<w:document/>")))));
        Assert.Equal("xlsx", BackupConverter.DetectKind(WriteBytes("x.bak", MakeZip(("xl/workbook.xml", "<workbook/>")))));
        Assert.Equal("xlsb", BackupConverter.DetectKind(WriteBytes("xb.bak", MakeZip(("xl/workbook.bin", "x")))));
        Assert.Equal("pptx", BackupConverter.DetectKind(WriteBytes("p.bak", MakeZip(("ppt/presentation.xml", "<p:presentation/>")))));
        Assert.Equal("odt", BackupConverter.DetectKind(WriteBytes("odt.bak", MakeZip(("mimetype", "application/vnd.oasis.opendocument.text"), ("content.xml", "<x/>")))));
        Assert.Equal("ods", BackupConverter.DetectKind(WriteBytes("ods.bak", MakeZip(("mimetype", "application/vnd.oasis.opendocument.spreadsheet"), ("content.xml", "<x/>")))));
        Assert.Equal("odp", BackupConverter.DetectKind(WriteBytes("odp.bak", MakeZip(("mimetype", "application/vnd.oasis.opendocument.presentation"), ("content.xml", "<x/>")))));
        Assert.Equal("epub", BackupConverter.DetectKind(WriteBytes("epub.bak", MakeZip(("mimetype", "application/epub+zip"), ("META-INF/container.xml", "<x/>")))));
        Assert.Equal("zip", BackupConverter.DetectKind(WriteBytes("zip.bak", MakeZip(("readme.txt", "plain archive")))));
        Assert.Null(BackupConverter.DetectKind(WriteBytes("broken-zip.bak", "PK\x03\x04not-a-valid-zip"u8.ToArray())));
    }

    [Fact]
    public void DetectKind_recognises_ole_office_streams_and_refuses_other_ole_containers()
    {
        var docPath = Path.Combine(fx.NewFolder(), "doc.bak");
        MsiBuilder.WriteCompoundFile(docPath, [("WordDocument", [1, 2, 3, 4])]);
        Assert.Equal("doc", BackupConverter.DetectKind(docPath));

        var xlsWorkbook = Path.Combine(fx.NewFolder(), "xls1.bak");
        MsiBuilder.WriteCompoundFile(xlsWorkbook, [("Workbook", [1, 2, 3, 4])]);
        Assert.Equal("xls", BackupConverter.DetectKind(xlsWorkbook));

        var xlsBook = Path.Combine(fx.NewFolder(), "xls2.bak");
        MsiBuilder.WriteCompoundFile(xlsBook, [("Book", [1, 2, 3, 4])]);
        Assert.Equal("xls", BackupConverter.DetectKind(xlsBook));

        var pptPath = Path.Combine(fx.NewFolder(), "ppt.bak");
        MsiBuilder.WriteCompoundFile(pptPath, [("PowerPoint Document", [1, 2, 3, 4])]);
        Assert.Equal("ppt", BackupConverter.DetectKind(pptPath));

        // Encrypted OOXML and Outlook MSG are OLE containers without legacy Office streams and must be refused.
        var encrypted = Path.Combine(fx.NewFolder(), "encrypted.bak");
        MsiBuilder.WriteCompoundFile(encrypted, [("EncryptionInfo", [1, 2]), ("EncryptedPackage", [3, 4])]);
        Assert.Null(BackupConverter.DetectKind(encrypted));

        var msg = Path.Combine(fx.NewFolder(), "mail.bak");
        MsiBuilder.WriteCompoundFile(msg, [("__properties_version1.0", [1, 2, 3, 4])]);
        Assert.Null(BackupConverter.DetectKind(msg));

        var truncatedOle = WriteBytes("trunc-ole.bak", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);
        Assert.Null(BackupConverter.DetectKind(truncatedOle));
    }

    [Fact]
    public void DetectKind_returns_null_for_unknown_and_too_short_files()
    {
        byte[][] unknowns =
        [
            [],
            [0x25, 0x50, 0x44, 0x46],                                      // truncated %PDF
            [0x89, 0x50, 0x4E, 0x47],                                      // truncated PNG
            [0xFF, 0xD8],                                                  // truncated JPEG
            [0x1F, 0x8B],                                                  // truncated gzip
            "RIFF\x04\x00\x00\x00WE"u8.ToArray(),                          // truncated RIFF
            MakeRiff("PAL "),                                              // unrelated RIFF subtype
            [0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p'], // truncated ftyp
            [0x00, 0x00, 0x00, 0x08, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m'], // invalid ftyp size < 12
            [(byte)'B', (byte)'M', 0, 0, 0, 0, 1, 0, 0, 0, 54, 0, 0, 0],  // BMP with non-zero reserved field
            MakeBmpHeader(dibSize: 99),                                    // BMP with bogus DIB header size
            [0xFF, 0xF1, 0x50, 0x80],                                      // AAC ADTS (layer 0), not MP3
            MakeFtyp("crx ", "crx ", "isom"),                              // Canon CR3 photo, not MP4
            "AC10 is a lane"u8.ToArray(),                                  // text, not a DWG version
            "TAPE\x00\x00\x00\x00SQL Server backup"u8.ToArray(),           // SQL Server TAPE backup
            "Just some plain text\r\n"u8.ToArray(),                        // plain text
            [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08],              // random binary
        ];

        for (var i = 0; i < unknowns.Length; i++)
        {
            var path = WriteBytes($"unknown-{i}.bak", unknowns[i]);
            Assert.Null(BackupConverter.DetectKind(path));
        }
    }

    [Fact]
    public async Task Png_renamed_to_bak_converts_to_jpg_and_copies_as_png_through_JobQueue()
    {
        var folder = fx.NewFolder();
        var bak = EngineFixture.MakeImage(folder, "photo.bak", MagickFormat.Png, 64, 48);
        var originalBytes = await File.ReadAllBytesAsync(bak, TestContext.Current.CancellationToken);

        var toJpg = await fx.ConvertAsync([bak], new Preset { TargetFormat = "jpg" });
        AssertDone(toJpg);
        var jpgOutput = toJpg.Outputs.Single();
        Assert.Equal(Path.Combine(folder, "photo.jpg"), jpgOutput);
        Assert.Equal([0xFF, 0xD8, 0xFF], (await File.ReadAllBytesAsync(jpgOutput, TestContext.Current.CancellationToken))[..3]);
        Assert.True(File.Exists(bak));

        var same = await fx.ConvertAsync([bak], new Preset { TargetFormat = BuiltInData.SameAsSource });
        AssertDone(same);
        var pngOutput = same.Outputs.Single();
        Assert.Equal(Path.Combine(folder, "photo.png"), pngOutput);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(pngOutput, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Double_extension_bak_drops_bak_and_converts_from_detected_format()
    {
        var pdfBytes = MakeMinimalPdf();
        var pdfBak = WriteBytes("report.pdf.bak", pdfBytes);

        var asPdf = await fx.ConvertAsync([pdfBak], new Preset { TargetFormat = "pdf" });
        AssertDone(asPdf);
        var pdfOutput = asPdf.Outputs.Single();
        Assert.Equal(Path.Combine(Path.GetDirectoryName(pdfBak)!, "report.pdf"), pdfOutput);
        Assert.Equal(pdfBytes, await File.ReadAllBytesAsync(pdfOutput, TestContext.Current.CancellationToken));

        var asPng = await fx.ConvertAsync([pdfBak], new Preset { TargetFormat = "png" });
        AssertDone(asPng);
        var pngOutput = asPng.Outputs.Single();
        Assert.Equal("report.png", Path.GetFileName(pngOutput));
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], (await File.ReadAllBytesAsync(pngOutput, TestContext.Current.CancellationToken))[..4]);

        var docxBak = Path.Combine(fx.NewFolder(), "notes.docx.bak");
        new DocxBuilder().Paragraph(DocxBuilder.P(DocxBuilder.R("Backup text round-trip"))).Save(docxBak);
        var asTxt = await fx.ConvertAsync([docxBak], new Preset { TargetFormat = "txt" });
        AssertDone(asTxt);
        var txtOutput = asTxt.Outputs.Single();
        Assert.Equal("notes.txt", Path.GetFileName(txtOutput));
        Assert.Contains("Backup text round-trip", await File.ReadAllTextAsync(txtOutput, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AutoCAD_backup_converts_as_the_drawing_it_is()
    {
        var bak = Path.Combine(fx.NewFolder(), "plan.bak");
        using (var file = File.Create(bak))
            ACadSharp.IO.DwgWriter.Write(file, CadBuilder.Sample());

        var asDxf = await fx.ConvertAsync([bak], new Preset { TargetFormat = "dxf" });
        AssertDone(asDxf);
        var dxf = asDxf.Outputs.Single();
        Assert.Equal("plan.dxf", Path.GetFileName(dxf));
        Assert.Equal(CadBuilder.Census(CadBuilder.Sample()), CadBuilder.Census(ACadSharp.IO.DxfReader.Read(dxf)));
    }

    [Fact]
    public async Task Unknown_bak_is_refused_with_error_bak_unknown_format_and_preserves_existing_output()
    {
        var folder = fx.NewFolder();
        var tape = Path.Combine(folder, "db.bak");
        var existing = Path.Combine(folder, "db.pdf");
        await File.WriteAllBytesAsync(tape, "TAPE\x00\x00\x00\x00SQL backup"u8.ToArray(), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(existing, "keep-me", TestContext.Current.CancellationToken);

        var preset = new Preset
        {
            TargetFormat = "pdf",
            Output = { Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([tape], preset);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.bak_unknown_format", job.Files.Single().ErrorKey);
        Assert.Null(job.Files.Single().ErrorDetail);
        Assert.Equal("keep-me", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));

        // Direct step call with mismatched target format also refuses without touching the destination.
        var pngBak = EngineFixture.MakeImage(folder, "pic.bak", MagickFormat.Png, 64, 64);
        var existingPdf = Path.Combine(folder, "pic.pdf");
        await File.WriteAllTextAsync(existingPdf, "still-here", TestContext.Current.CancellationToken);

        var converter = new BackupConverter();
        var step = new ConversionStep(pngBak, "bak", "pdf", preset, new FixedAllocator(existingPdf), fx.NewFolder());
        var ex = await Assert.ThrowsAsync<ConversionRefusedException>(() => converter.ConvertAsync(step, null, TestContext.Current.CancellationToken));
        Assert.Equal("error.bak_unknown_format", ex.ErrorKey);
        Assert.Equal("still-here", await File.ReadAllTextAsync(existingPdf, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void DetectKind_uses_compatible_inner_extension_as_hint_for_camera_raw()
    {
        byte[] tiffLe = [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00];
        byte[] tiffBe = [0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x08];
        var cr3 = MakeFtyp("crx ", "crx ", "isom");

        // TIFF-based camera RAW inner extensions (case-insensitive, from FormatRegistry) route to "raw".
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("photo.cr2.bak", tiffLe)));
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("IMG.NEF.bak", tiffLe)));
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("IMG_BE.NEF.BAK", tiffBe)));
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("photo.dng.bak", tiffLe)));
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("photo.arw.bak", tiffLe)));
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("photo.cr2.bak.bak", tiffLe)));

        // Canon CR3 uses ISO BMFF with major brand "crx ", not TIFF.
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("photo.cr3.bak", cr3)));
        Assert.Equal("raw", BackupConverter.DetectKind(WriteBytes("IMG.CR3.BAK", cr3)));
        Assert.Equal("tiff", BackupConverter.DetectKind(WriteBytes("photo.cr3.bak", tiffLe)));
        Assert.Null(BackupConverter.DetectKind(WriteBytes("photo.cr2.bak", cr3)));

        // Plain TIFF backups and directory names keep today's TIFF result.
        Assert.Equal("tiff", BackupConverter.DetectKind(WriteBytes("scan.bak", tiffLe)));
        Assert.Equal("tiff", BackupConverter.DetectKind(WriteBytes("scan-be.bak", tiffBe)));
        Assert.Equal("tiff", BackupConverter.DetectKind(WriteBytes("scan.tif.bak", tiffLe)));
        Assert.Equal("tiff", BackupConverter.DetectKind(WriteBytes("scan.tiff.bak", tiffBe)));

        var misleadingDir = Path.Combine(fx.NewFolder(), "export.cr2");
        Directory.CreateDirectory(misleadingDir);
        var plainInDir = Path.Combine(misleadingDir, "scan.bak");
        File.WriteAllBytes(plainInDir, tiffLe);
        Assert.Equal("tiff", BackupConverter.DetectKind(plainInDir));
    }

    [Fact]
    public void DetectKind_lets_content_win_when_inner_extension_disagrees()
    {
        var zip = MakeZip(("readme.txt", "plain archive"));
        var png = EngineFixture.MakeImage(fx.NewFolder(), "photo.cr2.bak", MagickFormat.Png, 64, 64);

        Assert.Equal("zip", BackupConverter.DetectKind(WriteBytes("photo.cr2.bak", zip)));
        Assert.Equal("png", BackupConverter.DetectKind(png));
        Assert.Equal("png", BackupConverter.DetectKind(WriteBytes("photo.nef.bak", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])));
        Assert.Equal("png", BackupConverter.DetectKind(WriteBytes("photo.cr3.bak", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])));
        Assert.Equal("mp4", BackupConverter.DetectKind(WriteBytes("photo.cr3.bak", MakeFtyp("isom", "isom", "mp41"))));
        Assert.Null(BackupConverter.DetectKind(WriteBytes("photo.dng.bak", "not a raw file"u8.ToArray())));
    }

    [Fact]
    public async Task Camera_raw_bak_routes_through_raw_edges_and_develops_through_JobQueue()
    {
        var converter = Assert.IsType<BackupConverter>(fx.Catalog.All.Single(c => c.Id == "backup"));
        var planner = new RoutePlanner(fx.Catalog.All);
        byte[] tiffLe = [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00];
        var cr3 = MakeFtyp("crx ", "crx ", "isom");

        foreach (var path in new[]
        {
            WriteBytes("photo.cr2.bak", tiffLe),
            WriteBytes("IMG.NEF.bak", tiffLe),
            WriteBytes("photo.dng.bak", tiffLe),
            WriteBytes("photo.cr3.bak", cr3),
        })
        {
            var inner = converter.InnerFormat(path, "bak");
            Assert.Equal("raw", inner);
            var route = planner.PlanThrough("bak", inner, "png");
            Assert.NotNull(route);
            Assert.Equal([("bak", "raw"), ("raw", "png")], route.Steps.Select(s => (s.From, s.To)));
            Assert.Equal(["backup", "magick"], route.Steps.Select(s => s.Converter.Id));
        }

        // Real Bayer DNG inside .bak develops through LibRaw (RAW white balance applies, which plain TIFF would ignore).
        var dngBytes = GraphicsBuilders.BayerDng(48, 32);
        var dngBak = WriteBytes("photo.dng.bak", dngBytes);

        var asShot = await fx.ConvertAsync([dngBak], new Preset
        {
            TargetFormat = "png",
            Image = new ImageOptions { Raw = new RawDevelopOptions { WhiteBalance = RawWhiteBalance.AsShot } },
        });
        AssertDone(asShot);
        var asShotPng = asShot.Outputs.Single();
        Assert.Equal("photo.png", Path.GetFileName(asShotPng));

        var autoWb = await fx.ConvertAsync([dngBak], new Preset
        {
            TargetFormat = "png",
            Image = new ImageOptions { Raw = new RawDevelopOptions { WhiteBalance = RawWhiteBalance.Auto } },
        });
        AssertDone(autoWb);
        var autoWbPng = autoWb.Outputs.Single();

        using var asShotImg = new MagickImage(asShotPng);
        using var autoWbImg = new MagickImage(autoWbPng);
        Assert.NotEqual(
            asShotImg.GetPixels().ToByteArray(PixelMapping.RGB)!,
            autoWbImg.GetPixels().ToByteArray(PixelMapping.RGB)!);

        // SameAsSource restores the original inner RAW extension rather than generic ".raw".
        var same = await fx.ConvertAsync([dngBak], new Preset { TargetFormat = BuiltInData.SameAsSource });
        AssertDone(same);
        var restored = same.Outputs.Single();
        Assert.Equal(Path.Combine(Path.GetDirectoryName(dngBak)!, "photo.dng"), restored);
        Assert.Equal(dngBytes, await File.ReadAllBytesAsync(restored, TestContext.Current.CancellationToken));

        // When content disagrees with a RAW inner extension, conversion follows the content.
        var pngFolder = fx.NewFolder();
        var pngAsCr2Bak = EngineFixture.MakeImage(pngFolder, "photo.cr2.bak", MagickFormat.Png, 64, 64);
        var pngBytes = await File.ReadAllBytesAsync(pngAsCr2Bak, TestContext.Current.CancellationToken);
        var samePng = await fx.ConvertAsync([pngAsCr2Bak], new Preset { TargetFormat = BuiltInData.SameAsSource });
        AssertDone(samePng);
        Assert.Equal(Path.Combine(pngFolder, "photo.png"), samePng.Outputs.Single());
        Assert.Equal(pngBytes, await File.ReadAllBytesAsync(samePng.Outputs.Single(), TestContext.Current.CancellationToken));
    }

    private sealed class FixedAllocator(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
