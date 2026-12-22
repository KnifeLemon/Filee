// Word backup copies (.wbk, #1840): a DOCX (ZIP with word/document.xml) or a Word 97–2003 DOC (OLE) is detected by
// its first bytes and copied unchanged under its inner format, then converted on along the normal DOCX / DOC routes.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Office;

namespace Filee.Engines.Tests;

public sealed class WordBackupTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly byte[] OleHeader = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    private string WriteDocxBackup(string name, string text = "Hello from Word backup")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        new DocxBuilder().Paragraph(DocxBuilder.P(DocxBuilder.R(text))).Save(path);
        return path;
    }

    private string WriteBytes(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] ZipWith(string entryName, string content)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(entryName).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
        return stream.ToArray();
    }

    private static void AssertDone(ConversionJob job) =>
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));

    [Fact]
    public async Task Zip_backup_resolves_to_docx_and_copies_unchanged()
    {
        var wbk = WriteDocxBackup("Backup of Report.wbk");
        var expected = await File.ReadAllBytesAsync(wbk, TestContext.Current.CancellationToken);
        var converter = new WordBackupConverter();

        Assert.Equal("docx", converter.InnerFormat(wbk, "wbk"));

        var job = await fx.ConvertAsync([wbk], new Preset { TargetFormat = "docx" });

        AssertDone(job);
        var output = job.Outputs.Single();
        Assert.Equal(Path.Combine(Path.GetDirectoryName(wbk)!, "Backup of Report.docx"), output);
        Assert.Equal(expected, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.True(File.Exists(wbk));
    }

    [Fact]
    public async Task Ole_backup_resolves_to_doc_and_copies_unchanged()
    {
        var expected = OleHeader.Concat(Encoding.ASCII.GetBytes("legacy-word-97-2003-payload")).ToArray();
        var wbk = WriteBytes("Backup of Legacy.wbk", expected);
        var converter = new WordBackupConverter();

        Assert.Equal("doc", converter.InnerFormat(wbk, "wbk"));

        var job = await fx.ConvertAsync([wbk], new Preset { TargetFormat = "doc" });

        AssertDone(job);
        var output = job.Outputs.Single();
        Assert.Equal(Path.Combine(Path.GetDirectoryName(wbk)!, "Backup of Legacy.doc"), output);
        Assert.Equal(expected, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.True(File.Exists(wbk));
    }

    [Fact]
    public async Task Non_word_inputs_are_refused_with_error_wbk_not_word()
    {
        var converter = new WordBackupConverter();
        var random = WriteBytes("random.wbk", [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09]);
        var empty = WriteBytes("empty.wbk", []);
        var plainZip = WriteBytes("archive.wbk", ZipWith("readme.txt", "not a word document"));
        var brokenZip = WriteBytes("broken.wbk", "PK\x03\x04not-a-valid-zip-body"u8.ToArray());

        foreach (var bad in new[] { random, empty, plainZip, brokenZip })
        {
            var ex = Assert.Throws<ConversionRefusedException>(() => converter.InnerFormat(bad, "wbk"));
            Assert.Equal("error.wbk_not_word", ex.ErrorKey);
            Assert.Null(ex.Detail);
        }

        foreach (var bad in new[] { random, plainZip, brokenZip })
        {
            var job = await fx.ConvertAsync([bad], new Preset { TargetFormat = "docx" });
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal("error.wbk_not_word", job.Files.Single().ErrorKey);
            Assert.Null(job.Files.Single().ErrorDetail);
        }
    }

    [Fact]
    public async Task Refused_conversion_does_not_destroy_an_existing_output_file()
    {
        var folder = fx.NewFolder();
        var bad = Path.Combine(folder, "Report.wbk");
        var existing = Path.Combine(folder, "Report.docx");
        await File.WriteAllBytesAsync(bad, ZipWith("readme.txt", "not word"), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(existing, "keep-me", TestContext.Current.CancellationToken);

        var preset = new Preset
        {
            TargetFormat = "docx",
            Output = { Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([bad], preset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.wbk_not_word", job.Files.Single().ErrorKey);
        Assert.True(File.Exists(existing));
        Assert.Equal("keep-me", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));

        // Direct step call with mismatched target format also leaves an existing output untouched.
        var ole = Path.Combine(folder, "Legacy.wbk");
        var existingDocx = Path.Combine(folder, "Legacy.docx");
        await File.WriteAllBytesAsync(ole, [.. OleHeader, 1, 2, 3, 4], TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(existingDocx, "still-here", TestContext.Current.CancellationToken);

        var converter = new WordBackupConverter();
        var step = new ConversionStep(ole, "wbk", "docx", preset, new FixedAllocator(existingDocx), fx.NewFolder());
        var ex = await Assert.ThrowsAsync<ConversionRefusedException>(() => converter.ConvertAsync(step, null, TestContext.Current.CancellationToken));
        Assert.Equal("error.wbk_not_word", ex.ErrorKey);
        Assert.Equal("still-here", await File.ReadAllTextAsync(existingDocx, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Zip_backup_converts_end_to_end_to_txt_and_md_through_the_planner()
    {
        var wbk = WriteDocxBackup("Meeting Notes.wbk", "Quarterly review action items");

        var toTxt = await fx.ConvertAsync([wbk], new Preset { TargetFormat = "txt" });
        AssertDone(toTxt);
        var txtPath = toTxt.Outputs.Single();
        Assert.Equal("Meeting Notes.txt", Path.GetFileName(txtPath));
        Assert.Contains("Quarterly review action items", await File.ReadAllTextAsync(txtPath, TestContext.Current.CancellationToken));

        var toMd = await fx.ConvertAsync([wbk], new Preset { TargetFormat = "md" });
        AssertDone(toMd);
        var mdPath = toMd.Outputs.Single();
        Assert.Equal("Meeting Notes.md", Path.GetFileName(mdPath));
        Assert.Contains("Quarterly review action items", await File.ReadAllTextAsync(mdPath, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Backup of Letter.wbk")]
    [InlineData("Letter.doc.bak")]
    public async Task A_word_97_backup_goes_to_the_built_in_doc_reader(string name)
    {
        var backup = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(backup, new DocBuilder().Paragraph(new DocBuilder.Run("Dear reader of backups")).Build());
        var opener = fx.Converters.OfType<IEnvelopeOpener>().Single(o => o.Opens(name[^3..]));
        Assert.Equal("doc", opener.InnerFormat(backup, name[^3..]));

        // Every step is Filee's own (to PDF: FileeRendererConverterTests).
        foreach (var target in new[] { "docx", "hwpx", "txt", "md" })
        {
            var route = fx.Catalog.CreatePlanner([]).PlanThrough(name[^3..], "doc", target);
            Assert.NotNull(route);
            Assert.DoesNotContain(route.Steps, s => s.Converter.Id is "libreoffice" or "pandoc");
        }

        var job = await fx.ConvertAsync([backup], new Preset { TargetFormat = "txt" });
        AssertDone(job);
        Assert.Contains("Dear reader of backups", await File.ReadAllTextAsync(job.Outputs.Single(), TestContext.Current.CancellationToken));
    }

    private sealed class FixedAllocator(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
