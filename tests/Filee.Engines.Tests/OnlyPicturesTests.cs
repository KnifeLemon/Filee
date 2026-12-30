// Files made of pictures alone (scans, photos, comics, Word and PowerPoint files of page pictures) converted to text
// formats with the real engines (#2451): which files count as such, and what the conversion says.

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using ImageMagick;

namespace Filee.Engines.Tests;

public class OnlyPicturesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Picture = "q 595 0 0 842 0 0 cm /Im1 Do Q\n";
    private const string Visible = "BT /F1 10 Tf 0 Tr 40 800 Td (Page of the report) Tj ET\n";
    private const string Hidden = "BT /F1 10 Tf 3 Tr 40 800 Td (Recognized words) Tj ET\n";
    private const string Spaces = "BT /F1 10 Tf 0 Tr 40 800 Td (   ) Tj ET\n";
    private const string Sideways = "BT /F1 10 Tf 0 Tr 0 1 -1 0 40 300 Tm (arXiv 2026) Tj ET\n";
    private const string Drawing = "0 0 0 RG 40 40 m 200 200 l S\n";

    /// <summary>A PDF of A4 pages with the given content streams; /Im1 is a picture and /F1 Helvetica.</summary>
    private string Pdf(string name, params string[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', pages.Select((_, i) => $"{5 + i * 2} 0 R"))}] /Count {pages.Length} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            RawPdf.Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8", "È"),
        };
        for (var i = 0; i < pages.Length; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents {6 + i * 2} 0 R " +
                        "/Resources << /Font << /F1 3 0 R >> /XObject << /Im1 4 0 R >> >> >>");
            objects.Add(RawPdf.Stream("", pages[i]));
        }
        return RawPdf.Write(Path.Combine(fx.NewFolder(), name), objects);
    }

    /// <summary>A Word file with a picture and a paragraph.</summary>
    private string PictureDocx(string name, string paragraph = "<w:p/>")
    {
        var builder = new DocxBuilder();
        builder.Image(EbookBuilders.Png(8, 8, MagickColors.Coral));
        return builder.Paragraph(paragraph).Save(Path.Combine(fx.NewFolder(), name));
    }

    private static bool? Check(string path, string from, string to = "docx", Action<Preset>? set = null)
    {
        var preset = new Preset { TargetFormat = to };
        set?.Invoke(preset);
        return PictureFiles.HoldsOnlyPictures(path, from, to, preset, TestContext.Current.CancellationToken);
    }

    private async Task<FileResult> ConvertAsync(string path, string target, Action<Preset>? set = null)
    {
        var preset = new Preset { TargetFormat = target };
        set?.Invoke(preset);
        return (await fx.ConvertAsync([path], preset)).Files.Single();
    }

    // ───────────────────────── Which files ─────────────────────────

    [Fact]
    public void A_pdf_is_only_pictures_when_no_page_has_text()
    {
        Assert.True(Check(Pdf("scan.pdf", Picture, Picture), "pdf"));
        Assert.True(Check(Pdf("spaces.pdf", Picture + Spaces), "pdf"));
        Assert.True(Check(Pdf("drawing.pdf", Drawing), "pdf")); // letters drawn as shapes
        Assert.True(Check(Pdf("scan-and-blank.pdf", "", Picture), "pdf"));
        Assert.False(Check(Pdf("mixed.pdf", Picture, Visible), "pdf"));
        Assert.False(Check(Pdf("stamped.pdf", Picture + Visible), "pdf"));
        Assert.False(Check(Pdf("blank.pdf", "", ""), "pdf"));
        Assert.False(Check(Pdf("late.pdf", Picture, Picture, Visible), "pdf"));
        Assert.False(Check(Pdf("late.pdf", Picture, Visible), "pdf", "docx", p => p.Pdf.PageRange = "1")); // slides only
    }

    [Theory]
    [InlineData("q 0 0 595 842 re W n Q\n", false)] // a clip, as many programs begin a page with
    [InlineData("1 1 1 rg 0 0 595 842 re f\n", false)] // white paper
    [InlineData("0 0 595 842 re n\n", false)] // never painted
    [InlineData("0.9 0 0 rg 40 40 200 200 re f\n", true)]
    public void A_page_with_nothing_to_see_on_it_is_blank(string content, bool expected) =>
        Assert.Equal(expected, Check(Pdf("page.pdf", content), "pdf"));

    [Fact]
    public void Hidden_text_of_a_scan_counts_only_where_the_conversion_reads_it()
    {
        var searchable = Pdf("searchable.pdf", Picture + Hidden);

        Assert.True(Check(searchable, "pdf", "docx"));
        Assert.False(Check(searchable, "pdf", "docx", p => p.Pdf.Ocr = true));
        Assert.True(Check(searchable, "pdf", "hwpx"));
        Assert.False(Check(searchable, "pdf", "hwpx", p => p.Pdf.Ocr = true));
        Assert.False(Check(searchable, "pdf", "txt"));
        Assert.True(Check(searchable, "pdf", "md"));
        Assert.False(Check(searchable, "pdf", "md", p => p.Pdf.Ocr = true));
        Assert.False(Check(searchable, "pdf", "md", p => p.Document.LeaveOutPictures = true));
        // Picture slides have it in their notes, also when editable ones were asked for and the page can't become one.
        Assert.False(Check(searchable, "pdf", "pptx", p => p.Pdf.EditableSlides = false));
        Assert.False(Check(searchable, "pdf", "pptx", p => p.Pdf.EditableSlides = true));
    }

    /// <summary>The readers leave out text that runs sideways: its page becomes a picture.</summary>
    [Theory]
    [InlineData(Picture + Sideways)] // a stamp up the margin of a scan
    [InlineData(Sideways)]
    [InlineData(Sideways + "BT /F1 8 Tf 0 Tr 300 20 Td (Scanned with an app) Tj ET\n", 3)] // nothing of these is left either
    public async Task Text_that_runs_sideways_does_not_reach_the_result(string content, int pages = 1)
    {
        var path = Pdf("sideways.pdf", [.. Enumerable.Repeat(content, pages)]);

        var md = await ConvertAsync(path, "md");
        Assert.DoesNotContain("arXiv", await File.ReadAllTextAsync(md.Outputs.Single(), TestContext.Current.CancellationToken));
        Assert.Equal("notice.only_pictures_ocr", md.NoticeKey);
        Assert.Equal("error.only_pictures_ocr", (await ConvertAsync(path, "txt")).ErrorKey);
        Assert.False(Check(path, "pdf", "pptx")); // slides keep it as it runs
    }

    /// <summary>What repeats at the edge of the pages is left out as a running foot: a scanner app's stamp.</summary>
    [Theory]
    [InlineData("Scanned with an app", "Scanned with an app", "Scanned with an app", true)]
    [InlineData("1", "2", "3", true)]
    [InlineData("Scanned with an app", null, null, false)] // on one page only it stays
    public async Task A_stamp_on_every_page_does_not_reach_the_result(string first, string? second, string? third, bool left)
    {
        var path = Pdf("stamps.pdf", [.. new[] { first, second, third }.Select(s => Picture + (s is null ? "" : $"BT /F1 8 Tf 0 Tr 40 20 Td ({s}) Tj ET\n"))]);

        var md = await ConvertAsync(path, "md");
        Assert.Equal(!left, (await File.ReadAllTextAsync(md.Outputs.Single(), TestContext.Current.CancellationToken)).Contains(first));
        Assert.Equal(left ? "notice.only_pictures_ocr" : null, md.NoticeKey);
        Assert.Equal(left ? "error.only_pictures_ocr" : null, (await ConvertAsync(path, "txt")).ErrorKey);
        Assert.False(Check(path, "pdf", "pptx")); // slides keep it
    }

    /// <summary>A table with lines is read whole: if it differs from page to page, its text is kept.</summary>
    [Fact]
    public async Task A_ruled_table_at_the_foot_of_the_pages_is_text()
    {
        const string lines = "0 0 0 RG 1 w 40 20 300 40 re S 40 40 m 340 40 l S 190 20 m 190 60 l S\n";
        static string Cell(int x, int y, string text) => $"BT /F1 8 Tf 0 Tr {x} {y} Td ({text}) Tj ET\n";
        var path = Pdf("tables.pdf", [.. new[] { "i", "ii", "iii" }.Select(n =>
            Picture + lines + Cell(45, 46, "Acme Ltd") + Cell(195, 46, "Annual report") + Cell(195, 26, n))]);

        var md = await ConvertAsync(path, "md");

        Assert.Contains("Annual report", await File.ReadAllTextAsync(md.Outputs.Single(), TestContext.Current.CancellationToken));
        Assert.Null(md.NoticeKey);
    }

    [Fact]
    public async Task Blank_pages_with_numbers_are_not_called_pictures()
    {
        var path = Pdf("numbered.pdf", [.. "123".Select(n => $"BT /F1 8 Tf 0 Tr 300 20 Td ({n}) Tj ET\n")]);

        Assert.Null((await ConvertAsync(path, "md")).NoticeKey);
        Assert.Equal("error.no_text", (await ConvertAsync(path, "txt")).ErrorKey);
    }

    /// <summary>
    /// The library looks for what a damaged PDF has lost byte by byte, back and forth: that must not go to the disk
    /// each time, and Cancel must reach it.
    /// </summary>
    [Fact]
    public void A_file_is_read_in_blocks_and_until_cancelled()
    {
        var path = Path.Combine(fx.NewFolder(), "blocks.bin");
        var bytes = new byte[1_000_003];
        new Random(1).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        using var cancel = new CancellationTokenSource();
        using var stream = new BlockStream(path, cancel.Token);

        for (var at = bytes.Length - 1; at > 0; at--)
        {
            stream.Seek(at, SeekOrigin.Begin);
            if (stream.ReadByte() != bytes[at] || stream.Position != at + 1)
                Assert.Fail($"byte {at}");
        }
        Assert.InRange(stream.BlocksRead, 1, 20);
        // The library takes a read that brings less than it asked for as the end of the file.
        foreach (var (at, count) in new[] { (0, bytes.Length + 10), (65_000, 300_000), (999_000, 5_000), (5, 10) })
        {
            stream.Position = at;
            var part = new byte[count];
            var read = stream.Read(part, 0, count);
            Assert.Equal(Math.Min(count, bytes.Length - at), read);
            Assert.True(part.AsSpan(0, read).SequenceEqual(bytes.AsSpan(at, read)));
            Assert.Equal(at + read, stream.Position);
        }
        stream.Position = bytes.Length;
        Assert.Equal(-1, stream.ReadByte());

        cancel.Cancel();
        stream.Position = 0;
        Assert.Throws<OperationCanceledException>(() => stream.ReadByte());
    }

    [Fact]
    public void A_page_larger_than_a_block_is_read_whole()
    {
        var lines = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"40 {i % 800} m 200 {i % 700} l S\n"));

        Assert.True(Check(Pdf("drawing.pdf", lines), "pdf"));
        Assert.False(Check(Pdf("drawing.pdf", lines + Visible.Replace("800", "500")), "pdf"));
    }

    /// <summary>
    /// The library searches all of a file that was cut off, such as a stopped download, before it gives up, and the
    /// conversion does so anyway.
    /// </summary>
    [Fact]
    public void A_file_without_its_end_is_not_searched_for_the_check()
    {
        var path = Pdf("scan.pdf", Picture);
        var bytes = File.ReadAllBytes(path);
        Assert.True(Check(path, "pdf"));

        File.WriteAllBytes(path, [.. bytes, .. new byte[3000]]); // something after the end does no harm
        Assert.True(Check(path, "pdf"));

        File.WriteAllBytes(path, bytes[..bytes.AsSpan().LastIndexOf("startxref"u8)]);
        Assert.Null(Check(path, "pdf"));
    }

    [Fact]
    public void Hidden_text_under_a_stamp_on_every_page_counts_where_it_is_read()
    {
        const string page = Picture + "BT /F1 8 Tf 0 Tr 40 20 Td (Scanned with an app) Tj ET\nBT /F1 10 Tf 3 Tr 40 500 Td (Recognized words) Tj ET\n";
        var path = Pdf("both.pdf", page, page, page);

        Assert.True(Check(path, "pdf", "docx"));
        Assert.False(Check(path, "pdf", "txt"));
    }

    [Fact]
    public async Task Text_in_a_clipping_mode_counts_as_the_reader_takes_it()
    {
        var clipped = Pdf("clipped.pdf", Picture + Hidden.Replace("3 Tr", "7 Tr"));

        var file = await ConvertAsync(clipped, "md");

        Assert.Contains("Recognized words", await File.ReadAllTextAsync(file.Outputs.Single(), TestContext.Current.CancellationToken));
        Assert.Null(file.NoticeKey);
    }

    [Theory]
    [InlineData("1", "notice.only_pictures")]
    [InlineData("2", null)]
    [InlineData("", null)]
    public async Task Slides_of_some_pages_go_by_those_pages(string range, string? notice)
    {
        var file = await ConvertAsync(Pdf("mixed.pdf", Picture, Visible), "pptx", p => p.Pdf.PageRange = range);

        Assert.Equal(FileState.Done, file.State);
        Assert.Equal(notice, file.NoticeKey);
    }

    [Theory]
    [InlineData("<w:p/>", true)]
    [InlineData("<w:p><w:r><w:t> </w:t></w:r></w:p>", true)]
    [InlineData("<w:p><w:r><w:t>&#160;</w:t></w:r></w:p>", true)]
    [InlineData("<w:p><w:r><w:t>Caption</w:t></w:r></w:p>", false)]
    [InlineData("<w:tbl><w:tr><w:tc><w:p><w:r><w:t>1</w:t></w:r></w:p></w:tc></w:tr></w:tbl>", false)]
    [InlineData("<w:p><m:oMath><m:r><m:t>x</m:t></m:r></m:oMath></w:p>", false)]
    public void A_word_file_is_only_pictures_without_a_word_in_it(string xml, bool expected) =>
        Assert.Equal(expected, Check(PictureDocx("file.docx", xml), "docx"));

    [Theory]
    [InlineData("word/header1.xml", "<w:r><w:t>Draft</w:t></w:r>", "hwpx")]
    [InlineData("word/footer1.xml", "<w:r><w:t>Draft</w:t></w:r>", "hwpx")]
    [InlineData("word/footnotes.xml", "<w:r><w:t>Draft</w:t></w:r>", "hwpx", "html", "txt", "epub")]
    [InlineData("word/charts/chart1.xml", "<c/>", "hwpx", "html", "txt", "epub")] // its numbers are text
    [InlineData("word/comments.xml", "<w:r><w:t>Draft</w:t></w:r>")]
    public void Text_beside_the_body_of_a_word_file_counts_where_it_is_kept(string part, string xml, params string[] keptIn)
    {
        foreach (var format in new[] { "docx", "docm", "dotx", "dotm" })
        {
            var path = PictureDocx("file." + format);
            Assert.True(Check(path, format));
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            using (var writer = new StreamWriter(zip.CreateEntry(part).Open()))
                writer.Write($"<x xmlns:w=\"w\">{xml}</x>");
            foreach (var to in new[] { "hwpx", "html", "txt", "epub" })
                Assert.Equal(!keptIn.Contains(to), Check(path, format, to));
        }
    }

    /// <summary>Many of these are made through Markdown, whose label of a picture then becomes text.</summary>
    [Theory]
    [InlineData("md", true)]
    [InlineData("html", true)]
    [InlineData("txt", false)]
    [InlineData("rtf", false)]
    [InlineData("pptx", false)]
    public void The_description_of_a_picture_counts_by_the_format_wanted(string target, bool expected)
    {
        const string described = "<w:p><w:r><w:drawing><wp:inline xmlns:wp=\"wp\"><wp:docPr id=\"9\" name=\"Picture 9\" descr=\"A letter\"/></wp:inline></w:drawing></w:r></w:p>";
        Assert.Equal(expected, Check(PictureDocx("through.docx", described), "docx", "md", p => p.TargetFormat = target));
    }

    [Fact]
    public void Old_word_art_is_text() =>
        Assert.False(Check(PictureDocx("art.docx", "<w:p><w:r><w:pict><v:shape xmlns:v=\"urn:schemas-microsoft-com:vml\"><v:textpath string=\"SALE\"/></v:shape></w:pict></w:r></w:p>"), "docx", "epub"));

    /// <summary>A picture's description is written as text to some formats, and stays out of sight in others.</summary>
    [Theory]
    [InlineData("md", true)] // the label of a picture there, not text on the page
    [InlineData("txt", false)]
    [InlineData("rtf", false)]
    [InlineData("odt", false)]
    [InlineData("man", false)]
    [InlineData("html", true)]
    [InlineData("hwpx", true)]
    [InlineData("epub", true)]
    public void The_description_of_a_picture_counts_where_it_is_written_out(string to, bool expected)
    {
        const string described = "<w:p><w:r><w:drawing><wp:inline xmlns:wp=\"wp\"><wp:docPr id=\"9\" name=\"Picture 9\" descr=\"A letter\"/></wp:inline></w:drawing></w:r></w:p>";
        Assert.Equal(expected, Check(PictureDocx("described.docx", described), "docx", to));
        Assert.True(Check(PictureDocx("empty.docx", described.Replace("A letter", " ")), "docx", to));
    }

    /// <summary>The folders are a habit of Office's: Microsoft's own SDK puts the pictures at the top.</summary>
    [Theory]
    [InlineData("media/image1.png", "word/document.xml", true)]
    [InlineData("word/media/image1.png", "word/document2.xml", true)]
    [InlineData("word/media/image1.png", "doc/main.xml", null)]
    public void A_package_laid_out_differently_is_read_or_left_alone(string picture, string document, bool? expected)
    {
        var path = Path.Combine(fx.NewFolder(), "sdk.docx");
        OpcWriter.Save(path, new Dictionary<string, string> { [document] = "<w:document xmlns:w=\"w\"/>" },
            new Dictionary<string, byte[]> { [picture] = [1] });

        Assert.Equal(expected, Check(path, "docx", "html"));
    }

    [Fact]
    public void The_building_blocks_of_a_word_template_are_not_its_text()
    {
        var path = PictureDocx("template.docx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(zip.CreateEntry("word/glossary/document.xml").Open()))
            writer.Write("<w:p xmlns:w=\"w\"><w:r><w:t>Click here to enter text</w:t></w:r></w:p>");

        Assert.True(Check(path, "docx"));
    }

    [Fact]
    public void The_check_stops_when_the_job_is_cancelled()
    {
        var cancelled = new CancellationToken(canceled: true);
        var pdf = Pdf("scan.pdf", Picture, Picture);
        var docx = PictureDocx("scan.docx");

        Assert.ThrowsAny<OperationCanceledException>(() => { PictureFiles.HoldsOnlyPictures(pdf, "pdf", "docx", new Preset(), cancelled); });
        Assert.ThrowsAny<OperationCanceledException>(() => { PictureFiles.HoldsOnlyPictures(docx, "docx", "md", new Preset(), cancelled); });
    }

    [Fact]
    public void A_pdf_the_library_cannot_take_is_refused_before_it_is_read()
    {
        // Arrays nested so deep that PdfPig would overflow the stack (PdfPreflightTests).
        var path = RawPdf.Write(Path.Combine(fx.NewFolder(), "deep.pdf"),
        [
            $"<< /Type /Catalog /Pages 2 0 R /Deep {new string('[', 1_000_000)}{new string(']', 1_000_000)} >>",
            "<< /Type /Pages /Kids [] /Count 0 >>",
        ]);

        Assert.Equal("error.document_too_large", Assert.Throws<ConversionRefusedException>(() => Check(path, "pdf")).ErrorKey);
    }

    /// <summary>Resolving such a picture never ends: the stack overflows, and with it goes the whole app.</summary>
    [Theory]
    [InlineData("/ColorSpace 6 0 R", "[/Separation /X 6 0 R 7 0 R]")]
    [InlineData("/ColorSpace 6 0 R", "[/DeviceN [/X] 6 0 R 7 0 R]")]
    [InlineData("/ColorSpace 6 0 R", "[/Indexed 6 0 R 0 <00>]")]
    [InlineData("/ColorSpace /DeviceGray /Mask 6 0 R", null)]
    public void A_picture_that_refers_to_itself_is_counted_without_being_resolved(string entries, string? endless)
    {
        const string picture = "/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent";
        var path = RawPdf.Write(Path.Combine(fx.NewFolder(), "endless.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>",
            RawPdf.Stream("", Picture),
            RawPdf.Stream($"{picture} 8 {entries}", "x"),
            endless ?? RawPdf.Stream($"{picture} 1 /ImageMask true /Mask 6 0 R", "x"),
            "<< /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >>",
        ]);

        Assert.True(Check(path, "pdf"));
    }

    [Fact]
    public void A_package_that_unpacks_to_far_more_than_a_document_is_not_looked_into()
    {
        // Three parts of 100 MB, each within the limit of one part, that no document refers to.
        var path = PictureDocx("bomb.docx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            for (var i = 0; i < 3; i++)
            {
                using var part = zip.CreateEntry($"word/junk{i}.xml", CompressionLevel.Fastest).Open();
                part.Write("<x>"u8);
                var blanks = Enumerable.Repeat((byte)' ', 1 << 20).ToArray();
                for (var mb = 0; mb < 100; mb++)
                    part.Write(blanks);
                part.Write("</x>"u8);
            }

        Assert.Null(Check(path, "docx"));
    }

    [Fact]
    public void An_empty_word_file_is_not_only_pictures() =>
        Assert.False(Check(new DocxBuilder().Paragraph("<w:p/>").Save(Path.Combine(fx.NewFolder(), "empty.docx")), "docx"));

    [Theory]
    [InlineData("ppt/slides/slide1.xml", "<a:r><a:t>Title</a:t></a:r>", false)]
    [InlineData("ppt/notesSlides/notesSlide1.xml", "<a:r><a:t>Say hello</a:t></a:r>", false)]
    [InlineData("ppt/diagrams/data1.xml", "<a:r><a:t>Step</a:t></a:r>", false)]
    [InlineData("ppt/charts/chart1.xml", "<a:p/>", false)] // its numbers are text
    [InlineData("ppt/slides/slide1.xml", "<a:fld type=\"slidenum\"><a:rPr/><a:t>1</a:t></a:fld>", false)]
    [InlineData("ppt/slides/slide1.xml", "<p:sp><p:ph type=\"title\"/><a:t>Title</a:t></p:sp>", false)]
    [InlineData("ppt/slides/slide1.xml", "<p:sp><p:ph type=\"title\"/><a:t/></p:sp>", true)]
    [InlineData("ppt/slideLayouts/slideLayout1.xml", "<p:sp><p:ph type=\"title\"/><a:t>Click to edit</a:t></p:sp>", true)] // never shown
    [InlineData("ppt/slideMasters/slideMaster1.xml", "<p:sp><p:ph type=\"title\"/><a:t>Click to edit</a:t></p:sp>", true)]
    [InlineData("ppt/slideMasters/slideMaster1.xml", "<p:sp><p:ph type=\"title\"/><a:t>Click to edit</a:t></p:sp><p:sp><a:t>Acme Ltd</a:t></p:sp>", false)]
    [InlineData("ppt/slideLayouts/slideLayout1.xml", "<p:sp><a:t>Acme Ltd</a:t></p:sp>", false)]
    [InlineData("ppt/slideMasters/slideMaster1.xml", "<p:sp><p:ph type=\"title\"/><a:t>Click to edit</a:t></p:sp><p:graphicFrame><a:t>Acme Ltd</a:t></p:graphicFrame>", false)]
    [InlineData("ppt/slideMasters/slideMaster1.xml", "<p:sp><p:ph type=\"sldNum\"/><a:fld type=\"slidenum\"><a:t>1</a:t></a:fld><a:r><a:t>of many</a:t></a:r></p:sp>", true)]
    [InlineData("ppt/notesSlides/notesSlide1.xml", "<p:sp><p:ph type=\"sldNum\"/><a:fld type=\"slidenum\"><a:t>1</a:t></a:fld></p:sp>", true)] // never in the result
    [InlineData("ppt/notesSlides/notesSlide1.xml", "<p:sp><p:ph type=\"sldNum\"/><a:t>1</a:t></p:sp><p:sp><p:ph type=\"body\"/><a:t>Say hello</a:t></p:sp>", false)]
    [InlineData("ppt/notesSlides/notesSlide1.xml", "<p:sp><p:ph type=\"body\"/><a:fld type=\"datetime1\"><a:t>26/12/2026</a:t></a:fld></p:sp>", false)]
    public void A_presentation_is_only_pictures_without_text_on_its_slides_or_in_its_notes(string part, string xml, bool expected)
    {
        var path = Path.Combine(fx.NewFolder(), "slides.pptx");
        OpcWriter.Save(path,
            new Dictionary<string, string>
            {
                ["ppt/presentation.xml"] = "<x/>",
                [part] = $"<x xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:p=\"p\">{xml}</x>",
            },
            new Dictionary<string, byte[]> { ["ppt/media/image1.png"] = [1] });

        foreach (var format in new[] { "pptx", "pptm", "potx", "potm", "ppsx", "ppsm" })
            Assert.Equal(expected, Check(path, format));
    }

    [Fact]
    public void Comics_are_pictures_and_other_formats_are_not_looked_into()
    {
        foreach (var comic in new[] { "cbz", "cbr", "cb7", "cbt", "cbc" })
            Assert.True(Check("comic." + comic, comic));
        Assert.Null(Check("page.html", "html"));
        Assert.Null(Check("photo.jpg", "jpg"));
    }

    // ───────────────────────── What the conversion says ─────────────────────────

    [Theory]
    [InlineData("docx", "notice.only_pictures_ocr")]
    [InlineData("hwpx", "notice.only_pictures_ocr")]
    [InlineData("md", "notice.only_pictures_ocr")]
    [InlineData("pptx", "notice.only_pictures")]
    public async Task A_scan_becomes_pictures_with_a_notice(string target, string notice)
    {
        var file = await ConvertAsync(Pdf("scan.pdf", Picture, Picture), target);

        Assert.Equal(FileState.Done, file.State);
        Assert.Equal(notice, file.NoticeKey);
    }

    [Theory]
    [InlineData("txt", "error.only_pictures_ocr")]
    [InlineData("epub", "error.only_pictures")]
    [InlineData("fb2", "error.only_pictures")]
    public async Task A_scan_without_text_to_write_is_refused_with_the_reason(string target, string error)
    {
        var file = await ConvertAsync(Pdf("scan.pdf", Picture), target);

        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal(error, file.ErrorKey);
        Assert.Null(file.ErrorDetail);
    }

    [Fact]
    public async Task Markdown_without_pictures_of_a_scan_is_refused_like_txt()
    {
        var file = await ConvertAsync(Pdf("scan.pdf", Picture), "md", p => p.Document.LeaveOutPictures = true);

        Assert.Equal("error.only_pictures_ocr", file.ErrorKey);
    }

    [Theory]
    [InlineData("photo.png", MagickFormat.Png)]
    [InlineData("photo.jpg", MagickFormat.Jpeg)]
    [InlineData("photo.tiff", MagickFormat.Tiff)]
    public async Task A_picture_points_to_recognition_too(string name, MagickFormat format)
    {
        var picture = EngineFixture.MakeImage(fx.NewFolder(), name, format);

        Assert.Equal("notice.only_pictures_ocr", (await ConvertAsync(picture, "docx")).NoticeKey);
        Assert.Equal("error.only_pictures_ocr", (await ConvertAsync(picture, "txt")).ErrorKey);
    }

    [Fact]
    public async Task A_comic_says_it_is_pictures_whatever_way_it_goes()
    {
        var comic = EbookBuilders.Cbz(fx.NewFolder());

        Assert.Equal("notice.only_pictures", (await ConvertAsync(comic, "epub")).NoticeKey); // straight
        Assert.Equal("notice.only_pictures", (await ConvertAsync(comic, "docx")).NoticeKey);
        Assert.Equal("error.only_pictures", (await ConvertAsync(comic, "txt")).ErrorKey); // through a PDF
    }

    [Fact]
    public async Task Word_and_powerpoint_files_of_pictures_say_so()
    {
        var scan = Pdf("scan.pdf", Picture);
        var docx = (await ConvertAsync(scan, "docx")).Outputs.Single();
        var pptx = (await ConvertAsync(scan, "pptx")).Outputs.Single();

        Assert.Equal("notice.only_pictures", (await ConvertAsync(docx, "epub")).NoticeKey);
        var txt = await ConvertAsync(docx, "txt");
        Assert.Equal((FileState.Done, "notice.only_pictures"), (txt.State, txt.NoticeKey)); // written empty, as before
        Assert.Equal("notice.only_pictures", (await ConvertAsync(pptx, "docx")).NoticeKey);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("md")]
    [InlineData("txt")]
    [InlineData("pptx")]
    public async Task A_pdf_with_text_on_some_page_has_no_notice(string target)
    {
        var file = await ConvertAsync(Pdf("mixed.pdf", Picture, Visible), target);

        Assert.Equal(FileState.Done, file.State);
        Assert.Null(file.NoticeKey);
    }

    [Fact]
    public async Task A_searchable_scan_has_the_notice_only_where_its_hidden_text_is_left_out()
    {
        var searchable = Pdf("searchable.pdf", Picture + Hidden);

        var txt = await ConvertAsync(searchable, "txt");
        Assert.Contains("Recognized words", await File.ReadAllTextAsync(txt.Outputs.Single(), TestContext.Current.CancellationToken));
        Assert.Null(txt.NoticeKey);

        var md = await ConvertAsync(searchable, "md");
        Assert.DoesNotContain("Recognized words", await File.ReadAllTextAsync(md.Outputs.Single(), TestContext.Current.CancellationToken));
        Assert.Equal("notice.only_pictures_ocr", md.NoticeKey);
    }

    [Fact]
    public async Task Blank_pages_are_not_called_pictures()
    {
        var blank = Pdf("blank.pdf", "", "");

        Assert.Null((await ConvertAsync(blank, "docx")).NoticeKey);
        Assert.Equal("error.no_text", (await ConvertAsync(blank, "txt")).ErrorKey);
    }
}
