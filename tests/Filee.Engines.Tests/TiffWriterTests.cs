// TiffWriter tests (#155): byte-exact round trips of all 8 sample kinds across 1, 3 and 5 bands (uncompressed, LZW
// and Zip), N-band FillRow fixes (4-band UInt16 and Int16), Photometric MinIsBlack + ExtraSamples (338) checks, and
// baseline tag override rejection.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Presets;
using Filee.Engines.Magick;

namespace Filee.Engines.Tests;

public class TiffWriterTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly TiffTag[] BasicGeoTags =
    [
        TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
        TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -122.0, 38.0, 0.0),
    ];

    private string NewPath(string name) => Path.Combine(fx.NewFolder(), name);

    public static IEnumerable<object[]> AllKindsAndBands()
    {
        TiffSampleKind[] kinds =
        [
            TiffSampleKind.Int8,
            TiffSampleKind.UInt8,
            TiffSampleKind.Int16,
            TiffSampleKind.UInt16,
            TiffSampleKind.Int32,
            TiffSampleKind.UInt32,
            TiffSampleKind.Float32,
            TiffSampleKind.Float64,
        ];
        int[] bandCounts = [1, 3, 5];
        TiffCompression[] compressions = [TiffCompression.None, TiffCompression.Lzw, TiffCompression.Zip];

        foreach (var kind in kinds)
        {
            foreach (var bands in bandCounts)
            {
                foreach (var compression in compressions)
                    yield return [kind, bands, compression];
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllKindsAndBands))]
    internal void Raw_write_round_trips_byte_exact_for_every_kind_band_count_and_compression(
        TiffSampleKind kind,
        int bandCount,
        TiffCompression compression)
    {
        const int width = 7, height = 5;
        var bytesPerSample = TiffWriter.BytesPerSample(kind);
        var planes = MakeDeterministicPlanes(kind, bandCount, width * height);
        var path = NewPath($"rt_{kind}_{bandCount}_{compression}.tiff");

        TiffWriter.Write(path, planes, width, height, kind, compression, 72, BasicGeoTags, TestContext.Current.CancellationToken);

        var read = GeoTiff.TryReadRaw(path, TestContext.Current.CancellationToken);
        Assert.NotNull(read);
        Assert.Equal((width, height, kind, bandCount), (read!.Width, read.Height, read.Kind, read.Bands.Length));
        for (var b = 0; b < bandCount; b++)
            Assert.Equal(planes[b], read.Bands[b]);

        var ifd = ReadIfdEntries(path);
        Assert.Equal((ushort)1, ReadUInt16Tag(ifd[262])); // Photometric = MinIsBlack
        if (bandCount > 1)
        {
            Assert.True(ifd.TryGetValue(338, out var extraSamples));
            Assert.Equal((uint)(bandCount - 1), extraSamples.Count);
            Assert.All(extraSamples.Data, b => Assert.Equal((byte)0, b));
        }
        else
        {
            Assert.False(ifd.ContainsKey(338));
        }

        var expectPredictor = compression != TiffCompression.None && kind is not (TiffSampleKind.Float32 or TiffSampleKind.Float64);
        Assert.Equal(expectPredictor, ifd.ContainsKey(317));
        if (expectPredictor)
            Assert.Equal((ushort)2, ReadUInt16Tag(ifd[317]));
    }

    [Theory]
    [InlineData(TiffCompression.None)]
    [InlineData(TiffCompression.Lzw)]
    [InlineData(TiffCompression.Zip)]
    public void Float_planes_fill_row_handles_four_band_uint16_and_int16(TiffCompression compression)
    {
        const int width = 4, height = 3;
        var ct = TestContext.Current.CancellationToken;

        // 4-band UInt16 exercises more than the old 3-element stackalloc buffer.
        float[][] u16Planes =
        [
            [0, 100, 1000, 65535, 10, 20, 30, 40, 500, 600, 700, 800],
            [65535, 50000, 25000, 0, 111, 222, 333, 444, 900, 800, 700, 600],
            [1234, 2345, 3456, 4567, 5678, 6789, 7890, 8901, 1, 2, 3, 4],
            [42, 42, 65000, 17, 9999, 8888, 7777, 6666, 32768, 32767, 100, 200],
        ];
        var u16Path = NewPath($"fillrow_u16_4b_{compression}.tiff");
        TiffWriter.Write(u16Path, u16Planes, width, height, TiffSampleKind.UInt16, compression, 72, ct, BasicGeoTags);

        var readU16 = GeoTiff.TryReadRaw(u16Path, ct);
        Assert.NotNull(readU16);
        Assert.Equal((TiffSampleKind.UInt16, 4), (readU16!.Kind, readU16.Bands.Length));
        for (var b = 0; b < 4; b++)
        {
            for (var i = 0; i < width * height; i++)
                Assert.Equal((ushort)u16Planes[b][i], BinaryPrimitives.ReadUInt16LittleEndian(readU16.Bands[b].AsSpan(i * 2, 2)));
        }

        // 2-band Int16 exercises the previously missing Int16 case in FillRow.
        float[][] i16Planes =
        [
            [-32768, -1000, -1, 0, 1, 1000, 32767, -500, 250, -12345, 12345, 0],
            [32767, -32768, 42, -42, 100, -100, 0, 999, -999, 7, -7, 1234],
        ];
        var i16Path = NewPath($"fillrow_i16_2b_{compression}.tiff");
        TiffWriter.Write(i16Path, i16Planes, width, height, TiffSampleKind.Int16, compression, 72, ct, BasicGeoTags);

        var readI16 = GeoTiff.TryReadRaw(i16Path, ct);
        Assert.NotNull(readI16);
        Assert.Equal((TiffSampleKind.Int16, 2), (readI16!.Kind, readI16.Bands.Length));
        for (var b = 0; b < 2; b++)
        {
            for (var i = 0; i < width * height; i++)
                Assert.Equal((short)i16Planes[b][i], BinaryPrimitives.ReadInt16LittleEndian(readI16.Bands[b].AsSpan(i * 2, 2)));
        }
    }

    [Theory]
    [InlineData((ushort)256)] // ImageWidth
    [InlineData((ushort)258)] // BitsPerSample
    [InlineData((ushort)262)] // PhotometricInterpretation
    [InlineData((ushort)338)] // ExtraSamples
    [InlineData((ushort)339)] // SampleFormat
    public void Extra_tag_overriding_a_baseline_tag_throws_argument_exception(ushort baselineTag)
    {
        var path = NewPath($"bad_tag_{baselineTag}.tiff");
        byte[][] planes = [[1, 2, 3, 4]];
        TiffTag[] badTags = [TiffTag.UInt16s(baselineTag, 1)];

        Assert.Throws<ArgumentException>(() =>
            TiffWriter.Write(path, planes, 2, 2, TiffSampleKind.UInt8, TiffCompression.None, 72, badTags, TestContext.Current.CancellationToken));
    }

    private static byte[][] MakeDeterministicPlanes(TiffSampleKind kind, int bands, int pixels)
    {
        var bytesPerSample = TiffWriter.BytesPerSample(kind);
        var planes = new byte[bands][];
        for (var b = 0; b < bands; b++)
        {
            var plane = planes[b] = new byte[pixels * bytesPerSample];
            for (var i = 0; i < pixels; i++)
            {
                var offset = i * bytesPerSample;
                var n = (b + 1) * 31 + i * 7;
                switch (kind)
                {
                    case TiffSampleKind.UInt8:
                        plane[offset] = (byte)(n & 0xFF);
                        break;
                    case TiffSampleKind.Int8:
                        plane[offset] = unchecked((byte)(sbyte)((n % 255) - 128));
                        break;
                    case TiffSampleKind.UInt16:
                        BinaryPrimitives.WriteUInt16LittleEndian(plane.AsSpan(offset, 2), (ushort)((n * 257) & 0xFFFF));
                        break;
                    case TiffSampleKind.Int16:
                        BinaryPrimitives.WriteInt16LittleEndian(plane.AsSpan(offset, 2), (short)(i == 0 ? short.MinValue : ((n * 193) % 60000) - 30000));
                        break;
                    case TiffSampleKind.UInt32:
                        BinaryPrimitives.WriteUInt32LittleEndian(plane.AsSpan(offset, 4), (uint)((ulong)n * 2654435761UL));
                        break;
                    case TiffSampleKind.Int32:
                        BinaryPrimitives.WriteInt32LittleEndian(plane.AsSpan(offset, 4), i == 0 ? int.MinValue : unchecked(n * 1103515245 - 123456789));
                        break;
                    case TiffSampleKind.Float32:
                        var f = i == 0 ? float.NaN : i == 1 ? -0.0f : (float)(Math.Sin(n) * 1000.0 + b * 10.5);
                        BinaryPrimitives.WriteSingleLittleEndian(plane.AsSpan(offset, 4), f);
                        break;
                    case TiffSampleKind.Float64:
                        var d = i == 0 ? double.NaN : i == 1 ? -1.2345678901234567e-12 : Math.Cos(n) * 1e9 + b * 0.1234567890123;
                        BinaryPrimitives.WriteDoubleLittleEndian(plane.AsSpan(offset, 8), d);
                        break;
                }
            }
        }
        return planes;
    }

    private static Dictionary<ushort, (ushort Type, uint Count, byte[] Data)> ReadIfdEntries(string path)
    {
        var file = File.ReadAllBytes(path);
        Assert.Equal("II*\0", Encoding.ASCII.GetString(file, 0, 4));
        var ifd = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4, 4));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd, 2));
        var result = new Dictionary<ushort, (ushort, uint, byte[])>(count);
        var prevTag = -1;
        for (var i = 0; i < count; i++)
        {
            var entry = file.AsSpan(ifd + 2 + i * 12, 12);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            Assert.True(tag > prevTag, $"IFD tags must be strictly ascending: {tag} after {prevTag}");
            prevTag = tag;
            var type = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
            var elemCount = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            var unitSize = type switch { 1 or 2 => 1, 3 => 2, 4 => 4, 5 or 12 => 8, _ => 1 };
            var byteCount = (int)(elemCount * unitSize);
            var data = byteCount <= 4
                ? entry.Slice(8, byteCount).ToArray()
                : file.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), byteCount).ToArray();
            result[tag] = (type, elemCount, data);
        }
        return result;
    }

    private static ushort ReadUInt16Tag((ushort Type, uint Count, byte[] Data) entry) =>
        BinaryPrimitives.ReadUInt16LittleEndian(entry.Data);
}
