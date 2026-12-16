// Aseprite sprites (.aseprite, #2351): the ImageMagick build Filee ships has the coder, composites the layers and Filee
// writes the pixels out as PNG or JPG. The files are built here from the format's public spec: a 2x2, 32-bit RGBA
// sprite with one or two cels, raw or zlib compressed (the cel type a saved Aseprite file uses).
using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Tests;

public class AsepriteTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>A 2x2 RGBA sprite. The bottom layer is red, green (half transparent), blue and transparent; the top one,
    /// when asked for, is white at half opacity over all of it.</summary>
    private static byte[] Sprite(bool twoLayers, bool compressed = false)
    {
        static byte[] Chunk(ushort type, byte[] data)
        {
            var chunk = new byte[6 + data.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)chunk.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(4), type);
            data.CopyTo(chunk, 6);
            return chunk;
        }

        static byte[] Layer(string name)
        {
            var text = System.Text.Encoding.UTF8.GetBytes(name);
            var data = new byte[16 + 2 + text.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(data, 1);          // visible
            data[12] = 255;                                              // opacity (the header's flag makes it count)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), (ushort)text.Length);
            text.CopyTo(data, 18);
            return data;
        }

        static byte[] Cel(int layer, byte[] pixels, bool compressed)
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

        byte[] bottom = [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 255, 0, 0, 0, 0];
        byte[] top = [255, 255, 255, 128, 255, 255, 255, 128, 255, 255, 255, 128, 255, 255, 255, 128];
        var chunks = new List<byte[]> { Chunk(0x2004, Layer("Layer 1")), Chunk(0x2005, Cel(0, bottom, compressed)) };
        if (twoLayers)
        {
            chunks.Add(Chunk(0x2004, Layer("Layer 2")));
            chunks.Add(Chunk(0x2005, Cel(1, top, compressed)));
        }
        var body = chunks.SelectMany(chunk => chunk).ToArray();
        var frame = new byte[16 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)frame.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), 0xF1FA);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6), (ushort)chunks.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8), 100);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), (uint)chunks.Count);
        body.CopyTo(frame, 16);

        var header = new byte[128];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(128 + frame.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 0xA5E0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 1); // layer opacity is valid
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), 100);
        header[34] = 1;
        header[35] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(40), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(42), 16);
        return [.. header, .. frame];
    }

    /// <summary>The compression a saved Aseprite file uses for its cels: zlib, the spec's compressed cel (type 2).</summary>
    private static byte[] Zlib(byte[] data)
    {
        using var stream = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(stream, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data);
        return stream.ToArray();
    }

    private static string Color(MagickImage image, int x, int y)
    {
        using var pixels = image.GetPixels();
        return pixels.GetPixel(x, y).ToColor().ToString();
    }

    [Fact]
    public async Task An_aseprite_sprite_becomes_a_png_with_its_pixels_and_alpha()
    {
        var path = Path.Combine(fx.NewFolder(), "sprite.aseprite");
        await File.WriteAllBytesAsync(path, Sprite(twoLayers: false), TestContext.Current.CancellationToken);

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
        await File.WriteAllBytesAsync(path, Sprite(twoLayers: false, compressed: true), TestContext.Current.CancellationToken);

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
    public async Task An_aseprite_named_in_upper_case_converts_to_a_jpg()
    {
        var path = Path.Combine(fx.NewFolder(), "Knight.ASEPRITE");
        await File.WriteAllBytesAsync(path, Sprite(twoLayers: false), TestContext.Current.CancellationToken);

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
        var sprite = Sprite(twoLayers: false);
        await File.WriteAllBytesAsync(path, sprite[..(sprite.Length - 5)], TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Empty(job.Outputs);
    }
}
