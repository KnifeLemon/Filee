// OFD pages at their fixed positions (#2176): small packages written by the test, drawn by Filee and, as PDF, by PDFium;
// both pictures are checked for the colours the file puts at a place (in millimetres), and the PDF's text for its
// position. Contents are made up.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Djvu;
using Filee.Engines.Fonts;
using Filee.Engines.Ofd;
using Filee.Engines.Rendering;
using Filee.Engines.Xps;
using ImageMagick;
using PDFtoImage;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;

#pragma warning disable CA1416

namespace Filee.Engines.Tests;

public class OfdPagesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Ns = "xmlns:ofd=\"http://www.ofdspec.org/2016\"";

    /// <summary>Pixels per millimetre of the pictures compared.</summary>
    private const int Scale = 5;

    /// <summary>An OFD in the making: page contents, templates, resources and further parts.</summary>
    private sealed class Package
    {
        public List<string> Pages { get; } = [];
        public string PageArea { get; init; } = "<ofd:PhysicalBox>0 0 100 80</ofd:PhysicalBox>";
        public string Common { get; init; } = "";
        public string Document { get; init; } = "";
        public string Body { get; init; } = "";
        public string Resources { get; init; } = "";
        public Dictionary<string, byte[]> Parts { get; } = [];

        public byte[] Bytes()
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Text(string name, string content) => Add(name, Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + content));
                void Add(string name, byte[] bytes)
                {
                    using var entry = zip.CreateEntry(name).Open();
                    entry.Write(bytes);
                }
                Text("OFD.xml", $"<ofd:OFD {Ns} Version=\"1.1\"><ofd:DocBody><ofd:DocInfo><ofd:Title>Ticket</ofd:Title></ofd:DocInfo><ofd:DocRoot>Doc_0/Document.xml</ofd:DocRoot>{Body}</ofd:DocBody></ofd:OFD>");
                var pages = string.Concat(Pages.Select((_, i) => $"<ofd:Page ID=\"{i + 1}\" BaseLoc=\"Pages/Page_{i}/Content.xml\"/>"));
                Text("Doc_0/Document.xml", $"<ofd:Document {Ns}><ofd:CommonData><ofd:PageArea>{PageArea}</ofd:PageArea><ofd:PublicRes>PublicRes.xml</ofd:PublicRes>{Common}</ofd:CommonData><ofd:Pages>{pages}</ofd:Pages>{Document}</ofd:Document>");
                Text("Doc_0/PublicRes.xml", $"<ofd:Res {Ns} BaseLoc=\"Res\">{Resources}</ofd:Res>");
                for (var i = 0; i < Pages.Count; i++)
                    Text($"Doc_0/Pages/Page_{i}/Content.xml", Pages[i].StartsWith("<ofd:Page ", StringComparison.Ordinal) ? Pages[i] : Page(Pages[i]));
                foreach (var (name, bytes) in Parts)
                    Add(name, bytes);
            }
            return stream.ToArray();
        }

        public string Save(string folder)
        {
            var path = Path.Combine(folder, "pages.ofd");
            File.WriteAllBytes(path, Bytes());
            return path;
        }
    }

    private static string Page(string objects, string before = "") =>
        $"<ofd:Page {Ns}>{before}<ofd:Content><ofd:Layer ID=\"1\">{objects}</ofd:Layer></ofd:Content></ofd:Page>";

    private static byte[] Xml(string content) => Encoding.UTF8.GetBytes(content);

    private static string N(double value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A filled rectangle without a line.</summary>
    private static string Box(double x, double y, double w, double h, string color, string attributes = "", string inside = "") =>
        $"<ofd:PathObject ID=\"9\" Boundary=\"{N(x)} {N(y)} {N(w)} {N(h)}\" Stroke=\"false\" Fill=\"true\" {attributes}>{inside}<ofd:FillColor {color}/>"
        + $"<ofd:AbbreviatedData>M 0 0 L {N(w)} 0 L {N(w)} {N(h)} L 0 {N(h)} C</ofd:AbbreviatedData></ofd:PathObject>";

    private static string Rgb(int r, int g, int b) => $"Value=\"{r} {g} {b}\"";

    private static string Text(string text, double x, double y, double size = 5, string attributes = "Font=\"3\"", string code = "", string inside = "") =>
        $"<ofd:TextObject ID=\"8\" Boundary=\"{N(x)} {N(y)} 60 {N(size + 1)}\" Size=\"{N(size)}\" {attributes}>{inside}<ofd:TextCode X=\"0\" Y=\"{N(size)}\" {code}>{text}</ofd:TextCode></ofd:TextObject>";

    private static byte[] TestFont(string name = "FileeTest-TrueType.ttf") => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", name));

    private const string EmbeddedFont = "<ofd:Fonts><ofd:Font ID=\"3\" FontName=\"Test\"><ofd:FontFile>font.ttf</ofd:FontFile></ofd:Font></ofd:Fonts>";

    /// <summary>A page drawn by Filee and, from its PDF, by PDFium, at <see cref="Scale"/> pixels per millimetre.</summary>
    private sealed class Drawn(SKBitmap own, SKBitmap pdf, byte[] pdfBytes, IReadOnlyList<LeftOutPart> leftOut) : IDisposable
    {
        public byte[] Pdf => pdfBytes;
        public IReadOnlyList<LeftOutPart> LeftOut => leftOut;
        public SKBitmap Own => own;
        public SKBitmap FromPdf => pdf;

        /// <summary>Both pictures have this colour at (x, y) millimetres.</summary>
        public void Has(double x, double y, SKColor expected, int tolerance = 12)
        {
            Near(own, "Filee", x, y, expected, tolerance);
            Near(pdf, "PDFium", x, y, expected, tolerance);
        }

        private static void Near(SKBitmap picture, string by, double x, double y, SKColor expected, int tolerance)
        {
            var actual = picture.GetPixel((int)(x * Scale), (int)(y * Scale));
            Assert.True(Math.Abs(actual.Red - expected.Red) <= tolerance && Math.Abs(actual.Green - expected.Green) <= tolerance && Math.Abs(actual.Blue - expected.Blue) <= tolerance,
                $"{by} drew {actual} at {x}, {y} mm, not {expected}");
        }

        /// <summary>The box (mm) of the pixels darker than mid-grey inside an area, in both pictures.</summary>
        public SKRect Ink(double left, double top, double right, double bottom)
        {
            var (a, b) = (InkOf(own, left, top, right, bottom), InkOf(pdf, left, top, right, bottom));
            Assert.True(Math.Abs(a.Left - b.Left) < 0.5 && Math.Abs(a.Top - b.Top) < 0.5 && Math.Abs(a.Right - b.Right) < 0.5 && Math.Abs(a.Bottom - b.Bottom) < 0.5,
                $"Filee's ink {a}, PDFium's {b}");
            return a;
        }

        private static SKRect InkOf(SKBitmap picture, double left, double top, double right, double bottom)
        {
            var box = SKRect.Empty;
            for (var y = (int)(top * Scale); y < Math.Min(picture.Height, bottom * Scale); y++)
            {
                for (var x = (int)(left * Scale); x < Math.Min(picture.Width, right * Scale); x++)
                {
                    var pixel = picture.GetPixel(x, y);
                    if (pixel.Red + pixel.Green + pixel.Blue >= 384)
                        continue;
                    var one = SKRect.Create((float)x / Scale, (float)y / Scale, 1f / Scale, 1f / Scale);
                    box = box.IsEmpty ? one : SKRect.Union(box, one);
                }
            }
            return box;
        }

        public void Dispose()
        {
            own.Dispose();
            pdf.Dispose();
        }
    }

    private Drawn Draw(Package package, int page = 0) => Draw(package.Save(fx.NewFolder()), page);

    private static Drawn Draw(string path, int page = 0)
    {
        const float dpi = Scale * 25.4f;
        using var document = OfdDocument.Open(path, TestContext.Current.CancellationToken);
        var pages = Enumerable.Range(0, document.Count).Select(i => document.Page(i, TestContext.Current.CancellationToken)).ToList();
        using var output = new MemoryStream();
        PdfPageWriter.Write(output, pages);
        var pdf = output.ToArray();
        return new Drawn(pages[page].Render(dpi), Conversion.ToImage(pdf, page, null, new RenderOptions(Dpi: (int)dpi, BackgroundColor: SKColors.White)), pdf, document.LeftOut);
    }

    private static List<UglyToad.PdfPig.Content.Letter> Letters(byte[] pdf)
    {
        using var document = PigDocument.Open(pdf);
        return [.. document.GetPage(1).Letters];
    }

    // ───────────────────────── The page as a whole ─────────────────────────

    /// <summary>A made-up ticket: a blue background, a frame and labels in the template, values on the page, a seal.</summary>
    [Fact]
    public async Task A_ticket_keeps_its_page_background_positions_and_seal()
    {
        var folder = fx.NewFolder();
        var path = Ticket().Save(folder);
        Assert.Equal(["drawing"], fx.Catalog.CreatePlanner().Plan("ofd", "pdf")!.Steps.Select(s => s.Converter.Id));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Null(job.Files.Single().LeftOut);
        using var pdf = PigDocument.Open(job.Outputs.Single());
        Assert.Equal(1, pdf.NumberOfPages);
        Assert.Equal(100 * 72 / 25.4, pdf.GetPage(1).Width, 0.05);
        Assert.Equal(80 * 72 / 25.4, pdf.GetPage(1).Height, 0.05);
        Assert.Equal("Ticket", pdf.Information.Title);
        var letters = pdf.GetPage(1).Letters;
        Assert.Contains("HAMBURG", string.Concat(letters.Select(l => l.Value)));
        var first = letters.First(l => l.Value == "H");
        Assert.Equal(20 * 72 / 25.4, first.StartBaseLine.X, 0.1);
        Assert.Equal((80 - 35) * 72 / 25.4, first.StartBaseLine.Y, 0.1);

        using var drawn = Draw(path);
        drawn.Has(3, 3, new SKColor(200, 225, 250)); // the background reaches the page's corner
        drawn.Has(97, 77, new SKColor(200, 225, 250));
        drawn.Has(10, 40, new SKColor(0, 0, 128)); // the frame's left line
        drawn.Has(75, 52.4, new SKColor(255, 0, 0)); // the seal's oval
        drawn.Has(75, 60, new SKColor(200, 225, 250)); // and the background through it
    }

    internal static byte[] TicketBytes() => Ticket().Bytes();

    private static Package Ticket()
    {
        var package = new Package
        {
            Resources = EmbeddedFont,
            Common = "<ofd:TemplatePage ID=\"2\" ZOrder=\"Background\" BaseLoc=\"Tpls/Tpl_0/Content.xml\"/>",
            Body = "<ofd:Signatures>/Doc_0/Signs/Signatures.xml</ofd:Signatures>",
        };
        package.Pages.Add(Page(Text("HAMBURG", 20, 30), "<ofd:Template TemplateID=\"2\"/>"));
        package.Parts["Doc_0/Res/font.ttf"] = TestFont();
        package.Parts["Doc_0/Tpls/Tpl_0/Content.xml"] = Xml(Page(Box(0, 0, 100, 80, Rgb(200, 225, 250))
            + "<ofd:PathObject ID=\"5\" Boundary=\"10 10 80 60\" LineWidth=\"0.6\"><ofd:StrokeColor Value=\"0 0 128\"/><ofd:AbbreviatedData>M 0 0 L 80 0 L 80 60 L 0 60 C</ofd:AbbreviatedData></ofd:PathObject>"));
        Sign(package, 0, "ofd", Seal(), "PageRef=\"1\" Boundary=\"60 52 30 16\"");
        return package;
    }

    /// <summary>A red oval, 30 × 16 mm.</summary>
    private static byte[] Seal()
    {
        var seal = new Package { PageArea = "<ofd:PhysicalBox>0 0 30 16</ofd:PhysicalBox>" };
        seal.Pages.Add("<ofd:PathObject ID=\"4\" Boundary=\"0 0 30 16\" LineWidth=\"1\"><ofd:StrokeColor Value=\"255 0 0\"/><ofd:AbbreviatedData>M 0.5 8 A 14.5 7.5 0 1 1 29.5 8 A 14.5 7.5 0 1 1 0.5 8 C</ofd:AbbreviatedData></ofd:PathObject>");
        return seal.Bytes();
    }

    private static byte[] Der(byte tag, params byte[][] children)
    {
        var body = children.SelectMany(c => c).ToArray();
        byte[] length = body.Length < 0x80 ? [(byte)body.Length] : [0x83, (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length];
        return [tag, .. length, .. body];
    }

    /// <summary>A signature whose seal is <paramref name="picture"/>, with its stamps.</summary>
    private static void Sign(Package package, int number, string type, byte[] picture, params string[] stamps)
    {
        var signed = Der(0x30, Der(0x30, Der(0x02, [4]), Der(0x30, Der(0x30, Der(0x30, Der(0x16, Encoding.ASCII.GetBytes(type)), Der(0x04, picture), Der(0x02, [30]), Der(0x02, [16]))))));
        package.Parts[$"Doc_0/Signs/Sign_{number}/SignedValue.dat"] = signed;
        package.Parts[$"Doc_0/Signs/Sign_{number}/Signature.xml"] = Xml($"<ofd:Signature {Ns}><ofd:SignedInfo>{string.Concat(stamps.Select(s => $"<ofd:StampAnnot ID=\"1\" {s}/>"))}</ofd:SignedInfo><ofd:SignedValue>SignedValue.dat</ofd:SignedValue></ofd:Signature>");
        package.Parts["Doc_0/Signs/Signatures.xml"] = Xml($"<ofd:Signatures {Ns}>{string.Concat(Enumerable.Range(0, number + 1).Select(i => $"<ofd:Signature ID=\"{i}\" BaseLoc=\"Sign_{i}/Signature.xml\"/>"))}</ofd:Signatures>");
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("svg")]
    public async Task Pictures_have_the_page_as_it_is(string target)
    {
        var path = Ticket().Save(fx.NewFolder());
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        if (target == "svg")
        {
            var svg = File.ReadAllText(output);
            Assert.Matches("width=\"[0-9.]+(pt)?\" height=", svg);
            Assert.Contains("#C8E1FA", svg, StringComparison.OrdinalIgnoreCase);
            return;
        }
        using var image = new MagickImage(output);
        Assert.Equal(100 / 80.0, image.Width / (double)image.Height, 0.01);
        using var pixels = image.GetPixels();
        var corner = pixels.GetPixel((int)(image.Width * 0.03), (int)(image.Height * 0.04)).ToColor()!.ToByteArray();
        Assert.Equal(200, corner[0], 4.0);
        Assert.Equal(250, corner[2], 4.0);
    }

    /// <summary>What is edited afterwards still comes from the reader that rebuilds paragraphs, not from a PDF.</summary>
    [Fact]
    public void Editable_targets_keep_the_reader_that_rebuilds_the_text()
    {
        var planner = fx.Catalog.CreatePlanner();
        Assert.Equal(["docx-writer"], planner.Plan("ofd", "docx")!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["hwpx-writer"], planner.Plan("ofd", "hwpx")!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["hwp-text"], planner.Plan("ofd", "txt")!.Steps.Select(s => s.Converter.Id));
        Assert.DoesNotContain(planner.Plan("ofd", "html")!.Steps, s => s.Converter.Id == "drawing");
    }

    [Fact]
    public void The_page_area_wins_over_the_document_and_pages_may_differ()
    {
        var package = new Package();
        package.Pages.Add(Box(10, 10, 20, 20, Rgb(255, 0, 0)));
        package.Pages.Add(Page(Box(10, 10, 20, 20, Rgb(0, 128, 0)), "<ofd:Area><ofd:PhysicalBox>0 0 60 120</ofd:PhysicalBox></ofd:Area>"));
        using var second = Draw(package, 1);
        Assert.Equal((60 * Scale, 120 * Scale), (second.Own.Width, second.Own.Height));
        second.Has(20, 20, new SKColor(0, 128, 0));
        using var first = Draw(package);
        Assert.Equal((100 * Scale, 80 * Scale), (first.Own.Width, first.Own.Height));
    }

    /// <summary>Templates and layers by their Z order, whatever order the page names them in.</summary>
    [Fact]
    public void Templates_and_layers_lie_in_their_z_order()
    {
        var package = new Package
        {
            Common = "<ofd:TemplatePage ID=\"2\" BaseLoc=\"Tpls/0.xml\"/><ofd:TemplatePage ID=\"3\" ZOrder=\"Foreground\" BaseLoc=\"Tpls/1.xml\"/>",
        };
        package.Parts["Doc_0/Tpls/0.xml"] = Xml(Page(Box(0, 0, 60, 60, Rgb(255, 0, 0))));
        package.Parts["Doc_0/Tpls/1.xml"] = Xml(Page(Box(40, 40, 20, 20, Rgb(0, 0, 255))));
        package.Pages.Add($"<ofd:Page {Ns}><ofd:Template TemplateID=\"3\"/><ofd:Template TemplateID=\"2\"/><ofd:Content>"
            + $"<ofd:Layer ID=\"1\" Type=\"Foreground\">{Box(20, 20, 10, 10, Rgb(255, 255, 0))}</ofd:Layer>"
            + $"<ofd:Layer ID=\"2\">{Box(10, 10, 45, 45, Rgb(0, 128, 0))}</ofd:Layer>"
            + $"<ofd:Layer ID=\"3\" Type=\"Background\">{Box(5, 5, 45, 45, Rgb(128, 128, 128))}</ofd:Layer></ofd:Content></ofd:Page>");
        using var drawn = Draw(package);
        drawn.Has(2, 2, SKColors.Red);
        drawn.Has(7, 7, new SKColor(128, 128, 128));
        drawn.Has(12, 12, new SKColor(0, 128, 0));
        drawn.Has(25, 25, SKColors.Yellow);
        drawn.Has(45, 45, SKColors.Blue);
    }

    [Fact]
    public void Invisible_objects_and_annotations_are_left_off()
    {
        var package = new Package { Document = "<ofd:Annotations>Annots/Annotations.xml</ofd:Annotations>" };
        package.Pages.Add(Box(10, 10, 20, 20, Rgb(255, 0, 0), "Visible=\"false\"") + $"<ofd:PageBlock ID=\"7\" Visible=\"false\">{Box(40, 10, 20, 20, Rgb(255, 0, 0))}</ofd:PageBlock>");
        package.Parts["Doc_0/Annots/Annotations.xml"] = Xml($"<ofd:Annotations {Ns}><ofd:Page PageID=\"1\"><ofd:FileLoc>Page_0/Annotation.xml</ofd:FileLoc></ofd:Page></ofd:Annotations>");
        package.Parts["Doc_0/Annots/Page_0/Annotation.xml"] = Xml($"<ofd:PageAnnot {Ns}>"
            + $"<ofd:Annot ID=\"1\" Type=\"Stamp\"><ofd:Appearance Boundary=\"50 40 30 30\">{Box(5, 5, 10, 10, Rgb(0, 0, 255), "Alpha=\"128\"")}</ofd:Appearance></ofd:Annot>"
            + $"<ofd:Annot ID=\"2\" Type=\"Stamp\" Visible=\"false\"><ofd:Appearance Boundary=\"10 40 30 30\">{Box(5, 5, 10, 10, Rgb(0, 0, 255))}</ofd:Appearance></ofd:Annot></ofd:PageAnnot>");
        using var drawn = Draw(package);
        drawn.Has(20, 20, SKColors.White);
        drawn.Has(50, 20, SKColors.White);
        drawn.Has(60, 50, new SKColor(127, 127, 255));
        drawn.Has(20, 50, SKColors.White);
    }

    [Fact]
    public async Task Bookmarks_and_web_links_are_kept()
    {
        var package = new Package
        {
            Document = "<ofd:Outlines><ofd:OutlineElem Title=\"Second page\"><ofd:Actions><ofd:Action Event=\"CLICK\"><ofd:Goto><ofd:Dest Type=\"XYZ\" PageID=\"2\" Top=\"10\"/></ofd:Goto></ofd:Action></ofd:Actions></ofd:OutlineElem></ofd:Outlines>",
        };
        package.Pages.Add(Box(10, 10, 20, 20, Rgb(255, 0, 0), inside: "<ofd:Actions><ofd:Action Event=\"CLICK\"><ofd:URI URI=\"https://example.com/ticket\"/></ofd:Action></ofd:Actions>"));
        package.Pages.Add(Box(10, 10, 20, 20, Rgb(0, 255, 0)));
        var job = await fx.ConvertAsync([package.Save(fx.NewFolder())], new Preset { TargetFormat = "pdf" });
        Assert.Equal(JobState.Completed, job.State);
        using var pdf = PigDocument.Open(job.Outputs.Single());
        Assert.True(pdf.TryGetBookmarks(out var bookmarks));
        var entry = Assert.IsType<UglyToad.PdfPig.Outline.DocumentBookmarkNode>(Assert.Single(bookmarks.GetNodes()));
        Assert.Equal(("Second page", 2), (entry.Title, entry.PageNumber));
        var link = Assert.Single(pdf.GetPage(1).GetHyperlinks());
        Assert.Equal("https://example.com/ticket", link.Uri);
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>Every letter where DeltaX ("g" steps included), DeltaY and the CTM put it, readable in the PDF.</summary>
    [Fact]
    public void Letters_stand_where_the_steps_put_them()
    {
        var package = new Package { Resources = EmbeddedFont };
        package.Parts["Doc_0/Res/font.ttf"] = TestFont();
        package.Pages.Add(Text("Hambu", 10, 10, code: "DeltaX=\"4 g 3 6\"")
            + Text("Ham", 80, 10, code: "DeltaY=\"g 2 8\"")
            + "<ofd:TextObject ID=\"8\" Boundary=\"10 40 60 20\" Font=\"3\" Size=\"10\" CTM=\"0.5 0 0 0.5 3 0\"><ofd:TextCode X=\"4\" Y=\"10\">H</ofd:TextCode></ofd:TextObject>");
        using var drawn = Draw(package);
        var letters = Letters(drawn.Pdf);
        Assert.Equal("HambuHamH", string.Concat(letters.Select(l => l.Value)));
        double[] xs = [10, 14, 20, 26, 32, 80, 80, 80, 15];
        double[] ys = [15, 15, 15, 15, 15, 15, 23, 31, 45];
        for (var i = 0; i < letters.Count; i++)
        {
            Assert.Equal(xs[i], letters[i].StartBaseLine.X * 25.4 / 72, 0.05);
            Assert.Equal(ys[i], 80 - letters[i].StartBaseLine.Y * 25.4 / 72, 0.05);
        }
        // The last H is 10 mm type at half its size.
        var ink = drawn.Ink(10, 38, 30, 50);
        Assert.InRange(ink.Height, 3, 4.2);
        Assert.Equal(45, ink.Bottom, 0.4);
    }

    /// <summary>CharDirection turns each character about its origin, HScale makes it narrower without moving it.</summary>
    [Fact]
    public void Turned_and_narrowed_characters()
    {
        var package = new Package { Resources = EmbeddedFont };
        package.Parts["Doc_0/Res/font.ttf"] = TestFont();
        package.Pages.Add(Text("H", 10, 10, 10) + Text("H", 40, 10, 10, "Font=\"3\" HScale=\"0.5\"") + Text("H", 60, 10, 10, "Font=\"3\" CharDirection=\"90\""));
        using var drawn = Draw(package);
        var upright = drawn.Ink(5, 5, 35, 35);
        var narrow = drawn.Ink(38, 5, 55, 35);
        var turned = drawn.Ink(56, 5, 90, 40);
        Assert.Equal(upright.Width / 2, narrow.Width, 0.5);
        Assert.Equal(upright.Height, narrow.Height, 0.3);
        // A quarter turn clockwise: the letter's height goes to the right of the origin, its width down.
        Assert.Equal(upright.Height, turned.Width, 0.4);
        Assert.Equal(upright.Width, turned.Height, 0.4);
        Assert.Equal(60, turned.Left, 0.4);
        Assert.True(turned.Top >= 20 - 0.3, $"{turned}");
    }

    /// <summary>Glyph numbers of the embedded font win over its cmap; the PDF still says what the characters are.</summary>
    [Fact]
    public void Glyph_maps_pick_the_embedded_fonts_glyphs()
    {
        var font = SfntFont.Read(TestFont());
        var cmap = CmapTable.Read(font.Require("cmap"), out _);
        var package = new Package { Resources = EmbeddedFont };
        package.Parts["Doc_0/Res/font.ttf"] = TestFont();
        // Two private characters drawn as "H" and "a"; then three characters whose middle pair is one glyph.
        var map = $"<ofd:CGTransform CodePosition=\"0\" CodeCount=\"2\" GlyphCount=\"2\"><ofd:Glyphs>{cmap['H']} {cmap['a']}</ofd:Glyphs></ofd:CGTransform>";
        var ligature = $"<ofd:CGTransform CodePosition=\"1\" CodeCount=\"2\" GlyphCount=\"1\"><ofd:Glyphs>{cmap['m']}</ofd:Glyphs></ofd:CGTransform>";
        package.Pages.Add(Text("总额", 10, 10, 10, code: "DeltaX=\"10\"", inside: map)
            + Text("bmub", 50, 10, 6, code: "DeltaX=\"5 5 5\"", inside: ligature));
        var characters = new Package { Resources = EmbeddedFont };
        characters.Parts["Doc_0/Res/font.ttf"] = TestFont();
        characters.Pages.Add(Text("Ha", 10, 10, 10, code: "DeltaX=\"10\""));
        using var drawn = Draw(package);
        using var expected = Draw(characters);
        Assert.Empty(drawn.LeftOut);
        var mapped = drawn.Ink(5, 5, 45, 30);
        var plain = expected.Ink(5, 5, 45, 30);
        Assert.Equal(plain.Left, mapped.Left, 0.01);
        Assert.Equal(plain.Size.Width, mapped.Size.Width, 0.01);
        Assert.Equal(plain.Size.Height, mapped.Size.Height, 0.01);
        using var pdf = PigDocument.Open(drawn.Pdf);
        Assert.Contains("总额", pdf.GetPage(1).Text);
        // The b after the pair stands three steps from the first.
        var letters = pdf.GetPage(1).Letters;
        Assert.Equal(65, letters[^1].StartBaseLine.X * 25.4 / 72, 0.05);
    }

    /// <summary>Fonts as PDF tools leave them in an OFD: without cmap, name, OS/2 and post tables, or a bare CFF program.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partial_embedded_fonts_are_completed(bool cff)
    {
        var whole = SfntFont.Read(TestFont(cff ? "FileeTest-NameKeyed.otf" : "FileeTest-TrueType.ttf"));
        var glyph = CmapTable.Read(whole.Require("cmap"), out _)['a'];
        byte[] program;
        if (cff)
        {
            program = whole.Require("CFF ");
        }
        else
        {
            foreach (var table in new[] { "cmap", "name", "OS/2", "post" })
                whole.Tables.Remove(table);
            program = whole.Write();
        }
        var package = new Package { Resources = EmbeddedFont };
        package.Parts["Doc_0/Res/font.ttf"] = program;
        package.Pages.Add(Text("a", 10, 10, 10, inside: $"<ofd:CGTransform CodePosition=\"0\" CodeCount=\"1\" GlyphCount=\"1\"><ofd:Glyphs>{glyph}</ofd:Glyphs></ofd:CGTransform>"));
        var complete = new Package { Resources = EmbeddedFont };
        complete.Parts["Doc_0/Res/font.ttf"] = TestFont(cff ? "FileeTest-NameKeyed.otf" : "FileeTest-TrueType.ttf");
        complete.Pages.Add(Text("a", 10, 10, 10));
        using var drawn = Draw(package);
        using var expected = Draw(complete);
        Assert.Empty(drawn.LeftOut);
        Assert.Equal(expected.Ink(5, 5, 40, 40), drawn.Ink(5, 5, 40, 40));
        Assert.Equal("a", Letters(drawn.Pdf).Single().Value);
    }

    /// <summary>A damaged font is replaced, named once, and its glyph numbers aren't used with the other font.</summary>
    [Fact]
    public async Task A_damaged_font_is_replaced_and_named()
    {
        var package = new Package { Resources = EmbeddedFont };
        package.Parts["Doc_0/Res/font.ttf"] = [.. TestFont().Take(400)];
        package.Pages.Add(Text("Hotel", 10, 10, inside: "<ofd:CGTransform CodePosition=\"0\" CodeCount=\"5\" GlyphCount=\"5\"><ofd:Glyphs>1 2 3 4 5</ofd:Glyphs></ofd:CGTransform>"));
        var job = await fx.ConvertAsync([package.Save(fx.NewFolder())], new Preset { TargetFormat = "pdf" });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(new LeftOutPart("notice.renderer_left_out.fonts", 1), Assert.Single(job.Files.Single().LeftOut!.Parts));
        using var pdf = PigDocument.Open(job.Outputs.Single());
        Assert.Contains("Hotel", pdf.GetPage(1).Text);
    }

    /// <summary>The text layer of a scan: not to be seen, but found by a search.</summary>
    [Theory]
    [InlineData("Alpha=\"0\"", "")]
    [InlineData("Fill=\"false\"", "")]
    [InlineData("", "<ofd:FillColor Value=\"0 0 0\" Alpha=\"0\"/>")]
    public void Invisible_text_is_searchable(string attributes, string inside)
    {
        var package = new Package { Resources = EmbeddedFont };
        package.Parts["Doc_0/Res/font.ttf"] = TestFont();
        package.Pages.Add(Box(0, 0, 100, 40, Rgb(250, 240, 200)) + Text("Hamburg", 10, 10, 10, "Font=\"3\" " + attributes, inside: inside) + Text("Hamburg", 10, 50, 10, "Font=\"3\" " + attributes, inside: inside));
        using var drawn = Draw(package);
        Assert.All(drawn.Own.Pixels, p => Assert.True(p.Red > 240));
        Assert.All(drawn.FromPdf.Pixels, p => Assert.True(p.Red > 240));
        using var pdf = PigDocument.Open(drawn.Pdf);
        Assert.Contains("Hamburg", pdf.GetPage(1).Text);
    }

    [Fact]
    public void Outlined_and_heavier_text()
    {
        var package = new Package { Resources = EmbeddedFont };
        package.Parts["Doc_0/Res/font.ttf"] = TestFont();
        package.Pages.Add(Text("HH", 10, 10, 10) + Text("HH", 10, 30, 10, "Font=\"3\" Weight=\"700\"")
            + Text("H", 50, 10, 20, "Font=\"3\" Stroke=\"true\" LineWidth=\"1\"", inside: "<ofd:FillColor Value=\"255 255 0\"/><ofd:StrokeColor Value=\"0 0 255\"/>"));
        using var drawn = Draw(package);
        int Dark(double top) => Enumerable.Range((int)(top * Scale), 12 * Scale).Sum(y => Enumerable.Range(5 * Scale, 35 * Scale).Count(x => drawn.Own.GetPixel(x, y).Red < 128));
        Assert.True(Dark(29) > Dark(9) * 1.1, $"{Dark(9)} dark pixels, {Dark(29)} in bold");
        Assert.Contains(drawn.FromPdf.Pixels, p => p is { Blue: > 200, Red: < 50 });
        Assert.Contains(drawn.FromPdf.Pixels, p => p is { Blue: < 50, Red: > 200, Green: > 200 });
    }

    // ───────────────────────── Paths, clips and brushes ─────────────────────────

    [Fact]
    public void Paths_have_their_curves_rules_lines_and_dashes()
    {
        var package = new Package();
        string Path(string box, string attributes, string data, string inside = "") =>
            $"<ofd:PathObject ID=\"4\" Boundary=\"{box}\" {attributes}>{inside}<ofd:AbbreviatedData>{data}</ofd:AbbreviatedData></ofd:PathObject>";
        const string twoSquares = "M 0 0 L 20 0 L 20 20 L 0 20 C M 5 5 L 15 5 L 15 15 L 5 15 C";
        const string black = "<ofd:FillColor Value=\"0 0 0\"/>";
        package.Pages.Add(
            Path("5 5 20 20", "Fill=\"true\" Stroke=\"false\"", twoSquares, black)
            + Path("30 5 20 20", "Fill=\"true\" Stroke=\"false\" Rule=\"Even-Odd\"", twoSquares, black)
            + Path("55 5 20 20", "Fill=\"true\" Stroke=\"false\"", "S 0 10 A 10 10 0 1 1 20 10 A 10 10 0 1 1 0 10 C", black)
            // 2 mm dashes with 3 mm between them, 2 mm wide.
            + Path("5 40 60 0", "LineWidth=\"2\" DashPattern=\"2 3\"", "M 0 0 L 60 0")
            // A quarter of the box: the rest of the path reaches out of its Boundary.
            + Path("5 50 10 10", "Fill=\"true\" Stroke=\"false\"", "M 0 0 L 40 0 L 40 25 L 0 25 C", black)
            + Path("60 50 30 20", "LineWidth=\"1\"", "M 0 20 B 0 0 30 0 30 20"));
        using var drawn = Draw(package);
        drawn.Has(15, 15, SKColors.Black);
        drawn.Has(40, 15, SKColors.White);
        drawn.Has(32, 7, SKColors.Black);
        drawn.Has(65, 15, SKColors.Black);
        drawn.Has(56, 6, SKColors.White); // outside the circle
        drawn.Has(6, 40, SKColors.Black);
        drawn.Has(8.5, 40, SKColors.White);
        drawn.Has(11, 40, SKColors.Black);
        drawn.Has(11, 39.3, SKColors.Black); // the line's width shows although the Boundary has no height
        drawn.Has(10, 55, SKColors.Black);
        drawn.Has(20, 55, SKColors.White);
        drawn.Has(75, 55, SKColors.Black); // the top of the curve: 3/4 of the way up its control points
    }

    [Fact]
    public void Clips_share_what_is_drawn()
    {
        static string Area(string data, string box = "0 0 100 80") => $"<ofd:Area><ofd:Path Boundary=\"{box}\"><ofd:AbbreviatedData>{data}</ofd:AbbreviatedData></ofd:Path></ofd:Area>";
        // Two areas together in one clip; a second clip takes away their lower half.
        var clips = "<ofd:Clips><ofd:Clip>" + Area("M 0 0 L 10 0 L 10 20 L 0 20 C") + Area("M 0 0 L 10 0 L 10 20 L 0 20 C", "20 0 10 20") + "</ofd:Clip>"
            + "<ofd:Clip>" + Area("M 0 0 L 40 0 L 40 10 L 0 10 C") + "</ofd:Clip></ofd:Clips>";
        var package = new Package();
        package.Pages.Add(Box(10, 10, 40, 20, Rgb(255, 0, 0), inside: clips));
        using var drawn = Draw(package);
        drawn.Has(15, 15, SKColors.Red);
        drawn.Has(25, 15, SKColors.White);
        drawn.Has(35, 15, SKColors.Red);
        drawn.Has(15, 25, SKColors.White);
        drawn.Has(45, 15, SKColors.White);
    }

    /// <summary>What an object leaves out comes from its drawing parameter, the one that is relative to, and the layer's.</summary>
    [Fact]
    public void Drawing_parameters_are_inherited()
    {
        var package = new Package
        {
            Resources = "<ofd:DrawParams><ofd:DrawParam ID=\"10\" LineWidth=\"4\"><ofd:StrokeColor Value=\"255 0 0\"/><ofd:FillColor Value=\"0 255 0\"/></ofd:DrawParam>"
                        + "<ofd:DrawParam ID=\"11\" Relative=\"10\"><ofd:FillColor Value=\"0 0 255\"/></ofd:DrawParam><ofd:DrawParam ID=\"12\" Relative=\"12\" LineWidth=\"4\"/></ofd:DrawParams>",
        };
        string Path(double y, string attributes) => $"<ofd:PathObject ID=\"4\" Boundary=\"10 {N(y)} 30 10\" Fill=\"true\" {attributes}><ofd:AbbreviatedData>M 0 0 L 30 0 L 30 10 L 0 10 C</ofd:AbbreviatedData></ofd:PathObject>";
        package.Pages.Add($"<ofd:Page {Ns}><ofd:Content><ofd:Layer ID=\"1\" DrawParam=\"10\">{Path(10, "")}{Path(30, "DrawParam=\"11\"")}{Path(50, "DrawParam=\"12\"")}</ofd:Layer></ofd:Content></ofd:Page>");
        using var drawn = Draw(package);
        drawn.Has(25, 15, new SKColor(0, 255, 0));
        drawn.Has(9, 15, SKColors.Red);
        drawn.Has(25, 35, SKColors.Blue);
        drawn.Has(9, 35, SKColors.Red);
        drawn.Has(25, 55, new SKColor(0, 255, 0));
    }

    [Fact]
    public void Colours_in_grey_cmyk_and_palettes()
    {
        var package = new Package
        {
            Common = "<ofd:DefaultCS>20</ofd:DefaultCS>",
            Resources = "<ofd:ColorSpaces><ofd:ColorSpace ID=\"20\" Type=\"GRAY\" BitsPerComponent=\"4\"/><ofd:ColorSpace ID=\"21\" Type=\"CMYK\"/>"
                        + "<ofd:ColorSpace ID=\"22\" Type=\"RGB\"><ofd:Palette><ofd:CV>10 20 30</ofd:CV><ofd:CV>#FF #80 #00</ofd:CV></ofd:Palette></ofd:ColorSpace></ofd:ColorSpaces>",
        };
        package.Pages.Add(Box(0, 0, 20, 20, "Value=\"15\"") + Box(20, 0, 20, 20, "Value=\"8\"") + Box(40, 0, 20, 20, "ColorSpace=\"21\" Value=\"0 255 255 0\"")
            + Box(60, 0, 20, 20, "ColorSpace=\"22\" Index=\"1\"") + Box(0, 30, 20, 20, "ColorSpace=\"22\" Value=\"0 0 255\" Alpha=\"51\""));
        using var drawn = Draw(package);
        drawn.Has(10, 10, SKColors.White);
        drawn.Has(30, 10, new SKColor(136, 136, 136));
        drawn.Has(50, 10, SKColors.Red);
        drawn.Has(70, 10, new SKColor(255, 128, 0));
        drawn.Has(10, 40, new SKColor(204, 204, 255));
    }

    private static string Shaded(double x, double y, double w, double h, string shading) => Box(x, y, w, h, "").Replace("<ofd:FillColor />", $"<ofd:FillColor>{shading}</ofd:FillColor>", StringComparison.Ordinal);

    private static string Segments(params string[] colors) => string.Concat(colors.Select(c => $"<ofd:Segment><ofd:Color Value=\"{c}\"/></ofd:Segment>"));

    [Fact]
    public void Axial_and_radial_shadings()
    {
        var package = new Package();
        package.Pages.Add(
            Shaded(0, 0, 50, 10, $"<ofd:AxialShd StartPoint=\"10 0\" EndPoint=\"40 0\">{Segments("255 0 0", "0 0 255")}</ofd:AxialShd>")
            + Shaded(0, 12, 50, 10, $"<ofd:AxialShd StartPoint=\"10 0\" EndPoint=\"40 0\" Extend=\"2\">{Segments("255 0 0", "0 0 255")}</ofd:AxialShd>")
            + Shaded(0, 24, 50, 10, $"<ofd:AxialShd StartPoint=\"0 0\" EndPoint=\"40 0\" MapType=\"Reflect\" MapUnit=\"20\">{Segments("255 0 0", "0 0 255")}</ofd:AxialShd>")
            + Shaded(60, 0, 40, 40, $"<ofd:RadialShd StartPoint=\"20 20\" EndPoint=\"20 20\" StartRadius=\"5\" EndRadius=\"15\">{Segments("255 0 0", "0 0 255")}</ofd:RadialShd>")
            + Shaded(60, 40, 40, 40, $"<ofd:RadialShd StartPoint=\"20 20\" EndPoint=\"20 20\" StartRadius=\"0\" EndRadius=\"16\" Eccentricity=\"0.866\">{Segments("0 128 0", "0 128 0")}</ofd:RadialShd>"));
        using var drawn = Draw(package);
        drawn.Has(5, 5, SKColors.White);
        drawn.Has(10.5, 5, SKColors.Red, 25);
        drawn.Has(25, 5, new SKColor(128, 0, 128), 20);
        drawn.Has(45, 5, SKColors.White);
        drawn.Has(5, 17, SKColors.White);
        drawn.Has(45, 17, SKColors.Blue);
        drawn.Has(20, 29, SKColors.Blue, 20);
        drawn.Has(39.5, 29, SKColors.Red, 20);
        drawn.Has(45, 29, SKColors.White);
        drawn.Has(80, 20, SKColors.White); // inside the start circle
        drawn.Has(85.4, 20, SKColors.Red, 30);
        drawn.Has(94.5, 20, SKColors.Blue, 30);
        drawn.Has(97, 20, SKColors.White);
        drawn.Has(94, 60, new SKColor(0, 128, 0)); // an ellipse half as high as wide
        drawn.Has(80, 67, new SKColor(0, 128, 0));
        drawn.Has(80, 70, SKColors.White);
    }

    [Fact]
    public void Patterns_and_gouraud_shadings()
    {
        // A cell of 10 × 10 with a red square on its left half, every second column mirrored.
        var pattern = $"<ofd:Pattern Width=\"10\" Height=\"10\" ReflectMethod=\"Column\"><ofd:CellContent>{Box(0, 0, 5, 10, Rgb(255, 0, 0))}</ofd:CellContent></ofd:Pattern>";
        static string Corner(double x, double y, string color, string edge = "") => $"<ofd:Point X=\"{N(x)}\" Y=\"{N(y)}\" {edge}><ofd:Color Value=\"{color}\"/></ofd:Point>";
        var triangle = $"<ofd:GouraudShd>{Corner(0, 0, "255 0 0")}{Corner(30, 0, "0 255 0")}{Corner(0, 30, "0 0 255")}{Corner(30, 30, "0 0 255", "EdgeFlag=\"1\"")}</ofd:GouraudShd>";
        var lattice = $"<ofd:LaGouraudShd VerticesPerRow=\"2\">{Corner(0, 0, "255 0 0")}{Corner(30, 0, "255 0 0")}{Corner(0, 20, "0 0 255")}{Corner(30, 20, "0 0 255")}<ofd:BackColor Value=\"255 255 0\"/></ofd:LaGouraudShd>";
        var package = new Package();
        package.Pages.Add(Shaded(5, 5, 40, 20, pattern) + Shaded(60, 5, 30, 30, triangle) + Shaded(10, 40, 30, 30, lattice)
            + Shaded(52, 45, 40, 20, pattern.Replace("<ofd:Pattern ", "<ofd:Pattern RelativeTo=\"Page\" ", StringComparison.Ordinal)));
        using var drawn = Draw(package);
        drawn.Has(7, 15, SKColors.Red);
        drawn.Has(12.5, 15, SKColors.White);
        drawn.Has(17.5, 15, SKColors.White); // mirrored
        drawn.Has(22.5, 15, SKColors.Red);
        drawn.Has(60.5, 5.5, SKColors.Red, 25);
        drawn.Has(89, 5.5, new SKColor(0, 255, 0), 35);
        drawn.Has(89, 34, SKColors.Blue, 30);
        drawn.Has(25, 50, new SKColor(128, 0, 128), 15);
        drawn.Has(25, 65, SKColors.Yellow);
        drawn.Has(57, 55, SKColors.Red); // the page's cells: 50–60 is mirrored
        drawn.Has(53, 55, SKColors.White);
        drawn.Has(63, 55, SKColors.Red);
    }

    /// <summary>A vector graphic drawn twice, once smaller; one that contains itself ends there.</summary>
    [Fact]
    public void Vector_graphics_are_drawn_through_their_ctm()
    {
        var package = new Package
        {
            Resources = $"<ofd:CompositeGraphicUnits><ofd:CompositeGraphicUnit ID=\"30\" Width=\"20\" Height=\"20\"><ofd:Content>{Box(0, 0, 10, 20, Rgb(255, 0, 0))}{Box(10, 0, 30, 20, Rgb(0, 0, 255))}"
                        + "<ofd:CompositeObject ID=\"6\" ResourceID=\"30\" Boundary=\"0 0 20 20\"/></ofd:Content></ofd:CompositeGraphicUnit></ofd:CompositeGraphicUnits>",
        };
        package.Pages.Add("<ofd:CompositeObject ID=\"5\" ResourceID=\"30\" Boundary=\"10 10 20 20\"/><ofd:CompositeObject ID=\"6\" ResourceID=\"30\" Boundary=\"50 10 10 10\" CTM=\"0.5 0 0 0.5 0 0\" Alpha=\"128\"/>");
        using var drawn = Draw(package);
        drawn.Has(15, 20, SKColors.Red);
        drawn.Has(25, 20, SKColors.Blue);
        drawn.Has(35, 20, SKColors.White); // cut at the Boundary
        drawn.Has(52, 15, new SKColor(255, 127, 127));
        drawn.Has(58, 15, new SKColor(127, 127, 255));
    }

    // ───────────────────────── Pictures and seals ─────────────────────────

    private static byte[] Encoded(MagickFormat format, int width, int height, Func<int, int, MagickColor> color)
    {
        using var image = new MagickImage(MagickColors.White, (uint)width, (uint)height);
        using (var pixels = image.GetPixels())
        {
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                    pixels.SetPixel(x, y, color(x, y).ToByteArray().Take((int)image.ChannelCount).ToArray());
            }
        }
        return image.ToByteArray(format);
    }

    /// <summary>A bare JBIG2 page: black but for a white block, from the encoder the DjVu writer uses.</summary>
    private static byte[] Jbig2()
    {
        var block = new Jb2Shape(40, 40);
        Array.Fill(block.Bits, (byte)1);
        return Jbig2Encoder.Encode(80, 40, [block], [new Jb2Blit(0, 0, 0)], TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Pictures_fill_their_ctm_with_masks_and_scan_formats()
    {
        var package = new Package
        {
            Resources = "<ofd:MultiMedias><ofd:MultiMedia ID=\"40\" Type=\"Image\"><ofd:MediaFile>a.tif</ofd:MediaFile></ofd:MultiMedia>"
                        + "<ofd:MultiMedia ID=\"41\" Type=\"Image\"><ofd:MediaFile>mask.png</ofd:MediaFile></ofd:MultiMedia>"
                        + "<ofd:MultiMedia ID=\"42\" Type=\"Image\" Format=\"GBIG2\"><ofd:MediaFile>scan.jb2</ofd:MediaFile></ofd:MultiMedia>"
                        + "<ofd:MultiMedia ID=\"43\" Type=\"Image\"><ofd:MediaFile>broken.png</ofd:MediaFile></ofd:MultiMedia></ofd:MultiMedias>",
        };
        package.Parts["Doc_0/Res/a.tif"] = Encoded(MagickFormat.Tiff, 40, 40, (x, _) => x < 20 ? MagickColors.Red : MagickColors.Blue);
        package.Parts["Doc_0/Res/mask.png"] = Encoded(MagickFormat.Png, 40, 40, (_, y) => y < 20 ? MagickColors.White : MagickColors.Black);
        package.Parts["Doc_0/Res/scan.jb2"] = Jbig2();
        package.Parts["Doc_0/Res/broken.png"] = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6, 7, 8];
        package.Pages.Add("<ofd:ImageObject ID=\"5\" ResourceID=\"40\" Boundary=\"5 5 20 20\" CTM=\"20 0 0 20 0 0\"/>"
            + "<ofd:ImageObject ID=\"6\" ResourceID=\"40\" ImageMask=\"41\" Boundary=\"30 5 20 20\" CTM=\"20 0 0 20 0 0\"/>"
            // Turned a quarter clockwise in its box.
            + "<ofd:ImageObject ID=\"7\" ResourceID=\"40\" Boundary=\"55 5 20 20\" CTM=\"0 20 -20 0 20 0\"/>"
            + "<ofd:ImageObject ID=\"8\" ResourceID=\"42\" Boundary=\"5 40 40 20\" CTM=\"40 0 0 20 0 0\"/>"
            + "<ofd:ImageObject ID=\"9\" ResourceID=\"43\" Boundary=\"60 40 20 20\" CTM=\"20 0 0 20 0 0\"/>"
            // No CTM: the Boundary; and a frame.
            + "<ofd:ImageObject ID=\"10\" ResourceID=\"40\" Boundary=\"80 40 10 10\" Alpha=\"128\"><ofd:Border LineWidth=\"1\"><ofd:BorderColor Value=\"0 128 0\"/></ofd:Border></ofd:ImageObject>");
        using var drawn = Draw(package);
        drawn.Has(10, 15, SKColors.Red);
        drawn.Has(20, 15, SKColors.Blue);
        drawn.Has(35, 10, SKColors.Red);
        drawn.Has(35, 20, SKColors.White);
        drawn.Has(65, 10, SKColors.Red);
        drawn.Has(65, 20, SKColors.Blue);
        drawn.Has(15, 50, SKColors.Black);
        drawn.Has(35, 50, SKColors.White);
        drawn.Has(82, 45, new SKColor(255, 127, 127));
        drawn.Has(85, 40, new SKColor(0, 128, 0));
        Assert.Equal(new LeftOutPart("notice.renderer_left_out.pictures", 1), Assert.Single(drawn.LeftOut));
    }

    /// <summary>
    /// A PNG seal split over the edges of two pages (each shows its half), an opaque white seal that lets the text under
    /// it through, and one from the seal file when the signed value has none.
    /// </summary>
    [Fact]
    public void Seals_split_over_pages_and_lie_on_the_text()
    {
        var package = new Package { Body = "<ofd:Signatures>Doc_0/Signs/Signatures.xml</ofd:Signatures>" };
        package.Pages.Add(Box(40, 40, 20, 5, Rgb(0, 0, 0)));
        package.Pages.Add(Box(0, 0, 1, 1, Rgb(0, 0, 0)));
        var halves = Encoded(MagickFormat.Png, 40, 40, (x, _) => x < 20 ? MagickColors.Red : MagickColors.Lime);
        Sign(package, 0, "png", halves, "PageRef=\"1\" Boundary=\"90 20 20 20\" Clip=\"0 0 10 20\"", "PageRef=\"2\" Boundary=\"-10 20 20 20\" Clip=\"10 0 10 20\"");
        Sign(package, 1, "bmp", Encoded(MagickFormat.Bmp3, 40, 40, (x, _) => x < 20 ? MagickColors.White : MagickColors.Red), "PageRef=\"1\" Boundary=\"40 35 20 20\"");
        Sign(package, 2, "png", halves, "PageRef=\"2\" Boundary=\"60 50 20 20\"");
        package.Parts["Doc_0/Signs/Sign_2/Seal.esl"] = package.Parts["Doc_0/Signs/Sign_2/SignedValue.dat"];
        package.Parts["Doc_0/Signs/Sign_2/SignedValue.dat"] = [0x30, 0x03, 0x02, 0x01, 0x04];
        package.Parts["Doc_0/Signs/Sign_2/Signature.xml"] = Xml(Encoding.UTF8.GetString(package.Parts["Doc_0/Signs/Sign_2/Signature.xml"])
            .Replace("<ofd:SignedInfo>", "<ofd:SignedInfo><ofd:Seal><ofd:BaseLoc>Seal.esl</ofd:BaseLoc></ofd:Seal>", StringComparison.Ordinal));
        using var first = Draw(package);
        first.Has(95, 30, SKColors.Red);
        first.Has(45, 42, SKColors.Black); // under the seal's white half
        first.Has(45, 50, SKColors.White);
        first.Has(55, 50, SKColors.Red);
        Assert.Empty(first.LeftOut);
        using var second = Draw(package, 1);
        second.Has(5, 30, SKColors.Lime);
        second.Has(65, 60, SKColors.Red);
        second.Has(75, 60, SKColors.Lime);
    }

    // ───────────────────────── Hostile files ─────────────────────────

    [Fact]
    public void Limits_stop_files_that_multiply()
    {
        // Ten graphics, each drawing the next ten times: 10 to the 10th objects.
        var graphics = string.Concat(Enumerable.Range(0, 10).Select(i => $"<ofd:CompositeGraphicUnit ID=\"{30 + i}\" Width=\"20\" Height=\"20\"><ofd:Content>"
            + string.Concat(Enumerable.Repeat($"<ofd:CompositeObject ID=\"6\" ResourceID=\"{31 + i}\" Boundary=\"0 0 20 20\"/>", 10)) + "</ofd:Content></ofd:CompositeGraphicUnit>"));
        var package = new Package { Resources = $"<ofd:CompositeGraphicUnits>{graphics}</ofd:CompositeGraphicUnits>" };
        package.Pages.Add("<ofd:CompositeObject ID=\"5\" ResourceID=\"30\" Boundary=\"10 10 20 20\"/>");
        var limits = XpsLimits.Default with { Document = XpsLimits.Default.Document with { MaxObjects = 10_000 } };
        using var document = OfdDocument.Open(package.Save(fx.NewFolder()), TestContext.Current.CancellationToken, limits);
        Assert.Equal("error.document_too_complex", Assert.Throws<ConversionRefusedException>(() => document.Page(0, TestContext.Current.CancellationToken)).ErrorKey);

        var nested = new Package();
        nested.Pages.Add(Page(string.Concat(Enumerable.Repeat("<ofd:PageBlock ID=\"1\">", 200)) + string.Concat(Enumerable.Repeat("</ofd:PageBlock>", 200))));
        using var deep = OfdDocument.Open(nested.Save(fx.NewFolder()), TestContext.Current.CancellationToken);
        Assert.Throws<ConversionRefusedException>(() => deep.Page(0, TestContext.Current.CancellationToken));

        var points = new Package();
        points.Pages.Add(Text("aaaa", 0, 0, code: "DeltaX=\"g 2000000000 1\"") + $"<ofd:PathObject ID=\"4\" Boundary=\"0 0 9 9\"><ofd:AbbreviatedData>M 0 0 {string.Concat(Enumerable.Repeat("L 1 1 ", 20_000))}</ofd:AbbreviatedData></ofd:PathObject>");
        using var many = OfdDocument.Open(points.Save(fx.NewFolder()), TestContext.Current.CancellationToken, XpsLimits.Default with { MaxPoints = 10_000 });
        Assert.Throws<ConversionRefusedException>(() => many.Page(0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Dtds_and_encrypted_files_are_refused_and_cancelling_stops()
    {
        var dtd = new Package();
        dtd.Pages.Add(Box(0, 0, 1, 1, Rgb(0, 0, 0)));
        var path = dtd.Save(fx.NewFolder());
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            zip.GetEntry("OFD.xml")!.Delete();
            using var entry = zip.CreateEntry("OFD.xml").Open();
            entry.Write(Xml($"<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY a \"b\">]><ofd:OFD {Ns}/>"));
        }
        Assert.Throws<InvalidDataException>(() => OfdDocument.Open(path, TestContext.Current.CancellationToken));

        var encrypted = new Package();
        encrypted.Pages.Add(Box(0, 0, 1, 1, Rgb(0, 0, 0)));
        encrypted.Parts["Encryptions.xml"] = Xml("<a/>");
        Assert.Contains("encrypted", Assert.Throws<InvalidDataException>(() => OfdDocument.Open(encrypted.Save(fx.NewFolder()), TestContext.Current.CancellationToken)).Message);

        using var cancelled = new CancellationTokenSource();
        using var document = OfdDocument.Open(Ticket().Save(fx.NewFolder()), cancelled.Token);
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => document.Page(0, cancelled.Token));
    }

    /// <summary>Bytes changed at random in the page, the resources and the font: the page is drawn or refused, never a crash.</summary>
    [Fact]
    public void Damaged_files_are_drawn_or_refused()
    {
        var random = new Random(2176);
        var good = Ticket().Bytes();
        var folder = fx.NewFolder();
        for (var round = 0; round < 60; round++)
        {
            var parts = new Dictionary<string, byte[]>();
            using (var zip = new ZipArchive(new MemoryStream(good)))
            {
                foreach (var entry in zip.Entries)
                {
                    using var stream = entry.Open();
                    using var copy = new MemoryStream();
                    stream.CopyTo(copy);
                    parts[entry.FullName] = copy.ToArray();
                }
            }
            var name = parts.Keys.ElementAt(random.Next(parts.Count));
            for (var i = 0; i < 1 + random.Next(8); i++)
                parts[name][random.Next(parts[name].Length)] = (byte)random.Next(256);
            var path = Path.Combine(folder, $"{round}.ofd");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var (part, bytes) in parts)
                {
                    using var stream = zip.CreateEntry(part).Open();
                    stream.Write(bytes);
                }
            }
            try
            {
                using var drawn = Draw(path);
            }
            catch (Exception ex) when (ex is InvalidDataException or ConversionRefusedException)
            {
            }
        }
    }
}
