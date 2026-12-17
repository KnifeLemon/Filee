// Deluxe Paint pictures (.lbm, .ilbm, .iff, #2264): Amiga planar ILBM (paletted, EHB, HAM6, HAM8, 24-/32-bit,
// mask plane and transparent colour) and MS-DOS chunky PBM, uncompressed and ByteRun1-compressed. Every test file is
// built in memory byte by byte.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public class IlbmTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static string Errors(ConversionJob job) =>
        string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}"));

    private async Task<string> ConvertAsync(string source, string target)
    {
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, Errors(job));
        return Assert.Single(job.Outputs);
    }

    private static byte[] BuildForm(string formType, params (string Id, byte[] Payload)[] chunks)
    {
        using var ms = new MemoryStream();
        ms.Write("FORM"u8);
        ms.Write(new byte[4]); // placeholder for FORM size
        ms.Write(Encoding.ASCII.GetBytes(formType));
        Span<byte> size = stackalloc byte[4];
        foreach (var (id, payload) in chunks)
        {
            ms.Write(Encoding.ASCII.GetBytes(id));
            BinaryPrimitives.WriteUInt32BigEndian(size, (uint)payload.Length);
            ms.Write(size);
            ms.Write(payload);
            if ((payload.Length & 1) != 0)
                ms.WriteByte(0);
        }
        var bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }

    private static byte[] MakeBmhd(
        int width, int height, byte nPlanes, byte masking = 0, byte compression = 0,
        ushort transparentColor = 0, byte xAspect = 10, byte yAspect = 11)
    {
        var bmhd = new byte[20];
        BinaryPrimitives.WriteUInt16BigEndian(bmhd.AsSpan(0), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(bmhd.AsSpan(2), (ushort)height);
        bmhd[8] = nPlanes;
        bmhd[9] = masking;
        bmhd[10] = compression;
        BinaryPrimitives.WriteUInt16BigEndian(bmhd.AsSpan(12), transparentColor);
        bmhd[14] = xAspect;
        bmhd[15] = yAspect;
        BinaryPrimitives.WriteInt16BigEndian(bmhd.AsSpan(16), (short)width);
        BinaryPrimitives.WriteInt16BigEndian(bmhd.AsSpan(18), (short)height);
        return bmhd;
    }

    private static byte[] MakeCmap(params (byte R, byte G, byte B)[] colors)
    {
        var cmap = new byte[colors.Length * 3];
        for (var i = 0; i < colors.Length; i++)
        {
            cmap[i * 3] = colors[i].R;
            cmap[i * 3 + 1] = colors[i].G;
            cmap[i * 3 + 2] = colors[i].B;
        }
        return cmap;
    }

    private static byte[] MakeCamg(uint mode)
    {
        var camg = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(camg, mode);
        return camg;
    }

    private static byte[] PackIlbmRows(int width, int height, int nPlanes, Func<int, int, uint> pixelAt, Func<int, int, bool>? maskAt = null)
    {
        var planeRowBytes = ((width + 15) / 16) * 2;
        var totalPlanes = nPlanes + (maskAt is not null ? 1 : 0);
        var body = new byte[height * totalPlanes * planeRowBytes];
        for (var y = 0; y < height; y++)
        {
            var rowBase = y * totalPlanes * planeRowBytes;
            for (var x = 0; x < width; x++)
            {
                var value = pixelAt(x, y);
                var byteIndex = x >> 3;
                var bitMask = (byte)(0x80 >> (x & 7));
                for (var p = 0; p < nPlanes; p++)
                {
                    if (((value >> p) & 1) != 0)
                        body[rowBase + p * planeRowBytes + byteIndex] |= bitMask;
                }
                if (maskAt is not null && maskAt(x, y))
                    body[rowBase + nPlanes * planeRowBytes + byteIndex] |= bitMask;
            }
        }
        return body;
    }

    /// <summary>Encodes each fixed-stride row independently using ByteRun1 (PackBits), with an optional -128 no-op.</summary>
    private static byte[] CompressByteRun1(byte[] raw, int rowStride, bool insertNoOp = false)
    {
        using var ms = new MemoryStream();
        for (var rowStart = 0; rowStart < raw.Length; rowStart += rowStride)
        {
            if (insertNoOp)
                ms.WriteByte(0x80); // -128 no-op

            var i = 0;
            while (i < rowStride)
            {
                var run = 1;
                while (i + run < rowStride && run < 128 && raw[rowStart + i + run] == raw[rowStart + i])
                    run++;

                if (run >= 3)
                {
                    ms.WriteByte(unchecked((byte)(1 - run)));
                    ms.WriteByte(raw[rowStart + i]);
                    i += run;
                }
                else
                {
                    var litStart = i;
                    var litLen = 0;
                    while (i < rowStride && litLen < 128)
                    {
                        if (i + 2 < rowStride && raw[rowStart + i] == raw[rowStart + i + 1] && raw[rowStart + i] == raw[rowStart + i + 2])
                            break;
                        i++;
                        litLen++;
                    }
                    ms.WriteByte((byte)(litLen - 1));
                    ms.Write(raw, rowStart + litStart, litLen);
                }
            }
        }
        return ms.ToArray();
    }

    private static (int Width, int Height, byte[] Rgba, bool HasAlpha) Decode(byte[] data) =>
        Ilbm.Decode(data, TestContext.Current.CancellationToken);

    private static ConversionRefusedException AssertRefused(byte[] data)
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => Decode(data));
        Assert.Equal("error.unsupported_source", ex.ErrorKey);
        return ex;
    }

    [Fact]
    public void Ilbm_4_plane_uncompressed_and_byterun1_compressed_with_odd_width_match_exactly()
    {
        const int width = 19; // odd width: planeRowBytes = ((19 + 15) / 16) * 2 = 4
        const int height = 3;
        var colors = Enumerable.Range(0, 16)
            .Select(i => ((byte)(i * 15 + 3), (byte)(255 - i * 11), (byte)(i * 13 + 7)))
            .ToArray();

        var rawBody = PackIlbmRows(width, height, 4, (x, y) => (uint)((x + y * 5) & 0xF));
        var planeRowBytes = ((width + 15) / 16) * 2;
        var compressedBody = CompressByteRun1(rawBody, planeRowBytes, insertNoOp: true);

        // Include odd-length ignored chunks (ANNO, CRNG, DPPS) to verify even-byte chunk padding and skipping.
        var uncompressed = BuildForm("ILBM",
            ("BMHD", MakeBmhd(width, height, nPlanes: 4, compression: 0, xAspect: 5, yAspect: 6)),
            ("ANNO", "Deluxe Paint!"u8.ToArray()), // 13 bytes -> padded
            ("CMAP", MakeCmap(colors)),
            ("CRNG", new byte[8]),
            ("BODY", rawBody));

        var compressed = BuildForm("ILBM",
            ("BMHD", MakeBmhd(width, height, nPlanes: 4, compression: 1, xAspect: 5, yAspect: 6)),
            ("DPPS", new byte[5]), // odd length
            ("CMAP", MakeCmap(colors)),
            ("BODY", compressedBody));

        var (w1, h1, rgba1, alpha1) = Decode(uncompressed);
        var (w2, h2, rgba2, alpha2) = Decode(compressed);

        Assert.Equal((width, height, false), (w1, h1, alpha1));
        Assert.Equal((width, height, false), (w2, h2, alpha2));
        Assert.Equal(rgba1, rgba2);

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var c = colors[(x + y * 5) & 0xF];
                var o = (y * width + x) * 4;
                Assert.Equal(new byte[] { c.Item1, c.Item2, c.Item3, 255 }, rgba1[o..(o + 4)]);
            }
        }
    }

    [Fact]
    public void Pbm_8_bit_with_odd_width_and_byterun1_compression_decodes_exact_pixels()
    {
        const int width = 7; // odd width -> row stride = (7 + 1) & ~1 = 8
        const int height = 2;
        const int stride = 8;
        var cmap = MakeCmap((11, 22, 33), (240, 50, 60), (20, 180, 90), (70, 80, 250));

        // Row 0 has a repeat run + pad byte; Row 1 has varied indices + pad byte (pad byte must be ignored).
        byte[] raw =
        [
            1, 1, 1, 1, 2, 3, 0, 0xEE,
            3, 2, 1, 0, 0, 0, 2, 0xFF,
        ];
        var compressed = CompressByteRun1(raw, stride);

        var file = BuildForm("PBM ",
            ("BMHD", MakeBmhd(width, height, nPlanes: 8, compression: 1)),
            ("CMAP", cmap),
            ("BODY", compressed));

        var (w, h, rgba, hasAlpha) = Decode(file);
        Assert.Equal((width, height, false), (w, h, hasAlpha));

        Assert.Equal(new byte[] { 240, 50, 60, 255 }, rgba[0..4]);   // (0,0) -> index 1
        Assert.Equal(new byte[] { 20, 180, 90, 255 }, rgba[16..20]); // (4,0) -> index 2
        Assert.Equal(new byte[] { 70, 80, 250, 255 }, rgba[20..24]); // (5,0) -> index 3
        Assert.Equal(new byte[] { 11, 22, 33, 255 }, rgba[24..28]);  // (6,0) -> index 0
        Assert.Equal(new byte[] { 70, 80, 250, 255 }, rgba[28..32]); // (0,1) -> index 3
        Assert.Equal(new byte[] { 20, 180, 90, 255 }, rgba[52..56]); // (6,1) -> index 2
    }

    [Fact]
    public void Ehb_gives_half_brightness_for_indices_32_to_63_with_or_without_camg()
    {
        var colors = new (byte R, byte G, byte B)[32];
        for (var i = 0; i < 32; i++)
            colors[i] = ((byte)(i * 7 + 1), (byte)(i * 5 + 3), (byte)(255 - i * 3));
        colors[8] = (200, 101, 50); // index 40 -> (100, 50, 25)

        uint[] rowPixels = [8, 40, 0, 32];
        var body = PackIlbmRows(4, 1, 6, (x, _) => rowPixels[x]);

        // Case 1: explicit CAMG EHB flag (0x80)
        var withCamg = BuildForm("ILBM",
            ("BMHD", MakeBmhd(4, 1, nPlanes: 6)),
            ("CMAP", MakeCmap(colors)),
            ("CAMG", MakeCamg(0x0080)),
            ("BODY", body));

        // Case 2: 6 planes with 32-entry CMAP and no CAMG chunk
        var implicitEhb = BuildForm("ILBM",
            ("BMHD", MakeBmhd(4, 1, nPlanes: 6)),
            ("CMAP", MakeCmap(colors)),
            ("BODY", body));

        foreach (var file in new[] { withCamg, implicitEhb })
        {
            var (w, h, rgba, hasAlpha) = Decode(file);
            Assert.Equal((4, 1, false), (w, h, hasAlpha));
            Assert.Equal(new byte[] { 200, 101, 50, 255 }, rgba[0..4]); // index 8
            Assert.Equal(new byte[] { 100, 50, 25, 255 }, rgba[4..8]);  // index 40 = CMAP[8] >> 1
            Assert.Equal(new byte[] { 1, 3, 255, 255 }, rgba[8..12]);   // index 0
            Assert.Equal(new byte[] { 0, 1, 127, 255 }, rgba[12..16]);  // index 32 = CMAP[0] >> 1
        }
    }

    [Fact]
    public void Ham6_modifies_channels_and_restarts_each_row_from_cmap_0()
    {
        var cmap = MakeCmap(
            (10, 20, 30),   // CMAP[0]: row background
            (100, 150, 200) // CMAP[1]: base colour
        );

        // Row 0: base CMAP[1], modify R -> 0xF (255), modify G -> 0x5 (85), modify B -> 0x2 (34)
        // Row 1: starts from CMAP[0] (10,20,30), modify R -> 0xA (170), modify G -> 0x3 (51), modify B -> 0xC (204), base CMAP[0]
        uint[,] pixels =
        {
            { 0b00_0001, 0b10_1111, 0b11_0101, 0b01_0010 },
            { 0b10_1010, 0b11_0011, 0b01_1100, 0b00_0000 },
        };

        var file = BuildForm("ILBM",
            ("BMHD", MakeBmhd(4, 2, nPlanes: 6)),
            ("CMAP", cmap),
            ("CAMG", MakeCamg(0x0800)),
            ("BODY", PackIlbmRows(4, 2, 6, (x, y) => pixels[y, x])));

        var (w, h, rgba, hasAlpha) = Decode(file);
        Assert.Equal((4, 2, false), (w, h, hasAlpha));

        // Row 0
        Assert.Equal(new byte[] { 100, 150, 200, 255 }, rgba[0..4]);
        Assert.Equal(new byte[] { 255, 150, 200, 255 }, rgba[4..8]);
        Assert.Equal(new byte[] { 255, 85, 200, 255 }, rgba[8..12]);
        Assert.Equal(new byte[] { 255, 85, 34, 255 }, rgba[12..16]);

        // Row 1 restarts from CMAP[0] = (10, 20, 30)
        Assert.Equal(new byte[] { 170, 20, 30, 255 }, rgba[16..20]);
        Assert.Equal(new byte[] { 170, 51, 30, 255 }, rgba[20..24]);
        Assert.Equal(new byte[] { 170, 51, 204, 255 }, rgba[24..28]);
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, rgba[28..32]);
    }

    [Fact]
    public void Ham8_scales_6_bit_channel_updates()
    {
        var cmap = MakeCmap((5, 15, 25), (40, 80, 120));
        // Pixel 0: base CMAP[1] (40, 80, 120)
        // Pixel 1: modify R -> 63 => (63<<2)|(63>>4) = 255
        // Pixel 2: modify G -> 32 => (32<<2)|(32>>4) = 130
        // Pixel 3: modify B -> 16 => (16<<2)|(16>>4) = 65
        uint[] row = [0b00_000001, 0b10_111111, 0b11_100000, 0b01_010000];

        var file = BuildForm("ILBM",
            ("BMHD", MakeBmhd(4, 1, nPlanes: 8)),
            ("CMAP", cmap),
            ("CAMG", MakeCamg(0x0800)),
            ("BODY", PackIlbmRows(4, 1, 8, (x, _) => row[x])));

        var (w, h, rgba, hasAlpha) = Decode(file);
        Assert.Equal((4, 1, false), (w, h, hasAlpha));
        Assert.Equal(new byte[] { 40, 80, 120, 255 }, rgba[0..4]);
        Assert.Equal(new byte[] { 255, 80, 120, 255 }, rgba[4..8]);
        Assert.Equal(new byte[] { 255, 130, 120, 255 }, rgba[8..12]);
        Assert.Equal(new byte[] { 255, 130, 65, 255 }, rgba[12..16]);
    }

    [Fact]
    public void Four_bit_cmap_is_scaled_when_all_low_nibbles_are_zero()
    {
        // All low nibbles zero -> scale v | (v >> 4): 0xF0 -> 0xFF, 0xA0 -> 0xAA, 0x30 -> 0x33, 0x00 -> 0x00.
        var ocsCmap = MakeCmap((0xF0, 0xA0, 0x00), (0x30, 0x80, 0xE0));
        var file = BuildForm("ILBM",
            ("BMHD", MakeBmhd(2, 1, nPlanes: 1)),
            ("CMAP", ocsCmap),
            ("BODY", PackIlbmRows(2, 1, 1, (x, _) => (uint)x)));

        var (_, _, rgba, _) = Decode(file);
        Assert.Equal(new byte[] { 0xFF, 0xAA, 0x00, 255 }, rgba[0..4]);
        Assert.Equal(new byte[] { 0x33, 0x88, 0xEE, 255 }, rgba[4..8]);

        // If any component has a non-zero low nibble, keep exact 8-bit values untouched.
        var fullCmap = MakeCmap((0xF0, 0xA1, 0x00), (0x30, 0x80, 0xE0));
        var file8 = BuildForm("ILBM",
            ("BMHD", MakeBmhd(2, 1, nPlanes: 1)),
            ("CMAP", fullCmap),
            ("BODY", PackIlbmRows(2, 1, 1, (x, _) => (uint)x)));

        var (_, _, rgba8, _) = Decode(file8);
        Assert.Equal(new byte[] { 0xF0, 0xA1, 0x00, 255 }, rgba8[0..4]);
        Assert.Equal(new byte[] { 0x30, 0x80, 0xE0, 255 }, rgba8[4..8]);
    }

    [Fact]
    public void Missing_cmap_uses_a_grey_ramp()
    {
        var file = BuildForm("ILBM",
            ("BMHD", MakeBmhd(4, 1, nPlanes: 2)),
            ("BODY", PackIlbmRows(4, 1, 2, (x, _) => (uint)x)));

        var (_, _, rgba, hasAlpha) = Decode(file);
        Assert.False(hasAlpha);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, rgba[0..4]);
        Assert.Equal(new byte[] { 85, 85, 85, 255 }, rgba[4..8]);
        Assert.Equal(new byte[] { 170, 170, 170, 255 }, rgba[8..12]);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, rgba[12..16]);
    }

    [Fact]
    public void Transparency_via_transparent_colour_and_mask_plane()
    {
        var cmap = MakeCmap((10, 20, 30), (200, 50, 60), (40, 210, 80), (70, 80, 220));

        // Masking 2: transparentColor = 2 -> pixel 2 becomes transparent.
        var byColor = BuildForm("ILBM",
            ("BMHD", MakeBmhd(4, 1, nPlanes: 2, masking: 2, transparentColor: 2)),
            ("CMAP", cmap),
            ("BODY", PackIlbmRows(4, 1, 2, (x, _) => (uint)x)));

        var (_, _, rgbaColor, alphaColor) = Decode(byColor);
        Assert.True(alphaColor);
        Assert.Equal(255, rgbaColor[3]);
        Assert.Equal(255, rgbaColor[7]);
        Assert.Equal(0, rgbaColor[11]);
        Assert.Equal(255, rgbaColor[15]);

        // Masking 1: mask plane bit 0 -> transparent (pixels 1 and 3 transparent; 0 and 2 opaque).
        var byMask = BuildForm("ILBM",
            ("BMHD", MakeBmhd(4, 1, nPlanes: 2, masking: 1)),
            ("CMAP", cmap),
            ("BODY", PackIlbmRows(4, 1, 2, (x, _) => (uint)x, maskAt: (x, _) => (x & 1) == 0)));

        var (_, _, rgbaMask, alphaMask) = Decode(byMask);
        Assert.True(alphaMask);
        Assert.Equal(255, rgbaMask[3]);
        Assert.Equal(0, rgbaMask[7]);
        Assert.Equal(255, rgbaMask[11]);
        Assert.Equal(0, rgbaMask[15]);
    }

    [Fact]
    public void Twenty_four_and_32_bit_ilbm_decode_without_cmap()
    {
        uint[] rgb24 = [0x00_33_22_11, 0x00_CC_BB_AA, 0x00_FF_00_80]; // B<<16 | G<<8 | R
        var file24 = BuildForm("ILBM",
            ("BMHD", MakeBmhd(3, 1, nPlanes: 24)),
            ("BODY", PackIlbmRows(3, 1, 24, (x, _) => rgb24[x])));

        var (w24, h24, rgba24, alpha24) = Decode(file24);
        Assert.Equal((3, 1, false), (w24, h24, alpha24));
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 255 }, rgba24[0..4]);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 255 }, rgba24[4..8]);
        Assert.Equal(new byte[] { 0x80, 0x00, 0xFF, 255 }, rgba24[8..12]);

        uint[] rgba32 = [0xFF_33_22_11, 0x80_CC_BB_AA]; // A<<24 | B<<16 | G<<8 | R
        var file32 = BuildForm("ILBM",
            ("BMHD", MakeBmhd(2, 1, nPlanes: 32)),
            ("BODY", PackIlbmRows(2, 1, 32, (x, _) => rgba32[x])));

        var (w32, h32, px32, alpha32) = Decode(file32);
        Assert.Equal((2, 1, true), (w32, h32, alpha32));
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0xFF }, px32[0..4]);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0x80 }, px32[4..8]);
    }

    [Fact]
    public void Invalid_forms_missing_chunks_truncated_body_over_budget_and_bad_planes_are_refused()
    {
        // Empty, non-FORM, and Maya FOR4/CIMG
        AssertRefused([]);
        AssertRefused("NOPE12345678"u8.ToArray());
        var maya = "FOR4\x00\x00\x00\x04CIMG"u8.ToArray();
        AssertRefused(maya);

        // Wrong IFF form types: 8SVX audio and ANIM
        var sound = BuildForm("8SVX", ("VHDR", new byte[20]));
        var ex8svx = AssertRefused(sound);
        Assert.Contains("8SVX", ex8svx.Detail);
        AssertRefused(BuildForm("ANIM", ("BMHD", MakeBmhd(2, 2, 4)), ("BODY", new byte[16])));

        // Missing BMHD, short BMHD, missing BODY
        AssertRefused(BuildForm("ILBM", ("BODY", new byte[8])));
        AssertRefused(BuildForm("ILBM", ("BMHD", new byte[10]), ("BODY", new byte[8])));
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(2, 2, 4))));

        // Truncated BODY (uncompressed and ByteRun1) and ByteRun1 row overflow
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(16, 4, nPlanes: 4, compression: 0)), ("BODY", new byte[10])));
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(16, 2, nPlanes: 4, compression: 1)), ("BODY", [0x01, 0xAA])));
        // Repeat 10 bytes into an 8-byte row (planeRowBytes=2 * 4 planes = 8)
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(16, 1, nPlanes: 4, compression: 1)), ("BODY", [unchecked((byte)(1 - 10)), 0xFF])));

        // Chunk size past end of file
        var badChunk = BuildForm("ILBM", ("BMHD", MakeBmhd(2, 2, 1)), ("BODY", new byte[4]));
        BinaryPrimitives.WriteUInt32BigEndian(badChunk.AsSpan(44), 9999);
        AssertRefused(badChunk);

        // Zero width/height and huge dimensions over pixel budget (refused before allocating)
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(0, 4, 4)), ("BODY", new byte[8])));
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(20_000, 20_000, 4)), ("BODY", new byte[8])));
        Assert.False(Ilbm.FitsBudget(20_000, 20_000));
        Assert.True(Ilbm.FitsBudget(16_384, 16_384));

        // Bad plane counts, bad compression, bad masking
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(4, 4, nPlanes: 0)), ("BODY", new byte[8])));
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(4, 4, nPlanes: 12)), ("BODY", new byte[64])));
        AssertRefused(BuildForm("PBM ", ("BMHD", MakeBmhd(4, 4, nPlanes: 4)), ("BODY", new byte[16])));
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(4, 4, nPlanes: 4, compression: 2)), ("BODY", new byte[32])));
        AssertRefused(BuildForm("ILBM", ("BMHD", MakeBmhd(4, 4, nPlanes: 4, masking: 4)), ("BODY", new byte[32])));
    }

    [Fact]
    public async Task An_lbm_converts_to_png_with_exact_pixels_and_non_ilbm_iff_is_refused()
    {
        var cmap = MakeCmap((255, 10, 20), (30, 200, 40), (50, 60, 240), (220, 210, 100));

        // Opaque 5 × 2 ILBM with non-square aspect (5:6) must keep exact 5 × 2 pixels and no alpha channel.
        var opaqueLbm = BuildForm("ILBM",
            ("BMHD", MakeBmhd(5, 2, nPlanes: 2, xAspect: 5, yAspect: 6)),
            ("CMAP", cmap),
            ("BODY", PackIlbmRows(5, 2, 2, (x, y) => (uint)((x + y) & 3))));

        var dir = fx.NewFolder();
        var opaquePath = Path.Combine(dir, "scene.lbm");
        File.WriteAllBytes(opaquePath, opaqueLbm);

        using (var png = new MagickImage(await ConvertAsync(opaquePath, "png")))
        {
            Assert.Equal((5u, 2u), (png.Width, png.Height));
            Assert.False(png.HasAlpha);
            var rgb = png.GetPixels().ToByteArray(PixelMapping.RGB)!;
            Assert.Equal(new byte[] { 255, 10, 20 }, rgb[0..3]);   // (0,0) -> 0
            Assert.Equal(new byte[] { 30, 200, 40 }, rgb[3..6]);   // (1,0) -> 1
            Assert.Equal(new byte[] { 50, 60, 240 }, rgb[6..9]);   // (2,0) -> 2
            Assert.Equal(new byte[] { 220, 210, 100 }, rgb[9..12]); // (3,0) -> 3
            Assert.Equal(new byte[] { 30, 200, 40 }, rgb[15..18]); // (0,1) -> 1
        }

        // Transparent .ilbm (masking 2) preserves alpha in PNG.
        var transparentIlbm = BuildForm("ILBM",
            ("BMHD", MakeBmhd(2, 1, nPlanes: 2, masking: 2, transparentColor: 0)),
            ("CMAP", cmap),
            ("BODY", PackIlbmRows(2, 1, 2, (x, _) => (uint)x)));
        var transPath = Path.Combine(dir, "sprite.ilbm");
        File.WriteAllBytes(transPath, transparentIlbm);

        using (var png = new MagickImage(await ConvertAsync(transPath, "png")))
        {
            Assert.Equal((2u, 1u), (png.Width, png.Height));
            Assert.True(png.HasAlpha);
            var rgba = png.GetPixels().ToByteArray(PixelMapping.RGBA)!;
            Assert.Equal(0, rgba[3]);
            Assert.Equal(new byte[] { 30, 200, 40, 255 }, rgba[4..8]);
        }

        // Non-picture .iff (8SVX audio) is refused cleanly through the converter.
        var audioIff = Path.Combine(dir, "sound.iff");
        File.WriteAllBytes(audioIff, BuildForm("8SVX", ("VHDR", new byte[20])));
        var job = await fx.ConvertAsync([audioIff], new Preset { TargetFormat = "png" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.Equal("error.unsupported_source", Assert.Single(job.Files).ErrorKey);
    }
}
