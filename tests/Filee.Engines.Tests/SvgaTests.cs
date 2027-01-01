// SVGA animations (.svga, #2215): Filee reads 1.x ZIP movie.spec JSON and 2.x zlib MovieEntity protobuf itself, draws
// bitmap sprites, vector paths/rects/ellipses, transforms, clips and alpha mattes with SkiaSharp, keeps frame timing,
// parses embedded audio cues without drawing MP3 bytes as pictures, and refuses malformed or oversized files.
// Fixtures are built from the public SVGA protocol (svga.proto) and 1.x JSON layout; no sample binaries are committed.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public class SvgaTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    // ---- protobuf writer, following the public com.opensource.svga schema -------------------------------

    private static byte[] Concat(params byte[][] parts)
    {
        var length = parts.Sum(part => part.Length);
        var result = new byte[length];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }

    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        while (value >= 0x80)
        {
            bytes.Add((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        bytes.Add((byte)value);
        return [.. bytes];
    }

    private static byte[] Tag(int field, int wire) => Varint((ulong)((field << 3) | wire));
    private static byte[] VarintField(int field, ulong value) => Concat(Tag(field, 0), Varint(value));
    private static byte[] FloatField(int field, float value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return Concat(Tag(field, 5), bytes);
    }
    private static byte[] StringField(int field, string value) => BytesField(field, Encoding.UTF8.GetBytes(value));
    private static byte[] BytesField(int field, byte[] value) => Concat(Tag(field, 2), Varint((ulong)value.Length), value);
    private static byte[] MessageField(int field, byte[] value) => BytesField(field, value);

    private static byte[] ParamsMessage(float width, float height, int fps, int frames) =>
        Concat(FloatField(1, width), FloatField(2, height), VarintField(3, (ulong)fps), VarintField(4, (ulong)frames));

    private static byte[] MovieMessage(float width, float height, int fps, int frames,
        IEnumerable<(string Key, byte[] Bytes)>? images = null,
        IEnumerable<byte[]>? sprites = null,
        IEnumerable<byte[]>? audios = null)
    {
        var parts = new List<byte[]> { StringField(1, "2.0.0"), MessageField(2, ParamsMessage(width, height, fps, frames)) };
        if (images is not null)
        {
            foreach (var (key, bytes) in images)
                parts.Add(MessageField(3, Concat(StringField(1, key), BytesField(2, bytes))));
        }
        if (sprites is not null)
            foreach (var sprite in sprites)
                parts.Add(MessageField(4, sprite));
        if (audios is not null)
            foreach (var audio in audios)
                parts.Add(MessageField(5, audio));
        return Concat([.. parts]);
    }

    private static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data, 0, data.Length);
        return output.ToArray();
    }

    private static byte[] Zip(params (string Name, byte[] Bytes)[] entries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        return output.ToArray();
    }

    private static byte[] LayoutMessage(float x, float y, float width, float height) =>
        Concat(FloatField(1, x), FloatField(2, y), FloatField(3, width), FloatField(4, height));

    private static byte[] TransformMessage(float a = 1, float b = 0, float c = 0, float d = 1, float tx = 0, float ty = 0) =>
        Concat(FloatField(1, a), FloatField(2, b), FloatField(3, c), FloatField(4, d), FloatField(5, tx), FloatField(6, ty));

    private static byte[] ColorMessage(float r, float g, float b, float a) =>
        Concat(FloatField(1, r), FloatField(2, g), FloatField(3, b), FloatField(4, a));

    private static byte[] StyleMessage(byte[]? fill = null, byte[]? stroke = null, float strokeWidth = 0,
        int lineCap = 0, int lineJoin = 0, float miterLimit = 0, float dashI = 0, float dashII = 0, float dashIII = 0)
    {
        var parts = new List<byte[]>();
        if (fill is not null)
            parts.Add(MessageField(1, fill));
        if (stroke is not null)
            parts.Add(MessageField(2, stroke));
        if (strokeWidth != 0)
            parts.Add(FloatField(3, strokeWidth));
        if (lineCap != 0)
            parts.Add(VarintField(4, (ulong)lineCap));
        if (lineJoin != 0)
            parts.Add(VarintField(5, (ulong)lineJoin));
        if (miterLimit != 0)
            parts.Add(FloatField(6, miterLimit));
        if (dashI != 0)
            parts.Add(FloatField(7, dashI));
        if (dashII != 0)
            parts.Add(FloatField(8, dashII));
        if (dashIII != 0)
            parts.Add(FloatField(9, dashIII));
        return Concat([.. parts]);
    }

    private static byte[] ShapeArgs(string path) => StringField(1, path);
    private static byte[] RectArgs(float x, float y, float width, float height, float radius) =>
        Concat(FloatField(1, x), FloatField(2, y), FloatField(3, width), FloatField(4, height), FloatField(5, radius));
    private static byte[] EllipseArgs(float x, float y, float radiusX, float radiusY) =>
        Concat(FloatField(1, x), FloatField(2, y), FloatField(3, radiusX), FloatField(4, radiusY));

    private static byte[] PathShape(string path, byte[] style, byte[]? transform = null) =>
        Concat(VarintField(1, 0), MessageField(2, ShapeArgs(path)), MessageField(10, style),
            transform is null ? [] : MessageField(11, transform));

    private static byte[] RectShape(float x, float y, float width, float height, float radius, byte[] style, byte[]? transform = null) =>
        Concat(VarintField(1, 1), MessageField(3, RectArgs(x, y, width, height, radius)), MessageField(10, style),
            transform is null ? [] : MessageField(11, transform));

    private static byte[] EllipseShape(float x, float y, float radiusX, float radiusY, byte[] style, byte[]? transform = null) =>
        Concat(VarintField(1, 2), MessageField(4, EllipseArgs(x, y, radiusX, radiusY)), MessageField(10, style),
            transform is null ? [] : MessageField(11, transform));

    private static byte[] KeepShape() => VarintField(1, 3);

    private static byte[] FrameMessage(float alpha, byte[]? layout = null, byte[]? transform = null, string clipPath = "",
        params byte[][] shapes)
    {
        var parts = new List<byte[]> { FloatField(1, alpha) };
        if (layout is not null)
            parts.Add(MessageField(2, layout));
        if (transform is not null)
            parts.Add(MessageField(3, transform));
        if (clipPath.Length > 0)
            parts.Add(StringField(4, clipPath));
        foreach (var shape in shapes)
            parts.Add(MessageField(5, shape));
        return Concat([.. parts]);
    }

    private static byte[] SpriteMessage(string imageKey, IEnumerable<byte[]> frames, string matteKey = "")
    {
        var parts = new List<byte[]> { StringField(1, imageKey) };
        foreach (var frame in frames)
            parts.Add(MessageField(2, frame));
        if (matteKey.Length > 0)
            parts.Add(StringField(3, matteKey));
        return Concat([.. parts]);
    }

    private static byte[] AudioMessage(string key, int startFrame, int endFrame, int startTime, int totalTime) =>
        Concat(StringField(1, key), VarintField(2, (ulong)startFrame), VarintField(3, (ulong)endFrame),
            VarintField(4, (ulong)startTime), VarintField(5, (ulong)totalTime));

    // ---- fixture helpers ---------------------------------------------------------------------------------

    private static byte[] Png(uint width, uint height, params (int X, int Y, byte R, byte G, byte B, byte A)[] pixels)
    {
        var rgba = new byte[width * height * 4];
        foreach (var (x, y, r, g, b, a) in pixels)
        {
            var offset = (y * (int)width + x) * 4;
            rgba[offset] = r;
            rgba[offset + 1] = g;
            rgba[offset + 2] = b;
            rgba[offset + 3] = a;
        }
        using var image = new MagickImage();
        image.ReadPixels(rgba, new PixelReadSettings(width, height, StorageType.Char, PixelMapping.RGBA));
        return image.ToByteArray(MagickFormat.Png);
    }

    private static byte[] QuadPng() => Png(2, 2,
        (0, 0, 255, 0, 0, 255), (1, 0, 0, 255, 0, 255),
        (0, 1, 0, 0, 255, 255), (1, 1, 0, 0, 0, 0));

    private static byte[] SolidPng(byte r, byte g, byte b, byte a = 255, uint width = 2, uint height = 2)
    {
        var pixels = new List<(int, int, byte, byte, byte, byte)>();
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                pixels.Add((x, y, r, g, b, a));
        return Png(width, height, [.. pixels]);
    }

    private static string Color(byte[] rgba, int width, int x, int y)
    {
        var offset = (y * width + x) * 4;
        return $"#{rgba[offset]:X2}{rgba[offset + 1]:X2}{rgba[offset + 2]:X2}{rgba[offset + 3]:X2}";
    }

    private static string Color(IMagickImage<byte> image, int x, int y)
    {
        using var pixels = image.GetPixels();
        return pixels.GetPixel(x, y).ToColor()!.ToString();
    }

    private static int DelayMilliseconds(IMagickImage<byte> frame)
    {
        var ticks = frame.AnimationTicksPerSecond > 0 ? frame.AnimationTicksPerSecond : 100;
        return (int)Math.Round(frame.AnimationDelay * 1000.0 / ticks);
    }

    private static void AssertCompleted(ConversionJob job, int outputs)
    {
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        Assert.Equal(outputs, job.Outputs.Count());
    }

    private string Write(byte[] bytes, string name = "animation.svga")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] RawRgba(IMagickImage<byte> image) => PixelBytes.Read(image, PixelMapping.RGBA)!;

    // ---- reader tests ------------------------------------------------------------------------------------

    [Fact]
    public void A_zlib_movie_draws_bitmap_sprites_with_layout_scale_transform_and_alpha()
    {
        var sprite = SpriteMessage("quad",
        [
            FrameMessage(1, LayoutMessage(0, 0, 4, 4), TransformMessage()),
            FrameMessage(0.5f, LayoutMessage(0, 0, 2, 2), TransformMessage(tx: 2, ty: 2)),
        ]);
        var bytes = Zlib(MovieMessage(4, 4, 20, 2, [("quad", QuadPng())], [sprite]));
        var path = Write(bytes);

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal(2, frames.Count);
        Assert.Equal([50, 50], frames.Select(DelayMilliseconds).ToArray());
        Assert.Equal([5u, 5u], frames.Select(frame => frame.AnimationDelay).ToArray());
        Assert.All(frames, frame => Assert.Equal(100u, (uint)frame.AnimationTicksPerSecond));
        Assert.All(frames, frame => Assert.Equal(0u, (uint)frame.AnimationIterations));

        var first = RawRgba(frames[0]);
        Assert.Equal("#FF0000FF", Color(first, 4, 0, 0));
        Assert.Equal("#00FF00FF", Color(first, 4, 3, 0));
        Assert.Equal("#0000FFFF", Color(first, 4, 0, 3));
        Assert.Equal("#00000000", Color(first, 4, 3, 3));

        var second = RawRgba(frames[1]);
        Assert.Equal("#00000000", Color(second, 4, 0, 0));
        Assert.Equal("#FF000080", Color(second, 4, 2, 2)); // 2 x 2 sprite at (2,2), alpha 0.5
        Assert.Equal("#00000000", Color(second, 4, 3, 3));
    }

    [Fact]
    public async Task A_zip_1x_spec_reads_png_assets_clip_paths_and_timing()
    {
        const string spec = """
        {"ver":"1.1.0","movie":{"viewBox":{"width":4,"height":4},"fps":10,"frames":2},
         "images":{"hero":"hero.png"},
         "sprites":[{"imageKey":"hero","frames":[
           {"alpha":1,"layout":{"x":0,"y":0,"width":4,"height":4},"transform":{"a":1,"b":0,"c":0,"d":1,"tx":0,"ty":0},"clipPath":"M0 0 L2 0 L2 4 L0 4 Z"},
           {"alpha":1,"layout":{"x":0,"y":0,"width":4,"height":4},"transform":{"a":1,"b":0,"c":0,"d":1,"tx":2,"ty":0}}
         ]}]}
        """;
        var bytes = Zip(("movie.spec", Encoding.UTF8.GetBytes(spec)), ("hero.png", SolidPng(255, 255, 0)));
        var path = Write(bytes);

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal(2, frames.Count);
        Assert.Equal([100, 100], frames.Select(DelayMilliseconds).ToArray());

        var first = RawRgba(frames[0]);
        Assert.Equal("#FFFF00FF", Color(first, 4, 0, 0)); // inside the clip path
        Assert.Equal("#FFFF00FF", Color(first, 4, 1, 3));
        Assert.Equal("#00000000", Color(first, 4, 2, 0)); // clipped away
        Assert.Equal("#00000000", Color(first, 4, 3, 3));

        var second = RawRgba(frames[1]);
        Assert.Equal("#00000000", Color(second, 4, 0, 0));
        Assert.Equal("#FFFF00FF", Color(second, 4, 2, 0)); // translated by tx = 2
        Assert.Equal("#FFFF00FF", Color(second, 4, 3, 3));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        AssertCompleted(job, 1);
        using var png = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal("#FFFF00FF", Color(png, 0, 0));
        Assert.Equal("#00000000", Color(png, 3, 3));
    }

    [Fact]
    public void A_zip_1x_spec_reads_json_vector_shapes_keeps_and_255_colours()
    {
        const string spec = """
        {"ver":"1.1.0","movie":{"viewBox":{"width":8,"height":8},"fps":20,"frames":2},
         "images":{},"sprites":[{"imageKey":"vector","frames":[
           {"alpha":0.5,"shapes":[
             {"type":"rect","args":{"x":0,"y":0,"width":4,"height":4,"cornerRadius":0},"styles":{"fill":[255,0,0,255]}}
           ]},
           {"alpha":1,"shapes":[{"type":"keep"}]}
         ]},{"imageKey":"more.vector","frames":[
           {"alpha":1,"shapes":[
             {"type":"ellipse","args":{"x":6,"y":2,"radiusX":2,"radiusY":2},"styles":{"fill":[0,0,1,1]}},
             {"type":"shape","args":{"d":"M1 6 L7 6 L7 7 L1 7 Z"},"styles":{"fill":[0,1,0,1]}}
           ]},
           {"alpha":1,"shapes":[]}
         ]}]}
        """;
        var bytes = Zip(("movie.spec", Encoding.UTF8.GetBytes(spec)));
        var path = Write(bytes, "json-vector.svga");

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal(2, frames.Count);
        var first = RawRgba(frames[0]);
        Assert.Equal("#FF000080", Color(first, 8, 1, 1)); // half-alpha red JSON rect, 0..255 RGB
        Assert.Equal("#0000FFFF", Color(first, 8, 6, 2)); // blue ellipse, 0..1 colour
        Assert.Equal("#00FF00FF", Color(first, 8, 3, 6)); // green path
        Assert.Equal("#00000000", Color(first, 8, 3, 5));

        var second = RawRgba(frames[1]);
        Assert.Equal("#FF0000FF", Color(second, 8, 1, 1)); // keep shape with the new frame alpha
        Assert.Equal("#00000000", Color(second, 8, 6, 2)); // no shapes on the other sprite's next frame
    }

    [Fact]
    public void A_zip_with_movie_binary_loads_pictures_from_the_package()
    {
        var binary = MovieMessage(2, 2, 20, 1, images: [("pic", "pic"u8.ToArray())], sprites:
        [
            SpriteMessage("pic", [FrameMessage(1, LayoutMessage(0, 0, 2, 2), TransformMessage())]),
        ]);
        var bytes = Zip(("movie.binary", binary), ("pic.png", SolidPng(0, 128, 255)));
        var path = Write(bytes, "packaged.svga");

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal("#0080FFFF", Color(RawRgba(Assert.Single(frames)), 2, 1, 1));
    }

    [Fact]
    public void Vector_shapes_draw_their_fills_strokes_transforms_and_colours_in_both_ranges()
    {
        var redFill = StyleMessage(fill: ColorMessage(1, 0, 0, 1));
        var blueFill = StyleMessage(fill: ColorMessage(0, 0, 255, 255)); // 0..255 colour values
        var greenFill = StyleMessage(fill: ColorMessage(0, 1, 0, 1));
        var yellowStroke = StyleMessage(stroke: ColorMessage(1, 1, 0, 1), strokeWidth: 2, lineCap: 2, lineJoin: 1, miterLimit: 4);
        var vector = SpriteMessage("vector",
        [
            FrameMessage(1, transform: TransformMessage(), shapes:
            [
                PathShape("M0 0 L4 0 L4 4 L0 4 Z", redFill),
                RectShape(6, 0, 8, 8, 4, blueFill),
                EllipseShape(2, 12, 2, 2, greenFill),
                RectShape(6, 10, 6, 5, 0, yellowStroke),
            ]),
        ]);
        var bytes = Zlib(MovieMessage(16, 16, 20, 1, sprites: [vector]));
        var path = Write(bytes);

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        var rgba = RawRgba(Assert.Single(frames));
        Assert.Equal("#FF0000FF", Color(rgba, 16, 0, 0)); // path fill
        Assert.Equal("#FF0000FF", Color(rgba, 16, 3, 3));
        Assert.Equal("#0000FFFF", Color(rgba, 16, 10, 4)); // rounded rect centre, 0..255 blue
        Assert.Equal("#00000000", Color(rgba, 16, 6, 0)); // rounded corner cut away
        Assert.Equal("#00FF00FF", Color(rgba, 16, 2, 12)); // ellipse centre
        Assert.Equal("#FFFF00FF", Color(rgba, 16, 6, 12)); // stroke left edge
        Assert.Equal("#00000000", Color(rgba, 16, 9, 12)); // stroke centre stays empty
    }

    [Fact]
    public void Shape_and_frame_transforms_scale_and_rotate_geometry()
    {
        var fill = StyleMessage(fill: ColorMessage(1, 0, 0, 1));
        var shape = RectShape(0, 0, 2, 2, 0, fill, TransformMessage(a: 2, d: 2));
        var sprite = SpriteMessage("vector",
        [
            FrameMessage(1, transform: TransformMessage(tx: 2, ty: 1), shapes: [shape]),
        ]);
        var bytes = Zlib(MovieMessage(8, 8, 20, 1, sprites: [sprite]));
        var path = Write(bytes);

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        var rgba = RawRgba(Assert.Single(frames));
        Assert.Equal("#00000000", Color(rgba, 8, 1, 1)); // before the frame translation
        Assert.Equal("#FF0000FF", Color(rgba, 8, 2, 1)); // shape scaled 2x, then moved to (2,1)
        Assert.Equal("#FF0000FF", Color(rgba, 8, 5, 4));
        Assert.Equal("#00000000", Color(rgba, 8, 6, 5));
    }

    [Fact]
    public void Keep_shapes_reuse_the_previous_frame_until_a_frame_without_shapes_clears_them()
    {
        var fill = StyleMessage(fill: ColorMessage(1, 0, 0, 1));
        var sprite = SpriteMessage("vector",
        [
            FrameMessage(1, shapes: [RectShape(0, 0, 4, 4, 0, fill)]),
            FrameMessage(1, shapes: [KeepShape()]),
            FrameMessage(1),
            FrameMessage(1, shapes: [KeepShape()]),
        ]);
        var bytes = Zlib(MovieMessage(4, 4, 20, 4, sprites: [sprite]));
        var path = Write(bytes);

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        Assert.Equal(4, frames.Count);
        Assert.Equal("#FF0000FF", Color(RawRgba(frames[0]), 4, 1, 1));
        Assert.Equal("#FF0000FF", Color(RawRgba(frames[1]), 4, 1, 1));
        Assert.Equal("#00000000", Color(RawRgba(frames[2]), 4, 1, 1));
        Assert.Equal("#00000000", Color(RawRgba(frames[3]), 4, 1, 1));
    }

    [Fact]
    public void A_matte_masks_the_group_and_embedded_audio_is_parsed_but_not_drawn_as_a_picture()
    {
        var white = StyleMessage(fill: ColorMessage(1, 1, 1, 1));
        var red = StyleMessage(fill: ColorMessage(1, 0, 0, 1));
        var mask = SpriteMessage("cut.matte", [FrameMessage(1, shapes: [RectShape(0, 0, 2, 4, 0, white)])]);
        var main = SpriteMessage("red.vector", [FrameMessage(1, shapes: [RectShape(0, 0, 4, 4, 0, red)])], matteKey: "cut.matte");
        var audioSprite = SpriteMessage("sound", [FrameMessage(1, LayoutMessage(0, 0, 4, 4), TransformMessage())]);
        var bytes = Zlib(MovieMessage(4, 4, 20, 1,
            images: [("sound", Encoding.ASCII.GetBytes("ID3\u0004fake-mp3"))],
            sprites: [mask, main, audioSprite],
            audios: [AudioMessage("sound", 0, 1, 0, 500)]));

        var movie = SvgaContainer.Read(bytes, TestContext.Current.CancellationToken);
        var cue = Assert.Single(movie.Audios);
        Assert.Equal("sound", cue.AudioKey);
        Assert.Equal((0, 1, 0, 500), (cue.StartFrame, cue.EndFrame, cue.StartTime, cue.TotalTime));
        Assert.True(movie.Images.ContainsKey("sound"));

        var path = Write(bytes);
        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        var rgba = RawRgba(Assert.Single(frames));
        Assert.Equal("#FF0000FF", Color(rgba, 4, 0, 0)); // inside the matte
        Assert.Equal("#FF0000FF", Color(rgba, 4, 1, 3));
        Assert.Equal("#00000000", Color(rgba, 4, 2, 0)); // outside the matte
        Assert.Equal("#00000000", Color(rgba, 4, 3, 3));
    }

    [Fact]
    public async Task Animation_targets_keep_every_frame_timing_and_loops_and_still_targets_take_the_first_frame()
    {
        var red = StyleMessage(fill: ColorMessage(1, 0, 0, 1));
        var green = StyleMessage(fill: ColorMessage(0, 1, 0, 1));
        var blue = StyleMessage(fill: ColorMessage(0, 0, 1, 1));
        var sprite = SpriteMessage("vector",
        [
            FrameMessage(1, shapes: [RectShape(0, 0, 4, 4, 0, red)]),
            FrameMessage(1, shapes: [RectShape(0, 0, 4, 4, 0, green)]),
            FrameMessage(1, shapes: [RectShape(0, 0, 4, 4, 0, blue)]),
        ]);
        var path = Write(Zlib(MovieMessage(4, 4, 20, 3, sprites: [sprite])));

        foreach (var target in new[] { "gif", "webp", "apng" })
        {
            var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
            AssertCompleted(job, 1);
            using var frames = target == "apng" ? Apng.Read(Assert.Single(job.Outputs)) : new MagickImageCollection(Assert.Single(job.Outputs));
            Assert.Equal(3, frames.Count);
            Assert.Equal([50, 50, 50], frames.Select(DelayMilliseconds).ToArray());
            Assert.Equal(0u, (uint)frames[0].AnimationIterations);
            Assert.True(Pixel(frames[0], 1, 1).R > 200, $"{target}: first frame red");
            Assert.True(Pixel(frames[1], 1, 1).G > 200, $"{target}: second frame green");
            Assert.True(Pixel(frames[2], 1, 1).B > 200, $"{target}: third frame blue");
        }

        foreach (var target in new[] { "png", "jpg" })
        {
            var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
            AssertCompleted(job, 1);
            using var image = new MagickImage(Assert.Single(job.Outputs));
            Assert.True(Pixel(image, 1, 1).R > 200, $"{target}: first frame red");
            Assert.True(Pixel(image, 1, 1).G < 80, $"{target}: not the second frame");
        }
    }

    [Fact]
    public void Svga_routes_to_animated_pictures_video_and_still_pictures()
    {
        var planner = new RoutePlanner(fx.Converters);
        foreach (var target in new[] { "gif", "webp", "apng", "png", "jpg", "pdf", "mp4" })
            Assert.NotNull(planner.Plan("svga", target));
    }

    [Fact]
    public void Odd_frame_rates_round_delays_on_the_running_total()
    {
        var fill = StyleMessage(fill: ColorMessage(1, 0, 0, 1));
        var sprite = SpriteMessage("vector",
            [.. Enumerable.Range(0, 6).Select(_ => FrameMessage(1, shapes: [RectShape(0, 0, 2, 2, 0, fill)]))]);
        var path = Write(Zlib(MovieMessage(2, 2, 60, 6, sprites: [sprite])));

        using var frames = Svga.Read(path, TestContext.Current.CancellationToken);
        var delays = frames.Select(frame => (int)frame.AnimationDelay).ToArray();
        Assert.Equal([2, 1, 2, 2, 1, 2], delays);
        Assert.Equal(10, delays.Sum()); // 6 frames at 60 fps = 0.1 s = 10 hundredths
    }

    // ---- malformed input, bounds and resource limits -----------------------------------------------------

    private static IMagickColor<byte> Pixel(IMagickImage<byte> image, int x, int y) => image.GetPixels().GetPixel(x, y).ToColor()!;

    private static void AssertRefused(byte[] bytes, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => SvgaContainer.Read(bytes, TestContext.Current.CancellationToken));
        Assert.Contains(message, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private void AssertRenderRefused(byte[] bytes, string message)
    {
        var path = Write(bytes);
        var error = Assert.Throws<InvalidDataException>(() => Svga.Read(path, TestContext.Current.CancellationToken));
        Assert.Contains(message, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Damaged_or_truncated_containers_and_protobuf_are_refused()
    {
        AssertRefused([], "too short");
        AssertRefused([1, 2, 3], "not an SVGA");
        AssertRefused(Zip(("readme.txt", "hello"u8.ToArray())), "neither movie.binary nor movie.spec");
        AssertRefused(Zip(("movie.spec", "not json"u8.ToArray())), "not valid JSON");
        AssertRefused(Zip(("movie.spec", """{"movie":{"viewBox":{"width":4,"height":4},"fps":20,"frames":1},"sprites":{}}"""u8.ToArray())), "sprites");
        AssertRenderRefused(Zip(("movie.spec", """{"movie":{"viewBox":{"width":-1,"height":4},"fps":20,"frames":1}}"""u8.ToArray())), "canvas is too large");
        AssertRefused([0x50, 0x4B, 0x03, 0x04, 0], "ZIP package");
        var good = Zlib(MovieMessage(4, 4, 20, 1));
        AssertRefused(good[..^3], "cut off");
        var badWire = Zlib(Concat(Tag(2, 0), Varint(0)));
        AssertRefused(badWire, "wire type");
        var badUtf8 = Zlib(Concat(Tag(1, 2), Varint(1), [0xFF]));
        AssertRefused(badUtf8, "UTF-8");
        var missingParams = Zlib(StringField(1, "2.0.0"));
        AssertRefused(missingParams, "movie parameters");
    }

    [Fact]
    public void Malformed_references_paths_pictures_and_oversized_animations_are_refused()
    {
        var missingMatte = Zlib(MovieMessage(4, 4, 20, 1, sprites:
        [
            SpriteMessage("x.vector", [FrameMessage(1, shapes: [RectShape(0, 0, 2, 2, 0, StyleMessage(fill: ColorMessage(1, 0, 0, 1)))])], matteKey: "missing.matte"),
        ]));
        AssertRenderRefused(missingMatte, "matte");

        var frameMismatch = Zlib(MovieMessage(4, 4, 20, 2, sprites:
        [
            SpriteMessage("x.vector", [FrameMessage(1)]),
        ]));
        AssertRenderRefused(frameMismatch, "frames");

        var badPath = Zlib(MovieMessage(4, 4, 20, 1, sprites:
        [
            SpriteMessage("x.vector", [FrameMessage(1, shapes: [PathShape("not a path", StyleMessage(fill: ColorMessage(1, 0, 0, 1)))])]),
        ]));
        AssertRenderRefused(badPath, "vector path");

        var badPicture = Zlib(MovieMessage(4, 4, 20, 1, images: [("pic", [1, 2, 3])], sprites:
        [
            SpriteMessage("pic", [FrameMessage(1, LayoutMessage(0, 0, 4, 4), TransformMessage())]),
        ]));
        AssertRenderRefused(badPicture, "damaged");

        var hugeCanvas = Zlib(MovieMessage(100_000, 100_000, 20, 1));
        AssertRenderRefused(hugeCanvas, "canvas is too large");

        var tooManyFrames = Zlib(MovieMessage(4, 4, 20, Svga.MaxFrames + 1));
        AssertRenderRefused(tooManyFrames, "frames");

        var tooManyPixels = Zlib(MovieMessage(4096, 4096, 20, 20));
        AssertRenderRefused(tooManyPixels, "too large");

        var tooManySprites = Zlib(MovieMessage(4, 4, 20, 1, sprites:
            [.. Enumerable.Repeat(SpriteMessage("x", [FrameMessage(1)]), Svga.MaxSprites + 1)]));
        AssertRefused(tooManySprites, "sprites");

        var shapes = new List<byte[]> { RectShape(0, 0, 1, 1, 0, StyleMessage(fill: ColorMessage(1, 0, 0, 1))) };
        shapes.AddRange(Enumerable.Repeat(KeepShape(), Svga.MaxShapesPerFrame));
        var tooManyShapes = Zlib(MovieMessage(4, 4, 20, 1, sprites:
        [
            SpriteMessage("x.vector", [FrameMessage(1, shapes: [.. shapes])]),
        ]));
        AssertRefused(tooManyShapes, "shapes");
    }
}
