// Blu-ray PGS (.sup) reader, OCR preparation, Vision stand-in pipeline and real Tesseract end-to-end tests (#1872).

using System.Buffers.Binary;
using System.Diagnostics;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Ocr;
using Filee.Engines.Subtitles;
using ImageMagick;
using ImageMagick.Drawing;

namespace Filee.Engines.Tests;

/// <summary>Builds synthetic Blu-ray PGS (.sup) streams in memory for unit and OCR tests.</summary>
internal sealed class PgsBuilder
{
    private readonly MemoryStream _stream = new();
    private ushort _compositionNumber;

    public PgsBuilder AddDisplaySet(
        TimeSpan pts,
        byte state,
        byte paletteId,
        IReadOnlyList<(byte Id, byte Y, byte Cr, byte Cb, byte A)>? palette,
        IReadOnlyList<(ushort ObjectId, int Width, int Height, byte[] Indices, int MaxFragmentBytes)>? objects,
        IReadOnlyList<(ushort ObjectId, int X, int Y, (int X, int Y, int W, int H)? Crop)> compositionObjects,
        bool paletteUpdateOnly = false)
    {
        var ptsTicks = (uint)Math.Round(pts.TotalSeconds * 90_000);
        WritePcs(ptsTicks, state, paletteUpdateOnly, paletteId, compositionObjects);
        WriteWds(ptsTicks, compositionObjects.Count > 0 ? 1 : 0);
        if (palette is not null)
            WritePds(ptsTicks, paletteId, palette);
        if (objects is not null)
        {
            foreach (var obj in objects)
                WriteOds(ptsTicks, obj.ObjectId, obj.Width, obj.Height, obj.Indices, obj.MaxFragmentBytes);
        }
        WriteSegment(ptsTicks, 0x80, []);
        return this;
    }

    public PgsBuilder Clear(TimeSpan pts) =>
        AddDisplaySet(pts, state: 0x00, paletteId: 0, palette: null, objects: null, compositionObjects: []);

    public PgsBuilder AddRawSegment(uint pts, byte type, ReadOnlySpan<byte> payload)
    {
        WriteSegment(pts, type, payload);
        return this;
    }

    public byte[] ToArray() => _stream.ToArray();

    /// <summary>Renders white text with a black outline on a transparent canvas into a 3-entry palette bitmap.</summary>
    public static (int Width, int Height, byte[] Indices) RenderTextBitmap(string text, int width = 480, int height = 80, double pointSize = 36)
    {
        var font = EngineEnvironment.FirstExisting(
            @"C:\Windows\Fonts\arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf");
        using var image = new MagickImage(MagickColors.Transparent, (uint)width, (uint)height);
        var draw = new Drawables()
            .FontPointSize(pointSize)
            .StrokeColor(MagickColors.Black)
            .StrokeWidth(2)
            .FillColor(MagickColors.White);
        if (font is not null)
            draw.Font(font);
        draw.Text(20, height - 22, text).Draw(image);

        var rgba = image.GetPixels().ToByteArray(PixelMapping.RGBA)!;
        var indices = new byte[width * height];
        for (var i = 0; i < indices.Length; i++)
        {
            var r = rgba[i * 4];
            var g = rgba[i * 4 + 1];
            var b = rgba[i * 4 + 2];
            var a = rgba[i * 4 + 3];
            if (a < 64)
                indices[i] = 0; // transparent
            else
                indices[i] = (r + g + b) / 3 >= 128 ? (byte)1 : (byte)2; // 1 = white fill, 2 = black outline
        }
        return (width, height, indices);
    }

    public static IReadOnlyList<(byte Id, byte Y, byte Cr, byte Cb, byte A)> DefaultPalette =>
    [
        (0, 16, 128, 128, 0),    // transparent
        (1, 235, 128, 128, 255), // opaque white
        (2, 16, 128, 128, 255),  // opaque black outline
    ];

    /// <summary>Encodes palette indices using every PGS RLE code form (single, short/long zero, short/long colour, EOL).</summary>
    public static byte[] EncodeRle(ReadOnlySpan<byte> indices, int width, int height)
    {
        using var ms = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            var row = indices.Slice(y * width, width);
            var x = 0;
            while (x < width)
            {
                var color = row[x];
                var run = 1;
                while (x + run < width && row[x + run] == color && run < 16383)
                    run++;

                if (color == 0)
                {
                    if (run < 64)
                    {
                        ms.WriteByte(0x00);
                        ms.WriteByte((byte)run);
                    }
                    else
                    {
                        ms.WriteByte(0x00);
                        ms.WriteByte((byte)(0x40 | (run >> 8)));
                        ms.WriteByte((byte)(run & 0xFF));
                    }
                }
                else if (run == 1)
                {
                    ms.WriteByte(color);
                }
                else if (run < 64)
                {
                    ms.WriteByte(0x00);
                    ms.WriteByte((byte)(0x80 | run));
                    ms.WriteByte(color);
                }
                else
                {
                    ms.WriteByte(0x00);
                    ms.WriteByte((byte)(0xC0 | (run >> 8)));
                    ms.WriteByte((byte)(run & 0xFF));
                    ms.WriteByte(color);
                }
                x += run;
            }
            ms.WriteByte(0x00);
            ms.WriteByte(0x00); // EOL
        }
        return ms.ToArray();
    }

    private void WritePcs(
        uint pts,
        byte state,
        bool paletteUpdateOnly,
        byte paletteId,
        IReadOnlyList<(ushort ObjectId, int X, int Y, (int X, int Y, int W, int H)? Crop)> objs)
    {
        using var ms = new MemoryStream();
        WriteU16(ms, 1920);
        WriteU16(ms, 1080);
        ms.WriteByte(0x10); // 23.976 fps
        WriteU16(ms, _compositionNumber++);
        ms.WriteByte(state);
        ms.WriteByte(paletteUpdateOnly ? (byte)0x80 : (byte)0x00);
        ms.WriteByte(paletteId);
        ms.WriteByte((byte)objs.Count);
        foreach (var (id, x, y, crop) in objs)
        {
            WriteU16(ms, id);
            ms.WriteByte(0); // window id
            ms.WriteByte(crop.HasValue ? (byte)0x40 : (byte)0x00);
            WriteU16(ms, (ushort)x);
            WriteU16(ms, (ushort)y);
            if (crop is { } c)
            {
                WriteU16(ms, (ushort)c.X);
                WriteU16(ms, (ushort)c.Y);
                WriteU16(ms, (ushort)c.W);
                WriteU16(ms, (ushort)c.H);
            }
        }
        WriteSegment(pts, 0x16, ms.ToArray());
    }

    private void WriteWds(uint pts, int count)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)count);
        if (count > 0)
        {
            ms.WriteByte(0);
            WriteU16(ms, 0);
            WriteU16(ms, 0);
            WriteU16(ms, 1920);
            WriteU16(ms, 1080);
        }
        WriteSegment(pts, 0x17, ms.ToArray());
    }

    private void WritePds(uint pts, byte paletteId, IReadOnlyList<(byte Id, byte Y, byte Cr, byte Cb, byte A)> entries)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(paletteId);
        ms.WriteByte(0);
        foreach (var (id, y, cr, cb, a) in entries)
        {
            ms.WriteByte(id);
            ms.WriteByte(y);
            ms.WriteByte(cr);
            ms.WriteByte(cb);
            ms.WriteByte(a);
        }
        WriteSegment(pts, 0x14, ms.ToArray());
    }

    private void WriteOds(uint pts, ushort objectId, int width, int height, byte[] indices, int maxFragmentBytes)
    {
        var rle = EncodeRle(indices, width, height);
        var chunkSize = maxFragmentBytes > 0 ? maxFragmentBytes : rle.Length;
        var offset = 0;
        var first = true;
        do
        {
            var take = Math.Min(chunkSize, rle.Length - offset);
            var last = offset + take >= rle.Length;
            using var ms = new MemoryStream();
            WriteU16(ms, objectId);
            ms.WriteByte(0); // version
            byte seq = 0;
            if (first) seq |= 0x80;
            if (last) seq |= 0x40;
            ms.WriteByte(seq);
            if (first)
            {
                var dataLen = rle.Length + 4;
                ms.WriteByte((byte)(dataLen >> 16));
                ms.WriteByte((byte)(dataLen >> 8));
                ms.WriteByte((byte)dataLen);
                WriteU16(ms, (ushort)width);
                WriteU16(ms, (ushort)height);
            }
            ms.Write(rle, offset, take);
            WriteSegment(pts, 0x15, ms.ToArray());
            offset += take;
            first = false;
        }
        while (offset < rle.Length);
    }

    private void WriteSegment(uint pts, byte type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[13];
        header[0] = (byte)'P';
        header[1] = (byte)'G';
        BinaryPrimitives.WriteUInt32BigEndian(header[2..6], pts);
        BinaryPrimitives.WriteUInt32BigEndian(header[6..10], 0);
        header[10] = type;
        BinaryPrimitives.WriteUInt16BigEndian(header[11..13], (ushort)payload.Length);
        _stream.Write(header);
        _stream.Write(payload);
    }

    private static void WriteU16(Stream s, ushort value)
    {
        s.WriteByte((byte)(value >> 8));
        s.WriteByte((byte)value);
    }
}

public class PgsTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly bool Installed = TesseractConverter.Locate() is not null && !new VisionConverter().GetStatus().IsAvailable;

    private const string Skip = "Tesseract is not installed (pwsh build/fetch-engines.ps1 -Only 7zip,tesseract), or Apple Vision reads instead";

    private static byte[] Solid(int w, int h, byte color)
    {
        var data = new byte[w * h];
        data.AsSpan().Fill(color);
        return data;
    }

    private static List<PgsCaption> ReadAll(byte[] data, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(data, writable: false);
        return [.. PgsReader.Read(stream, cancellationToken)];
    }

    [Fact]
    public void Reader_streams_first_caption_before_reading_rest_of_stream()
    {
        var sup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette,
                [(1, 4, 2, Solid(4, 2, 1), 0)], [(1, 100, 900, null)])
            .Clear(TimeSpan.FromSeconds(2))
            .AddDisplaySet(TimeSpan.FromSeconds(3), 0x80, 0, PgsBuilder.DefaultPalette,
                [(2, 4, 2, Solid(4, 2, 1), 0)], [(2, 100, 900, null)])
            .Clear(TimeSpan.FromSeconds(4))
            .AddDisplaySet(TimeSpan.FromSeconds(5), 0x80, 0, PgsBuilder.DefaultPalette,
                [(3, 4, 2, Solid(4, 2, 1), 0)], [(3, 100, 900, null)])
            .Clear(TimeSpan.FromSeconds(6))
            .ToArray();

        using var stream = new MemoryStream(sup, writable: false);
        using var enumerator = PgsReader.Read(stream, TestContext.Current.CancellationToken).GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal(TimeSpan.FromSeconds(1), enumerator.Current.Start);
        Assert.Equal(TimeSpan.FromSeconds(2), enumerator.Current.End);
        Assert.True(stream.Position < stream.Length, $"Expected streaming read, but stream reached {stream.Position}/{stream.Length}.");

        Assert.True(enumerator.MoveNext());
        Assert.Equal(TimeSpan.FromSeconds(3), enumerator.Current.Start);
        Assert.True(stream.Position < stream.Length);

        Assert.True(enumerator.MoveNext());
        Assert.Equal(TimeSpan.FromSeconds(5), enumerator.Current.Start);
        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void Timings_handle_clear_direct_replacement_palette_update_and_open_end()
    {
        var sup = new PgsBuilder()
            // Caption 1: 1.0s → 2.5s (cleared)
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette,
                [(1, 4, 2, Solid(4, 2, 1), 0)], [(1, 100, 900, null)])
            // Palette-only update during caption 1 (fade-in/out): must NOT split into a second caption.
            .AddDisplaySet(TimeSpan.FromSeconds(1.5), 0x00, 0, [(0, 16, 128, 128, 0), (1, 235, 128, 128, 128)],
                null, [], paletteUpdateOnly: true)
            .Clear(TimeSpan.FromSeconds(2.5))
            // Caption 2: 4.0s → 6.0s (replaced directly by caption 3 without a clear)
            .AddDisplaySet(TimeSpan.FromSeconds(4), 0x80, 0, PgsBuilder.DefaultPalette,
                [(2, 4, 2, Solid(4, 2, 1), 0)], [(2, 100, 900, null)])
            // Caption 3: 6.0s → open end (+5s = 11.0s), reuses object 2 within the same epoch
            .AddDisplaySet(TimeSpan.FromSeconds(6), 0x00, 0, null,
                null, [(2, 100, 850, null)])
            .ToArray();

        var captions = ReadAll(sup, TestContext.Current.CancellationToken);

        Assert.Equal(3, captions.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), captions[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(2.5), captions[0].End);
        // Stronger-alpha render from initial display set was kept over dimmed fade palette update.
        Assert.Equal(255, captions[0].Objects[0].Rgba[3]);

        Assert.Equal(TimeSpan.FromSeconds(4), captions[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(6), captions[1].End);

        Assert.Equal(TimeSpan.FromSeconds(6), captions[2].Start);
        Assert.Equal(TimeSpan.FromSeconds(11), captions[2].End);
    }

    [Fact]
    public void Rle_round_trips_every_code_form_and_pads_short_rows()
    {
        const int width = 300;
        const int height = 3;
        var expected = new byte[width * height];
        // Row 0: single pixel (1), short zero run (10), short colour run (20 of 2), long zero run (100), long colour run (169 of 3)
        expected[0] = 1;
        expected.AsSpan(11, 20).Fill(2);
        expected.AsSpan(131, 169).Fill(3);
        // Row 1: full long zero run (300)
        // Row 2: short row encoded manually (only 5 pixels then EOL; rest must stay 0)
        expected.AsSpan(2 * width, 5).Fill(4);

        var rle = PgsBuilder.EncodeRle(expected, width, height);
        var decoded = PgsReader.DecodeRle(rle, width, height);
        Assert.Equal(expected, decoded);

        // Explicitly verify a short row terminated early by EOL is padded with 0.
        byte[] shortRowRle = [0x04, 0x04, 0x00, 0x00, 0x05, 0x00, 0x00];
        var padded = PgsReader.DecodeRle(shortRowRle, 6, 2);
        Assert.Equal([4, 4, 0, 0, 0, 0, 5, 0, 0, 0, 0, 0], padded);
    }

    [Fact]
    public void Object_split_across_multiple_ods_fragments_and_cropped_decodes_cleanly()
    {
        const int width = 20;
        const int height = 10;
        var indices = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                indices[y * width + x] = (byte)(x >= 4 && x < 14 && y >= 2 && y < 7 ? 1 : 2);

        // MaxFragmentBytes = 8 splits the RLE across multiple ODS segments (first, middle, last).
        var sup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette,
                [(7, width, height, indices, 8)],
                [(7, 50, 100, (4, 2, 10, 5))])
            .Clear(TimeSpan.FromSeconds(2))
            .ToArray();

        var caption = Assert.Single(ReadAll(sup, TestContext.Current.CancellationToken));
        var bmp = Assert.Single(caption.Objects);
        Assert.Equal(10, bmp.Width);
        Assert.Equal(5, bmp.Height);
        // Every pixel inside the cropped rect was palette index 1 (opaque white).
        for (var i = 0; i < bmp.Rgba.Length; i += 4)
            Assert.Equal([255, 255, 255, 255], bmp.Rgba[i..(i + 4)]);
    }

    [Fact]
    public void Palette_converts_bt709_white_and_black_and_keeps_alpha()
    {
        Assert.Equal((255, 255, 255), PgsReader.YCbCrToRgb(235, 128, 128));
        Assert.Equal((0, 0, 0), PgsReader.YCbCrToRgb(16, 128, 128));

        var sup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0,
                [(0, 16, 128, 128, 0), (1, 235, 128, 128, 200), (2, 16, 128, 128, 120)],
                [(1, 3, 1, [0, 1, 2], 0)],
                [(1, 0, 0, null)])
            .Clear(TimeSpan.FromSeconds(2))
            .ToArray();

        var bmp = Assert.Single(Assert.Single(ReadAll(sup, TestContext.Current.CancellationToken)).Objects);
        Assert.Equal([0, 0, 0, 0, 255, 255, 255, 200, 0, 0, 0, 120], bmp.Rgba);
    }

    [Fact]
    public void Malformed_inputs_are_refused_or_stopped_without_hanging()
    {
        var ct = TestContext.Current.CancellationToken;
        // Not starting with "PG"
        var ex = Assert.Throws<ConversionRefusedException>(() => ReadAll("not a pgs file at all"u8.ToArray(), ct));
        Assert.Equal("error.sup_no_captions", ex.ErrorKey);

        // Truncated segment right after magic
        ex = Assert.Throws<ConversionRefusedException>(() => ReadAll([(byte)'P', (byte)'G', 0, 0, 0, 1, 0, 0, 0, 0, 0x16, 0x00, 0xFF], ct));
        Assert.Equal("error.sup_no_captions", ex.ErrorKey);

        // RLE run past row width must never throw or overwrite the next row
        byte[] overflowRle = [0x00, 0x80 | 50, 0x01, 0x00, 0x00, 0x02, 0x00, 0x00];
        var decoded = PgsReader.DecodeRle(overflowRle, 4, 2);
        Assert.Equal([1, 1, 1, 1, 2, 0, 0, 0], decoded);

        // Absurd ODS dimensions (6000 × 6000 > MaxObjectPixels) are skipped cleanly -> no captions -> refused
        byte[] hugeOds = [0x00, 0x01, 0x00, 0xC0, 0x00, 0x00, 0x06, 0x17, 0x70, 0x17, 0x70, 0x00, 0x00];
        var badSup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette, null, [(1, 0, 0, null)])
            .AddRawSegment(90_000, 0x15, hugeOds)
            .AddRawSegment(90_000, 0x80, [])
            .ToArray();
        ex = Assert.Throws<ConversionRefusedException>(() => ReadAll(badSup, ct));
        Assert.Equal("error.sup_no_captions", ex.ErrorKey);
    }

    [Fact]
    public void Empty_large_ods_segments_do_not_allocate_bitmaps_or_exceed_memory_budget()
    {
        var ct = TestContext.Current.CancellationToken;

        // DecodeRle must not allocate a width × height buffer for empty RLE data.
        var beforeRle = GC.GetAllocatedBytesForCurrentThread();
        var emptyDecoded = PgsReader.DecodeRle([], 4096, 4096);
        var rleAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeRle;
        Assert.Empty(emptyDecoded);
        Assert.True(rleAllocated < 1024, $"Expected negligible allocation for empty RLE, got {rleAllocated:N0} bytes.");

        static byte[] EmptyOdsPayload(ushort id, ushort width, ushort height)
        {
            var payload = new byte[11];
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0, 2), id);
            payload[3] = 0xC0; // first + last, 0 bytes of RLE data
            payload[6] = 4;    // object_data_length = 4 (width + height only)
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(7, 2), width);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9, 2), height);
            return payload;
        }

        // 1,000 empty 4096×4096 ODS segments with distinct IDs and no PCS (~24 KB input).
        var noPcsBuilder = new PgsBuilder();
        for (ushort id = 0; id < 1000; id++)
            noPcsBuilder.AddRawSegment(90_000, 0x15, EmptyOdsPayload(id, 4096, 4096));
        var noPcsSup = noPcsBuilder.ToArray();

        var beforeNoPcs = GC.GetAllocatedBytesForCurrentThread();
        var ex = Assert.Throws<ConversionRefusedException>(() => ReadAll(noPcsSup, ct));
        var noPcsAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeNoPcs;
        Assert.Equal("error.sup_no_captions", ex.ErrorKey);
        Assert.True(noPcsAllocated < 16L * 1024 * 1024, $"Expected < 16 MB allocated without PCS, got {noPcsAllocated:N0} bytes.");

        // 1,000 empty 4096×4096 ODS segments inside an epoch (with PCS and composition reference to object 0).
        var withPcsBuilder = new PgsBuilder();
        byte[] pcsPayload = [0x07, 0x80, 0x04, 0x38, 0x10, 0x00, 0x00, 0x80, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        withPcsBuilder.AddRawSegment(90_000, 0x16, pcsPayload);
        withPcsBuilder.AddRawSegment(90_000, 0x14, [0x00, 0x00, 0x01, 235, 128, 128, 255]);
        for (ushort id = 0; id < 1000; id++)
            withPcsBuilder.AddRawSegment(90_000, 0x15, EmptyOdsPayload(id, 4096, 4096));
        withPcsBuilder.AddRawSegment(90_000, 0x80, []);
        var withPcsSup = withPcsBuilder.ToArray();

        var beforeWithPcs = GC.GetAllocatedBytesForCurrentThread();
        ex = Assert.Throws<ConversionRefusedException>(() => ReadAll(withPcsSup, ct));
        var withPcsAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeWithPcs;
        Assert.Equal("error.sup_no_captions", ex.ErrorKey);
        Assert.True(withPcsAllocated < 16L * 1024 * 1024, $"Expected < 16 MB allocated with PCS, got {withPcsAllocated:N0} bytes.");
    }

    [Fact]
    public void Epoch_caps_distinct_objects_at_64_and_resets_on_new_epoch()
    {
        var ct = TestContext.Current.CancellationToken;
        var objects = Enumerable.Range(0, 65)
            .Select(i => ((ushort)i, 2, 2, Solid(2, 2, 1), 0))
            .ToList();

        // Display set 1 defines 65 objects (IDs 0..64) and shows object 63 (64th, kept) + object 64 (65th, ignored).
        // Display set 2 starts a new epoch, resetting the cap so object 64 is accepted.
        var sup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette,
                objects, [(63, 10, 10, null), (64, 20, 10, null)])
            .Clear(TimeSpan.FromSeconds(2))
            .AddDisplaySet(TimeSpan.FromSeconds(3), 0x80, 0, PgsBuilder.DefaultPalette,
                [(64, 2, 2, Solid(2, 2, 1), 0)], [(64, 20, 10, null)])
            .Clear(TimeSpan.FromSeconds(4))
            .ToArray();

        var captions = ReadAll(sup, ct);
        Assert.Equal(2, captions.Count);
        var firstBmp = Assert.Single(captions[0].Objects);
        Assert.Equal(10, firstBmp.X); // object 63 kept, object 64 ignored in epoch 1
        var secondBmp = Assert.Single(captions[1].Objects);
        Assert.Equal(20, secondBmp.X); // object 64 accepted after epoch reset
    }

    [Fact]
    public void Objects_exceeding_max_dimension_per_side_are_skipped()
    {
        var ct = TestContext.Current.CancellationToken;

        static byte[] RawOdsWithDimensions(ushort id, ushort width, ushort height)
        {
            var payload = new byte[15];
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0, 2), id);
            payload[3] = 0xC0; // first + last
            payload[6] = 8;    // 4 bytes dims + 4 bytes RLE
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(7, 2), width);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9, 2), height);
            payload[11] = 0x01;
            payload[12] = 0x00;
            payload[13] = 0x00;
            payload[14] = 0x00;
            return payload;
        }

        // 65535 × 256 passes the 4096×4096 pixel product check (16,776,960 <= 16,777,216) but exceeds MaxObjectDimension.
        byte[] pcsForWide = [0x07, 0x80, 0x04, 0x38, 0x10, 0x00, 0x00, 0x80, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        var wideOnly = new PgsBuilder()
            .AddRawSegment(90_000, 0x16, pcsForWide)
            .AddRawSegment(90_000, 0x14, [0x00, 0x00, 0x01, 235, 128, 128, 255])
            .AddRawSegment(90_000, 0x15, RawOdsWithDimensions(1, 65535, 256))
            .AddRawSegment(90_000, 0x80, [])
            .ToArray();
        var ex = Assert.Throws<ConversionRefusedException>(() => ReadAll(wideOnly, ct));
        Assert.Equal("error.sup_no_captions", ex.ErrorKey);

        // Tall (256 × 65535) is also skipped.
        var tallOnly = new PgsBuilder()
            .AddRawSegment(90_000, 0x16, pcsForWide)
            .AddRawSegment(90_000, 0x14, [0x00, 0x00, 0x01, 235, 128, 128, 255])
            .AddRawSegment(90_000, 0x15, RawOdsWithDimensions(1, 256, 65535))
            .AddRawSegment(90_000, 0x80, [])
            .ToArray();
        ex = Assert.Throws<ConversionRefusedException>(() => ReadAll(tallOnly, ct));
        Assert.Equal("error.sup_no_captions", ex.ErrorKey);

        // A valid caption after a skipped oversized object still decodes cleanly.
        var withValidAfter = new PgsBuilder()
            .AddRawSegment(90_000, 0x16, pcsForWide)
            .AddRawSegment(90_000, 0x14, [0x00, 0x00, 0x01, 235, 128, 128, 255])
            .AddRawSegment(90_000, 0x15, RawOdsWithDimensions(1, 65535, 256))
            .AddRawSegment(90_000, 0x80, [])
            .AddDisplaySet(TimeSpan.FromSeconds(2), 0x80, 0, PgsBuilder.DefaultPalette,
                [(2, 4, 2, Solid(4, 2, 1), 0)], [(2, 100, 900, null)])
            .Clear(TimeSpan.FromSeconds(4))
            .ToArray();
        var caption = Assert.Single(ReadAll(withValidAfter, ct));
        var bmp = Assert.Single(caption.Objects);
        Assert.Equal(4, bmp.Width);
        Assert.Equal(2, bmp.Height);
    }

    [Fact]
    public void Many_palette_only_updates_convert_quickly_and_keep_peak_visibility()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0,
                [(0, 16, 128, 128, 0), (1, 235, 128, 128, 16)],
                [(1, 480, 80, Solid(480, 80, 1), 0)],
                [(1, 200, 900, null)]);

        // 5,000 palette-only updates: fade in to peak alpha 255, then fade out and oscillate.
        for (var i = 1; i <= 5000; i++)
        {
            byte alpha = i <= 240 ? (byte)Math.Min(255, 16 + i) : (byte)(i % 200);
            builder.AddDisplaySet(
                TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(i),
                0x00,
                0,
                [(0, 16, 128, 128, 0), (1, 235, 128, 128, alpha)],
                null,
                [],
                paletteUpdateOnly: true);
        }

        // Replace directly with a new epoch-start caption (no Clear) to also exercise materializing before epoch clear.
        builder
            .AddDisplaySet(TimeSpan.FromSeconds(10), 0x80, 0, PgsBuilder.DefaultPalette,
                [(2, 4, 2, Solid(4, 2, 1), 0)], [(2, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(12));

        var sup = builder.ToArray();
        var sw = Stopwatch.StartNew();
        var captions = ReadAll(sup, ct);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected < 1s for 5,000 palette updates, took {sw.Elapsed.TotalMilliseconds:F0} ms.");
        Assert.Equal(2, captions.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), captions[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(10), captions[0].End);
        Assert.Equal(255, captions[0].Objects[0].Rgba[3]);
        Assert.Equal(TimeSpan.FromSeconds(10), captions[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(12), captions[1].End);
    }

    [Fact]
    public void Ocr_preparation_inverts_white_on_transparent_pads_and_scales_small_bitmaps()
    {
        // Small bitmap (8 × 8, height < 100): 4×4 white block at (0..3, 0..3), black outline at (4,0), transparent at (5,0)
        var rgba = new byte[8 * 8 * 4];
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
            {
                var p = (y * 8 + x) * 4;
                rgba[p] = 255; rgba[p + 1] = 255; rgba[p + 2] = 255; rgba[p + 3] = 255; // white glyph → black (0)
            }
        rgba[4 * 4 + 3] = 255;                                                          // black outline → white (255)
        rgba[5 * 4] = 255; rgba[5 * 4 + 1] = 255; rgba[5 * 4 + 2] = 255;                // transparent → white (255)

        using var small = SubtitleOcr.PrepareBitmap(new PgsBitmap(0, 0, 8, 8, rgba));
        Assert.Equal((8 + SubtitleOcr.Padding * 2) * 2, small.Width);
        Assert.Equal((8 + SubtitleOcr.Padding * 2) * 2, small.Height);
        // Corner padding is pure white; interior of the scaled white glyph is dark.
        Assert.Equal(255, small.GetPixel(0, 0).Red);
        Assert.True(small.GetPixel((SubtitleOcr.Padding + 2) * 2, (SubtitleOcr.Padding + 2) * 2).Red < 40);
        Assert.Equal(255, small.GetPixel((SubtitleOcr.Padding + 5) * 2, SubtitleOcr.Padding * 2).Red);

        // Tall bitmap (10 × 120, height >= 100): padded only, NOT doubled.
        var tallRgba = new byte[10 * 120 * 4];
        tallRgba[0] = 255; tallRgba[1] = 255; tallRgba[2] = 255; tallRgba[3] = 255;
        using var tall = SubtitleOcr.PrepareBitmap(new PgsBitmap(0, 0, 10, 120, tallRgba));
        Assert.Equal(10 + SubtitleOcr.Padding * 2, tall.Width);
        Assert.Equal(120 + SubtitleOcr.Padding * 2, tall.Height);
        Assert.Equal(0, tall.GetPixel(SubtitleOcr.Padding, SubtitleOcr.Padding).Red);
        Assert.Equal(255, tall.GetPixel(SubtitleOcr.Padding + 1, SubtitleOcr.Padding).Red);
    }

    [Fact]
    public void Text_cleanup_handles_cjk_korean_and_form_feed_splitting()
    {
        Assert.Equal("你好世界", SubtitleOcr.CleanText("  你 好 世 界 \r\n\r\n"));
        Assert.Equal("안녕하세요 세상", SubtitleOcr.CleanText("안녕하세요   세상"));
        Assert.Equal("Hello world\nSecond line", SubtitleOcr.CleanText("  Hello   world \n\n  Second line  \f"));

        var withTrailing = SubtitleOcr.TrySplitPages("one\n\ftwo\n\f", 2);
        Assert.NotNull(withTrailing);
        Assert.Equal(["one\n", "two\n"], withTrailing);
        var withoutTrailing = SubtitleOcr.TrySplitPages("one\ftwo", 2);
        Assert.NotNull(withoutTrailing);
        Assert.Equal(["one", "two"], withoutTrailing);
        Assert.Null(SubtitleOcr.TrySplitPages("only one", 2));
    }

    [Fact]
    public async Task Two_objects_in_one_display_set_come_out_top_to_bottom_through_vision_pipeline()
    {
        var folder = fx.NewFolder();
        var supPath = Path.Combine(folder, "two-lines.sup");
        // Put the lower object FIRST in the PCS with distinct widths (10 vs 20) to verify Y-then-X ordering deterministically.
        var sup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette,
                [(1, 10, 10, Solid(10, 10, 1), 0), (2, 20, 10, Solid(20, 10, 1), 0)],
                [(2, 100, 950, null), (1, 100, 880, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .ToArray();
        await File.WriteAllBytesAsync(supPath, sup, TestContext.Current.CancellationToken);

        var fakeVision = new WidthRecognizer();
        var catalog = new ConverterCatalog([new VisionConverter(fakeVision, new VisionFakes.Tesseract(false)), new SubtitleConverter()]);

        var job = await fx.ConvertAsync([supPath], new Preset { TargetFormat = "srt" }, catalog);

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var cues = SubtitleReader.Read("srt", await File.ReadAllBytesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken)).Cues;
        var cue = Assert.Single(cues);
        Assert.Equal(TimeSpan.FromSeconds(1), cue.Start);
        Assert.Equal(TimeSpan.FromSeconds(3), cue.End);
        Assert.Equal("Top line\nBottom line", cue.Text);
    }

    [Fact]
    public async Task Sup_to_txt_uses_subtitle_ocr_language_without_enabling_document_ocr()
    {
        var folder = fx.NewFolder();
        var supPath = Path.Combine(folder, "jpn.sup");
        var sup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette,
                [(1, 10, 10, Solid(10, 10, 1), 0)], [(1, 100, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .ToArray();
        await File.WriteAllBytesAsync(supPath, sup, TestContext.Current.CancellationToken);

        var recognizer = new RecordingRecognizer();
        var catalog = new ConverterCatalog([new VisionConverter(recognizer, new VisionFakes.Tesseract(false)), new SubtitleConverter()]);

        var preset = new Preset { TargetFormat = "txt", Pdf = { Ocr = false, OcrLanguage = "jpn" } };
        var job = await fx.ConvertAsync([supPath], preset, catalog);

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Contains("ja-JP", Assert.Single(recognizer.SeenLanguages));
        var txt = await File.ReadAllTextAsync(job.Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("Caption line", txt);
    }

    [Fact]
    public async Task Real_tesseract_converts_two_caption_sup_to_srt_ass_and_txt()
    {
        Assert.SkipUnless(Installed, Skip);
        var folder = fx.NewFolder();
        var supPath = Path.Combine(folder, "sample.sup");
        var first = PgsBuilder.RenderTextBitmap("Hello world");
        var second = PgsBuilder.RenderTextBitmap("Second line");
        var sup = new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette,
                [(1, first.Width, first.Height, first.Indices, 0)], [(1, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .AddDisplaySet(TimeSpan.FromSeconds(4), 0x80, 0, PgsBuilder.DefaultPalette,
                [(2, second.Width, second.Height, second.Indices, 0)], [(2, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(6))
            .ToArray();
        await File.WriteAllBytesAsync(supPath, sup, TestContext.Current.CancellationToken);

        // .sup → .srt
        var srtJob = await fx.ConvertAsync([supPath], new Preset { TargetFormat = "srt" });
        Assert.True(srtJob.State == JobState.Completed, string.Join("; ", srtJob.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var cues = SubtitleReader.Read("srt", await File.ReadAllBytesAsync(srtJob.Outputs.Single(), TestContext.Current.CancellationToken)).Cues;
        Assert.Equal(2, cues.Count);
        Assert.Contains("hello world", cues[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(3), cues[0].End);
        Assert.Contains("second line", cues[1].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TimeSpan.FromSeconds(4), cues[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(6), cues[1].End);

        // .sup → .ass via route planner (tesseract:sup→srt, subtitle:srt→ass)
        var assJob = await fx.ConvertAsync([supPath], new Preset { TargetFormat = "ass" });
        Assert.True(assJob.State == JobState.Completed, string.Join("; ", assJob.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var assText = await File.ReadAllTextAsync(assJob.Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("[Events]", assText);
        Assert.Contains("hello world", assText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("second line", assText, StringComparison.OrdinalIgnoreCase);

        // .sup → .txt direct
        var txtJob = await fx.ConvertAsync([supPath], new Preset { TargetFormat = "txt" });
        Assert.True(txtJob.State == JobState.Completed, string.Join("; ", txtJob.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var txt = await File.ReadAllTextAsync(txtJob.Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("hello world", txt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("second line", txt, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class WidthRecognizer : ITextRecognizer
    {
        public bool IsAvailable => true;
        public IReadOnlyCollection<string> Languages => ["en-US"];

        public IReadOnlyList<OcrLine> Recognize(string picture, IReadOnlyList<string> languages, CancellationToken cancellationToken)
        {
            using var info = new MagickImage();
            info.Ping(picture);
            // Top object (width 10) becomes (10 + 32) * 2 = 84 px wide; bottom (width 20) becomes (20 + 32) * 2 = 104 px wide.
            return [OcrLine.Estimate(info.Width == 84 ? "Top line" : "Bottom line", 0.1, 0.5, 0.8, 0.1)];
        }
    }

    private sealed class RecordingRecognizer : ITextRecognizer
    {
        public bool IsAvailable => true;
        public IReadOnlyCollection<string> Languages => ["en-US", "ja-JP"];
        public List<IReadOnlyList<string>> SeenLanguages { get; } = [];

        public IReadOnlyList<OcrLine> Recognize(string picture, IReadOnlyList<string> languages, CancellationToken cancellationToken)
        {
            SeenLanguages.Add([.. languages]);
            return [OcrLine.Estimate("Caption line", 0.1, 0.5, 0.8, 0.1)];
        }
    }
}
