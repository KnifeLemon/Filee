// 2.x's editable PDF → PPTX tests (#1150), run on the built-in engines' editable slides: text boxes with the PDF's
// formatting, pictures at their place, text at an angle, pictures and text that stay in the background, text hidden
// under a picture, and picture slides that share a form with an editable page. The tests of 2.x's content-stream eraser
// and painting reader are left out: the built-in engines rebuild the page instead of erasing it.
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

public class PdfEditableSlidesRouteTests(EngineFixture fx) : IClassFixture<EngineFixture>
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
        // Text boxes only: rectangles and lines are shapes too.
        var texts = part.Slide!.Descendants<P.Shape>().Where(shape => shape.NonVisualShapeProperties?.NonVisualShapeDrawingProperties?.TextBox?.Value == true).Select(shape =>
        {
            var xfrm = shape.ShapeProperties!.Transform2D!;
            return new Box(xfrm.Offset!.X!.Value, xfrm.Offset.Y!.Value, xfrm.Extents!.Cx!.Value, xfrm.Extents.Cy!.Value,
                shape.TextBody!.InnerText, shape.OuterXml);
        }).ToList();
        return (part.Slide!.Descendants<P.Picture>().ToList(), texts, part);
    }

    private static double Points(long emu) => emu / 12700.0;

    /// <summary>The slide's shapes that are no text boxes (rectangles, lines), with their box in points and their fill.</summary>
    private static List<(double X, double Y, double Width, double Height, string? Fill)> Graphics(SlidePart part) =>
        [.. part.Slide!.Descendants<P.Shape>().Where(shape => shape.NonVisualShapeProperties?.NonVisualShapeDrawingProperties?.TextBox?.Value != true).Select(shape =>
        {
            var xfrm = shape.ShapeProperties!.Transform2D!;
            var fill = shape.ShapeProperties.GetFirstChild<DocumentFormat.OpenXml.Drawing.SolidFill>()?.RgbColorModelHex?.Val?.Value;
            return (Points(xfrm.Offset!.X!.Value), Points(xfrm.Offset.Y!.Value), Points(xfrm.Extents!.Cx!.Value), Points(xfrm.Extents.Cy!.Value), fill);
        })];

    /// <summary>Where an element stands among the shapes of the slide, back to front.</summary>
    private static int Stacked(SlidePart part, OpenXmlElement element) =>
        part.Slide!.CommonSlideData!.ShapeTree!.ChildElements.ToList().IndexOf(element);

    /// <summary>Where the rectangle at (<paramref name="x"/>, <paramref name="y"/>) stands among the shapes of the slide.</summary>
    private static int StackedRectangle(SlidePart part, double x, double y) =>
        part.Slide!.CommonSlideData!.ShapeTree!.ChildElements.ToList().FindIndex(e => e is P.Shape shape
            && shape.ShapeProperties?.Transform2D is { } xfrm && Math.Abs(Points(xfrm.Offset!.X!.Value) - x) < 1 && Math.Abs(Points(xfrm.Offset.Y!.Value) - y) < 1);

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

        // The photo at its place and size, and no picture of the page: the slide is rebuilt (the bar is a shape, below).
        var photo = Assert.Single(pictures).ShapeProperties!.Transform2D!;
        Assert.Equal(300, Points(photo.Offset!.X!.Value), 0);
        Assert.Equal(400, Points(photo.Offset.Y!.Value), 0);
        Assert.Equal((200, 120), (Math.Round(Points(photo.Extents!.Cx!.Value)), Math.Round(Points(photo.Extents.Cy!.Value))));
        Assert.Equal("image/jpeg", part.GetPartById(pictures[0].BlipFill!.Blip!.Embed!.Value!).ContentType);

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

        // The blue bar still there, as a rectangle; the title and the photo are drawn nowhere else.
        var bar = Assert.Single(Graphics(part));
        Assert.Equal((40, 320, 200, 20, "0044AA"), (Math.Round(bar.X), Math.Round(bar.Y), Math.Round(bar.Width), Math.Round(bar.Height), bar.Fill));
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
        // The scan over all of the (white) slide, a picture of its own.
        var scan = Assert.Single(pictures).ShapeProperties!.Transform2D!;
        Assert.Equal((0L, 0L), (scan.Offset!.X!.Value, scan.Offset.Y!.Value));
        Assert.Equal((A4Width, A4Height), (Math.Round(Points(scan.Extents!.Cx!.Value)), Math.Round(Points(scan.Extents.Cy!.Value))));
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
        // The photo stays under the bar, over all of the slide; the small photo, which nothing covers, moves.
        Assert.Equal(2, pictures.Count);
        var backdrop = pictures[0].ShapeProperties!.Transform2D!;
        Assert.Equal((0.0, 0.0, A4Width, A4Height), (Math.Round(Points(backdrop.Offset!.X!.Value)), Math.Round(Points(backdrop.Offset.Y!.Value)),
            Math.Round(Points(backdrop.Extents!.Cx!.Value)), Math.Round(Points(backdrop.Extents.Cy!.Value))));
        var small = pictures[1].ShapeProperties!.Transform2D!;
        Assert.Equal((300, 600), (Math.Round(Points(small.Offset!.X!.Value)), Math.Round(Points(small.Offset.Y!.Value))));
        var bar = StackedRectangle(part, 40, 300);
        Assert.True(bar > Stacked(part, pictures[0]), "the bar is drawn over the photo");
        Assert.Contains(Graphics(part), g => Math.Round(g.X) == 40 && Math.Round(g.Y) == 300 && g.Fill == "0044AA");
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
        Assert.Single(pictures); // the scan, which can be moved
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

    private const string OtherPicture = "q 100 0 0 100 300 300 cm BI /W 1 /H 1 /CS /G /BPC 8 ID \u0080 EI Q";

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

    /// <summary>
    /// The darkest a picture of a slide shows a part of the page (points from its top-left corner), 0 to 1, in one
    /// channel: the picture over white where it lies on the slide (its place and size), white where it doesn't reach.
    /// </summary>
    private static double Darkest(SlidePart part, P.Picture background, double x, double y, double width, double height, PixelChannel channel = PixelChannel.Red)
    {
        using var stream = ((ImagePart)part.GetPartById(background.BlipFill!.Blip!.Embed!.Value!)).GetStream();
        using var picture = new MagickImage(stream);
        using var image = new MagickImage(MagickColors.White, picture.Width, picture.Height);
        image.Composite(picture, CompositeOperator.Over);
        var xfrm = background.ShapeProperties!.Transform2D!;
        var (left, top) = (Points(xfrm.Offset!.X!.Value), Points(xfrm.Offset.Y!.Value));
        var (scaleX, scaleY) = (image.Width / Points(xfrm.Extents!.Cx!.Value), image.Height / Points(xfrm.Extents.Cy!.Value));
        var (from, to) = (Math.Max(x, left), Math.Min(x + width, left + image.Width / scaleX));
        var (fromY, toY) = (Math.Max(y, top), Math.Min(y + height, top + image.Height / scaleY));
        if (to <= from || toY <= fromY)
            return 1; // the picture doesn't reach there: the white slide
        using var crop = image.CloneArea((int)((from - left) * scaleX), (int)((fromY - top) * scaleY),
            (uint)Math.Max(1, (to - from) * scaleX), (uint)Math.Max(1, (toY - fromY) * scaleY));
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
        // The two pictures, which can be moved, and the watermark drawn over the first one only.
        Assert.Equal(3, pictures.Count);
        Assert.Equal(40, Points(pictures[0].ShapeProperties!.Transform2D!.Offset!.X!.Value), 0);
        Assert.Equal(300, Points(pictures[1].ShapeProperties!.Transform2D!.Offset!.X!.Value), 0);
        Assert.InRange(Darkest(part, pictures[0], 60, 505, 150, 30), 0.4, 0.6);
        var watermark = pictures[2];
        Assert.True(Stacked(part, watermark) > Stacked(part, pictures[0]), "the watermark is over the first picture");
        Assert.True(Darkest(part, watermark, 55, 450, 150, 40) < 0.95, "the watermark is drawn over the first picture");
        Assert.True(Darkest(part, watermark, 310, 400, 180, 130) > 0.97, "the watermark leaves the second picture alone");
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
        var (_, texts, _) = Shapes(pptx, document, 1);
        // Where the second page draws the form as it is, its header isn't lost: it is text there.
        Assert.Equal(["Body two", "Running header"], texts.Select(t => t.Text).Order(StringComparer.Ordinal));
        var (firstPictures, _, firstPart) = Shapes(pptx, document, 0);
        Assert.True(Darkest(firstPart, Assert.Single(firstPictures), 40, 30, 100, 14) < 0.95, "the faint header is drawn on the first page");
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

    // ───────────────────────── Routes ─────────────────────────
}
