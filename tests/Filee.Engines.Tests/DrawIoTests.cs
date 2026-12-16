// draw.io diagram (.drawio, .dio) reader and SVG / PNG / PDF conversion tests (#1220).
// Every fixture is constructed inline: plain <mxGraphModel>, compressed <mxfile> (base64 + raw DEFLATE + URL-encoding),
// groups/containers, hidden layers, multi-page diagrams, shapes, styles, edges, Turkish locale safety, refusals
// (non-draw.io XML, broken base64, deflate bomb, NaN/huge coordinates, parent cycles, too many cells, DTD/entities),
// and atomic write preservation on failure.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Vector;
using Filee.Engines.Vector.DrawIo;
using ImageMagick;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class DrawIoTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly XNamespace SvgNs = "http://www.w3.org/2000/svg";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Builds a rich plain &lt;mxGraphModel&gt; with rect, rounded rect, ellipse, rhombus, text, HTML label, and an edge with a waypoint and arrow.</summary>
    private static string MakePlainModel() =>
        """
        <mxGraphModel dx="800" dy="600" grid="1">
          <root>
            <mxCell id="0" />
            <mxCell id="1" parent="0" />
            <mxCell id="rect1" value="Start" style="fillColor=#dae8fc;strokeColor=#6c8ebf;strokeWidth=2;" vertex="1" parent="1">
              <mxGeometry x="20" y="30" width="120" height="60" as="geometry" />
            </mxCell>
            <mxCell id="round1" value="Line 1&lt;br&gt;Line 2 &amp;amp; More" style="rounded=1;whiteSpace=wrap;html=1;fillColor=#d5e8d4;strokeColor=#82b366;fontStyle=1;" vertex="1" parent="1">
              <mxGeometry x="200" y="30" width="140" height="60" as="geometry" />
            </mxCell>
            <mxCell id="ell1" value="Circle" style="ellipse;whiteSpace=wrap;html=1;fillColor=#ffe6cc;strokeColor=#d79b00;" vertex="1" parent="1">
              <mxGeometry x="20" y="150" width="100" height="80" as="geometry" />
            </mxCell>
            <mxCell id="rhomb1" value="Check?" style="rhombus;whiteSpace=wrap;html=1;fillColor=#fff2cc;strokeColor=#d6b656;" vertex="1" parent="1">
              <mxGeometry x="210" y="140" width="120" height="90" as="geometry" />
            </mxCell>
            <mxCell id="txt1" value="Note text" style="text;html=1;align=left;verticalAlign=top;fontColor=#333333;fontSize=14;" vertex="1" parent="1">
              <mxGeometry x="380" y="40" width="100" height="30" as="geometry" />
            </mxCell>
            <mxCell id="edge1" value="next" style="endArrow=classic;strokeColor=#ff0000;strokeWidth=2;html=1;" edge="1" parent="1" source="rect1" target="round1">
              <mxGeometry relative="1" as="geometry">
                <Array as="points">
                  <mxPoint x="170" y="10" />
                </Array>
              </mxGeometry>
            </mxCell>
          </root>
        </mxGraphModel>
        """;

    /// <summary>Compresses an &lt;mxGraphModel&gt; XML string the way draw.io does: encodeURIComponent → raw DEFLATE → base64.</summary>
    private static string CompressModel(string modelXml)
    {
        var urlEncoded = Uri.EscapeDataString(modelXml);
        var rawBytes = Encoding.UTF8.GetBytes(urlEncoded);
        using var ms = new MemoryStream();
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(rawBytes, 0, rawBytes.Length);
        return Convert.ToBase64String(ms.ToArray());
    }

    private static string WrapMxFile(params (string Name, string InnerContent)[] diagrams)
    {
        var sb = new StringBuilder();
        sb.Append("""<mxfile host="app.diagrams.net">""");
        for (var i = 0; i < diagrams.Length; i++)
        {
            var (name, content) = diagrams[i];
            sb.Append($"""<diagram id="d{i + 1}" name="{name}">""");
            sb.Append(content);
            sb.Append("</diagram>");
        }
        sb.Append("</mxfile>");
        return sb.ToString();
    }

    private string WriteFile(string content, string name = "diagram.drawio")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        return job.Outputs.Single();
    }

    // ───────────────────────── Plain & Compressed Diagrams ─────────────────────────

    [Fact]
    public void Plain_mxGraphModel_renders_shapes_colours_labels_arrow_marker_and_viewBox()
    {
        var file = DrawIoFile.Parse(MakePlainModel(), Ct);
        var svgText = DrawIoSvg.RenderFirstPage(file, Ct);

        var doc = XDocument.Parse(svgText);
        var root = doc.Root!;
        Assert.Equal(SvgNs + "svg", root.Name);

        // ViewBox must equal bounding box + Margin on all four sides.
        var vb = root.Attribute("viewBox")!.Value.Split(' ').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(4, vb.Length);
        var svgW = double.Parse(root.Attribute("width")!.Value, CultureInfo.InvariantCulture);
        var svgH = double.Parse(root.Attribute("height")!.Value, CultureInfo.InvariantCulture);
        Assert.Equal(vb[2], svgW, precision: 2);
        Assert.Equal(vb[3], svgH, precision: 2);
        // Outermost shapes span x: [19, 480], y: [-1.2 (edge label above waypoint y=10), 230.5], plus Margin (16).
        Assert.InRange(vb[0], -10, 10);
        Assert.InRange(vb[1], -25, 0);
        Assert.True(svgW >= 460 + 2 * DrawIoSvg.Margin - 2);
        Assert.True(svgH >= 220 + 2 * DrawIoSvg.Margin - 2);

        // White background rect + rectangle + rounded rectangle.
        var rects = root.Descendants(SvgNs + "rect").ToList();
        Assert.Contains(rects, r => r.Attribute("fill")?.Value == "#ffffff" && r.Attribute("width")?.Value == root.Attribute("width")?.Value);
        Assert.Contains(rects, r =>
            r.Attribute("x")?.Value == "20"
            && r.Attribute("y")?.Value == "30"
            && r.Attribute("width")?.Value == "120"
            && r.Attribute("height")?.Value == "60"
            && r.Attribute("fill")?.Value == "#dae8fc"
            && r.Attribute("stroke")?.Value == "#6c8ebf");
        Assert.Contains(rects, r =>
            r.Attribute("x")?.Value == "200"
            && r.Attribute("y")?.Value == "30"
            && r.Attribute("rx") is not null
            && r.Attribute("fill")?.Value == "#d5e8d4"
            && r.Attribute("stroke")?.Value == "#82b366");

        // Ellipse at (20, 150, 100×80) → cx=70, cy=190, rx=50, ry=40.
        var ellipse = Assert.Single(root.Descendants(SvgNs + "ellipse"));
        Assert.Equal(("70", "190", "50", "40", "#ffe6cc"),
            (ellipse.Attribute("cx")?.Value, ellipse.Attribute("cy")?.Value, ellipse.Attribute("rx")?.Value, ellipse.Attribute("ry")?.Value, ellipse.Attribute("fill")?.Value));

        // Rhombus polygon with #fff2cc fill.
        var polygon = Assert.Single(root.Descendants(SvgNs + "polygon"));
        Assert.Equal("#fff2cc", polygon.Attribute("fill")?.Value);
        Assert.Equal("270,140 330,185 270,230 210,185", polygon.Attribute("points")?.Value);

        // Text cell has no border/fill rect of its own (only text).
        Assert.DoesNotContain(rects, r => r.Attribute("x")?.Value == "380" && r.Attribute("y")?.Value == "40");

        // Labels including html=1 with <br> split into two <text> lines and decoded entity '&'.
        var texts = root.Descendants(SvgNs + "text").Select(t => t.Value).ToList();
        Assert.Contains("Start", texts);
        Assert.Contains("Line 1", texts);
        Assert.Contains("Line 2 & More", texts);
        Assert.Contains("Circle", texts);
        Assert.Contains("Check?", texts);
        Assert.Contains("Note text", texts);
        Assert.Contains("next", texts);

        // Arrow <marker> in <defs> and edge <path> referencing it with waypoint (170, 10).
        var marker = Assert.Single(root.Descendants(SvgNs + "marker"));
        var markerId = marker.Attribute("id")!.Value;
        var edgePath = root.Descendants(SvgNs + "path").Single(p => p.Attribute("marker-end")?.Value == $"url(#{markerId})");
        Assert.Equal("#ff0000", edgePath.Attribute("stroke")?.Value);
        Assert.Contains("170 10", edgePath.Attribute("d")!.Value);
    }

    [Fact]
    public void Compressed_mxfile_produces_identical_svg_to_plain_mxGraphModel()
    {
        var plainXml = MakePlainModel();
        var plainSvg = DrawIoSvg.RenderFirstPage(DrawIoFile.Parse(plainXml, Ct), Ct);

        var compressedFile = WrapMxFile(("Page-1", CompressModel(plainXml)));
        var compressedSvg = DrawIoSvg.RenderFirstPage(DrawIoFile.Parse(compressedFile, Ct), Ct);

        Assert.Equal(plainSvg, compressedSvg);
    }

    [Fact]
    public void Group_offsets_accumulate_hidden_layers_are_skipped_and_svg_uses_first_page()
    {
        var page1 = """
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
                <mxCell id="layerHidden" value="Hidden Layer" parent="0" visible="0" />
                <mxCell id="grp" value="" style="group" vertex="1" parent="1">
                  <mxGeometry x="100" y="50" width="200" height="150" as="geometry" />
                </mxCell>
                <mxCell id="subgrp" value="" style="group" vertex="1" parent="grp">
                  <mxGeometry x="25" y="15" width="100" height="80" as="geometry" />
                </mxCell>
                <mxCell id="child" value="Nested" style="fillColor=#cccccc;strokeColor=#000000;" vertex="1" parent="subgrp">
                  <mxGeometry x="10" y="20" width="80" height="40" as="geometry" />
                </mxCell>
                <mxCell id="secret" value="SHOULD_NOT_APPEAR" style="fillColor=#ff0000;" vertex="1" parent="layerHidden">
                  <mxGeometry x="500" y="500" width="100" height="50" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;

        var page2 = """
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
                <mxCell id="p2box" value="SECOND_PAGE_ONLY" style="fillColor=#00ff00;" vertex="1" parent="1">
                  <mxGeometry x="10" y="10" width="100" height="50" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;

        var mxFile = WrapMxFile(("First", page1), ("Second", CompressModel(page2)));
        var parsed = DrawIoFile.Parse(mxFile, Ct);
        Assert.Equal(2, parsed.Pages.Count);

        var svgText = DrawIoSvg.RenderFirstPage(parsed, Ct);
        var doc = XDocument.Parse(svgText);
        var root = doc.Root!;

        // Accumulated position: (100+25+10, 50+15+20) = (135, 85).
        var childRect = root.Descendants(SvgNs + "rect").Single(r => r.Attribute("fill")?.Value == "#cccccc");
        Assert.Equal(("135", "85", "80", "40"),
            (childRect.Attribute("x")?.Value, childRect.Attribute("y")?.Value, childRect.Attribute("width")?.Value, childRect.Attribute("height")?.Value));

        // Hidden layer and page 2 content must not appear in page-1 SVG.
        Assert.DoesNotContain("SHOULD_NOT_APPEAR", svgText);
        Assert.DoesNotContain("SECOND_PAGE_ONLY", svgText);
        Assert.Contains("Nested", svgText);
    }

    [Fact]
    public void Extended_shapes_styles_orthogonal_edges_and_data_images_render_cleanly()
    {
        // Minimal 1×1 transparent PNG in base64.
        const string tinyPngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

        var xml = $"""
            <mxGraphModel background="#f8f9fa">
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
                <mxCell id="tri" value="Tri" style="shape=triangle;fillColor=#e1d5e7;strokeColor=#9673a6;" vertex="1" parent="1">
                  <mxGeometry x="10" y="10" width="80" height="60" as="geometry" />
                </mxCell>
                <mxCell id="hex" value="Hex" style="shape=hexagon;fillColor=#f8cecc;strokeColor=#b85450;dashed=1;opacity=50;" vertex="1" parent="1">
                  <mxGeometry x="120" y="10" width="90" height="60" as="geometry" />
                </mxCell>
                <mxCell id="cyl" value="DB" style="shape=cylinder3;fillColor=#dae8fc;strokeColor=#6c8ebf;" vertex="1" parent="1">
                  <mxGeometry x="240" y="10" width="70" height="80" as="geometry" />
                </mxCell>
                <mxCell id="para" value="IO" style="shape=parallelogram;fillColor=#d5e8d4;strokeColor=#82b366;" vertex="1" parent="1">
                  <mxGeometry x="340" y="10" width="100" height="50" as="geometry" />
                </mxCell>
                <mxCell id="proc" value="Sub" style="shape=process;fillColor=#fff2cc;strokeColor=#d6b656;" vertex="1" parent="1">
                  <mxGeometry x="10" y="110" width="100" height="50" as="geometry" />
                </mxCell>
                <mxCell id="doc" value="Doc" style="shape=document;fillColor=#ffffff;strokeColor=#000000;" vertex="1" parent="1">
                  <mxGeometry x="130" y="110" width="100" height="60" as="geometry" />
                </mxCell>
                <mxCell id="cld" value="Cloud" style="shape=cloud;fillColor=#ffffff;strokeColor=#000000;" vertex="1" parent="1">
                  <mxGeometry x="250" y="110" width="110" height="70" as="geometry" />
                </mxCell>
                <mxCell id="act" value="User" style="shape=actor;fillColor=#ffffff;strokeColor=#000000;" vertex="1" parent="1">
                  <mxGeometry x="380" y="110" width="50" height="70" as="geometry" />
                </mxCell>
                <mxCell id="nt" value="Note" style="shape=note;fillColor=#ffffcc;strokeColor=#999900;rotation=15;" vertex="1" parent="1">
                  <mxGeometry x="10" y="210" width="80" height="60" as="geometry" />
                </mxCell>
                <mxCell id="lane" value="Pool" style="swimlane;startSize=24;fillColor=#eeeeee;strokeColor=#333333;fontStyle=7;" vertex="1" parent="1">
                  <mxGeometry x="120" y="210" width="160" height="90" as="geometry" />
                </mxCell>
                <mxCell id="imgOk" value="" style="shape=image;image=data:image/png,{tinyPngBase64};" vertex="1" parent="1">
                  <mxGeometry x="300" y="210" width="32" height="32" as="geometry" />
                </mxCell>
                <mxCell id="imgExt" value="" style="shape=image;image=https://example.invalid/tracker.png;" vertex="1" parent="1">
                  <mxGeometry x="350" y="210" width="32" height="32" as="geometry" />
                </mxCell>
                <mxCell id="unk" value="Unknown" style="shape=mxgraph.custom.weirdShape;fillColor=#abcdef;" vertex="1" parent="1">
                  <mxGeometry x="400" y="210" width="80" height="40" as="geometry" />
                </mxCell>
                <mxCell id="ortho" value="" style="edgeStyle=orthogonalEdgeStyle;startArrow=open;endArrow=block;strokeColor=#0000ff;" edge="1" parent="1" source="tri" target="proc">
                  <mxGeometry relative="1" as="geometry" />
                </mxCell>
                <mxCell id="orthoLbl" value="&lt;div&gt;Row A&lt;/div&gt;&lt;div&gt;Row B&lt;/div&gt;" style="edgeLabel;html=1;" vertex="1" parent="ortho">
                  <mxGeometry x="0" y="0" relative="1" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;

        var svgText = DrawIoSvg.RenderFirstPage(DrawIoFile.Parse(xml, Ct), Ct);
        var doc = XDocument.Parse(svgText);
        var root = doc.Root!;

        // Custom background colour applied.
        Assert.Contains(root.Descendants(SvgNs + "rect"), r => r.Attribute("fill")?.Value == "#f8f9fa");
        // Only the embedded data: image is emitted; external https:// URL is dropped.
        var img = Assert.Single(root.Descendants(SvgNs + "image"));
        Assert.StartsWith("data:image/png;base64,", img.Attribute("href")?.Value);
        Assert.DoesNotContain("example.invalid", svgText);
        // Unknown shape falls back to rectangle.
        Assert.Contains(root.Descendants(SvgNs + "rect"), r => r.Attribute("fill")?.Value == "#abcdef");
        // Opacity 50 → 0.5 and dashed stroke present.
        Assert.Contains(root.Descendants(SvgNs + "g"), g => g.Attribute("opacity")?.Value == "0.5");
        Assert.Contains(root.Descendants(SvgNs + "polygon"), p => p.Attribute("stroke-dasharray") is not null);
        // Rotation emitted.
        Assert.Contains(root.Descendants(SvgNs + "g"), g => g.Attribute("transform")?.Value.StartsWith("rotate(15 ", StringComparison.Ordinal) == true);
        // FontStyle 7 → bold + italic + underline.
        var poolText = root.Descendants(SvgNs + "text").Single(t => t.Value == "Pool");
        Assert.Equal(("bold", "italic", "underline"),
            (poolText.Attribute("font-weight")?.Value, poolText.Attribute("font-style")?.Value, poolText.Attribute("text-decoration")?.Value));
        // Both start and end markers on orthogonal edge, plus child edgeLabel split across two lines.
        Assert.Equal(2, root.Descendants(SvgNs + "marker").Count());
        var texts = root.Descendants(SvgNs + "text").Select(t => t.Value).ToList();
        Assert.Contains("Row A", texts);
        Assert.Contains("Row B", texts);
    }

    [Fact]
    public void Svg_coordinates_are_culture_invariant_under_turkish_locale()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var xml = """
                <mxGraphModel>
                  <root>
                    <mxCell id="0" />
                    <mxCell id="1" parent="0" />
                    <mxCell id="a" value="TR" style="rounded=1;strokeWidth=1.5;opacity=55;rotation=12.5;fillColor=#dae8fc;" vertex="1" parent="1">
                      <mxGeometry x="12.5" y="33.75" width="100.25" height="50.5" as="geometry" />
                    </mxCell>
                  </root>
                </mxGraphModel>
                """;
            var svgText = DrawIoSvg.RenderFirstPage(DrawIoFile.Parse(xml, Ct), Ct);
            var doc = XDocument.Parse(svgText);
            var root = doc.Root!;

            Assert.DoesNotContain(',', root.Attribute("viewBox")!.Value);
            Assert.DoesNotContain(',', root.Attribute("width")!.Value);
            Assert.DoesNotContain(',', root.Attribute("height")!.Value);
            foreach (var rect in root.Descendants(SvgNs + "rect"))
            {
                foreach (var attrName in new[] { "x", "y", "width", "height", "rx", "ry", "stroke-width" })
                {
                    if (rect.Attribute(attrName) is { } attr)
                        Assert.DoesNotContain(',', attr.Value);
                }
            }
            foreach (var g in root.Descendants(SvgNs + "g"))
            {
                if (g.Attribute("opacity") is { } op)
                    Assert.DoesNotContain(',', op.Value);
                if (g.Attribute("transform") is { } tr)
                    Assert.DoesNotContain(',', tr.Value);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    // ───────────────────────── End-to-End Planner Conversions ─────────────────────────

    [Fact]
    public async Task Drawio_converts_to_svg_png_and_pdf_through_planner()
    {
        var planner = fx.Catalog.CreatePlanner();
        Assert.Equal(["svg", "png"], planner.Plan("drawio", "png")!.Steps.Select(s => s.To));
        Assert.Equal(["pdf"], planner.Plan("drawio", "pdf")!.Steps.Select(s => s.To));

        var input = WriteFile(WrapMxFile(("Main", CompressModel(MakePlainModel()))), "flow.drawio");

        var svgPath = await ConvertAsync(input, "svg");
        Assert.Equal(".svg", Path.GetExtension(svgPath));
        using var drawing = SvgRenderer.Load(svgPath);

        var pngPath = await ConvertAsync(input, "png");
        Assert.Equal(".png", Path.GetExtension(pngPath));
        using (var png = new MagickImage(pngPath))
        {
            var expectedScale = SvgRenderer.RasterScale(drawing.Bounds, new ImageOptions(), new PdfOptions());
            var expectedW = (uint)Math.Max(1, (int)Math.Ceiling(drawing.Bounds.Width * expectedScale));
            var expectedH = (uint)Math.Max(1, (int)Math.Ceiling(drawing.Bounds.Height * expectedScale));
            Assert.Equal(expectedW, png.Width);
            Assert.Equal(expectedH, png.Height);
            // Verify non-blank rendering (multiple distinct colours present).
            Assert.True(png.TotalColors > 2, $"Expected coloured diagram pixels, got {png.TotalColors} colours");
        }

        var pdfPath = await ConvertAsync(input, "pdf");
        Assert.Equal(".pdf", Path.GetExtension(pdfPath));
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(pdfPath), 0, 4));
        using var pdf = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(1, pdf.PageCount);
    }

    [Fact]
    public async Task Dio_extension_and_multi_page_pdf_work_through_planner()
    {
        var page1 = MakePlainModel();
        var page2 = """
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
                <mxCell id="b1" value="Page Two" style="fillColor=#d5e8d4;strokeColor=#82b366;" vertex="1" parent="1">
                  <mxGeometry x="10" y="10" width="200" height="100" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;

        var input = WriteFile(WrapMxFile(("Page 1", CompressModel(page1)), ("Page 2", page2)), "multi.dio");

        // PDF keeps all pages.
        var pdfPath = await ConvertAsync(input, "pdf");
        using var pdf = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(2, pdf.PageCount);

        // SVG keeps the first page.
        var svgPath = await ConvertAsync(input, "svg");
        var svgText = File.ReadAllText(svgPath);
        Assert.Contains("Start", svgText);
        Assert.DoesNotContain("Page Two", svgText);
    }

    [Fact]
    public async Task Multi_page_drawio_raises_first_page_notice_for_svg_and_png_but_not_pdf()
    {
        var page1 = MakePlainModel();
        var page2 = """
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
                <mxCell id="b1" value="Page Two" style="fillColor=#d5e8d4;strokeColor=#82b366;" vertex="1" parent="1">
                  <mxGeometry x="10" y="10" width="200" height="100" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;

        var input = WriteFile(WrapMxFile(("Page 1", CompressModel(page1)), ("Page 2", page2)), "multi-notice.drawio");

        var svgJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "svg" });
        Assert.Equal(JobState.Completed, svgJob.State);
        Assert.Equal("notice.drawio_first_page_only", svgJob.Files.Single().NoticeKey);

        var pngJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "png" });
        Assert.Equal(JobState.Completed, pngJob.State);
        Assert.Equal("notice.drawio_first_page_only", pngJob.Files.Single().NoticeKey);

        var pdfJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "pdf" });
        Assert.Equal(JobState.Completed, pdfJob.State);
        Assert.Null(pdfJob.Files.Single().NoticeKey);
    }

    [Fact]
    public async Task Single_page_drawio_raises_no_notice_for_svg_or_png()
    {
        var input = WriteFile(WrapMxFile(("Main", CompressModel(MakePlainModel()))), "single-notice.drawio");

        var svgJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "svg" });
        Assert.Equal(JobState.Completed, svgJob.State);
        Assert.Null(svgJob.Files.Single().NoticeKey);

        var pngJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "png" });
        Assert.Equal(JobState.Completed, pngJob.State);
        Assert.Null(pngJob.Files.Single().NoticeKey);
    }

    // ───────────────────────── Refusals & Security ─────────────────────────

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><rect width='10' height='10'/></svg>")]
    [InlineData("<mxfile></mxfile>")]
    [InlineData("<root><mxCell id='0'/></root>")]
    public void Refuses_non_drawio_input(string content)
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(content, Ct));
        Assert.Equal("error.drawio_not_drawio", ex.ErrorKey);
    }

    [Fact]
    public void Refuses_broken_base64_and_corrupt_deflate()
    {
        var badBase64 = WrapMxFile(("Broken", "!!!not-valid-base64!!!"));
        var ex1 = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(badBase64, Ct));
        Assert.Equal("error.drawio_not_drawio", ex1.ErrorKey);

        var badDeflate = WrapMxFile(("Corrupt", Convert.ToBase64String([0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x01])));
        var ex2 = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(badDeflate, Ct));
        Assert.Equal("error.drawio_not_drawio", ex2.ErrorKey);
    }

    [Fact]
    public void Refuses_deflate_bomb_over_decompressed_cap()
    {
        // Compress 65 MB of zeros with raw DEFLATE: tiny (~65 KB) compressed payload that exceeds the 64 MB cap.
        using var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var chunk = new byte[64 * 1024];
            for (var i = 0; i < 1040; i++) // 65 MB
                deflate.Write(chunk, 0, chunk.Length);
        }

        var bomb = WrapMxFile(("Bomb", Convert.ToBase64String(compressed.ToArray())));
        var ex = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(bomb, Ct));
        Assert.Equal("error.drawio_too_large", ex.ErrorKey);
    }

    [Theory]
    [InlineData("NaN", "10", "100", "50")]
    [InlineData("10", "Infinity", "100", "50")]
    [InlineData("1e308", "10", "100", "50")]
    [InlineData("2000000", "10", "100", "50")]
    [InlineData("10", "10", "NaN", "50")]
    public void Refuses_non_finite_and_huge_coordinates(string x, string y, string w, string h)
    {
        var xml = $"""
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
                <mxCell id="bad" value="Bad" vertex="1" parent="1">
                  <mxGeometry x="{x}" y="{y}" width="{w}" height="{h}" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;
        var ex = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(xml, Ct));
        Assert.Equal("error.drawio_not_drawio", ex.ErrorKey);
    }

    [Fact]
    public void Refuses_parent_id_cycles()
    {
        var twoNodeCycle = """
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
                <mxCell id="a" value="A" vertex="1" parent="b">
                  <mxGeometry x="10" y="10" width="50" height="50" as="geometry" />
                </mxCell>
                <mxCell id="b" value="B" vertex="1" parent="a">
                  <mxGeometry x="10" y="10" width="50" height="50" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;
        var ex1 = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(twoNodeCycle, Ct));
        Assert.Equal("error.drawio_not_drawio", ex1.ErrorKey);

        var selfCycle = """
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="self" value="S" vertex="1" parent="self">
                  <mxGeometry x="10" y="10" width="50" height="50" as="geometry" />
                </mxCell>
              </root>
            </mxGraphModel>
            """;
        var ex2 = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(selfCycle, Ct));
        Assert.Equal("error.drawio_not_drawio", ex2.ErrorKey);
    }

    [Fact]
    public void Refuses_too_many_cells()
    {
        var sb = new StringBuilder();
        sb.Append("<mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/>");
        for (var i = 0; i <= DrawIoFile.MaxCells; i++)
            sb.Append($"<mxCell id=\"c{i}\" parent=\"1\"/>");
        sb.Append("</root></mxGraphModel>");

        var ex = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(sb.ToString(), Ct));
        Assert.Equal("error.drawio_too_large", ex.ErrorKey);
    }

    [Fact]
    public void Refuses_dtd_and_xml_entities()
    {
        var dtdOuter = """
            <?xml version="1.0"?>
            <!DOCTYPE mxfile [<!ENTITY xxe "secret">]>
            <mxfile><diagram name="P1"><mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/><mxCell id="2" value="&xxe;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="50" height="50" as="geometry"/></mxCell></root></mxGraphModel></diagram></mxfile>
            """;
        var ex1 = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(dtdOuter, Ct));
        Assert.Equal("error.drawio_not_drawio", ex1.ErrorKey);

        // Also test DTD smuggled inside a compressed diagram payload.
        var dtdInner = """
            <!DOCTYPE mxGraphModel [<!ENTITY xxe "secret">]>
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/></root></mxGraphModel>
            """;
        var compressedDtd = WrapMxFile(("Dtd", CompressModel(dtdInner)));
        var ex2 = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(compressedDtd, Ct));
        Assert.Equal("error.drawio_not_drawio", ex2.ErrorKey);
    }

    [Fact]
    public void Refuses_empty_diagram()
    {
        var empty = """
            <mxGraphModel>
              <root>
                <mxCell id="0" />
                <mxCell id="1" parent="0" />
              </root>
            </mxGraphModel>
            """;
        var file = DrawIoFile.Parse(empty, Ct);
        var ex = Assert.Throws<ConversionRefusedException>(() => DrawIoSvg.RenderFirstPage(file, Ct));
        Assert.Equal("error.drawio_empty", ex.ErrorKey);
    }

    [Fact]
    public async Task An_empty_first_page_is_passed_over()
    {
        const string blank = "<mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/></root></mxGraphModel>";
        const string drawn = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="2" value="On page two" style="html=0;" vertex="1" parent="1"><mxGeometry x="10" y="10" width="200" height="40" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        var input = Path.Combine(fx.NewFolder(), "two.drawio");
        File.WriteAllText(input, WrapMxFile(("Blank", blank), ("Drawn", drawn)));

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "svg" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Contains("On page two", File.ReadAllText(job.Outputs.Single()));

        // Nothing on any page is still refused.
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            DrawIoSvg.RenderFirstPage(DrawIoFile.Parse(WrapMxFile(("A", blank), ("B", blank)), Ct), Ct));
        Assert.Equal("error.drawio_empty", ex.ErrorKey);
    }

    [Theory]
    [InlineData("x=\"-0.5\" relative=\"1\"", -0.5)]
    [InlineData("x=\"7\" relative=\"1\"", 1)]
    [InlineData("relative=\"1\"", 0)]
    [InlineData("x=\"40\"", 0)] // not relative: not a place along the line
    public void An_edges_own_label_is_placed_along_it(string geometry, double expected)
    {
        var page = DrawIoFile.Parse($"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="e" value="yes" edge="1" parent="1"><mxGeometry {geometry} as="geometry">
                <mxPoint x="0" y="0" as="sourcePoint"/><mxPoint x="400" y="0" as="targetPoint"/>
              </mxGeometry></mxCell>
            </root></mxGraphModel>
            """, Ct).Pages.Single();
        Assert.Equal(expected, Assert.Single(Assert.Single(page.Edges).Labels).RelativePosition);
    }

    [Theory]
    [InlineData("light-dark(#FFFFFF, #121212)", "#ffffff")]
    [InlineData("light-dark(rgb(1, 2, 3), rgb(9, 9, 9))", "rgb(1, 2, 3)")]
    [InlineData("light-dark(red,blue)", "red")]
    [InlineData("light-dark(default, #000)", "#123456")]
    [InlineData("light-dark(light-dark(#fff, #000), #000)", null)]
    [InlineData("light-dark(\"><script>, #000)", null)]
    [InlineData("light-dark()", null)]
    public void The_light_colour_of_a_pair_is_used(string value, string? expected) =>
        Assert.Equal(expected, DrawIoStyle.NormalizeColor(value, "#123456"));

    [Fact]
    public void Refuses_excessive_parent_nesting_depth()
    {
        var sb = new StringBuilder();
        sb.Append("<mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/>");
        var parent = "1";
        for (var i = 0; i <= DrawIoFile.MaxParentDepth + 2; i++)
        {
            var id = $"n{i}";
            sb.Append($"<mxCell id=\"{id}\" vertex=\"1\" parent=\"{parent}\"><mxGeometry x=\"1\" y=\"1\" width=\"10\" height=\"10\" as=\"geometry\"/></mxCell>");
            parent = id;
        }
        sb.Append("</root></mxGraphModel>");

        var ex = Assert.Throws<ConversionRefusedException>(() => DrawIoFile.Parse(sb.ToString(), Ct));
        Assert.Equal("error.drawio_too_large", ex.ErrorKey);
    }

    [Fact]
    public async Task Existing_output_survives_a_failed_conversion()
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "bad.drawio");
        var existingSvg = Path.Combine(dir, "bad.svg");
        File.WriteAllText(input, "<mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/></root></mxGraphModel>");
        File.WriteAllText(existingSvg, "ORIGINAL_SVG_CONTENT");

        var preset = new Preset { TargetFormat = "svg", Output = { Conflict = ConflictPolicy.Overwrite } };
        var job = await fx.ConvertAsync([input], preset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.drawio_empty", job.Files.Single().ErrorKey);
        Assert.Equal("ORIGINAL_SVG_CONTENT", File.ReadAllText(existingSvg));

        // Also cover cancellation inside WriteAtomically after the temp file is written: existing output stays intact
        // and no sibling .tmp file is left behind.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DrawIoSvg.WriteAtomically(existingSvg, "<svg/>", cts.Token));
        Assert.Equal("ORIGINAL_SVG_CONTENT", File.ReadAllText(existingSvg));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }
}
