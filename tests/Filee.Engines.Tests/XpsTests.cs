// XPS and OpenXPS → PDF (#613): small packages written by the test (ZIP + XML, a test font obfuscated as the spec
// says, a PNG drawn with Skia), converted with the built-in reader and checked in the PDF: page size, text that can be
// extracted, colours where the shapes, text and picture are.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Xps;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;

#pragma warning disable CA1416

namespace Filee.Engines.Tests;

public class XpsTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string XpsNamespace = "http://schemas.microsoft.com/xps/2005/06";
    private const string OxpsNamespace = "http://schemas.openxps.org/oxps/v1.0";
    private const string FontGuid = "0A1B2C3D-4E5F-6071-8293-A4B5C6D7E8F9";

    /// <summary>A4 in XPS units (1/96 inch).</summary>
    private const double Width = 793.76, Height = 1122.56;

    private static string Page(string ns, string body) =>
        $"""<FixedPage xmlns="{ns}" xmlns:x="http://schemas.microsoft.com/xps/2005/06/resourcedictionary-key" Width="{Width}" Height="{Height}" xml:lang="en-US">{body}</FixedPage>""";

    /// <summary>
    /// A blue rectangle on the upper left, green text under it in the obfuscated test font, a picture (red left half,
    /// yellow right half) lower down, and, inside a moved canvas, an orange gradient square from a resource. A moved,
    /// half-transparent blue square comes before the picture, so a transform that outlives its element would move it.
    /// </summary>
    private static string SamplePage(string ns) => Page(ns, $"""
        <FixedPage.Resources><ResourceDictionary><SolidColorBrush x:Key="Orange" Color="#FFFF8000"/></ResourceDictionary></FixedPage.Resources>
        <Path Data="M 80,80 L 380,80 L 380,280 L 80,280 Z" Fill="#FF0000FF"/>
        <Glyphs FontUri="/Resources/{FontGuid}.odttf" FontRenderingEmSize="40" OriginX="80" OriginY="400" UnicodeString="Filee Hamburg" Fill="#FF008000"/>
        <Path Data="M 0,0 h 100 v 100 h -100 Z" Fill="#FF0000FF" Opacity="0.5" RenderTransform="1,0,0,1,500,900"/>
        <Path Data="M 80,600 h 400 v 200 h -400 Z">
          <Path.Fill><ImageBrush ImageSource="/Resources/picture.png" Viewbox="0,0,40,20" ViewboxUnits="Absolute" Viewport="80,600,400,200" ViewportUnits="Absolute"/></Path.Fill>
        </Path>
        <Canvas RenderTransform="1,0,0,1,500,80">
          <Path Data="F1 M 0,0 l 200,0 0,200 -200,0 z" Fill="{"{"}StaticResource Orange{"}"}" Stroke="#FF000000" StrokeThickness="2"/>
        </Canvas>
        """);

    /// <summary>A package with one document of the given pages, in the XPS or OpenXPS namespaces.</summary>
    private static string Package(string folder, string name, bool oxps, params string[] pages)
    {
        var ns = oxps ? OxpsNamespace : XpsNamespace;
        var relationship = oxps ? "http://schemas.openxps.org/oxps/v1.0/fixedrepresentation" : "http://schemas.microsoft.com/xps/2005/06/fixedrepresentation";
        var path = Path.Combine(folder, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add(zip, "[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/></Types>""");
        // A DWFx (#999) lists its DWF parts beside the XPS pages, as Design Review writes them.
        var dwf = name.EndsWith(".dwfx", StringComparison.OrdinalIgnoreCase)
            ? """<Relationship Id="R1" Type="http://schemas.autodesk.com/dwfx/2007/relationships/documentsequence" Target="/DWFDocumentSequence.dwfseq"/>"""
            : "";
        Add(zip, "_rels/.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="R0" Type="{relationship}" Target="/FixedDocumentSequence.fdseq"/>{dwf}</Relationships>""");
        if (dwf.Length > 0)
            Add(zip, "DWFDocumentSequence.dwfseq", """<DWFDocumentSequence xmlns="http://schemas.autodesk.com/dwfx/2007/DWFDocumentSequence"/>""");
        Add(zip, "FixedDocumentSequence.fdseq", $"""<FixedDocumentSequence xmlns="{ns}"><DocumentReference Source="/Documents/1/FixedDocument.fdoc"/></FixedDocumentSequence>""");
        var contents = string.Concat(pages.Select((_, i) => $"""<PageContent Source="Pages/{i + 1}.fpage"/>"""));
        Add(zip, "Documents/1/FixedDocument.fdoc", $"""<FixedDocument xmlns="{ns}">{contents}</FixedDocument>""");
        for (var i = 0; i < pages.Length; i++)
            Add(zip, $"Documents/1/Pages/{i + 1}.fpage", pages[i]);
        Add(zip, $"Resources/{FontGuid}.odttf", Obfuscated(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "FileeTest-TrueType.ttf"))));
        Add(zip, "Resources/picture.png", Picture());
        return path;
    }

    private static void Add(ZipArchive zip, string name, string text) => Add(zip, name, Encoding.UTF8.GetBytes(text));

    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(bytes);
    }

    /// <summary>
    /// The font obfuscated as ECMA-388 §9.1.7.3 describes it: the GUID of its part name, as 16 bytes in reverse order,
    /// XORed over its first 32 bytes.
    /// </summary>
    private static byte[] Obfuscated(byte[] font)
    {
        var key = Convert.FromHexString(FontGuid.Replace("-", "")).Reverse().ToArray();
        for (var i = 0; i < 32; i++)
            font[i] ^= key[i % 16];
        return font;
    }

    /// <summary>A 40 × 20 PNG at 96 dpi: red on the left half, yellow on the right.</summary>
    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(40, 20);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            using var yellow = new SKPaint { Color = SKColors.Yellow };
            canvas.DrawRect(20, 0, 20, 20, yellow);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>The colour of the rendered page at a point given in XPS units.</summary>
    private static SKColor ColourAt(string pdf, int page, double x, double y)
    {
        using var bitmap = Conversion.ToImage(File.ReadAllBytes(pdf), page, null, new RenderOptions(Dpi: 48, BackgroundColor: SKColors.White));
        return bitmap.GetPixel((int)(x / Width * bitmap.Width), (int)(y / Height * bitmap.Height));
    }

    private static void Near(SKColor expected, SKColor actual) =>
        Assert.True(Math.Abs(expected.Red - actual.Red) < 40 && Math.Abs(expected.Green - actual.Green) < 40 && Math.Abs(expected.Blue - actual.Blue) < 40,
            $"expected about {expected}, found {actual}");

    [Theory]
    [InlineData("sample.xps", false)]
    [InlineData("sample.oxps", true)]
    [InlineData("sample.dwfx", false)]
    public async Task An_xps_becomes_a_pdf_page_of_its_size_with_text_shapes_and_pictures(string name, bool oxps)
    {
        var file = Package(fx.NewFolder(), name, oxps, SamplePage(oxps ? OxpsNamespace : XpsNamespace));

        var job = await fx.ConvertAsync([file], new Preset { TargetFormat = "pdf" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Null(job.Files.Single().NoticeKey);
        var pdf = job.Outputs.Single();
        using (var document = PdfDocument.Open(pdf))
        {
            var page = Assert.Single(document.GetPages());
            Assert.Equal(Width * 0.75, page.Width, 0.5);
            Assert.Equal(Height * 0.75, page.Height, 0.5);
            Assert.Contains("Filee Hamburg", page.Text.Replace("  ", " "));
        }
        Near(SKColors.Blue, ColourAt(pdf, 0, 230, 180));
        Near(SKColors.Red, ColourAt(pdf, 0, 180, 700));
        Near(SKColors.Yellow, ColourAt(pdf, 0, 380, 700));
        Near(new SKColor(0xFF, 0x80, 0x00), ColourAt(pdf, 0, 600, 180)); // the canvas moved it right
        Near(SKColors.White, ColourAt(pdf, 0, 230, 900));
        Near(new SKColor(0x80, 0x80, 0xFF), ColourAt(pdf, 0, 550, 950));
    }

    [Fact]
    public async Task Every_page_of_the_document_is_a_page()
    {
        var file = Package(fx.NewFolder(), "two.xps", false, SamplePage(XpsNamespace),
            Page(XpsNamespace, """<Path Data="M 0,0 H 793 V 1122 H 0 Z" Fill="#FF00FF00"/>"""));

        var job = await fx.ConvertAsync([file], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        using (var document = PdfDocument.Open(job.Outputs.Single()))
            Assert.Equal(2, document.NumberOfPages);
        Near(SKColors.Lime, ColourAt(job.Outputs.Single(), 1, 400, 500));
    }

    [Fact]
    public async Task A_stroke_without_thickness_draws_nothing()
    {
        static string Line(string thickness) =>
            Page(XpsNamespace, $"""<Path Data="M 80,500 L 700,500" Stroke="#FFFF0000" StrokeThickness="{thickness}"/>""");
        var file = Package(fx.NewFolder(), "strokes.xps", false, Line("0"), Line("4"));

        var job = await fx.ConvertAsync([file], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        bool Blank(int page)
        {
            using var bitmap = Conversion.ToImage(File.ReadAllBytes(job.Outputs.Single()), page, null, new RenderOptions(Dpi: 96, BackgroundColor: SKColors.White));
            return bitmap.Pixels.All(p => p == SKColors.White);
        }
        Assert.True(Blank(0));
        Assert.False(Blank(1));
    }

    [Fact]
    public async Task A_picture_named_by_a_dictionary_part_is_looked_up_from_that_part()
    {
        var file = Package(fx.NewFolder(), "dictionary.xps", false, Page(XpsNamespace, $"""
            <FixedPage.Resources><ResourceDictionary Source="/Resources/Shared/brushes.dict"/></FixedPage.Resources>
            <Path Data="M 80,600 h 400 v 200 h -400 Z" Fill="{"{"}StaticResource Photo{"}"}"/>
            """));
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            Add(zip, "Resources/Shared/brushes.dict", $"""
                <ResourceDictionary xmlns="{XpsNamespace}" xmlns:x="http://schemas.microsoft.com/xps/2005/06/resourcedictionary-key">
                  <ImageBrush x:Key="Photo" ImageSource="../My%20pictures/50%25.png" Viewbox="0,0,40,20" ViewboxUnits="Absolute" Viewport="80,600,400,200" ViewportUnits="Absolute"/>
                </ResourceDictionary>
                """);
            Add(zip, "Resources/My%20pictures/50%25.png", Picture());
        }

        var job = await fx.ConvertAsync([file], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Null(job.Files.Single().NoticeKey);
        Near(SKColors.Red, ColourAt(job.Outputs.Single(), 0, 180, 700));
        Near(SKColors.Yellow, ColourAt(job.Outputs.Single(), 0, 380, 700));
    }

    /// <summary>
    /// Thousands of nested AlternateContent → Fallback levels count against the depth limit like Canvases: the page
    /// converts with what is above the limit, instead of overflowing the stack and closing Filee.
    /// </summary>
    [Fact]
    public async Task Deeply_nested_alternate_content_stops_at_the_depth_limit()
    {
        const int levels = 5000;
        var open = string.Concat(Enumerable.Repeat("""<mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"><mc:Fallback>""", levels));
        var close = string.Concat(Enumerable.Repeat("</mc:Fallback></mc:AlternateContent>", levels));
        var file = Package(fx.NewFolder(), "deep.xps", false, Page(XpsNamespace,
            $"""<Path Data="M 80,80 L 380,80 L 380,280 L 80,280 Z" Fill="#FF0000FF"/>{open}<Path Data="M 0,0 h 10 v 10 h -10 Z" Fill="#FFFF0000"/>{close}"""));

        var job = await fx.ConvertAsync([file], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        Near(SKColors.Blue, ColourAt(job.Outputs.Single(), 0, 230, 180));
    }

    [Fact]
    public async Task What_cant_be_drawn_is_an_outline_and_a_notice()
    {
        var file = Package(fx.NewFolder(), "visual.xps", false, Page(XpsNamespace, """
            <Path Data="M 80,80 L 380,80 L 380,280 L 80,280 Z">
              <Path.Fill><VisualBrush Viewbox="0,0,1,1" Viewport="0,0,1,1"/></Path.Fill>
            </Path>
            """));

        var job = await fx.ConvertAsync([file], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("notice.xps_left_out", job.Files.Single().NoticeKey);
        Near(SKColors.White, ColourAt(job.Outputs.Single(), 0, 230, 180)); // not filled, only outlined
    }

    [Fact]
    public async Task An_xps_becomes_a_picture_through_its_pdf()
    {
        var file = Package(fx.NewFolder(), "picture.xps", false, SamplePage(XpsNamespace));

        var job = await fx.ConvertAsync([file], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var image = SKBitmap.Decode(job.Outputs.Single());
        Assert.InRange(image.Width / (double)image.Height, 0.69, 0.73); // A4 upright
    }

    [Fact]
    public void An_obfuscated_font_reads_back_and_a_name_without_a_guid_is_refused()
    {
        var font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "FileeTest-TrueType.ttf"));
        var obfuscated = Obfuscated([.. font]);
        Assert.NotEqual(font.Take(32), obfuscated.Take(32));
        Assert.True(XpsRenderer.Deobfuscate(obfuscated, $"/Resources/{FontGuid}.odttf"));
        Assert.Equal(font, obfuscated);
        Assert.False(XpsRenderer.Deobfuscate([.. font], "/Resources/font.odttf"));
    }

    [Theory]
    [InlineData("Documents/1/Pages", "../Resources/a.png", "Documents/1/Resources/a.png")]
    [InlineData("Documents/1/Pages", "/Resources/My%20Font.odttf", "Resources/My Font.odttf")]
    [InlineData("Documents/1/Pages", "/Resources/font.ttc#1", "Resources/font.ttc")]
    [InlineData("Documents", "../../outside.png", null)]
    [InlineData("Documents", "C:/Windows/win.ini", null)]
    [InlineData("Documents", "http://example.com/a.png", null)]
    public void References_stay_inside_the_package(string baseDir, string reference, string? expected) =>
        Assert.Equal(expected, XpsPackage.Resolve(baseDir, reference));

    [Fact]
    public void A_file_that_is_no_xps_fails_with_a_reason()
    {
        var folder = fx.NewFolder();
        var notZip = Path.Combine(folder, "text.xps");
        File.WriteAllText(notZip, "not a zip");
        Assert.Contains("not an XPS document", Assert.Throws<InvalidDataException>(() => new XpsRenderer(notZip)).Message);

        var empty = Path.Combine(folder, "empty.xps");
        using (ZipFile.Open(empty, ZipArchiveMode.Create))
        {
        }
        Assert.Contains("no FixedDocumentSequence", Assert.Throws<InvalidDataException>(() => new XpsRenderer(empty)).Message);
    }
}
