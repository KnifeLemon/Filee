using Filee.Core.Conversion;

namespace Filee.Core.Tests;

public class RoutePlannerTests
{
    [Fact]
    public void Direct_edge_is_used()
    {
        var magick = new FakeConverter("magick", new ConversionEdge("jpg", "png"));
        var route = new RoutePlanner([magick]).Plan("jpg", "png");

        Assert.NotNull(route);
        Assert.Single(route.Steps);
        Assert.Same(magick, route.Steps[0].Converter);
    }

    [Fact]
    public void Two_step_route_is_found()
    {
        var layout = new FakeConverter("layout", new ConversionEdge("hwpx", "pdf"));
        var pdfium = new FakeConverter("pdfium", new ConversionEdge("pdf", "png"));

        var route = new RoutePlanner([layout, pdfium]).Plan("hwpx", "png");

        Assert.NotNull(route);
        Assert.Equal(["hwpx→pdf", "pdf→png"], route.Steps.Select(s => $"{s.From}→{s.To}"));
    }

    [Fact]
    public void Edges_for_image_sources_only_are_skipped_for_other_sources()
    {
        var tracer = new FakeConverter("trace", new ConversionEdge("png", "svg", 40, ImageSourcesOnly: true));
        var render = new FakeConverter("render", new ConversionEdge("pdf", "png"), new ConversionEdge("icns", "png"));
        var planner = new RoutePlanner([tracer, render]);

        Assert.Equal(["png→svg"], planner.Plan("png", "svg")!.Steps.Select(s => $"{s.From}→{s.To}"));
        Assert.Equal(["icns→png", "png→svg"], planner.Plan("icns", "svg")!.Steps.Select(s => $"{s.From}→{s.To}")); // a raster image too
        Assert.Null(planner.Plan("pdf", "svg")); // a document rendered to PNG is never traced
    }

    [Fact]
    public void Edges_not_for_image_sources_leave_images_to_tracing()
    {
        // LibreOffice's PDF → SVG keeps a PDF's vectors, but a photo through PDF would only be a picture in the SVG.
        var tracer = new FakeConverter("trace", new ConversionEdge("png", "svg", 40, ImageSourcesOnly: true));
        var pdf = new FakeConverter("pdf", new ConversionEdge("png", "pdf"), new ConversionEdge("pdf", "svg", 25, NotForImageSources: true));
        var planner = new RoutePlanner([tracer, pdf]);

        Assert.Equal(["png→svg"], planner.Plan("png", "svg")!.Steps.Select(s => $"{s.From}→{s.To}"));
        Assert.Equal(["pdf→svg"], planner.Plan("pdf", "svg")!.Steps.Select(s => $"{s.From}→{s.To}"));
    }

    [Fact]
    public void Unshaped_edges_are_left_out_for_text_that_needs_shaping()
    {
        // rhwp draws Arabic and Indic text unshaped: such a document goes through LibreOffice, though it costs more.
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx"));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf", Unshaped: true));
        var office = new FakeConverter("libreoffice", new ConversionEdge("docx", "pdf", 25));
        var planner = new RoutePlanner([writer, rhwp, office]);

        var usual = planner.Plan("docx", "pdf")!;
        Assert.Equal(["hwpx-writer", "rhwp"], usual.Steps.Select(s => s.Converter.Id));
        Assert.Equal([false, true], usual.Steps.Select(s => s.Unshaped));
        Assert.Equal(["libreoffice"], planner.Plan("docx", "pdf", shaping: true)!.Steps.Select(s => s.Converter.Id));
        Assert.Null(new RoutePlanner([writer, rhwp]).Plan("docx", "pdf", shaping: true));
    }

    [Fact]
    public void Checked_edges_start_a_route_and_are_left_out_when_the_engine_named_something()
    {
        // Filee's renderer checks the file it is given: only the source itself, never a file another step wrote.
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx"), new ConversionEdge("xlsx", "docx"));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf"));
        var layout = new FakeConverter("layout", new ConversionEdge("docx", "pdf", 1, Checked: true));
        var pdfium = new FakeConverter("pdfium", new ConversionEdge("pdf", "png"));
        var planner = new RoutePlanner([writer, rhwp, layout, pdfium]);

        var usual = planner.Plan("docx", "pdf")!;
        Assert.Equal(["layout"], usual.Steps.Select(s => s.Converter.Id));
        Assert.True(usual.Steps[0].Checked);
        Assert.Equal(["layout", "pdfium"], planner.Plan("docx", "png")!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["hwpx-writer", "rhwp"], planner.Plan("docx", "pdf", withoutChecked: true)!.Steps.Select(s => s.Converter.Id));
        Assert.DoesNotContain(planner.Plan("xlsx", "pdf")!.Steps, s => s.Converter.Id == "layout");
    }

    [Fact]
    public void A_file_the_checked_engine_named_something_in_takes_the_hand_over_edge()
    {
        // The costs of the default engine order: Filee's renderer is not in the list (penalty 9 at most), LibreOffice is
        // last. Its fallback edge (25 + 9) loses to the HWPX writer and rhwp (31), the hand-over edge (0 + 9) doesn't.
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx", 10), new ConversionEdge("md", "docx", 1), new ConversionEdge("md", "hwpx", 10));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf", 10));
        var layout = new FakeConverter("layout", new ConversionEdge("docx", "pdf", 1, Checked: true));
        var office = new FakeConverter("libreoffice", new ConversionEdge("docx", "pdf", 25), new ConversionEdge("docx", "pdf", 0, HandedOver: true, Sources: ["docx"]));
        static int Penalty(IConverter c) => c.Id switch { "rhwp" => 3, "hwpx-writer" => 8, _ => 9 };
        string[] Engines(RoutePlanner planner, string from, bool withoutChecked) =>
            [.. planner.Plan(from, "pdf", withoutChecked: withoutChecked)!.Steps.Select(s => s.Converter.Id)];

        var installed = new RoutePlanner([writer, rhwp, layout, office], Penalty);
        Assert.Equal(["layout"], Engines(installed, "docx", withoutChecked: false));
        Assert.Equal(["libreoffice"], Engines(installed, "docx", withoutChecked: true));
        // Not a hop for other formats, and never without the check: with the renderer off the built-in route stays first.
        Assert.Equal(["hwpx-writer", "rhwp"], Engines(installed, "md", withoutChecked: true));
        Assert.Equal(["hwpx-writer", "rhwp"], Engines(new RoutePlanner([writer, rhwp, office], Penalty), "docx", withoutChecked: false));

        Assert.Equal(["hwpx-writer", "rhwp"], Engines(new RoutePlanner([writer, rhwp, layout], Penalty), "docx", withoutChecked: true));
    }

    [Fact]
    public void An_engine_that_draws_what_it_names_can_stay_in_the_route_without_checked_ones()
    {
        var drawing = new FakeConverter("drawing", new ConversionEdge("pptx", "odg", 1, Checked: true), new ConversionEdge("pdf", "odg", 5));
        var layout = new FakeConverter("layout", new ConversionEdge("pptx", "pdf", 1, Checked: true, DrawsNamed: true));
        var office = new FakeConverter("libreoffice", new ConversionEdge("pptx", "pdf", 0, HandedOver: true));

        Assert.Null(new RoutePlanner([drawing, layout]).Plan("pptx", "odg", withoutChecked: true));
        var drawn = new RoutePlanner([drawing, layout]).Plan("pptx", "odg", withoutChecked: true, drawsNamed: true)!;
        Assert.Equal(["layout", "drawing"], drawn.Steps.Select(s => s.Converter.Id));
        Assert.True(drawn.Steps[0].DrawsNamed);
        Assert.Equal([true], new RoutePlanner([layout, office]).Plan("pptx", "pdf", withoutChecked: true)!.Steps.Select(s => s.HandedOver));
    }

    [Fact]
    public void An_arabic_docx_takes_the_renderer_and_libreoffice_only_where_the_renderer_steps_aside()
    {
        // JobQueue scans a file for scripts that need shaping only when its route has an unshaped step (rhwp). The
        // renderer's edge isn't unshaped (it shapes with HarfBuzz and lays right-to-left text out by UAX #9), so an
        // Arabic, Hebrew or Indic DOCX goes to it like any other; LibreOffice only takes such a file when the renderer
        // named something it can't draw (the route without it would be rhwp's).
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx", 10));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf", 10, Unshaped: true));
        var office = new FakeConverter("libreoffice", new ConversionEdge("docx", "pdf", 25));
        var layout = new FakeConverter("layout", new ConversionEdge("docx", "pdf", 1, Checked: true));
        static int Penalty(IConverter c) => c.Id switch { "rhwp" => 3, "hwpx-writer" => 8, _ => 9 };
        var planner = new RoutePlanner([writer, rhwp, layout, office], Penalty);

        var usual = planner.Plan("docx", "pdf")!;
        Assert.Equal(["layout"], usual.Steps.Select(s => s.Converter.Id));
        Assert.DoesNotContain(usual.Steps, s => s.Unshaped); // so JobQueue doesn't scan it and plan again
        Assert.Equal(["layout"], planner.Plan("docx", "pdf", shaping: true)!.Steps.Select(s => s.Converter.Id));

        // The renderer named a chart: the route without it would draw the Arabic unshaped, so LibreOffice takes it.
        var without = planner.Plan("docx", "pdf", withoutChecked: true)!;
        Assert.Contains(without.Steps, s => s.Unshaped);
        Assert.Equal(["libreoffice"], planner.Plan("docx", "pdf", shaping: true, withoutChecked: true)!.Steps.Select(s => s.Converter.Id));
        // Renderer turned off and no LibreOffice: refused rather than drawn broken (error.needs_shaping).
        Assert.Null(new RoutePlanner([writer, rhwp], Penalty).Plan("docx", "pdf", shaping: true));
    }

    [Fact]
    public void Direct_only_edges_are_never_a_step_of_a_longer_route()
    {
        // PDF → PPTX puts pictures of the pages on slides: only for a PDF the user asked to turn into PPTX.
        var slides = new FakeConverter("slides", new ConversionEdge("pdf", "pptx", DirectOnly: true));
        var word = new FakeConverter("word", new ConversionEdge("docx", "pdf"));
        var office = new FakeConverter("office", new ConversionEdge("pptx", "odp"), new ConversionEdge("pptx", "ppsx"));
        var planner = new RoutePlanner([slides, word, office]);

        Assert.Equal(["pdf→pptx"], planner.Plan("pdf", "pptx")!.Steps.Select(s => $"{s.From}→{s.To}"));
        Assert.Null(planner.Plan("docx", "pptx")); // not after another step
        Assert.Null(planner.Plan("pdf", "odp")); // nor before one
        Assert.Null(planner.Plan("pdf", "ppsx"));
        Assert.Equal(["pptx→odp"], planner.Plan("pptx", "odp")!.Steps.Select(s => $"{s.From}→{s.To}"));
    }

    [Fact]
    public void Frame_sequence_edges_are_a_route_of_their_own_only_when_asked_for()
    {
        var ffmpeg = new FakeConverter("ffmpeg", new ConversionEdge("mp4", "png"),
            new ConversionEdge("mp4", "png", FrameSequence: true), new ConversionEdge("mp4", "jpg", FrameSequence: true));
        var magick = new FakeConverter("magick", new ConversionEdge("png", "jpg"), new ConversionEdge("png", "webp"));
        var planner = new RoutePlanner([ffmpeg, magick]);

        // Ordinary routes: one still frame, then the image engine. The frame edge to JPG is never taken.
        var still = planner.Plan("mp4", "jpg")!;
        Assert.Equal(["mp4→png", "png→jpg"], still.Steps.Select(s => $"{s.From}→{s.To}"));
        Assert.DoesNotContain(still.Steps, s => s.FrameSequence);
        Assert.False(planner.Plan("mp4", "png")!.Steps.Single().FrameSequence);

        // Frames: the frame edge alone, never as a step towards another format.
        var frames = planner.Plan("mp4", "jpg", frames: true)!;
        Assert.Equal(("mp4", "jpg", true), (frames.Steps.Single().From, frames.Steps.Single().To, frames.Steps.Single().FrameSequence));
        Assert.True(planner.Plan("mp4", "png", frames: true)!.Steps.Single().FrameSequence);
        Assert.Null(planner.Plan("mp4", "webp", frames: true));
        Assert.Null(planner.Plan("png", "jpg", frames: true));
        Assert.False(planner.CanConvert("mov", "jpg", frames: true));
    }

    [Fact]
    public void Cheaper_route_wins()
    {
        var slow = new FakeConverter("slow", new ConversionEdge("docx", "pdf", 30));
        var fast = new FakeConverter("fast", new ConversionEdge("docx", "pdf", 10));

        var route = new RoutePlanner([slow, fast]).Plan("docx", "pdf");

        Assert.Equal("fast", route!.Steps[0].Converter.Id);
    }

    [Fact]
    public void Priority_breaks_ties()
    {
        var word = new FakeConverter("word", new ConversionEdge("docx", "pdf"));
        var libre = new FakeConverter("libreoffice", new ConversionEdge("docx", "pdf"));

        var route = new RoutePlanner([word, libre], c => c.Id == "word" ? 5 : 0).Plan("docx", "pdf");

        Assert.Equal("libreoffice", route!.Steps[0].Converter.Id);
    }

    [Fact]
    public void Same_format_requires_self_edge()
    {
        var withSelf = new FakeConverter("magick", new ConversionEdge("jpg", "jpg"));
        var withoutSelf = new FakeConverter("other", new ConversionEdge("jpg", "png"), new ConversionEdge("png", "jpg"));

        Assert.NotNull(new RoutePlanner([withSelf]).Plan("jpg", "jpg"));
        Assert.Null(new RoutePlanner([withoutSelf]).Plan("jpg", "jpg"));
    }

    [Fact]
    public void Impossible_conversion_returns_null()
    {
        var magick = new FakeConverter("magick", new ConversionEdge("jpg", "png"));
        Assert.Null(new RoutePlanner([magick]).Plan("docx", "png"));
    }

    [Fact]
    public void Routes_longer_than_max_steps_are_rejected()
    {
        var chain = new FakeConverter("chain",
            new ConversionEdge("a", "b"), new ConversionEdge("b", "c"),
            new ConversionEdge("c", "d"), new ConversionEdge("d", "e"));

        Assert.NotNull(new RoutePlanner([chain]).Plan("a", "d"));
        Assert.Null(new RoutePlanner([chain]).Plan("a", "e"));
    }

    [Fact]
    public void Catalog_excludes_unavailable_engines()
    {
        var missing = new FakeConverter("missing", new ConversionEdge("docx", "hwpx")) { Available = false };
        var catalog = new ConverterCatalog([missing]);

        Assert.False(catalog.CreatePlanner().CanConvert("docx", "hwpx"));
    }

    [Fact]
    public void A_planner_can_assume_an_optional_engine_is_installed()
    {
        var office = new FakeConverter("office", new ConversionEdge("xlsx", "pdf")) { Available = false };
        var images = new FakeConverter("images", new ConversionEdge("pdf", "png"));
        var catalog = new ConverterCatalog([office, images]);

        Assert.False(catalog.CreatePlanner().CanConvert("xlsx", "png"));
        Assert.True(catalog.CreatePlanner(["office"]).CanConvert("xlsx", "png"));
    }

    /// <summary>Between two routes of the same cost and length, the one listed first wins, whatever the queue's order.</summary>
    [Fact]
    public void Equal_routes_go_through_the_format_listed_first()
    {
        string[] middle = ["png", "bmp", "tiff", "tga", "pcx", "ppm", "gif"];
        var planner = new RoutePlanner([new FakeConverter("a",
            [.. middle.Select(m => new ConversionEdge("pdf", m)), .. middle.Reverse().Select(m => new ConversionEdge(m, "heic"))])]);
        Assert.Equal(["png", "heic"], planner.Plan("pdf", "heic")!.Steps.Select(s => s.To));
    }

    /// <summary>
    /// A cheaper route that uses every allowed hop must not hide a slightly dearer one that leaves room for the
    /// last step: jpg -> png -> svg -> docx costs 3 but is 3 hops, so it cannot go on to epub, while jpg -> docx is
    /// dear at 10 and still leaves a hop.
    /// </summary>
    [Fact]
    public void A_cheaper_route_that_uses_every_hop_does_not_hide_one_that_still_has_room()
    {
        var planner = new RoutePlanner([
            new FakeConverter("images", new ConversionEdge("jpg", "png", 1)),
            new FakeConverter("vector", new ConversionEdge("png", "svg", 1)),
            new FakeConverter("office", new ConversionEdge("svg", "docx", 1)),
            new FakeConverter("direct", new ConversionEdge("jpg", "docx", 10)),
            new FakeConverter("ebooks", new ConversionEdge("docx", "epub", 1)),
        ]);

        var route = planner.Plan("jpg", "epub");

        Assert.NotNull(route);
        Assert.Equal(11, route.Cost);
        Assert.Equal(["jpg->docx", "docx->epub"], route.Steps.Select(s => $"{s.From}->{s.To}"));
    }

    /// <summary>
    /// The same graph with one more direct, expensive last hop. The old search found that direct route, which is legal
    /// and inside the hop limit, but it is not the cheapest one: jpg -> docx -> epub costs 11 in two hops.
    /// </summary>
    [Fact]
    public void A_dear_direct_route_does_not_beat_the_cheapest_one_within_the_hop_limit()
    {
        var planner = new RoutePlanner([
            new FakeConverter("images", new ConversionEdge("jpg", "png", 1)),
            new FakeConverter("vector", new ConversionEdge("png", "svg", 1)),
            new FakeConverter("office", new ConversionEdge("svg", "docx", 1)),
            new FakeConverter("direct", new ConversionEdge("jpg", "docx", 10)),
            new FakeConverter("ebooks", new ConversionEdge("docx", "epub", 1)),
            new FakeConverter("one-step", new ConversionEdge("jpg", "epub", 20)),
        ]);

        var route = planner.Plan("jpg", "epub");

        Assert.NotNull(route);
        Assert.Equal(11, route.Cost);
        Assert.Equal(2, route.Steps.Count);
    }

    /// <summary>
    /// The same small graph against an independent oracle: every simple walk of at most MaxSteps edges is enumerated
    /// and the cheapest one wins, with no shared state compression with the planner.
    /// </summary>
    [Fact]
    public void The_planner_agrees_with_an_exhaustive_search_on_a_small_graph()
    {
        (string From, string To, int Cost)[] edges =
        [
            ("jpg", "png", 1), ("png", "svg", 1), ("svg", "docx", 1), ("jpg", "docx", 10),
            ("docx", "epub", 1), ("png", "pdf", 2), ("pdf", "epub", 3), ("jpg", "pdf", 7), ("jpg", "epub", 20),
        ];
        var planner = new RoutePlanner(edges
            .Select((e, i) => (IConverter)new FakeConverter($"c{i}", new ConversionEdge(e.From, e.To, e.Cost)))
            .ToArray());
        var found = new List<(int Cost, int Steps)>();
        void Walk(string node, string to, int cost, int hops)
        {
            if (node == to)
            {
                found.Add((cost, hops));
                return;
            }
            if (hops == RoutePlanner.MaxSteps)
                return;
            foreach (var edge in edges.Where(e => e.From == node))
                Walk(edge.To, to, cost + edge.Cost, hops + 1);
        }

        foreach (var (from, to) in new[] { ("jpg", "epub"), ("jpg", "svg"), ("png", "epub"), ("svg", "epub"), ("jpg", "pdf"), ("pdf", "svg") })
        {
            found.Clear();
            Walk(from, to, 0, 0);
            (int Cost, int Steps)? best = found.Count == 0 ? null : found.OrderBy(r => r.Cost).ThenBy(r => r.Steps).First();
            var actual = planner.Plan(from, to);

            Assert.Equal(best?.Cost, actual?.Cost);
            Assert.Equal(best?.Steps, actual?.Steps.Count);
            if (actual is { } route)
            {
                Assert.Equal(from, route.Steps[0].From);
                Assert.Equal(to, route.Steps[^1].To);
                Assert.All(route.Steps.Zip(route.Steps.Skip(1)), pair => Assert.Equal(pair.First.To, pair.Second.From));
                Assert.True(route.Steps.Count <= RoutePlanner.MaxSteps);
                // Every step is an edge here, and the advertised cost is their sum as worked out from this list.
                var summed = 0;
                foreach (var step in route.Steps)
                    summed += Assert.Single(edges, e => e.From == step.From && e.To == step.To).Cost;
                Assert.Equal(summed, route.Cost);
            }
        }
    }
}
