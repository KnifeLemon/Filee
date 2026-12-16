// Aseprite sprites (.aseprite, #2351): the ImageMagick build Filee ships has the coder, composites the layers and Filee
// writes the pixels out as PNG or JPG. The files are built here from the format's public spec: 2x2, 32-bit RGBA or
// 8-bit indexed sprites, with raw or zlib compressed cels (the cel type a saved file uses) and one or two frames.
using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Tests;

public class AsepriteTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly byte[] Red = [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 255, 0, 0, 0, 0];
    private static readonly byte[] White = [255, 255, 255, 128, 255, 255, 255, 128, 255, 255, 255, 128, 255, 255, 255, 128];
    private static readonly byte[] Yellow = [255, 255, 0, 255, 255, 0, 255, 255, 0, 255, 255, 255, 255, 255, 255, 255];

    private static byte[] Chunk(ushort type, byte[] data)
    {
        var chunk = new byte[6 + data.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)chunk.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(4), type);
        data.CopyTo(chunk, 6);
        return chunk;
    }

    private static byte[] Layer(string name)
    {
        var text = System.Text.Encoding.UTF8.GetBytes(name);
        var data = new byte[16 + 2 + text.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 1);          // visible
        data[12] = 255;                                              // opacity (the header's flag makes it count)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), (ushort)text.Length);
        text.CopyTo(data, 18);
        return data;
    }

    private static byte[] Cel(int layer, byte[] pixels, bool compressed)
    {
        var body = compressed ? Zlib(pixels) : pixels;
        var data = new byte[20 + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)layer);
        data[6] = 255;                                               // cel opacity
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(7), (ushort)(compressed ? 2 : 0)); // raw or compressed
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 2); // cel width
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), 2); // cel height
        body.CopyTo(data, 20);
        return data;
    }

    private static byte[] Frame(IEnumerable<byte[]> chunks)
    {
        var list = chunks.ToList();
        var body = list.SelectMany(chunk => chunk).ToArray();
        var frame = new byte[16 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)frame.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), 0xF1FA);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6), (ushort)list.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8), 100); // frame duration, ms
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), (uint)list.Count);
        body.CopyTo(frame, 16);
        return frame;
    }

    private static byte[] AsepriteFile(byte depth, int frameCount, byte transparentIndex, IEnumerable<byte[]> frameBlocks)
    {
        var body = frameBlocks.SelectMany(frame => frame).ToArray();
        var header = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(128 + body.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 0xA5E0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)frameCount);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), depth);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 1); // layer opacity is valid
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), 100);
        header[28] = transparentIndex;                                   // palette entry of the transparent colour
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), depth == 8 ? (ushort)3 : (ushort)0); // number of colours
        header[34] = 1;
        header[35] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(40), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(42), 16);
        return [.. header, .. body];
    }

    /// <summary>A 2x2 RGBA sprite: the first frame is red, half-transparent green, blue and transparent; the second,
    /// when asked for, is yellow, magenta, cyan and white. <paramref name="twoLayers"/> adds a half-opaque white layer
    /// on top of the first one. <paramref name="frames"/> is the number of frames in the file.</summary>
    private static byte[] Sprite(bool twoLayers = false, bool compressed = false, int frames = 1)
    {
        var blocks = new List<byte[]>();
        for (var index = 0; index < frames; index++)
        {
            var chunks = new List<byte[]> { Chunk(0x2004, Layer("Layer 1")), Chunk(0x2005, Cel(0, index == 0 ? Red : Yellow, compressed)) };
            if (twoLayers)
            {
                chunks.Add(Chunk(0x2004, Layer("Layer 2")));
                chunks.Add(Chunk(0x2005, Cel(1, White, compressed)));
            }
            blocks.Add(Frame(chunks));
        }
        return AsepriteFile(depth: 32, frames, transparentIndex: 0, blocks);
    }

    /// <summary>A 2x2, 8-bit indexed sprite: palette entry 0 is red, 1 blue and 2 green (the transparent index); the
    /// pixels are 0, 1 / 0, 2.</summary>
    private static byte[] IndexedSprite()
    {
        var palette = new byte[20 + 3 * 6];
        BinaryPrimitives.WriteUInt32LittleEndian(palette, 3);            // new palette size
        BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan(4), 0);  // first index
        BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan(8), 2);  // last index
        byte[][] colors = [[255, 0, 0, 255], [0, 0, 255, 255], [0, 255, 0, 0]];
        for (var i = 0; i < colors.Length; i++)
            colors[i].CopyTo(palette, 20 + i * 6 + 2);                   // flags (WORD) then r, g, b, a
        byte[] indices = [0, 1, 0, 2];
        return AsepriteFile(depth: 8, frameCount: 1, transparentIndex: 2, frameBlocks: [Frame([
            Chunk(0x2019, palette),
            Chunk(0x2004, Layer("Layer 1")),
            Chunk(0x2005, Cel(0, indices, compressed: false)),
        ])]);
    }

    private static byte[] Zlib(byte[] data)
    {
        using var stream = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(stream, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data);
        return stream.ToArray();
    }

    private static string Color(IMagickImage<byte> image, int x, int y)
    {
        using var pixels = image.GetPixels();
        return pixels.GetPixel(x, y).ToColor().ToString();
    }

    [Fact]
    public async Task An_aseprite_sprite_becomes_a_png_with_its_pixels_and_alpha()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        await File.WriteAllBytesAsync(path, Sprite(), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("sprite.png", Path.GetFileName(output));
        using var png = new MagickImage(output);
        Assert.Equal(2u, png.Width);
        Assert.Equal(2u, png.Height);
        Assert.Equal("#FF0000FF", Color(png, 0, 0));
        Assert.Equal("#00FF0080", Color(png, 1, 0)); // half transparent green keeps its alpha
        Assert.Equal("#0000FFFF", Color(png, 0, 1));
        Assert.Equal("#00000000", Color(png, 1, 1)); // transparent
    }

    [Fact]
    public async Task A_compressed_cel_converts_to_the_same_pixels()
    {
        var path = Path.Combine(fx.NewFolder(), "packed.aseprite");
        await File.WriteAllBytesAsync(path, Sprite(compressed: true), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal("#FF0000FF", Color(png, 0, 0));
        Assert.Equal("#00FF0080", Color(png, 1, 0));
        Assert.Equal("#0000FFFF", Color(png, 0, 1));
        Assert.Equal("#00000000", Color(png, 1, 1));
    }

    [Fact]
    public async Task Two_layers_are_composited_as_the_decoder_asks()
    {
        var path = Path.Combine(fx.NewFolder(), "layers.aseprite");
        await File.WriteAllBytesAsync(path, Sprite(twoLayers: true), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        // White at half opacity over each pixel of the bottom layer, as "over" compositing works out.
        Assert.Equal("#FF8080FF", Color(png, 0, 0));
        Assert.Equal("#AAFFAAC0", Color(png, 1, 0));
        Assert.Equal("#8080FFFF", Color(png, 0, 1));
        Assert.Equal("#FFFFFF80", Color(png, 1, 1));
    }

    [Fact]
    public async Task An_indexed_sprite_keeps_its_palette_colours_and_transparent_index()
    {
        var path = Path.Combine(fx.NewFolder(), "indexed.aseprite");
        await File.WriteAllBytesAsync(path, IndexedSprite(), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal(2u, png.Width);
        Assert.Equal(2u, png.Height);
        Assert.Equal("#FF0000FF", Color(png, 0, 0)); // palette entry 0
        Assert.Equal("#0000FFFF", Color(png, 1, 0)); // palette entry 1
        Assert.Equal("#FF0000FF", Color(png, 0, 1));
        using var pixels = png.GetPixels();
        Assert.Equal((byte)0, pixels.GetPixel(1, 1).ToColor().A); // palette entry 2 is the transparent index
    }

    [Fact]
    public async Task A_two_frame_sprite_writes_one_png_per_frame()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        await File.WriteAllBytesAsync(path, Sprite(frames: 2), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var outputs = job.Outputs.OrderBy(o => o, StringComparer.Ordinal).ToList();
        Assert.Equal(["sprite_p1.png", "sprite_p2.png"], outputs.Select(o => Path.GetFileName(o)!).ToArray());
        using (var first = new MagickImage(outputs[0]))
            Assert.Equal("#FF0000FF", Color(first, 0, 0)); // first frame: red
        using (var second = new MagickImage(outputs[1]))
            Assert.Equal("#FFFF00FF", Color(second, 0, 0)); // second frame: yellow
    }

    [Fact]
    public async Task A_two_frame_sprite_becomes_a_two_frame_gif()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        await File.WriteAllBytesAsync(path, Sprite(frames: 2), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "gif" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var gif = new MagickImageCollection(Assert.Single(job.Outputs));
        Assert.Equal(2, gif.Count);
        Assert.Equal("#FF0000FF", Color(gif[0], 0, 0));
        Assert.Equal("#FFFF00FF", Color(gif[1], 0, 0));
    }

    [Fact]
    public async Task A_two_frame_sprite_to_jpg_writes_one_file_per_frame()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        await File.WriteAllBytesAsync(path, Sprite(frames: 2), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "jpg" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal(["sprite_p1.jpg", "sprite_p2.jpg"], job.Outputs.Select(o => Path.GetFileName(o)!).Order(StringComparer.Ordinal).ToArray());
        foreach (var output in job.Outputs)
        {
            using var jpg = new MagickImage(output);
            Assert.Equal(2u, jpg.Width);
            Assert.Equal(2u, jpg.Height);
        }
    }

    [Fact]
    public async Task An_aseprite_named_in_upper_case_converts_to_a_jpg()
    {
        var path = Path.Combine(fx.NewFolder(), "Knight.ASEPRITE");
        await File.WriteAllBytesAsync(path, Sprite(), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "jpg" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("Knight.jpg", Path.GetFileName(output));
        using var jpg = new MagickImage(output);
        Assert.Equal(2u, jpg.Width);
        Assert.Equal(2u, jpg.Height);
    }

    [Fact]
    public async Task A_cut_off_sprite_fails_instead_of_producing_a_picture()
    {
        var path = Path.Combine(fx.NewFolder(), "broken.aseprite");
        var sprite = Sprite();
        await File.WriteAllBytesAsync(path, sprite[..(sprite.Length - 5)], TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Empty(job.Outputs);
    }
}
