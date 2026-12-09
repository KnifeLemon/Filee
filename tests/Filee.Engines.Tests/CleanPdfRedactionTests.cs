// "Clean" for PDFs: the pages are drawn and read for review (PdfCleanPreview), and what is under the reviewed parts is
// taken out of the text, not drawn over; pages with nothing on them keep their vector text; comments, form fields,
// links, attachments, scripts and the outline never come along; the result is checked before it is handed over.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Engines.Pdf;
using ImageMagick;
using PdfSharp.Pdf.IO;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class CleanPdfRedactionTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Email = "jane.doe@example.com";
    private const string Phone = "+91 98765 43210";

    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanId);

    /// <summary>What the Clean window boxes on the pages, as the detectors find it in the preview's words.</summary>
    private List<PdfPageArea> Review(string pdf)
    {
        var pages = PdfCleanPreview.Render(pdf, fx.NewFolder(), TestContext.Current.CancellationToken);
        var areas = new List<PdfPageArea>();
        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i].Words is not { } words)
                continue;
            foreach (var (_, area) in CleanTool.Suggest(words, PiiDetectors.All, HideStyle.Box))
                areas.Add(new PdfPageArea { Page = i, Area = area });
        }
        return areas;
    }

    private async Task<(string Output, FileResult File)> CleanAsync(string source, IEnumerable<PdfPageArea> areas)
    {
        var preset = CleanTool.ConversionOf(Tool(), "pdf", new RoutePlanner(fx.Converters), null, 0, areas);
        var job = await fx.ConvertAsync([source], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (Assert.Single(job.Outputs), job.Files.Single());
    }

    private static List<string> PageTexts(string path)
    {
        using var pdf = PigDocument.Open(path);
        return [.. pdf.GetPages().Select(p => p.Text)];
    }

    [Fact]
    public void The_preview_reads_text_pages_in_the_pictures_pixels()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "preview.pdf", ["Mail " + Email]);
        var page = Assert.Single(PdfCleanPreview.Render(source, fx.NewFolder(), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(page.Picture));
        var words = Assert.IsType<RecognizedPage>(page.Words);
        using var picture = new MagickImage(page.Picture);
        Assert.Equal(picture.Width, words.Width, 0);
        var hit = Assert.Single(BoxMapper.Map(words, PiiDetectors.All));
        Assert.Equal(Email, hit.Text);
        // The line is 62 pt from the top of an 842 pt page.
        Assert.InRange(hit.Box.Y / words.Height, 0.04, 0.08);
    }

    [Fact]
    public async Task Found_text_is_gone_from_the_text_layer_and_the_rest_stays_searchable()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "report.pdf",
            ["Quarterly report", "Contact " + Email + " today", "Server 192.168.10.42"],
            ["Appendix with nothing personal"]);
        var areas = Review(source);
        Assert.Equal(2, areas.Count);
        var (output, _) = await CleanAsync(source, areas);

        var texts = PageTexts(output);
        Assert.Equal(2, texts.Count);
        Assert.DoesNotContain("jane.doe", texts[0]);
        Assert.DoesNotContain("192.168", texts[0]);
        Assert.Contains("Quarterly", texts[0]);  // the invisible layer keeps what wasn't covered
        Assert.Contains("Appendix", texts[1]);   // a page with nothing on it is copied as it is
        var raw = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("jane.doe", raw);
        Assert.DoesNotContain("192.168.10.42", raw);
    }

    [Fact]
    public async Task A_found_item_left_in_view_stays()
    {
        // The reviewer turned the address's box off: only the IP address goes.
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "keep.pdf", ["Contact " + Email, "Server 192.168.10.42"]);
        var areas = Review(source);
        var (output, _) = await CleanAsync(source, [areas[1]]);
        var text = PageTexts(output)[0];
        Assert.Contains(Email, text);
        Assert.DoesNotContain("192.168", text);
    }

    [Fact]
    public async Task The_page_is_covered_where_the_text_was()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "one.pdf", ["Mail " + Email]);
        var (output, _) = await CleanAsync(source, Review(source));
        var picture = Path.Combine(fx.NewFolder(), "page.png");
#pragma warning disable CA1416
        using (var bitmap = PDFtoImage.Conversion.ToImage(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken), 0, null, new PDFtoImage.RenderOptions(Dpi: 72)))
        using (var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
            await File.WriteAllBytesAsync(picture, data.ToArray(), TestContext.Current.CancellationToken);
#pragma warning restore CA1416
        using var image = new MagickImage(picture);
        using var pixels = image.GetPixels();
        var colour = pixels.GetPixel((int)(150 / 595.0 * image.Width), (int)(58 / 842.0 * image.Height)).ToColor()!;
        Assert.True(colour.R < 40 && colour.G < 40 && colour.B < 40, $"a black box over the address, got {colour}");
    }

    [Fact]
    public async Task A_drawn_part_takes_the_words_under_it()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "drawn.pdf", ["Codename BLUEBIRD launches"]);
        var (output, _) = await CleanAsync(source, [new PdfPageArea { Page = 0, Area = new HiddenArea { X = 0, Y = 0, Width = 1, Height = 0.1 } }]);
        Assert.DoesNotContain("BLUEBIRD", PageTexts(output)[0]);
    }

    /// <summary>
    /// Two pages: the first with the address in its text, a sticky note and a filled form field holding the phone
    /// number, a link to the address, and an action run when the file opens; the second with a sticky note only.
    /// </summary>
    private string PdfWithExtras()
    {
        const string nl = "\n";
        var content1 = $"BT /F1 12 Tf 50 780 Td (Mail {Email}) Tj ET{nl}";
        var content2 = $"BT /F1 12 Tf 50 780 Td (Appendix) Tj ET{nl}";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [9 0 R] >> /OpenAction << /S /JavaScript /JS (app.alert\\('x'\\)) >> /Outlines 11 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 7 0 R >> >> /Annots [8 0 R 9 0 R 10 0 R] >>",
            $"<< /Length {content1.Length} >>{nl}stream{nl}{content1}endstream",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 6 0 R /Resources << /Font << /F1 7 0 R >> >> /Annots [12 0 R] >>",
            $"<< /Length {content2.Length} >>{nl}stream{nl}{content2}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Type /Annot /Subtype /Text /Rect [400 700 420 720] /Contents (Call {Phone} about it) >>",
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (phone) /V ({Phone}) /Rect [50 600 300 620] /P 3 0 R >>",
            $"<< /Type /Annot /Subtype /Link /Rect [50 770 300 790] /A << /S /URI /URI (mailto:{Email}) >> >>",
            "<< /Type /Outlines /Count 0 >>",
            $"<< /Type /Annot /Subtype /Text /Rect [400 700 420 720] /Contents (Reviewer: {Email}) >>",
        ];
        var pdf = new StringBuilder("%PDF-1.4" + nl);
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj{nl}{objects[i]}{nl}endobj{nl}");
        }
        var xref = pdf.Length;
        pdf.Append($"xref{nl}0 {objects.Length + 1}{nl}0000000000 65535 f {nl}");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n {nl}");
        pdf.Append($"trailer{nl}<< /Size {objects.Length + 1} /Root 1 0 R >>{nl}startxref{nl}{xref}{nl}%%EOF{nl}");
        var path = Path.Combine(fx.NewFolder(), "extras.pdf");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf.ToString()));
        return path;
    }

    [Fact]
    public async Task Comments_form_fields_links_and_actions_never_come_along()
    {
        var source = PdfWithExtras();
        var (output, file) = await CleanAsync(source, Review(source));
        Assert.Equal("notice.clean_pdf_extras_removed", file.NoticeKey);

        using (var check = PdfSharpConverter.Open(output, PdfDocumentOpenMode.Import))
        {
            Assert.Equal(2, check.PageCount);
            Assert.All(check.Pages.Cast<PdfSharp.Pdf.PdfPage>(), page => Assert.False(page.Elements.ContainsKey("/Annots")));
            foreach (var key in new[] { "/AcroForm", "/OpenAction", "/Outlines", "/Names" })
                Assert.False(check.Internals.Catalog.Elements.ContainsKey(key), key);
        }
        // Not even unreferenced: the note on the page without a box was cut off before its page was copied.
        var raw = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("98765", raw);
        Assert.DoesNotContain("jane.doe", raw);
        Assert.DoesNotContain("app.alert", raw);
        Assert.Contains("Appendix", PageTexts(output)[1]);
    }

    [Fact]
    public void Text_still_there_after_redaction_refuses_the_file()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "leak.pdf", ["secret " + Email]);
        var refused = Assert.Throws<ConversionRefusedException>(() => PdfRedactor.Verify(source, 1,
            new Dictionary<int, (HashSet<string>, HashSet<string>)> { [0] = ([Email], []) }));
        Assert.Equal("error.redaction_leak", refused.ErrorKey);
        Assert.DoesNotContain("jane.doe", refused.Detail);
    }

    [Fact]
    public void A_file_with_comments_left_is_refused()
    {
        var refused = Assert.Throws<ConversionRefusedException>(() =>
            PdfRedactor.Verify(PdfWithExtras(), 2, new Dictionary<int, (HashSet<string>, HashSet<string>)>()));
        Assert.Equal("error.redaction_leak", refused.ErrorKey);
    }
}
