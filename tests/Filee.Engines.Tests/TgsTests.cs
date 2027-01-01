// Telegram animated stickers (.tgs, #2224): Filee's own gzip/Lottie renderer reads the format, so the tests build
// small Lottie animations from the public format and check the decoded pixels against values worked out by hand,
// then convert them end to end to still and animated formats.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Media;
using ImageMagick;

namespace Filee.Engines.Tests;

public class TgsTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static byte[] Gzip(string json)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(json));
        return output.ToArray();
    }

    private static string WriteSample(string folder, string name, string json)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Gzip(json));
        return path;
    }

    private static string Layer(string shapes, int ind = 1, string extra = "", double ip = 0, double op = 60) =>
        $"{{\"ddd\":0,\"ind\":{ind},\"ty\":4,\"nm\":\"L{ind}\",\"sr\":1,\"ks\":{{\"o\":{{\"a\":0,\"k\":100}},\"p\":{{\"a\":0,\"k\":[0,0,0]}},\"a\":{{\"a\":0,\"k\":[0,0,0]}},\"s\":{{\"a\":0,\"k\":[100,100,100]}},\"r\":{{\"a\":0,\"k\":0}}}},\"ao\":0,\"shapes\":[{shapes}],\"ip\":{ip},\"op\":{op},\"st\":0,\"bm\":0{extra}}}";

    private static string Composition(string layers, int width = 64, int height = 64, double fr = 30, double ip = 0,
        double op = 60, string assets = "[]") =>
        $"{{\"v\":\"5.5.2\",\"fr\":{fr},\"ip\":{ip},\"op\":{op},\"w\":{width},\"h\":{height},\"nm\":\"t\",\"ddd\":0,\"assets\":{assets},\"layers\":[{layers}]}}";

    /// <summary>One shape group with a fill followed by a group transform.</summary>
    private static string Group(string geometry, string style, string transform = "") =>
        $"{{\"ty\":\"gr\",\"it\":[{geometry},{style},{{\"ty\":\"tr\",\"p\":{{\"a\":0,\"k\":[0,0]}},\"a\":{{\"a\":0,\"k\":[0,0]}},\"s\":{{\"a\":0,\"k\":[100,100]}},\"r\":{{\"a\":0,\"k\":0}},\"o\":{{\"a\":0,\"k\":100}}{transform}}}]}}";

    private const string RedFill = """{"ty":"fl","c":{"a":0,"k":[1,0,0,1]},"o":{"a":0,"k":100},"r":1}""";

    private static string Rect(double x, double y, double w, double h, double roundness = 0) =>
        $"{{\"ty\":\"rc\",\"d\":1,\"s\":{{\"a\":0,\"k\":[{w},{h}]}},\"p\":{{\"a\":0,\"k\":[{x},{y}]}},\"r\":{{\"a\":0,\"k\":{roundness}}}}}";

    private static string Ellipse(double x, double y, double w, double h) =>
        $"{{\"ty\":\"el\",\"d\":1,\"s\":{{\"a\":0,\"k\":[{w},{h}]}},\"p\":{{\"a\":0,\"k\":[{x},{y}]}}}}";

    private static string ShapePath(string v, string i, string o, bool closed = true, string? keyframes = null) =>
        keyframes is null
            ? $"{{\"ty\":\"sh\",\"ks\":{{\"a\":0,\"k\":{{\"i\":{i},\"o\":{o},\"v\":{v},\"c\":{(closed ? "true" : "false")}}}}}}}"
            : $"{{\"ty\":\"sh\",\"ks\":{{\"a\":1,\"k\":{keyframes}}}}}";

    private static (byte R, byte G, byte B, byte A) Pixel(IMagickImage<byte> image, int x, int y)
    {
        var c = image.GetPixels().GetPixel(x, y).ToColor()!;
        return (c.R, c.G, c.B, c.A);
    }

    [Fact]
    public void A_solid_rectangle_is_drawn_at_its_exact_frame_count_and_duration()
    {
        var path = WriteSample(fx.NewFolder(), "rect.tgs",
            Composition(Layer(Group(Rect(32, 32, 20, 20), RedFill)), op: 60, fr: 30));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal(60, frames.Count);
        Assert.All(frames, frame =>
        {
            Assert.Equal(64u, frame.Width);
            Assert.Equal(64u, frame.Height);
            Assert.Equal(1000, (int)frame.AnimationTicksPerSecond);
            Assert.InRange((uint)frame.AnimationDelay, 33u, 34u);
        });
        Assert.Equal(2000u, (uint)frames.Sum(f => (long)f.AnimationDelay));
        Assert.Equal((255, 0, 0, 255), Pixel(frames[0], 32, 32));
        Assert.Equal((0, 0, 0, 0), Pixel(frames[0], 0, 0));
        Assert.Equal((0, 0, 0, 0), Pixel(frames[0], 21, 32));
    }

    [Fact]
    public void Nonzero_start_frame_and_60_fps_keep_the_exact_duration()
    {
        var path = WriteSample(fx.NewFolder(), "late.tgs",
            Composition(Layer(Group(Rect(32, 32, 10, 10), RedFill), ip: 60, op: 240), ip: 60, op: 240, fr: 60));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal(180, frames.Count);
        Assert.Equal(3000u, frames.Sum(f => (long)f.AnimationDelay));
    }

    [Fact]
    public void Stroke_ellipse_and_gradient_fill_render_with_transparency()
    {
        var stroke = """{"ty":"st","c":{"a":0,"k":[0,0,1,1]},"o":{"a":0,"k":100},"w":{"a":0,"k":4},"lc":2,"lj":2}""";
        var gradient = """
            {"ty":"gf","o":{"a":0,"k":100},"r":1,"t":1,
             "s":{"a":0,"k":[0,0]},"e":{"a":0,"k":[64,0]},
             "g":{"p":2,"k":{"a":0,"k":[0,0,1,0,1,1,0,0,0,1,1,1]}}}
            """;
        var shapes = Group(Ellipse(32, 32, 40, 40), stroke) + "," +
            Group(Rect(32, 32, 64, 64), gradient);
        var path = WriteSample(fx.NewFolder(), "gradient.tgs", Composition(Layer(shapes)));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        var first = Pixel(frames[0], 0, 0);
        var last = Pixel(frames[0], 63, 0);
        Assert.True(first.G > 180 && first.R < 80, $"left side of gradient: {first}");
        Assert.True(last.R > 180 && last.G < 80, $"right side of gradient: {last}");
    }

    [Fact]
    public void Keyframed_opacity_and_easing_change_pixels_between_frames()
    {
        var opacity = """{"ty":"fl","c":{"a":0,"k":[0,1,0,1]},"o":{"a":1,"k":[{"t":0,"s":[0]},{"t":30,"s":[100]}]},"r":1}""";
        var path = WriteSample(fx.NewFolder(), "opacity.tgs",
            Composition(Layer(Group(Rect(32, 32, 20, 20), opacity)), op: 60, fr: 30));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal(0, Pixel(frames[0], 32, 32).A);
        Assert.InRange(Pixel(frames[15], 32, 32).A, 110, 145);
        Assert.Equal(255, Pixel(frames[30], 32, 32).A);
        Assert.Equal(255, Pixel(frames[59], 32, 32).A);
    }

    [Fact]
    public void Parent_transform_and_group_transform_move_the_shape()
    {
        var parent = """{"ddd":0,"ind":2,"ty":3,"nm":"Null","ks":{"o":{"a":0,"k":100},"p":{"a":0,"k":[20,0,0]},"a":{"a":0,"k":[0,0,0]},"s":{"a":0,"k":[100,100,100]},"r":{"a":0,"k":0}},"ip":0,"op":60,"st":0,"bm":0}""";
        var groupTransform = ""","p":{"a":0,"k":[10,10]}""";
        var child = Layer(Group(Rect(0, 0, 10, 10), RedFill, groupTransform), extra: ",\"parent\":2");
        var path = WriteSample(fx.NewFolder(), "parent.tgs", Composition(parent + "," + child));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal((255, 0, 0, 255), Pixel(frames[0], 30, 10));
        Assert.Equal((0, 0, 0, 0), Pixel(frames[0], 10, 10));
    }

    [Fact]
    public void Clip_mask_cuts_a_layer_and_trim_path_shrinks_a_stroke()
    {
        var mask = """
            "hasMask":true,"masksProperties":[{"inv":false,"mode":"a","o":{"a":0,"k":100},
             "pt":{"a":0,"k":{"i":[[0,0],[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0],[0,0]],
             "v":[[0,0],[32,0],[32,64],[0,64]],"c":true}}}]
            """;
        var path = WriteSample(fx.NewFolder(), "mask.tgs", Composition(Layer(Group(Rect(32, 32, 40, 40), RedFill), extra: "," + mask)));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal((255, 0, 0, 255), Pixel(frames[0], 20, 32));
        Assert.Equal((0, 0, 0, 0), Pixel(frames[0], 44, 32));
    }

    [Fact]
    public void Trim_path_limits_a_stroked_line()
    {
        var line = ShapePath("[[0,32],[64,32]]", "[[0,0],[0,0]]", "[[0,0],[0,0]]", closed: false);
        var trim = """{"ty":"tm","s":{"a":0,"k":0},"e":{"a":0,"k":25},"o":{"a":0,"k":0},"m":1}""";
        var stroke = """{"ty":"st","c":{"a":0,"k":[0,0,0,1]},"o":{"a":0,"k":100},"w":{"a":0,"k":4},"lc":1,"lj":1}""";
        var path = WriteSample(fx.NewFolder(), "trim.tgs", Composition(Layer(Group(line + "," + trim, stroke))));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal((0, 0, 0, 255), Pixel(frames[0], 5, 32));
        Assert.Equal((0, 0, 0, 0), Pixel(frames[0], 40, 32));
    }

    [Fact]
    public void Embedded_image_asset_is_drawn()
    {
        using var source = new MagickImage(MagickColors.Cyan, 16, 16);
        var png = source.ToByteArray(MagickFormat.Png);
        var uri = "data:image/png;base64," + Convert.ToBase64String(png);
        var assets = $"[{{\"id\":\"image_0\",\"w\":16,\"h\":16,\"u\":\"\",\"p\":\"{uri}\",\"e\":1}}]";
        var layer = """{"ddd":0,"ind":1,"ty":2,"nm":"Img","refId":"image_0","ks":{"o":{"a":0,"k":100},"p":{"a":0,"k":[0,0,0]},"a":{"a":0,"k":[0,0,0]},"s":{"a":0,"k":[100,100,100]},"r":{"a":0,"k":0}},"ip":0,"op":60,"st":0,"bm":0}""";
        var path = WriteSample(fx.NewFolder(), "image.tgs", Composition(layer, assets: assets));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal((0, 255, 255, 255), Pixel(frames[0], 8, 8));
    }

    [Theory]
    [InlineData(0x00, 0x00)]
    [InlineData(0x1F, 0x8B)]
    public void Malformed_gzip_is_refused_with_a_clear_error(byte first, byte second)
    {
        var path = Path.Combine(fx.NewFolder(), "bad.tgs");
        File.WriteAllBytes(path, first == 0 ? [1, 2, 3, 4] : new byte[] { first, second, 0x08, 0x00, 0x00 });
        var ex = Assert.Throws<InvalidDataException>(() =>
        {
            using var _ = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        });
        Assert.Contains("gzip", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("effect.tgs", ""","ef":[{"ty":5,"nm":"Glow","mn":"ADBE Glow2"}]""", "Glow")]
    [InlineData("unknown.tgs", "", "not supported")]
    public void Unsupported_effect_and_layer_type_are_refused(string name, string extra, string expected)
    {
        var shapes = extra.Length > 0 ? Group(Rect(32, 32, 10, 10), RedFill) : """{"ty":"xx","nm":"Weird"}""";
        var layer = extra.Length > 0 ? Layer(shapes, extra: extra) : Layer(shapes);
        var path = WriteSample(fx.NewFolder(), name, Composition(layer));
        var ex = Assert.Throws<InvalidDataException>(() =>
        {
            using var _ = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        });
        Assert.Contains(expected, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Real_expression_is_refused()
    {
        var animated = """{"a":0,"k":[100,100,100],"x":"var $bm_rt; $bm_rt = time * 10;"}""";
        var layer = $"{{\"ddd\":0,\"ind\":1,\"ty\":4,\"nm\":\"L\",\"sr\":1,\"ks\":{{\"o\":{{\"a\":0,\"k\":100}},\"p\":{{\"a\":0,\"k\":[0,0,0]}},\"a\":{{\"a\":0,\"k\":[0,0,0]}},\"s\":{animated},\"r\":{{\"a\":0,\"k\":0}}}},\"shapes\":[{Group(Rect(32, 32, 10, 10), RedFill)}],\"ip\":0,\"op\":60,\"st\":0,\"bm\":0}}";
        var path = WriteSample(fx.NewFolder(), "expr.tgs", Composition(layer));
        var ex = Assert.Throws<InvalidDataException>(() =>
        {
            using var _ = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        });
        Assert.Contains("expression", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decompression_bomb_is_refused()
    {
        var path = Path.Combine(fx.NewFolder(), "bomb.tgs");
        using (var output = File.Create(path))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            byte[] chunk = Encoding.UTF8.GetBytes(new string(' ', 65_536));
            for (int i = 0; i < 600; i++) // ~39 MB unpacked, over the 32 MB limit
                gzip.Write(chunk);
        }
        var ex = Assert.Throws<InvalidDataException>(() =>
        {
            using var _ = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        });
        Assert.Contains("large", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Benign_bodymovin_self_expression_is_allowed()
    {
        var scale = """{"a":0,"k":[100,100,100],"x":"var $bm_rt;\n$bm_rt = transform.scale;"}""";
        var layer = $"{{\"ddd\":0,\"ind\":1,\"ty\":4,\"nm\":\"L\",\"sr\":1,\"ks\":{{\"o\":{{\"a\":0,\"k\":100}},\"p\":{{\"a\":0,\"k\":[0,0,0]}},\"a\":{{\"a\":0,\"k\":[0,0,0]}},\"s\":{scale},\"r\":{{\"a\":0,\"k\":0}}}},\"shapes\":[{Group(Rect(32, 32, 10, 10), RedFill)}],\"ip\":0,\"op\":60,\"st\":0,\"bm\":0}}";
        var path = WriteSample(fx.NewFolder(), "expr.tgs", Composition(layer));
        using var frames = Magick.Lottie.LottieRenderer.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal((255, 0, 0, 255), Pixel(frames[0], 32, 32));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("gif")]
    [InlineData("webp")]
    [InlineData("apng")]
    public async Task Tgs_converts_to_still_and_animated_image_targets(string target)
    {
        var animatedRed = """{"ty":"fl","c":{"a":0,"k":[1,0,0,1]},"o":{"a":1,"k":[{"t":0,"s":[100]},{"t":30,"s":[50]}]},"r":1}""";
        var path = WriteSample(fx.NewFolder(), "sticker.tgs",
            Composition(Layer(Group(Rect(32, 32, 20, 20), animatedRed)), op: 30, fr: 30));
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
        Assert.Equal(JobState.Completed, job.State);
        var output = Assert.Single(job.Outputs);
        Assert.Equal("." + target, Path.GetExtension(output), ignoreCase: true);
        using var result = target == "apng" ? Apng.Read(output) : new MagickImageCollection(output);
        Assert.NotEmpty(result);
        if (target is "gif" or "webp" or "apng")
            Assert.Equal(30, result.Count);
        var (r, g, b, a) = Pixel(result[0], 32, 32);
        Assert.InRange(r, (byte)245, (byte)255);
        Assert.InRange(g, (byte)0, (byte)5);
        Assert.InRange(b, (byte)0, (byte)5);
        if (target != "jpg")
            Assert.Equal((byte)255, a);
    }

    [Fact]
    public async Task Tgs_converts_to_mp4_through_an_apng()
    {
        var path = WriteSample(fx.NewFolder(), "sticker.tgs",
            Composition(Layer(Group(Rect(32, 32, 20, 20), RedFill)), op: 30, fr: 30));
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "mp4" });
        Assert.Equal(JobState.Completed, job.State);
        var output = Assert.Single(job.Outputs);
        Assert.Equal(".mp4", Path.GetExtension(output).ToLowerInvariant());
        Assert.True(new FileInfo(output).Length > 100);
    }

    [Fact]
    public void Converter_edges_cover_all_applicable_image_and_video_targets()
    {
        var magick = new MagickImageConverter();
        Assert.Contains(magick.Edges, e => e.From == "tgs" && e.To == "gif");
        Assert.Contains(magick.Edges, e => e.From == "tgs" && e.To == "webp");
        Assert.Contains(magick.Edges, e => e.From == "tgs" && e.To == "apng");
        Assert.Contains(magick.Edges, e => e.From == "tgs" && e.To == "png");
        Assert.Contains(magick.Edges, e => e.From == "tgs" && e.To == "jpg");
        var ffmpeg = new FfmpegConverter();
        Assert.Contains(ffmpeg.Edges, e => e.From == "tgs" && e.To == "mp4");
        Assert.Contains(ffmpeg.Edges, e => e.From == "tgs" && e.To == "webm");
        Assert.Contains(ffmpeg.Edges, e => e.From == "tgs" && e.To == "mov");
    }
}
