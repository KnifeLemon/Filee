// XMind mind maps (.xmind, #1004) through the built-in mind-map drawing (MindMaps/MindMapDrawing, the drawing
// converter): XMind Zen/2020+ (content.json), XMind 8 (content.xml + styles.xml), content.json first when both exist,
// a page per sheet, structures, CJK and long titles, labels and links, limits (topics, depth, relationships, ZIP
// bomb, DTD), the refusals 2.x gave (not an XMind map, empty, saved with a password, damaged text) and existing output
// kept when a conversion fails. Every input is built in memory here; MindMapTests and MindMapDrawingTests hold the
// outline routes and the drawing's details.

using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx.Markup;
using Filee.Engines.MindMaps;
using Filee.Engines.Slides;
using ImageMagick;
using PdfSharp.Pdf.IO;
using static Filee.Engines.Tests.MarkupTestKit;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class XMindTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string WriteZip(string name, params (string EntryName, byte[] Content)[] entries)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            using var stream = entry.Open();
            stream.Write(content);
        }
        return path;
    }

    private string WriteJsonXMind(string json, string name = "map.xmind", params (string EntryName, byte[] Content)[] extra) =>
        WriteZip(name, [("content.json", Encoding.UTF8.GetBytes(json)), .. extra]);

    private string WriteXmlXMind(string xml, string name = "legacy.xmind", params (string EntryName, byte[] Content)[] extra) =>
        WriteZip(name, [("content.xml", Encoding.UTF8.GetBytes(xml)), .. extra]);

    private async Task<IReadOnlyList<string>> OutputsAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return [.. job.Outputs];
    }

    private async Task<string> ConvertAsync(string input, string target) => Assert.Single(await OutputsAsync(input, target));

    private async Task<FileResult> FailAsync(string input, string target = "pdf")
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.NotEqual(JobState.Completed, job.State);
        return job.Files.Single();
    }

    /// <summary>The map as the drawing converter draws it, a deck per sheet.</summary>
    private static MindMapPages Draw(string path) => MindMapPages.Open(path, MindMapReader.XMind, Ct);

    private static List<SlideShape> Shapes(MindMapPages pages, int sheet = 0) =>
        [.. ((SlideGroup)pages.Decks[sheet].Slides[0].Elements.Single()).Children.OfType<SlideShape>()];

    private static string ShapeText(SlideShape shape) =>
        shape.Text is { } frame ? string.Join("\n", frame.Paragraphs.Select(p => InlineText(p.Inlines))) : "";

    /// <summary>The topic whose first line is <paramref name="title"/>.</summary>
    private static SlideShape Topic(MindMapPages pages, string title, int sheet = 0) =>
        Shapes(pages, sheet).First(s => ShapeText(s).Split('\n')[0] == title);

    private static string Texts(MindMapPages pages, int sheet = 0) => string.Join("\n", Shapes(pages, sheet).Select(ShapeText));

    private static ConversionRefusedException Refused(string path) => Assert.Throws<ConversionRefusedException>(() => Draw(path).Dispose());

    private static string MakeRichContentJson() =>
        """
        [
          {
            "id": "sheet-1",
            "class": "sheet",
            "title": "Main Sheet",
            "rootTopic": {
              "id": "root",
              "title": "Product Plan <2026> & Beyond",
              "style": { "properties": { "svg:fill": "#1D4ED8" } },
              "children": {
                "attached": [
                  {
                    "id": "b1",
                    "title": "Research & Discovery",
                    "labels": ["Q1", "priority"],
                    "notes": { "plain": { "content": "Interview 10 users" } },
                    "href": "https://example.invalid/spec",
                    "image": { "src": "xap:resources/sketch.png", "width": 120, "height": 80 },
                    "children": {
                      "attached": [
                        {
                          "id": "b1-1",
                          "title": "Interviews",
                          "children": {
                            "attached": [
                              { "id": "b1-1-1", "title": "Depth Three Leaf" }
                            ]
                          }
                        },
                        { "id": "b1-2", "title": "Surveys" }
                      ]
                    }
                  },
                  {
                    "id": "b2",
                    "title": "Engineering <Core>",
                    "style": { "properties": { "svg:fill": "#FEF3C7", "line-color": "#B45309" } },
                    "children": {
                      "attached": [
                        { "id": "b2-1", "title": "Architecture" },
                        { "id": "b2-2", "title": "Testing" }
                      ]
                    }
                  },
                  { "id": "b3", "title": "Design" },
                  { "id": "b4", "title": "Launch" }
                ],
                "detached": [
                  {
                    "id": "float-1",
                    "title": "Floating Reminder",
                    "children": {
                      "attached": [
                        { "id": "float-1-a", "title": "Detached Child" }
                      ]
                    }
                  }
                ]
              }
            },
            "relationships": [
              {
                "id": "rel-1",
                "end1Id": "b1-2",
                "end2Id": "b2-1",
                "title": "informs <design>"
              },
              {
                "id": "rel-missing",
                "end1Id": "b1",
                "end2Id": "does-not-exist",
                "title": "skipped"
              }
            ]
          }
        ]
        """;

    private static string MakeRichContentXml() =>
        """
        <?xml version="1.0" encoding="UTF-8" standalone="no"?>
        <xmap-content xmlns="urn:xmind:xmap:xmlns:content:2.0" xmlns:xlink="http://www.w3.org/1999/xlink" xmlns:xhtml="http://www.w3.org/1999/xhtml" version="2.0">
          <sheet id="sheet-1">
            <title>Main Sheet</title>
            <topic id="root" style-id="s-root">
              <title>Product Plan &lt;2026&gt; &amp; Beyond</title>
              <children>
                <topics type="attached">
                  <topic id="b1" xlink:href="https://example.invalid/spec">
                    <title>Research &amp; Discovery</title>
                    <labels>
                      <label>Q1</label>
                      <label>priority</label>
                    </labels>
                    <notes>
                      <plain>Interview 10 users</plain>
                    </notes>
                    <xhtml:img xhtml:src="xap:attachments/sketch.png"/>
                    <children>
                      <topics type="attached">
                        <topic id="b1-1">
                          <title>Interviews</title>
                          <children>
                            <topics type="attached">
                              <topic id="b1-1-1">
                                <title>Depth Three Leaf</title>
                              </topic>
                            </topics>
                          </children>
                        </topic>
                        <topic id="b1-2">
                          <title>Surveys</title>
                        </topic>
                      </topics>
                    </children>
                  </topic>
                  <topic id="b2">
                    <title>Engineering &lt;Core&gt;</title>
                    <children>
                      <topics type="attached">
                        <topic id="b2-1"><title>Architecture</title></topic>
                        <topic id="b2-2"><title>Testing</title></topic>
                      </topics>
                    </children>
                  </topic>
                  <topic id="b3"><title>Design</title></topic>
                  <topic id="b4"><title>Launch</title></topic>
                </topics>
                <topics type="detached">
                  <topic id="float-1">
                    <title>Floating Reminder</title>
                    <children>
                      <topics type="attached">
                        <topic id="float-1-a"><title>Detached Child</title></topic>
                      </topics>
                    </children>
                  </topic>
                </topics>
              </children>
            </topic>
            <relationships>
              <relationship id="rel-1" end1="b1-2" end2="b2-1">
                <title>informs &lt;design&gt;</title>
              </relationship>
            </relationships>
          </sheet>
        </xmap-content>
        """;

    private static string MakeStylesXml() =>
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <xmap-styles xmlns="urn:xmind:xmap:xmlns:style:2.0" xmlns:svg="http://www.w3.org/2000/svg" xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <styles>
            <style id="s-root" type="topic">
              <topic-properties svg:fill="#1D4ED8" fo:color="#FFFFFF"/>
            </style>
          </styles>
        </xmap-styles>
        """;

    // ───────────────────────── Drawing: JSON & XML ─────────────────────────

    [Fact]
    public async Task Content_json_draws_its_titles_labels_link_relationship_and_floating_topics_to_pdf_png_and_svg()
    {
        var input = WriteJsonXMind(MakeRichContentJson());

        using (var pages = Draw(input))
        {
            var texts = Texts(pages);
            foreach (var title in new[]
                     {
                         "Product Plan <2026> & Beyond", "Research & Discovery", "Depth Three Leaf", "Engineering <Core>", "Floating Reminder",
                         "Detached Child", "informs <design>", "Q1 \u00B7 priority", "https://example.invalid/spec",
                     })
                Assert.Contains(title, texts, StringComparison.Ordinal);
            Assert.DoesNotContain("skipped", texts, StringComparison.Ordinal); // its other end isn't there
            var research = Topic(pages, "Research & Discovery");
            Assert.Equal("https://example.invalid/spec",
                research.Text!.Paragraphs[0].Inlines.OfType<Filee.Engines.Hwp.Hwpx.HLink>().Single().Target);
            Assert.Equal(new SkiaSharp.SKColor(0x1D, 0x4E, 0xD8), ((SolidFill)Topic(pages, "Product Plan <2026> & Beyond").Fill!).Color);
            Assert.Equal(new SkiaSharp.SKColor(0xFE, 0xF3, 0xC7), ((SolidFill)Topic(pages, "Engineering <Core>").Fill!).Color);
            Assert.Contains(Shapes(pages), s => s.Line is { Dash: not null } && s.Fill is null); // the relationship
        }

        var pdfPath = await ConvertAsync(input, "pdf");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString((await File.ReadAllBytesAsync(pdfPath, Ct))[..5]));
        using (var pdf = PigDocument.Open(pdfPath))
            Assert.Contains("Interviews", pdf.GetPage(1).Text, StringComparison.Ordinal);

        using (var png = new MagickImage(await ConvertAsync(input, "png")))
        {
            Assert.Equal(MagickFormat.Png, png.Format);
            Assert.True(png.Width >= 200 && png.Height >= 150, $"Unexpected PNG size {png.Width}x{png.Height}");
        }
        Assert.StartsWith("<?xml", await File.ReadAllTextAsync(await ConvertAsync(input, "svg"), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Xmind8_content_xml_draws_the_same_titles_and_its_styles()
    {
        var input = WriteXmlXMind(MakeRichContentXml(), "xmind8.xmind",
            ("styles.xml", Encoding.UTF8.GetBytes(MakeStylesXml())));

        using (var pages = Draw(input))
        {
            var texts = Texts(pages);
            foreach (var title in new[]
                     {
                         "Product Plan <2026> & Beyond", "Research & Discovery", "Depth Three Leaf", "Engineering <Core>", "Floating Reminder",
                         "Detached Child", "informs <design>", "Q1 \u00B7 priority", "https://example.invalid/spec",
                     })
                Assert.Contains(title, texts, StringComparison.Ordinal);
            Assert.Equal(new SkiaSharp.SKColor(0x1D, 0x4E, 0xD8), ((SolidFill)Topic(pages, "Product Plan <2026> & Beyond").Fill!).Color);
        }

        var pdfPath = await ConvertAsync(input, "pdf");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString((await File.ReadAllBytesAsync(pdfPath, Ct))[..5]));
        using var png = new MagickImage(await ConvertAsync(input, "png"));
        Assert.Equal(MagickFormat.Png, png.Format);
        Assert.True(png.Width >= 200 && png.Height >= 150);
    }

    [Fact]
    public void Content_json_wins_when_both_content_json_and_content_xml_exist()
    {
        var json = """[{"id":"s1","title":"Real","rootTopic":{"id":"r","title":"Modern Zen Topic"}}]""";
        var xml = """
            <xmap-content xmlns="urn:xmind:xmap:xmlns:content:2.0">
              <sheet id="s1"><topic id="r"><title>Please open with newer XMind</title></topic></sheet>
            </xmap-content>
            """;
        var input = WriteZip("both.xmind",
            ("content.json", Encoding.UTF8.GetBytes(json)),
            ("content.xml", Encoding.UTF8.GetBytes(xml)));

        using var pages = Draw(input);
        Assert.Contains("Modern Zen Topic", Texts(pages), StringComparison.Ordinal);
        Assert.DoesNotContain("Please open with newer XMind", Texts(pages), StringComparison.Ordinal);
    }

    // ───────────────────────── Sheets ─────────────────────────

    [Fact]
    public async Task Each_sheet_of_a_workbook_is_a_page_of_its_own()
    {
        var json = """
            [
              { "id": "s1", "title": "Sheet One", "rootTopic": { "id": "r1", "title": "Alpha Root",
                "children": { "attached": [ { "id": "a1", "title": "Alpha Child" } ] } } },
              { "id": "s2", "title": "Sheet Two", "rootTopic": { "id": "r2", "title": "Beta Root",
                "children": { "attached": [ { "id": "b1", "title": "Beta Child" } ] } } },
              { "id": "s3", "title": "Sheet Three", "rootTopic": { "id": "r3", "title": "Gamma Root",
                "children": { "attached": [ { "id": "g1", "title": "Gamma Child" } ] } } }
            ]
            """;
        var input = WriteJsonXMind(json, "three-sheets.xmind");
        using (var pages = Draw(input))
        {
            Assert.Equal(3, pages.Count);
            Assert.Contains("Alpha Root", Texts(pages, 0), StringComparison.Ordinal);
            Assert.Contains("Beta Root", Texts(pages, 1), StringComparison.Ordinal);
            Assert.Contains("Gamma Child", Texts(pages, 2), StringComparison.Ordinal);
            Assert.DoesNotContain("Beta Root", Texts(pages, 0), StringComparison.Ordinal);
        }

        using (var pdf = PdfReader.Open(await ConvertAsync(input, "pdf"), PdfDocumentOpenMode.Import))
            Assert.Equal(3, pdf.PageCount);

        // Pictures and SVG: a file per sheet (2.x stacked the sheets into one picture).
        Assert.Equal(3, (await OutputsAsync(input, "svg")).Count);
        var pngs = await OutputsAsync(input, "png");
        Assert.Equal(3, pngs.Count);
        foreach (var path in pngs)
        {
            using var png = new MagickImage(path);
            Assert.True(png.Width > 100 && png.Height > 40);
        }

        // A one-sheet workbook is one page.
        using (var pdf = PdfReader.Open(await ConvertAsync(WriteJsonXMind(MakeRichContentJson(), "one-sheet.xmind"), "pdf"), PdfDocumentOpenMode.Import))
            Assert.Equal(1, pdf.PageCount);
    }

    [Fact]
    public void Xmind_takes_the_drawing_straight_to_pdf_png_and_svg()
    {
        var planner = fx.Catalog.CreatePlanner();
        foreach (var to in new[] { "pdf", "png", "svg" })
            Assert.Equal("drawing", Assert.Single(planner.Plan("xmind", to)!.Steps).Converter.Id);
    }

    // ───────────────────────── Structures ─────────────────────────

    [Theory]
    [InlineData("org.xmind.ui.logic.right", "right")]
    [InlineData("org.xmind.ui.logic.left", "left")]
    [InlineData("org.xmind.ui.org-chart.down", "down")]
    [InlineData("org.xmind.ui.unknown.future", "both")]
    public void Structures_lay_out_in_their_directions(string structureClass, string expected)
    {
        var json = $$"""
            [{
              "id": "s1",
              "title": "Sheet",
              "rootTopic": {
                "id": "r",
                "title": "Root",
                "structureClass": "{{structureClass}}",
                "children": { "attached": [ { "id": "c1", "title": "One" }, { "id": "c2", "title": "Two" } ] }
              }
            }]
            """;
        using var pages = Draw(WriteJsonXMind(json, "struct.xmind"));
        var root = Topic(pages, "Root").Bounds;
        var one = Topic(pages, "One").Bounds;
        var two = Topic(pages, "Two").Bounds;

        switch (expected)
        {
            case "right":
                Assert.True(one.Left > root.Right && two.Left > root.Right);
                break;
            case "left":
                Assert.True(one.Right < root.Left && two.Right < root.Left);
                break;
            case "down":
                Assert.True(one.Top > root.Bottom && two.Top > root.Bottom);
                Assert.True(one.Right < two.Left, "the subtopics stand in a row");
                Assert.InRange(root.MidX, one.MidX, two.MidX);
                break;
            default:
                Assert.True((one.Left > root.Right && two.Right < root.Left) || (two.Left > root.Right && one.Right < root.Left));
                break;
        }
    }

    // ───────────────────────── Long titles ─────────────────────────

    [Fact]
    public void Cjk_and_long_titles_wrap_within_their_topic()
    {
        var cjkTitle = "한국어 마인드맵 제목이 아주 길어서 여러 줄로 자연스럽게 줄바꿈이 되어야 합니다 日本語と中文のテスト";
        var longWordTitle = new string('A', 700);
        var obj = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "s1",
                ["title"] = "Wrap",
                ["rootTopic"] = new JsonObject
                {
                    ["id"] = "r",
                    ["title"] = "Root",
                    ["children"] = new JsonObject
                    {
                        ["attached"] = new JsonArray
                        {
                            new JsonObject { ["id"] = "cjk", ["title"] = cjkTitle },
                            new JsonObject { ["id"] = "long", ["title"] = longWordTitle },
                        },
                    },
                },
            },
        };

        using var pages = Draw(WriteJsonXMind(obj.ToJsonString(), "wrap.xmind"));
        var root = Topic(pages, "Root");
        var cjk = Shapes(pages).Single(s => ShapeText(s).StartsWith("한국어", StringComparison.Ordinal));
        var longTopic = Shapes(pages).Single(s => ShapeText(s).StartsWith("AAAA", StringComparison.Ordinal));
        Assert.True(cjk.Bounds.Height > 2 * root.Bounds.Height / 1.5f, $"the CJK title wraps ({cjk.Bounds})");
        Assert.True(longTopic.Bounds.Width < 400 && longTopic.Bounds.Height > cjk.Bounds.Height, $"the long word wraps ({longTopic.Bounds})");
        Assert.True(longTopic.Text!.Area!.Value.Width <= longTopic.Bounds.Width, "the text stays inside its topic");
    }

    // ───────────────────────── Limits & hostile input ─────────────────────────

    [Fact]
    public void Too_many_topics_over_all_sheets_are_refused()
    {
        var children = new JsonArray();
        for (var i = 0; i < MindMapDrawing.MaxTopics; i++)
            children.Add(new JsonObject { ["id"] = $"t{i}", ["title"] = "x" });
        var json = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "s1",
                ["rootTopic"] = new JsonObject { ["id"] = "r", ["title"] = "Root", ["children"] = new JsonObject { ["attached"] = children } },
            },
        }.ToJsonString();
        Assert.Equal(DocumentLimits.ErrorKey, Refused(WriteJsonXMind(json, "many-topics.xmind")).ErrorKey);

        // The same count spread over sheets.
        var sheets = new JsonArray();
        for (var s = 0; s < 4; s++)
        {
            var kids = new JsonArray();
            for (var i = 0; i < MindMapDrawing.MaxTopics / 4; i++)
                kids.Add(new JsonObject { ["id"] = $"t{s}-{i}", ["title"] = "x" });
            sheets.Add(new JsonObject { ["id"] = $"s{s}", ["rootTopic"] = new JsonObject { ["id"] = $"r{s}", ["title"] = "R", ["children"] = new JsonObject { ["attached"] = kids } } });
        }
        Assert.Equal(DocumentLimits.ErrorKey, Refused(WriteJsonXMind(sheets.ToJsonString(), "many-sheets.xmind")).ErrorKey);
    }

    [Fact]
    public void Too_deep_json_and_xml_trees_are_refused()
    {
        // Topics nested a level deeper than the XML depth limit (2.x stopped at 64; the drawing reaches 512).
        var depth = DocumentLimits.Default.MaxXmlDepth + 1;
        var json = new StringBuilder("""[{"id":"s1","rootTopic":""");
        for (var d = 0; d <= depth; d++)
            json.Append($$"""{"id":"n{{d}}","title":"L{{d}}","children":{"attached":[""");
        json.Append("""{"id":"leaf","title":"Deep"}""");
        for (var d = 0; d <= depth; d++)
            json.Append("]}}");
        json.Append("}]");
        Assert.Equal(DocumentLimits.ErrorKey, Refused(WriteJsonXMind(json.ToString(), "deep-json.xmind")).ErrorKey);

        var sb = new StringBuilder("""<xmap-content xmlns="urn:xmind:xmap:xmlns:content:2.0"><sheet id="s1">""");
        for (var d = 0; d <= depth; d++)
            sb.Append($"""<topic id="t{d}"><title>L{d}</title><children><topics type="attached">""");
        for (var d = 0; d <= depth; d++)
            sb.Append("</topics></children></topic>");
        sb.Append("</sheet></xmap-content>");
        Assert.Equal(DocumentLimits.ErrorKey, Refused(WriteXmlXMind(sb.ToString(), "deep-xml.xmind")).ErrorKey);
    }

    [Fact]
    public void Too_many_relationships_are_refused()
    {
        var rels = new JsonArray();
        for (var i = 0; i <= MindMapDrawing.MaxMarks; i++)
            rels.Add(new JsonObject { ["id"] = $"rel{i}", ["end1Id"] = "a", ["end2Id"] = "b" });
        var json = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "s1",
                ["rootTopic"] = new JsonObject
                {
                    ["id"] = "a", ["title"] = "A",
                    ["children"] = new JsonObject { ["attached"] = new JsonArray { new JsonObject { ["id"] = "b", ["title"] = "B" } } },
                },
                ["relationships"] = rels,
            },
        }.ToJsonString();
        Assert.Equal(DocumentLimits.ErrorKey, Refused(WriteJsonXMind(json, "many-rels.xmind")).ErrorKey);
    }

    [Fact]
    public void Oversized_decompressed_zip_entry_is_refused()
    {
        // 65 MB of spaces packs into some 65 KB, past both the part limit and the inflate ratio.
        var path = Path.Combine(fx.NewFolder(), "bomb.xmind");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("content.json", CompressionLevel.SmallestSize);
            using var stream = entry.Open();
            var chunk = new byte[1024 * 1024];
            Array.Fill(chunk, (byte)' ');
            for (var i = 0; i < 65; i++)
                stream.Write(chunk);
        }

        Assert.Equal(DocumentLimits.TooLargeKey, Refused(path).ErrorKey);
    }

    [Fact]
    public async Task Not_a_zip_and_missing_content_and_broken_json_are_refused()
    {
        var notZip = Path.Combine(fx.NewFolder(), "plain.xmind");
        await File.WriteAllTextAsync(notZip, "not a zip file at all", Ct);
        Assert.Equal(MindMapReader.NotXMindKey, (await FailAsync(notZip)).ErrorKey);

        // Even when Thumbnails/thumbnail.png exists, missing content.json / content.xml is refused (never copied).
        var onlyThumb = WriteZip("thumb-only.xmind",
            ("Thumbnails/thumbnail.png", EbookBuilders.Png(64, 64, MagickColors.SteelBlue)));
        Assert.Equal(MindMapReader.NotXMindKey, (await FailAsync(onlyThumb, "png")).ErrorKey);

        var brokenJson = WriteJsonXMind("{ not valid json !!!", "broken.xmind");
        Assert.Equal(MindMapReader.NotXMindKey, (await FailAsync(brokenJson)).ErrorKey);

        var emptyJson = WriteJsonXMind("[]", "empty.xmind");
        Assert.Equal(MindMapReader.EmptyKey, (await FailAsync(emptyJson)).ErrorKey);
    }

    [Fact]
    public async Task Lone_surrogate_in_content_json_is_refused_as_damaged()
    {
        foreach (var (json, name) in new[]
                 {
                     ("""[{"id":"s1","title":"Bad \ud800 Sheet","rootTopic":{"id":"r","title":"Root"}}]""", "surrogate-sheet.xmind"),
                     ("""[{"id":"s1","title":"Sheet","rootTopic":{"id":"r","title":"Bad \ud800 Topic"}}]""", "surrogate-topic.xmind"),
                     ("""[{"id":"s1","title":"Sheet","rootTopic":{"id":"r","title":"Root","labels":"Bad \ud800"}}]""", "surrogate-label-single.xmind"),
                     ("""[{"id":"s1","title":"Sheet","rootTopic":{"id":"r","title":"Root","labels":["ok","Bad \udc00"]}}]""", "surrogate-label-array.xmind"),
                 })
        {
            var input = WriteJsonXMind(json, name);
            Assert.Equal(MindMapReader.NotXMindKey, Refused(input).ErrorKey);
            Assert.Equal(MindMapReader.NotXMindKey, (await FailAsync(input)).ErrorKey);
        }

        // A whole pair, and an escaped backslash before a u, are text.
        Assert.False(MindMapReader.LoneSurrogate("""["\ud83d\ude00 smile", "\\ud800 is a name"]"""u8));
        Assert.True(MindMapReader.LoneSurrogate("""["\ud83d"]"""u8));
    }

    [Fact]
    public async Task Password_protected_xmind_archives_are_refused_with_the_reason()
    {
        var zenEncrypted = WriteZip("enc-zen.xmind",
            ("manifest.json", Encoding.UTF8.GetBytes("""
                {
                  "file-entries": {
                    "content.json": {
                      "encryptionData": { "algorithm": "AES/CBC/PKCS5Padding" }
                    }
                  }
                }
                """)),
            ("content.json", [0x01, 0x02, 0x03, 0x04]));
        Assert.Equal(MindMapReader.PasswordKey, (await FailAsync(zenEncrypted)).ErrorKey);

        var legacyEncrypted = WriteZip("enc-legacy.xmind",
            ("META-INF/manifest.xml", Encoding.UTF8.GetBytes("""
                <manifest xmlns="urn:xmind:xmap:xmlns:manifest:1.0">
                  <file-entry full-path="content.xml">
                    <encryption-data algorithm-name="AES/CBC/PKCS5Padding"/>
                  </file-entry>
                </manifest>
                """)),
            ("content.xml", [0x01, 0x02, 0x03, 0x04]));
        Assert.Equal(MindMapReader.PasswordKey, (await FailAsync(legacyEncrypted)).ErrorKey);
    }

    [Fact]
    public void Dtd_in_content_xml_is_refused()
    {
        var dtdXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE xmap-content [
              <!ENTITY xxe SYSTEM "file:///etc/passwd">
            ]>
            <xmap-content xmlns="urn:xmind:xmap:xmlns:content:2.0">
              <sheet id="s1"><topic id="r"><title>&xxe;</title></topic></sheet>
            </xmap-content>
            """;
        Assert.Equal(MindMapReader.NotXMindKey, Refused(WriteXmlXMind(dtdXml, "dtd.xmind")).ErrorKey);
    }

    // ───────────────────────── Existing output ─────────────────────────

    [Fact]
    public async Task A_failed_conversion_leaves_existing_output_untouched()
    {
        var folder = fx.NewFolder();
        var broken = Path.Combine(folder, "diagram.xmind");
        await File.WriteAllTextAsync(broken, "corrupt", Ct);
        var existingSvg = Path.Combine(folder, "diagram.svg");
        const string sentinel = "<svg><!-- keep me --></svg>";
        await File.WriteAllTextAsync(existingSvg, sentinel, new UTF8Encoding(false), Ct);

        var preset = new Preset
        {
            TargetFormat = "svg",
            Output = { Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([broken], preset);
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal(sentinel, await File.ReadAllTextAsync(existingSvg, Ct));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }
}
