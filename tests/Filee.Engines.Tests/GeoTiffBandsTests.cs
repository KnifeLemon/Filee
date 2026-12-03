// GeoTIFF raw reading, band splitting and band stacking (#155): TryReadRaw layouts (big-endian, planar, tiled,
// LZW + predictor, geo tag preservation, GDAL_METADATA 42112 dropping, tag size caps), Split (subfolder outputs,
// exact samples/tags, refusals, overwrite safety, cancellation), and Stack (multi-band input ordering, first-file
// tags, every mismatch/cap refusal, nothing written on refusal).

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public class GeoTiffBandsTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly TiffTag[] RichGeoTags =
    [
        TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
        TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -122.0, 38.0, 0.0),
        TiffTag.UInt16s(GeoTiff.GeoKeyDirectoryTag,
            1, 1, 0, 3,
            1024, 0, 1, 2,
            1025, 0, 1, 1,
            2048, 0, 1, 4326),
        TiffTag.Doubles(GeoTiff.GeoDoubleParamsTag, 6378137.0, 298.257223563),
        TiffTag.Ascii(GeoTiff.GeoAsciiParamsTag, "WGS 84|"),
        TiffTag.Ascii(GeoTiff.GdalNoDataTag, "-32768"),
    ];

    private string NewPath(string name) => Path.Combine(fx.NewFolder(), name);

    private static void AssertDone(ConversionJob job) =>
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));

    private static Preset SplitPreset(ConflictPolicy conflict = ConflictPolicy.Rename)
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "geo-split-bands").Clone();
        preset.Output.Conflict = conflict;
        return preset;
    }

    private static Preset StackPreset(ConflictPolicy conflict = ConflictPolicy.Rename)
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "geo-stack-bands").Clone();
        preset.Output.Conflict = conflict;
        return preset;
    }

    private static byte[] Int16Plane(params short[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), values[i]);
        return bytes;
    }

    private static short[] ReadInt16Plane(byte[] bytes)
    {
        var values = new short[bytes.Length / 2];
        for (var i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2, 2));
        return values;
    }

    [Fact]
    public void TryReadRaw_reads_big_endian_planar_tiled_and_drops_gdal_metadata()
    {
        const int width = 6, height = 4, tileW = 4, tileH = 4;
        short[] band0 =
        [
            -32768, 10, 20, 30, 40, 50,
            100, 110, 120, 130, 140, 150,
            200, 210, 220, 230, 240, 250,
            300, 310, 320, 330, 340, 350,
        ];
        short[] band1 =
        [
            -1000, -900, -800, -700, -600, -500,
            -400, -300, -200, -100, 0, 100,
            200, 300, 400, 500, 600, 700,
            800, 900, 1000, 1100, 1200, 1300,
        ];

        // 2 bands × (2 tiles across × 1 tile down) = 4 planar tiles, big-endian, Deflate-compressed.
        var tiles = new List<byte[]>();
        foreach (var band in new[] { band0, band1 })
        {
            for (var tx = 0; tx < 2; tx++)
            {
                var raw = new byte[tileW * tileH * 2];
                for (var r = 0; r < tileH; r++)
                {
                    for (var c = 0; c < tileW; c++)
                    {
                        var x = tx * tileW + c;
                        var val = x < width ? band[r * width + x] : (short)9999; // edge padding
                        BinaryPrimitives.WriteInt16BigEndian(raw.AsSpan((r * tileW + c) * 2, 2), val);
                    }
                }
                tiles.Add(CompressDeflate(raw));
            }
        }

        // Include every preserved geo tag plus GDAL_METADATA (42112), all encoded big-endian.
        var extraTags = new List<(ushort Tag, ushort Type, uint Count, byte[] Data)>
        {
            (33550, 12, 3, EncodeDoublesBE(0.002, 0.002, 0.0)),
            (33922, 12, 6, EncodeDoublesBE(0.0, 0.0, 0.0, 10.0, 50.0, 0.0)),
            (34735, 3, 16, EncodeUInt16sBE(1, 1, 0, 3, 1024, 0, 1, 2, 1025, 0, 1, 1, 2048, 0, 1, 4326)),
            (34736, 12, 2, EncodeDoublesBE(6378137.0, 298.257223563)),
            (34737, 2, 8, Encoding.ASCII.GetBytes("WGS 84|\0")),
            (42112, 2, 36, Encoding.ASCII.GetBytes("<GDALMetadata><Item/></GDALMetadata>\0")),
            (42113, 2, 7, Encoding.ASCII.GetBytes("-32768\0")),
        };

        var path = NewPath("be_planar_tiled.tif");
        File.WriteAllBytes(path, BuildRawTiff(
            bigEndian: true, width, height, samplesPerPixel: 2, bitsPerSample: 16, sampleFormat: 2,
            compression: 8, photometric: 1, planarConfig: 2, predictor: 1, chunks: tiles,
            tiled: true, tileWidth: tileW, tileLength: tileH, extraTags: extraTags));

        var rawRaster = GeoTiff.TryReadRaw(path, TestContext.Current.CancellationToken);
        Assert.NotNull(rawRaster);
        Assert.Equal((width, height, TiffSampleKind.Int16, 2), (rawRaster!.Width, rawRaster.Height, rawRaster.Kind, rawRaster.Bands.Length));
        Assert.Equal(band0, ReadInt16Plane(rawRaster.Bands[0]));
        Assert.Equal(band1, ReadInt16Plane(rawRaster.Bands[1]));

        var byTag = rawRaster.GeoTags.ToDictionary(t => t.Tag);
        Assert.Contains((ushort)33550, byTag.Keys);
        Assert.Contains((ushort)33922, byTag.Keys);
        Assert.Contains((ushort)34735, byTag.Keys);
        Assert.Contains((ushort)34736, byTag.Keys);
        Assert.Contains((ushort)34737, byTag.Keys);
        Assert.Contains((ushort)42113, byTag.Keys);
        Assert.DoesNotContain((ushort)42112, byTag.Keys); // GDAL_METADATA dropped

        // Verify big-endian tags were normalized to little-endian.
        Assert.Equal(0.002, BinaryPrimitives.ReadDoubleLittleEndian(byTag[33550].Value.AsSpan(0, 8)));
        Assert.Equal(4326, BinaryPrimitives.ReadUInt16LittleEndian(byTag[34735].Value.AsSpan(30, 2)));
        Assert.Equal(6378137.0, BinaryPrimitives.ReadDoubleLittleEndian(byTag[34736].Value.AsSpan(0, 8)));
        Assert.Equal("-32768", Encoding.ASCII.GetString(byTag[42113].Value).TrimEnd('\0'));
    }

    [Fact]
    public void TryReadRaw_reads_lzw_with_horizontal_predictor_and_refuses_oversize_geo_ascii_tag()
    {
        var ct = TestContext.Current.CancellationToken;
        var b0 = Int16Plane(-32768, 100, 200, 300, 400, 500);
        var b1 = Int16Plane(5, 10, 15, 20, 25, 30);
        var lzwPath = NewPath("lzw_pred.tif");
        TiffWriter.Write(lzwPath, [b0, b1], 3, 2, TiffSampleKind.Int16, TiffCompression.Lzw, 72, RichGeoTags, ct);

        var read = GeoTiff.TryReadRaw(lzwPath, ct);
        Assert.NotNull(read);
        Assert.Equal(b0, read!.Bands[0]);
        Assert.Equal(b1, read.Bands[1]);

        // Oversize GeoAsciiParams (34737) > 64 KB must be refused with error.document_too_large and numeric detail.
        var hugeAscii = new byte[GeoTiff.MaxGeoTagBytes + 16];
        Array.Fill(hugeAscii, (byte)'A');
        hugeAscii[^1] = 0;
        var badPath = NewPath("huge_geo_ascii.tif");
        File.WriteAllBytes(badPath, BuildRawTiff(
            bigEndian: false, 2, 2, samplesPerPixel: 1, bitsPerSample: 8, sampleFormat: 1,
            compression: 1, photometric: 1, planarConfig: 1, predictor: 1, chunks: [new byte[4]],
            tiled: false, rowsPerStrip: 2,
            extraTags:
            [
                (33550, 12, 3, EncodeDoublesLE(0.001, 0.001, 0.0)),
                (34737, 2, (uint)hugeAscii.Length, hugeAscii),
            ]));

        var ex = Assert.Throws<ConversionRefusedException>(() => GeoTiff.TryReadRaw(badPath, ct));
        Assert.Equal("error.document_too_large", ex.ErrorKey);
        Assert.Equal(hugeAscii.Length.ToString(), ex.Detail);
    }

    [Fact]
    public async Task Split_writes_three_single_band_geotiffs_in_subfolder_with_exact_samples_and_tags()
    {
        var ct = TestContext.Current.CancellationToken;
        var b1 = Int16Plane(-32768, 10, 20, 30);
        var b2 = Int16Plane(100, 200, 300, 400);
        var b3 = Int16Plane(-5, -10, -15, -20);
        var source = NewPath("scene.tif");
        TiffWriter.Write(source, [b1, b2, b3], 2, 2, TiffSampleKind.Int16, TiffCompression.Lzw, 72, RichGeoTags, ct);

        var job = await fx.ConvertAsync([source], SplitPreset());
        AssertDone(job);

        var outputs = job.Outputs.ToList();
        Assert.Equal(3, outputs.Count);
        var expectedDir = Path.Combine(Path.GetDirectoryName(source)!, "scene");
        Assert.Equal(
            ["scene_b1.tiff", "scene_b2.tiff", "scene_b3.tiff"],
            outputs.Select(Path.GetFileName));
        Assert.All(outputs, o => Assert.Equal(expectedDir, Path.GetDirectoryName(o)));

        byte[][] expectedBands = [b1, b2, b3];
        for (var i = 0; i < 3; i++)
        {
            var bandFile = GeoTiff.TryReadRaw(outputs[i], ct);
            Assert.NotNull(bandFile);
            Assert.Equal((2, 2, TiffSampleKind.Int16, 1), (bandFile!.Width, bandFile.Height, bandFile.Kind, bandFile.Bands.Length));
            Assert.Equal(expectedBands[i], bandFile.Bands[0]);
            Assert.Equal(RichGeoTags.Select(t => t.Tag), bandFile.GeoTags.Select(t => t.Tag));
            for (var t = 0; t < RichGeoTags.Length; t++)
                Assert.Equal(RichGeoTags[t].Value, bandFile.GeoTags[t].Value);
        }
    }

    [Fact]
    public async Task Split_refuses_single_band_geotiff_plain_tiff_and_png()
    {
        var ct = TestContext.Current.CancellationToken;
        var oneBand = NewPath("single.tif");
        TiffWriter.Write(oneBand, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, RichGeoTags, ct);
        var oneBandJob = await fx.ConvertAsync([oneBand], SplitPreset());
        Assert.Equal(JobState.Failed, oneBandJob.State);
        var oneFile = Assert.Single(oneBandJob.Files);
        Assert.Equal(("error.raster_needs_several_bands", "1"), (oneFile.ErrorKey, oneFile.ErrorDetail));

        var plainTiff = NewPath("plain.tif");
        TiffWriter.Write(plainTiff, [Int16Plane(1, 2, 3, 4), Int16Plane(5, 6, 7, 8)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, null, ct);
        var plainJob = await fx.ConvertAsync([plainTiff], SplitPreset());
        Assert.Equal(JobState.Failed, plainJob.State);
        Assert.Equal("error.raster_bands_not_geotiff", Assert.Single(plainJob.Files).ErrorKey);

        var png = EngineFixture.MakeImage(fx.NewFolder(), "photo.png", MagickFormat.Png);
        var pngJob = await fx.ConvertAsync([png], SplitPreset());
        Assert.Equal(JobState.Failed, pngJob.State);
        Assert.Equal("error.raster_bands_not_geotiff", Assert.Single(pngJob.Files).ErrorKey);
    }

    [Fact]
    public async Task Split_preserves_existing_b1_on_refusal_under_overwrite_and_leaves_nothing_on_cancel()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = fx.NewFolder();
        var oneBand = Path.Combine(folder, "tile.tif");
        TiffWriter.Write(oneBand, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, RichGeoTags, ct);

        var sub = Directory.CreateDirectory(Path.Combine(folder, "tile")).FullName;
        var existing = Path.Combine(sub, "tile_b1.tiff");
        var sentinel = "keep-this-existing-band"u8.ToArray();
        File.WriteAllBytes(existing, sentinel);

        var job = await fx.ConvertAsync([oneBand], SplitPreset(ConflictPolicy.Overwrite));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.raster_needs_several_bands", Assert.Single(job.Files).ErrorKey);
        Assert.True(File.Exists(existing));
        Assert.Equal(sentinel, File.ReadAllBytes(existing));
        Assert.Empty(Directory.GetFiles(sub, "*.tmp"));

        // Cancellation leaves no output or temp files.
        var cancelDir = fx.NewFolder();
        var multi = Path.Combine(cancelDir, "cancel.tif");
        TiffWriter.Write(multi, [Int16Plane(1, 2, 3, 4), Int16Plane(5, 6, 7, 8)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, RichGeoTags, ct);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var step = new ConversionStep(multi, "tiff", "tiff", SplitPreset(), new TestAllocator(cancelDir, "cancel"), cancelDir);
        Assert.Throws<OperationCanceledException>(() => GeoTiffBands.Split(step, null, cts.Token));
        Assert.Empty(Directory.GetFiles(cancelDir, "*_b*.tiff"));
        Assert.Empty(Directory.GetFiles(cancelDir, "*.tmp"));
    }

    [Fact]
    public async Task Stack_combines_single_and_multi_band_geotiffs_in_order_with_first_file_tags()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = fx.NewFolder();
        var p1 = Int16Plane(1, 2, 3, 4);
        var p2 = Int16Plane(10, 20, 30, 40);
        var p3 = Int16Plane(100, 200, 300, 400);
        var p4 = Int16Plane(-1, -2, -3, -4);

        // First file has RichGeoTags; second has a tiny 1e-11 grid jitter and a different GeoAscii label to verify
        // tolerance and that the first file's tags win.
        TiffTag[] secondTags =
        [
            TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001 + 1e-14, 0.001, 0.0),
            TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -122.0 + 1e-11, 38.0, 0.0),
            TiffTag.Ascii(GeoTiff.GeoAsciiParamsTag, "Other Label|"),
            TiffTag.Ascii(GeoTiff.GdalNoDataTag, "-32768.0"),
        ];

        var f1 = Path.Combine(folder, "first.tif");
        var f2 = Path.Combine(folder, "second.tif");
        var f3 = Path.Combine(folder, "third.tif");
        TiffWriter.Write(f1, [p1], 2, 2, TiffSampleKind.Int16, TiffCompression.Lzw, 72, RichGeoTags, ct);
        TiffWriter.Write(f2, [p2], 2, 2, TiffSampleKind.Int16, TiffCompression.Zip, 72, secondTags, ct);
        TiffWriter.Write(f3, [p3, p4], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, RichGeoTags, ct);

        var job = await fx.ConvertAsync([f1, f2, f3], StackPreset());
        AssertDone(job);

        var output = Assert.Single(job.Outputs);
        Assert.Equal("first_stacked.tiff", Path.GetFileName(output));

        var stacked = GeoTiff.TryReadRaw(output, ct);
        Assert.NotNull(stacked);
        Assert.Equal((2, 2, TiffSampleKind.Int16, 4), (stacked!.Width, stacked.Height, stacked.Kind, stacked.Bands.Length));
        Assert.Equal(p1, stacked.Bands[0]);
        Assert.Equal(p2, stacked.Bands[1]);
        Assert.Equal(p3, stacked.Bands[2]);
        Assert.Equal(p4, stacked.Bands[3]);
        Assert.Equal(RichGeoTags.Select(t => t.Tag), stacked.GeoTags.Select(t => t.Tag));
        for (var t = 0; t < RichGeoTags.Length; t++)
            Assert.Equal(RichGeoTags[t].Value, stacked.GeoTags[t].Value);
    }

    [Fact]
    public async Task Stack_refuses_every_mismatch_and_writes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = fx.NewFolder();

        TiffTag[] baseTags =
        [
            TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
            TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -122.0, 38.0, 0.0),
            TiffTag.Ascii(GeoTiff.GdalNoDataTag, "-9999"),
        ];

        var a = Path.Combine(folder, "a.tif");
        TiffWriter.Write(a, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, baseTags, ct);

        // 1. One input only
        var oneJob = await fx.ConvertAsync([a], StackPreset());
        Assert.Equal(JobState.Failed, oneJob.State);
        Assert.Equal("error.raster_stack_needs_two", Assert.Single(oneJob.Files).ErrorKey);
        Assert.Empty(oneJob.Outputs);

        // 2. Non-GeoTIFF input
        var plain = Path.Combine(folder, "plain.tif");
        TiffWriter.Write(plain, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, null, ct);
        var plainJob = await fx.ConvertAsync([a, plain], StackPreset());
        Assert.Equal(JobState.Failed, plainJob.State);
        Assert.All(plainJob.Files, f => Assert.Equal(("error.raster_bands_not_geotiff", "plain.tif"), (f.ErrorKey, f.ErrorDetail)));

        // 3. Size mismatch
        var big = Path.Combine(folder, "big.tif");
        TiffWriter.Write(big, [Int16Plane(1, 2, 3, 4, 5, 6)], 3, 2, TiffSampleKind.Int16, TiffCompression.None, 72, baseTags, ct);
        var sizeJob = await fx.ConvertAsync([a, big], StackPreset());
        Assert.Equal(JobState.Failed, sizeJob.State);
        Assert.All(sizeJob.Files, f => Assert.Equal(("error.raster_size_mismatch", "2×2 vs 3×2"), (f.ErrorKey, f.ErrorDetail)));

        // 4. Sample kind mismatch (no upcasting)
        var floatFile = Path.Combine(folder, "float.tif");
        TiffWriter.Write(floatFile, [new byte[4 * 4]], 2, 2, TiffSampleKind.Float32, TiffCompression.None, 72, baseTags, ct);
        var typeJob = await fx.ConvertAsync([a, floatFile], StackPreset());
        Assert.Equal(JobState.Failed, typeJob.State);
        Assert.All(typeJob.Files, f => Assert.Equal(("error.raster_type_mismatch", "Int16 vs Float32"), (f.ErrorKey, f.ErrorDetail)));

        // 5. Grid mismatch (different tiepoint, and missing tag)
        TiffTag[] shiftedTags =
        [
            TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
            TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -121.0, 38.0, 0.0),
            TiffTag.Ascii(GeoTiff.GdalNoDataTag, "-9999"),
        ];
        var shifted = Path.Combine(folder, "shifted.tif");
        TiffWriter.Write(shifted, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, shiftedTags, ct);
        var gridJob = await fx.ConvertAsync([a, shifted], StackPreset());
        Assert.Equal(JobState.Failed, gridJob.State);
        Assert.All(gridJob.Files, f => Assert.Equal("error.raster_grid_mismatch", f.ErrorKey));

        TiffTag[] missingTiepoint =
        [
            TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
            TiffTag.Ascii(GeoTiff.GdalNoDataTag, "-9999"),
        ];
        var noTie = Path.Combine(folder, "notie.tif");
        TiffWriter.Write(noTie, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, missingTiepoint, ct);
        var missingGridJob = await fx.ConvertAsync([a, noTie], StackPreset());
        Assert.Equal(JobState.Failed, missingGridJob.State);
        Assert.All(missingGridJob.Files, f => Assert.Equal("error.raster_grid_mismatch", f.ErrorKey));

        // 6. GDAL_NODATA mismatch (different value, and present vs absent)
        TiffTag[] otherNoDataTags =
        [
            TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
            TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -122.0, 38.0, 0.0),
            TiffTag.Ascii(GeoTiff.GdalNoDataTag, "0"),
        ];
        var otherNoData = Path.Combine(folder, "other_nd.tif");
        TiffWriter.Write(otherNoData, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, otherNoDataTags, ct);
        var ndJob = await fx.ConvertAsync([a, otherNoData], StackPreset());
        Assert.Equal(JobState.Failed, ndJob.State);
        Assert.All(ndJob.Files, f => Assert.Equal("error.raster_nodata_mismatch", f.ErrorKey));

        TiffTag[] noNoDataTags =
        [
            TiffTag.Doubles(GeoTiff.ModelPixelScaleTag, 0.001, 0.001, 0.0),
            TiffTag.Doubles(GeoTiff.ModelTiepointTag, 0.0, 0.0, 0.0, -122.0, 38.0, 0.0),
        ];
        var noNd1 = Path.Combine(folder, "nond1.tif");
        var noNd2 = Path.Combine(folder, "nond2.tif");
        TiffWriter.Write(noNd1, [Int16Plane(1, 2, 3, 4)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, noNoDataTags, ct);
        TiffWriter.Write(noNd2, [Int16Plane(5, 6, 7, 8)], 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, noNoDataTags, ct);
        var ndMissingJob = await fx.ConvertAsync([a, noNd1], StackPreset());
        Assert.Equal(JobState.Failed, ndMissingJob.State);
        Assert.All(ndMissingJob.Files, f => Assert.Equal("error.raster_nodata_mismatch", f.ErrorKey));

        // Absent GDAL_NODATA everywhere succeeds.
        var bothNoNdJob = await fx.ConvertAsync([noNd1, noNd2], StackPreset());
        AssertDone(bothNoNdJob);

        // 7. 65 bands in total -> refused
        var bands33 = Enumerable.Range(0, 33).Select(i => Int16Plane((short)i, 1, 2, 3)).ToArray();
        var bands32 = Enumerable.Range(0, 32).Select(i => Int16Plane((short)i, 4, 5, 6)).ToArray();
        var b33 = Path.Combine(folder, "b33.tif");
        var b32 = Path.Combine(folder, "b32.tif");
        TiffWriter.Write(b33, bands33, 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, baseTags, ct);
        TiffWriter.Write(b32, bands32, 2, 2, TiffSampleKind.Int16, TiffCompression.None, 72, baseTags, ct);
        var tooManyJob = await fx.ConvertAsync([b33, b32], StackPreset());
        Assert.Equal(JobState.Failed, tooManyJob.State);
        Assert.All(tooManyJob.Files, f => Assert.Equal(("error.raster_too_many_bands", "65"), (f.ErrorKey, f.ErrorDetail)));

        // Nothing written for any of the refused runs.
        Assert.False(File.Exists(Path.Combine(folder, "a_stacked.tiff")));
        Assert.False(File.Exists(Path.Combine(folder, "b33_stacked.tiff")));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    private sealed class TestAllocator(string folder, string stem) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) =>
            Path.Combine(folder, $"{stem}{suffix}.{extension}");
    }

    private static byte[] CompressDeflate(ReadOnlySpan<byte> data)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return ms.ToArray();
    }

    private static byte[] EncodeUInt16sBE(params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2, 2), values[i]);
        return bytes;
    }

    private static byte[] EncodeDoublesBE(params double[] values)
    {
        var bytes = new byte[values.Length * 8];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteDoubleBigEndian(bytes.AsSpan(i * 8, 8), values[i]);
        return bytes;
    }

    private static byte[] EncodeDoublesLE(params double[] values)
    {
        var bytes = new byte[values.Length * 8];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8, 8), values[i]);
        return bytes;
    }

    private static byte[] BuildRawTiff(
        bool bigEndian,
        int width,
        int height,
        ushort samplesPerPixel,
        ushort bitsPerSample,
        ushort sampleFormat,
        ushort compression,
        ushort photometric,
        ushort planarConfig,
        ushort predictor,
        IReadOnlyList<byte[]> chunks,
        bool tiled,
        int rowsPerStrip = 0,
        int tileWidth = 0,
        int tileLength = 0,
        IReadOnlyList<(ushort Tag, ushort Type, uint Count, byte[] Data)>? extraTags = null)
    {
        byte[] U16(params ushort[] values)
        {
            var bytes = new byte[values.Length * 2];
            for (var i = 0; i < values.Length; i++)
            {
                if (bigEndian)
                    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2, 2), values[i]);
                else
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2, 2), values[i]);
            }
            return bytes;
        }

        byte[] U32(params uint[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (var i = 0; i < values.Length; i++)
            {
                if (bigEndian)
                    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4, 4), values[i]);
                else
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4, 4), values[i]);
            }
            return bytes;
        }

        using var ms = new MemoryStream();
        ms.Write(bigEndian ? "MM"u8 : "II"u8);
        ms.Write(U16(42));
        ms.Write(new byte[4]);

        var offsets = new uint[chunks.Count];
        var counts = new uint[chunks.Count];
        for (var i = 0; i < chunks.Count; i++)
        {
            offsets[i] = (uint)ms.Position;
            counts[i] = (uint)chunks[i].Length;
            ms.Write(chunks[i]);
            if ((ms.Position & 1) != 0)
                ms.WriteByte(0);
        }

        var tags = new List<(ushort Tag, ushort Type, uint Count, byte[] Data)>
        {
            (256, 4, 1, U32((uint)width)),
            (257, 4, 1, U32((uint)height)),
            (258, 3, samplesPerPixel, U16([.. Enumerable.Repeat(bitsPerSample, samplesPerPixel)])),
            (259, 3, 1, U16(compression)),
            (262, 3, 1, U16(photometric)),
            (277, 3, 1, U16(samplesPerPixel)),
            (284, 3, 1, U16(planarConfig)),
            (317, 3, 1, U16(predictor)),
            (339, 3, samplesPerPixel, U16([.. Enumerable.Repeat(sampleFormat, samplesPerPixel)])),
        };
        if (tiled)
        {
            tags.Add((322, 4, 1, U32((uint)tileWidth)));
            tags.Add((323, 4, 1, U32((uint)tileLength)));
            tags.Add((324, 4, (uint)offsets.Length, U32(offsets)));
            tags.Add((325, 4, (uint)counts.Length, U32(counts)));
        }
        else
        {
            tags.Add((273, 4, (uint)offsets.Length, U32(offsets)));
            tags.Add((278, 4, 1, U32((uint)rowsPerStrip)));
            tags.Add((279, 4, (uint)counts.Length, U32(counts)));
        }
        if (extraTags is not null)
            tags.AddRange(extraTags);

        tags.Sort((a, b) => a.Tag.CompareTo(b.Tag));

        var ifdPos = (uint)ms.Position;
        var extraBase = ifdPos + 2u + (uint)tags.Count * 12u + 4u;
        using var dir = new MemoryStream();
        using var extra = new MemoryStream();
        dir.Write(U16((ushort)tags.Count));
        foreach (var (tag, type, count, data) in tags)
        {
            dir.Write(U16(tag));
            dir.Write(U16(type));
            dir.Write(U32(count));
            if (data.Length <= 4)
            {
                dir.Write(data);
                if (data.Length < 4)
                    dir.Write(new byte[4 - data.Length]);
            }
            else
            {
                dir.Write(U32(extraBase + (uint)extra.Length));
                extra.Write(data);
                if ((extra.Length & 1) != 0)
                    extra.WriteByte(0);
            }
        }
        dir.Write(new byte[4]);
        dir.WriteTo(ms);
        extra.WriteTo(ms);

        var result = ms.ToArray();
        U32(ifdPos).CopyTo(result, 4);
        return result;
    }
}
