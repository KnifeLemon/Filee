// GRIB2 → NetCDF (#244): reads ERA5-style regular lat/lon GRIB2 messages and writes NetCDF-3 classic files.
// Test GRIB2 messages are built here in code; no sample design files are shipped.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Grib;

namespace Filee.Engines.Tests;

public class GribToNetCdfTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>One simple-packed GRIB2 message with latitude/longitude arrays and a float field.</summary>
    private static byte[] Message(int discipline = 0, byte category = 0, byte number = 0,
        int ni = 4, int nj = 3, double la1 = 60, double lo1 = 10, double di = 1, double dj = 1,
        int scan = 0, float reference = 250, int binary = 0, int decimalScale = 0, int bits = 8,
        uint[]? packed = null, byte[]? bitmap = null, int levelType = 100, int level = 500)
    {
        packed ??= Enumerable.Range(0, ni * nj).Select(i => (uint)(i * 3)).ToArray();
        var section7 = BuildSection(7, PackBits(packed, bits));
        var section6 = BuildSection(6, bitmap is null ? [254] : [0, .. bitmap]);
        var section5 = BuildSection(5,
        [
            .. U32((uint)(bitmap is null ? packed.Length : bitmap.Sum(b => Convert.ToString(b, 2).Count(c => c == '1')))),
            0, 0, // template 5.0
            .. Float(reference),
            .. S16(binary), .. S16(decimalScale),
            (byte)bits, 0,
        ]);
        var section4 = BuildSection(4,
        [
            0, 0, // number of coordinate values
            0, 0, // template 4.0
            category, number, 0, 0, 1,
            0, 0, 0, 0, // cutoff hours, minutes, unit
            .. U32(0), // forecast time
            (byte)levelType, 0, .. U32((uint)level),
            255, 0, .. U32(0), // second surface missing
        ]);
        var section3 = BuildSection(3,
        [
            0, // source of grid definition
            .. U32((uint)(ni * nj)),
            0, 0, // no optional list of point counts
            0, 0, // template 3.0
            6, 0, .. U32(6367470), // spherical earth
            0, .. U32(0),
            0, .. U32(0),
            .. U32((uint)ni), .. U32((uint)nj),
            .. U32(0), .. U32(0),
            .. S32((int)Math.Round(la1 * 1e6)), .. S32((int)Math.Round(lo1 * 1e6)),
            0,
            .. S32((int)Math.Round((la1 - (nj - 1) * dj) * 1e6)),
            .. S32((int)Math.Round((lo1 + (ni - 1) * di) * 1e6)),
            .. U32((uint)Math.Round(di * 1e6)), .. U32((uint)Math.Round(dj * 1e6)),
            (byte)scan,
        ]);
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat([section1, section3, section4, section5, section6, section7, Encoding.ASCII.GetBytes("7777")]);
        var total = (ulong)(16 + body.Length);
        return Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, (byte)discipline, 2], U64(total), body);
    }

    private static byte[] PackBits(uint[] values, int bits) => PackGroups(values, bits);

    private static byte[] PackGroups(uint[] first, int firstBits, uint[]? second = null, int secondBits = 0)
    {
        var totalBits = first.Length * firstBits + (second?.Length ?? 0) * secondBits;
        var output = new byte[(totalBits + 7) / 8];
        var bit = 0;
        void Write(uint[] values, int bits)
        {
            foreach (var value in values)
                for (var i = bits - 1; i >= 0; i--)
                {
                    if (((value >> i) & 1) != 0)
                        output[bit >> 3] |= (byte)(0x80 >> (bit & 7));
                    bit++;
                }
        }
        Write(first, firstBits);
        if (second is not null)
            Write(second, secondBits);
        return output;
    }

    private static byte[] Grib1Message(int ni = 4, int nj = 3, int bits = 16, int binary = -2,
        uint[]? packed = null, byte[]? bitmap = null, byte parameter = 130, int level = 500)
    {
        packed ??= Enumerable.Range(0, bitmap is null ? ni * nj : bitmap.Length * 8)
            .Select(i => (uint)(i * 4)).ToArray();
        var payload = new List<byte>();
        foreach (var value in packed)
            payload.AddRange(U16((ushort)value));
        var eBytes = binary < 0 ? new byte[] { 0x80, (byte)(-binary) } : U16((ushort)binary);
        var bds = BuildSection1(0x08, Concat([.. eBytes, .. U32(0x42640000), (byte)bits], payload.ToArray()));
        var bms = bitmap is null ? [] : BuildSection1(0, [0, 0, .. bitmap]);
        var gds = BuildSection1(0,
        [
            255, 0, .. U16((ushort)ni), .. U16((ushort)nj),
            0x01, 0x5f, 0x90, 0, 0, 0, 0x80, // La1 90 N, Lo1 0 E, increments given
            0x81, 0x5f, 0x90, 0x00, 0x00, 0x3c, // La2 90 S, Lo2 60 E
            .. U16(20_000), .. U16(30_000), // 20 x 30 millidegrees
            0, 0, 0, 0,
        ]);
        var pds = BuildSection1(0x80,
        [
            98, 145, 255, (byte)(bitmap is null ? 0x80 : 0xc0),
            parameter, 100, .. U16((ushort)level),
            17, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 21, 0, 0, 0,
        ]);
        var body = Concat(pds, gds, bms, bds, Encoding.ASCII.GetBytes("7777"));
        var totalLength = 8 + body.Length;
        var header = Concat(Encoding.ASCII.GetBytes("GRIB"),
            [(byte)(totalLength >> 16), (byte)(totalLength >> 8), (byte)totalLength, 1]);
        return Concat(header, body);
    }

    private static byte[] BuildSection1(int number, byte[] payload)
    {
        var length = payload.Length + 4;
        return Concat([(byte)(length >> 16), (byte)(length >> 8), (byte)length, (byte)number], payload);
    }

    [Fact]
    public async Task Grib1_ibm_float_and_bitmap_become_a_cf_netcdf_grid()
    {
        // IBM float 0x42c80000 = 100; E = -2; packed 0, 8 → 100, 102 (with bitmap gaps).
        var bitmap = new byte[] { 0b1010_0000, 0 };
        var nc = NcFile.Parse(await ConvertAsync(Grib1Message(bitmap: bitmap, packed: [0, 8])));
        Assert.Contains("GRIB_edition", nc.Attributes["t_500Pa"].Keys);
        var values = nc.Data["t_500Pa"];
        Assert.Equal(100f, values[0]);
        Assert.True(values[1] > 1e30); // _FillValue for bitmap-masked point
        Assert.True(values[2] == 102f, "values=" + string.Join(",", values));
        Assert.True(values[3] > 1e30);
        Assert.Equal(90.0, nc.Data["latitude"][0]);
        Assert.Equal(0.0, nc.Data["longitude"][0]);
    }

    [Fact]
    public async Task Reduced_gaussian_grid_writes_2d_coordinates_and_unfolds_rows()
    {
        // Gaussian N = 2 (4 rows), PL = [2, 4, 4, 2], simple packing with 12 values.
        var packed = Enumerable.Range(0, 12).Select(i => (uint)i).ToArray();
        var section7 = BuildSection(7, PackBits(packed, 8));
        var section6 = BuildSection(6, [254]);
        var section5 = BuildSection(5, [.. U32(12), 0, 0, .. Float(270), .. S16(0), .. S16(0), 8, 0]);
        var section4 = BuildSection(4, Concat(
            new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }, new byte[] { 0, 0, 0, 0 }, U32(0),
            new byte[] { 100, 0 }, U32(2), new byte[] { 255, 0 }, U32(0)));
        var section3 = BuildSection(3,
        [
            0, .. U32(12), 2, 1, 0, 40, // 2 octets per PL entry
            6, 0, .. U32(6367470), 0, .. U32(0), 0, .. U32(0),
            .. U32(0xffff_ffff), .. U32(4), .. U32(0), .. U32(0),
            .. S32(87_000_000), .. U32(0), 0,
            .. S32(87_000_000), .. U32(0),
            .. U32(1_000_000), .. U32(2), 0,
            .. U16(2), .. U16(4), .. U16(4), .. U16(2),
        ]);
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat(section1, section3, section4, section5, section6, section7, Encoding.ASCII.GetBytes("7777"));
        var total = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(total, (ulong)(16 + body.Length));
        var grib = Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, 0, 2], total, body);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(["latitude", "longitude", dataName], nc.Variables);
        Assert.Equal(4 * 4, nc.Data["latitude"].Length);
        Assert.Equal(270f, nc.Data[dataName][0]);
        Assert.Equal(273f, nc.Data[dataName][5]); // row 0 has 2 points; row 1 starts at linear index 2
        Assert.False(double.IsNaN(nc.Data["latitude"][0]));
        Assert.True(nc.Data["latitude"][3] > 1e30); // padded slot uses _FillValue
    }

    [Fact]
    public async Task Ieee64_packing_decodes_double_precision_values()
    {
        var packed = new byte[4 * 8];
        for (var i = 0; i < 4; i++)
            BinaryPrimitives.WriteUInt64BigEndian(packed.AsSpan(i * 8, 8), BitConverter.DoubleToUInt64Bits(250.25 + i));
        var section7 = BuildSection(7, packed);
        var section6 = BuildSection(6, [254]);
        var section5 = BuildSection(5, [.. U32(4), 0, 4, 2]);
        var section4 = BuildSection(4, Concat(
            new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }, new byte[] { 0, 0, 0, 0 }, U32(0),
            new byte[] { 100, 0 }, U32(2), new byte[] { 255, 0 }, U32(0)));
        var section3 = BuildSection(3,
        [
            0, .. U32(4), 0, 0, 0, 0,
            6, 0, .. U32(6367470), 0, .. U32(0), 0, .. U32(0),
            .. U32(2), .. U32(2), .. U32(0), .. U32(0),
            .. S32(60_000_000), .. S32(10_000_000), 0,
            .. S32(59_000_000), .. S32(11_000_000),
            .. U32(1_000_000), .. U32(1_000_000), 0,
        ]);
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat(section1, section3, section4, section5, section6, section7, Encoding.ASCII.GetBytes("7777"));
        var total = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(total, (ulong)(16 + body.Length));
        var grib = Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, 0, 2], total, body);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(new[] { 250.25f, 251.25f, 252.25f, 253.25f }, nc.Data[dataName]);
    }

    private static byte[] PackedMessage(int ni, int nj, byte[] section5Payload, byte[] section7)
    {
        var section4 = BuildSection(4, Concat(
            new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }, new byte[] { 0, 0, 0, 0 }, U32(0),
            new byte[] { 100, 0 }, U32(2), new byte[] { 255, 0 }, U32(0)));
        var section3 = BuildSection(3,
        [
            0, .. U32((uint)(ni * nj)), 0, 0, 0, 0,
            6, 0, .. U32(6367470), 0, .. U32(0), 0, .. U32(0),
            .. U32((uint)ni), .. U32((uint)nj), .. U32(0), .. U32(0),
            .. S32(60_000_000), .. S32(10_000_000), 0,
            .. S32(59_000_000), .. S32(11_000_000),
            .. U32(1_000_000), .. U32(1_000_000), 0,
        ]);
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat(section1, section3, section4,
            BuildSection(5, section5Payload), BuildSection(6, [254]), BuildSection(7, section7),
            Encoding.ASCII.GetBytes("7777"));
        var total = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(total, (ulong)(16 + body.Length));
        return Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, 0, 2], total, body);
    }

    [Fact]
    public async Task Png_packing_decodes_grayscale_image_samples()
    {
        // Build a 4x3 16-bit grayscale PNG in code: samples 0..11.
        var raw = new List<byte>();
        for (var y = 0; y < 3; y++)
        {
            raw.Add(0); // filter None
            for (var x = 0; x < 4; x++)
                raw.AddRange(U16((ushort)(y * 4 + x)));
        }
        byte[] idat;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
                zlib.Write(raw.ToArray());
            idat = ms.ToArray();
        }
        var png = new List<byte> { 137, 80, 78, 71, 13, 10, 26, 10 };
        void Chunk(string type, byte[] data)
        {
            png.AddRange(U32((uint)data.Length));
            png.AddRange(Encoding.ASCII.GetBytes(type));
            png.AddRange(data);
            png.AddRange(new byte[4]); // CRC ignored by the GRIB2 PNG reader
        }
        var ihdr = Concat(U32(4), U32(3), [16, 0, 0, 0, 0]);
        Chunk("IHDR", ihdr);
        Chunk("IDAT", idat);
        Chunk("IEND", []);
        var s5 = Concat([.. U32(12), 0, 41, .. Float(250), .. S16(0), .. S16(0), 16, 0]);
        var nc = NcFile.Parse(await ConvertAsync(PackedMessage(4, 3, s5, png.ToArray())));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(Enumerable.Range(0, 12).Select(i => 250f + i), nc.Data[dataName]);
    }

    [Fact]
    public async Task Ccsds_aec_uncompressed_block_decodes_samples()
    {
        // CCSDS 121.0-B uncompressed block (id 0b111, 8-bit samples 1..8).
        var codestream = new byte[] { 0xE0, 0x20, 0x40, 0x60, 0x80, 0xA0, 0xC0, 0xE1, 0x00 };
        var s5 = Concat([.. U32(8), 0, 42, .. Float(100), .. S16(0), .. S16(0), 8, 0, 4, 8, 0, 1]);
        var nc = NcFile.Parse(await ConvertAsync(PackedMessage(4, 2, s5, codestream)));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(Enumerable.Range(1, 8).Select(i => 100f + i), nc.Data[dataName]);
    }

    [Fact]
    public async Task Jpeg2000_reversible_codestream_decodes_pixels()
    {
        // Minimal 4x4 16-bit reversible (5/3) Part-1 codestream with one decomposition-free tile.
        var codestream = Convert.FromHexString(
            "ff4fff5100290000000000040000000400000000000000000000000400000004000000000000000000010f0101ff52000c00000001000004040001ff5c00044080ff6400250001437265617465642062" +
            "79204f70656e4a5045472076657273696f6e20322e352e34ff90000a0000000000270001ff93cffc3054115054a58df6dffc3475c6734d610ab865051d6d07ffd9");
        var s5 = Concat([.. U32(16), 0, 40, .. Float(0), .. S16(0), .. S16(0), 16, 0, 0, 255]);
        var nc = NcFile.Parse(await ConvertAsync(PackedMessage(4, 4, s5, codestream)));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(new[] { 10f, 20f, 30f, 40f, 50f, 60f, 70f, 80f, 90f, 100f, 110f, 120f, 130f, 140f, 150f, 160f },
            nc.Data[dataName].Take(16));
    }

    private static byte[] TemplateMessage(ushort gridTemplate, byte[] gridPayload,
        byte[] section5Payload, byte[] section7Payload, int pointCount, byte[]? section6Content = null)
    {
        var section3 = BuildSection(3,
        [
            0, .. U32((uint)pointCount), 0, 0, .. U16(gridTemplate), .. gridPayload,
        ]);
        var section4 = BuildSection(4, Concat(
            new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }, new byte[] { 0, 0, 0, 0 }, U32(0),
            new byte[] { 100, 0 }, U32(2), new byte[] { 255, 0 }, U32(0)));
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat(section1, section3, section4,
            BuildSection(5, section5Payload), BuildSection(6, section6Content ?? [254]),
            BuildSection(7, section7Payload),
            Encoding.ASCII.GetBytes("7777"));
        var total = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(total, (ulong)(16 + body.Length));
        return Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, 0, 2], total, body);
    }

    [Fact]
    public async Task Spectral_simple_packing_decodes_spherical_harmonic_coefficients()
    {
        // T1 spectral grid (6 coefficients): real part of (0,0) followed by 5 simple-packed values.
        var grid = Concat(U32(1), U32(1), U32(1), B(1, 1));
        var s5 = Concat([.. U32(6), 0, 50, .. Float(100), .. S16(0), .. S16(0), 8], Float(-5));
        var grib = TemplateMessage(50, grid, s5, PackBits([0, 1, 2, 3, 4], 8), 6);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(new[] { -5f, 100f, 101f, 102f, 103f, 104f }, nc.Data[dataName]);
    }

    [Fact]
    public async Task Spectral_complex_packing_decodes_unpacked_and_packed_coefficients()
    {
        // T1 grid, sub-truncation JS=KS=MS=0: two unpacked floats, four packed values.
        var grid = Concat(U32(1), U32(1), U32(1), B(1, 1));
        var s5 = Concat(
            [.. U32(6), 0, 51, .. Float(100), .. S16(0), .. S16(0), 8],
            U32(0), // Laplacian scaling factor 0 → unit scaling
            U16(0), U16(0), U16(0), U32(2), B(1));
        var unpacked = Concat(Float(7.5f), Float(8.5f));
        var packed = PackBits([1, 0, 2, 3], 8);
        var grib = TemplateMessage(50, grid, s5, Concat(unpacked, packed), 6);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(new[] { 7.5f, 8.5f, 101f, 0f, 102f, 103f }, nc.Data[dataName]);
    }

    [Fact]
    public async Task Bifourier_complex_packing_decodes_matrix_coefficients()
    {
        // 1x1 rectangle: 16 coefficients, (0,0) unpacked as two floats + 12 packed values.
        var grid = Concat(B(2), U32(1), U32(1), B(77));
        var s5 = Concat(
            U32(16), B(0, 53), Float(200), S16(0), S16(0), B(8, 77, 0),
            U32(0), U16(0), U16(0), U32(16), B(1));
        var unpacked = Concat(Float(1.5f), Float(2.5f), Float(3.5f), Float(4.5f));
        var packed = PackBits(Enumerable.Range(1, 12).Select(i => (uint)i).ToArray(), 8);
        var grib = TemplateMessage(63, grid, s5, Concat(unpacked, packed), 16);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(new[] { 1.5f, 2.5f, 3.5f, 4.5f }.Concat(Enumerable.Range(201, 12).Select(i => (float)i)),
            nc.Data[dataName]);
    }

    [Fact]
    public async Task Scalar_matrix_packing_decodes_simple_packed_values()
    {
        // Template 5.1 with matrixBitmapsPresent = 0 is a scalar simple-packed field.
        var s5 = Concat(U32(12), B(0, 1), Float(250), S16(0), S16(0), B(8, 0, 0),
            U32(12), U16(0), U16(0), B(0, 0, 0, 0, 0, 0));
        var nc = NcFile.Parse(await ConvertAsync(PackedMessage(4, 3, s5, PackBits(Enumerable.Range(0, 12).Select(i => (uint)i).ToArray(), 8))));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal(Enumerable.Range(0, 12).Select(i => 250f + i), nc.Data[dataName]);
    }

    [Fact]
    public async Task Projected_grid_without_grid_lengths_writes_cf_xy_coordinates()
    {
        // Polar stereographic template 3.20 with missing Dx/Dy: CRS plus x/y coordinate variables.
        var grid = new List<byte>(new byte[51]);
        grid[16] = 0; grid[17] = 0; grid[18] = 0; grid[19] = 3; // Ni = 3
        grid[20] = 0; grid[21] = 0; grid[22] = 0; grid[23] = 2; // Nj = 2
        grid[49] = 0; grid[50] = 0;
        var s5 = Concat(U32(6), B(0, 0), Float(250), S16(0), S16(0), B(8, 0));
        var grib = TemplateMessage(20, grid.ToArray(), s5, PackBits([0, 1, 2, 3, 4, 5], 8), 6);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        Assert.Contains("x", nc.Variables);
        Assert.Contains("y", nc.Variables);
        Assert.Contains("crs", nc.Variables);
        Assert.Equal("projection_x_coordinate", nc.Attributes["x"]["standard_name"]);
        Assert.Equal("projection_y_coordinate", nc.Attributes["y"]["standard_name"]);
        Assert.Equal("polar_stereographic", nc.Attributes["crs"]["grid_mapping_name"]);
        Assert.Equal(Enumerable.Range(0, 3).Select(i => (float)i), nc.Data["x"]);
        Assert.Equal(Enumerable.Range(0, 2).Select(i => (float)i), nc.Data["y"]);
    }

    [Fact]
    public async Task Short_spectral_complex_section_uses_the_end_marker_and_zero_tail()
    {
        // Same T1 field as above, but Section 7 omits the packed values entirely.
        var grid = Concat(U32(1), U32(1), U32(1), B(1, 1));
        var s5 = Concat(
            U32(6), B(0, 51), Float(100), S16(0), S16(0), B(8),
            U32(0), U16(0), U16(0), U16(0), U32(2), B(1));
        var unpacked = Concat(Float(7.5f), Float(8.5f));
        var grib = TemplateMessage(50, grid, s5, unpacked, 6);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        // The four "7777" bytes supply 0x37 (55) for each of the four missing packed reads.
        Assert.Equal(new[] { 7.5f, 8.5f, 155f, 0f, 155f, 155f }, nc.Data[dataName]);
    }

    [Fact]
    public async Task Icon_unstructured_grid_loads_external_uuid_reference_coordinates()
    {
        var uuid = Convert.FromHexString("c6b12daa91ad64045b26c1b6452a2a20");
        var grid = Concat(B(6), B(0, 0, 0, 1), uuid);
        var s5 = Concat(U32(3), B(0, 0), Float(250), S16(0), S16(0), B(8, 0));
        var grib = TemplateMessage(101, grid, s5, PackBits([0, 1, 2], 8), 3);

        var folder = Directory.CreateTempSubdirectory("filee-icon-ref-");
        try
        {
            var input = Path.Combine(folder.FullName, "icon.grib2");
            File.WriteAllBytes(input, grib);
            File.WriteAllBytes(Path.Combine(folder.FullName, "ref.nc"), ReferenceGrid(uuid, [10, 20, 30], [100, 110, 120]));
            var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "nc" });
            Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => f.ErrorDetail)));
            var nc = NcFile.Parse(await File.ReadAllBytesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken));
            Assert.Contains("latitude", nc.Variables);
            Assert.Contains("longitude", nc.Variables);
            Assert.Equal(new[] { 10f, 20f, 30f }, nc.Data["latitude"]);
            Assert.Equal(new[] { 100f, 110f, 120f }, nc.Data["longitude"]);
            Assert.Equal("c6b12daa91ad64045b26c1b6452a2a20", nc.Attributes["crs"]["grid_uuid"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>A minimal CDF-1 ICON cell reference grid with latitude/longitude variables and a UUID attribute.</summary>
    private static byte[] ReferenceGrid(byte[] uuid, float[] lat, float[] lon)
    {
        var name = "uuidOfHGrid"u8.ToArray();
        var uuidText = Convert.ToHexString(uuid);
        var dimName = "point"u8.ToArray();
        var latName = "latitude"u8.ToArray();
        var lonName = "longitude"u8.ToArray();
        var bytes = new List<byte>();
        void Write(byte[] data) { bytes.AddRange(data); }
        void Int(int value) => Write(U32((uint)value));
        void Padded(byte[] text)
        {
            Int(text.Length);
            Write(text);
            while (bytes.Count % 4 != 0)
                bytes.Add(0);
        }
        Write(Encoding.ASCII.GetBytes("CDF\u0001"));
        Int(0); // numrecs
        Int(10); // dim_list
        Int(1);
        Padded(dimName);
        Int(lat.Length);
        Int(12); // gatt_list
        Int(1);
        Padded(name);
        Int(2); // NC_CHAR
        Int(uuidText.Length);
        Write(Encoding.UTF8.GetBytes(uuidText));
        while (bytes.Count % 4 != 0)
            bytes.Add(0);
        Int(11); // var_list
        Int(2);
        var begins = new List<int>();
        foreach (var varName in new[] { latName, lonName })
        {
            Padded(varName);
            Int(1); // rank
            Int(0); // dimid = point
            Int(12); Int(0); // no attributes
            Int(5); // NC_FLOAT
            Int(lat.Length * 4);
            begins.Add(bytes.Count);
            Int(0); // begin, filled below
        }
        Int(0); // end of var_list
        while (bytes.Count % 4 != 0)
            bytes.Add(0);
        var dataStart = bytes.Count;
        foreach (var values in new[] { lat, lon })
            foreach (var value in values)
                Write(Float(value));
        var result = bytes.ToArray();
        for (var i = 0; i < begins.Count; i++)
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(begins[i], 4), dataStart + i * lat.Length * 4);
        return result;
    }

    [Fact]
    public async Task Matrix_of_values_packing_writes_a_four_dimensional_variable()
    {
        // 2x2 grid, primary bitmap keeps points 0 and 2; NR=1, NC=2; secondary bitmap keeps 3 cells.
        var s5 = Concat(U32(3), B(0, 1), Float(100), S16(0), S16(0), B(8, 0, 1),
            U32(3), U16(1), U16(2), B(0, 0, 0, 0, 0, 0, 0, 0));
        var section7 = Concat(B(0b1011_0000), B(10, 20, 30));
        var grib = TemplateMessage(0, RegularGrid(2, 2), s5, section7, 4, [0, 0b1010_0000]);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        var dataName = nc.Variables.Single(v => v is not ("latitude" or "longitude" or "crs"));
        Assert.Equal([110f, 9.96921e+36f, 9.96921e+36f, 9.96921e+36f, 120f, 130f, 9.96921e+36f, 9.96921e+36f],
            nc.Data[dataName].Select(v => v > 1e30 ? 9.96921e+36f : v));
    }

    private static byte[] RegularGrid(int ni, int nj) => Concat(
        B(6, 0), U32(6367470), B(0), U32(0), B(0), U32(0),
        U32((uint)ni), U32((uint)nj), U32(0), U32(0),
        S32(60_000_000), S32(10_000_000), B(0),
        S32(59_000_000), S32(11_000_000),
        U32(1_000_000), U32(1_000_000), B(0));

    private static byte[] BuildSection(int number, byte[] content) =>
        Concat(U32((uint)(5 + content.Length)), [(byte)number], content);

    private static byte[] Concat(params byte[][] parts)
    {
        using var stream = new MemoryStream();
        foreach (var part in parts)
            stream.Write(part);
        return stream.ToArray();
    }

    private static byte[] B(params int[] values) => values.Select(v => (byte)v).ToArray();

    private static byte[] U16(int value)
    {
        var b = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)value);
        return b;
    }

    private static byte[] S16(int value)
    {
        var b = new byte[2];
        BinaryPrimitives.WriteInt16BigEndian(b, (short)value);
        return b;
    }

    private static byte[] U32(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }

    private static byte[] S32(int value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, value);
        return b;
    }

    private static byte[] U64(ulong value)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(b, value);
        return b;
    }

    private static byte[] Float(float value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, BitConverter.SingleToUInt32Bits(value));
        return b;
    }

    private async Task<byte[]> ConvertAsync(byte[] grib)
    {
        var input = Path.Combine(fx.NewFolder(), "era5.grib");
        File.WriteAllBytes(input, grib);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "nc" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")) + " head=" + Convert.ToHexString(grib[..Math.Min(24, grib.Length)]) + " len=" + grib.Length);
        return await File.ReadAllBytesAsync(job.Outputs.Single());
    }

    /// <summary>Reads the classic CDF-1 header back independently of the writer.</summary>
    private sealed record NcFile(List<string> Dimensions, List<string> Variables, Dictionary<string, float[]> Data,
        Dictionary<string, Dictionary<string, string>> Attributes, Dictionary<string, string> GlobalAttributes)
    {
        public static NcFile Parse(byte[] bytes)
        {
            var pos = 0;
            Assert.Equal("CDF", Encoding.ASCII.GetString(bytes, 0, 3));
            Assert.Equal(1, bytes[3]);
            pos = 8;
            int Int() { var v = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4)); pos += 4; return v; }
            string Name()
            {
                var n = Int();
                var s = Encoding.UTF8.GetString(bytes, pos, n);
                pos += (n + 3) & ~3;
                return s;
            }
            var dimensions = new List<string>();
            Assert.Equal(10, Int());
            var dimCount = Int();
            for (var i = 0; i < dimCount; i++)
            {
                dimensions.Add(Name());
                Int(); // dimension length
            }
            void SkipAttributes(Dictionary<string, string>? into = null)
            {
                Assert.Equal(12, Int());
                var count = Int();
                for (var i = 0; i < count; i++)
                {
                    var name = Name();
                    var type = Int();
                    var len = Int();
                    var text = type == 2 ? Encoding.UTF8.GetString(bytes, pos, len)
                        : type == 5 ? BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos, 4))).ToString(CultureInfo.InvariantCulture)
                        : "";
                    pos += (type == 2 ? (len + 3) & ~3 : len * (type == 6 ? 8 : 4));
                    if (into is not null)
                        into[name] = text;
                }
            }
            var globals = new Dictionary<string, string>();
            SkipAttributes(globals);
            Assert.Equal(11, Int());
            var varCount = Int();
            var variables = new List<string>();
            var begins = new List<int>();
            var types = new List<int>();
            var sizes = new List<int>();
            var attributes = new Dictionary<string, Dictionary<string, string>>();
            for (var i = 0; i < varCount; i++)
            {
                var name = Name();
                variables.Add(name);
                var rank = Int();
                pos += rank * 4;
                var attrs = new Dictionary<string, string>();
                attributes[name] = attrs;
                SkipAttributes(attrs);
                types.Add(Int());
                sizes.Add(Int());
                begins.Add(Int());
            }
            var data = new Dictionary<string, float[]>();
            for (var i = 0; i < varCount; i++)
            {
                if (types[i] == 5)
                {
                    var values = new float[sizes[i] / 4];
                    for (var k = 0; k < values.Length; k++)
                        values[k] = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(begins[i] + k * 4, 4)));
                    data[variables[i]] = values;
                }
                else if (types[i] == 6)
                {
                    var values = new float[sizes[i] / 8];
                    for (var k = 0; k < values.Length; k++)
                        values[k] = (float)BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(begins[i] + k * 8, 8)));
                    data[variables[i]] = values;
                }
            }
            return new NcFile(dimensions, variables, data, attributes, globals);
        }
    }

    [Fact]
    public async Task Simple_packed_era5_temperature_becomes_a_cf_netcdf_grid()
    {
        var nc = NcFile.Parse(await ConvertAsync(Message()));
        Assert.Equal(["latitude", "longitude"], nc.Dimensions);
        Assert.Contains("latitude", nc.Variables);
        Assert.Contains("longitude", nc.Variables);
        Assert.Contains("t_500Pa", nc.Variables);
        Assert.Equal("CF-1.8", nc.GlobalAttributes["Conventions"]);
        Assert.Equal("Temperature", nc.Attributes["t_500Pa"]["long_name"]);
        Assert.Equal("K", nc.Attributes["t_500Pa"]["units"]);
        Assert.Equal("2026-03-01T00:00:00Z", nc.Attributes["t_500Pa"]["GRIB_reference_time"]);
        Assert.Equal("500", nc.Attributes["t_500Pa"]["GRIB_level"]);
        var values = nc.Data["t_500Pa"];
        Assert.Equal(12, values.Length);
        Assert.Equal(250.0f, values[0], 3);
        Assert.Equal(253.0f, values[1], 3);
        Assert.Equal(283.0f, values[11], 3);
        Assert.Equal([60, 59, 58], nc.Data["latitude"].Select(v => (int)v));
        Assert.Equal([10, 11, 12, 13], nc.Data["longitude"].Select(v => (int)v));
    }

    [Fact]
    public async Task Multiple_messages_and_a_bitmap_become_several_variables_with_fill_values()
    {
        var bytes = Concat([
            Message(category: 0, number: 0),
            Message(category: 0, number: 0, level: 850),
        ]);
        var nc = NcFile.Parse(await ConvertAsync(bytes));
        Assert.Contains("t_500Pa", nc.Variables);
        Assert.Contains("t_850Pa", nc.Variables);
        Assert.Equal(12, nc.Data["t_500Pa"].Length);
        Assert.Equal(12, nc.Data["t_850Pa"].Length);

        // A bitmap marks one point missing: its value becomes the NetCDF fill float.
        var bitmap = new byte[2];
        bitmap[0] = 0b10101010; // 4 present of first 8
        bitmap[1] = 0b10100000; // 2 present of last 4
        var withBitmap = Message(packed: Enumerable.Range(0, 6).Select(i => (uint)i).ToArray(), bitmap: bitmap);
        var nc2 = NcFile.Parse(await ConvertAsync(withBitmap));
        var fill = nc2.Data["t_500Pa"][1];
        Assert.True(fill > 1e30);
        Assert.Equal(250.0f, nc2.Data["t_500Pa"][0], 3);
        Assert.Equal(251.0f, nc2.Data["t_500Pa"][2], 3);
    }

    /// <summary>One complex-packed (template 5.2) message with two groups of six points.</summary>
    private static byte[] ComplexMessage()
    {
        var section7 = BuildSection(7, Concat(
            PackBits([0, 10], 8), // group references, octet-aligned
            PackBits([2, 3], 3), // group widths (width base 0), octet-aligned
            Array.Empty<byte>(), // no scaled group lengths (base 6, increment 0, last length 6)
            PackGroups(new uint[] { 0, 1, 2, 3, 0, 1 }, 2, new uint[] { 0, 1, 2, 3, 4, 5 }, 3)));
        var section6 = BuildSection(6, [254]);
        var section5 = BuildSection(5,
        [
            .. U32(12),
            0, 2, // template 5.2
            .. Float(250), .. S16(0), .. S16(0), 8, 0,
            0, // group splitting = general
            0, // missing management = none
            .. U32(0), .. U32(0), // missing substitutes
            .. U32(2), // NG = 2
            0, 3, // width base 0, width bits 3
            .. U32(6), 0, // length base 6, increment 0
            .. U32(6), 0, // last group length 6, scaled length bits 0
        ]);
        var section4 = BuildSection(4, Concat(
            [0, 0, 0, 0, 0, 0, 0, 0, 1],
            [0, 0, 0, 0], U32(0),
            [100, 0], U32(500), [255, 0], U32(0)));
        var section3 = BuildSection(3,
        [
            0, .. U32(12), 0, 0, 0, 0,
            6, 0, .. U32(6367470), 0, .. U32(0), 0, .. U32(0),
            .. U32(4), .. U32(3), .. U32(0), .. U32(0),
            .. S32(60_000_000), .. S32(10_000_000), 0,
            .. S32(58_000_000), .. S32(13_000_000),
            .. U32(1_000_000), .. U32(1_000_000), 0,
        ]);
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat(section1, section3, section4, section5, section6, section7, Encoding.ASCII.GetBytes("7777"));
        var total = (ulong)(16 + body.Length);
        var totalBytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(totalBytes, total);
        return Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, 0, 2], totalBytes, body);
    }

    [Fact]
    public async Task Complex_packing_decodes_group_references_widths_and_lengths()
    {
        var nc = NcFile.Parse(await ConvertAsync(ComplexMessage()));
        Assert.Equal(
            [250, 251, 252, 253, 250, 251, 260, 261, 262, 263, 264, 265],
            nc.Data["t_500Pa"].Select(v => (int)v));
    }

    [Fact]
    public async Task Unsupported_packing_and_grids_are_refused_cleanly() =>
        await AssertUnsupported(SimpleMessageWithTemplate(40)); // JPEG2000

    private async Task AssertUnsupported(byte[] grib)
    {
        var input = Path.Combine(fx.NewFolder(), "unsupported.grib");
        File.WriteAllBytes(input, grib);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "nc" });
        Assert.Equal(JobState.Failed, job.State);
    }

    private static byte[] SimpleMessageWithTemplate(ushort template)
    {
        var bytes = Message();
        var pos = 16;
        while (pos + 5 <= bytes.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos, 4));
            if (bytes[pos + 4] == 5)
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(pos + 9, 2), template);
                break;
            }
            pos += length;
        }
        return bytes;
    }

    private static byte[] SpatialDiffMessage(int order)
    {
        // Scaled integers [5, 8, 14, 23] with R = 270: first and second differences are both 3.
        var descriptors = order == 1 ? new byte[] { 5, 3 } : new byte[] { 5, 8, 3 };
        var section7 = BuildSection(7, Concat(descriptors, [0]));
        var section6 = BuildSection(6, [254]);
        var section5 = BuildSection(5,
        [
            .. U32(4), 0, 3, // template 5.3
            .. Float(270), .. S16(0), .. S16(0), 8, 0,
            1, 0, .. U32(0), .. U32(0),
            .. U32(1), // NG = 1 constant group
            0, 0, .. U32(4), 0, .. U32(4), 0,
            (byte)order, 1, // spatial differencing order, 1 extra descriptor octet
        ]);
        var section4 = BuildSection(4, Concat(
            new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }, new byte[] { 0, 0, 0, 0 }, U32(0), new byte[] { 100, 0 }, U32(500), new byte[] { 255, 0 }, U32(0)));
        var section3 = BuildSection(3,
        [
            0, .. U32(4), 0, 0, 0, 0,
            6, 0, .. U32(6367470), 0, .. U32(0), 0, .. U32(0),
            .. U32(4), .. U32(1), .. U32(0), .. U32(0),
            .. S32(60_000_000), .. S32(10_000_000), 0,
            .. S32(60_000_000), .. S32(13_000_000),
            .. U32(1_000_000), .. U32(1_000_000), 0,
        ]);
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat(section1, section3, section4, section5, section6, section7, Encoding.ASCII.GetBytes("7777"));
        var total = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(total, (ulong)(16 + body.Length));
        return Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, 0, 2], total, body);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Spatial_differencing_decodes_first_and_second_order(int order)
    {
        // Order 1: [5, 8, 11, 14]; order 2: [5, 8, 14, 23]; plus R = 270.
        var expected = order == 1 ? new[] { 275, 278, 281, 284 } : new[] { 275, 278, 284, 293 };
        var nc = NcFile.Parse(await ConvertAsync(SpatialDiffMessage(order)));
        Assert.Equal(expected, nc.Data["t_500Pa"].Select(v => (int)Math.Round(v)));
    }

    [Fact]
    public async Task Ieee_floating_point_packing_decodes_exact_values()
    {
        var packed = new byte[12 * 4];
        for (var i = 0; i < 12; i++)
            BinaryPrimitives.WriteUInt32BigEndian(packed.AsSpan(i * 4, 4),
                BitConverter.SingleToUInt32Bits(250f + i));
        var section7 = BuildSection(7, packed);
        var section6 = BuildSection(6, [254]);
        var section5 = BuildSection(5, [.. U32(12), 0, 4, 1]); // IEEE precision 1 = 32-bit float
        var section4 = BuildSection(4, Concat(
            new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }, new byte[] { 0, 0, 0, 0 }, U32(0), new byte[] { 100, 0 }, U32(500), new byte[] { 255, 0 }, U32(0)));
        var section3 = BuildSection(3,
        [
            0, .. U32(12), 0, 0, 0, 0,
            6, 0, .. U32(6367470), 0, .. U32(0), 0, .. U32(0),
            .. U32(4), .. U32(3), .. U32(0), .. U32(0),
            .. S32(60_000_000), .. S32(10_000_000), 0,
            .. S32(58_000_000), .. S32(13_000_000),
            .. U32(1_000_000), .. U32(1_000_000), 0,
        ]);
        var section1 = BuildSection(1,
        [
            .. U16(98), .. U16(0), 2, 1, 1,
            .. U16(2026), 3, 1, 0, 0, 0, 0, 1,
        ]);
        var body = Concat(section1, section3, section4, section5, section6, section7, Encoding.ASCII.GetBytes("7777"));
        var total = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(total, (ulong)(16 + body.Length));
        var grib = Concat(Encoding.ASCII.GetBytes("GRIB"), [0, 0, 0, 2], total, body);
        var nc = NcFile.Parse(await ConvertAsync(grib));
        Assert.Equal(Enumerable.Range(0, 12).Select(i => 250f + i), nc.Data["t_500Pa"]);
    }

    [Fact]
    public async Task Corrupt_and_unsupported_grib_messages_are_refused_cleanly()
    {
        var valid = Message();
        var cases = new[]
        {
            new byte[] { 1, 2, 3 },
            Encoding.ASCII.GetBytes("NOTGRIB!!!!!!!!!!!!"),
            valid[..^10], // truncated end marker
            valid.Select((b, i) => i == 8 ? (byte)0xff : b).ToArray(), // huge length
        };
        foreach (var data in cases)
        {
            var input = Path.Combine(fx.NewFolder(), "bad.grib");
            File.WriteAllBytes(input, data);
            var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "nc" });
            Assert.Equal(JobState.Failed, job.State);
        }
    }

    [Fact]
    public void Grib_and_netcdf_are_registered_with_the_expected_routes()
    {
        Assert.True(FormatRegistry.IsEmbroidery("grib") == false);
        Assert.Equal(FormatCategory.Data, FormatRegistry.Get("grib").Category);
        Assert.False(FormatRegistry.Get("grib").Writable);
        Assert.True(FormatRegistry.Get("nc").Writable);
        Assert.True(FormatRegistry.Get("nc").Readable);
        var catalog = fx.Catalog;
        Assert.NotNull(catalog.CreatePlanner().Plan("grib", "nc"));
        Assert.NotNull(catalog.CreatePlanner().Plan("nc", "csv"));
        Assert.NotNull(catalog.CreatePlanner().Plan("nc", "xlsx"));
        Assert.NotNull(catalog.CreatePlanner().Plan("nc", "json"));
        Assert.NotNull(catalog.CreatePlanner().Plan("nc", "yaml"));
    }

    [Fact]
    public async Task Written_netcdf_reads_back_to_json_csv_and_xlsx()
    {
        var folder = Directory.CreateTempSubdirectory("filee-nc-readback-");
        try
        {
            var ncPath = Path.Combine(folder.FullName, "era5.nc");
            File.WriteAllBytes(ncPath, await ConvertAsync(Message()));
            var jsonJob = await fx.ConvertAsync([ncPath], new Preset { TargetFormat = "json" });
            Assert.True(jsonJob.State == JobState.Completed, string.Join("; ", jsonJob.Files.Select(f => f.ErrorDetail)));
            using (var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(jsonJob.Outputs.Single(), TestContext.Current.CancellationToken)))
            {
                var root = json.RootElement;
                Assert.Equal("NetCDF-3 classic (CDF-1)", root.GetProperty("format").GetString());
                Assert.Equal("CF-1.8", root.GetProperty("attributes").GetProperty("Conventions").GetString());
                Assert.Equal("K", root.GetProperty("variables").GetProperty("t_500Pa").GetProperty("attributes").GetProperty("units").GetString());
                Assert.Equal(250, root.GetProperty("variables").GetProperty("t_500Pa").GetProperty("data")[0][0].GetDouble());
            }
            var csvJob = await fx.ConvertAsync([ncPath], new Preset { TargetFormat = "csv" });
            Assert.True(csvJob.State == JobState.Completed, string.Join("; ", csvJob.Files.Select(f => f.ErrorDetail)));
            Assert.True(csvJob.Outputs.Count() >= 3);
            Assert.Contains(csvJob.Outputs, path => (Path.GetFileName(path) ?? "").Contains("t_500Pa", StringComparison.OrdinalIgnoreCase));
            var xlsxJob = await fx.ConvertAsync([ncPath], new Preset { TargetFormat = "xlsx" });
            Assert.True(xlsxJob.State == JobState.Completed, string.Join("; ", xlsxJob.Files.Select(f => f.ErrorDetail)));
            using var zip = System.IO.Compression.ZipFile.OpenRead(xlsxJob.Outputs.Single());
            Assert.Contains(zip.Entries, e => e.FullName == "xl/worksheets/sheet1.xml");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
