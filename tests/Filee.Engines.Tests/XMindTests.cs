// XMind mind map (.xmind, #1004) reader, layout and conversion tests: XMind Zen/2020+ (content.json), XMind 8
// (content.xml + styles.xml), precedence when both exist, multi-sheet stacking, structure variants, CJK & long-title
// wrapping/truncation, security/budget caps (topics, depth, sheets, relationships, zip bomb, DTD, encryption, corrupt
// files) and atomic output preservation on failure. Every input is built in memory here.

using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Vector.XMind;
using ImageMagick;
using PdfSharp.Pdf.IO;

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

    private async Task<string> ConvertAsync(string input, string target, Preset? preset = null)
    {
        var p = preset ?? new Preset { TargetFormat = target };
        p.TargetFormat = target;
        var job = await fx.ConvertAsync([input], p);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    private async Task<FileResult> FailAsync(string input, string target = "pdf")
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.NotEqual(JobState.Completed, job.State);
        return job.Files.Single();
    }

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

    // ───────────────────────── Core rendering: JSON & XML ─────────────────────────

    [Fact]
    public async Task Content_json_renders_to_svg_pdf_and_png_with_escaped_titles_and_extras()
    {
        var input = WriteJsonXMind(MakeRichContentJson());

        var svg = XMindSvg.RenderFile(input, Ct);
        Assert.StartsWith("<svg ", svg);
        Assert.Contains("Product Plan &lt;2026&gt; &amp; Beyond", svg);
        Assert.Contains("Research &amp; Discovery", svg);
        Assert.Contains("Depth Three Leaf", svg);
        Assert.Contains("Engineering &lt;Core&gt;", svg);
        Assert.Contains("Floating Reminder", svg);
        Assert.Contains("Detached Child", svg);
        Assert.Contains("informs &lt;design&gt;", svg);
        Assert.DoesNotContain(">skipped<", svg); // relationship with missing endpoint is skipped
        Assert.Contains("Q1", svg);
        Assert.Contains("priority", svg);
        Assert.Contains("https://example.invalid/spec", svg);
        Assert.Contains("#1D4ED8", svg);
        Assert.Contains("#FEF3C7", svg);
        Assert.Contains("#B45309", svg);
        Assert.Contains("stroke-dasharray=\"6 4\"", svg); // relationship arc

        var pdfPath = await ConvertAsync(input, "pdf");
        var pdfBytes = await File.ReadAllBytesAsync(pdfPath, Ct);
        Assert.True(pdfBytes.Length > 500, "PDF should be non-empty");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));

        var pngPath = await ConvertAsync(input, "png");
        using var png = new MagickImage(pngPath);
        Assert.Equal(MagickFormat.Png, png.Format);
        Assert.True(png.Width >= 200 && png.Height >= 150, $"Unexpected PNG size {png.Width}x{png.Height}");
    }

    [Fact]
    public async Task Xmind8_content_xml_renders_same_titles_to_svg_pdf_and_png()
    {
        var input = WriteXmlXMind(MakeRichContentXml(), "xmind8.xmind",
            ("styles.xml", Encoding.UTF8.GetBytes(MakeStylesXml())));

        var svg = XMindSvg.RenderFile(input, Ct);
        Assert.Contains("Product Plan &lt;2026&gt; &amp; Beyond", svg);
        Assert.Contains("Research &amp; Discovery", svg);
        Assert.Contains("Depth Three Leaf", svg);
        Assert.Contains("Engineering &lt;Core&gt;", svg);
        Assert.Contains("Floating Reminder", svg);
        Assert.Contains("Detached Child", svg);
        Assert.Contains("informs &lt;design&gt;", svg);
        Assert.Contains("Q1", svg);
        Assert.Contains("https://example.invalid/spec", svg);
        Assert.Contains("#1D4ED8", svg);

        var pdfPath = await ConvertAsync(input, "pdf");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString((await File.ReadAllBytesAsync(pdfPath, Ct))[..5]));

        var pngPath = await ConvertAsync(input, "png");
        using var png = new MagickImage(pngPath);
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

        var svg = XMindSvg.RenderFile(input, Ct);
        Assert.Contains("Modern Zen Topic", svg);
        Assert.DoesNotContain("Please open with newer XMind", svg);
    }

    [Fact]
    public async Task Multi_sheet_workbook_stacks_sheets_top_to_bottom_under_sheet_titles()
    {
        var json = """
            [
              {
                "id": "s1",
                "title": "First Sheet Title",
                "rootTopic": {
                  "id": "r1",
                  "title": "Alpha Root",
                  "children": { "attached": [ { "id": "a1", "title": "Alpha Child" } ] }
                }
              },
              {
                "id": "s2",
                "title": "Second Sheet Title",
                "rootTopic": {
                  "id": "r2",
                  "title": "Beta Root",
                  "children": { "attached": [ { "id": "b1", "title": "Beta Child" } ] }
                }
              }
            ]
            """;
        var input = WriteJsonXMind(json, "multi.xmind");
        var workbook = XMindFile.Read(input, Ct);
        var layout = XMindLayout.Build(workbook, Ct);

        Assert.Equal(2, layout.Sheets.Count);
        Assert.True(layout.Sheets[1].OffsetY > layout.Sheets[0].OffsetY + layout.Sheets[0].Sheet.Height,
            "Second sheet should be stacked below the first sheet with a gap");

        var svg = XMindSvg.Render(workbook, Ct);
        Assert.Contains("First Sheet Title", svg);
        Assert.Contains("Second Sheet Title", svg);
        Assert.Contains("Alpha Root", svg);
        Assert.Contains("Beta Root", svg);

        var pngPath = await ConvertAsync(input, "png");
        using var png = new MagickImage(pngPath);
        Assert.True(png.Width > 100 && png.Height > 100);
    }

    [Fact]
    public void Route_planner_uses_direct_edge_for_pdf_and_svg_for_png()
    {
        var planner = fx.Catalog.CreatePlanner();
        Assert.Equal(["pdf"], planner.Plan("xmind", "pdf")!.Steps.Select(s => s.To));
        Assert.Equal(["svg", "png"], planner.Plan("xmind", "png")!.Steps.Select(s => s.To));
    }

    [Fact]
    public async Task Multi_sheet_workbook_converts_to_one_pdf_page_per_sheet()
    {
        var threeSheetJson = """
            [
              {
                "id": "s1",
                "title": "Sheet One",
                "rootTopic": {
                  "id": "r1",
                  "title": "Alpha Root",
                  "children": { "attached": [ { "id": "a1", "title": "Alpha Child" } ] }
                }
              },
              {
                "id": "s2",
                "title": "Sheet Two",
                "rootTopic": {
                  "id": "r2",
                  "title": "Beta Root",
                  "children": { "attached": [ { "id": "b1", "title": "Beta Child" } ] }
                }
              },
              {
                "id": "s3",
                "title": "Sheet Three",
                "rootTopic": {
                  "id": "r3",
                  "title": "Gamma Root",
                  "children": { "attached": [ { "id": "g1", "title": "Gamma Child" } ] }
                }
              }
            ]
            """;
        var threeSheetInput = WriteJsonXMind(threeSheetJson, "three-sheets.xmind");
        var threePagePdf = await ConvertAsync(threeSheetInput, "pdf");
        using (var pdf = PdfReader.Open(threePagePdf, PdfDocumentOpenMode.Import))
            Assert.Equal(3, pdf.PageCount);

        // SVG output stays unchanged: all three sheets stacked into one drawing.
        var svgPath = await ConvertAsync(threeSheetInput, "svg");
        var svg = await File.ReadAllTextAsync(svgPath, Ct);
        Assert.Contains("Sheet One", svg);
        Assert.Contains("Sheet Two", svg);
        Assert.Contains("Sheet Three", svg);
        Assert.Contains("Alpha Root", svg);
        Assert.Contains("Beta Root", svg);
        Assert.Contains("Gamma Root", svg);

        // A one-sheet workbook produces a one-page PDF.
        var oneSheetInput = WriteJsonXMind(MakeRichContentJson(), "one-sheet.xmind");
        var onePagePdf = await ConvertAsync(oneSheetInput, "pdf");
        using (var pdf = PdfReader.Open(onePagePdf, PdfDocumentOpenMode.Import))
            Assert.Equal(1, pdf.PageCount);
    }

    [Theory]
    [InlineData("org.xmind.ui.logic.right", "LogicRight")]
    [InlineData("org.xmind.ui.logic.left", "LogicLeft")]
    [InlineData("org.xmind.ui.org-chart.down", "OrgChartDown")]
    [InlineData("org.xmind.ui.unknown.future", "BalancedMap")]
    public void Structure_variants_lay_out_in_expected_directions(string structureClass, string expectedName)
    {
        var expected = Enum.Parse<XMindStructure>(expectedName);
        var json = $$"""
            [{
              "id": "s1",
              "title": "Sheet",
              "rootTopic": {
                "id": "r",
                "title": "Root",
                "structureClass": "{{structureClass}}",
                "children": {
                  "attached": [
                    { "id": "c1", "title": "One" },
                    { "id": "c2", "title": "Two" }
                  ]
                }
              }
            }]
            """;
        var input = WriteJsonXMind(json, "struct.xmind");
        var workbook = XMindFile.Read(input, Ct);
        Assert.Equal(expected, workbook.Sheets[0].Structure);

        var layout = XMindLayout.Build(workbook, Ct);
        var topics = layout.Sheets[0].Sheet.Topics;
        var root = topics.Single(t => t.Id == "r");
        var c1 = topics.Single(t => t.Id == "c1");
        var c2 = topics.Single(t => t.Id == "c2");

        switch (expected)
        {
            case XMindStructure.LogicRight:
                Assert.True(c1.X > root.Right && c2.X > root.Right);
                break;
            case XMindStructure.LogicLeft:
                Assert.True(c1.Right < root.X && c2.Right < root.X);
                break;
            case XMindStructure.OrgChartDown:
                Assert.True(c1.Y > root.Bottom && c2.Y > root.Bottom);
                break;
            case XMindStructure.BalancedMap:
                Assert.True((c1.X > root.Right && c2.Right < root.X) || (c2.X > root.Right && c1.Right < root.X));
                break;
        }
    }

    // ───────────────────────── Text wrapping & truncation ─────────────────────────

    [Fact]
    public void Cjk_and_long_titles_wrap_and_titles_past_cap_are_cut_with_ellipsis()
    {
        var cjkTitle = "한국어 마인드맵 제목이 아주 길어서 여러 줄로 자연스럽게 줄바꿈이 되어야 합니다 日本語と中文のテスト";
        var longWordTitle = new string('A', XMindFile.MaxTitleLength + 200);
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
                        }
                    }
                }
            }
        };

        var input = WriteJsonXMind(obj.ToJsonString(), "wrap.xmind");
        var workbook = XMindFile.Read(input, Ct);
        var longTopic = workbook.Sheets[0].Root.Children[1];
        Assert.Equal(XMindFile.MaxTitleLength + 1, longTopic.Title.Length);
        Assert.EndsWith("\u2026", longTopic.Title);

        var layout = XMindLayout.Build(workbook, Ct);
        var cjkPlaced = layout.Sheets[0].Sheet.Topics.Single(t => t.Id == "cjk");
        var longPlaced = layout.Sheets[0].Sheet.Topics.Single(t => t.Id == "long");
        Assert.True(cjkPlaced.TitleLines.Count >= 2, $"Expected CJK title to wrap, got {cjkPlaced.TitleLines.Count} line(s)");
        Assert.True(longPlaced.TitleLines.Count >= 2, $"Expected long title to wrap, got {longPlaced.TitleLines.Count} line(s)");
        Assert.True(longPlaced.TitleLines.Count <= 8, "Wrapped lines should stay capped");

        var svg = XMindSvg.Render(workbook, Ct);
        Assert.Contains("한국어", svg);
        Assert.Contains("\u2026", svg);
    }

    // ───────────────────────── Caps & hostile input refusals ─────────────────────────

    [Fact]
    public void Too_many_topics_is_refused()
    {
        var children = new JsonArray();
        for (var i = 0; i < XMindFile.MaxTopics; i++)
            children.Add(new JsonObject { ["id"] = $"t{i}", ["title"] = "x" });
        // +1 for rootTopic => MaxTopics + 1 topics
        var json = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "s1",
                ["rootTopic"] = new JsonObject
                {
                    ["id"] = "r",
                    ["title"] = "Root",
                    ["children"] = new JsonObject { ["attached"] = children }
                }
            }
        }.ToJsonString();

        var input = WriteJsonXMind(json, "many-topics.xmind");
        var ex = Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(input, Ct));
        Assert.Equal("error.document_too_large", ex.ErrorKey);
    }

    [Fact]
    public void Too_deep_json_and_xml_trees_are_refused()
    {
        // Build depth 65 (MaxTopicDepth is 64) in JSON.
        var leaf = new JsonObject { ["id"] = "leaf", ["title"] = "Deep" };
        var current = leaf;
        for (var d = XMindFile.MaxTopicDepth; d >= 0; d--)
        {
            current = new JsonObject
            {
                ["id"] = $"n{d}",
                ["title"] = $"L{d}",
                ["children"] = new JsonObject { ["attached"] = new JsonArray { current } }
            };
        }
        var json = new JsonArray { new JsonObject { ["id"] = "s1", ["rootTopic"] = current } }.ToJsonString();
        var jsonInput = WriteJsonXMind(json, "deep-json.xmind");
        Assert.Equal("error.document_too_large",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(jsonInput, Ct)).ErrorKey);

        // Same in content.xml.
        var sb = new StringBuilder();
        sb.Append("""<xmap-content xmlns="urn:xmind:xmap:xmlns:content:2.0"><sheet id="s1">""");
        for (var d = 0; d <= XMindFile.MaxTopicDepth + 1; d++)
            sb.Append($"""<topic id="t{d}"><title>L{d}</title><children><topics type="attached">""");
        for (var d = 0; d <= XMindFile.MaxTopicDepth + 1; d++)
            sb.Append("</topics></children></topic>");
        sb.Append("</sheet></xmap-content>");
        var xmlInput = WriteXmlXMind(sb.ToString(), "deep-xml.xmind");
        Assert.Equal("error.document_too_large",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(xmlInput, Ct)).ErrorKey);
    }

    [Fact]
    public void Too_many_sheets_and_too_many_relationships_are_refused()
    {
        var sheets = new JsonArray();
        for (var i = 0; i <= XMindFile.MaxSheets; i++)
            sheets.Add(new JsonObject { ["id"] = $"s{i}", ["rootTopic"] = new JsonObject { ["id"] = $"r{i}", ["title"] = "x" } });
        var sheetsInput = WriteJsonXMind(sheets.ToJsonString(), "many-sheets.xmind");
        Assert.Equal("error.document_too_large",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(sheetsInput, Ct)).ErrorKey);

        var rels = new JsonArray();
        for (var i = 0; i <= XMindFile.MaxRelationships; i++)
            rels.Add(new JsonObject { ["id"] = $"rel{i}", ["end1Id"] = "a", ["end2Id"] = "b" });
        var relJson = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "s1",
                ["rootTopic"] = new JsonObject { ["id"] = "a", ["title"] = "A" },
                ["relationships"] = rels
            }
        }.ToJsonString();
        var relInput = WriteJsonXMind(relJson, "many-rels.xmind");
        Assert.Equal("error.document_too_large",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(relInput, Ct)).ErrorKey);
    }

    [Fact]
    public void Oversized_decompressed_zip_entry_is_refused()
    {
        // 65 MB of spaces compresses down to ~65 KB inside the ZIP, triggering the 64 MB content cap.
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

        Assert.Equal("error.document_too_large",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(path, Ct)).ErrorKey);
    }

    [Fact]
    public async Task Not_a_zip_and_missing_content_and_broken_json_are_refused()
    {
        var notZip = Path.Combine(fx.NewFolder(), "plain.xmind");
        await File.WriteAllTextAsync(notZip, "not a zip file at all", Ct);
        Assert.Equal("error.xmind_not_xmind", (await FailAsync(notZip)).ErrorKey);

        // Even when Thumbnails/thumbnail.png exists, missing content.json / content.xml is refused (never copied).
        var onlyThumb = WriteZip("thumb-only.xmind",
            ("Thumbnails/thumbnail.png", EbookBuilders.Png(64, 64, MagickColors.SteelBlue)));
        Assert.Equal("error.xmind_not_xmind", (await FailAsync(onlyThumb, "png")).ErrorKey);

        var brokenJson = WriteJsonXMind("{ not valid json !!!", "broken.xmind");
        Assert.Equal("error.xmind_not_xmind", (await FailAsync(brokenJson)).ErrorKey);

        var emptyJson = WriteJsonXMind("[]", "empty.xmind");
        Assert.Equal("error.xmind_empty", (await FailAsync(emptyJson)).ErrorKey);
    }

    [Fact]
    public async Task Lone_surrogate_in_content_json_is_refused_as_damaged()
    {
        var sheetTitleSurrogate = WriteJsonXMind(
            """[{"id":"s1","title":"Bad \ud800 Sheet","rootTopic":{"id":"r","title":"Root"}}]""",
            "surrogate-sheet.xmind");
        Assert.Equal("error.xmind_not_xmind",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(sheetTitleSurrogate, Ct)).ErrorKey);
        Assert.Equal("error.xmind_not_xmind", (await FailAsync(sheetTitleSurrogate)).ErrorKey);

        var topicTitleSurrogate = WriteJsonXMind(
            """[{"id":"s1","title":"Sheet","rootTopic":{"id":"r","title":"Bad \ud800 Topic"}}]""",
            "surrogate-topic.xmind");
        Assert.Equal("error.xmind_not_xmind",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(topicTitleSurrogate, Ct)).ErrorKey);
        Assert.Equal("error.xmind_not_xmind", (await FailAsync(topicTitleSurrogate)).ErrorKey);

        var singleLabelSurrogate = WriteJsonXMind(
            """[{"id":"s1","title":"Sheet","rootTopic":{"id":"r","title":"Root","labels":"Bad \ud800"}}]""",
            "surrogate-label-single.xmind");
        Assert.Equal("error.xmind_not_xmind",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(singleLabelSurrogate, Ct)).ErrorKey);

        var arrayLabelSurrogate = WriteJsonXMind(
            """[{"id":"s1","title":"Sheet","rootTopic":{"id":"r","title":"Root","labels":["ok","Bad \ud800"]}}]""",
            "surrogate-label-array.xmind");
        Assert.Equal("error.xmind_not_xmind",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(arrayLabelSurrogate, Ct)).ErrorKey);
    }

    [Fact]
    public async Task Encrypted_xmind_archives_are_refused_honestly()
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
        Assert.Equal("error.xmind_encrypted", (await FailAsync(zenEncrypted)).ErrorKey);

        var legacyEncrypted = WriteZip("enc-legacy.xmind",
            ("META-INF/manifest.xml", Encoding.UTF8.GetBytes("""
                <manifest xmlns="urn:xmind:xmap:xmlns:manifest:1.0">
                  <file-entry full-path="content.xml">
                    <encryption-data algorithm-name="AES/CBC/PKCS5Padding"/>
                  </file-entry>
                </manifest>
                """)),
            ("content.xml", [0x01, 0x02, 0x03, 0x04]));
        Assert.Equal("error.xmind_encrypted", (await FailAsync(legacyEncrypted)).ErrorKey);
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
        var input = WriteXmlXMind(dtdXml, "dtd.xmind");
        Assert.Equal("error.xmind_not_xmind",
            Assert.Throws<ConversionRefusedException>(() => XMindFile.Read(input, Ct)).ErrorKey);
    }

    // ───────────────────────── Atomic output preservation ─────────────────────────

    [Fact]
    public async Task Failed_conversion_and_mid_write_failure_leave_existing_output_untouched()
    {
        // 1. End-to-end conversion failure with Overwrite conflict policy leaves existing SVG intact.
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

        // 2. Direct failure inside WriteAtomically (temp-then-move) leaves existing file untouched and cleans up .tmp.
        Assert.Throws<IOException>(() => XMindSvg.WriteAtomically(existingSvg, stream =>
        {
            stream.Write("<svg>partial"u8);
            throw new IOException("simulated disk failure");
        }, Ct));

        Assert.Equal(sentinel, await File.ReadAllTextAsync(existingSvg, Ct));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }
}
