// Excalidraw drawings (.excalidraw, #2480) drawn as SVG, PNG and PDF through the production conversion path.
// Synthetic scenes cover the element kinds, geometry, text, pictures, budgets and failures; the official Excalidraw
// sample scene (MIT, pinned below) covers a real file with text, arrows, a freehand stroke and sticky notes.

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Vector.Excalidraw;
using ImageMagick;

namespace Filee.Engines.Tests;

public class ExcalidrawTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly XNamespace SvgNs = "http://www.w3.org/2000/svg";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The official Excalidraw sample, pinned: excalidraw/excalidraw c2afe49b (.github/assets/banner/scene.excalidraw), MIT.</summary>
    private const string OfficialSha256 = "593F568A972C73F1A1ED311557308A029F4A44BCB5A1AF5871F4672B88B616A5";

    private static JsonNode? Node(object? value) => value switch
    {
        null => null,
        JsonNode node => node,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        _ => JsonSerializer.SerializeToNode(value),
    };

    private static JsonObject Shape(string id, string type, double x = 0, double y = 0, double width = 100, double height = 50,
        params (string Key, object? Value)[] fields)
    {
        var element = new JsonObject
        {
            ["id"] = id,
            ["type"] = type,
            ["x"] = x,
            ["y"] = y,
            ["width"] = width,
            ["height"] = height,
            ["angle"] = 0.0,
            ["strokeColor"] = "#1e1e1e",
            ["backgroundColor"] = "transparent",
            ["fillStyle"] = "solid",
            ["strokeWidth"] = 2.0,
            ["strokeStyle"] = "solid",
            ["roughness"] = 1,
            ["opacity"] = 100,
            ["groupIds"] = new JsonArray(),
            ["frameId"] = null,
            ["roundness"] = null,
            ["seed"] = 1,
            ["version"] = 1,
            ["versionNonce"] = 1,
            ["isDeleted"] = false,
            ["boundElements"] = null,
            ["updated"] = 1,
            ["link"] = null,
            ["locked"] = false,
        };
        foreach (var (key, value) in fields)
            element[key] = Node(value);
        return element;
    }

    private static JsonObject Shape(string id, string type, double x, double y, double width, double height) =>
        Shape(id, type, x, y, width, height, []);

    private static JsonArray PointList(params (double X, double Y)[] points)
    {
        var list = new JsonArray();
        foreach (var (x, y) in points)
            list.Add(new JsonArray(x, y));
        return list;
    }

    private static JsonObject Embedded(string id, string mime, byte[] bytes) => new()
    {
        ["mimeType"] = mime,
        ["id"] = id,
        ["dataURL"] = $"data:{mime};base64,{Convert.ToBase64String(bytes)}",
        ["created"] = 1,
    };

    private static string Scene(JsonObject[] elements, JsonObject? files = null, string background = "#ffffff")
    {
        var array = new JsonArray();
        foreach (var element in elements)
            array.Add(element.DeepClone());
        return new JsonObject
        {
            ["type"] = "excalidraw",
            ["version"] = 2,
            ["source"] = "https://excalidraw.com",
            ["elements"] = array,
            ["appState"] = new JsonObject { ["viewBackgroundColor"] = background },
            ["files"] = files?.DeepClone() ?? new JsonObject(),
        }.ToJsonString();
    }

    private string Write(string json, string name = "drawing.excalidraw")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return path;
    }

    private async Task<(string Path, FileResult File)> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, $"{job.State}: " + string.Join("; ",
            job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (Assert.Single(job.Outputs), Assert.Single(job.Files));
    }

    private async Task<FileResult> FailAsync(string input, string target = "svg")
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Empty(job.Outputs);
        return Assert.Single(job.Files);
    }

    private static double[] ViewBox(XDocument svg)
    {
        var root = svg.Root!;
        Assert.Equal(SvgNs + "svg", root.Name);
        return [.. root.Attribute("viewBox")!.Value.Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture))];
    }

    private static void AssertTextInside(XDocument svg, string value, double left, double top, double right, double bottom)
    {
        var text = svg.Descendants(SvgNs + "text").First(t => t.Value.Contains(value, StringComparison.Ordinal));
        var x = double.Parse(text.Attribute("x")!.Value, CultureInfo.InvariantCulture);
        var y = double.Parse(text.Attribute("y")!.Value, CultureInfo.InvariantCulture);
        Assert.True(x >= left && x <= right && y >= top && y <= bottom,
            $"\"{value}\" is at ({x}, {y}), outside its element ({left}, {top})–({right}, {bottom})");
    }

    // ───────────────────────── Drawing ─────────────────────────

    [Fact]
    public async Task Basic_shapes_text_lines_and_arrows_are_drawn_and_decode()
    {
        var elements = new[]
        {
            Shape("rect", "rectangle", 0, 0, 120, 70, ("backgroundColor", "#ff0000"), ("strokeColor", "#000000")),
            Shape("ell", "ellipse", 140, 0, 100, 60, ("backgroundColor", "#00aa00"), ("strokeColor", "#006600")),
            Shape("dia", "diamond", 260, 0, 100, 80, ("backgroundColor", "#0000ff"), ("strokeColor", "#000066")),
            Shape("note", "stickynote", 0, 100, 120, 120, ("backgroundColor", "#ffec99"), ("strokeColor", "#1e1e1e")),
            Shape("txt", "text", 10, 240, 240, 50, ("text", "Hello\n<tag> & \"quoted\""), ("fontSize", 20.0),
                ("fontFamily", 5), ("textAlign", "left"), ("verticalAlign", "top"), ("lineHeight", 1.25)),
            Shape("line", "line", 0, 0, 0, 0, ("points", PointList((0, 0), (80, 0), (80, 40))), ("strokeColor", "#00aa00"),
                ("strokeStyle", "dashed")),
            Shape("arrow", "arrow", 0, 0, 0, 0, ("points", PointList((20, 300), (120, 340))), ("strokeColor", "#ff00ff"),
                ("endArrowhead", "arrow"), ("startArrowhead", "dot")),
            Shape("free", "freedraw", 0, 0, 0, 0, ("points", PointList((200, 300), (210, 310), (230, 305), (250, 320))),
                ("strokeColor", "#123456"), ("strokeWidth", 3.0)),
            Shape("dotted", "rectangle", 0, 350, 100, 40, ("backgroundColor", "#123456"), ("strokeColor", "#0000ff"),
                ("strokeStyle", "dotted"), ("roundness", new JsonObject { ["type"] = 3 })),
            Shape("wedge", "ellipse", 300, 100, 80, 80, ("backgroundColor", "#ff0000"), ("strokeColor", "transparent"),
                ("arc", new JsonObject { ["start"] = 0.0, ["sweep"] = Math.PI / 2 })),
        };
        var input = Write(Scene(elements, background: "#f0f0f0"));
        var bytes = File.ReadAllBytes(input);

        var svgPath = (await ConvertAsync(input, "svg")).Path;
        var svg = XDocument.Parse(File.ReadAllText(svgPath));
        var text = File.ReadAllText(svgPath);
        Assert.Contains("fill=\"#F0F0F0\"", text);
        Assert.Contains("fill=\"#FF0000\"", text);
        Assert.Contains("fill=\"#00AA00\"", text);
        Assert.Contains("fill=\"#0000FF\"", text);
        Assert.Contains("fill=\"#FFEC99\"", text);
        Assert.Contains("stroke-dasharray=\"8 6\"", text); // the dashed line
        Assert.Contains("stroke-dasharray=\"2 6\"", text); // the dotted rectangle
        Assert.Contains("rx=\"10\"", text);                // the rounded rectangle
        Assert.Contains("A40 40 0 0 1", text);             // the ellipse wedge
        Assert.Contains("<ellipse", text);
        Assert.Contains("<circle", text); // the dot arrow head
        var texts = string.Concat(svg.Descendants(SvgNs + "text").Select(t => t.Value));
        Assert.Contains("Hello", texts);
        Assert.Contains("<tag>", texts);
        Assert.Contains("\"quoted\"", texts);
        Assert.Contains(svg.Descendants(SvgNs + "path"), p => p.Attribute("d")?.Value.Length > 0);

        using (var png = new MagickImage((await ConvertAsync(input, "png")).Path))
        {
            Assert.True(png.Width > 100 && png.Height > 100);
            Assert.True(png.Histogram().Count > 2, "the drawing isn't blank");
        }
        var pdf = File.ReadAllBytes((await ConvertAsync(input, "pdf")).Path);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Equal(bytes, File.ReadAllBytes(input)); // inputs are never modified
    }

    [Fact]
    public async Task Input_order_controls_the_drawing_order_without_duplicating_or_losing_clips()
    {
        var red = Shape("red", "rectangle", 0, 0, 100, 100, ("backgroundColor", "#ff0000"), ("strokeColor", "transparent"));
        var blue = Shape("blue", "rectangle", 30, 30, 100, 100, ("backgroundColor", "#0000ff"), ("strokeColor", "transparent"));
        var ab = File.ReadAllText((await ConvertAsync(Write(Scene([red, blue]), "ab.excalidraw"), "svg")).Path);
        var ba = File.ReadAllText((await ConvertAsync(Write(Scene([blue, red]), "ba.excalidraw"), "svg")).Path);
        Assert.True(ab.IndexOf("fill=\"#FF0000\"", StringComparison.Ordinal) < ab.IndexOf("fill=\"#0000FF\"", StringComparison.Ordinal));
        Assert.True(ba.IndexOf("fill=\"#0000FF\"", StringComparison.Ordinal) < ba.IndexOf("fill=\"#FF0000\"", StringComparison.Ordinal));
        Assert.Equal(1, ab.Split("fill=\"#FF0000\"").Length - 1);
        Assert.Equal(1, ab.Split("fill=\"#0000FF\"").Length - 1);
    }

    [Fact]
    public async Task Rotation_and_negative_coordinates_shape_the_output_box()
    {
        var rotated = Write(Scene([
            Shape("r", "rectangle", 10, 10, 100, 20, ("angle", Math.PI / 2), ("backgroundColor", "#ff0000"),
                ("strokeColor", "transparent")),
        ]), "rotated.excalidraw");
        var svgText = File.ReadAllText((await ConvertAsync(rotated, "svg")).Path);
        var root = XDocument.Parse(svgText).Root!;
        var vb = ViewBox(XDocument.Parse(svgText));
        var width = vb[2];
        var height = vb[3];
        Assert.Equal(52, width, 2); // 100×20 turned upright, plus 16 px margin on both sides
        Assert.Equal(132, height, 2);
        Assert.Equal("52", root.Attribute("width")?.Value);
        Assert.Equal("132", root.Attribute("height")?.Value);
        Assert.Contains("rotate(90 ", svgText);
        using (var png = new MagickImage((await ConvertAsync(rotated, "png")).Path))
            Assert.Equal(132.0 / 52.0, png.Height / (double)png.Width, 1);

        var negative = Write(Scene([
            Shape("n", "rectangle", -200, -150, 40, 30, ("backgroundColor", "#00ff00")),
        ]), "negative.excalidraw");
        var negativeDoc = XDocument.Parse(File.ReadAllText((await ConvertAsync(negative, "svg")).Path));
        var nvb = ViewBox(negativeDoc);
        Assert.True(nvb[0] < -200 && nvb[1] < -150);
        using var negativePng = new MagickImage((await ConvertAsync(negative, "png")).Path);
        Assert.True(negativePng.Width >= 72 && negativePng.Height >= 62);
    }

    [Fact]
    public async Task Deleted_elements_are_not_drawn_or_bounded()
    {
        var input = Write(Scene([
            Shape("gone", "rectangle", 0, 0, 80, 80, ("backgroundColor", "#ff00ff"), ("isDeleted", true)),
            Shape("kept", "rectangle", 500, 500, 40, 40, ("backgroundColor", "#0000ff")),
        ]));
        var svgPath = (await ConvertAsync(input, "svg")).Path;
        var svg = File.ReadAllText(svgPath);
        Assert.DoesNotContain("#FF00FF", svg);
        Assert.Contains("#0000FF", svg);
        var vb = ViewBox(XDocument.Parse(svg));
        Assert.True(vb[0] > 400, "the deleted clip didn't expand the bounds");
    }

    [Fact]
    public async Task Text_handles_multiline_unicode_xml_and_center_alignment()
    {
        var input = Write(Scene([
            Shape("box", "rectangle", 0, 0, 200, 80, ("backgroundColor", "#eeeeee")),
            Shape("txt", "text", 0, 0, 200, 50, ("text", "第一行\n<tag> & \"q\""), ("fontSize", 20.0),
                ("fontFamily", 5), ("textAlign", "center"), ("verticalAlign", "middle"), ("lineHeight", 1.25),
                ("containerId", "box")),
        ]));
        var svgPath = (await ConvertAsync(input, "svg")).Path;
        var svgText = File.ReadAllText(svgPath);
        Assert.DoesNotContain("<script", svgText, StringComparison.Ordinal);
        Assert.DoesNotContain("<tag>", svgText, StringComparison.Ordinal);
        Assert.Contains("&lt;tag&gt;", svgText);
        var doc = XDocument.Parse(svgText);
        var texts = string.Concat(doc.Descendants(SvgNs + "text").Select(t => t.Value));
        Assert.Contains("第一行", texts);
        Assert.Contains("<tag>", texts);
        Assert.Contains("\"q\"", texts);
        var firstX = double.Parse(doc.Descendants(SvgNs + "text").First().Attribute("x")!.Value, CultureInfo.InvariantCulture);
        Assert.InRange(firstX, 40, 160); // centred inside the 200 px box, not at its left edge
        var ys = doc.Descendants(SvgNs + "text").Select(t => double.Parse(t.Attribute("y")!.Value, CultureInfo.InvariantCulture)).Distinct().ToList();
        Assert.True(ys.Count >= 2, "the two lines have different baselines");
        using var png = new MagickImage((await ConvertAsync(input, "png")).Path);
        Assert.True(png.Width >= 200 && png.Height >= 80);

        var only = Write(Scene([
            Shape("glyph", "text", 0, 0, 120, 40, ("text", "第一行"), ("fontSize", 20.0)),
        ]), "glyphs.excalidraw");
        using var glyphs = new MagickImage((await ConvertAsync(only, "png")).Path);
        Assert.True(glyphs.Histogram().Count > 2, "the Chinese glyphs were drawn, not left blank");
    }

    // ───────────────────────── Embedded pictures ─────────────────────────

    [Fact]
    public async Task Embedded_picture_is_embedded_once_and_cropped()
    {
        var png = EbookBuilders.Png(64, 40, MagickColors.Teal);
        var files = new JsonObject
        {
            ["pic"] = Embedded("pic", "image/png", png),
        };
        var input = Write(Scene([
            Shape("one", "image", 0, 0, 64, 40, ("fileId", "pic"), ("status", "saved"), ("scale", new JsonArray(1.0, 1.0))),
            Shape("two", "image", 100, 0, 32, 20, ("fileId", "pic"), ("status", "saved"), ("scale", new JsonArray(-1.0, 1.0)),
                ("crop", new JsonObject { ["x"] = 8.0, ["y"] = 4.0, ["width"] = 32.0, ["height"] = 20.0, ["naturalWidth"] = 64.0, ["naturalHeight"] = 40.0 })),
        ], files));
        var svgPath = (await ConvertAsync(input, "svg")).Path;
        var svg = File.ReadAllText(svgPath);
        Assert.Equal(1, svg.Split("<image ").Length - 1);
        Assert.Equal(2, svg.Split("<use ").Length - 1);
        Assert.Equal(1, svg.Split("data:image/png;base64,").Length - 1);
        Assert.Contains("clip-path=", svg);
        Assert.Contains("scale(-1 1)", svg);
        using var output = new MagickImage((await ConvertAsync(input, "png")).Path);
        Assert.True(output.Width >= 132 && output.Height >= 40);
    }

    [Fact]
    public async Task Transparent_pictures_and_backgrounds_keep_their_alpha()
    {
        var files = new JsonObject
        {
            ["alpha"] = Embedded("alpha", "image/png", EbookBuilders.Png(16, 16, MagickColors.Transparent)),
        };
        var input = Write(Scene([
            Shape("alpha", "image", 0, 0, 16, 16, ("fileId", "alpha"), ("status", "saved"), ("scale", new JsonArray(1.0, 1.0))),
        ], files, background: "transparent"));
        var svg = File.ReadAllText((await ConvertAsync(input, "svg")).Path);
        Assert.Contains("data:image/png;base64,", svg);
        Assert.DoesNotContain("fill=\"#FFFFFF\"", svg);
        using var png = new MagickImage((await ConvertAsync(input, "png")).Path);
        var center = png.GetPixels().GetPixel((int)png.Width / 2, (int)png.Height / 2).ToColor()!;
        Assert.Equal(0, center.A);
    }

    [Fact]
    public async Task Missing_damaged_and_external_pictures_are_left_out_with_a_notice()
    {
        var files = new JsonObject
        {
            ["bad"] = new JsonObject { ["mimeType"] = "image/png", ["id"] = "bad", ["dataURL"] = "data:image/png;base64,bm90IGFuIGltYWdl", ["created"] = 1 },
            ["ext"] = new JsonObject { ["mimeType"] = "image/png", ["id"] = "ext", ["dataURL"] = "https://example.invalid/remote.png", ["created"] = 1 },
        };
        var input = Write(Scene([
            Shape("rect", "rectangle", 0, 0, 50, 50, ("backgroundColor", "#00aa00")),
            Shape("missing", "image", 60, 0, 32, 32, ("fileId", "missing")),
            Shape("bad", "image", 100, 0, 32, 32, ("fileId", "bad")),
            Shape("ext", "image", 140, 0, 32, 32, ("fileId", "ext")),
        ], files));
        var (svgPath, file) = await ConvertAsync(input, "svg");
        Assert.Equal("notice.excalidraw_elements_left_out", file.NoticeKey);
        var svg = File.ReadAllText(svgPath);
        Assert.DoesNotContain("<image ", svg);
        Assert.DoesNotContain("example.invalid", svg);
        using var png = new MagickImage((await ConvertAsync(input, "png")).Path);
        Assert.True(png.Width >= 50 && png.Height >= 50);
    }

    [Fact]
    public async Task An_oversized_picture_is_refused_before_it_is_decoded()
    {
        // A valid PNG signature and IHDR chunk claiming 20000×20000 pixels (400 megapixels, over the budget).
        var huge = PngHeader(20_000, 20_000);
        var files = new JsonObject { ["huge"] = Embedded("huge", "image/png", huge) };
        var input = Write(Scene([
            Shape("rect", "rectangle", 0, 0, 50, 50, ("backgroundColor", "#00aa00")),
            Shape("img", "image", 60, 0, 32, 32, ("fileId", "huge")),
        ], files));
        var error = await FailAsync(input);
        Assert.Equal("error.excalidraw_too_large", error.ErrorKey);
    }

    // ───────────────────────── Real file ─────────────────────────

    [Fact]
    public async Task Official_excalidraw_scene_is_drawn_to_svg_png_and_pdf()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "excalidraw-official-scene.excalidraw");
        Assert.True(File.Exists(fixture), fixture);
        var before = File.ReadAllBytes(fixture);
        var normalized = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(before).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(OfficialSha256, Convert.ToHexString(SHA256.HashData(normalized)));
        var input = Path.Combine(fx.NewFolder(), "official.excalidraw");
        File.WriteAllBytes(input, before);

        var (svgPath, svgFile) = await ConvertAsync(input, "svg");
        Assert.Null(svgFile.NoticeKey); // every element type in the official sample is supported
        var svg = File.ReadAllText(svgPath);
        var doc = XDocument.Parse(svg);
        var texts = string.Concat(doc.Descendants(SvgNs + "text").Select(t => t.Value));
        Assert.Contains("Web app", texts);
        Assert.Contains("Signed", texts);
        Assert.Contains("Database", texts);
        Assert.Contains("Ship v2", texts);
        Assert.Contains("by Friday!", texts);
        Assert.Contains("#1971C2", svg);
        Assert.Contains("#FFEC99", svg);
        Assert.Contains("stroke", svg);
        var vb = ViewBox(doc);
        Assert.True(vb[2] > 700 && vb[3] > 300, $"{vb[2]}×{vb[3]}");
        AssertTextInside(doc, "Web app", 85, 165, 225, 245);
        AssertTextInside(doc, "Database", 740, 155, 915, 255);
        AssertTextInside(doc, "Ship v2", 66, 256, 200, 390);
        using (var png = new MagickImage((await ConvertAsync(input, "png")).Path))
        {
            Assert.True(png.Histogram().Count > 2, "the scene isn't blank");
            Assert.True(png.Width > 600 && png.Height > 250);
        }
        var pdf = File.ReadAllBytes((await ConvertAsync(input, "pdf")).Path);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Equal(before, File.ReadAllBytes(input));
    }

    // ───────────────────────── Refused, damaged and bounded ─────────────────────────

    [Theory]
    [InlineData("""{"name":"some other app","version":3}""")]
    [InlineData("""{"type":"excalidraw"}""")]
    [InlineData("""{"type":"excalidraw/clipboard","elements":[]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":{}}""")]
    [InlineData("""[1,2,3]""")]
    [InlineData("not json at all")]
    [InlineData("""<svg width="10"></svg>""")]
    public async Task A_file_that_is_not_excalidraw_is_refused(string content)
    {
        var error = await FailAsync(Write(content));
        Assert.Equal("error.excalidraw_not_excalidraw", error.ErrorKey);
    }

    [Theory]
    [InlineData("""{"type":"excalidraw","version":3,"elements":[]}""")]
    public void An_unsupported_version_is_refused(string content)
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => ExcalidrawScene.Parse(Encoding.UTF8.GetBytes(content), Ct));
        Assert.Equal("error.excalidraw_unsupported_version", ex.ErrorKey);
    }

    [Theory]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"rectangle","x":0,"y":0,"width":10,"height":10,"isDeleted":true}]}""")]
    public async Task A_scene_without_visible_elements_is_empty(string content)
    {
        var error = await FailAsync(Write(content));
        Assert.Equal("error.excalidraw_empty", error.ErrorKey);
    }

    [Theory]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[1]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"rectangle","x":0,"y":0,"height":10}]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"type":"rectangle","x":0,"y":0,"width":10,"height":10}]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"rectangle","x":"0","y":0,"width":10,"height":10}]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"rectangle","x":0,"y":0,"width":-5,"height":10}]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"rectangle","x":0,"y":0,"width":10,"height":10},{"id":"a","type":"rectangle","x":0,"y":0,"width":10,"height":10}]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"text","x":0,"y":0,"width":10,"height":10,"fontSize":-1}]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"arrow","x":0,"y":0,"width":10,"height":10}]}""")]
    [InlineData("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"image","x":0,"y":0,"width":10,"height":10,"scale":"big"}]}""")]
    public void A_damaged_scene_gives_a_clear_error(string content)
    {
        var ex = Assert.Throws<InvalidDataException>(() => ExcalidrawScene.Parse(Encoding.UTF8.GetBytes(content), Ct));
        Assert.StartsWith("The Excalidraw file is damaged", ex.Message);
    }

    [Fact]
    public void Deeply_nested_json_is_refused_without_a_stack_overflow()
    {
        var deep = """{"type":"excalidraw","elements":[],"x":""" + new string('[', 10_000) + new string(']', 10_000) + "}";
        Assert.Throws<InvalidDataException>(() => ExcalidrawScene.Parse(Encoding.UTF8.GetBytes(deep), Ct));
    }

    [Fact]
    public async Task Unknown_elements_are_left_out_with_a_notice()
    {
        var input = Write(Scene([
            Shape("rect", "rectangle", 0, 0, 50, 50, ("backgroundColor", "#00aa00")),
            Shape("future", "future-widget", 60, 0, 50, 50),
            Shape("iframe", "iframe", 120, 0, 50, 50, ("link", "https://example.invalid/page")),
        ]));
        var (svgPath, file) = await ConvertAsync(input, "svg");
        Assert.Equal("notice.excalidraw_elements_left_out", file.NoticeKey);
        var svg = File.ReadAllText(svgPath);
        Assert.Contains("#00AA00", svg);
        Assert.DoesNotContain("example.invalid", svg);
        Assert.DoesNotContain("future-widget", svg);
    }

    [Fact]
    public void Budgets_are_checked_before_anything_is_drawn()
    {
        static ConversionRefusedException Refused(string json) =>
            Assert.Throws<ConversionRefusedException>(() => ExcalidrawScene.Parse(Encoding.UTF8.GetBytes(json), Ct));

        var many = new StringBuilder();
        for (var i = 0; i <= ExcalidrawScene.MaxElements; i++)
        {
            if (i > 0)
                many.Append(',');
            many.Append("{}");
        }
        Assert.Equal("error.excalidraw_too_large", Refused($$"""{"type":"excalidraw","version":2,"elements":[{{many}}]}""").ErrorKey);
        Assert.Equal("error.excalidraw_too_large",
            Refused("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"rectangle","x":1000001,"y":0,"width":10,"height":10}]}""").ErrorKey);
        Assert.Equal("error.excalidraw_too_large",
            Refused("""{"type":"excalidraw","version":2,"elements":[{"id":"a","type":"rectangle","x":0,"y":0,"width":100001,"height":10}]}""").ErrorKey);
        var longText = new string('a', ExcalidrawScene.MaxTextLength + 1);
        Assert.Equal("error.excalidraw_too_large",
            Refused(JsonSerializer.Serialize(new { type = "excalidraw", version = 2, elements = new[] { new { id = "t", type = "text", x = 0, y = 0, width = 10, height = 10, text = longText } } })).ErrorKey);
        Assert.Equal("error.excalidraw_too_large",
            Assert.Throws<ConversionRefusedException>(() => ExcalidrawScene.Parse(new byte[ExcalidrawScene.MaxFileBytes + 1], Ct)).ErrorKey);
    }

    [Fact]
    public async Task A_scene_too_wide_to_draw_is_refused()
    {
        var input = Write(Scene([
            Shape("a", "rectangle", -120_000, 0, 10, 10),
            Shape("b", "rectangle", 120_000, 0, 10, 10),
        ]));
        var error = await FailAsync(input);
        Assert.Equal("error.excalidraw_too_large", error.ErrorKey);
    }

    // ───────────────────────── Safety, cancellation and ownership ─────────────────────────

    [Fact]
    public async Task Markup_in_text_and_paint_cannot_break_the_svg()
    {
        var input = Write(Scene([
            Shape("evil", "rectangle", 0, 0, 100, 50, ("strokeColor", "#fff\"/><script>alert(1)</script>"),
                ("backgroundColor", "#000\"/><script>alert(2)</script>")),
            Shape("txt", "text", 0, 60, 300, 200, ("text", "</text><script>alert(1)</script> & \u0001 \"q\""),
                ("fontSize", 16.0)),
        ]));
        var svgPath = (await ConvertAsync(input, "svg")).Path;
        var svg = File.ReadAllText(svgPath);
        Assert.DoesNotContain("<script", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0001", svg, StringComparison.Ordinal);
        _ = XDocument.Parse(svg); // well-formed XML
        using var png = new MagickImage((await ConvertAsync(input, "png")).Path);
        Assert.True(png.Width > 0 && png.Height > 0);
    }

    [Fact]
    public async Task Existing_output_survives_a_failed_conversion_and_no_temp_is_left()
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "bad.excalidraw");
        var existingSvg = Path.Combine(dir, "bad.svg");
        File.WriteAllText(input, """{"type":"excalidraw","version":2,"elements":[]}""");
        File.WriteAllText(existingSvg, "ORIGINAL_SVG_CONTENT");

        var preset = new Preset { TargetFormat = "svg", Output = { Conflict = ConflictPolicy.Overwrite } };
        var job = await fx.ConvertAsync([input], preset);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.excalidraw_empty", job.Files.Single().ErrorKey);
        Assert.Equal("ORIGINAL_SVG_CONTENT", File.ReadAllText(existingSvg));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ExcalidrawRenderer.WriteAtomically(existingSvg, "<svg/>", cts.Token));
        Assert.Equal("ORIGINAL_SVG_CONTENT", File.ReadAllText(existingSvg));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void Cancellation_is_honoured_by_the_reader_and_renderer()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var json = Scene([Shape("r", "rectangle", 0, 0, 50, 50)]);
        Assert.Throws<OperationCanceledException>(() => ExcalidrawScene.Parse(Encoding.UTF8.GetBytes(json), cts.Token));
        var scene = ExcalidrawScene.Parse(Encoding.UTF8.GetBytes(json), Ct);
        Assert.Throws<OperationCanceledException>(() => ExcalidrawRenderer.Render(scene, cts.Token));
    }

    private static byte[] PngHeader(uint width, uint height)
    {
        using var stream = new MemoryStream();
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0), width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        Chunk(stream, "IHDR"u8, header);
        Chunk(stream, "IDAT"u8, [0x78, 0x9c, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01]);
        Chunk(stream, "IEND"u8, []);
        return stream.ToArray();

        static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
            output.Write(length);
            output.Write(type);
            output.Write(data);
            var crcBytes = new byte[type.Length + data.Length];
            type.CopyTo(crcBytes);
            data.CopyTo(crcBytes.AsSpan(type.Length));
            var crc = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(crcBytes));
            output.Write(crc);
        }

        static uint Crc32(ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (byte value in data)
            {
                crc ^= value;
                for (var i = 0; i < 8; i++)
                    crc = crc >> 1 ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            }
            return ~crc;
        }
    }
}
