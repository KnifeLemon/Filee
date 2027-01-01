// Mermaid diagrams (#1309, #2206): the built-in layout / SVG / PNG renderer, all supported diagram kinds, document
// readers, Markdown fenced blocks, error handling and input limits. Generated fixtures only.

using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Text;
using Filee.Engines.Vector.Mermaid;
using ImageMagick;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class MermaidTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly XNamespace SvgNs = "http://www.w3.org/2000/svg";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Render(string source) => MermaidEngine.RenderSvg(source, Ct);

    private string Write(string content, string name = "chart.mermaid")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed)
            .Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        return job.Outputs.Single();
    }

    // ───────────────────────── Diagram kinds ─────────────────────────

    [Theory]
    [InlineData("flowchart TD\nA[Start] -->|ok| B{Decision}\nB --> C((Done))")]
    [InlineData("graph LR\nA --> B\nB --> C")]
    public void Flowcharts_render_shapes_arrows_labels_and_well_formed_svg(string source)
    {
        var svg = Render(source);
        var root = XDocument.Parse(svg).Root!;
        Assert.Equal(SvgNs + "svg", root.Name);
        Assert.True(double.Parse(root.Attribute("width")!.Value, System.Globalization.CultureInfo.InvariantCulture) > 80);
        Assert.Contains("<polygon", svg); // diamond and/or arrow heads
        Assert.DoesNotContain("http://", svg
            .Replace("http://www.w3.org/2000/svg", "", StringComparison.Ordinal)
            .Replace("http://www.w3.org/1999/xlink", "", StringComparison.Ordinal));
    }

    [Fact]
    public void Flowchart_labels_and_link_text_are_drawn()
    {
        var svg = Render("flowchart TD\nA[Start] -->|ok| B{Decision}\nB --> C((Done))");
        Assert.Contains("Start", svg);
        Assert.Contains("ok", svg);
        Assert.Contains("Decision", svg);
        Assert.Contains("Done", svg);
        Assert.Contains("<ellipse", svg); // circle node
    }

    [Fact]
    public void Flowcharts_support_subgraphs_classes_styles_and_cycles()
    {
        var svg = Render("""
            flowchart LR
              classDef accent fill:#ffcc00,stroke:#aa6600
              subgraph group[Workflow]
                A[First]:::accent --> B(Second)
                B --> C[Third]
              end
              C -.->|retry| A
              style B fill:#bbf,stroke:#f66
            """);
        var root = XDocument.Parse(svg).Root!;
        Assert.Contains("Workflow", svg);
        Assert.Contains("retry", svg);
        Assert.Contains("First", svg);
        Assert.Contains("Second", svg);
        Assert.Contains("Third", svg);
        Assert.Contains("#ffcc00", svg);
        Assert.Contains("#bbf", svg);
        Assert.Contains(root.Descendants(SvgNs + "path"), p => p.Attribute("stroke-dasharray") is not null);
    }

    [Fact]
    public void Flowchart_node_labels_are_xml_escaped_and_entities_decoded()
    {
        var svg = Render("flowchart TD\nA[\"<script>alert(1)</script>\"] --> B[\"1 < 2 & 3 #quot;quoted#quot;\"]");
        var doc = XDocument.Parse(svg);
        Assert.DoesNotContain("<script>", svg);
        Assert.Contains("alert(1)", svg);
        Assert.Contains("1 &lt; 2 &amp; 3", svg);
        Assert.Contains("\"quoted\"", svg);
    }

    [Fact]
    public void Flowcharts_support_multiline_labels_ampersand_fanout_and_accessibility_prose()
    {
        var svg = Render("""
            flowchart LR
              accTitle: A graph title
              accDescr
              {
                Prose that isn't drawn.
              }
              A[Sharp
              edges] --> B & C
              B["Line 1<br/>Line 2"] --> D
            """);
        Assert.Contains("Sharp", svg);
        Assert.Contains("Line 1", svg);
        Assert.Contains("Line 2", svg);
        Assert.DoesNotContain("Prose that isn't drawn", svg);
    }

    [Fact]
    public void Sequence_diagrams_render_participants_messages_notes_and_frames()
    {
        var svg = Render("""
            sequenceDiagram
              autonumber
              actor User
              participant API
              User->>+API: GET /items
              loop retry
                API-->>User: 200 OK
              end
              Note right of API: Cached
            """);
        Assert.Contains("User", svg);
        Assert.Contains("API", svg);
        Assert.Contains("GET /items", svg);
        Assert.Contains("200 OK", svg);
        Assert.Contains("Cached", svg);
        Assert.Contains("retry", svg);
        Assert.Contains("1:", svg);
        Assert.Contains("stroke-dasharray", svg);
    }

    [Fact]
    public void Class_diagrams_render_members_and_uml_relations()
    {
        var svg = Render("""
            classDiagram
              Animal <|-- Duck
              Animal : +int age
              class Duck {
                +String beakColor
                +swim()
              }
            """);
        Assert.Contains("Animal", svg);
        Assert.Contains("Duck", svg);
        Assert.Contains("+int age", svg);
        Assert.Contains("+swim()", svg);
        Assert.Contains("<polygon", svg); // inheritance arrow head
    }

    [Fact]
    public void State_diagrams_render_start_end_descriptions_and_choice()
    {
        var svg = Render("""
            stateDiagram-v2
              [*] --> Idle
              state "Waiting for input" as Idle
              Idle --> if_state
              state if_state <<choice>>
              if_state --> Done : ok
              if_state --> [*] : cancel
            """);
        Assert.Contains("Waiting for input", svg);
        Assert.Contains("Done", svg);
        Assert.Contains("ok", svg);
        Assert.Contains("cancel", svg);
        Assert.Contains("<ellipse", svg);
    }

    [Fact]
    public void Er_diagrams_render_entities_attributes_and_cardinalities()
    {
        var svg = Render("""
            erDiagram
              CAR ||--o{ NAMED-DRIVER : allows
              CAR {
                string make
                string model PK
              }
            """);
        Assert.Contains("CAR", svg);
        Assert.Contains("NAMED-DRIVER", svg);
        Assert.Contains("allows", svg);
        Assert.Contains("make", svg);
        Assert.Contains("o{", svg);
    }

    [Fact]
    public void Pie_charts_render_wedges_percentages_and_legend()
    {
        var svg = Render("""
            pie showData
              title Traffic
              "Direct" : 60
              "Search" : 40
            """);
        Assert.Contains("Traffic", svg);
        Assert.Contains("60%", svg);
        Assert.Contains("40%", svg);
        Assert.Contains("Direct", svg);
        Assert.Contains("Search", svg);
        Assert.Contains("60", svg);
    }

    [Fact]
    public void Gantt_charts_render_sections_bars_durations_and_milestones()
    {
        var svg = Render("""
            gantt
              dateFormat YYYY-MM-DD
              title Release
              section Build
              Compile :done, c1, 2026-01-01, 2d
              Test :active, t1, after c1, 3d
              section Ship
              Launch :milestone, 2026-01-10, 0d
            """);
        Assert.Contains("Release", svg);
        Assert.Contains("Build", svg);
        Assert.Contains("Ship", svg);
        Assert.Contains("Compile", svg);
        Assert.Contains("Test", svg);
        Assert.Contains("Launch", svg);
        Assert.Contains("<polygon", svg); // milestone diamond
    }

    // ───────────────────────── Errors, limits, security ─────────────────────────

    [Theory]
    [InlineData("", "error.mermaid_empty")]
    [InlineData("just some text", "error.mermaid_not_mermaid")]
    [InlineData("gitGraph\ncommit", "error.mermaid_unsupported")]
    [InlineData("mindmap\nroot((x))", "error.mermaid_unsupported")]
    public void Invalid_or_unsupported_sources_are_refused_with_a_key(string source, string key)
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => Render(source));
        Assert.Equal(key, ex.ErrorKey);
    }

    [Fact]
    public void Invalid_pie_value_and_oversized_input_are_refused()
    {
        Assert.Equal("error.mermaid_invalid",
            Assert.Throws<ConversionRefusedException>(() => Render("pie\n\"A\" : nope")).ErrorKey);
        var huge = "flowchart TD\n" + new string('A', MermaidParser.MaxInputBytes + 1);
        Assert.Equal("error.mermaid_too_large",
            Assert.Throws<ConversionRefusedException>(() => Render(huge)).ErrorKey);
        var manyNodes = "flowchart TD\n" + string.Join('\n',
            Enumerable.Range(0, MermaidFlowchart.MaxNodes + 1).Select(i => $"N{i}"));
        Assert.Equal("error.mermaid_too_large",
            Assert.Throws<ConversionRefusedException>(() => Render(manyNodes)).ErrorKey);
    }

    [Fact]
    public void Cancellation_is_observed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => MermaidEngine.RenderSvg("flowchart TD\nA --> B", cts.Token));
    }

    [Fact]
    public async Task Existing_output_survives_a_failed_conversion()
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "bad.mermaid");
        var existing = Path.Combine(dir, "bad.svg");
        File.WriteAllText(input, "gitGraph\ncommit");
        File.WriteAllText(existing, "ORIGINAL");
        var job = await fx.ConvertAsync([input], new Preset
        {
            TargetFormat = "svg",
            Output = { Conflict = ConflictPolicy.Overwrite },
        });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.mermaid_unsupported", job.Files.Single().ErrorKey);
        Assert.Equal("ORIGINAL", File.ReadAllText(existing));
    }

    // ───────────────────────── Routes and all outputs ─────────────────────────

    [Theory]
    [InlineData("svg", "svg")]
    [InlineData("png", "svg", "png")]
    [InlineData("pdf", "pdf")]
    [InlineData("docx", "docx")]
    [InlineData("hwpx", "hwpx")]
    [InlineData("html", "hwpx", "html")]
    [InlineData("txt", "txt")]
    public async Task Mermaid_files_convert_to_every_applicable_output(string target, params string[] steps)
    {
        var planner = fx.Catalog.CreatePlanner();
        Assert.Equal(steps, planner.Plan("mermaid", target)?.Steps.Select(s => s.To));
        var input = Write("flowchart LR\nA[Start] --> B((End))");
        var output = await ConvertAsync(input, target);
        Assert.True(new FileInfo(output).Length > 20, output);
        if (target == "svg")
        {
            Assert.Contains("Start", File.ReadAllText(output));
            Assert.Equal(SvgNs + "svg", XDocument.Parse(File.ReadAllText(output)).Root!.Name);
        }
        else if (target == "png")
        {
            using var image = new MagickImage(output);
            Assert.True(image.Width > 100 && image.Height > 40);
            Assert.True(image.TotalColors > 2);
        }
        else if (target == "pdf")
        {
            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(output), 0, 4));
            using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(1, pdf.PageCount);
        }
        else if (target is "docx" or "hwpx")
        {
            // The picture is inside the package.
            Assert.True(new FileInfo(output).Length > 1000);
        }
        else if (target == "txt")
            Assert.Contains("Start", File.ReadAllText(output));
    }

    // ───────────────────────── Markdown fenced mermaid (#2206) ─────────────────────────

    [Fact]
    public void Fenced_mermaid_in_markdown_becomes_a_picture_in_the_document_model()
    {
        var media = Path.Combine(fx.NewFolder(), "media");
        var doc = MarkdownReader.Read("""
            # Report

            ```mermaid
            flowchart TD
              A[First] --> B[Second]
            ```

            ```mermaid
            gitGraph
              commit
            ```
            """, fx.NewFolder(), media: media);
        var images = HDocumentWalker.Images(doc).ToList();
        Assert.Single(images);
        Assert.True(File.Exists(images[0].Path));
        using var png = new MagickImage(images[0].Path);
        Assert.True(png.Width > 100);
    }

    [Fact]
    public void Fenced_mermaid_in_markdown_becomes_data_uri_svg_in_html_with_text_fallback()
    {
        var html = MarkdownConverter.ToHtml("""
            # Report

            ```mermaid
            flowchart LR
              A[One] --> B[Two]
            ```

            ```mermaid
            gitGraph
              commit
            ```
            """, Path.Combine(fx.NewFolder(), "report.md"), Path.Combine(fx.NewFolder(), "report.html"));
        Assert.Contains("data:image/svg+xml;base64,", html);
        Assert.Contains("gitGraph", html); // unsupported block keeps its source
        var base64 = html.Split("data:image/svg+xml;base64,")[1].Split('"')[0];
        var svg = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        Assert.Contains("One", svg);
        Assert.Contains("Two", svg);
    }

    [Fact]
    public void Oversized_mermaid_block_falls_back_to_source_text()
    {
        var source = "```mermaid\nflowchart TD\n" + string.Join('\n',
            Enumerable.Range(0, MermaidFlowchart.MaxNodes + 1).Select(i => $"N{i}")) + "\n```\n";
        var html = MarkdownConverter.ToHtml(source, Path.Combine(fx.NewFolder(), "big.md"),
            Path.Combine(fx.NewFolder(), "big.html"));
        Assert.DoesNotContain("data:image/svg+xml;base64,", html);
        Assert.Contains("N500", html);
    }

    [Fact]
    public async Task Markdown_with_fenced_mermaid_converts_to_pdf_and_html()
    {
        Assert.SkipUnless(new Filee.Engines.Hwp.RhwpConverter().GetStatus().IsAvailable,
            "The bundled rhwp engine is needed for Markdown → PDF.");
        var input = Write("""
            # Flow

            ```mermaid
            flowchart LR
              A[Start] --> B[Finish]
            ```
            """, "flow.md");
        var pdf = await ConvertAsync(input, "pdf");
        using (var doc = PdfSharp.Pdf.IO.PdfReader.Open(pdf, PdfDocumentOpenMode.Import))
            Assert.Equal(1, doc.PageCount);
        var html = await ConvertAsync(input, "html");
        Assert.Contains("data:image/svg+xml;base64,", File.ReadAllText(html));
    }
}
