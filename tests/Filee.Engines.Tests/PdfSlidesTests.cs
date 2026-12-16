// PDF → PPTX with a picture of each page on its own slide: slide count and size, pictures fitted and centred, the page
// range, the speaker notes, the Open XML SDK validator, Filee's own PPTX reader as a second reader, clear failures, and
// routes: the picture deck is reached from a PDF only and is never a step towards another format. Editable slides
// (the default, #1150): text boxes with the PDF's formatting and links, pictures at their place, text at an angle, a
// background without the text and pictures, and the content-stream eraser behind it; pictures that stay in the
// background (something painted over them, cropped, transparent) while the page's other pictures move, text a text box
// can't show (a watermark) staying in the background while the rest becomes text boxes, text hidden under a picture,
// and picture slides that share a form with an editable page.
// The test PDFs are generated (PdfPig's writer, PDFsharp for rotation and passwords) and use the standard 14 fonts.

using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Pptx;
using Filee.Engines.Pdf;
using ImageMagick;
using PdfSharp.Pdf.IO;
using P = DocumentFormat.OpenXml.Presentation;

namespace Filee.Engines.Tests;

public class PdfSlidesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const double A4Width = 595, A4Height = 842;

    /// <summary>A PDF with one page per size, each with "Page n" and a line of text on it.</summary>
    private static string MakePdf(string folder, params (double Width, double Height)[] pages)
    {
        var pdf = new PdfBuilder();
        for (var i = 0; i < pages.Length; i++)
        {
            pdf.NewPage(pages[i].Width, pages[i].Height);
            pdf.Line($"Page {i + 1}", 18, pdf.Font(bold: true), 40, 60);
            pdf.Line($"Text on page number {i + 1} of the deck.", 11, pdf.Font(), 40, 90);
        }
        return pdf.Save(Path.Combine(folder, "deck.pdf"));
    }

    /// <summary>A picture of each page on its slide (PdfOptions.EditableSlides off).</summary>
    private static Preset Pictures => new() { TargetFormat = "pptx", Pdf = { EditableSlides = false } };

    private async Task<ConversionJob> RunAsync(string input, Preset? preset = null) =>
        await fx.ConvertAsync([input], preset ?? Pictures);

    private async Task<string> ConvertAsync(string input, Preset? preset = null)
    {
        var job = await RunAsync(input, preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = job.Outputs.Single();
        Assert.Equal(".pptx", Path.GetExtension(output));
        return output;
    }

    /// <summary>What a slide shows: its picture's name, place and pixel size, and the speaker notes.</summary>
    private sealed record Slide(string Name, long X, long Y, long Width, long Height, int PixelWidth, int PixelHeight, string Notes);

    private static (long Width, long Height, List<Slide> Slides) Read(string pptx)
    {
        using var document = PresentationDocument.Open(pptx, false);
        var presentation = document.PresentationPart!;
        var size = presentation.Presentation!.SlideSize!;
        var slides = new List<Slide>();
        foreach (var id in presentation.Presentation.SlideIdList!.Elements<P.SlideId>())
        {
            var part = (SlidePart)presentation.GetPartById(id.RelationshipId!.Value!);
            var picture = Assert.Single(part.Slide!.Descendants<P.Picture>());
            Assert.Empty(part.Slide!.Descendants<P.Shape>()); // nothing but the page
            var image = (ImagePart)part.GetPartById(picture.BlipFill!.Blip!.Embed!.Value!);
            Assert.Equal("image/jpeg", image.ContentType);
            MagickImageInfo info;
            using (var stream = image.GetStream())
                info = new MagickImageInfo(stream);
            Assert.Equal(MagickFormat.Jpeg, info.Format);
            var xfrm = picture.ShapeProperties!.Transform2D!;
            slides.Add(new Slide(picture.NonVisualPictureProperties!.NonVisualDrawingProperties!.Name!.Value!,
                xfrm.Offset!.X!.Value, xfrm.Offset.Y!.Value, xfrm.Extents!.Cx!.Value, xfrm.Extents.Cy!.Value,
                (int)info.Width, (int)info.Height, part.NotesSlidePart?.NotesSlide?.InnerText ?? ""));
        }
        return (size.Cx!.Value, size.Cy!.Value, slides);
    }

    /// <summary>
    /// No schema or semantic error for PowerPoint (Open XML SDK), every part has a content type and every relationship
    /// a target.
    /// </summary>
    private static void ValidPackage(string pptx)
    {
        using (var document = PresentationDocument.Open(pptx, false))
        {
            var errors = new OpenXmlValidator(FileFormatVersions.Microsoft365).Validate(document)
                .Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}")
                .ToList();
            Assert.True(errors.Count == 0, string.Join("\n", errors));
        }

        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace rels = "http://schemas.openxmlformats.org/package/2006/relationships";
        using var zip = ZipFile.OpenRead(pptx);
        var contentTypes = XDocument.Load(zip.GetEntry("[Content_Types].xml")!.Open()).Root!;
        var overrides = contentTypes.Elements(types + "Override").Select(o => ((string)o.Attribute("PartName")!).TrimStart('/')).ToHashSet();
        var defaults = contentTypes.Elements(types + "Default").Select(d => (string)d.Attribute("Extension")!).ToHashSet();
        foreach (var entry in zip.Entries.Where(e => e.FullName != "[Content_Types].xml"))
            Assert.True(overrides.Contains(entry.FullName) || defaults.Contains(Path.GetExtension(entry.FullName).TrimStart('.')), $"{entry.FullName} has no content type");
        Assert.All(overrides, part => Assert.NotNull(zip.GetEntry(part)));
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".rels", StringComparison.Ordinal)))
        {
            var folder = entry.FullName[..entry.FullName.IndexOf("_rels/", StringComparison.Ordinal)];
            // Links to web pages point outside the package.
            foreach (var target in XDocument.Load(entry.Open()).Root!.Elements(rels + "Relationship")
                .Where(r => (string?)r.Attribute("TargetMode") != "External").Select(r => (string)r.Attribute("Target")!))
            {
                var resolved = new Uri(new Uri("pptx:///" + folder), target).AbsolutePath.TrimStart('/');
                Assert.True(zip.GetEntry(resolved) is not null, $"{entry.FullName} → {target}");
            }
        }
    }

    [Fact]
    public async Task Every_page_becomes_a_picture_slide_shaped_like_the_first_page()
    {
        var pptx = await ConvertAsync(MakePdf(fx.NewFolder(), (A4Width, A4Height), (A4Width, A4Height), (A4Width, A4Height)));

        ValidPackage(pptx);
        var (width, height, slides) = Read(pptx);
        // A4 portrait: the slide is the page's own size (points × 12700 EMU).
        Assert.Equal((7556500, 10693400), (width, height));
        Assert.Equal(["Page 1", "Page 2", "Page 3"], slides.Select(s => s.Name));
        Assert.All(slides, s => Assert.Equal((0, 0, width, height), (s.X, s.Y, s.Width, s.Height)));
        // 150 dpi (the default): 595 pt = 8.26 in → about 1240 px.
        Assert.All(slides, s => Assert.InRange(s.PixelWidth, 1238, 1241));
        Assert.All(slides, s => Assert.Equal(A4Height / A4Width, (double)s.PixelHeight / s.PixelWidth, 2));
        // The page's text is in the speaker notes, so it can be searched and copied.
        for (var i = 0; i < slides.Count; i++)
        {
            Assert.Contains($"Page {i + 1}", slides[i].Notes);
            Assert.Contains($"Text on page number {i + 1} of the deck.", slides[i].Notes);
        }
    }

    [Fact]
    public async Task Pages_of_another_size_or_orientation_are_fitted_and_centred()
    {
        // A 16:9 first page (PowerPoint's widescreen size, 13.33 × 7.5 in) then an A4 portrait page.
        var pptx = await ConvertAsync(MakePdf(fx.NewFolder(), (960, 540), (A4Width, A4Height)));

        ValidPackage(pptx);
        var (width, height, slides) = Read(pptx);
        Assert.Equal((12192000, 6858000), (width, height));
        Assert.Equal((0, 0, width, height), (slides[0].X, slides[0].Y, slides[0].Width, slides[0].Height));
        // The portrait page is as tall as the slide and centred across it.
        var portrait = slides[1];
        Assert.Equal((0, height), (portrait.Y, portrait.Height));
        Assert.Equal(height * A4Width / A4Height, portrait.Width, 1.0);
        Assert.Equal((width - portrait.Width) / 2, portrait.X);
    }

    [Fact]
    public async Task A_page_turned_in_the_pdf_is_shown_turned()
    {
        var folder = fx.NewFolder();
        var path = MakePdf(folder, (A4Width, A4Height), (A4Width, A4Height));
        using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
        {
            document.Pages[0].Rotate = 90; // shown landscape
            document.Save(path);
        }

        var (width, height, slides) = Read(await ConvertAsync(path));

        // The turned first page makes landscape slides; the upright second page is fitted onto one, centred.
        Assert.Equal((10693400, 7556500), (width, height));
        Assert.True(slides[0].PixelWidth > slides[0].PixelHeight);
        Assert.Equal((0, height), (slides[1].Y, slides[1].Height));
        Assert.Equal((width - slides[1].Width) / 2, slides[1].X);
    }

    [Fact]
    public async Task The_page_range_picks_the_slides_and_the_resolution_is_at_least_150_dpi()
    {
        var path = MakePdf(fx.NewFolder(), (A4Width, A4Height), (A4Width, A4Height), (A4Width, A4Height), (A4Width, A4Height));
        var preset = new Preset { TargetFormat = "pptx", Pdf = { PageRange = "2-3", RenderDpi = 72, EditableSlides = false } };

        var pptx = await ConvertAsync(path, preset);

        ValidPackage(pptx);
        var (_, _, slides) = Read(pptx);
        Assert.Equal(["Page 2", "Page 3"], slides.Select(s => s.Name));
        Assert.Contains("Text on page number 2 of the deck.", slides[0].Notes);
        Assert.Contains("Text on page number 3 of the deck.", slides[1].Notes);
        Assert.All(slides, s => Assert.InRange(s.PixelWidth, 1238, 1241)); // 72 dpi asked, 150 used
    }

    [Fact]
    public async Task Filees_own_pptx_reader_sees_a_picture_on_each_slide()
    {
        var folder = fx.NewFolder();
        var pptx = await ConvertAsync(MakePdf(folder, (960, 540), (960, 540)));

        var document = PptxReader.Read(pptx, Path.Combine(folder, "media"));

        var section = Assert.Single(document.Sections);
        Assert.Equal(16.0 / 9, (double)section.Page!.Width / section.Page.Height, 3);
        var pages = section.Blocks.OfType<HParagraph>().ToList();
        Assert.Equal(2, pages.Count);
        Assert.All(pages, page => Assert.Single(page.Inlines.OfType<HImage>()));
    }

    [Fact]
    public async Task A_scan_without_text_has_no_notes()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Picture(PdfBuilder.Photo(folder, "scan.jpg", MagickFormat.Jpeg, 300, 400), 0, 0, A4Width, A4Height);
        var path = pdf.Save(Path.Combine(folder, "scan.pdf"));

        var pptx = await ConvertAsync(path);

        ValidPackage(pptx);
        Assert.Equal("", Assert.Single(Read(pptx).Slides).Notes);
        using var zip = ZipFile.OpenRead(pptx);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("notes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Password_protected_pdf_fails_with_a_clear_message()
    {
        var folder = fx.NewFolder();
        var path = MakePdf(folder, (A4Width, A4Height));
        PdfBuilder.Protect(path, "1234");

        var job = await RunAsync(path);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("password", job.Files.Single().ErrorDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(folder, "*.pptx*"));
    }

    [Fact]
    public async Task A_broken_pdf_fails_and_leaves_no_file()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "broken.pdf");
        await File.WriteAllTextAsync(path, "%PDF-1.7\nthis is not really a PDF\n", TestContext.Current.CancellationToken);

        var job = await RunAsync(path);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(Directory.GetFiles(folder, "*.pptx*"));
    }

    [Theory]
    [InlineData(A4Width, A4Height, 7556500, 10693400)]
    [InlineData(960, 540, 12192000, 6858000)]
    [InlineData(10000, 5000, PictureDeckWriter.MaxSlideSide, PictureDeckWriter.MaxSlideSide / 2)] // larger than 56 in
    [InlineData(36, 18, PictureDeckWriter.MinSlideSide * 2, PictureDeckWriter.MinSlideSide)] // smaller than 1 in
    public void Slides_take_the_page_size_within_powerpoints_limits(double width, double height, long slideWidth, long slideHeight) =>
        Assert.Equal((slideWidth, slideHeight), PictureDeckWriter.SlideSize(width, height));

    [Fact]
    public void Huge_pages_render_at_a_lower_resolution()
    {
        Assert.Equal(300, PdfSlidesConverter.PageDpi(A4Width, A4Height, 300));
        // A0 (841 × 1189 mm) at 300 dpi would be 139 megapixels.
        var dpi = PdfSlidesConverter.PageDpi(2384, 3370, 300);
        Assert.InRange(dpi, 100, 299);
        Assert.True(2384 / 72.0 * dpi * (3370 / 72.0 * dpi) <= PdfSlidesConverter.MaxPagePixels);
    }

    // ───────────────────────── Editable slides ─────────────────────────

    private static readonly Preset Editable = new() { TargetFormat = "pptx" };

    [Fact]
    public void Slides_are_editable_by_default()
    {
        Assert.True(new Preset().Pdf.EditableSlides);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<PdfOptions>("{}")!.EditableSlides); // a preset saved before the option
    }

    /// <summary>A text box: its place and size (EMU), its text, and its XML.</summary>
    private sealed record Box(long X, long Y, long Width, long Height, string Text, string Xml);

    private static (List<P.Picture> Pictures, List<Box> Texts, SlidePart Part) Shapes(string pptx, PresentationDocument document, int slide = 0)
    {
        var presentation = document.PresentationPart!;
        var id = presentation.Presentation!.SlideIdList!.Elements<P.SlideId>().ElementAt(slide);
        var part = (SlidePart)presentation.GetPartById(id.RelationshipId!.Value!);
        var texts = part.Slide!.Descendants<P.Shape>().Select(shape =>
        {
            var xfrm = shape.ShapeProperties!.Transform2D!;
            return new Box(xfrm.Offset!.X!.Value, xfrm.Offset.Y!.Value, xfrm.Extents!.Cx!.Value, xfrm.Extents.Cy!.Value,
                shape.TextBody!.InnerText, shape.OuterXml);
        }).ToList();
        return (part.Slide!.Descendants<P.Picture>().ToList(), texts, part);
    }

    private static double Points(long emu) => emu / 12700.0;

    [Fact]
    public async Task Text_becomes_text_boxes_and_pictures_stay_pictures_over_the_page_without_them()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("Editable title", 24, pdf.Font(bold: true), 40, 60);
        const string body = "This paragraph wraps over several lines in the PDF and must come back as one text box that can be edited and flows again.";
        pdf.Paragraph(body, 11, pdf.Font(), 40, 120, 300, 14);
        pdf.Line("Red words", 12, pdf.Font(italic: true), 40, 250, (200, 0, 0));
        pdf.Line("filee link", 11, pdf.Font(), 40, 280);
        pdf.Link("https://example.com/filee", 38, 268, 60, 16);
        pdf.Bar(40, 320, 200, 20, (0, 68, 170));
        pdf.Picture(PdfBuilder.Photo(folder, "photo.jpg", MagickFormat.Jpeg), 300, 400, 200, 120);
        var pptx = await ConvertAsync(pdf.Save(Path.Combine(folder, "editable.pdf")), Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, part) = Shapes(pptx, document);

        // The page without its text and pictures, then the photo at its place and size.
        Assert.Equal(2, pictures.Count);
        Assert.Equal("Page 1", pictures[0].NonVisualPictureProperties!.NonVisualDrawingProperties!.Name!.Value);
        var photo = pictures[1].ShapeProperties!.Transform2D!;
        Assert.Equal(300, Points(photo.Offset!.X!.Value), 0);
        Assert.Equal(400, Points(photo.Offset.Y!.Value), 0);
        Assert.Equal((200, 120), (Math.Round(Points(photo.Extents!.Cx!.Value)), Math.Round(Points(photo.Extents.Cy!.Value))));
        Assert.Equal("image/jpeg", part.GetPartById(pictures[1].BlipFill!.Blip!.Embed!.Value!).ContentType);

        // One text box per paragraph, with the PDF's formatting.
        var title = Assert.Single(texts, t => t.Text == "Editable title");
        Assert.Equal(40, Points(title.X), 0);
        Assert.InRange(Points(title.Y), 60 - 24 * 1.5, 60 - 24 * 0.7); // the box's top sits above the baseline
        Assert.Contains("sz=\"2400\"", title.Xml);
        Assert.Contains("b=\"1\"", title.Xml);
        Assert.Contains("wrap=\"none\"", title.Xml);

        var paragraph = Assert.Single(texts, t => t.Text.StartsWith("This paragraph", StringComparison.Ordinal));
        Assert.Equal(body, paragraph.Text);
        Assert.Contains("wrap=\"square\"", paragraph.Xml);
        Assert.Matches("<a:lnSpc><a:spcPts val=\"1400\" ?/></a:lnSpc>", paragraph.Xml); // 14 pt between baselines
        Assert.InRange(Points(paragraph.Width), 300, 320);

        var red = Assert.Single(texts, t => t.Text == "Red words");
        Assert.Contains("C80000", red.Xml);
        Assert.Contains("i=\"1\"", red.Xml);

        var link = Assert.Single(texts, t => t.Text == "filee link");
        Assert.Contains("hlinkClick", link.Xml);
        Assert.Equal(new Uri("https://example.com/filee"), Assert.Single(part.HyperlinkRelationships).Uri);
        Assert.Null(part.NotesSlidePart); // the text is on the slide

        // The background: white where the title was, the blue bar still there.
        var image = (ImagePart)part.GetPartById(pictures[0].BlipFill!.Blip!.Embed!.Value!);
        using var stream = image.GetStream();
        using var background = new MagickImage(stream);
        var scale = background.Width / A4Width;
        double Mean(double x, double y, double width, double height)
        {
            using var crop = background.CloneArea((int)(x * scale), (int)(y * scale), (uint)(width * scale), (uint)(height * scale));
            return crop.Statistics().GetChannel(PixelChannel.Red)!.Mean / Quantum.Max;
        }
        Assert.True(Mean(40, 40, 170, 22) > 0.97, "the title is still drawn in the background");
        Assert.True(Mean(300, 400, 200, 120) > 0.97, "the photo is still drawn in the background");
        Assert.True(Mean(45, 322, 190, 16) < 0.2, "the bar is gone from the background");
    }

    [Fact]
    public async Task Text_turned_with_the_page_comes_back_turned()
    {
        var folder = fx.NewFolder();
        var path = MakePdf(folder, (A4Width, A4Height));
        using (var turned = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
        {
            turned.Pages[0].Rotate = 90; // shown landscape, its text running down the page
            turned.Save(path);
        }

        var pptx = await ConvertAsync(path, Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        var (_, texts, _) = Shapes(pptx, document);
        var heading = Assert.Single(texts, t => t.Text == "Page 1");
        Assert.Contains(texts, t => t.Text == "Text on page number 1 of the deck.");
        // Turned a quarter: the box is as wide as the text and stands across the landscape slide.
        Assert.Matches("rot=\"(5400000|16200000)\"", heading.Xml);
        Assert.True(heading.Width > heading.Height);
    }

    [Fact]
    public async Task Filees_own_pptx_reader_reads_the_text_of_editable_slides()
    {
        var folder = fx.NewFolder();
        var pptx = await ConvertAsync(MakePdf(folder, (960, 540), (960, 540)), Editable);

        var text = PlainTextWriter.Write(PptxReader.Read(pptx, Path.Combine(folder, "media")));

        Assert.Contains("Text on page number 1 of the deck.", text);
        Assert.Contains("Text on page number 2 of the deck.", text);
    }

    [Fact]
    public async Task A_scan_becomes_a_picture_that_can_be_moved()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Picture(PdfBuilder.Photo(folder, "scan.jpg", MagickFormat.Jpeg, 300, 400), 0, 0, A4Width, A4Height);
        var pptx = await ConvertAsync(pdf.Save(Path.Combine(folder, "scan.pdf")), Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, _) = Shapes(pptx, document);
        Assert.Empty(texts);
        Assert.Equal(2, pictures.Count); // the (white) page, and the scan over all of it
        Assert.Equal((0L, 0L), (pictures[1].ShapeProperties!.Transform2D!.Offset!.X!.Value, pictures[1].ShapeProperties!.Transform2D!.Offset!.Y!.Value));
    }

    [Fact]
    public void The_eraser_takes_out_text_and_inline_images_and_keeps_the_rest()
    {
        const string content = "q 1 0 0 rg BT /F1 12 Tf 10 10 Td (a \\) Tj b) Tj [(x) -20 (y)] TJ 0 0 1 rg 1 2 (z) \" (w) ' ET\n" +
            "0 0 100 50 re f BI /W 1 /H 1 /CS /G /BPC 8 ID \u00ff EI Q\n" +
            "BI /W 1 /H 1 /IM true ID \u0080 EI % a comment (Tj)\n/P <</MCID 3>> BDC (kept) EMC";

        var erased = System.Text.Encoding.Latin1.GetString(PdfSlideEraser.EraseContent(System.Text.Encoding.Latin1.GetBytes(content), erasePictures: true));

        Assert.DoesNotContain("Tj", erased.Replace("% a comment (Tj)", "", StringComparison.Ordinal));
        Assert.DoesNotContain("TJ", erased);
        Assert.DoesNotContain("(z)", erased);
        Assert.DoesNotContain("(w)", erased);
        Assert.DoesNotContain("/CS /G", erased); // the inline picture
        Assert.Contains("/IM true", erased); // an image mask stays
        // Colours set inside the text object still apply to what is drawn after it; text objects, fonts and the rest stay.
        Assert.Contains("1 0 0 rg BT /F1 12 Tf 10 10 Td", erased);
        Assert.Contains("0 0 1 rg", erased);
        Assert.Contains("ET\n0 0 100 50 re f", erased);
        Assert.Contains("/P <</MCID 3>> BDC (kept) EMC", erased);

        var withPictures = System.Text.Encoding.Latin1.GetString(PdfSlideEraser.EraseContent(System.Text.Encoding.Latin1.GetBytes(content), erasePictures: false));
        Assert.Contains("/CS /G", withPictures);
    }

    [Fact]
    public async Task Shapes_painted_over_a_picture_keep_it_in_the_background()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Picture(PdfBuilder.Photo(folder, "backdrop.jpg", MagickFormat.Jpeg, 300, 400), 0, 0, A4Width, A4Height);
        pdf.Bar(40, 300, 200, 20, (0, 68, 170));
        pdf.Picture(PdfBuilder.Photo(folder, "small.jpg", MagickFormat.Jpeg), 300, 600, 150, 90);
        pdf.Line("Title on the photo", 20, pdf.Font(bold: true), 40, 100);
        var pptx = await ConvertAsync(pdf.Save(Path.Combine(folder, "over.pdf")), Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, part) = Shapes(pptx, document);
        Assert.Contains(texts, t => t.Text == "Title on the photo");
        // The photo stays under the bar, in the page without its text; the small photo, which nothing covers, moves.
        Assert.Equal(2, pictures.Count);
        var small = pictures[1].ShapeProperties!.Transform2D!;
        Assert.Equal((300, 600), (Math.Round(Points(small.Offset!.X!.Value)), Math.Round(Points(small.Offset.Y!.Value))));
        var background = pictures[0];
        using var stream = ((ImagePart)part.GetPartById(background.BlipFill!.Blip!.Embed!.Value!)).GetStream();
        using var image = new MagickImage(stream);
        var scale = image.Width / A4Width;
        using var bar = image.CloneArea((int)(45 * scale), (int)(302 * scale), (uint)(190 * scale), (uint)(16 * scale));
        Assert.True(bar.Statistics().GetChannel(PixelChannel.Blue)!.Mean / Quantum.Max > 0.5, "the bar is drawn over the photo");
        using var photo = image.CloneArea((int)(300 * scale), (int)(500 * scale), (uint)(200 * scale), (uint)(200 * scale));
        Assert.True(photo.Statistics().GetChannel(PixelChannel.Red)!.Mean / Quantum.Max < 0.97, "the photo is in the background");
    }

    [Fact]
    public async Task A_transparent_picture_stays_in_the_background()
    {
        var folder = fx.NewFolder();
        var logo = Path.Combine(folder, "logo.png");
        using (var see = new MagickImage(new MagickColor("#FF000080"), 100, 100))
            see.Write(logo, MagickFormat.Png32);
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("Under the logo", 12, pdf.Font(), 40, 100);
        pdf.Picture(logo, 300, 400, 100, 100);
        var pptx = await ConvertAsync(pdf.Save(Path.Combine(folder, "logo.pdf")), Editable);

        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, _) = Shapes(pptx, document);
        Assert.Single(pictures); // not an opaque rectangle over the slide
        Assert.Contains(texts, t => t.Text == "Under the logo");
    }

    [Fact]
    public async Task Text_painted_under_a_picture_is_left_out()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("Hidden behind the scan", 12, pdf.Font(), 40, 100);
        pdf.Picture(PdfBuilder.Photo(folder, "scan.jpg", MagickFormat.Jpeg, 300, 400), 0, 0, A4Width, A4Height);
        pdf.Line("Printed on the scan", 12, pdf.Font(), 40, 200);
        var pptx = await ConvertAsync(pdf.Save(Path.Combine(folder, "ocr.pdf")), Editable);

        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, _) = Shapes(pptx, document);
        Assert.Equal(2, pictures.Count); // the page, and the scan that can be moved
        Assert.DoesNotContain(texts, t => t.Text.Contains("Hidden", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.Text == "Printed on the scan");
    }

    /// <summary>
    /// A PDF written by hand: a page per content stream, with Helvetica as /F1 and the form /Fm1 (drawing
    /// <paramref name="form"/>, Helvetica as /F1 too) in its resources.
    /// </summary>
    private static string HandMadePdf(string path, string form, params string[] pages) => HandMadePdf(path, form, null, pages);

    /// <param name="more">Adds to the resources of each page.</param>
    private static string HandMadePdf(string path, string form, Action<PdfSharp.Pdf.PdfDocument, PdfSharp.Pdf.PdfDictionary>? more, string[] pages)
    {
        using var document = new PdfSharp.Pdf.PdfDocument();
        var font = new PdfSharp.Pdf.PdfDictionary(document);
        font.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Font");
        font.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/Type1");
        font.Elements["/BaseFont"] = new PdfSharp.Pdf.PdfName("/Helvetica");
        font.Elements["/Encoding"] = new PdfSharp.Pdf.PdfName("/WinAnsiEncoding");
        document.Internals.AddObject(font);
        PdfSharp.Pdf.PdfDictionary Resources(bool withForm, PdfSharp.Pdf.PdfDictionary? xForm)
        {
            var fonts = new PdfSharp.Pdf.PdfDictionary(document);
            fonts.Elements["/F1"] = font.Reference;
            var resources = new PdfSharp.Pdf.PdfDictionary(document);
            resources.Elements["/Font"] = fonts;
            if (withForm)
            {
                var xObjects = new PdfSharp.Pdf.PdfDictionary(document);
                xObjects.Elements["/Fm1"] = xForm!.Reference;
                resources.Elements["/XObject"] = xObjects;
            }
            return resources;
        }

        var shared = new PdfSharp.Pdf.PdfDictionary(document);
        shared.CreateStream(System.Text.Encoding.Latin1.GetBytes(form));
        shared.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/XObject");
        shared.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/Form");
        shared.Elements["/BBox"] = new PdfSharp.Pdf.PdfArray(document, new PdfSharp.Pdf.PdfInteger(0), new PdfSharp.Pdf.PdfInteger(0),
            new PdfSharp.Pdf.PdfInteger((int)A4Width), new PdfSharp.Pdf.PdfInteger((int)A4Height));
        shared.Elements["/Resources"] = Resources(false, null);
        document.Internals.AddObject(shared);
        foreach (var content in pages)
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = new PdfSharp.Pdf.PdfArray(document, new PdfSharp.Pdf.PdfInteger(0), new PdfSharp.Pdf.PdfInteger(0),
                new PdfSharp.Pdf.PdfInteger((int)A4Width), new PdfSharp.Pdf.PdfInteger((int)A4Height));
            var resources = Resources(true, shared);
            more?.Invoke(document, resources);
            page.Elements["/Resources"] = resources;
            var stream = new PdfSharp.Pdf.PdfDictionary(document);
            stream.CreateStream(System.Text.Encoding.Latin1.GetBytes(content));
            document.Internals.AddObject(stream);
            page.Elements["/Contents"] = stream.Reference;
        }
        document.Save(path);
        return path;
    }

    [Fact]
    public async Task A_picture_slide_keeps_the_text_of_a_form_it_shares_with_an_editable_page()
    {
        var folder = fx.NewFolder();
        const string header = "BT /F1 14 Tf 40 800 Td (Running header) Tj ET";
        var path = HandMadePdf(Path.Combine(folder, "shared.pdf"), header,
            "/Fm1 Do BT /F1 12 Tf 40 700 Td (Readable body text) Tj ET",
            // A font the page doesn't have: PdfPig gives no letters for its text, and the page becomes a picture slide.
            "/Fm1 Do BT /F9 12 Tf 40 700 Td (Lost text) Tj ET");
        var pptx = await ConvertAsync(path, Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        var (_, editableTexts, _) = Shapes(pptx, document, 0);
        Assert.Contains(editableTexts, t => t.Text == "Running header");
        var (pictures, texts, part) = Shapes(pptx, document, 1);
        Assert.Empty(texts);
        using var stream = ((ImagePart)part.GetPartById(Assert.Single(pictures).BlipFill!.Blip!.Embed!.Value!)).GetStream();
        using var image = new MagickImage(stream);
        var scale = image.Width / A4Width;
        using var top = image.CloneArea((int)(40 * scale), (int)(30 * scale), (uint)(100 * scale), (uint)(14 * scale));
        Assert.True(top.Statistics().GetChannel(PixelChannel.Red)!.Mean / Quantum.Max < 0.95, "the header is drawn on the picture slide");
    }

    private const string InlinePicture = "q 100 0 0 100 50 50 cm BI /W 1 /H 1 /CS /G /BPC 8 ID ÿ EI Q";

    [Theory]
    [InlineData(InlinePicture, false)]
    [InlineData("q 0 0 300 300 re W n " + InlinePicture + " Q", false)] // a clip holding all of it
    [InlineData("q 0 0 100 100 re W n " + InlinePicture + " Q", true)] // cropped
    [InlineData("q 50 100 m 50 150 100 150 100 100 c h W n " + InlinePicture + " Q", true)] // cut to a curve
    [InlineData("q 0 0 100 100 re W n Q " + InlinePicture, false)] // a clip that ended before it
    [InlineData("BT 7 Tr /F1 12 Tf (a) Tj ET " + InlinePicture, true)] // text as the clip
    [InlineData(InlinePicture + " 60 60 20 20 re f", true)] // a box painted over it
    [InlineData(InlinePicture + " 300 300 20 20 re f", false)] // a box painted elsewhere
    [InlineData("60 60 20 20 re f " + InlinePicture, false)] // a box painted under it
    [InlineData(InlinePicture + " 2 w 40 150 m 200 150 l S", true)] // a line along its top edge
    [InlineData(InlinePicture + " q 10 0 0 10 70 70 cm BI /W 1 /H 1 /IM true ID \u0080 EI Q", true)] // an image mask over it
    [InlineData(InlinePicture + " q 10 0 0 10 300 300 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI Q", false)] // another picture
    public void A_picture_stays_in_the_background_when_it_cant_lie_over_the_rest(string content, bool stays) =>
        Assert.Equal(stays, PdfSlidePainting.ReadContent(System.Text.Encoding.Latin1.GetBytes(content)).Pictures[0].Stays);

    private const string OtherPicture = "q 100 0 0 100 300 300 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI Q";

    [Theory]
    [InlineData(InlinePicture + " " + OtherPicture, false, false)]
    [InlineData(InlinePicture + " " + OtherPicture + " 310 310 20 20 re f", false, true)] // a box over the second one only
    [InlineData(InlinePicture + " q 0 0 350 350 re W n " + OtherPicture + " Q", false, true)] // the second one cropped
    [InlineData(InlinePicture + " q 0 0 180 180 re W n q 100 0 0 100 100 100 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI Q Q", true, true)] // cropped, over the first one
    [InlineData(InlinePicture + " q 100 0 0 100 100 100 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI Q", false, false)] // whole and opaque over the first one
    public void Only_the_pictures_that_cant_lie_over_the_rest_stay(string content, bool first, bool second) =>
        Assert.Equal(new[] { first, second }, PdfSlidePainting.ReadContent(System.Text.Encoding.Latin1.GetBytes(content)).Pictures.Select(p => p.Stays));

    [Fact]
    public void Each_picture_knows_the_text_painted_before_it()
    {
        var painting = PdfSlidePainting.ReadContent(System.Text.Encoding.Latin1.GetBytes(
            "BT /F1 12 Tf (a) Tj [(b)] TJ ET " + InlinePicture + " BT (c) ' ET q 0 0 10 10 re W n " + InlinePicture + " Q"));

        Assert.True(painting.Sure);
        Assert.Equal(3, painting.TextShows);
        Assert.Equal(new[] { 2, 3 }, painting.Pictures.Select(p => p.TextShown));
        Assert.Equal(new[] { true, false }, painting.Pictures.Select(p => p.Covers)); // the second one is cropped
        Assert.Equal(new[] { false, true }, painting.Pictures.Select(p => p.Stays));
    }

    private static PdfSlidePainting.Page Painting(string content) =>
        PdfSlidePainting.ReadContent(System.Text.Encoding.Latin1.GetBytes(content));

    [Theory]
    [InlineData("", false)]
    [InlineData("0 0 100 100 re f", true)] // a box over it
    [InlineData("0 0 100 100 re S", false)] // only its outline
    [InlineData("0 0 30 100 re f", false)] // a box beside it
    [InlineData("0 0 m 50 100 l 100 0 l f", false)] // not a rectangle: it may show
    [InlineData("/Pattern cs /P0 scn 0 0 100 100 re f", false)] // a pattern may have holes
    [InlineData("q 0 0 30 30 re W n 0 0 100 100 re f Q", false)] // the box is cropped beside it
    [InlineData("q 0 0 90 90 re W n 100 0 0 100 0 0 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u00ff EI Q", true)] // a cropped picture
    public void Text_under_something_opaque_is_hidden(string after, bool hidden) =>
        Assert.Equal(hidden, Painting("BT /F1 12 Tf 50 50 Td (a) Tj ET " + after).Hides(1, 50, 50));

    [Fact]
    public void Text_outside_its_clip_and_on_top_is_told_apart()
    {
        var painting = Painting("q 0 0 100 100 re W n BT (a) Tj ET Q 0 0 300 300 re f BT (b) Tj ET");
        Assert.True(painting.Hides(1, 200, 50));
        Assert.False(painting.Hides(2, 200, 50)); // painted after the box
        Assert.Equal(new[] { 1, 2 }, painting.SeenTexts);
        Assert.Equal(new[] { 3 }, Painting("BT () Tj 3 Tr (a) Tj 0 Tr (b) Tj ET").SeenTexts);
    }

    [Theory]
    [InlineData("BT (a) Tj ET")]
    [InlineData("BT 3 Tr (a) Tj ET")] // an OCR layer
    [InlineData("q BT 7 Tr (a) Tj ET Q", 1)] // a clip for what is painted next
    [InlineData("/Pattern cs /P0 scn BT (a) Tj ET", 1)]
    [InlineData("/Pattern cs /P0 scn 0 0 9 9 re f 0 g BT (a) Tj ET")] // the pattern is over
    [InlineData("BT (a) Tj /Pattern cs /P0 scn (b) Tj 0 g (c) Tj ET", 2)] // only the text filled with it
    public void Text_a_text_box_cant_show_stays_in_the_background(string content, params int[] staying) =>
        Assert.Equal(staying, Painting(content).Staying.Order());

    [Fact]
    public void The_eraser_leaves_the_text_and_pictures_it_is_told_to()
    {
        var content = System.Text.Encoding.Latin1.GetBytes("BT (a) Tj (b) Tj ET " + InlinePicture + " " + OtherPicture);
        var erased = System.Text.Encoding.Latin1.GetString(PdfSlideEraser.EraseContent(content,
            (part, n) => part == PdfSlidePainting.Part.Page(0) && n == 1, (part, n) => n == 0));

        // The text taken out still moves the position on, unseen; the text that stays is drawn as it was.
        Assert.Contains("3 Tr (a) Tj 0 Tr", erased, StringComparison.Ordinal);
        Assert.Contains("(b) Tj ET", erased, StringComparison.Ordinal);
        Assert.Contains("ID \u00ff EI", erased, StringComparison.Ordinal); // the first picture
        Assert.DoesNotContain("\u0080", erased, StringComparison.Ordinal); // the second one
    }

    [Fact]
    public void The_data_of_an_inline_image_may_read_like_its_end()
    {
        // 20 bytes with " EI (" in them, which would open a string and swallow everything after the picture.
        foreach (var header in new[] { "/W 10 /H 2 /CS /G /BPC 8", "/W 10 /H 2 /CS /G /BPC 8 /F /Fl /L 20" })
        {
            var content = System.Text.Encoding.Latin1.GetBytes($"BI {header} ID AAAA EI (BBBBBBBBBBB\nEI 1 0 0 rg BT (gone) Tj ET 0 0 9 9 re f");
            Assert.Equal("  1 0 0 rg BT   ET 0 0 9 9 re f".Replace(" ", "", StringComparison.Ordinal),
                System.Text.Encoding.Latin1.GetString(PdfSlideEraser.EraseContent(content, erasePictures: true)).Replace(" ", "", StringComparison.Ordinal));
        }
        // Compressed data without a length: what follows the real end is a content stream, not more data.
        var compressed = System.Text.Encoding.Latin1.GetBytes("BI /W 10 /H 2 /CS /G /BPC 8 /F /Fl ID \u0099\u0001 EI \u0002\u00ff\u0003 EI Q");
        Assert.Equal("Q", System.Text.Encoding.Latin1.GetString(PdfSlideEraser.EraseContent(compressed, erasePictures: true)).Trim());
    }

    [Fact]
    public async Task Text_the_pdf_hides_is_no_text_box()
    {
        var folder = fx.NewFolder();
        PdfSharp.Pdf.PdfDictionary? off = null;
        var path = HandMadePdf(Path.Combine(folder, "hidden.pdf"), "", (document, resources) =>
        {
            if (off is null)
            {
                off = new PdfSharp.Pdf.PdfDictionary(document);
                off.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/OCG");
                off.Elements["/Name"] = new PdfSharp.Pdf.PdfString("Off");
                document.Internals.AddObject(off);
                var configuration = new PdfSharp.Pdf.PdfDictionary(document);
                configuration.Elements["/OFF"] = new PdfSharp.Pdf.PdfArray(document, off.Reference!);
                var layers = new PdfSharp.Pdf.PdfDictionary(document);
                layers.Elements["/OCGs"] = new PdfSharp.Pdf.PdfArray(document, off.Reference!);
                layers.Elements["/D"] = configuration;
                document.Internals.Catalog.Elements["/OCProperties"] = layers;
            }
            var properties = new PdfSharp.Pdf.PdfDictionary(document);
            properties.Elements["/L0"] = off.Reference;
            resources.Elements["/Properties"] = properties;
        },
        [
            "BT /F1 12 Tf 40 700 Td (Old price) Tj ET 1 g 30 690 200 30 re f 0 g BT /F1 12 Tf 40 700 Td (New price) Tj ET " +
            "q 0 0 200 200 re W n BT /F1 12 Tf 40 100 Td (Inside) Tj 300 0 Td (Cropped) Tj ET Q " +
            "/OC /L0 BDC BT /F1 12 Tf 40 500 Td (Layer) Tj ET EMC",
        ]);
        var pptx = await ConvertAsync(path, Editable);

        using var document = PresentationDocument.Open(pptx, false);
        var (_, texts, _) = Shapes(pptx, document);
        Assert.Equal(["Inside", "New price"], texts.Select(t => t.Text).Order(StringComparer.Ordinal));
    }

    /// <summary>Adds /Faint, a graphics state painting at 15 %, to a page's resources.</summary>
    private static void FaintState(PdfSharp.Pdf.PdfDocument document, PdfSharp.Pdf.PdfDictionary resources)
    {
        var faint = new PdfSharp.Pdf.PdfDictionary(document);
        faint.Elements["/ca"] = new PdfSharp.Pdf.PdfReal(0.15);
        var states = new PdfSharp.Pdf.PdfDictionary(document);
        states.Elements["/Faint"] = faint;
        resources.Elements["/ExtGState"] = states;
    }

    /// <summary>The darkest the background picture of a slide is in a part of the page (points from its top-left corner), 0 to 1, in one channel.</summary>
    private static double Darkest(SlidePart part, P.Picture background, double x, double y, double width, double height, PixelChannel channel = PixelChannel.Red)
    {
        using var stream = ((ImagePart)part.GetPartById(background.BlipFill!.Blip!.Embed!.Value!)).GetStream();
        using var image = new MagickImage(stream);
        var scale = image.Width / A4Width;
        using var crop = image.CloneArea((int)(x * scale), (int)(y * scale), (uint)(width * scale), (uint)(height * scale));
        return crop.Statistics().GetChannel(channel)!.Minimum / Quantum.Max;
    }

    [Theory]
    [InlineData("q BT /F1 60 Tf 7 Tr 40 400 Td (Clip) Tj ET 1 0 0 rg 0 0 595 842 re f Q", true)] // letters filled by a box behind them
    [InlineData("q /Faint gs BT /F1 90 Tf 40 400 Td (DRAFT) Tj ET Q", true)] // a watermark
    [InlineData("BT /Glyphs 12 Tf 40 400 Td <00240025> Tj ET", false)] // glyph numbers, no Unicode map
    public async Task Text_a_text_box_cant_show_stays_in_the_background_and_the_rest_is_editable(string content, bool drawn)
    {
        var folder = fx.NewFolder();
        var path = HandMadePdf(Path.Combine(folder, "stays.pdf"), "", (document, resources) =>
        {
            FaintState(document, resources);

            var system = new PdfSharp.Pdf.PdfDictionary(document);
            system.Elements["/Registry"] = new PdfSharp.Pdf.PdfString("Adobe");
            system.Elements["/Ordering"] = new PdfSharp.Pdf.PdfString("Identity");
            system.Elements["/Supplement"] = new PdfSharp.Pdf.PdfInteger(0);
            var glyphs = new PdfSharp.Pdf.PdfDictionary(document);
            glyphs.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Font");
            glyphs.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/CIDFontType2");
            glyphs.Elements["/BaseFont"] = new PdfSharp.Pdf.PdfName("/Helvetica");
            glyphs.Elements["/CIDSystemInfo"] = system;
            var descriptor = new PdfSharp.Pdf.PdfDictionary(document);
            descriptor.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/FontDescriptor");
            descriptor.Elements["/FontName"] = new PdfSharp.Pdf.PdfName("/Helvetica");
            descriptor.Elements["/Flags"] = new PdfSharp.Pdf.PdfInteger(4);
            document.Internals.AddObject(descriptor);
            glyphs.Elements["/FontDescriptor"] = descriptor.Reference;
            document.Internals.AddObject(glyphs);
            var font = new PdfSharp.Pdf.PdfDictionary(document);
            font.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Font");
            font.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/Type0");
            font.Elements["/BaseFont"] = new PdfSharp.Pdf.PdfName("/Helvetica");
            font.Elements["/Encoding"] = new PdfSharp.Pdf.PdfName("/Identity-H");
            font.Elements["/DescendantFonts"] = new PdfSharp.Pdf.PdfArray(document, glyphs.Reference!);
            ((PdfSharp.Pdf.PdfDictionary)resources.Elements["/Font"]!).Elements["/Glyphs"] = font;
        }, ["BT /F1 12 Tf 40 700 Td (Readable body text) Tj ET " + content, "BT /F1 12 Tf 40 700 Td (Only readable text) Tj ET"]);
        var pptx = await ConvertAsync(path, Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, part) = Shapes(pptx, document, 0);
        Assert.Equal("Readable body text", Assert.Single(texts).Text);
        Assert.Equal([2], PdfSlidePainting.Read(File.ReadAllBytes(path), [0], TestContext.Current.CancellationToken)[0].Staying);
        if (drawn) // in the background, where it is in the PDF (the green of red letters, the grey of faint black ones)
            Assert.True(Darkest(part, Assert.Single(pictures), 50, 395, 150, 40, PixelChannel.Green) < 0.95, "the text stays in the background");
        Assert.Equal("Only readable text", Assert.Single(Shapes(pptx, document, 1).Texts).Text);
    }

    [Theory]
    [InlineData("BT /F1 40 Tf 40 600 Td (Wide words) Tj /Faint gs (DRAFT) Tj ET", 245, 210, 45, 210)] // after it on the line
    [InlineData("BT /F1 40 Tf 60 TL 40 720 Td (One) ' /Faint gs (DRAFT) ' ET", 45, 210, 45, 150)] // on the line after it
    public async Task Text_that_stays_keeps_its_place_after_text_that_is_taken_out(string content, double inkX, double inkY, double emptyX, double emptyY)
    {
        var folder = fx.NewFolder();
        var pptx = await ConvertAsync(HandMadePdf(Path.Combine(folder, "place.pdf"), "", FaintState, [content]), Editable);

        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, part) = Shapes(pptx, document);
        Assert.DoesNotContain("DRAFT", Assert.Single(texts).Text, StringComparison.Ordinal);
        var background = Assert.Single(pictures);
        Assert.True(Darkest(part, background, inkX, inkY, 100, 32) < 0.95, "the faint text is where the PDF has it");
        Assert.True(Darkest(part, background, emptyX, emptyY, 100, 32) > 0.97, "nothing is where the other text was");
    }

    [Fact]
    public async Task Only_the_picture_a_watermark_is_painted_over_stays_in_the_background()
    {
        var folder = fx.NewFolder();
        var path = HandMadePdf(Path.Combine(folder, "watermark.pdf"), "", FaintState,
        [
            "q 200 0 0 150 40 300 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI Q q 200 0 0 150 300 300 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI Q " +
            "BT /F1 12 Tf 40 700 Td (Readable body text) Tj ET q /Faint gs BT /F1 60 Tf 50 350 Td (DRAFT) Tj ET Q",
        ]);
        var pptx = await ConvertAsync(path, Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        var (pictures, texts, part) = Shapes(pptx, document);
        Assert.Equal("Readable body text", Assert.Single(texts).Text);
        // The page, with the first picture under the watermark, and the second picture over it.
        Assert.Equal(2, pictures.Count);
        Assert.Equal(300, Points(pictures[1].ShapeProperties!.Transform2D!.Offset!.X!.Value), 0);
        Assert.InRange(Darkest(part, pictures[0], 60, 505, 150, 30), 0.4, 0.6);
        Assert.True(Darkest(part, pictures[0], 310, 400, 180, 130) > 0.97, "the second picture is gone from the background");
    }

    [Fact]
    public async Task Text_of_a_form_that_stays_where_one_page_draws_it_stays_on_every_page()
    {
        var folder = fx.NewFolder();
        var path = HandMadePdf(Path.Combine(folder, "faint-header.pdf"), "BT /F1 14 Tf 40 800 Td (Running header) Tj ET", FaintState,
            ["q /Faint gs /Fm1 Do Q BT /F1 12 Tf 40 700 Td (Body one) Tj ET", "/Fm1 Do BT /F1 12 Tf 40 700 Td (Body two) Tj ET"]);
        var pptx = await ConvertAsync(path, Editable);

        ValidPackage(pptx);
        using var document = PresentationDocument.Open(pptx, false);
        Assert.Equal("Body one", Assert.Single(Shapes(pptx, document, 0).Texts).Text);
        var (pictures, texts, part) = Shapes(pptx, document, 1);
        Assert.Equal("Body two", Assert.Single(texts).Text);
        // The form is erased once: the header stays in the second page's background too, and isn't lost.
        Assert.True(Darkest(part, Assert.Single(pictures), 40, 30, 100, 14) < 0.5, "the header is drawn in the background");
    }

    [Fact]
    public async Task Glyphs_without_characters_stay_in_the_background()
    {
        var folder = fx.NewFolder();
        var path = HandMadePdf(Path.Combine(folder, "glyphs.pdf"), "",
            "BT /F1 12 Tf 40 700 Td (Readable body text) Tj ET BT /F1 12 Tf 40 600 Td (\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u000e\u000f) Tj ET");
        var pptx = await ConvertAsync(path, Editable);

        using var document = PresentationDocument.Open(pptx, false);
        Assert.Equal("Readable body text", Assert.Single(Shapes(pptx, document).Texts).Text);
    }

    [Fact]
    public async Task A_bullet_in_a_symbol_font_is_written_without_the_font()
    {
        var folder = fx.NewFolder();
        var path = HandMadePdf(Path.Combine(folder, "bullet.pdf"), "", (document, resources) =>
        {
            var symbol = new PdfSharp.Pdf.PdfDictionary(document);
            symbol.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Font");
            symbol.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/Type1");
            symbol.Elements["/BaseFont"] = new PdfSharp.Pdf.PdfName("/Symbol");
            ((PdfSharp.Pdf.PdfDictionary)resources.Elements["/Font"]!).Elements["/Sy"] = symbol;
        }, ["BT /Sy 12 Tf 40 700 Td (\u00b7) Tj ET BT /F1 12 Tf 60 700 Td (Item) Tj ET"]);
        var pptx = await ConvertAsync(path, Editable);

        using var document = PresentationDocument.Open(pptx, false);
        var (_, texts, _) = Shapes(pptx, document);
        Assert.Contains(texts, t => t.Text.Contains('\u2022', StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Xml.Contains("typeface=\"Symbol\"", StringComparison.Ordinal));
    }

    [Fact]
    public void A_picture_in_a_faded_form_stays_in_the_background_whatever_the_form_sets()
    {
        var folder = fx.NewFolder();
        PdfSharp.Pdf.PdfDictionary States(PdfSharp.Pdf.PdfDocument document, string name, double alpha)
        {
            var state = new PdfSharp.Pdf.PdfDictionary(document);
            state.Elements["/ca"] = new PdfSharp.Pdf.PdfReal(alpha);
            var states = new PdfSharp.Pdf.PdfDictionary(document);
            states.Elements[name] = state;
            return states;
        }
        var path = HandMadePdf(Path.Combine(folder, "faded.pdf"), "/Full gs " + InlinePicture, (document, resources) =>
        {
            resources.Elements["/ExtGState"] = States(document, "/Faint", 0.2);
            var forms = (PdfSharp.Pdf.PdfDictionary)resources.Elements["/XObject"]!;
            var form = (PdfSharp.Pdf.PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)forms.Elements["/Fm1"]!).Value;
            ((PdfSharp.Pdf.PdfDictionary)form.Elements["/Resources"]!).Elements["/ExtGState"] = States(document, "/Full", 1);
        }, ["q /Faint gs /Fm1 Do Q", "/Fm1 Do"]);

        var pages = PdfSlidePainting.Read(File.ReadAllBytes(path), [0, 1], TestContext.Current.CancellationToken);
        Assert.True(pages[0].Pictures[0].Stays);
        Assert.False(pages[1].Pictures[0].Stays);
    }

    // ───────────────────────── Routes ─────────────────────────

    [Fact]
    public void Picture_slides_come_from_a_pdf_only_and_leave_every_other_route_as_it_was()
    {
        var everyEngine = fx.Converters.Select(c => c.Id).ToArray();
        var with = fx.Catalog.CreatePlanner(everyEngine);
        var without = new ConverterCatalog(fx.Converters.Where(c => c is not PdfSlidesConverter)) { Priority = fx.Catalog.Priority }
            .CreatePlanner(everyEngine);

        Assert.Equal(["pdf-slides"], with.Plan("pdf", "pptx")!.Steps.Select(s => s.Converter.Id));

        var formats = FormatRegistry.Known.Select(f => f.Id).ToList();
        var checkedRoutes = 0;
        foreach (var from in formats)
        {
            foreach (var to in formats.Where(t => t != from && (from, t) != ("pdf", "pptx")))
            {
                var route = with.Plan(from, to);
                var before = without.Plan(from, to);
                Assert.False(route?.Steps.Any(s => s.Converter is PdfSlidesConverter) ?? false,
                    $"{from} → {to} goes through picture slides: {string.Join(" → ", route?.Steps.Select(s => s.To) ?? [])}");
                Assert.Equal(before is null, route is null);
                if (before is null)
                    continue;
                Assert.Equal(before.Cost, route!.Cost);
                Assert.Equal(before.Steps.Select(s => (s.Converter.Id, s.To)), route.Steps.Select(s => (s.Converter.Id, s.To)));
                checkedRoutes++;
            }
        }
        Assert.True(checkedRoutes > 1000);

        // Presentations keep their own routes to PDF and images (PPTX → PDF is not changed by a PDF → PPTX edge).
        Assert.DoesNotContain(with.Plan("pptx", "pdf")!.Steps, s => s.Converter is PdfSlidesConverter);
    }
}
