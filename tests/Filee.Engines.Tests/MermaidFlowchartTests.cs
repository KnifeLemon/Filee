// Mermaid flowcharts in Markdown (Diagrams/, #2206, #1309): what the parser reads, that the layout keeps nodes, subgraphs
// and lines apart (on charts written here and on random ones), that documents and web pages get the drawing with its
// text, and that everything else stays the code block it was, large and hostile charts included.

using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Diagrams;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Infrastructure;
using SkiaSharp;
using static Filee.Engines.Tests.MarkupTestKit;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

[Collection("EngineEnvironment")]
public class MermaidFlowchartTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Flowchart Parse(string code)
    {
        var chart = FlowchartParser.Parse(code);
        Assert.NotNull(chart);
        return chart;
    }

    private static string Text(IEnumerable<FlowText> label) => string.Concat(label.Select(r => r.Text));

    private static string[] Edges(Flowchart chart) => [.. chart.Edges.Select(e => $"{e.From.Id}>{e.To.Id}")];

    // ───────────────────────── Reading ─────────────────────────

    [Theory]
    [InlineData("graph TD\nA-->B", FlowDirection.Down)]
    [InlineData("flowchart TB; A-->B", FlowDirection.Down)]
    [InlineData("graph\nA-->B", FlowDirection.Down)]
    [InlineData("flowchart LR\nA-->B", FlowDirection.Right)]
    [InlineData("graph RL\nA-->B", FlowDirection.Left)]
    [InlineData("  graph BT\n\n  A-->B;\n", FlowDirection.Up)]
    [InlineData("%% a comment\ngraph >\nA-->B", FlowDirection.Right)]
    [InlineData("---\ntitle: Orders\n---\nflowchart LR\nA-->B", FlowDirection.Right)]
    [InlineData("%%{init: {\"theme\": \"dark\"}}%%\ngraph LR\nA-->B", FlowDirection.Right)]
    public void The_header_gives_the_direction(string code, object direction)
    {
        var chart = Parse(code);
        Assert.Equal((FlowDirection)direction, chart.Direction);
        Assert.Equal(["A>B"], Edges(chart));
        Assert.Equal(code.Contains("title", StringComparison.Ordinal) ? "Orders" : null, chart.Title);
    }

    [Theory]
    [InlineData("[x y]", FlowShape.Rectangle)]
    [InlineData("(x y)", FlowShape.Rounded)]
    [InlineData("([x y])", FlowShape.Stadium)]
    [InlineData("[[x y]]", FlowShape.Subroutine)]
    [InlineData("[(x y)]", FlowShape.Cylinder)]
    [InlineData("((x y))", FlowShape.Circle)]
    [InlineData("(((x y)))", FlowShape.DoubleCircle)]
    [InlineData("(-x y-)", FlowShape.Ellipse)]
    [InlineData(">x y]", FlowShape.Flag)]
    [InlineData("{x y}", FlowShape.Diamond)]
    [InlineData("{{x y}}", FlowShape.Hexagon)]
    [InlineData("[/x y/]", FlowShape.LeanRight)]
    [InlineData("[\\x y\\]", FlowShape.LeanLeft)]
    [InlineData("[/x y\\]", FlowShape.Trapezoid)]
    [InlineData("[\\x y/]", FlowShape.InvertedTrapezoid)]
    [InlineData("{\"x y\"}", FlowShape.Diamond)]
    [InlineData("@{ shape: cyl, label: \"x y\" }", FlowShape.Cylinder)]
    public void Every_bracket_is_a_shape(string bracket, object shape)
    {
        var chart = Parse($"graph TD\n  a1{bracket} --> b[Next]");
        var node = chart.Nodes[0];
        Assert.Equal(("a1", (FlowShape)shape, "x y"), (node.Id, node.Shape, Text(node.Label)));
        Assert.Equal("Next", Text(chart.Nodes[1].Label));
    }

    [Theory]
    [InlineData("A-->B", FlowLine.Solid, FlowEnd.None, FlowEnd.Arrow, 1, "")]
    [InlineData("A --- B", FlowLine.Solid, FlowEnd.None, FlowEnd.None, 1, "")]
    [InlineData("A ----> B", FlowLine.Solid, FlowEnd.None, FlowEnd.Arrow, 3, "")]
    [InlineData("A -->|yes| B", FlowLine.Solid, FlowEnd.None, FlowEnd.Arrow, 1, "yes")]
    [InlineData("A -->|\"yes (or no)\"|B", FlowLine.Solid, FlowEnd.None, FlowEnd.Arrow, 1, "yes (or no)")]
    [InlineData("A -- re-try now --> B", FlowLine.Solid, FlowEnd.None, FlowEnd.Arrow, 1, "re-try now")]
    [InlineData("A -- note --- B", FlowLine.Solid, FlowEnd.None, FlowEnd.None, 1, "note")]
    [InlineData("A-.->B", FlowLine.Dotted, FlowEnd.None, FlowEnd.Arrow, 1, "")]
    [InlineData("A -.- B", FlowLine.Dotted, FlowEnd.None, FlowEnd.None, 1, "")]
    [InlineData("A -. maybe .-> B", FlowLine.Dotted, FlowEnd.None, FlowEnd.Arrow, 1, "maybe")]
    [InlineData("A ==> B", FlowLine.Thick, FlowEnd.None, FlowEnd.Arrow, 1, "")]
    [InlineData("A == must ==> B", FlowLine.Thick, FlowEnd.None, FlowEnd.Arrow, 1, "must")]
    [InlineData("A <--> B", FlowLine.Solid, FlowEnd.Arrow, FlowEnd.Arrow, 1, "")]
    [InlineData("A o--o B", FlowLine.Solid, FlowEnd.Circle, FlowEnd.Circle, 1, "")]
    [InlineData("A x--x B", FlowLine.Solid, FlowEnd.Cross, FlowEnd.Cross, 1, "")]
    [InlineData("A ~~~ B", FlowLine.Invisible, FlowEnd.None, FlowEnd.None, 1, "")]
    [InlineData("A e1@--> B", FlowLine.Solid, FlowEnd.None, FlowEnd.Arrow, 1, "")]
    public void Every_arrow_is_read(string code, object line, object start, object end, int length, string label)
    {
        var edge = Assert.Single(Parse("graph LR\n" + code).Edges);
        Assert.Equal(("A", "B"), (edge.From.Id, edge.To.Id));
        Assert.Equal(((FlowLine)line, (FlowEnd)start, (FlowEnd)end, length, label), (edge.Line, edge.Start, edge.End, edge.Length, Text(edge.Label)));
    }

    [Fact]
    public void Chains_and_groups_of_nodes_make_every_edge()
    {
        Assert.Equal(["A>B", "B>C"], Edges(Parse("graph LR; A-->B-->C")));
        Assert.Equal(["a>c", "a>d", "b>c", "b>d"], Edges(Parse("graph LR\na & b --> c & d")));
        var korean = Parse("graph LR\n주문[주문 접수] --> 확인{재고 있음?} -- 예 --> 발송");
        Assert.Equal(["주문>확인", "확인>발송"], Edges(korean));
        Assert.Equal("예", Text(korean.Edges[1].Label));
        // An id may hold dashes and dots; an arrow starts where one can't.
        Assert.Equal(["step-1.a>step-2"], Edges(Parse("graph LR\nstep-1.a-->step-2")));
    }

    [Fact]
    public void Labels_keep_breaks_formatting_and_codes()
    {
        FlowText[] Label(string text) => [.. Parse($"graph TD\nA[{text}]").Nodes[0].Label];

        Assert.Equal([new("one"), new("\n"), new("two")], Label("one<br/>two"));
        Assert.Equal([new("a "), new("b", Bold: true), new(" "), new("c", Italic: true)], Label("\"a <b>b</b> <i>c</i>\""));
        Assert.Equal([new("a "), new("b", Bold: true), new("\n"), new("c", Italic: true)], Label("\"`a **b**\n *c*`\""));
        Assert.Equal("#1 \"x\" & ♥", Text(Label("\"#35;1 #quot;x#quot; &amp; #9829;\"")));
        Assert.Equal("Car", Text(Label("fa:fa-car Car")));
        Assert.Equal("a  b", Text(Label("\"a <script>\u0007</script>b\"")).Replace("\u0007", " ", StringComparison.Ordinal));
    }

    [Fact]
    public void Subgraphs_hold_the_nodes_they_name_and_their_own_direction()
    {
        var chart = Parse("""
            flowchart TB
                c1 --> a2
                subgraph one [First part]
                    direction LR
                    a1 --> a2
                    subgraph inner
                        a3
                    end
                end
                subgraph "Two words"
                    b1
                end
                one --> b1
                inner --> b1
            """);
        var one = chart.Groups[0];
        Assert.Equal(("one", "First part", FlowDirection.Right), (one.Id, Text(one.Label), one.Direction!.Value));
        Assert.Equal(["a2", "a1", "inner"], one.Items.Select(i => i.Id));
        Assert.Equal(["a3"], ((FlowGroup)one.Items[2]).Items.Select(i => i.Id));
        Assert.Equal(["c1", "one", "Two words"], chart.Items.Select(i => i.Id));
        Assert.Equal(["c1>a2", "a1>a2", "one>b1", "inner>b1"], Edges(chart));
    }

    [Fact]
    public void Colours_come_from_classes_styles_and_link_styles()
    {
        var chart = Parse("""
            graph LR
            A:::hot --> B --> C
            classDef default stroke:#333
            classDef hot,cold fill:#f96,stroke:rgb(1, 2, 3),stroke-width:4px,stroke-dasharray: 5 5
            class B cold;
            style C fill:none,color:white,font-weight:bold
            linkStyle default stroke:gray
            linkStyle 1 stroke:#ff3,stroke-width:4px,color:red;
            click A "https://example.org/a;b" "tip"
            """);
        var (a, b, c) = (chart.Nodes[0].Style, chart.Nodes[1].Style, chart.Nodes[2].Style);
        Assert.Equal((new SKColor(0xFF, 0x99, 0x66), new SKColor(1, 2, 3), 3f), (a.Fill!.Value, a.Stroke!.Value, a.StrokeWidth!.Value));
        Assert.Equal([3.75f, 3.75f], a.Dash!);
        Assert.Equal(a.Fill, b.Fill);
        Assert.Equal((SKColors.Transparent, new SKColor(0x33, 0x33, 0x33), SKColors.White, true), (c.Fill!.Value, c.Stroke!.Value, c.Color!.Value, c.Bold!.Value));
        Assert.Equal(new SKColor(0x80, 0x80, 0x80), chart.Edges[0].Style.Stroke);
        Assert.Equal((new SKColor(0xFF, 0xFF, 0x33), 3f), (chart.Edges[1].Style.Stroke!.Value, chart.Edges[1].Style.StrokeWidth!.Value));
    }

    [Theory]
    [InlineData("sequenceDiagram\n  A->>B: Hi")]
    [InlineData("pie\n  \"a\" : 1")]
    [InlineData("graph")]
    [InlineData("")]
    [InlineData("graph TD\nA[open --> B")]
    [InlineData("graph TD\nA --> ")]
    [InlineData("graph TD\nA -- text B")]
    [InlineData("graph TD\nA B")]
    [InlineData("graph TD\nsubgraph x\nA")]
    [InlineData("graph TD\nA\nend")]
    [InlineData("graph TD\nsubgraph x\nA\nend\nx --> A")]
    [InlineData("graphic design is hard")]
    public void Anything_else_is_not_read(string code) => Assert.Null(FlowchartParser.Parse(code));

    // ───────────────────────── Layout ─────────────────────────

    private static Flowchart Laid(string code)
    {
        var chart = Parse(code);
        Lay(chart);
        return chart;
    }

    /// <summary>Lays out with sizes from the text's length, so no font matters.</summary>
    private static void Lay(Flowchart chart)
    {
        static SKSize Size(IReadOnlyList<FlowText> label) => label.Count == 0 ? SKSize.Empty : new SKSize(6 * Text(label).Length + 1, 13);
        foreach (var node in chart.Nodes)
        {
            node.LabelSize = Size(node.Label);
            node.Box = SKRect.Create(FlowchartShapes.Around(node.Shape, node.LabelSize));
        }
        foreach (var group in chart.Groups)
            group.LabelSize = Size(group.Label);
        foreach (var edge in chart.Edges)
            edge.LabelSize = Size(edge.Label);
        Assert.True(FlowchartLayout.Place(chart, Token));
        AssertApart(chart);
    }

    /// <summary>
    /// Boxes of one level don't touch, a subgraph holds its items, everything is on the page, lines start and end at
    /// their nodes and cross no other node, and labels lie on no node.
    /// </summary>
    private static void AssertApart(Flowchart chart)
    {
        var page = new SKRect(-0.5f, -0.5f, chart.Size.Width + 0.5f, chart.Size.Height + 0.5f);
        foreach (var level in chart.Groups.Select(g => g.Items).Append(chart.Items))
        {
            for (var i = 0; i < level.Count; i++)
            {
                Assert.True(page.Contains(level[i].Box), $"{level[i].Id} {level[i].Box} on {page}");
                if (level[i].Parent is { } parent)
                    Assert.True(SKRect.Inflate(parent.Box, 0.1f, 0.1f).Contains(level[i].Box), $"{level[i].Id} in {parent.Id}");
                for (var j = i + 1; j < level.Count; j++)
                    Assert.False(level[i].Box.IntersectsWith(level[j].Box), $"{level[i].Id} {level[i].Box} and {level[j].Id} {level[j].Box}");
            }
        }
        foreach (var edge in chart.Edges)
        {
            if (edge.Line == FlowLine.Invisible)
            {
                Assert.Empty(edge.Path);
                continue;
            }
            var name = $"{edge.From.Id}>{edge.To.Id}";
            Assert.True(edge.Path.Count >= 4 && edge.Path.Count % 3 == 1, name);
            Assert.All(edge.Path, p => Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y), name));
            Assert.True(Near(edge.From, edge.Path[0]), $"{name} starts at {edge.Path[0]}, {edge.From.Box}");
            Assert.True(Near(edge.To, edge.Path[^1]), $"{name} ends at {edge.Path[^1]}, {edge.To.Box}");
            foreach (var point in Along(edge.Path))
            {
                Assert.True(page.Contains(point), $"{name} leaves the page at {point}");
                foreach (var node in chart.Nodes)
                    if (node != edge.From && node != edge.To)
                        Assert.False(SKRect.Inflate(node.Box, -0.5f, -0.5f).Contains(point), $"{name} crosses {node.Id} at {point}");
            }
            if (edge.Label.Count > 0)
            {
                var label = SKRect.Create(edge.LabelAt.X - edge.LabelSize.Width / 2, edge.LabelAt.Y - edge.LabelSize.Height / 2, edge.LabelSize.Width, edge.LabelSize.Height);
                Assert.DoesNotContain(chart.Nodes, n => SKRect.Inflate(n.Box, -0.5f, -0.5f).IntersectsWith(label));
            }
        }
    }

    private static bool Near(FlowItem item, SKPoint point) => SKRect.Inflate(item.Box, 0.6f, 0.6f).Contains(point);

    private static IEnumerable<SKPoint> Along(List<SKPoint> path)
    {
        for (var i = 0; i + 3 < path.Count; i += 3)
        {
            for (var step = 0; step <= 12; step++)
            {
                var (t, u) = (step / 12f, 1 - step / 12f);
                float Mix(float a, float b, float c, float d) => u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
                yield return new SKPoint(Mix(path[i].X, path[i + 1].X, path[i + 2].X, path[i + 3].X), Mix(path[i].Y, path[i + 1].Y, path[i + 2].Y, path[i + 3].Y));
            }
        }
    }

    [Theory]
    [InlineData("TD")]
    [InlineData("BT")]
    [InlineData("LR")]
    [InlineData("RL")]
    public void Nodes_follow_the_direction_and_nothing_overlaps(string direction)
    {
        var chart = Laid($$"""
            flowchart {{direction}}
            A[Start] --> B{Check it?}
            B -- yes --> C[(Store)] --> E((End))
            B -- no, again --> D[/Repair/] -.-> B
            A ----> E
            D ==> D
            subgraph sub [Aside]
              F --> G & H
            end
            C --> G
            H --> E
            """);
        SKPoint Middle(string id) => new(chart.Nodes.Single(n => n.Id == id).Box.MidX, chart.Nodes.Single(n => n.Id == id).Box.MidY);
        foreach (var (a, b) in new[] { ("A", "B"), ("B", "C"), ("C", "E"), ("F", "G"), ("G", "E") })
        {
            var way = Middle(b) - Middle(a);
            if (b == "E" && a == "G")
                continue; // no edge between them
            Assert.True(direction switch { "TD" => way.Y > 0, "BT" => way.Y < 0, "LR" => way.X > 0, _ => way.X < 0 }, $"{a} to {b}: {way}");
        }
    }

    [Fact]
    public void A_chain_is_a_straight_line_and_a_subgraph_without_edges_into_it_keeps_its_direction()
    {
        var chain = Laid("graph TD\nA[Short] --> B[A much longer text] --> C{x} -->|label| D");
        Assert.All(chain.Nodes, n => Assert.Equal(chain.Nodes[0].Box.MidX, n.Box.MidX, 0.5));
        Assert.All(chain.Edges.SelectMany(e => e.Path), p => Assert.Equal(chain.Nodes[0].Box.MidX, p.X, 0.5));

        var chart = Laid("graph TD\nsubgraph s\ndirection LR\na --> b\nend\nc --> s");
        FlowNode Node(string id) => chart.Nodes.Single(n => n.Id == id);
        Assert.True(Node("b").Box.Left > Node("a").Box.Right);
        Assert.True(chart.Groups[0].Box.Top > Node("c").Box.Bottom);
    }

    [Fact]
    public void An_order_without_crossings_is_found()
    {
        // As written, a>z and b>y would cross.
        var chart = Laid("graph TD\na-->z\nb-->y\nz-->q\ny-->p\na---b");
        FlowNode Node(string id) => chart.Nodes.Single(n => n.Id == id);
        Assert.Equal(Node("z").Box.MidX < Node("y").Box.MidX, Node("q").Box.MidX < Node("p").Box.MidX);
    }

    [Fact]
    public void Random_charts_keep_everything_apart()
    {
        var random = new Random(20261222);
        for (var round = 0; round < 150; round++)
        {
            var code = Random(random, nodes: random.Next(1, 22), edges: random.Next(0, 34));
            var chart = FlowchartParser.Parse(code);
            Assert.True(chart is not null, code);
            try
            {
                Lay(chart);
            }
            catch (Exception ex)
            {
                Assert.Fail($"round {round}: {ex.Message}\n{code}");
            }
        }
    }

    private static string Random(Random random, int nodes, int edges)
    {
        string[] directions = ["TD", "BT", "LR", "RL"];
        string[] arrows = ["-->", "---", "-.->", "==>", "---->", "<-->", "-->|some label|", "~~~", "x--o"];
        (string, string)[] brackets = [("[", "]"), ("(", ")"), ("{", "}"), ("((", "))"), ("[/", "/]"), ("[\\", "\\]"), ("{{", "}}"), ("[(", ")]"), ("([", "])"), (">", "]")];
        var code = new StringBuilder($"graph {directions[random.Next(4)]}\n");
        var open = 0;
        for (var i = 0; i < nodes; i++)
        {
            if (random.Next(6) == 0 && open < 3)
            {
                code.Append($"subgraph s{i} [Group {i}]\n");
                open++;
            }
            var (left, right) = brackets[random.Next(brackets.Length)];
            code.Append($"n{i}{left}{new string('w', random.Next(1, 24))}{right}\n");
            if (open > 0 && random.Next(4) == 0)
            {
                code.Append("end\n");
                open--;
            }
        }
        code.Append(string.Concat(Enumerable.Repeat("end\n", open)));
        for (var i = 0; i < edges; i++)
            code.Append($"n{random.Next(nodes)} {arrows[random.Next(arrows.Length)]} n{random.Next(nodes)}\n");
        return code.ToString();
    }

    // ───────────────────────── Documents ─────────────────────────

    private static readonly string Example = """
        # Orders

        ```mermaid
        flowchart LR
            A[New order] -->|check stock| B{In stock?}
            B --> C[포장하기]
            B --> D["Ask <b>supplier</b>"]
            style A fill:#ff0000,color:#ffffff
        ```

        After it.
        """.ReplaceLineEndings("\n"); // the same whatever line ends the source file has

    private string Save(string markdown, string name = "orders.md")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllText(path, markdown);
        return path;
    }

    private async Task WithRenderer(Func<ConverterCatalog, Task> run)
    {
        var renderer = EngineEnvironment.FileeRenderer;
        EngineEnvironment.FileeRenderer = true;
        try
        {
            var catalog = WithoutPandoc(fx);
            catalog.Refresh();
            await run(catalog);
        }
        finally
        {
            EngineEnvironment.FileeRenderer = renderer;
            fx.Catalog.Refresh();
        }
    }

    [Fact]
    public async Task The_pdf_has_the_chart_as_vectors_with_its_text() => await WithRenderer(async catalog =>
    {
        using var pdf = PigDocument.Open(await ConvertAsync(catalog, Save(Example), "pdf"));
        var page = pdf.GetPage(1);
        var text = page.Text.Replace(" ", "", StringComparison.Ordinal);
        foreach (var part in new[] { "Neworder", "checkstock", "Instock?", "Asksupplier", "Afterit." })
            Assert.Contains(part, text, StringComparison.Ordinal);
        Assert.DoesNotContain("-->", text, StringComparison.Ordinal);
        Assert.DoesNotContain("flowchart", text, StringComparison.Ordinal);
        Assert.Empty(page.GetImages());
        // The chart runs left to right inside the page.
        double At(string word) => page.GetWords().First(w => w.Text.Contains(word, StringComparison.Ordinal)).BoundingBox.Left;
        Assert.True(At("New") > 40 && At("New") < At("check") && At("check") < At("stock?"), "order on the page");
        Assert.All(page.Letters, l => Assert.InRange(l.BoundingBox.Right, 0, page.Width));
    });

    [Fact]
    public async Task Word_and_the_other_writers_get_a_picture_of_it()
    {
        var source = Save(Example);
        foreach (var target in new[] { "docx", "hwpx", "odt", "pptx", "epub" })
        {
            using var zip = ZipFile.OpenRead(await ConvertAsync(WithoutPandoc(fx), source, target));
            var picture = Assert.Single(zip.Entries, e => e.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !e.FullName.StartsWith("Preview/", StringComparison.Ordinal) && e.Length > 2_000);
            using var stream = picture.Open();
            using var bitmap = SKBitmap.Decode(stream);
            Assert.True(bitmap.Width > 600 && bitmap.Width > bitmap.Height, $"{target}: {bitmap.Width} × {bitmap.Height}");
            // The first node, at the left, is red.
            var red = Enumerable.Range(0, bitmap.Width / 4).SelectMany(x => Enumerable.Range(0, bitmap.Height).Select(y => bitmap.GetPixel(x, y)))
                .Count(p => p is { Red: > 250, Green: < 5, Blue: < 5 });
            Assert.True(red > 1_000, $"{target}: {red} red pixels");
        }
    }

    [Fact]
    public async Task A_web_page_holds_the_drawing_and_no_script()
    {
        var html = await File.ReadAllTextAsync(await ConvertAsync(WithoutPandoc(fx), Save(Example + "\n```mermaid\ngraph TD\nA[\"<img src=x onerror=alert(1)>#lt;script#gt;alert(2)\"]\n```\n"), "html"), Token);
        var drawings = Regex.Matches(html, "<svg.*?</svg>", RegexOptions.Singleline);
        Assert.Equal(2, drawings.Count);
        var svg = XElement.Parse(drawings[0].Value);
        var text = string.Join("|", svg.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value));
        Assert.Equal("New order|In stock?|포장하기|Ask supplier|check stock", text);
        Assert.Contains("max-width:100%", (string)svg.Attribute("style")!);
        Assert.DoesNotContain("flowchart LR", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(2)", drawings[1].Value);
        Assert.All(XElement.Parse(drawings[1].Value).DescendantsAndSelf(), e => Assert.Contains(e.Name.LocalName, new[] { "svg", "path", "text", "tspan", "title" }));
    }

    [Fact]
    public async Task Markup_and_plain_text_keep_the_code()
    {
        var source = Save(Example);
        foreach (var target in new[] { "txt", "rst", "org" })
            Assert.Contains("A[New order] -->|check stock| B{In stock?}", await File.ReadAllTextAsync(await ConvertAsync(WithoutPandoc(fx), source, target), Token));
    }

    [Theory]
    [InlineData("```mermaid\nsequenceDiagram\n  A->>B: Hello there\n```", "A->>B: Hello there")]
    [InlineData("```mermaid\ngraph TD\nA[open --> B\n```", "A[open --> B")]
    [InlineData("```\ngraph TD\nA --> B\n```", "A --> B")]
    [InlineData("    graph TD\n    A --> B", "A --> B")]
    public void What_isnt_a_flowchart_stays_the_code_block_it_was(string markdown, string code)
    {
        var folder = fx.NewFolder();
        var with = MarkdownReader.Read(markdown, folder, null, null, diagramFolder: Path.Combine(folder, "media"));
        var without = MarkdownReader.Read(markdown, folder);
        Assert.Contains(Texts(with), t => t.Contains(code, StringComparison.Ordinal));
        Assert.Equal(Texts(without), Texts(with));
        Assert.IsType<HTable>(Assert.Single(with.Sections[0].Blocks));
        Assert.False(Directory.Exists(Path.Combine(folder, "media")));
    }

    [Fact]
    public void A_large_chart_fits_the_page()
    {
        var wide = "```mermaid\ngraph LR\n" + string.Concat(Enumerable.Range(0, 40).Select(i => $"n{i}[Step number {i}] --> n{i + 1}\n")) + "```";
        var tall = wide.Replace("graph LR", "graph TD", StringComparison.Ordinal);
        foreach (var markdown in new[] { wide, tall, "> " + wide.Replace("\n", "\n> ", StringComparison.Ordinal) })
        {
            var folder = fx.NewFolder();
            var document = MarkdownReader.Read(markdown, folder, null, null, diagramFolder: folder);
            var image = Assert.IsType<HImage>(Assert.Single(Assert.IsType<HParagraph>(Assert.Single(document.Sections[0].Blocks)).Inlines));
            Assert.InRange(image.Width!.Value, 1, 42_500);
            Assert.InRange(image.Height!.Value, 1, 59_500);
            var deck = image.Drawing!;
            Assert.Equal(deck.Width / deck.Height, (float)image.Width.Value / image.Height.Value, tolerance: deck.Width / deck.Height * 0.1f);
        }
    }

    // ───────────────────────── Limits ─────────────────────────

    [Fact]
    public void Hostile_charts_stay_code_in_time()
    {
        static string Many(int count, Func<int, string> line) => "graph TD\n" + string.Join('\n', Enumerable.Range(0, count).Select(line));
        string[] refused =
        [
            Many(FlowchartParser.MaxNodes + 1, i => $"n{i}"),
            "graph TD\n" + string.Join(" & ", Enumerable.Range(0, 40).Select(i => $"a{i}")) + " --> " + string.Join(" & ", Enumerable.Range(0, 40).Select(i => $"b{i}")),
            "graph TD\n" + string.Concat(Enumerable.Repeat("subgraph x\n", FlowchartParser.MaxDepth + 1)) + "a\n" + string.Concat(Enumerable.Repeat("end\n", FlowchartParser.MaxDepth + 1)),
            "graph TD\nA[" + new string('x', FlowchartParser.MaxCharacters) + "]",
            "graph TD\nA" + new string('[', 40_000),
            "graph TD\nA --" + new string(' ', 40_000) + "\n",
            "graph TD\nA[" + string.Concat(Enumerable.Repeat("<b ", 15_000)),
        ];
        var started = DateTime.UtcNow;
        Assert.All(refused, code => Assert.Null(FlowchartDrawing.Of(code, Token)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20), $"took {DateTime.UtcNow - started}");
    }

    [Fact]
    public void The_largest_dense_chart_is_drawn_or_left_in_time()
    {
        var random = new Random(7);
        var code = "graph TD\n" + string.Join('\n', Enumerable.Range(0, FlowchartParser.MaxEdges).Select(_ => $"n{random.Next(300)} --> n{random.Next(300)}"));
        var started = DateTime.UtcNow;
        FlowchartDrawing.Of(code, Token);
        // A tree of 250 nodes with cross links, the size of a real large chart, is drawn.
        var tree = "graph LR\n" + string.Join('\n', Enumerable.Range(1, 249).Select(i => $"n{(i - 1) / 3}[Node number {(i - 1) / 3}] --> n{i}"))
            + "\n" + string.Join('\n', Enumerable.Range(0, 60).Select(i => $"n{i} -.-> n{i * 3 + 40}"));
        Assert.NotNull(FlowchartDrawing.Of(tree, Token));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(60), $"took {DateTime.UtcNow - started}");

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FlowchartDrawing.Of(code, cancel.Token));
    }

    [Fact]
    public void Mutated_charts_are_drawn_or_left()
    {
        var random = new Random(20261222);
        const string Signs = "[](){}<>|-=.~ox\"`&;:@#%/\\\n AB1한";
        var seed = Example[(Example.IndexOf("flowchart", StringComparison.Ordinal))..Example.IndexOf("```\n\nAfter", StringComparison.Ordinal)];
        for (var round = 0; round < 400; round++)
        {
            var code = new StringBuilder(seed);
            for (var change = random.Next(1, 6); change > 0; change--)
            {
                var at = random.Next(code.Length);
                if (random.Next(2) == 0)
                    code.Remove(at, Math.Min(random.Next(1, 5), code.Length - at));
                else
                    code.Insert(at, Signs[random.Next(Signs.Length)]);
            }
            if (FlowchartParser.Parse(code.ToString()) is { } chart)
                Lay(chart);
        }
    }
}
