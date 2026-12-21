// Aseprite sprites (.aseprite, #2351): Filee reads them itself, so the tests build files from the format's public
// specification and check the decoded pixels against values worked out by hand, or by the independent reference blend
// below, then convert a few end to end. 2 x 2 RGBA sprites: red (255, 0, 0, 255), half-transparent green (0, 255, 0,
// 128), blue and transparent; a second frame is yellow, magenta, cyan and white.
using System.Buffers.Binary;
using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public class AsepriteTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    // ---- file builder, from the published specification ---------------------------------------------------

    private static byte[] Chunk(ushort type, byte[] payload)
    {
        var chunk = new byte[6 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)chunk.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(4), type);
        payload.CopyTo(chunk, 6);
        return chunk;
    }

    private static byte[] Layer(string name, ushort flags = 1, int type = 0, int childLevel = 0, int blend = 0, byte opacity = 255)
    {
        var text = System.Text.Encoding.UTF8.GetBytes(name);
        var payload = new byte[18 + text.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, flags);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)type);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), (ushort)childLevel);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(10), (ushort)blend);
        payload[12] = opacity;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(16), (ushort)text.Length);
        text.CopyTo(payload, 18);
        return Chunk(0x2004, payload);
    }

    private static byte[] Cel(int layer, int x, int y, byte[] pixels, int width, int height, bool compressed = false,
        byte opacity = 255, short z = 0)
    {
        var body = compressed ? Zlib(pixels) : pixels;
        var payload = new byte[20 + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)layer);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(2), (short)x);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(4), (short)y);
        payload[6] = opacity;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(7), (ushort)(compressed ? 2 : 0));
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(9), z);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(16), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(18), (ushort)height);
        body.CopyTo(payload, 20);
        return Chunk(0x2005, payload);
    }

    private static byte[] LinkedCel(int layer, int x, int y, int frame, byte opacity = 255, short z = 0)
    {
        var payload = new byte[18];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)layer);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(2), (short)x);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(4), (short)y);
        payload[6] = opacity;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(7), 1);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(9), z);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(16), (short)frame);
        return Chunk(0x2005, payload);
    }

    /// <summary>A tilemap cel (type 3) with only its 16-byte header; the reader refuses it before looking further.</summary>
    private static byte[] TilemapCel(int layer)
    {
        var payload = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)layer);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(7), 3);
        return Chunk(0x2005, payload);
    }

    private static byte[] Palette(int first, params (byte R, byte G, byte B, byte A)[] colors)
    {
        var payload = new byte[20 + colors.Length * 6];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)(first + colors.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), (uint)first);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), (uint)(first + colors.Length - 1));
        for (var i = 0; i < colors.Length; i++)
        {
            payload[22 + i * 6] = colors[i].R;
            payload[23 + i * 6] = colors[i].G;
            payload[24 + i * 6] = colors[i].B;
            payload[25 + i * 6] = colors[i].A;
        }
        return Chunk(0x2019, payload);
    }

    /// <summary>An old palette chunk (0x0004): packets of skipped entries and red, green and blue bytes.</summary>
    private static byte[] OldPalette(params (int Index, byte R, byte G, byte B)[] colors)
    {
        var runs = new List<(int Skip, List<(byte R, byte G, byte B)> Run)>();
        var next = 0;
        for (var i = 0; i < colors.Length;)
        {
            var start = colors[i].Index;
            var run = new List<(byte R, byte G, byte B)>();
            while (i < colors.Length && colors[i].Index == start + run.Count)
            {
                run.Add((colors[i].R, colors[i].G, colors[i].B));
                i++;
            }
            runs.Add((start - next, run));
            next = start + run.Count;
        }
        var payload = new List<byte> { (byte)runs.Count, (byte)(runs.Count >> 8) };
        foreach (var (skip, run) in runs)
        {
            payload.Add((byte)skip);
            payload.Add((byte)run.Count);
            foreach (var (r, g, b) in run)
            {
                payload.Add(r);
                payload.Add(g);
                payload.Add(b);
            }
        }
        return Chunk(0x0004, payload.ToArray());
    }

    private static byte[] FrameBlock(int duration, params byte[][] chunks)
    {
        var body = chunks.SelectMany(chunk => chunk).ToArray();
        var frame = new byte[16 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)frame.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), 0xF1FA);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6), (ushort)chunks.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8), (ushort)duration);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), (uint)chunks.Length);
        body.CopyTo(frame, 16);
        return frame;
    }

    private static byte[] Sprite(int width, int height, int depth, params byte[][] frames) =>
        Sprite(width, height, depth, transparentIndex: 0, speed: 100, headerFlags: 1, frames);

    private static byte[] Sprite(int width, int height, int depth, byte transparentIndex, ushort speed, ushort headerFlags,
        params byte[][] frames)
    {
        var body = frames.SelectMany(frame => frame).ToArray();
        var header = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(128 + body.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 0xA5E0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)frames.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)height);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)depth);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), headerFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), speed);
        header[28] = transparentIndex;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), depth == 8 ? (ushort)256 : (ushort)0);
        header[34] = 1;
        header[35] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(40), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(42), 16);
        return [.. header, .. body];
    }

    private static byte[] Zlib(byte[] data)
    {
        using var stream = new MemoryStream();
        using (var z = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data);
        return stream.ToArray();
    }

    // ---- pixels -----------------------------------------------------------------------------------------

    private static byte[] Pixels8(params (byte R, byte G, byte B, byte A)[] pixels)
    {
        var bytes = new byte[pixels.Length * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            bytes[i * 4] = pixels[i].R;
            bytes[i * 4 + 1] = pixels[i].G;
            bytes[i * 4 + 2] = pixels[i].B;
            bytes[i * 4 + 3] = pixels[i].A;
        }
        return bytes;
    }

    private static string Color(byte[] rgba, int width, int x, int y)
    {
        var offset = (y * width + x) * 4;
        return $"#{rgba[offset]:X2}{rgba[offset + 1]:X2}{rgba[offset + 2]:X2}{rgba[offset + 3]:X2}";
    }

    private static string Color(IMagickImage<byte> image, int x, int y)
    {
        using var pixels = image.GetPixels();
        return pixels.GetPixel(x, y).ToColor().ToString();
    }

    private static void AssertClose(byte[] rgba, int width, int x, int y, (double R, double G, double B, double A) expected)
    {
        var offset = (y * width + x) * 4;
        var actual = (R: rgba[offset], G: rgba[offset + 1], B: rgba[offset + 2], A: rgba[offset + 3]);
        var want = (R: (int)Math.Round(expected.R * 255), G: (int)Math.Round(expected.G * 255), B: (int)Math.Round(expected.B * 255), A: (int)Math.Round(expected.A * 255));
        var off = Math.Max(Math.Max(Math.Abs(actual.R - want.R), Math.Abs(actual.G - want.G)), Math.Max(Math.Abs(actual.B - want.B), Math.Abs(actual.A - want.A)));
        Assert.True(off <= 1, $"pixel ({x},{y}) is #{actual.R:X2}{actual.G:X2}{actual.B:X2}{actual.A:X2}, expected about #{want.R:X2}{want.G:X2}{want.B:X2}{want.A:X2}");
    }

    private static void AssertRefused(byte[] file, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => Aseprite.Decode(file, TestContext.Current.CancellationToken));
        Assert.Contains(message, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static int DelayMilliseconds(IMagickImage<byte> frame)
    {
        double ticks = frame.AnimationTicksPerSecond > 0 ? frame.AnimationTicksPerSecond : 100;
        return (int)Math.Round(frame.AnimationDelay * 1000.0 / ticks);
    }

    private static void AssertCompleted(ConversionJob job, int outputs)
    {
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        Assert.Equal(outputs, job.Outputs.Count());
    }

    // ---- independent reference blending: W3C compositing and Aseprite's blend functions -------------------

    private static double Channel(int mode, double b, double s) => mode switch
    {
        0 => s,
        1 => b * s,
        2 => b + s - b * s,
        3 => b <= 0.5 ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s),
        4 => Math.Min(b, s),
        5 => Math.Max(b, s),
        6 => b <= 0 ? 0 : s >= 1 ? 1 : Math.Min(1, b / (1 - s)),
        7 => b >= 1 ? 1 : s <= 0 ? 0 : 1 - Math.Min(1, (1 - b) / s),
        8 => s <= 0.5 ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s),
        9 => s <= 0.5 ? b - (1 - 2 * s) * b * (1 - b) : b + (2 * s - 1) * (b <= 0.25 ? ((16 * b - 12) * b + 4) * b - b : Math.Sqrt(b) - b),
        10 => Math.Abs(b - s),
        11 => b + s - 2 * b * s,
        16 => Math.Min(1, b + s),
        17 => Math.Max(0, b - s),
        18 => b <= 0 ? 0 : b >= s ? 1 : b / s,
        _ => throw new InvalidOperationException(),
    };

    private static (double R, double G, double B) ReferenceBlend(int mode, double br, double bg, double bb, double sr, double sg, double sb)
    {
        static double Lum(double r, double g, double b) => 0.3 * r + 0.59 * g + 0.11 * b;
        static double Sat(double r, double g, double b) => Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        static (double R, double G, double B) SetSat(double r, double g, double b, double s)
        {
            var min = Math.Min(r, Math.Min(g, b));
            var max = Math.Max(r, Math.Max(g, b));
            return max <= min ? (0, 0, 0) : ((r - min) * s / (max - min), (g - min) * s / (max - min), (b - min) * s / (max - min));
        }

        static (double R, double G, double B) SetLum(double r, double g, double b, double l)
        {
            var d = l - Lum(r, g, b);
            r += d;
            g += d;
            b += d;
            // Clip towards the luminosity, as W3C "set the luminosity" does for out-of-gamut colours.
            var lum = Lum(r, g, b);
            var min = Math.Min(r, Math.Min(g, b));
            var max = Math.Max(r, Math.Max(g, b));
            if (min < 0)
                return (lum + (r - lum) * lum / (lum - min), lum + (g - lum) * lum / (lum - min), lum + (b - lum) * lum / (lum - min));
            if (max > 1)
                return (lum + (r - lum) * (1 - lum) / (max - lum), lum + (g - lum) * (1 - lum) / (max - lum), lum + (b - lum) * (1 - lum) / (max - lum));
            return (r, g, b);
        }

        if (mode is < 12 or > 15)
            return (Channel(mode, br, sr), Channel(mode, bg, sg), Channel(mode, bb, sb));
        if (mode == 12)
        {
            var (r, g, b) = SetSat(sr, sg, sb, Sat(br, bg, bb));
            return SetLum(r, g, b, Lum(br, bg, bb));
        }
        if (mode == 13)
        {
            var (r, g, b) = SetSat(br, bg, bb, Sat(sr, sg, sb));
            return SetLum(r, g, b, Lum(br, bg, bb));
        }
        return mode == 14 ? SetLum(sr, sg, sb, Lum(br, bg, bb)) : SetLum(br, bg, bb, Lum(sr, sg, sb));
    }

    private static (double R, double G, double B, double A) Reference(int mode, byte br, byte bg, byte bb, byte ba, byte sr, byte sg, byte sb, byte sa)
    {
        var (b1, b2, b3, b4) = (br / 255.0, bg / 255.0, bb / 255.0, ba / 255.0);
        var (s1, s2, s3, s4) = (sr / 255.0, sg / 255.0, sb / 255.0, sa / 255.0);
        var ao = s4 + b4 * (1 - s4);
        if (ao <= 0)
            return (0, 0, 0, 0);
        var (lr, lg, lb) = ReferenceBlend(mode, b1, b2, b3, s1, s2, s3);
        double Mix(double s, double l, double b) => (s4 * (1 - b4) * s + s4 * b4 * l + (1 - s4) * b4 * b) / ao;
        return (Mix(s1, lr, b1), Mix(s2, lg, b2), Mix(s3, lb, b3), ao);
    }

    private static void AssertMode(int mode, byte[] backdrop, byte[] source, int count)
    {
        var file = Sprite(count, 1, 32, FrameBlock(100,
            Layer("Backdrop"), Layer("Source", blend: mode),
            Cel(0, 0, 0, backdrop, count, 1, compressed: true), Cel(1, 0, 0, source, count, 1, compressed: true)));
        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);
        for (var i = 0; i < count; i++)
        {
            var expected = Reference(mode, backdrop[i * 4], backdrop[i * 4 + 1], backdrop[i * 4 + 2], backdrop[i * 4 + 3],
                source[i * 4], source[i * 4 + 1], source[i * 4 + 2], source[i * 4 + 3]);
            AssertClose(frames[0].Rgba, width, i, 0, expected);
        }
    }

    // ---- tests --------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_aseprite_sprite_becomes_a_png_with_its_pixels_and_alpha()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        var quad = Pixels8((255, 0, 0, 255), (0, 255, 0, 128), (0, 0, 255, 255), (0, 0, 0, 0));
        await File.WriteAllBytesAsync(path, Sprite(2, 2, 32,
            FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, quad, 2, 2, compressed: true))), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        AssertCompleted(job, 1);
        var output = Assert.Single(job.Outputs);
        Assert.Equal("sprite.png", Path.GetFileName(output));
        using var png = new MagickImage(output);
        Assert.Equal(2u, png.Width);
        Assert.Equal(2u, png.Height);
        Assert.Equal("#FF0000FF", Color(png, 0, 0));
        Assert.Equal("#00FF0080", Color(png, 1, 0));
        Assert.Equal("#0000FFFF", Color(png, 0, 1));
        Assert.Equal("#00000000", Color(png, 1, 1));
    }

    [Fact]
    public void A_raw_cel_and_a_compressed_cel_decode_to_the_same_pixels()
    {
        var quad = Pixels8((255, 0, 0, 255), (0, 255, 0, 128), (0, 0, 255, 255), (0, 0, 0, 0));
        var raw = Sprite(2, 2, 32, FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, quad, 2, 2)));
        var packed = Sprite(2, 2, 32, FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, quad, 2, 2, compressed: true)));

        var (_, _, rawFrames) = Aseprite.Decode(raw, TestContext.Current.CancellationToken);
        var (_, _, packedFrames) = Aseprite.Decode(packed, TestContext.Current.CancellationToken);

        Assert.Equal(quad, rawFrames[0].Rgba);
        Assert.Equal(rawFrames[0].Rgba, packedFrames[0].Rgba);
    }

    [Fact]
    public void Layers_are_composited_in_order_with_their_alpha()
    {
        var bottom = Pixels8((255, 0, 0, 255), (0, 255, 0, 128), (0, 0, 255, 255), (0, 0, 0, 0));
        var top = Pixels8((255, 255, 255, 128), (255, 255, 255, 128), (255, 255, 255, 128), (255, 255, 255, 128));
        var file = Sprite(2, 2, 32,
            FrameBlock(100, Layer("Bottom"), Layer("Top"), Cel(0, 0, 0, bottom, 2, 2, compressed: true), Cel(1, 0, 0, top, 2, 2)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF8080FF", Color(frames[0].Rgba, width, 0, 0));
        Assert.Equal("#AAFFAAC0", Color(frames[0].Rgba, width, 1, 0));
        Assert.Equal("#8080FFFF", Color(frames[0].Rgba, width, 0, 1));
        Assert.Equal("#FFFFFF80", Color(frames[0].Rgba, width, 1, 1));
    }

    [Fact]
    public void An_indexed_sprite_keeps_its_palette_and_transparent_index()
    {
        // Entry 2 is the transparent index yet has a fully opaque alpha: only the index makes it transparent. Entry 1
        // keeps its own half alpha.
        byte[] indices = [0, 1, 0, 2];
        var file = Sprite(2, 2, 8, transparentIndex: 2, speed: 100, headerFlags: 1,
            FrameBlock(100, Palette(0, (255, 0, 0, 255), (0, 0, 255, 128), (0, 255, 0, 255)),
                Layer("Layer 1"), Cel(0, 0, 0, indices, 2, 2)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0));
        Assert.Equal("#0000FF80", Color(frames[0].Rgba, width, 1, 0));
        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 1));
        Assert.Equal("#00000000", Color(frames[0].Rgba, width, 1, 1)); // the transparent index, alpha 0
    }

    [Fact]
    public void An_indexed_background_layer_draws_its_transparent_index_as_a_colour()
    {
        byte[] indices = [0, 2, 0, 2];
        var file = Sprite(2, 2, 8, transparentIndex: 2, speed: 100, headerFlags: 1,
            FrameBlock(100, Palette(0, (255, 0, 0, 255), (0, 0, 255, 255), (0, 255, 0, 255)),
                Layer("Background", flags: 1 | 8), Cel(0, 0, 0, indices, 2, 2)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0));
        Assert.Equal("#00FF00FF", Color(frames[0].Rgba, width, 1, 0)); // opaque: it is a background layer
    }

    [Fact]
    public void An_old_palette_chunk_feeds_indexed_colours_when_there_is_no_new_one()
    {
        byte[] indices = [0, 1, 0, 1];
        var file = Sprite(2, 2, 8, transparentIndex: 255, speed: 100, headerFlags: 1,
            FrameBlock(100, OldPalette((0, 10, 20, 30), (1, 200, 100, 50)),
                Layer("Layer 1"), Cel(0, 0, 0, indices, 2, 2)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#0A141EFF", Color(frames[0].Rgba, width, 0, 0));
        Assert.Equal("#C86432FF", Color(frames[0].Rgba, width, 1, 0));
    }

    [Fact]
    public void A_grayscale_sprite_keeps_its_value_and_alpha()
    {
        byte[] pixels = [200, 128, 50, 255];
        var file = Sprite(2, 1, 16, FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, pixels, 2, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#C8C8C880", Color(frames[0].Rgba, width, 0, 0));
        Assert.Equal("#323232FF", Color(frames[0].Rgba, width, 1, 0));
    }

    [Theory]
    [InlineData(-1, -1)]
    [InlineData(-2, 1)]
    [InlineData(1, -1)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    [InlineData(-4, 0)]
    [InlineData(4, 0)]
    [InlineData(0, -4)]
    [InlineData(0, 4)]
    [InlineData(0, 0)]
    public void Cels_are_clipped_to_the_canvas(int celX, int celY)
    {
        // 3 x 3 canvas, one 4 x 4 opaque cel whose colour says where in the cel each pixel is.
        var cel = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var offset = (y * 4 + x) * 4;
                cel[offset] = (byte)(10 + 40 * x);
                cel[offset + 1] = (byte)(10 + 40 * y);
                cel[offset + 2] = 200;
                cel[offset + 3] = 255;
            }
        }
        var file = Sprite(3, 3, 32, FrameBlock(100, Layer("Layer 1"), Cel(0, celX, celY, cel, 4, 4, compressed: true)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        for (var y = 0; y < 3; y++)
        {
            for (var x = 0; x < 3; x++)
            {
                var cx = x - celX;
                var cy = y - celY;
                var offset = (y * width + x) * 4;
                if (cx >= 0 && cx < 4 && cy >= 0 && cy < 4)
                {
                    Assert.Equal(10 + 40 * cx, (int)frames[0].Rgba[offset]);
                    Assert.Equal(10 + 40 * cy, (int)frames[0].Rgba[offset + 1]);
                    Assert.Equal(200, (int)frames[0].Rgba[offset + 2]);
                    Assert.Equal(255, (int)frames[0].Rgba[offset + 3]);
                }
                else
                {
                    Assert.Equal(0, (int)frames[0].Rgba[offset + 3]);
                }
            }
        }
    }

    [Fact]
    public void A_hidden_layer_and_a_hidden_group_are_left_out()
    {
        var red = Pixels8((255, 0, 0, 255));
        var green = Pixels8((0, 255, 0, 255));
        var blue = Pixels8((0, 0, 255, 255));
        var file = Sprite(1, 1, 32,
            FrameBlock(100,
                Layer("Red"), Layer("Hidden", flags: 0),
                Layer("Hidden group", type: 1, flags: 0), Layer("Blue in group", childLevel: 1),
                Cel(0, 0, 0, red, 1, 1), Cel(1, 0, 0, green, 1, 1), Cel(3, 0, 0, blue, 1, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0)); // the green and blue layers are hidden

        var empty = Sprite(1, 1, 32, FrameBlock(100, Layer("Hidden group", type: 1, flags: 0), Layer("Blue", childLevel: 1),
            Cel(1, 0, 0, blue, 1, 1)));
        var (emptyWidth, _, emptyFrames) = Aseprite.Decode(empty, TestContext.Current.CancellationToken);
        Assert.Equal("#00000000", Color(emptyFrames[0].Rgba, emptyWidth, 0, 0));
    }

    [Fact]
    public void A_group_with_opacity_blends_the_group_as_a_whole()
    {
        var red = Pixels8((255, 0, 0, 255));
        var white = Pixels8((255, 255, 255, 255));
        var blue = Pixels8((0, 0, 255, 255));
        var file = Sprite(1, 1, 32, transparentIndex: 0, speed: 100, headerFlags: 3,
            FrameBlock(100,
                Layer("Red"), Layer("Group", type: 1, opacity: 128), Layer("White", childLevel: 1), Layer("Blue", childLevel: 1),
                Cel(0, 0, 0, red, 1, 1), Cel(2, 0, 0, white, 1, 1), Cel(3, 0, 0, blue, 1, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        // Blue fills the group's own buffer, and that half-opaque buffer goes over red: (127, 0, 128).  Counting the
        // group's opacity on each child instead would give about (127, 64, 192).
        AssertClose(frames[0].Rgba, width, 0, 0, Reference(0, 255, 0, 0, 255, 0, 0, 255, 128));
        Assert.Equal("#7F0080FF", Color(frames[0].Rgba, width, 0, 0));
    }

    [Theory]
    [InlineData(255, 128, 128)]
    [InlineData(128, 255, 128)]
    [InlineData(128, 128, 64)]
    public void Layer_and_cel_opacity_multiply(byte layerOpacity, byte celOpacity, int expectedGreen)
    {
        var red = Pixels8((255, 0, 0, 255));
        var white = Pixels8((255, 255, 255, 255));
        var file = Sprite(1, 1, 32, FrameBlock(100,
            Layer("Red"), Layer("White", opacity: layerOpacity),
            Cel(0, 0, 0, red, 1, 1), Cel(1, 0, 0, white, 1, 1, opacity: celOpacity)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal(expectedGreen, (int)frames[0].Rgba[(0 * width + 0) * 4 + 1]);
    }

    [Fact]
    public void Z_index_reorders_a_cel_above_the_next_layer()
    {
        var red = Pixels8((255, 0, 0, 255));
        var blue = Pixels8((0, 0, 255, 255));
        var file = Sprite(1, 1, 32, FrameBlock(100, Layer("Red"), Layer("Blue"),
            Cel(0, 0, 0, red, 1, 1, z: 2), Cel(1, 0, 0, blue, 1, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0)); // red's z-index puts it above blue
    }

    [Theory]
    [InlineData(1, 0)] // one layer later: the same place as blue's layer, and the higher z-index
    [InlineData(0, -1)]
    [InlineData(1, -1)]
    public void A_z_index_of_one_moves_a_cel_past_its_neighbour(short redZ, short blueZ)
    {
        var file = Sprite(1, 1, 32, FrameBlock(100, Layer("Red"), Layer("Blue"),
            Cel(0, 0, 0, Pixels8((255, 0, 0, 255)), 1, 1, z: redZ), Cel(1, 0, 0, Pixels8((0, 0, 255, 255)), 1, 1, z: blueZ)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0));
    }

    [Theory]
    [InlineData(1, "#00FF00FF")] // red comes to the group's own place, still below what the group holds
    [InlineData(2, "#FF0000FF")]
    public void A_z_index_counts_the_layers_of_the_whole_sprite(short redZ, string expected)
    {
        // Layer indexes: red 0, the group 1, green 2.
        var file = Sprite(1, 1, 32, FrameBlock(100, Layer("Red"), Layer("Group", type: 1), Layer("Green", childLevel: 1),
            Cel(0, 0, 0, Pixels8((255, 0, 0, 255)), 1, 1, z: redZ), Cel(2, 0, 0, Pixels8((0, 255, 0, 255)), 1, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal(expected, Color(frames[0].Rgba, width, 0, 0));
    }

    [Theory]
    [InlineData(1, "#00FF00FF")] // cyan times yellow
    [InlineData(3, "#00FFFFFF")] // the group is composited apart: nothing under cyan there
    public void A_blend_mode_in_a_group_reaches_below_it_unless_groups_are_composited_apart(ushort headerFlags, string expected)
    {
        var file = Sprite(1, 1, 32, transparentIndex: 0, speed: 100, headerFlags,
            FrameBlock(100, Layer("Yellow"), Layer("Group", type: 1), Layer("Cyan", childLevel: 1, blend: 1),
                Cel(0, 0, 0, Pixels8((255, 255, 0, 255)), 1, 1), Cel(2, 0, 0, Pixels8((0, 255, 255, 255)), 1, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal(expected, Color(frames[0].Rgba, width, 0, 0));
    }

    [Fact]
    public void A_reference_layer_is_not_part_of_the_picture()
    {
        var file = Sprite(1, 1, 32, FrameBlock(100, Layer("Red"), Layer("Photo", flags: 1 | 64),
            Cel(0, 0, 0, Pixels8((255, 0, 0, 255)), 1, 1), Cel(1, 0, 0, Pixels8((0, 0, 255, 255)), 1, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0));
    }

    [Fact]
    public void A_small_file_that_draws_a_large_cel_over_and_over_is_refused()
    {
        const int side = 1024;
        var links = (int)(Aseprite.MaxDrawWork / (side * side)) + 1;
        var file = Sprite(side, side, 32,
            FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, new byte[side * side * 4], side, side, compressed: true)),
            FrameBlock(100, [.. Enumerable.Repeat(LinkedCel(0, 0, 0, frame: 0), links)]));

        AssertRefused(file, "too many large layers");
    }

    [Fact]
    public void Groups_composited_apart_count_as_drawing_and_empty_ones_cost_nothing()
    {
        const int side = 4096;
        byte[] Groups(bool withCels)
        {
            var layers = Enumerable.Range(0, 100).SelectMany(_ => new[] { Layer("Group", type: 1), Layer("Dot", childLevel: 1) });
            var cels = Enumerable.Range(0, withCels ? 100 : 0).Select(i => Cel(i * 2 + 1, 0, 0, Pixels8((255, 0, 0, 255)), 1, 1));
            return Sprite(side, side, 32, transparentIndex: 0, speed: 100, headerFlags: 3, FrameBlock(100, [.. layers, .. cels]));
        }

        AssertRefused(Groups(withCels: true), "too many large layers");
        Assert.Single(Aseprite.Decode(Groups(withCels: false), TestContext.Current.CancellationToken).Frames);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    public void Every_blend_mode_matches_the_reference_compositing(int mode)
    {
        var backdrop = Pixels8((200, 100, 50, 255), (60, 180, 220, 255), (120, 40, 200, 128), (255, 255, 255, 128),
            (0, 0, 0, 0), (128, 128, 128, 255), (30, 200, 90, 255));
        var source = Pixels8((100, 150, 200, 255), (220, 60, 30, 255), (255, 255, 255, 128), (100, 100, 100, 255),
            (90, 90, 90, 255), (0, 0, 0, 0), (0, 128, 128, 128));
        AssertMode(mode, backdrop, source, 7);

        // Boundary channels: zeros, full values, and the branches of color dodge and divide.
        var edges = Pixels8((0, 0, 0, 255), (255, 255, 255, 255), (0, 255, 0, 255));
        var edgeSource = Pixels8((128, 255, 0, 255), (0, 0, 128, 255), (0, 0, 0, 255));
        AssertMode(mode, edges, edgeSource, 3);
    }

    private static byte[] ThreeFrames() => Sprite(2, 2, 32,
        FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, Pixels8((255, 0, 0, 255), (255, 0, 0, 255), (255, 0, 0, 255), (255, 0, 0, 255)), 2, 2, compressed: true)),
        FrameBlock(230, Cel(0, 0, 0, Pixels8((255, 255, 0, 255), (255, 255, 0, 255), (255, 255, 0, 255), (255, 255, 0, 255)), 2, 2, compressed: true)),
        FrameBlock(470, Cel(0, 0, 0, Pixels8((0, 0, 255, 255), (0, 0, 255, 255), (0, 0, 255, 255), (0, 0, 255, 255)), 2, 2, compressed: true)));

    [Fact]
    public void Frames_keep_their_own_durations()
    {
        var (_, _, frames) = Aseprite.Decode(ThreeFrames(), TestContext.Current.CancellationToken);

        Assert.Equal([100u, 230u, 470u], frames.Select(f => f.DelayMs).ToArray());
        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, 2, 0, 0));
        Assert.Equal("#FFFF00FF", Color(frames[1].Rgba, 2, 0, 0));
        Assert.Equal("#0000FFFF", Color(frames[2].Rgba, 2, 0, 0));
    }

    [Fact]
    public async Task A_three_frame_sprite_becomes_a_gif_with_its_frame_delays()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        await File.WriteAllBytesAsync(path, ThreeFrames(), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "gif" });

        AssertCompleted(job, 1);
        using var gif = new MagickImageCollection(Assert.Single(job.Outputs));
        Assert.Equal(3, gif.Count);
        Assert.Equal("#FF0000FF", Color(gif[0], 0, 0));
        Assert.Equal("#FFFF00FF", Color(gif[1], 0, 0));
        Assert.Equal("#0000FFFF", Color(gif[2], 0, 0));
        Assert.Equal([100, 230, 470], gif.Select(DelayMilliseconds).ToArray());
    }

    [Fact]
    public async Task A_multi_frame_sprite_converted_to_a_still_target_keeps_its_first_frame()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        await File.WriteAllBytesAsync(path, ThreeFrames(), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        AssertCompleted(job, 1);
        var output = Assert.Single(job.Outputs);
        Assert.Equal("sprite.png", Path.GetFileName(output));
        using var png = new MagickImage(output);
        Assert.Equal("#FF0000FF", Color(png, 0, 0)); // first frame: red
    }

    [Fact]
    public void A_linked_cel_shows_the_linked_frames_pixels_at_its_own_position()
    {
        var red = Pixels8((255, 0, 0, 255), (0, 255, 0, 255), (0, 0, 255, 255), (255, 255, 255, 255));
        var file = Sprite(3, 2, 32,
            FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, red, 2, 2)),
            FrameBlock(100, LinkedCel(0, 1, 0, frame: 0)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[1].Rgba, width, 1, 0)); // the sprite shifted one pixel right
        Assert.Equal("#00FF00FF", Color(frames[1].Rgba, width, 2, 0));
        Assert.Equal("#00000000", Color(frames[1].Rgba, width, 0, 0));
    }

    [Fact]
    public void A_palette_change_between_frames_colours_each_frame_itself()
    {
        byte[] index = [0];
        var file = Sprite(1, 1, 8, transparentIndex: 255, speed: 100, headerFlags: 1,
            FrameBlock(100, Palette(0, (255, 0, 0, 255)), Layer("Layer 1"), Cel(0, 0, 0, index, 1, 1)),
            FrameBlock(100, Palette(0, (0, 0, 255, 255)), Cel(0, 0, 0, index, 1, 1)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0));
        Assert.Equal("#0000FFFF", Color(frames[1].Rgba, width, 0, 0));
    }

    [Fact]
    public void Damaged_or_unsupported_files_are_refused()
    {
        var good = Sprite(2, 2, 32, FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, Pixels8((1, 2, 3, 255), (0, 0, 0, 0), (0, 4, 5, 255), (0, 0, 0, 0)), 2, 2)));
        AssertRefused(good[..100], "too short");
        var badMagic = (byte[])good.Clone();
        badMagic[4] = 0;
        AssertRefused(badMagic, "not an Aseprite");
        AssertRefused(good[..^5], "cut off");
        var badDepth = Sprite(2, 2, 24, FrameBlock(100, Layer("Layer 1"), Cel(0, 0, 0, new byte[4], 2, 2)));
        AssertRefused(badDepth, "color depth");
        var huge = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(huge, 128);
        BinaryPrimitives.WriteUInt16LittleEndian(huge.AsSpan(4), 0xA5E0);
        BinaryPrimitives.WriteUInt16LittleEndian(huge.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(huge.AsSpan(8), 65535);
        BinaryPrimitives.WriteUInt16LittleEndian(huge.AsSpan(10), 65535);
        BinaryPrimitives.WriteUInt16LittleEndian(huge.AsSpan(12), 32);
        AssertRefused(huge, "too large");
        AssertRefused(Sprite(1, 1, 32, FrameBlock(100, Layer("Tilemap", type: 2), Layer("Picture", childLevel: 1), Cel(1, 0, 0, [1, 2, 3, 255], 1, 1))), "tilemap");
        AssertRefused(Sprite(1, 1, 32, FrameBlock(100, Layer("Layer 1"), TilemapCel(0))), "tilemap");
        AssertRefused(Sprite(1, 1, 32, FrameBlock(100, Layer("Layer 1", blend: 19), Cel(0, 0, 0, [1, 2, 3, 255], 1, 1))), "blend mode");
        AssertRefused(Sprite(1, 1, 32, FrameBlock(100, Layer("Layer 1"), Cel(4, 0, 0, [1, 2, 3, 255], 1, 1))), "layer 4");
        AssertRefused(Sprite(1, 1, 32, FrameBlock(100, Layer("Layer 1"), LinkedCel(0, 0, 0, frame: 5))), "frame 5");
        AssertRefused(Sprite(1, 1, 32,
            FrameBlock(100, Layer("Layer 1"), LinkedCel(0, 0, 0, frame: 1)),
            FrameBlock(100, LinkedCel(0, 0, 0, frame: 0))), "circle");
        var corrupt = Sprite(2, 2, 32, FrameBlock(100, Layer("Layer 1"), Chunk(0x2005, [0, 0, 0, 0, 0, 0, 255, 2, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0, 1, 2, 3])));
        AssertRefused(corrupt, "damaged");
    }

    [Fact]
    public void An_rgba_sprite_ignores_a_palette_too_large_for_indexed_pixels()
    {
        var entries = new (byte R, byte G, byte B, byte A)[300];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = ((byte)i, (byte)(i * 3), (byte)(i * 7), 255);
        var quad = Pixels8((255, 0, 0, 255), (0, 255, 0, 128), (0, 0, 255, 255), (0, 0, 0, 0));
        var file = Sprite(2, 2, 32, FrameBlock(100, Palette(0, entries), Layer("Layer 1"), Cel(0, 0, 0, quad, 2, 2)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0));
    }

    [Fact]
    public void An_old_palette_chunk_updates_only_the_indices_it_names()
    {
        byte[] indices = [0, 1, 0, 1];
        var file = Sprite(2, 2, 8, transparentIndex: 255, speed: 100, headerFlags: 1,
            FrameBlock(100, OldPalette((0, 255, 0, 0), (1, 0, 0, 255)), Layer("Layer 1"), Cel(0, 0, 0, indices, 2, 2)),
            FrameBlock(100, OldPalette((1, 0, 255, 0)), Cel(0, 0, 0, indices, 2, 2)));

        var (width, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);

        Assert.Equal("#FF0000FF", Color(frames[0].Rgba, width, 0, 0));
        Assert.Equal("#0000FFFF", Color(frames[0].Rgba, width, 1, 0));
        Assert.Equal("#FF0000FF", Color(frames[1].Rgba, width, 0, 0)); // index 0 keeps the colour it had
        Assert.Equal("#00FF00FF", Color(frames[1].Rgba, width, 1, 0));
    }

    [Fact]
    public void Layers_nested_deeper_than_Filee_draws_are_refused()
    {
        var file = Sprite(1, 1, 32, FrameBlock(100, Layer("Root"), Layer("Deep", childLevel: 33), Cel(0, 0, 0, [1, 2, 3, 255], 1, 1)));

        AssertRefused(file, "nests its layers");
    }

    [Fact]
    public void A_sprite_with_more_chunks_than_Filee_reads_is_refused()
    {
        var chunks = new List<byte[]> { Layer("Layer 1"), Cel(0, 0, 0, [1, 2, 3, 255], 1, 1) };
        for (var i = 0; i < 65_535; i++)
            chunks.Add(LinkedCel(0, 0, 0, frame: 0));
        var file = Sprite(1, 1, 32, FrameBlock(100, chunks.ToArray()));

        AssertRefused(file, "more chunks than Filee reads");
    }

    [Fact]
    public void A_sprite_with_more_cels_than_Filee_reads_is_refused()
    {
        var chunks = new List<byte[]> { Layer("Layer 1"), Cel(0, 0, 0, [1, 2, 3, 255], 1, 1) };
        for (var i = 0; i < 32_768; i++)
            chunks.Add(LinkedCel(0, 0, 0, frame: 0));
        var file = Sprite(1, 1, 32, FrameBlock(100, chunks.ToArray()));

        AssertRefused(file, "more than 32768 cels");
    }

    [Fact]
    public void A_sprite_with_too_many_pixels_across_frames_is_refused()
    {
        var header = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 128);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 0xA5E0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 16384);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 16384);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 32);

        AssertRefused(header, "too many pixels");
    }

    [Fact]
    public async Task Odd_frame_durations_keep_their_milliseconds_until_the_target_quantises_them()
    {
        byte[] red = [255, 0, 0, 255], yellow = [255, 255, 0, 255], blue = [0, 0, 255, 255];
        var file = Sprite(1, 1, 32,
            FrameBlock(17, Layer("Layer 1"), Cel(0, 0, 0, red, 1, 1)),
            FrameBlock(33, Cel(0, 0, 0, yellow, 1, 1)),
            FrameBlock(125, Cel(0, 0, 0, blue, 1, 1)));
        var (_, _, frames) = Aseprite.Decode(file, TestContext.Current.CancellationToken);
        Assert.Equal([17u, 33u, 125u], frames.Select(f => f.DelayMs).ToArray());
        var path = Path.Combine(fx.NewFolder(), "odd.aseprite");
        await File.WriteAllBytesAsync(path, file, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "webp" });

        AssertCompleted(job, 1);
        using var webp = new MagickImageCollection(Assert.Single(job.Outputs));
        Assert.Equal(3, webp.Count);
        // The WebP writer here keeps hundredths of a second, so the odd milliseconds round at the target: 17 -> 20,
        // 33 -> 30, 125 -> 130. The reader itself kept the file's milliseconds.
        Assert.Equal([20, 30, 130], webp.Select(DelayMilliseconds).ToArray());
        Assert.Equal("#FFFF00FF", Color(webp[1], 0, 0));
    }
}
