// Effects and 3D of slides without LibreOffice: every effect of a DrawingML effect list on shapes, text and groups, and
// solids with bevels, materials and light rigs, read into the slide model, drawn, and written to PPTX and ODP. Every
// deck is built in code; pictures are drawn at 72 dpi, so a pixel is a point.

using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Slides;
using SkiaSharp;
using static Filee.Engines.Tests.SlideDeckBuilder;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public sealed class SlideEffectsTests : IDisposable
{
    private const string Black = "<a:srgbClr val=\"000000\"/>";
    private const string NoLine = "<a:ln><a:noFill/></a:ln>";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"filee-slide-fx-{Guid.NewGuid():N}");

    public SlideEffectsTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Save(string shapes) => new SlideDeckBuilder().Slide(shapes).Save(Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx"));

    private SlideDeck Read(string shapes)
    {
        var path = Save(shapes);
        Assert.Null(SlideCapabilities.FirstUnsupported(path, Token));
        return PptxSlideReader.Read(path, cancellationToken: Token);
    }

    private SlideDeck Again(SlideDeck deck)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx");
        PptxDeckWriter.Write(deck, path, cancellationToken: Token);
        return PptxSlideReader.Read(path, cancellationToken: Token);
    }

    private (SlideDeck Deck, XElement Content) AsOdp(SlideDeck deck)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.odp");
        OdpWriter.Write(deck, path, cancellationToken: Token);
        Assert.Null(OdfDrawReader.FirstUnsupported(path, Token));
        using var zip = ZipFile.OpenRead(path);
        using var stream = zip.GetEntry("content.xml")!.Open();
        return (OdfDrawReader.Read(path, cancellationToken: Token), XDocument.Load(stream).Root!);
    }

    private static SKBitmap Picture(SlideDeck deck) => SlideOutput.ToBitmaps(deck, 72, [0], Token).Single();

    private static List<SlideShape> Shapes(IEnumerable<SlideElement> elements) =>
        elements.SelectMany(e => e switch { SlideGroup group => Shapes(group.Children), SlideShape shape => [shape], _ => new List<SlideShape>() }).ToList();

    /// <summary>The box of <see cref="Box"/> (the layout has a band of its own).</summary>
    private static SlideShape First(SlideDeck deck) => Shapes(deck.Slides[0].Elements).First(s => Math.Abs(s.Bounds.Left - 100) < 1);

    private static int Dark(SKBitmap picture, SKRectI area) => Count(picture, area, c => c.Red + c.Green + c.Blue < 700);

    private static int Count(SKBitmap picture, SKRectI area, Func<SKColor, bool> test)
    {
        var n = 0;
        for (var y = area.Top; y < area.Bottom; y++)
            for (var x = area.Left; x < area.Right; x++)
                if (test(picture.GetPixel(x, y)))
                    n++;
        return n;
    }

    /// <summary>A blue rectangle from (100, 100) to (300, 200) without a line.</summary>
    private static string Box(string rest, string fill = "<a:solidFill><a:srgbClr val=\"4472C4\"/></a:solidFill>", string paragraphs = "", string geometry = "rect") =>
        new SlideDeckBuilder().Shape(geometry, 100, 100, 200, 100, fill, NoLine + rest, paragraphs, styled: false);

    private static string Effects(string list) => $"<a:effectLst>{list}</a:effectLst>";

    private static string Big(string text, string effects = "", string color = "4472C4") =>
        Paragraph(text, "", $"<a:rPr lang=\"en-US\" sz=\"4800\" b=\"1\"><a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill>{(effects.Length > 0 ? Effects(effects) : "")}</a:rPr>");

    // ───────────────────────── Reading ─────────────────────────

    [Fact]
    public void Every_effect_of_a_list_is_in_the_model()
    {
        var effects = First(Read(Box(Effects(
            "<a:blur rad=\"25400\" grow=\"0\"/><a:fillOverlay blend=\"mult\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:fillOverlay>" +
            $"<a:innerShdw blurRad=\"50800\" dist=\"38100\" dir=\"5400000\">{Black}</a:innerShdw>" +
            $"<a:outerShdw blurRad=\"25400\" dist=\"12700\" dir=\"0\" sx=\"90000\" sy=\"-20000\" kx=\"1200000\" algn=\"tl\" rotWithShape=\"0\">{Black}</a:outerShdw>" +
            "<a:reflection blurRad=\"12700\" stA=\"50000\" stPos=\"10000\" endA=\"10000\" endPos=\"60000\" dist=\"25400\" dir=\"5400000\" sy=\"-80000\" algn=\"bl\" rotWithShape=\"0\"/>")))).Effects!;
        Assert.Equal((2f, false), (effects.Blur!.Radius, effects.Blur.Grows));
        Assert.Equal((SKBlendMode.Multiply, new SKColor(255, 0, 0)), (effects.Overlay!.Blend, ((SolidFill)effects.Overlay.Fill).Color));
        Assert.Equal(4f, effects.InnerShadow!.Blur);
        Assert.Equal(3f, effects.InnerShadow.OffsetY, 0.01);
        var shadow = effects.Shadow!;
        Assert.Equal((0.9f, -0.2f, 20f, new SKPoint(0, 0), false), (shadow.ScaleX, shadow.ScaleY, shadow.SkewX, shadow.Align, shadow.TurnsWithShape));
        var reflection = effects.Reflection!;
        Assert.Equal((0.5f, 0.1f, 0.6f, 0.1f, -0.8f, false),
            (reflection.StartAlpha, reflection.EndAlpha, reflection.EndPosition, reflection.StartPosition, reflection.ScaleY, reflection.TurnsWithShape));
    }

    [Fact]
    public void A_dag_that_is_a_list_reads_as_one_and_text_and_groups_have_effects()
    {
        var dag = First(Read(Box($"<a:effectDag type=\"sib\" name=\"\"><a:innerShdw blurRad=\"50800\">{Black}</a:innerShdw><a:outerShdw dist=\"50800\">{Black}</a:outerShdw></a:effectDag>")));
        Assert.True(dag.Effects is { InnerShadow: not null, Shadow: not null });

        var text = First(Read(Box("", "<a:noFill/>", Big("Glow", "<a:glow rad=\"63500\"><a:srgbClr val=\"FF0000\"/></a:glow>"))));
        Assert.Null(text.Effects);
        var run = text.Text!.Paragraphs[0].Inlines.OfType<HText>().Single();
        Assert.Equal(new SlideGlow(new SKColor(255, 0, 0), 5), run.Format.Layout!.Effects!.Glow);

        var builder = new SlideDeckBuilder();
        var group = builder.Group(100, 100, 200, 100, 1, builder.Shape("rect", 0, 0, 80, 80, Solid("#FF0000"), styled: false))
            .Replace("</a:xfrm></p:grpSpPr>", "</a:xfrm>" + Effects($"<a:outerShdw dist=\"50800\">{Black}</a:outerShdw>") + "</p:grpSpPr>", StringComparison.Ordinal);
        Assert.NotNull(Assert.Single(Read(group).Slides[0].Elements.OfType<SlideGroup>()).Effects?.Shadow);
    }

    // ───────────────────────── Drawing ─────────────────────────

    [Fact]
    public void An_inner_shadow_darkens_the_inside_on_the_side_it_comes_from()
    {
        using var picture = Picture(Read(Box(Effects($"<a:innerShdw blurRad=\"50800\" dist=\"127000\" dir=\"0\">{Black}</a:innerShdw>"))));
        // The shadow of the left edge, moved right; nothing outside, nothing at the right.
        Assert.True(picture.GetPixel(103, 150).Blue < 40);
        Assert.Equal(new SKColor(0x44, 0x72, 0xC4), picture.GetPixel(200, 150));
        Assert.Equal(new SKColor(0x44, 0x72, 0xC4), picture.GetPixel(296, 150));
        Assert.Equal(SKColors.White, picture.GetPixel(97, 150));
    }

    [Fact]
    public void Blur_and_soft_edges_fade_the_shape_and_an_overlay_blends_into_it()
    {
        using var blurred = Picture(Read(Box(Effects("<a:blur rad=\"127000\"/>"))));
        var edge = blurred.GetPixel(97, 150);
        Assert.InRange(edge.Red, 0x60, 0xF8);
        Assert.InRange(blurred.GetPixel(103, 150).Red, 0x50, edge.Red - 1);
        using var kept = Picture(Read(Box(Effects("<a:blur rad=\"127000\" grow=\"0\"/>"))));
        Assert.Equal(SKColors.White, kept.GetPixel(97, 150));
        using var overlaid = Picture(Read(Box(Effects("<a:fillOverlay blend=\"mult\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:fillOverlay>"))));
        Assert.Equal(new SKColor(0x44, 0, 0), overlaid.GetPixel(200, 150));
    }

    [Fact]
    public void Text_without_a_fill_behind_it_takes_the_shapes_shadow_and_a_reflection_shows_text()
    {
        const string Shadow = "<a:outerShdw dist=\"254000\" dir=\"5400000\"><a:srgbClr val=\"FF0000\"/></a:outerShdw>";
        static bool Red(SKColor c) => c.Red > 200 && c.Green < 80 && c.Blue < 80;
        var all = new SKRectI(80, 80, 320, 260);
        using var bare = Picture(Read(Box(Effects(Shadow), "<a:noFill/>", Big("Shadow"))));
        var letters = Count(bare, all, Red);
        Assert.InRange(letters, 200, 8000);
        // A filled shape's shadow is its outline's.
        using var filled = Picture(Read(Box(Effects(Shadow), paragraphs: Big("Shadow", color: "FFFFFF"))));
        Assert.InRange(Count(filled, all, Red), 3800, 4200);

        const string Mirror = "<a:reflection stA=\"100000\" endA=\"100000\" endPos=\"100000\" dir=\"5400000\" sy=\"-100000\" algn=\"bl\"/>";
        using var mirrored = Picture(Read(Box(Effects(Mirror), paragraphs: Big("Mirror", color: "FFFFFF"))));
        // The box and its white letters, upside down under it.
        Assert.True(Count(mirrored, new SKRectI(100, 201, 300, 299), c => c.Blue > 0xF0 && c.Red > 0xF0) > 300);
        Assert.True(Count(mirrored, new SKRectI(100, 201, 300, 299), c => Math.Abs(c.Red - 0x44) < 8) > 8000);
    }

    [Theory]
    [InlineData("<a:outerShdw blurRad=\"25400\" dist=\"76200\" dir=\"2700000\"><a:srgbClr val=\"FF0000\"/></a:outerShdw>", 400)]
    [InlineData("<a:prstShdw prst=\"shdw1\" dist=\"76200\" dir=\"2700000\"><a:srgbClr val=\"FF0000\"/></a:prstShdw>", 400)]
    [InlineData("<a:glow rad=\"63500\"><a:srgbClr val=\"FF0000\"/></a:glow>", 1500)]
    [InlineData("<a:innerShdw blurRad=\"25400\" dist=\"38100\"><a:srgbClr val=\"FF0000\"/></a:innerShdw>", 100)]
    [InlineData("<a:fillOverlay blend=\"over\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:fillOverlay>", 1000)]
    public void Text_effects_are_drawn(string effects, int atLeast)
    {
        static bool Reddish(SKColor c) => c.Red > c.Blue + 60 && c.Red > c.Green + 60;
        using var plain = Picture(Read(Box("", "<a:noFill/>", Big("Effect"))));
        Assert.Equal(0, Count(plain, new SKRectI(60, 60, 340, 260), Reddish));
        using var picture = Picture(Read(Box("", "<a:noFill/>", Big("Effect", effects))));
        Assert.True(Count(picture, new SKRectI(60, 60, 340, 260), Reddish) >= atLeast);
    }

    [Fact]
    public void Text_stays_text_in_a_pdf_whatever_its_effects_and_only_effects_become_pictures()
    {
        const string Glow = "<a:glow rad=\"63500\"><a:srgbClr val=\"FF0000\"/></a:glow>";
        var builder = new SlideDeckBuilder();
        string At(int row, string shapeEffects, string textEffects, string word) => builder.Shape("rect", 40, 20 + row * 80, 400, 70, "<a:noFill/>",
            NoLine + (shapeEffects.Length > 0 ? Effects(shapeEffects) : ""), Big(word, textEffects), styled: false);
        var deck = Read(At(0, "", Glow, "Glowing") + At(1, "", "<a:blur rad=\"25400\"/>", "Blurred") + At(2, "<a:softEdge rad=\"12700\"/>", "", "Softened") +
            At(3, "", "<a:reflection stA=\"50000\" endPos=\"50000\" dir=\"5400000\" sy=\"-100000\" algn=\"bl\"/>", "Mirrored") +
            At(4, "", $"<a:innerShdw blurRad=\"25400\" dist=\"25400\">{Black}</a:innerShdw>", "Inset") + At(5, "", "", "Plain"));
        var pdf = SlideOutput.ToPdf(deck, cancellationToken: Token);
        Assert.InRange(pdf.Length, 1000, 2_000_000);
        using var document = PigDocument.Open(pdf);
        var text = document.GetPage(1).Text;
        foreach (var word in new[] { "Glowing", "Blurred", "Softened", "Mirrored", "Inset", "Plain" })
            Assert.Equal(1, text.Split(word).Length - 1);
        // Pictures of the effects, none of them the whole page.
        Assert.All(document.GetPage(1).GetImages(), i => Assert.True(i.BoundingBox.Width < 700));

        Assert.Empty(PigDocument.Open(SlideOutput.ToPdf(Read(Box("", paragraphs: Big("Plain"))), cancellationToken: Token)).GetPage(1).GetImages());
    }

    // ───────────────────────── 3D ─────────────────────────

    private static string Three(string camera, string sp3d, string rig = "threePt") =>
        $"<a:scene3d><a:camera prst=\"{camera}\"/><a:lightRig rig=\"{rig}\" dir=\"t\"/></a:scene3d>{sp3d}";

    [Fact]
    public void A_bevel_lights_the_edge_towards_the_light_and_leaves_the_face()
    {
        using var picture = Picture(Read(Box(Three("orthographicFront", "<a:sp3d><a:bevelT w=\"127000\" h=\"127000\"/></a:sp3d>"))));
        static int Light(SKColor c) => c.Red + c.Green + c.Blue;
        var (top, bottom, face) = (Light(picture.GetPixel(200, 103)), Light(picture.GetPixel(200, 197)), Light(picture.GetPixel(200, 150)));
        Assert.True(top > face + 20 && bottom < face - 20, $"{top} {face} {bottom}");
        Assert.Equal(SKColors.White, picture.GetPixel(200, 97));
    }

    [Fact]
    public void A_contour_materials_and_rigs_change_the_picture_and_a_turned_solid_shows_its_side()
    {
        using var contour = Picture(Read(Box(Three("orthographicFront", "<a:sp3d contourW=\"63500\"><a:contourClr><a:srgbClr val=\"FF0000\"/></a:contourClr></a:sp3d>"))));
        Assert.True(contour.GetPixel(97, 150) is { Red: > 150, Green: < 60 });

        SKColor Edge(string material, string rig)
        {
            using var picture = Picture(Read(Box(Three("orthographicFront", $"<a:sp3d prstMaterial=\"{material}\"><a:bevelT w=\"127000\" h=\"127000\"/></a:sp3d>", rig))));
            return picture.GetPixel(200, 104);
        }
        Assert.NotEqual(Edge("matte", "threePt"), Edge("metal", "threePt"));
        Assert.NotEqual(Edge("matte", "threePt"), Edge("matte", "sunset"));

        using var turned = Picture(Read(Box(Three("isometricLeftDown", "<a:sp3d extrusionH=\"508000\"><a:extrusionClr><a:srgbClr val=\"FF0000\"/></a:extrusionClr></a:sp3d>"))));
        Assert.True(Count(turned, new SKRectI(50, 30, 350, 270), c => c.Red > 2 * c.Blue && c.Red > 60) > 1000);
    }

    [Theory]
    [InlineData("isometricLeftDown")]
    [InlineData("isometricTopUp")]
    [InlineData("isometricOffAxis3Bottom")]
    [InlineData("perspectiveContrastingRightFacing")]
    [InlineData("perspectiveHeroicExtremeLeftFacing")]
    [InlineData("perspectiveRelaxed")]
    public void A_cameras_rotation_survives_the_models_turn(string preset)
    {
        var view = SlideCamera.Preset(preset);
        var turn = SlideCamera.Turn(view.Latitude, view.Longitude, view.Revolution);
        var (latitude, longitude, revolution) = SlideCamera.Rotation(turn.X, turn.Y, turn.Z);
        var again = SlideCamera.Turn(latitude, longitude, revolution);
        Assert.Equal(turn.X, again.X, 0.05);
        Assert.Equal(turn.Y, again.Y, 0.05);
        Assert.Equal(turn.Z, again.Z, 0.05);
        // A turn on the page and back.
        var there = SlideCamera.Then(37, turn.X, turn.Y, turn.Z);
        var back = SlideCamera.Then(-37, there.X, there.Y, there.Z);
        Assert.Equal(turn.X, back.X, 0.1);
        Assert.Equal(turn.Y, back.Y, 0.1);
        Assert.Equal(turn.Z, back.Z, 0.1);
    }

    // ───────────────────────── Writing ─────────────────────────

    private const string Everything =
        "<a:blur rad=\"25400\" grow=\"0\"/><a:fillOverlay blend=\"screen\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:fillOverlay>" +
        "<a:glow rad=\"63500\"><a:srgbClr val=\"00FF00\"><a:alpha val=\"40000\"/></a:srgbClr></a:glow><a:innerShdw blurRad=\"50800\" dist=\"38100\" dir=\"5400000\"><a:srgbClr val=\"000000\"/></a:innerShdw>" +
        "<a:outerShdw blurRad=\"25400\" dist=\"12700\" dir=\"0\" sx=\"90000\" sy=\"-20000\" kx=\"1200000\" algn=\"tl\" rotWithShape=\"0\"><a:srgbClr val=\"000000\"/></a:outerShdw>" +
        "<a:reflection blurRad=\"12700\" stA=\"50000\" stPos=\"10000\" endA=\"10000\" endPos=\"60000\" dist=\"25400\" dir=\"5400000\" sy=\"-80000\" algn=\"bl\" rotWithShape=\"0\"/><a:softEdge rad=\"12700\"/>";

    [Fact]
    public void Effects_and_solids_come_back_from_a_written_pptx()
    {
        var deck = Read(Box(Effects(Everything) + Three("perspectiveContrastingRightFacing",
            "<a:sp3d z=\"12700\" extrusionH=\"127000\" contourW=\"12700\" prstMaterial=\"metal\"><a:bevelT w=\"50800\" h=\"38100\" prst=\"slope\"/><a:bevelB w=\"25400\" h=\"25400\" prst=\"angle\"/>" +
            "<a:extrusionClr><a:srgbClr val=\"112233\"/></a:extrusionClr><a:contourClr><a:srgbClr val=\"445566\"/></a:contourClr></a:sp3d>", "sunrise"),
            paragraphs: Big("Text", Everything)));
        var (before, after) = (First(deck), First(Again(deck)));
        Assert.Equal(before.Effects, after.Effects);
        Assert.Equal(before.Text!.Paragraphs[0].Inlines.OfType<HText>().Single().Format.Layout!.Effects, after.Text!.Paragraphs[0].Inlines.OfType<HText>().Single().Format.Layout!.Effects);
        var (three, again) = (before.ThreeD!, after.ThreeD!);
        Assert.Equal(three.RotationX, again.RotationX, 0.05);
        Assert.Equal(three.RotationY, again.RotationY, 0.05);
        Assert.Equal(three.RotationZ, again.RotationZ, 0.05);
        Assert.Equal(three with { RotationX = 0, RotationY = 0, RotationZ = 0 }, again with { RotationX = 0, RotationY = 0, RotationZ = 0 });
    }

    [Fact]
    public void An_odp_has_pictures_of_what_odf_cannot_say_and_keeps_the_text()
    {
        var deck = Read(Box(Effects($"<a:innerShdw blurRad=\"50800\" dist=\"127000\" dir=\"0\">{Black}</a:innerShdw>"), paragraphs: Big("Kept", color: "FFFFFF")));
        Assert.False(OdpWriter.LosesEffects(deck));
        var (odp, _) = AsOdp(deck);
        var shapes = Shapes(odp.Slides[0].Elements);
        Assert.Contains(shapes, s => s.IsPicture);
        Assert.Contains(shapes, s => s.Text is { } text && text.Paragraphs.SelectMany(p => p.Inlines).OfType<HText>().Any(t => t.Text == "Kept"));
        using var before = Picture(deck);
        using var after = Picture(odp);
        var differ = Count(before, new SKRectI(90, 90, 310, 210), _ => false);
        for (var y = 90; y < 210; y++)
            for (var x = 90; x < 310; x++)
                if (Math.Abs(before.GetPixel(x, y).Green - after.GetPixel(x, y).Green) > 50)
                    differ++;
        Assert.True(differ < 600, $"{differ} pixels differ");
    }

    [Fact]
    public void A_runs_plain_shadow_is_odfs_text_shadow_and_what_changes_letters_is_named_as_lost()
    {
        XNamespace fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
        var shadowed = Read(Box("", "<a:noFill/>", Big("Shadow", $"<a:outerShdw dist=\"38100\" dir=\"2700000\">{Black}</a:outerShdw>")));
        Assert.False(OdpWriter.LosesEffects(shadowed));
        var (odp, content) = AsOdp(shadowed);
        Assert.Contains(content.Descendants().Attributes(fo + "text-shadow"), a => a.Value != "none");
        var shadow = Shapes(odp.Slides[0].Elements).Where(s => s.Text is not null).SelectMany(s => s.Text!.Paragraphs).SelectMany(p => p.Inlines).OfType<HText>()
            .First(t => t.Text == "Shadow").Format.Layout!.Effects!.Shadow!;
        Assert.Equal(3 * MathF.Sqrt(0.5f), shadow.OffsetX, 0.1);

        Assert.True(OdpWriter.LosesEffects(Read(Box("", "<a:noFill/>", Big("Blurred", "<a:blur rad=\"25400\"/>")))));
        Assert.True(OdpWriter.LosesEffects(Read(Box(Three("isometricLeftDown", "<a:sp3d extrusionH=\"127000\"><a:bevelT/></a:sp3d>")))));
    }

    [Fact]
    public void A_turned_extrusion_comes_back_from_an_odp()
    {
        var deck = Read(new SlideDeckBuilder().Shape("rect", 100, 100, 200, 100, Solid("#4472C4"), NoLine + Three("isometricTopUp", "<a:sp3d extrusionH=\"254000\"/>"), styled: false));
        var (before, after) = (First(deck).ThreeD!, Shapes(AsOdp(deck).Deck.Slides[0].Elements).Single(s => s.ThreeD is not null));
        Assert.Equal(0, after.Rotation);
        Assert.Equal(before.RotationX, after.ThreeD!.RotationX, 0.1);
        Assert.Equal(before.RotationY, after.ThreeD.RotationY, 0.1);
        Assert.Equal(before.RotationZ, after.ThreeD.RotationZ, 0.1);
        Assert.Equal(before.Depth, after.ThreeD.Depth, 0.05);

        var seen = First(Read(Box(Three("perspectiveRelaxed", "<a:sp3d/>"))));
        var again = Shapes(AsOdp(Read(Box(Three("perspectiveRelaxed", "<a:sp3d/>")))).Deck.Slides[0].Elements).Single(s => s.ThreeD is not null).ThreeD!;
        Assert.True(again.Perspective);
        Assert.Equal(seen.ThreeD!.FieldOfView, again.FieldOfView, 0.2);
    }

    // ───────────────────────── Hostile input ─────────────────────────

    [Theory(Timeout = 60_000)]
    [InlineData("<a:effectLst><a:blur rad=\"27273042316900\"/><a:glow rad=\"27273042316900\"><a:srgbClr val=\"FF0000\"/></a:glow><a:softEdge rad=\"27273042316900\"/></a:effectLst>")]
    [InlineData("<a:effectLst><a:innerShdw blurRad=\"27273042316900\" dist=\"27273042316900\"><a:srgbClr val=\"FF0000\"/></a:innerShdw></a:effectLst>")]
    [InlineData("<a:effectLst><a:outerShdw blurRad=\"-5\" dist=\"99999999999999999999\" sx=\"2147483647\" sy=\"-2147483648\" kx=\"5400000\" ky=\"-5400000\" algn=\"no\"><a:srgbClr val=\"FF0000\"/></a:outerShdw></a:effectLst>")]
    [InlineData("<a:effectLst><a:reflection blurRad=\"27273042316900\" stA=\"NaN\" endPos=\"-1\" stPos=\"900000\" sx=\"2147483647\" sy=\"0\" kx=\"5399999\"/></a:effectLst>")]
    [InlineData("<a:scene3d><a:camera prst=\"no\" fov=\"10799999\" zoom=\"0\"><a:rot lat=\"5400000\" lon=\"NaN\" rev=\"99999999999\"/></a:camera><a:lightRig rig=\"no\" dir=\"no\"/></a:scene3d><a:sp3d z=\"27273042316900\" extrusionH=\"27273042316900\" contourW=\"27273042316900\" prstMaterial=\"no\"><a:bevelT w=\"27273042316900\" h=\"27273042316900\" prst=\"no\"/></a:sp3d>")]
    public async Task Absurd_numbers_are_drawn_and_written_in_bounds(string look)
    {
        await Task.Yield();
        var clock = Stopwatch.StartNew();
        var text = look.StartsWith("<a:effectLst>", StringComparison.Ordinal) ? look[13..^14] : "";
        var deck = Read(Box(look, paragraphs: Big("Text", text)));
        using (Picture(deck))
            Assert.NotEmpty(SlideOutput.ToPdf(deck, cancellationToken: Token));
        Assert.Single(SlideOutput.ToSvg(deck, cancellationToken: Token));
        Assert.NotEmpty(Shapes(Again(deck).Slides[0].Elements));
        AsOdp(deck);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"took {clock.Elapsed}");
    }

    [Theory(Timeout = 120_000)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(30, true)]
    public async Task Groups_with_effects_in_each_other_are_drawn_with_them_three_deep(int depth, bool isNamed)
    {
        await Task.Yield();
        const string place = "<a:xfrm><a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"2540000\" cy=\"1270000\"/><a:chOff x=\"1270000\" y=\"1270000\"/><a:chExt cx=\"2540000\" cy=\"1270000\"/></a:xfrm>";
        const string look = $"<a:effectLst><a:glow rad=\"63500\"><a:srgbClr val=\"FF0000\"/></a:glow><a:outerShdw blurRad=\"63500\" dist=\"25400\">{Black}</a:outerShdw><a:reflection stA=\"50000\" endPos=\"60000\" dir=\"5400000\" sy=\"-100000\" algn=\"bl\"/></a:effectLst>";
        var shapes = Box("");
        for (var i = 0; i < depth; i++)
            shapes = $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"{i + 50}\" name=\"Group\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr>{place}{look}</p:grpSpPr>{shapes}</p:grpSp>";
        var clock = Stopwatch.StartNew();
        var deck = PptxSlideReader.Read(Save(shapes), cancellationToken: Token, leftOut: true);
        Assert.Equal(isNamed, deck.LeftOut.Any(p => p.Key == "notice.renderer_left_out.effects"));
        using (var picture = Picture(deck))
            Assert.True(Count(picture, new SKRectI(94, 110, 99, 190), c => c.Red > 200 && c.Green < 200) > 100, "no glow");
        Assert.NotEmpty(SlideOutput.ToPdf(deck, cancellationToken: Token));
        AsOdp(deck);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(100), $"took {clock.Elapsed}");
    }
}
