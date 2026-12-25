// Filee's PPTX writer of the slide model (Slides/PptxDeckWriter): OpenDocument presentations built in code (OdpBuilder)
// read to be edited, written as PPTX and read back with Filee's own PPTX reader, so both decks are compared shape by
// shape and as pictures drawn by the slide renderer; every package is validated with the Open XML SDK. Also masters and
// layouts (what is inherited and not said again), lists, fields, links, notes, hidden slides, presets, connectors,
// tables, charts with their workbooks, equations, ODP → PPTX → ODP and PPTX → ODP → PPTX, the converter's routes, its
// notes about what is left out, and hostile models. Nothing is read from disk but what the tests write.

using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Tests;

public sealed class PptxDeckWriterTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ───────────────────────── Decks ─────────────────────────

    private const string Styles =
        "<style:default-style style:family=\"graphic\"><style:graphic-properties svg:stroke-color=\"#3465a4\" draw:fill-color=\"#729fcf\"/>" +
        "<style:text-properties fo:font-size=\"18pt\" fo:color=\"#000000\" fo:font-family=\"Arial\"/></style:default-style>" +
        "<style:style style:name=\"Office-title\" style:family=\"presentation\"><style:graphic-properties draw:stroke=\"none\" draw:fill=\"none\" draw:textarea-vertical-align=\"middle\"/>" +
        "<style:paragraph-properties fo:text-align=\"center\"/><style:text-properties fo:font-size=\"40pt\" fo:color=\"#1F3864\" fo:font-family=\"Georgia\"/></style:style>" +
        "<style:style style:name=\"Office-subtitle\" style:family=\"presentation\"><style:graphic-properties draw:stroke=\"none\" draw:fill=\"none\"/>" +
        "<style:paragraph-properties fo:text-align=\"center\"/><style:text-properties fo:font-size=\"24pt\" fo:color=\"#595959\"/></style:style>" +
        "<style:style style:name=\"Office-outline1\" style:family=\"presentation\"><style:graphic-properties draw:stroke=\"none\" draw:fill=\"none\"><text:list-style style:name=\"Office-outline1\">" +
        "<text:list-level-style-bullet text:level=\"1\" text:bullet-char=\"•\"><style:list-level-properties/><style:text-properties fo:color=\"#C00000\"/></text:list-level-style-bullet>" +
        "<text:list-level-style-bullet text:level=\"2\" text:bullet-char=\"–\"><style:list-level-properties/></text:list-level-style-bullet></text:list-style></style:graphic-properties>" +
        "<style:paragraph-properties fo:margin-left=\"1cm\" fo:text-indent=\"-0.8cm\" fo:margin-top=\"0.3cm\"/><style:text-properties fo:font-size=\"26pt\"/></style:style>" +
        "<style:style style:name=\"Office-outline2\" style:family=\"presentation\" style:parent-style-name=\"Office-outline1\">" +
        "<style:paragraph-properties fo:margin-left=\"2cm\" fo:text-indent=\"-0.7cm\" fo:margin-top=\"0.2cm\"/><style:text-properties fo:font-size=\"20pt\"/></style:style>" +
        "<draw:gradient draw:name=\"Dusk\" draw:style=\"linear\" draw:start-color=\"#C62828\" draw:end-color=\"#1565C0\" draw:angle=\"90deg\" draw:border=\"0%\"/>" +
        "<draw:hatch draw:name=\"Lines\" draw:style=\"single\" draw:color=\"#2E7D32\" draw:distance=\"0.1cm\" draw:rotation=\"45deg\"/>" +
        "<draw:marker draw:name=\"Arrow\" svg:viewBox=\"0 0 20 30\" svg:d=\"M10 0 L20 30 L0 30 Z\"/>" +
        "<draw:stroke-dash draw:name=\"Dashed\" draw:style=\"rect\" draw:dots1=\"1\" draw:dots1-length=\"400%\" draw:distance=\"300%\"/>";

    private const string MasterStyles =
        "<style:master-page style:name=\"Office\" style:page-layout-name=\"PM1\" draw:style-name=\"Mdp\">" +
        "<draw:custom-shape draw:style-name=\"Mbar\" svg:x=\"0cm\" svg:y=\"15.2cm\" svg:width=\"28cm\" svg:height=\"0.55cm\"><draw:enhanced-geometry svg:viewBox=\"0 0 100 100\" draw:type=\"rectangle\" draw:enhanced-path=\"M 0 0 L 100 0 100 100 0 100 Z N\"/></draw:custom-shape>" +
        "<draw:frame presentation:style-name=\"Office-title\" presentation:class=\"title\" svg:x=\"2cm\" svg:y=\"0.7cm\" svg:width=\"24cm\" svg:height=\"2.4cm\" presentation:placeholder=\"true\"><draw:text-box/></draw:frame>" +
        "<draw:frame presentation:style-name=\"Office-outline1\" presentation:class=\"outline\" svg:x=\"2cm\" svg:y=\"3.6cm\" svg:width=\"24cm\" svg:height=\"10.5cm\" presentation:placeholder=\"true\"><draw:text-box/></draw:frame>" +
        "<draw:frame draw:style-name=\"Mfoot\" presentation:class=\"footer\" svg:x=\"9cm\" svg:y=\"14.2cm\" svg:width=\"10cm\" svg:height=\"0.9cm\"><draw:text-box><text:p><presentation:footer/></text:p></draw:text-box></draw:frame>" +
        "<draw:frame draw:style-name=\"Mfoot\" presentation:class=\"page-number\" svg:x=\"22cm\" svg:y=\"14.2cm\" svg:width=\"4cm\" svg:height=\"0.9cm\"><draw:text-box><text:p><text:page-number>&lt;number&gt;</text:page-number></text:p></draw:text-box></draw:frame>" +
        "</style:master-page>";

    private static string Page(string name, string content, string style = "dp1", string attributes = "") =>
        $"<draw:page draw:name=\"{name}\" draw:master-page-name=\"Office\" draw:style-name=\"{style}\"{attributes}>{content}</draw:page>";

    private static string Placeholder(string kind, string content, string place = "") =>
        $"<draw:frame presentation:style-name=\"Office-{(kind == "outline" ? "outline1" : kind)}\" presentation:class=\"{kind}\"{place}><draw:text-box>{content}</draw:text-box></draw:frame>";

    private static string Custom(string id, string style, string type, float x, float y, float width, float height, string geometry = "", string text = "") =>
        FormattableString.Invariant($"<draw:custom-shape xml:id=\"{id}\" draw:id=\"{id}\" draw:style-name=\"{style}\" svg:x=\"{x}cm\" svg:y=\"{y}cm\" svg:width=\"{width}cm\" svg:height=\"{height}cm\">{text}<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:type=\"{type}\" {geometry}/></draw:custom-shape>");

    /// <summary>
    /// A deck as Impress writes one: a master with a bar, footer and slide number; a title slide, a list slide with
    /// notes and links, a slide of shapes joined by connectors, a table with a merged cell and a chart, a hidden slide, and one
    /// without the master's shapes on a background of its own.
    /// </summary>
    internal static OdpBuilder Deck()
    {
        var deck = new OdpBuilder
        {
            Title = "Harbour report",
            Styles = Styles,
            StylesAutomatic = "<style:style style:name=\"Mdp\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#FAFAF5\"/></style:style>" +
                              OdpBuilder.GraphicStyle("Mbar", "draw:fill=\"solid\" draw:fill-color=\"#1F3864\" draw:stroke=\"none\"") +
                              "<style:style style:name=\"Mfoot\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/><style:paragraph-properties fo:text-align=\"center\"/><style:text-properties fo:font-size=\"12pt\" fo:color=\"#595959\"/></style:style>",
            MasterStyles = MasterStyles,
            ContentStyles =
                "<style:style style:name=\"dp1\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:display-footer=\"true\" presentation:display-page-number=\"true\"/></style:style>" +
                "<style:style style:name=\"dpHidden\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:visibility=\"hidden\"/></style:style>" +
                "<style:style style:name=\"dpOwn\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#263238\" presentation:background-objects-visible=\"false\"/></style:style>" +
                "<style:style style:name=\"bold\" style:family=\"text\"><style:text-properties fo:font-weight=\"bold\" fo:color=\"#C00000\"/></style:style>" +
                "<style:style style:name=\"white\" style:family=\"paragraph\"><style:paragraph-properties fo:text-align=\"center\"/><style:text-properties fo:color=\"#FFFFFF\" fo:font-size=\"16pt\"/></style:style>" +
                "<text:list-style style:name=\"N1\"><text:list-level-style-number text:level=\"1\" style:num-format=\"1\" style:num-suffix=\".\"><style:list-level-properties text:min-label-width=\"0.8cm\"/></text:list-level-style-number></text:list-style>" +
                OdpBuilder.GraphicStyle("teal", "draw:fill=\"solid\" draw:fill-color=\"#00838F\" draw:stroke=\"none\" draw:textarea-vertical-align=\"middle\"") +
                OdpBuilder.GraphicStyle("amber", "draw:fill=\"solid\" draw:fill-color=\"#F9A825\" svg:stroke-width=\"0.05cm\" svg:stroke-color=\"#6D4C00\" draw:shadow=\"visible\" draw:shadow-offset-x=\"0.15cm\" draw:shadow-offset-y=\"0.15cm\" draw:shadow-color=\"#000000\" draw:shadow-opacity=\"40%\" draw:textarea-vertical-align=\"middle\"") +
                OdpBuilder.GraphicStyle("dusk", "draw:fill=\"gradient\" draw:fill-gradient-name=\"Dusk\" draw:stroke=\"none\"") +
                OdpBuilder.GraphicStyle("lines", "draw:fill=\"hatch\" draw:fill-hatch-name=\"Lines\" draw:fill-hatch-solid=\"true\" draw:fill-color=\"#E8F5E9\" svg:stroke-width=\"0.05cm\" svg:stroke-color=\"#2E7D32\"") +
                OdpBuilder.GraphicStyle("wire", "svg:stroke-width=\"0.07cm\" svg:stroke-color=\"#263238\" draw:marker-end=\"Arrow\" draw:marker-end-width=\"0.3cm\"") +
                OdpBuilder.GraphicStyle("dashed", "draw:stroke=\"dash\" draw:stroke-dash=\"Dashed\" svg:stroke-width=\"0.07cm\" svg:stroke-color=\"#AD1457\"") +
                OdpBuilder.GraphicStyle("photo", "draw:fill=\"none\" draw:stroke=\"none\" fo:clip=\"rect(0cm, 2.54cm, 0cm, 1.27cm)\"") +
                "<style:style style:name=\"head\" style:family=\"table-cell\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#1F3864\" draw:textarea-vertical-align=\"middle\"/><style:paragraph-properties fo:border=\"0.03cm solid #FFFFFF\"/><style:text-properties fo:color=\"#FFFFFF\" fo:font-weight=\"bold\" fo:font-size=\"14pt\"/></style:style>" +
                "<style:style style:name=\"cell\" style:family=\"table-cell\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#E3E8F0\"/><style:paragraph-properties fo:border=\"0.03cm solid #FFFFFF\"/><style:text-properties fo:font-size=\"14pt\"/></style:style>" +
                "<style:style style:name=\"co\" style:family=\"table-column\"><style:table-column-properties style:column-width=\"4cm\"/></style:style>" +
                "<style:style style:name=\"ro\" style:family=\"table-row\"><style:table-row-properties style:row-height=\"1.2cm\"/></style:style>",
            Pages = "<presentation:footer-decl presentation:name=\"ftr\">Harbour office</presentation:footer-decl>" +
                    Page("Cover", Placeholder("title", "<text:p>Harbour report</text:p>") + Placeholder("subtitle", "<text:p>Third quarter</text:p>", " svg:x=\"4cm\" svg:y=\"8cm\" svg:width=\"20cm\" svg:height=\"3cm\"")) +
                    Page("Agenda", Placeholder("title", "<text:p>Agenda</text:p>") +
                                   Placeholder("outline", "<text:list><text:list-item><text:p>Ships and <text:span text:style-name=\"bold\">cargo</text:span></text:p><text:list><text:list-item><text:p>Containers</text:p></text:list-item></text:list></text:list-item>" +
                                                          "<text:list-item><text:p>See <text:a xlink:href=\"https://example.com/berths?a=1&amp;b=2\">the berths</text:a>, <text:a xlink:href=\"#Quay\">the quay</text:a> or <text:a xlink:href=\"javascript:alert(1)\">nothing</text:a></text:p></text:list-item></text:list>" +
                                                          "<text:list text:style-name=\"N1\"><text:list-item><text:p>Load</text:p></text:list-item><text:list-item><text:p>Sail</text:p></text:list-item><text:list-item text:start-value=\"7\"><text:p>Return</text:p></text:list-item></text:list>") +
                                   "<presentation:notes><draw:frame presentation:class=\"notes\"><draw:text-box><text:p>Welcome everyone</text:p><text:p>Then the <text:span text:style-name=\"bold\">cargo</text:span></text:p></draw:text-box></draw:frame></presentation:notes>",
                        attributes: " presentation:use-footer-name=\"ftr\"") +
                    Page("Quay",
                        Custom("a", "teal", "round-rectangle", 2, 2, 6, 3, "draw:modifiers=\"3600\" draw:enhanced-path=\"M 1800 0 L 19800 0 Q 21600 0 21600 3600 L 21600 18000 Q 21600 21600 19800 21600 L 1800 21600 Q 0 21600 0 18000 L 0 3600 Q 0 0 1800 0 Z N\"", "<text:p text:style-name=\"white\">Crane</text:p>") +
                        Custom("b", "amber", "ellipse", 18, 2, 6, 3, "draw:enhanced-path=\"U 10800 10800 10800 10800 0 360 Z N\" draw:text-areas=\"3163 3163 18437 18437\"", "<text:p text:style-name=\"white\">Ship</text:p>") +
                        Custom("c", "dusk", "right-arrow", 2, 8, 5, 2.5f, "draw:modifiers=\"16200 5400\" draw:enhanced-path=\"M 0 $1 L $0 $1 $0 0 21600 10800 $0 21600 $0 ?f1 0 ?f1 Z N\"").Replace("/></draw:custom-shape>", "><draw:equation draw:name=\"f1\" draw:formula=\"21600-$1\"/></draw:enhanced-geometry></draw:custom-shape>", StringComparison.Ordinal) +
                        Custom("d", "lines", "non-primitive", 9, 8, 4, 3, "draw:enhanced-path=\"M 0 21600 C 5000 0 9000 0 10800 10800 L 21600 3000 21600 21600 Z N\"") +
                        "<draw:connector draw:style-name=\"wire\" draw:type=\"line\" svg:x1=\"8cm\" svg:y1=\"3.5cm\" svg:x2=\"18cm\" svg:y2=\"3.5cm\" draw:start-shape=\"a\" draw:end-shape=\"b\"/>" +
                        "<draw:connector draw:style-name=\"dashed\" svg:x1=\"21cm\" svg:y1=\"5cm\" svg:x2=\"13cm\" svg:y2=\"9.5cm\" svg:d=\"M21000 5000v2250h-8000v2250\" svg:viewBox=\"0 0 8001 4501\" draw:start-shape=\"b\"/>" +
                        "<draw:line draw:style-name=\"dashed\" svg:x1=\"2cm\" svg:y1=\"13cm\" svg:x2=\"12cm\" svg:y2=\"12cm\"/>" +
                        "<draw:rect draw:style-name=\"teal\" draw:corner-radius=\"0.5cm\" svg:width=\"3cm\" svg:height=\"2cm\" draw:transform=\"rotate (-0.5236) translate (15cm 9cm)\"/>" +
                        "<draw:g><draw:polygon draw:style-name=\"amber\" svg:x=\"18cm\" svg:y=\"9cm\" svg:width=\"3cm\" svg:height=\"3cm\" svg:viewBox=\"0 0 300 300\" draw:points=\"0,300 150,0 300,300\"/><draw:ellipse draw:style-name=\"teal\" svg:x=\"21.5cm\" svg:y=\"9cm\" svg:width=\"3cm\" svg:height=\"3cm\"/></draw:g>" +
                        "<draw:frame draw:name=\"Harbour photo\" draw:style-name=\"photo\" svg:x=\"9cm\" svg:y=\"5.6cm\" svg:width=\"3cm\" svg:height=\"2cm\"><draw:image xlink:href=\"Pictures/photo.png\"/><svg:desc>Two buoys</svg:desc></draw:frame>") +
                    Page("Numbers", Placeholder("title", "<text:p>Numbers</text:p>") +
                                    "<draw:frame svg:x=\"2cm\" svg:y=\"4cm\" svg:width=\"8cm\" svg:height=\"3.6cm\"><table:table><table:table-column table:style-name=\"co\" table:number-columns-repeated=\"2\"/>" +
                                    "<table:table-row table:style-name=\"ro\"><table:table-cell table:style-name=\"head\" table:number-columns-spanned=\"2\"><text:p>Berths</text:p></table:table-cell><table:covered-table-cell/></table:table-row>" +
                                    "<table:table-row table:style-name=\"ro\"><table:table-cell table:style-name=\"cell\"><text:p>East</text:p></table:table-cell><table:table-cell table:style-name=\"cell\"><text:p>12</text:p></table:table-cell></table:table-row>" +
                                    "<table:table-row table:style-name=\"ro\"><table:table-cell table:style-name=\"cell\"><text:p>West</text:p></table:table-cell><table:table-cell table:style-name=\"cell\"><text:p>9</text:p></table:table-cell></table:table-row></table:table></draw:frame>" +
                                    "<draw:frame svg:x=\"12cm\" svg:y=\"4cm\" svg:width=\"14cm\" svg:height=\"9cm\"><draw:object xlink:href=\"./Object 1\"/></draw:frame>") +
                    Page("Spare", Placeholder("title", "<text:p>Not shown</text:p>"), "dpHidden") +
                    Page("page6", "<draw:frame draw:style-name=\"wire\" svg:x=\"4cm\" svg:y=\"6cm\" svg:width=\"20cm\" svg:height=\"3cm\"><draw:text-box><text:p text:style-name=\"white\">Thank you</text:p></draw:text-box></draw:frame>", "dpOwn"),
        };
        deck.Parts["Pictures/photo.png"] = SlideDeckBuilder.TestPicture();
        deck.Parts["Object 1/content.xml"] = Encoding.UTF8.GetBytes(OdfChartBuilder.Columns());
        return deck;
    }

    // ───────────────────────── Helpers ─────────────────────────

    private string Save(OdpBuilder builder) => builder.Save(Path.Combine(fx.NewFolder(), "deck.odp"));

    private static SlideDeck ReadOdp(string path, bool editable = false) => OdfDrawReader.Read(path, cancellationToken: Token, editable: editable);

    private static SlideDeck ReadPptx(string path) => PptxSlideReader.Read(path, cancellationToken: Token);

    /// <summary>Writes a deck, validates the package and returns its path.</summary>
    private string Write(SlideDeck deck, string format = "pptx")
    {
        var path = Path.Combine(fx.NewFolder(), "deck." + format);
        PptxDeckWriter.Write(deck, path, format, cancellationToken: Token);
        PptxWriterTests.Valid(path);
        return path;
    }

    private static XElement Part(string pptx, string name)
    {
        using var zip = ZipFile.OpenRead(pptx);
        using var stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream).Root!;
    }

    private static List<string> Names(string pptx, string folder)
    {
        using var zip = ZipFile.OpenRead(pptx);
        return [.. zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith(folder, StringComparison.Ordinal) && !n.Contains("/_rels/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    /// <summary>The leaves with their boxes on the slide (groups' child spaces mapped, their turns left aside).</summary>
    private static List<(SlideElement Element, SKRect Box)> Placed(IEnumerable<SlideElement> elements, SKMatrix parent)
    {
        var result = new List<(SlideElement, SKRect)>();
        foreach (var element in elements)
        {
            if (element is not SlideGroup group)
            {
                result.Add((element, parent.MapRect(element.Bounds)));
                continue;
            }
            var (box, child) = (group.Bounds, group.ChildBounds);
            result.AddRange(Placed(group.Children, parent.PreConcat(SKMatrix.CreateTranslation(box.Left, box.Top))
                .PreConcat(SKMatrix.CreateScale(child.Width > 0 ? box.Width / child.Width : 1, child.Height > 0 ? box.Height / child.Height : 1))
                .PreConcat(SKMatrix.CreateTranslation(-child.Left, -child.Top))));
        }
        return result;
    }

    private static List<SlideShape> Shapes(Slide slide) => [.. Placed(slide.Elements, SKMatrix.Identity).Select(p => p.Element).OfType<SlideShape>()];

    private static string Words(SlideTextFrame? frame) =>
        frame is null ? "" : string.Join("\n", frame.Paragraphs.Select(p => string.Concat(HDocumentWalker.InlinesOf(p.Inlines).Select(i => i switch
        {
            HText t => t.Text,
            HTab => "\t",
            HLineBreak => "/",
            _ => "",
        }))));

    /// <summary>The share of pixels of two slides whose colour differs by more than <paramref name="tolerance"/> in a channel.</summary>
    private static double Differs(SlideDeck first, SlideDeck second, int slide, int tolerance = 48)
    {
        using var a = SlideOutput.ToBitmaps(first, 48, [slide], Token).Single();
        using var b = SlideOutput.ToBitmaps(second, 48, [slide], Token).Single();
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        var differ = 0;
        for (var y = 0; y < a.Height; y++)
        {
            for (var x = 0; x < a.Width; x++)
            {
                var (p, q) = (a.GetPixel(x, y), b.GetPixel(x, y));
                if (Math.Abs(p.Red - q.Red) > tolerance || Math.Abs(p.Green - q.Green) > tolerance || Math.Abs(p.Blue - q.Blue) > tolerance)
                    differ++;
            }
        }
        return differ / (double)(a.Width * a.Height);
    }

    /// <summary>Both decks have the same elements in the same places with the same words, and look alike.</summary>
    private static void Same(SlideDeck expected, SlideDeck actual, double share = 0.01)
    {
        Assert.Equal(expected.Width, actual.Width, 0.05f);
        Assert.Equal(expected.Height, actual.Height, 0.05f);
        Assert.Equal(expected.Slides.Count, actual.Slides.Count);
        for (var s = 0; s < expected.Slides.Count; s++)
        {
            var before = Placed(expected.Slides[s].Elements, SKMatrix.Identity);
            var after = Placed(actual.Slides[s].Elements, SKMatrix.Identity);
            Assert.True(before.Count == after.Count, $"slide {s + 1} has {after.Count} elements, not {before.Count}");
            foreach (var ((a, boxA), (b, boxB)) in before.Zip(after))
            {
                Assert.Equal(a.GetType(), b.GetType());
                // An elbow turned a quarter has its sides swapped about the same centre.
                Assert.Equal(boxA.MidX, boxB.MidX, 0.5f);
                Assert.Equal(boxA.MidY, boxB.MidY, 0.5f);
                if (Math.Abs(b.Rotation - a.Rotation) < 1)
                {
                    Assert.Equal(boxA.Width, boxB.Width, 0.5f);
                    Assert.Equal(boxA.Height, boxB.Height, 0.5f);
                }
                if (a is SlideShape shape)
                {
                    var other = (SlideShape)b;
                    Assert.Equal(Words(shape.Text), Words(other.Text));
                    Assert.Equal(shape.Fill?.GetType(), other.Fill?.GetType());
                    Assert.Equal(shape.Line is null, other.Line is null);
                    Assert.Equal(shape.Effects?.Shadow is null, other.Effects?.Shadow is null);
                    Assert.Equal(shape.Chart is null, other.Chart is null);
                }
            }
            // A chart's text that names no font is in the theme's, which the deck's own text decides here.
            var differs = Differs(expected, actual, s);
            Assert.True(differs < (before.Any(e => e.Element is SlideShape { Chart: not null }) ? 0.03 : share), $"slide {s + 1}: {differs:P2} of the pixels differ");
        }
    }

    // ───────────────────────── Round trips ─────────────────────────

    [Fact]
    public void A_presentation_read_back_from_its_pptx_has_the_same_shapes_text_and_picture()
    {
        var odp = Save(Deck());
        var pptx = Write(ReadOdp(odp, editable: true));
        Same(ReadOdp(odp), ReadPptx(pptx));
    }

    [Fact]
    public void A_deck_goes_to_odp_and_back_to_pptx()
    {
        var first = OdpWriterTests.Sample().Save(Path.Combine(fx.NewFolder(), "first.pptx"));
        var odp = Path.Combine(fx.NewFolder(), "middle.odp");
        OdpWriter.Write(ReadPptx(first), odp, cancellationToken: Token);
        var last = Write(ReadOdp(odp, editable: true));
        Same(ReadPptx(first), ReadPptx(last));
        // The bar every slide starts with is the master's again.
        Assert.Single(Part(last, "ppt/slideMasters/slideMaster1.xml").Descendants(P + "sp"), s => !s.Descendants(P + "ph").Any());
    }

    [Fact]
    public void A_presentation_goes_to_pptx_and_back_to_odp()
    {
        var odp = Save(Deck());
        var pptx = Write(ReadOdp(odp, editable: true));
        var back = Path.Combine(fx.NewFolder(), "back.odp");
        OdpWriter.Write(PptxSlideReader.Read(pptx, cancellationToken: Token, editable: true), back, cancellationToken: Token);
        Same(ReadOdp(odp), ReadOdp(back));
    }

    [Fact]
    public void A_deck_read_for_drawing_is_written_with_its_shapes_on_the_slides()
    {
        var deck = ReadPptx(OdpWriterTests.Sample().Save(Path.Combine(fx.NewFolder(), "deck.pptx")));
        Same(deck, ReadPptx(Write(deck)));
    }

    // ───────────────────────── Masters, layouts, slides ─────────────────────────

    [Fact]
    public void Placeholders_say_only_what_is_different_from_their_master()
    {
        var pptx = Write(ReadOdp(Save(Deck()), editable: true));

        var master = Part(pptx, "ppt/slideMasters/slideMaster1.xml");
        Assert.Equal(["title", "body", "ftr", "sldNum"], master.Descendants(P + "ph").Select(p => (string?)p.Attribute("type")));
        var title = master.Element(P + "txStyles")!.Element(P + "titleStyle")!.Element(A + "lvl1pPr")!;
        Assert.Equal("ctr", (string?)title.Attribute("algn"));
        Assert.Equal("4000", (string?)title.Element(A + "defRPr")!.Attribute("sz"));
        Assert.Equal("1F3864", (string?)title.Descendants(A + "srgbClr").Single().Attribute("val"));
        var body = master.Element(P + "txStyles")!.Element(P + "bodyStyle")!;
        Assert.Equal(9, body.Elements().Count());
        Assert.Equal(["•", "–"], body.Elements().Take(2).Select(l => (string?)l.Element(A + "buChar")!.Attribute("char")));
        Assert.Equal("2000", (string?)body.Element(A + "lvl2pPr")!.Element(A + "defRPr")!.Attribute("sz"));
        Assert.Equal("FAFAF5", (string?)master.Descendants(P + "bg").Descendants(A + "srgbClr").Single().Attribute("val"));

        // The fonts most text and the titles are in are the theme's.
        var fonts = Part(pptx, "ppt/theme/theme1.xml").Descendants(A + "fontScheme").Single();
        Assert.Equal("Georgia", (string?)fonts.Element(A + "majorFont")!.Element(A + "latin")!.Attribute("typeface"));
        Assert.Equal("Arial", (string?)fonts.Element(A + "minorFont")!.Element(A + "latin")!.Attribute("typeface"));

        // The layouts the slides need, by PowerPoint's names.
        var layouts = Names(pptx, "ppt/slideLayouts/").Select(n => (string?)Part(pptx, n).Element(P + "cSld")!.Attribute("name")).ToList();
        Assert.Equal(["Title Slide", "Title and Content", "Blank", "Title Only"], layouts);

        // A title in its place in the master's look is its text; the list slide's level 2 only says its level.
        var agenda = Part(pptx, "ppt/slides/slide2.xml");
        XElement Holder(string? type) => agenda.Descendants(P + "sp").Single(s => (string?)s.Descendants(P + "ph").Single().Attribute("type") == type);
        var heading = Holder("title");
        Assert.Empty(heading.Element(P + "spPr")!.Elements());
        Assert.Empty(heading.Descendants(A + "rPr"));
        Assert.Empty(heading.Descendants(A + "pPr"));
        var paragraphs = Holder(null).Descendants(A + "p").ToList();
        Assert.Null(paragraphs[0].Element(A + "pPr"));
        var deeper = paragraphs[1].Element(A + "pPr")!;
        Assert.Equal(["lvl"], deeper.Attributes().Select(a => a.Name.LocalName));
        Assert.Empty(deeper.Elements());
        Assert.Null(agenda.Descendants(P + "bg").FirstOrDefault());
    }

    [Fact]
    public void Slides_keep_their_names_notes_fields_and_whether_they_show()
    {
        var pptx = Write(ReadOdp(Save(Deck()), editable: true));
        Assert.Equal(6, Names(pptx, "ppt/slides/").Count);
        Assert.Equal(["Cover", "Agenda", "Quay", "Numbers", "Spare", null],
            Enumerable.Range(1, 6).Select(i => (string?)Part(pptx, $"ppt/slides/slide{i}.xml").Element(P + "cSld")!.Attribute("name")));

        // The hidden slide is there, hidden; the last one goes without the master's shapes on its own background.
        Assert.Equal("0", (string?)Part(pptx, "ppt/slides/slide5.xml").Attribute("show"));
        var last = Part(pptx, "ppt/slides/slide6.xml");
        Assert.Equal("0", (string?)last.Attribute("showMasterSp"));
        Assert.Equal("263238", (string?)last.Descendants(P + "bg").Descendants(A + "srgbClr").Single().Attribute("val"));

        var agenda = Part(pptx, "ppt/slides/slide2.xml");
        Assert.Equal("slidenum", (string?)agenda.Descendants(A + "fld").Single().Attribute("type"));
        Assert.Contains(agenda.Descendants(P + "sp"), s => (string?)s.Descendants(P + "ph").FirstOrDefault()?.Attribute("type") == "ftr" && s.Value == "Harbour office");
        Assert.Equal(["Welcome everyone", "Then the cargo"], PptxSlideReader.Read(pptx, cancellationToken: Token, editable: true).Slides[1].Notes);
        Assert.Equal("Harbour report", OfTitle(pptx));

        static string? OfTitle(string file) => Part(file, "docProps/core.xml").Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value;
    }

    [Fact]
    public void Lists_become_bullets_and_numbers_and_links_only_lead_where_they_may()
    {
        var pptx = Write(ReadOdp(Save(Deck()), editable: true));
        var agenda = Part(pptx, "ppt/slides/slide2.xml");
        var numbers = agenda.Descendants(A + "buAutoNum").ToList();
        Assert.Equal(["arabicPeriod", "arabicPeriod", "arabicPeriod"], numbers.Select(n => (string?)n.Attribute("type")));
        Assert.Equal([null, null, "7"], numbers.Select(n => (string?)n.Attribute("startAt")));

        var links = agenda.Descendants(A + "hlinkClick").ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal("ppaction://hlinksldjump", (string?)links[1].Attribute("action"));
        using var zip = ZipFile.OpenRead(pptx);
        var targets = zip.Entries.Where(e => e.FullName.EndsWith(".rels", StringComparison.Ordinal)).SelectMany(e =>
        {
            using var stream = e.Open();
            return XDocument.Load(stream).Root!.Elements().Where(r => (string?)r.Attribute("TargetMode") == "External").Select(r => (string?)r.Attribute("Target")).ToList();
        }).ToList();
        Assert.Equal(["https://example.com/berths?a=1&b=2"], targets);
        Assert.Contains("nothing", agenda.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pptx", "presentation.main+xml")]
    [InlineData("ppsx", "slideshow.main+xml")]
    [InlineData("potx", "template.main+xml")]
    [InlineData("pptm", "presentation.macroEnabled.main+xml")]
    public void A_slide_show_and_a_template_are_the_same_package_by_their_type(string format, string type)
    {
        var path = Write(ReadOdp(Save(Deck()), editable: true), format);
        using var zip = ZipFile.OpenRead(path);
        using var stream = zip.GetEntry("[Content_Types].xml")!.Open();
        Assert.EndsWith(type, (string)XDocument.Load(stream).Root!.Elements().Single(e => (string?)e.Attribute("PartName") == "/ppt/presentation.xml").Attribute("ContentType")!);
        Assert.Equal(5, ReadPptx(path).Slides.Count);
    }

    // ───────────────────────── Shapes ─────────────────────────

    [Fact]
    public void Shapes_are_presets_where_they_draw_the_same_and_connectors_join_them()
    {
        var pptx = Write(ReadOdp(Save(Deck()), editable: true));
        var quay = Part(pptx, "ppt/slides/slide3.xml");
        XElement Named(string text) => quay.Descendants(P + "sp").Single(s => s.Value == text);
        var crane = Named("Crane").Descendants(A + "prstGeom").Single();
        Assert.Equal(("roundRect", "val 16667"), ((string?)crane.Attribute("prst"), (string?)crane.Descendants(A + "gd").Single().Attribute("fmla")));
        Assert.Equal("ellipse", (string?)Named("Ship").Descendants(A + "prstGeom").Single().Attribute("prst"));
        var arrow = quay.Descendants(A + "prstGeom").Single(g => (string?)g.Attribute("prst") == "rightArrow");
        Assert.Equal([50000, 50000], arrow.Descendants(A + "gd").Select(g => double.Parse(((string)g.Attribute("fmla")!)[4..], System.Globalization.CultureInfo.InvariantCulture)), (a, b) => Math.Abs(a - b) < 20);
        Assert.Equal("roundRect", (string?)quay.Descendants(P + "sp").Single(s => (string?)s.Descendants(A + "xfrm").FirstOrDefault()?.Attribute("rot") is not null).Descendants(A + "prstGeom").Single().Attribute("prst"));

        var connectors = quay.Descendants(P + "cxnSp").ToList();
        Assert.Equal(["straightConnector1", "bentConnector3", "line"], connectors.Select(c => (string?)c.Descendants(A + "prstGeom").Single().Attribute("prst")));
        string Id(string text) => (string)Named(text).Descendants(P + "cNvPr").Single().Attribute("id")!;
        // From the crane's right side to the ship's left; the elbow from the ship's bottom.
        var end = connectors[0].Descendants(A + "endCxn").Single();
        Assert.Equal((Id("Ship"), "2"), ((string?)end.Attribute("id"), (string?)end.Attribute("idx")));
        Assert.Equal((Id("Crane"), "3"), ((string?)connectors[0].Descendants(A + "stCxn").Single().Attribute("id"), (string?)connectors[0].Descendants(A + "stCxn").Single().Attribute("idx")));
        var start = connectors[1].Descendants(A + "stCxn").Single();
        Assert.Equal((Id("Ship"), "4"), ((string?)start.Attribute("id"), (string?)start.Attribute("idx")));

        var photo = quay.Descendants(P + "pic").Single();
        Assert.Equal(("Harbour photo", "Two buoys"), ((string?)photo.Descendants(P + "cNvPr").Single().Attribute("name"), (string?)photo.Descendants(P + "cNvPr").Single().Attribute("descr")));
        // 320 × 200 pixels at 96 dpi are 8.47 × 5.29 cm: 1.27 cm off the left is 15 %, 2.54 cm off the right 30 %.
        var crop = photo.Descendants(A + "srcRect").Single();
        Assert.Equal(("15000", "0", "30000", "0"), ((string?)crop.Attribute("l"), (string?)crop.Attribute("t"), (string?)crop.Attribute("r"), (string?)crop.Attribute("b")));
    }

    [Fact]
    public void Pictures_keep_their_mirroring_and_colours()
    {
        var deck = new OdpBuilder
        {
            ContentStyles = OdpBuilder.GraphicStyle("p", "draw:fill=\"none\" draw:stroke=\"none\" style:mirror=\"horizontal\" draw:image-opacity=\"50%\" draw:color-mode=\"greyscale\" draw:luminance=\"20%\" draw:contrast=\"-10%\" fo:clip=\"rect(0cm, 0cm, 0cm, 0cm)\""),
            Pages = OdpBuilder.Page("<draw:frame draw:style-name=\"p\" svg:x=\"2cm\" svg:y=\"2cm\" svg:width=\"8cm\" svg:height=\"5cm\"><draw:image xlink:href=\"Pictures/a.png\"/></draw:frame>"),
        };
        deck.Parts["Pictures/a.png"] = SlideDeckBuilder.TestPicture();
        var odp = Save(deck);
        foreach (var read in new[] { ReadOdp(odp), ReadPptx(Write(ReadOdp(odp, editable: true))) })
        {
            var picture = Assert.Single(Shapes(read.Slides[0]));
            Assert.Equal((true, false, true), (picture.FlipHorizontal, picture.FlipVertical, picture.IsPicture));
            var fill = Assert.IsType<PictureFill>(picture.Fill);
            Assert.Equal(new PictureEffects(0.5f, Grayscale: true, Brightness: 0.2f, Contrast: -0.1f), fill.Effects);
            Assert.Equal(SKRect.Empty, fill.Crop);
        }
    }

    [Theory]
    [InlineData("round-rectangle", "3600", "roundRect")]
    [InlineData("isosceles-triangle", "5400", "triangle")]
    [InlineData("parallelogram", "5400", "parallelogram")]
    [InlineData("hexagon", "5400", "hexagon")]
    [InlineData("cross", "5400", "plus")]
    [InlineData("left-arrow", "5400 5400", "leftArrow")]
    [InlineData("up-arrow", "5400 5400", "upArrow")]
    [InlineData("down-arrow", "16200 5400", "downArrow")]
    [InlineData("chevron", "16200", "chevron")]
    [InlineData("ooxml-star5", "", "star5")]
    [InlineData("flowchart-decision", "", "flowChartDecision")]
    public void Types_of_shapes_are_presets_with_their_modifiers(string type, string modifiers, string preset)
    {
        var candidate = OdfPresets.Candidate(type, [.. modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(m => double.Parse(m, System.Globalization.CultureInfo.InvariantCulture))], 200, 120)!;
        Assert.Equal(preset, candidate.Name);
        // The preset draws what it draws, and nothing else does.
        var paths = PresetMatch.Evaluate(candidate, 200, 120)!.Paths;
        Assert.NotNull(PresetMatch.Of(candidate, paths, 200, 120));
        Assert.Null(PresetMatch.Of(new SlidePreset(preset == "heart" ? "sun" : "heart"), paths, 200, 120));
    }

    [Fact]
    public void Fills_lines_effects_and_depth_come_back_as_the_model_has_them()
    {
        var deck = new SlideDeck { Width = 500, Height = 300 };
        var slide = new Slide { Background = new GradientFill([new(0, SKColors.White), new(1, SKColors.Beige)], GradientShape.Rectangle, 0, false, new SKRect(0.5f, 0.5f, 0.5f, 0.5f)) };
        deck.Slides.Add(slide);
        SlideShape Box(float x, SlideFill? fill, SlideLine? line = null)
        {
            var path = new SKPath();
            path.AddRect(new SKRect(0, 0, 80, 80));
            var shape = new SlideShape { Bounds = SKRect.Create(x, 20, 80, 80), Paths = [new SlidePath(path)], Fill = fill, Line = line };
            slide.Elements.Add(shape);
            return shape;
        }
        Box(10, new SolidFill(new SKColor(0x10, 0x20, 0x30, 0x80))).Effects = new SlideEffects { Shadow = new SlideShadow(new SKColor(0, 0, 0, 0x66), 4, 3, 4), SoftEdge = 2 };
        Box(100, new GradientFill([new(0, SKColors.Red), new(0.4f, SKColors.Yellow), new(1, SKColors.Blue)], GradientShape.Linear, 30, false, SKRect.Empty)).Effects =
            new SlideEffects { Glow = new SlideGlow(new SKColor(0xFF, 0, 0, 0x80), 6), Reflection = new SlideReflection(0.5f, 0, 0.4f, 2, 1) };
        Box(190, new PatternFill("dnDiag", SKColors.Black, SKColors.Yellow),
            new SlideLine(new SolidFill(SKColors.Green), 4, [3, 1], SKStrokeCap.Round, SKStrokeJoin.Miter, Compound: LineCompound.Double));
        Box(280, new SolidFill(SKColors.Teal)).ThreeD = new SlideThreeD(20, -30, 0, 12, SKColors.Navy);
        Box(370, new SolidFill(SKColors.Teal), new SlideLine(new SolidFill(SKColors.Black), 2, [2, 1, 5, 1])).ThreeD = new SlideThreeD(0, 0, 0, 36, null, false, 0.5f, 45);

        var back = ReadPptx(Write(deck)).Slides[0];
        Assert.Equal(GradientShape.Rectangle, Assert.IsType<GradientFill>(back.Background).Shape);
        var shapes = Shapes(back);
        Assert.Equal(new SKColor(0x10, 0x20, 0x30, 0x80), Assert.IsType<SolidFill>(shapes[0].Fill).Color);
        var shadow = shapes[0].Effects!.Shadow!;
        Assert.Equal((4f, 3f, 4f, 0x66), (shadow.Blur, MathF.Round(shadow.OffsetX, 1), MathF.Round(shadow.OffsetY, 1), shadow.Color.Alpha));
        Assert.Equal(2, shapes[0].Effects!.SoftEdge);
        var gradient = Assert.IsType<GradientFill>(shapes[1].Fill);
        Assert.Equal((30f, 3), (gradient.Angle, gradient.Stops.Count));
        Assert.Equal((6f, 0.4f), (shapes[1].Effects!.Glow!.Radius, shapes[1].Effects!.Reflection!.EndPosition));
        Assert.Equal("dnDiag", Assert.IsType<PatternFill>(shapes[2].Fill).Preset);
        Assert.Equal((4f, SKStrokeCap.Round, SKStrokeJoin.Miter, LineCompound.Double), (shapes[2].Line!.Width, shapes[2].Line!.Cap, shapes[2].Line!.Join, shapes[2].Line!.Compound));
        Assert.Equal([3, 1], shapes[2].Line!.Dash);
        // A scene names a light rig; PowerPoint's own default is written where the model has none.
        Assert.Equal("threePt", shapes[3].ThreeD!.Light!.Rig);
        Assert.Equal(new SlideThreeD(20, -30, 0, 12, SKColors.Navy), shapes[3].ThreeD! with { Light = null });
        Assert.Equal((36f, 0.5f, 45f), (shapes[4].ThreeD!.Depth, shapes[4].ThreeD!.SkewAmount, shapes[4].ThreeD!.SkewAngle));
        Assert.Equal([2, 1, 5, 1], shapes[4].Line!.Dash);
    }

    [Fact]
    public void Merged_cells_and_a_table_in_a_group_are_written_as_powerpoint_has_them()
    {
        var table = new SlideTable { Bounds = SKRect.Create(10, 10, 90, 60), Columns = [30, 30, 30] };
        for (var r = 0; r < 3; r++)
        {
            var row = new SlideTableRow { Height = 20 };
            for (var c = 0; c < 3; c++)
                row.Cells.Add(new SlideTableCell { Covered = r is 0 or 1 && c is 0 or 1 && (r, c) != (0, 0), Fill = new SolidFill(SKColors.LightBlue) });
            table.Rows.Add(row);
        }
        (table.Rows[0].Cells[0].RowSpan, table.Rows[0].Cells[0].ColumnSpan) = (2, 2);
        var group = new SlideGroup { Bounds = SKRect.Create(100, 100, 200, 200), ChildBounds = SKRect.Create(0, 0, 100, 100) };
        group.Children.Add(table);
        var deck = new SlideDeck { Width = 500, Height = 400 };
        deck.Slides.Add(new Slide());
        deck.Slides[0].Elements.Add(group);

        var pptx = Write(deck);
        var frame = Assert.Single(Part(pptx, "ppt/slides/slide1.xml").Element(P + "cSld")!.Element(P + "spTree")!.Elements(P + "graphicFrame"));
        var cells = frame.Descendants(A + "tc").Select(c => string.Join(' ', c.Attributes().Select(a => $"{a.Name.LocalName}={a.Value}"))).ToList();
        Assert.Equal(["rowSpan=2 gridSpan=2", "rowSpan=2 hMerge=1", "", "gridSpan=2 vMerge=1", "hMerge=1 vMerge=1", "", "", "", ""], cells);
        // Doubled with its group: from 120, 120, 180 × 120.
        var back = Assert.IsType<SlideTable>(Assert.Single(ReadPptx(pptx).Slides[0].Elements));
        Assert.Equal(SKRect.Create(120, 120, 180, 120), back.Bounds);
        Assert.Equal((2, 2), (back.Rows[0].Cells[0].RowSpan, back.Rows[0].Cells[0].ColumnSpan));
        Assert.Equal([60, 60, 60], back.Columns);
    }

    // ───────────────────────── Charts and equations ─────────────────────────

    public static TheoryData<string> Charts() => new("chart:bar", "chart:line", "chart:area", "chart:circle", "chart:ring", "chart:radar", "chart:scatter", "stacked", "3d", "combo");

    [Theory]
    [MemberData(nameof(Charts))]
    public void Charts_are_chart_parts_with_their_workbook(string kind)
    {
        var content = kind switch
        {
            "stacked" => OdfChartBuilder.Columns(plotProps: "chart:percentage=\"true\" chart:vertical=\"true\""),
            "3d" => OdfChartBuilder.Columns(plotProps: "chart:three-dimensional=\"true\""),
            "combo" => OdfChartBuilder.Columns(seriesExtra: [("", ""), ("", ""), ("chart:class=\"chart:line\" chart:attached-axis=\"secondary-y\"", "")]),
            "chart:circle" or "chart:ring" => OdfChartBuilder.Columns(kind, series: 1),
            _ => OdfChartBuilder.Columns(kind),
        };
        var chart = OdfChartReader.Read(XDocument.Parse(content).Root).Chart!;
        var deck = new SlideDeck { Width = 600, Height = 400 };
        deck.Slides.Add(new Slide());
        deck.Slides[0].Elements.Add(new SlideShape { Bounds = SKRect.Create(50, 50, 480, 300), IsPicture = true, Chart = chart, Fill = new PictureFill(new SlideImage(() => []), SKRect.Empty, SKRect.Empty) });

        var pptx = Write(deck);
        var back = Assert.Single(Shapes(ReadPptx(pptx).Slides[0])).Chart!;
        Assert.Equal(chart.Plots.Select(p => (p.Kind, p.Grouping, p.Horizontal, p.ThreeD)), back.Plots.Select(p => (p.Kind, p.Grouping, p.Horizontal, p.ThreeD)));
        Assert.Equal(chart.Plots.SelectMany(p => p.Series).Select(s => s.Name), back.Plots.SelectMany(p => p.Series).Select(s => s.Name));
        Assert.Equal(chart.Plots.SelectMany(p => p.Series).SelectMany(s => s.Values), back.Plots.SelectMany(p => p.Series).SelectMany(s => s.Values));
        Assert.Equal(chart.Title?.Lines, back.Title?.Lines);
        Assert.Equal(chart.Legend?.Position, back.Legend?.Position);

        // The workbook holds the same numbers, where the chart's formulas say they are.
        var workbook = Path.Combine(fx.NewFolder(), "data.xlsx");
        using (var zip = ZipFile.OpenRead(pptx))
            zip.GetEntry("ppt/embeddings/Microsoft_Excel_Sheet1.xlsx")!.ExtractToFile(workbook);
        var sheet = Assert.Single(XlsxReader.Read(workbook).Sheets);
        var series = Part(pptx, "ppt/charts/chart1.xml").Descendants(C + "ser").First();
        var values = series.Element(C + "val") ?? series.Element(C + "yVal")!;
        var range = CellRange.Parse(values.Descendants(C + "f").Single().Value.Split('!')[1])!.Value;
        Assert.Equal(chart.Plots[0].Series[0].Values, Enumerable.Range(range.Top, range.Bottom - range.Top + 1).Select(r => sheet.Rows[r][range.Left].Value));
        // A chart of the same kind drawn alike; a pie or ring goes round the other way in Office.
        if (kind is not ("chart:circle" or "chart:ring"))
        {
            var differs = Differs(deck, ReadPptx(pptx), 0);
            Assert.True(differs < 0.03, $"{kind}: {differs:P2} of the pixels differ");
        }
    }

    [Fact]
    public void An_equation_is_office_math_with_a_picture_for_others()
    {
        const string MathMl = "<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mfrac><mi>a</mi><mi>b</mi></mfrac></math>";
        var deck = new OdpBuilder { Pages = OdpBuilder.Page("<draw:frame svg:x=\"2cm\" svg:y=\"2cm\" svg:width=\"5cm\" svg:height=\"3cm\"><draw:object xlink:href=\"./Object 1\"/></draw:frame>") };
        deck.Parts["Object 1/content.xml"] = Encoding.UTF8.GetBytes(MathMl);
        var pptx = Write(ReadOdp(Save(deck), editable: true));

        var alternate = Part(pptx, "ppt/slides/slide1.xml").Descendants().Single(e => e.Name.LocalName == "AlternateContent");
        Assert.Contains(alternate.Descendants(), e => e.Name.LocalName == "oMath");
        Assert.Single(alternate.Elements().Single(e => e.Name.LocalName == "Fallback").Descendants(A + "blip"));
        Assert.Contains(Shapes(ReadPptx(pptx).Slides[0]).Single().Text!.Paragraphs.SelectMany(p => p.Inlines), i => i is HEquation);
    }

    // ───────────────────────── Routes and notes ─────────────────────────

    [Fact]
    public void Presentations_reach_powerpoints_formats_through_the_writer()
    {
        var planner = fx.Catalog.CreatePlanner(fx.Converters.Select(c => c.Id).ToArray());
        foreach (var from in new[] { "odp", "otp", "fodp", "sxi" })
        {
            foreach (var to in new[] { "pptx", "ppsx", "potx", "pptm", "ppsm", "potm" })
                Assert.Equal("pptx-writer", Assert.Single(planner.Plan(from, to)!.Steps).Converter.Id);
        }
        var edges = fx.Converters.OfType<PptxWriterConverter>().Single().Edges.Where(e => OdfDrawReader.Presentations.Contains(e.From)).ToList();
        Assert.Equal(24, edges.Count);
        Assert.All(edges, e => Assert.True(e is { DirectOnly: true, Checked: true }));

        // Something left out sends a deck to LibreOffice only where it is: without it the next route leads through Word.
        var controls = Save(new OdpBuilder { Pages = OdpBuilder.Page("<draw:control svg:x=\"1cm\" svg:y=\"1cm\" svg:width=\"3cm\" svg:height=\"1cm\"/>") });
        Assert.Equal("form controls", new PptxWriterConverter(() => true).FirstUnsupported(controls, "odp"));
        Assert.Null(new PptxWriterConverter(() => false).FirstUnsupported(controls, "odp"));
    }

    [Theory]
    [InlineData("odp", "pptx")]
    [InlineData("fodp", "ppsx")]
    public async Task A_presentation_converts_without_libreoffice(string from, string to)
    {
        var deck = from == "fodp" ? OdfDrawTests.TextDeck() : Deck();
        var source = Path.Combine(fx.NewFolder(), "talk." + from);
        _ = from == "fodp" ? deck.SaveFlat(source) : deck.Save(source);
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = to });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        PptxWriterTests.Valid(job.Outputs.Single());
        Assert.Equal(from == "fodp" ? 1 : 6, Names(job.Outputs.Single(), "ppt/slides/").Count);
        Assert.Null(job.Files.Single().LeftOut);
    }

    [Fact]
    public async Task What_is_left_out_is_said_with_the_file()
    {
        const string Anim = "xmlns:anim=\"urn:oasis:names:tc:opendocument:xmlns:animation:1.0\"";
        var deck = new OdpBuilder { Pages = OdpBuilder.Page($"<draw:frame svg:x=\"1cm\" svg:y=\"1cm\" svg:width=\"9cm\" svg:height=\"2cm\"><draw:text-box><text:p>Text</text:p></draw:text-box></draw:frame><anim:par {Anim}><anim:set/></anim:par>") };
        foreach (var libreOffice in new[] { false, true })
        {
            var job = await fx.ConvertAsync([Save(deck)], new Preset { TargetFormat = "pptx" }, new ConverterCatalog([new PptxWriterConverter(() => libreOffice)]));
            Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
            var notice = job.Files.Single().LeftOut!;
            Assert.Equal(libreOffice ? "notice.renderer_left_out" : "notice.renderer_left_out_libreoffice", notice.Key);
            Assert.Equal([new LeftOutPart("notice.renderer_left_out.animations", 0)], notice.Parts);
        }
    }

    [Fact]
    public async Task A_staroffice_presentation_converts()
    {
        var source = Path.Combine(fx.NewFolder(), "garden.sxi");
        File.WriteAllBytes(source, StarOfficeBuilder.Slide(presentation: true));
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = "pptx" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        PptxWriterTests.Valid(job.Outputs.Single());
        Same(ReadOdp(source), ReadPptx(job.Outputs.Single()));
    }

    [Fact]
    public void Animations_transitions_and_videos_are_named()
    {
        const string Anim = "xmlns:anim=\"urn:oasis:names:tc:opendocument:xmlns:animation:1.0\" xmlns:smil=\"urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0\"";
        string Check(OdpBuilder deck, bool editable = true) => OdfDrawReader.FirstUnsupported(Save(deck), Token, editable) ?? "";
        const string Text = "<draw:frame svg:x=\"1cm\" svg:y=\"1cm\" svg:width=\"9cm\" svg:height=\"2cm\"><draw:text-box><text:p>Text</text:p></draw:text-box></draw:frame>";

        // An empty timeline, as Impress writes one, does nothing.
        Assert.Equal("", Check(new OdpBuilder { Pages = OdpBuilder.Page(Text + $"<anim:par {Anim} presentation:node-type=\"timing-root\"><anim:seq presentation:node-type=\"main-sequence\"/></anim:par>") }));
        var animated = new OdpBuilder { Pages = OdpBuilder.Page(Text + $"<anim:par {Anim}><anim:seq><anim:par><anim:set smil:attributeName=\"visibility\" smil:to=\"visible\"/></anim:par></anim:seq></anim:par>") };
        Assert.Equal("animations and slide transitions", Check(animated));
        // A picture of the slide doesn't show them anyway.
        Assert.Equal("", Check(animated, editable: false));
        Assert.Equal(["notice.renderer_left_out.animations"], ReadOdp(Save(animated), editable: true).LeftOut.Select(p => p.Key));
        Assert.Empty(ReadOdp(Save(animated)).LeftOut);
        Assert.Equal("animations and slide transitions", Check(new OdpBuilder
        {
            ContentStyles = "<style:style style:name=\"dp\" style:family=\"drawing-page\"><style:drawing-page-properties xmlns:smil=\"urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0\" smil:type=\"fade\"/></style:style>",
            Pages = OdpBuilder.Page(Text, "dp"),
        }));
        Assert.Equal("videos and sounds", Check(new OdpBuilder { Pages = OdpBuilder.Page("<draw:frame svg:x=\"1cm\" svg:y=\"1cm\" svg:width=\"9cm\" svg:height=\"5cm\"><draw:plugin xlink:href=\"Media/film.mp4\"/></draw:frame>") }));
        Assert.Equal("", Check(Deck()));
    }

    // ───────────────────────── Hostile models ─────────────────────────

    [Fact]
    public void A_deck_of_a_size_powerpoint_refuses_is_scaled_to_one_it_takes()
    {
        foreach (var (width, height) in new[] { (8064f, 4032f), (36f, 72f), (0.5f, 20000f) })
        {
            var deck = new SlideDeck { Width = width, Height = height };
            deck.Slides.Add(new Slide());
            var frame = new SlideTextFrame();
            var paragraph = new HParagraph();
            paragraph.Inlines.Add(new HText("Big", new HCharFormat(Size: 7200)));
            frame.Paragraphs.Add(paragraph);
            deck.Slides[0].Elements.Add(new SlideShape { Bounds = SKRect.Create(0, 0, width, height), Text = frame });
            var pptx = Write(deck);
            var size = Part(pptx, "ppt/presentation.xml").Element(P + "sldSz")!;
            Assert.InRange((long)size.Attribute("cx")!, 914400, 51206400);
            Assert.InRange((long)size.Attribute("cy")!, 914400, 51206400);
        }
        // Halved from 112 inches wide: its shapes and text with it.
        var half = new SlideDeck { Width = 8064, Height = 4032 };
        half.Slides.Add(new Slide());
        half.Slides[0].Elements.Add(new SlideShape { Bounds = SKRect.Create(1000, 1000, 200, 200), Fill = new SolidFill(SKColors.Red), Paths = [Rect(200, 200)] });
        Assert.Equal(SKRect.Create(500, 500, 100, 100), Assert.Single(ReadPptx(Write(half)).Slides[0].Elements).Bounds);
    }

    private static SlidePath Rect(float width, float height)
    {
        var path = new SKPath();
        path.AddRect(new SKRect(0, 0, width, height));
        return new SlidePath(path);
    }

    [Fact]
    public void Broken_numbers_odd_text_and_odd_names_still_make_a_file_that_opens()
    {
        var deck = new SlideDeck { Width = 400, Height = 300, Title = "Bad \u0001 title \uD800" };
        var slide = new Slide { Name = "a\"<b>&\u0002", Notes = ["note \u0003 <x>"] };
        deck.Slides.Add(slide);
        var wild = new SKPath();
        wild.MoveTo(0, 0);
        wild.LineTo(1e30f, 5);
        wild.LineTo(5, 5);
        wild.Close();
        slide.Elements.Add(new SlideShape { Bounds = new SKRect(float.NaN, 0, 10, 10), Paths = [new SlidePath(wild)], Fill = new SolidFill(SKColors.Red) });
        slide.Elements.Add(new SlideShape { Bounds = SKRect.Create(10, 10, 10, 10), Paths = [new SlidePath(wild)], Fill = new SolidFill(SKColors.Blue), Rotation = float.PositiveInfinity });
        slide.Elements.Add(new SlideShape { Bounds = SKRect.Create(10, 10, 10, 10), Paths = [new SlidePath(wild)], Fill = new PatternFill("no\"such", SKColors.Red, SKColors.Blue), Name = "x\"<y>", Link = "file:///C:/secret.txt" });
        slide.Elements.Add(new SlideTable { Bounds = SKRect.Create(0, 0, 50, 50), Columns = [float.NaN, 20] });
        var frame = new SlideTextFrame { InsetLeft = float.NaN, Columns = 400 };
        var paragraph = new HParagraph { Format = new HParaFormat(Left: -5000, FirstLine: int.MaxValue, Before: -3), MarkFormat = new HCharFormat(Size: int.MaxValue, Color: "red", Font: "+x\"y") };
        paragraph.Inlines.Add(new HText("a\u0000b\u0008<&>\"'\uDC00c￾😀  d\nnext", paragraph.MarkFormat));
        frame.Paragraphs.Add(paragraph);
        slide.Elements.Add(new SlideShape { Bounds = SKRect.Create(10, 10, 100, 50), Paths = [Rect(100, 50)], Text = frame });

        var pptx = Write(deck);
        Assert.Equal("ab<&>\"'c😀  d/next", Words(Shapes(ReadPptx(pptx).Slides[0])[^1].Text));
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(File.ReadAllBytes(pptx)), StringComparison.Ordinal);
        Assert.Empty(Part(pptx, "ppt/slides/slide1.xml").Descendants(A + "hlinkClick"));
        Assert.Empty(ReadPptx(Write(new SlideDeck { Width = 400, Height = 300 })).Slides);
    }

    [Fact]
    public void Groups_nested_too_deep_are_refused_and_cancelling_stops_the_writer()
    {
        var deck = new SlideDeck { Width = 400, Height = 300 };
        deck.Slides.Add(new Slide());
        SlideElement element = new SlideShape { Bounds = SKRect.Create(0, 0, 10, 10), Paths = [Rect(10, 10)], Fill = new SolidFill(SKColors.Red) };
        for (var i = 0; i < 200; i++)
        {
            var group = new SlideGroup { Bounds = SKRect.Create(0, 0, 10, 10), ChildBounds = SKRect.Create(0, 0, 10, 10) };
            group.Children.Add(element);
            element = group;
        }
        deck.Slides[0].Elements.Add(element);
        var folder = fx.NewFolder();
        var refused = Assert.Throws<ConversionRefusedException>(() => PptxDeckWriter.Write(deck, Path.Combine(folder, "deep.pptx"), cancellationToken: Token));
        Assert.Equal(DocumentLimits.ErrorKey, refused.ErrorKey);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var good = ReadOdp(Save(Deck()), editable: true);
        Assert.ThrowsAny<OperationCanceledException>(() => PptxDeckWriter.Write(good, Path.Combine(folder, "cancelled.pptx"), cancellationToken: cancelled.Token));
        Assert.Empty(Directory.GetFiles(folder));
    }
}
