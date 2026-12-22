// MindManager maps (.mmap, .mmat, #2375), from the maps MindManagerMaps writes: a flowchart of floating topics is drawn at
// the places, shapes, colours and with the icons and arrows the file gives, an ordinary map with its branches beside the
// central topic; the outline lists every topic, floating ones in the order of their arrows, with the arrows, notes, dates
// and tables as text; the same routes as XMind; and files that aren't maps, are encrypted, empty or hostile are refused.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Markup;
using Filee.Engines.MindMaps;
using Filee.Engines.Slides;
using SkiaSharp;
using static Filee.Engines.Tests.MarkupTestKit;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class MindManagerTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const float Mm = 72 / 25.4f;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private MindMapPages Drawn(byte[] package) =>
        MindMapPages.Draw(MindMapReader.DrawMindManager(new MemoryStream(package), Path.GetTempPath(), fx.NewFolder(), DocumentLimits.Default), Token);

    private MindMapPages Drawn(string topic, string rest = "") => Drawn(MindManagerMaps.Package(MindManagerMaps.Map(topic, rest)));

    private HDocument Outline(byte[] package) =>
        MindMapReader.ReadMindManager(new MemoryStream(package), Path.GetTempPath(), fx.NewFolder(), DocumentLimits.Default);

    private static List<SlideElement> Elements(MindMapPages pages) => [.. ((SlideGroup)pages.Decks[0].Slides[0].Elements.Single()).Children];

    private static string Text(SlideShape shape) => shape.Text is { } frame ? string.Join("\n", frame.Paragraphs.Select(p => InlineText(p.Inlines))) : "";

    private static SlideShape Topic(MindMapPages pages, string text) => Assert.Single(Elements(pages).OfType<SlideShape>(), s => Text(s) == text);

    private static SKColor? Fill(SlideShape shape) => (shape.Fill as SolidFill)?.Color;

    /// <summary>The arrows drawn: lines with a head, as their first and last points on the map.</summary>
    private static List<(SKPoint From, SKPoint To, SlideShape Shape)> Arrows(MindMapPages pages) =>
        [.. Elements(pages).OfType<SlideShape>().Where(s => s.Line is { Tail.Kind: not LineEndKind.None } or { Head.Kind: not LineEndKind.None }).Select(s =>
        {
            var points = s.Paths[0].Path.Points;
            var at = s.Bounds.Location;
            return (points[0] + at, points[^1] + at, s);
        })];

    // ───────────────────────── The flowchart ─────────────────────────

    [Fact]
    public void A_flowchart_keeps_the_places_shapes_and_colours_of_its_topics()
    {
        using var pages = Drawn(MindManagerMaps.Flowchart());

        // Millimetres from one centre to the next, as the file gives them.
        var ask = Topic(pages, "Ask for a holiday").Bounds;
        foreach (var (text, x, y) in new[] { ("Enough days left?", 90, 0), ("Is someone there to cover for you?", 190, 0), ("Holiday booked", 280, 0), ("Turned down", 102, 65), ("Team calendar", 280, 65) })
        {
            var box = Topic(pages, text).Bounds;
            Assert.Equal(x * Mm, box.MidX - ask.MidX, 0.5f);
            Assert.Equal(y * Mm, box.MidY - ask.MidY, 0.5f);
        }

        // A decision is a diamond a little wider than high, a start a capsule, the calendar a database.
        var decision = Topic(pages, "Enough days left?");
        Assert.Equal(4, decision.Paths[0].Path.PointCount);
        Assert.Equal(1.3f, decision.Bounds.Width / decision.Bounds.Height, 0.01f);
        Assert.True(Topic(pages, "Team calendar").Paths.Count > 1, "a can has its lid drawn over its body");
        Assert.Equal(new SKColor(0xAB, 0xE5, 0x95), Fill(Topic(pages, "Holiday booked")));
        Assert.Equal(new SKColor(0xF7, 0x95, 0x94), Fill(Topic(pages, "Turned down")));
        Assert.Equal(new SKColor(0xF8, 0xF8, 0xF8), Fill(decision));

        // The empty central topic isn't drawn, and nothing else is: six topics, four labels.
        Assert.Equal(10, Elements(pages).OfType<SlideShape>().Count(s => s.Text is not null));
        Assert.Null(pages.Title);
    }

    [Fact]
    public void Icons_stand_before_the_text_of_their_topic()
    {
        using var pages = Drawn(MindManagerMaps.Flowchart());

        foreach (var text in new[] { "Ask for a holiday", "Enough days left?", "Is someone there to cover for you?", "Holiday booked" })
        {
            var topic = Topic(pages, text);
            var icon = Assert.Single(Elements(pages).OfType<SlideGroup>(), g => topic.Bounds.Contains(g.Bounds));
            Assert.True(icon.Bounds.Right <= topic.Bounds.Left + topic.Text!.Area!.Value.Left + 0.01f, text);
        }
        // The map's own icon, a Windows icon file, is unpacked and drawn as a picture.
        var own = Assert.Single(Elements(pages).OfType<SlideShape>(), s => s.IsPicture);
        Assert.True(Topic(pages, "Turned down").Bounds.Contains(own.Bounds));
        using var picture = SKBitmap.Decode(((PictureFill)own.Fill!).Image.Data);
        Assert.Equal(new SKColor(0xE0, 0x20, 0x20), picture.GetPixel(8, 8));
    }

    [Fact]
    public void Arrows_leave_and_reach_the_sides_the_file_names_in_right_angles()
    {
        using var pages = Drawn(MindManagerMaps.Flowchart());
        var arrows = Arrows(pages);
        Assert.Equal(6, arrows.Count);
        (SKPoint From, SKPoint To, SlideShape Shape) Between(string from, string to)
        {
            var (a, b) = (Topic(pages, from).Bounds, Topic(pages, to).Bounds);
            a.Inflate(1, 1);
            b.Inflate(1, 1);
            return Assert.Single(arrows, l => a.Contains(l.From) && b.Contains(l.To));
        }

        // Straight across, from the right corner of one to the left side of the next.
        var across = Between("Enough days left?", "Is someone there to cover for you?");
        Assert.Equal(across.From.Y, across.To.Y, 0.5f);
        Assert.Equal(Topic(pages, "Enough days left?").Bounds.Right, across.From.X, 0.5f);
        Assert.Equal(2, across.Shape.Paths[0].Path.PointCount);

        // Down from the second decision and round the corner to the right side of "Turned down".
        var round = Between("Is someone there to cover for you?", "Turned down");
        Assert.Equal(3, round.Shape.Paths[0].Path.PointCount);
        Assert.Equal(Topic(pages, "Is someone there to cover for you?").Bounds.Bottom, round.From.Y, 0.5f);
        Assert.Equal(Topic(pages, "Turned down").Bounds.Right, round.To.X, 0.5f);

        // Onto the top of "Turned down", 12 mm left of its middle as the file says.
        var down = Between("Enough days left?", "Turned down");
        Assert.Equal(Topic(pages, "Turned down").Bounds.MidX - 12 * Mm, down.To.X, 0.5f);
        Assert.Equal(Topic(pages, "Turned down").Bounds.Top, down.To.Y, 0.5f);

        // The arrow's own look.
        var dashed = Between("Holiday booked", "Team calendar").Shape.Line!;
        Assert.NotNull(dashed.Dash);
        Assert.Equal((1.5f, new SKColor(0x2F, 0x7E, 0xD8)), (dashed.Width, ((SolidFill)dashed.Fill).Color));
        Assert.Null(across.Shape.Line!.Dash);

        // "Yes" and "No" stand on their lines, over them.
        var elements = Elements(pages);
        var labels = elements.OfType<SlideShape>().Where(s => Text(s) is "Yes" or "No").ToList();
        Assert.Equal(4, labels.Count);
        Assert.All(labels, l => Assert.True(elements.IndexOf(l) > elements.IndexOf(across.Shape)));
        Assert.Contains(labels, l => l.Bounds.Contains(new SKPoint((across.From.X + across.To.X) / 2, across.From.Y)));
    }

    [Theory]
    [InlineData(0, 0, 1, 0, 100, 0, -1, 0, 2)] // straight on
    [InlineData(0, 0, 1, 0, 100, 40, -1, 0, 4)] // across, down, across
    [InlineData(0, 0, 0, 1, 100, 80, -1, 0, 3)] // down and round one corner
    [InlineData(0, 0, 0, 1, 50, 80, 0, -1, 4)] // down, across, down
    [InlineData(0, 0, 1, 0, 60, 50, 1, 0, 4)] // out to the right and back
    [InlineData(0, 0, 1, 0, -100, 0, -1, 0, 6)] // round the back
    [InlineData(0, 0, 0, -1, 40, 60, 0, 1, 6)] // up and over
    public void Right_angled_arrows_take_the_fewest_corners(float ax, float ay, float ox, float oy, float bx, float by, float px, float py, int points)
    {
        var (a, outA, b, outB) = (new SKPoint(ax, ay), new SKPoint(ox, oy), new SKPoint(bx, by), new SKPoint(px, py));
        var line = MindMapDrawing.Elbows(a, outA, b, outB);

        Assert.Equal((a, b), (line[0], line[^1]));
        Assert.Equal(points, line.Count);
        for (var i = 1; i < line.Count; i++)
            Assert.True(line[i].X == line[i - 1].X || line[i].Y == line[i - 1].Y, "each piece is horizontal or vertical");
        Assert.True((line[1].X - a.X) * outA.X + (line[1].Y - a.Y) * outA.Y > 0, "it leaves the way it should");
        Assert.True((line[^2].X - b.X) * outB.X + (line[^2].Y - b.Y) * outB.Y > 0, "it arrives the way it should");
    }

    [Fact]
    public void The_outline_of_a_flowchart_follows_its_arrows()
    {
        var paragraphs = Paragraphs(Outline(MindManagerMaps.Flowchart()));

        Assert.Equal(
        [
            "⚠ Ask for a holiday", "→ Enough days left?",
            "◑ Enough days left?", "→ Is someone there to cover for you? (Yes)", "→ Turned down (No)",
            "◑ Is someone there to cover for you?", "→ Holiday booked (Yes)", "→ Turned down (No)",
            "Turned down",
            "✓ Holiday booked", "→ Team calendar",
            "Team calendar",
        ], paragraphs.Select(p => InlineText(p.Inlines)));
        Assert.All(paragraphs, p => Assert.Equal(InlineText(p.Inlines).StartsWith('→') ? 0 : 1, p.HeadingLevel));
        // No topic is the title of the others.
        Assert.Null(Outline(MindManagerMaps.Flowchart()).Title);
    }

    // ───────────────────────── An ordinary map ─────────────────────────

    [Fact]
    public void An_ordinary_map_has_its_branches_beside_the_central_topic()
    {
        using var pages = Drawn(MindManagerMaps.Tree());
        Assert.Equal("Open a shop", pages.Title);

        var centre = Topic(pages, "Open a shop").Bounds;
        Assert.All(new[] { "Place", "Goods" }, t => Assert.True(Topic(pages, t).Bounds.Left > centre.Right, t));
        Assert.All(new[] { "People", "Tell people" }, t => Assert.True(Topic(pages, t).Bounds.Right < centre.Left, t));
        Assert.Equal(new SKColor(0x1F, 0x3B, 0x5C), Fill(Topic(pages, "Open a shop")));
        Assert.Equal(new SKColor(0xE3, 0xEE, 0xFB), Fill(Topic(pages, "Goods")));

        // Dates, resources, properties, a table and an icon Filee doesn't draw are lines under the topic's text.
        var lease = Topic(pages, "Sign the lease\nStart: 2026-03-02\nDue: 2026-03-20\nResources: Mina");
        Topic(pages, "Room\nTo do\nFloor area: 80 m²");
        Topic(pages, "Furniture\nWhat | Cost\nShelves | 900");
        Topic(pages, "Suppliers\nIcon: Rocket\nhttps://filee.sh/");
        // The note's mark, the same as XMind's.
        Assert.Single(Elements(pages).OfType<SlideShape>(), s => s.Text is null && s.Bounds is { Width: 9, Height: 11 } && lease.Bounds.Contains(s.Bounds));

        // The folded branch shows its count, the picture its size left of the text.
        Assert.DoesNotContain(Elements(pages).OfType<SlideShape>(), s => Text(s).Contains("Hire", StringComparison.Ordinal));
        Topic(pages, "2");
        var picture = Assert.Single(Elements(pages).OfType<SlideShape>(), s => s.IsPicture);
        Assert.Equal(16 * Mm, picture.Bounds.Width, 0.1f);
        var sign = Topic(pages, "Sign over the door");
        Assert.True(sign.Bounds.Contains(picture.Bounds) && picture.Bounds.Right <= sign.Bounds.Left + sign.Text!.Area!.Value.Left);

        // The boundary around "Place" and its subtopics, its summary beyond a brace, the callout, the floating topic at its place.
        var frame = Assert.Single(Elements(pages).OfType<SlideShape>(), s => Fill(s) == new SKColor(0xFF, 0xCC, 0x00, 0x30));
        Assert.True(frame.Bounds.Contains(lease.Bounds) && !frame.Bounds.IntersectsWith(Topic(pages, "Before spring").Bounds));
        Assert.True(Topic(pages, "Before spring").Bounds.Left > frame.Bounds.Right);
        Topic(pages, "Not before June");
        var free = Topic(pages, "Second shop?").Bounds;
        Assert.Equal((0, 75 * Mm), (free.MidX - centre.MidX, free.MidY - centre.MidY), new Near(0.5f));

        // The swimlanes are behind everything, their titles on them.
        Assert.True(Elements(pages)[0].Bounds.Height > 59 * Mm);
        Assert.True(Topic(pages, "Owner").Bounds.Bottom <= Topic(pages, "Helpers").Bounds.Top + 0.1f);
        // The arrow to the hidden topic ends at its folded parent.
        Topic(pages, "needs desks");
    }

    private sealed class Near(float within) : IEqualityComparer<(float X, float Y)>
    {
        public bool Equals((float X, float Y) a, (float X, float Y) b) => Math.Abs(a.X - b.X) < within && Math.Abs(a.Y - b.Y) < within;

        public int GetHashCode((float X, float Y) value) => 0;
    }

    [Fact]
    public void The_outline_of_an_ordinary_map_lists_everything_written_on_it()
    {
        var document = Outline(MindManagerMaps.Tree());
        Assert.Equal("Open a shop", document.Title);
        var paragraphs = Paragraphs(document);
        var texts = paragraphs.Select(p => InlineText(p.Inlines)).ToList();

        foreach (var expected in new[]
                 {
                     "① Sign the lease", "Start: 2026-03-02", "Due: 2026-03-20", "Resources: Mina", "Ask the landlord first.", "Room", "Labels: To do", "Floor area: 80 m²",
                     "Before spring", "What | Cost", "Shelves | 900", "Sign over the door", "Suppliers", "Icon: Flag red", "Icon: Rocket", "Hire two helpers",
                     "→ Furniture (needs desks)", "Attachment: handbook.pdf", "Tell people", "Not before June", "Second shop?", "Owner", "Helpers",
                 })
            Assert.Contains(expected, texts);
        Assert.Equal(1, paragraphs[0].HeadingLevel);
        Assert.Equal(2, paragraphs.Single(p => InlineText(p.Inlines) == "Goods").HeadingLevel);
        Assert.Equal(2, paragraphs.Single(p => InlineText(p.Inlines) == "Second shop?").HeadingLevel);
        // Rich notes and parts of a topic's text keep their bold.
        Assert.True(paragraphs.Single(p => InlineText(p.Inlines) == "Ask the landlord first.").Inlines.OfType<HText>().Single(t => t.Text == "landlord").Format.Bold);
        Assert.True(paragraphs.Single(p => InlineText(p.Inlines) == "Hire two helpers").Inlines.OfType<HText>().Single(t => t.Text == "two").Format.Bold);
        Assert.Equal("https://filee.sh/", Assert.Single(paragraphs.SelectMany(p => p.Inlines).OfType<HLink>()).Target);
        Assert.Single(paragraphs.SelectMany(p => p.Inlines).OfType<HImage>());
    }

    [Theory]
    [InlineData("urn:mindjet:Right", "urn:mindjet:Horizontal")]
    [InlineData("urn:mindjet:Left", "urn:mindjet:Horizontal")]
    [InlineData("urn:mindjet:AutomaticHorizontal", "urn:mindjet:Vertical")]
    public void Branches_grow_the_way_the_map_says(string direction, string growth)
    {
        var topics = string.Concat(Enumerable.Range(0, 4).Select(i => MindManagerMaps.Topic($"t{i}", $"Part {i}", $"<ap:SubTopics>{MindManagerMaps.Topic($"s{i}", $"Detail {i}")}</ap:SubTopics>")));
        using var pages = Drawn(MindManagerMaps.Topic("root", "Whole", $"<ap:SubTopics>{topics}</ap:SubTopics><ap:SubTopicsShape SubTopicsGrowthDirection=\"{direction}\" SubTopicsGrowth=\"{growth}\"/>"));
        var centre = Topic(pages, "Whole").Bounds;
        for (var i = 0; i < 4; i++)
        {
            var (part, detail) = (Topic(pages, $"Part {i}").Bounds, Topic(pages, $"Detail {i}").Bounds);
            Assert.True(growth.EndsWith("Vertical", StringComparison.Ordinal) ? part.Top > centre.Bottom && detail.Top > part.Bottom
                : direction.EndsWith("Left", StringComparison.Ordinal) ? part.Right < centre.Left && detail.Right < part.Left : part.Left > centre.Right && detail.Left > part.Right);
        }
    }

    [Fact]
    public void A_floating_topic_is_moved_off_the_branches_filee_lays_out()
    {
        var goods = string.Concat(Enumerable.Range(0, 5).Select(i => MindManagerMaps.Topic($"t{i}", $"Part {i}")));
        using var pages = Drawn(MindManagerMaps.Topic("root", "Whole", $"<ap:SubTopics>{goods}</ap:SubTopics><ap:FloatingTopics>"
            + MindManagerMaps.Topic("over", "On top", MindManagerMaps.Offset(3, 2)) + MindManagerMaps.Topic("beside", "Beside", MindManagerMaps.Offset(0, 90)) + "</ap:FloatingTopics>"));
        var over = Topic(pages, "On top").Bounds;
        Assert.All(new[] { "Whole", "Part 0", "Part 1", "Part 2", "Part 3", "Part 4" }, t => Assert.False(Topic(pages, t).Bounds.IntersectsWith(over), t));
        Assert.Equal(90 * Mm, Topic(pages, "Beside").Bounds.MidY - Topic(pages, "Whole").Bounds.MidY, 0.5f);
    }

    [Fact]
    public void A_topic_of_a_fixed_size_keeps_it_and_grows_down_for_its_text()
    {
        const string size = "<ap:TopicLayout IsUsingFixedSize=\"true\" FixedWidth=\"50.\" FixedHeight=\"30.\"/>";
        using var pages = Drawn("<ap:Topic OId=\"root\"><ap:FloatingTopics>" + MindManagerMaps.Topic("a", "Small", size + MindManagerMaps.Offset(0, 0))
            + MindManagerMaps.Topic("b", string.Join(' ', Enumerable.Repeat("much to say", 30)), size + MindManagerMaps.Offset(100, 0)) + "</ap:FloatingTopics></ap:Topic>");
        var boxes = Elements(pages).OfType<SlideShape>().Where(s => s.Text is not null).Select(s => s.Bounds).OrderBy(b => b.Left).ToList();
        Assert.Equal(50 * Mm, boxes[0].Width, 0.1f);
        Assert.Equal(30 * Mm, boxes[0].Height, 0.1f);
        Assert.Equal(50 * Mm, boxes[1].Width, 0.1f);
        Assert.True(boxes[1].Height > 60 * Mm);
    }

    [Fact]
    public void A_map_of_shapes_alone_is_drawn_and_its_texts_are_listed()
    {
        var package = MindManagerMaps.Package(MindManagerMaps.Map("<ap:Topic OId=\"root\"/>",
            "<ap:BackgroundObjects><ap:BackgroundObject><ap:BackgroundObjectType BackgroundObjectType=\"urn:mindjet:Text\"/><ap:Position CX=\"10.\" CY=\"5.\"/><ap:Size Width=\"40.\" Height=\"10.\"/>"
            + "<ap:Text PlainText=\"Ground floor\"/></ap:BackgroundObject><ap:BackgroundObject><ap:BackgroundObjectType BackgroundObjectType=\"urn:mindjet:Star5\"/><ap:Position CX=\"90.\" CY=\"5.\"/>"
            + "<ap:Size Width=\"30.\" Height=\"30.\"/><ap:Color FillColor=\"ffffcc00\"/></ap:BackgroundObject></ap:BackgroundObjects>"));
        using var pages = Drawn(package);
        Topic(pages, "Ground floor");
        Assert.Contains(Elements(pages).OfType<SlideShape>(), s => Fill(s) == new SKColor(0xFF, 0xCC, 0x00) && Math.Abs(s.Bounds.Width - 30 * Mm) < 0.1f);
        Assert.Equal(["Ground floor"], Texts(Outline(package)));
    }

    // ───────────────────────── Files ─────────────────────────

    private string Write(byte[] content, string name = "map.mmap")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Theory]
    [InlineData("flow.mmap")]
    [InlineData("flow.mmat")] // a template is the same package
    public async Task Maps_and_templates_convert_like_xmind_files(string name)
    {
        var source = Write(MindManagerMaps.Flowchart(), name);
        var catalog = WithoutPandoc(fx);
        using (var pdf = PigDocument.Open(await ConvertAsync(catalog, source, "pdf")))
        {
            var page = pdf.GetPage(1);
            Assert.Equal(1, pdf.NumberOfPages);
            Assert.True(page.Width > 290 * Mm, "the page is as wide as the map");
            // Without its spaces: where a line breaks depends on the computer's fonts.
            Assert.Contains("Holidaybooked", string.Concat(page.Text.Where(c => !char.IsWhiteSpace(c))), StringComparison.Ordinal);
        }
        using (var png = SKBitmap.Decode(await ConvertAsync(catalog, source, "png")))
            Assert.True(png.Width > png.Height * 2);
        Assert.Contains("<svg", await File.ReadAllTextAsync(await ConvertAsync(catalog, source, "svg"), Token), StringComparison.Ordinal);
        var markdown = await File.ReadAllTextAsync(await ConvertAsync(catalog, source, "md"), Token);
        Assert.Contains("→ Holiday booked (Yes)", markdown, StringComparison.Ordinal);
        Assert.Contains("Team calendar", await File.ReadAllTextAsync(await ConvertAsync(catalog, source, "html"), Token), StringComparison.Ordinal);
    }

    [Fact]
    public void MindManager_has_every_route_xmind_has()
    {
        string[] Targets(string from) => [.. fx.Converters.SelectMany(c => c.Edges.Where(e => e.From == from).Select(e => $"{c.Id} {e.To} {e.Cost}")).Order(StringComparer.Ordinal)];
        Assert.Equal(Targets("xmind"), Targets("mmap"));
        Assert.Contains("drawing pdf 0", Targets("mmap"));
    }

    private string Refused(byte[] content)
    {
        var path = Write(content);
        var drawn = Assert.Throws<ConversionRefusedException>(() => MindMapPages.Open(path, MindMapReader.MindManager, Token));
        var read = Assert.Throws<ConversionRefusedException>(() => MindMapReader.ReadMindManager(path, fx.NewFolder()));
        Assert.Equal(drawn.ErrorKey, read.ErrorKey);
        return drawn.ErrorKey;
    }

    [Fact]
    public void Files_that_are_no_maps_are_refused_with_what_is_wrong()
    {
        Assert.Equal("error.mindmanager_not_map", Refused("not a package"u8.ToArray()));
        Assert.Equal("error.mindmanager_not_map", Refused(MindMapTests.Zip(new Dictionary<string, byte[]> { ["readme.txt"] = "x"u8.ToArray() })));
        Assert.Equal("error.mindmanager_not_map", Refused(MindManagerMaps.Package("<map><node TEXT=\"x\"/></map>")));
        Assert.Equal("error.mindmanager_not_map", Refused(MindManagerMaps.Package(MindManagerMaps.FlowchartDocument()[..4000])));
        var damaged = MindManagerMaps.Flowchart();
        Assert.Equal("error.mindmanager_not_map", Refused(damaged[..(damaged.Length / 2)]));
        Assert.Equal("error.mindmanager_empty", Refused(MindManagerMaps.Package(MindManagerMaps.Map(""))));
        Assert.Equal("error.mindmanager_empty", Refused(MindManagerMaps.Package(MindManagerMaps.Map("<ap:Topic OId=\"root\"/>"))));
    }

    [Fact]
    public void An_encrypted_map_is_refused_as_protected_with_a_password()
    {
        // The encryption bit of the entry's flags, in the central directory and in the local header.
        var package = MindManagerMaps.Flowchart();
        var directory = package.AsSpan().IndexOf("PK\u0001\u0002"u8);
        Assert.True(Encoding.ASCII.GetString(package, directory + 46, 12) == "Document.xml");
        package[directory + 8] |= 1;
        package[6] |= 1;
        Assert.Equal("error.mindmanager_password", Refused(package));
    }

    [Fact]
    public void Hostile_maps_are_refused_quickly_or_drawn_within_bounds()
    {
        var started = DateTime.UtcNow;
        // A DTD, a hundred thousand levels, more topics and more arrows than are drawn.
        var plain = MindManagerMaps.FlowchartDocument();
        Assert.Equal("error.mindmanager_not_map", Refused(MindManagerMaps.Package(plain.Replace("<ap:Map ", "<!DOCTYPE a [<!ENTITY b \"bbbb\">]><ap:Map ", StringComparison.Ordinal))));
        var deep = string.Concat(Enumerable.Repeat("<ap:Topic><ap:SubTopics>", 50_000)) + string.Concat(Enumerable.Repeat("</ap:SubTopics></ap:Topic>", 50_000));
        Assert.Equal(DocumentLimits.ErrorKey, Assert.Throws<ConversionRefusedException>(() => Drawn(deep)).ErrorKey);
        var many = $"<ap:Topic><ap:FloatingTopics>{string.Concat(Enumerable.Repeat("<ap:Topic><ap:Text PlainText=\"x\"/></ap:Topic>", MindMapDrawing.MaxTopics + 1))}</ap:FloatingTopics></ap:Topic>";
        Assert.Equal(DocumentLimits.ErrorKey, Assert.Throws<ConversionRefusedException>(() => Drawn(many)).ErrorKey);
        var two = "<ap:Topic><ap:FloatingTopics><ap:Topic OId=\"a\"><ap:Text PlainText=\"a\"/></ap:Topic><ap:Topic OId=\"b\"><ap:Text PlainText=\"b\"/></ap:Topic></ap:FloatingTopics></ap:Topic>";
        var arrows = string.Concat(Enumerable.Repeat(MindManagerMaps.Arrow("a", (1, 0), "b", (-1, 0)), MindMapDrawing.MaxMarks + 1));
        Assert.Equal(DocumentLimits.ErrorKey, Assert.Throws<ConversionRefusedException>(() => Drawn(two, $"<ap:Relationships>{arrows}</ap:Relationships>")).ErrorKey);

        // Absurd numbers stay within the largest page; pictures from outside the package and ones that aren't pictures are left out.
        const string odd = "<ap:Offset CX=\"1e30\" CY=\"-1e30\"/><ap:TopicLayout Width=\"NaN\" Padding=\"1e30\"/><ap:Task TaskPercentage=\"-5\"/>"
                           + "<ap:OneImage><ap:Image><ap:ImageData><cor:Uri>mmarch://../../../secret.png</cor:Uri></ap:ImageData></ap:Image></ap:OneImage>"
                           + "<ap:IconsGroup><ap:Icons><ap:Icon IconSignature=\"a\"/></ap:Icons><ap:CustomIconImageData IconSignature=\"a\"><cor:Base64>AAABAP//</cor:Base64></ap:CustomIconImageData></ap:IconsGroup>";
        using (var pages = Drawn("<ap:Topic><ap:FloatingTopics>" + MindManagerMaps.Topic("a", "far", odd) + MindManagerMaps.Topic("b", "near") + "</ap:FloatingTopics></ap:Topic>"))
        {
            Assert.InRange(pages.Decks[0].Width, 1, MindMapDrawing.MaxPageSide + 1);
            Assert.DoesNotContain(Elements(pages).OfType<SlideShape>(), s => s.IsPicture);
        }
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(60), "the refusals took too long");
    }
}
