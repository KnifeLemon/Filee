using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;
using ImageMagick.Formats;

namespace Filee.Engines.Tests;

/// <summary>
/// Reading a camera RAW with a preset's Camera RAW settings (#1551): what LibRaw is told, which conversions are
/// developed, and the camera's JPEG.
/// </summary>
public sealed class RawDevelopReadTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static Preset Preset(string target = "png", RawDevelopOptions? raw = null) =>
        new() { TargetFormat = target, Image = new ImageOptions { Raw = raw } };

    private string Dng(int width = 60, int height = 40)
    {
        var path = Path.Combine(fx.NewFolder(), "shot.dng");
        File.WriteAllBytes(path, GraphicsBuilders.LinearDng(width, height, 1));
        return path;
    }

    private static byte[] ReadRgb(string path, string format, Preset preset)
    {
        using var images = ImageReader.Read(path, format, preset);
        return images[0].GetPixels().ToByteArray(PixelMapping.RGB)!;
    }

    [Theory]
    [InlineData(RawWhiteBalance.AsShot, "true", "false")]
    [InlineData(RawWhiteBalance.Auto, "false", "true")]
    public void LibRaw_is_told_the_white_balance(RawWhiteBalance balance, string camera, string auto)
    {
        var settings = ImageReader.Settings("raw", Preset(raw: new RawDevelopOptions { WhiteBalance = balance }));
        Assert.Equal(camera, settings.GetDefine(MagickFormat.Dng, "use-camera-wb"));
        Assert.Equal(auto, settings.GetDefine(MagickFormat.Dng, "use-auto-wb"));
    }

    [Theory]
    [InlineData(RawDemosaic.Linear, "0")]
    [InlineData(RawDemosaic.Vng, "1")]
    [InlineData(RawDemosaic.Ppg, "2")]
    [InlineData(RawDemosaic.Ahd, "3")]
    [InlineData(RawDemosaic.Dcb, "4")]
    [InlineData(RawDemosaic.ModifiedAhd, "12")]
    [InlineData(RawDemosaic.Dht, "11")]
    public void LibRaw_is_told_the_demosaicing(RawDemosaic demosaic, string quality)
    {
        // LibRaw's user_qual numbers (libraw_types.h): 0 linear, 1 VNG, 2 PPG, 3 AHD, 4 DCB, 11 DHT, 12 modified AHD
        // (AAHD).
        var settings = ImageReader.Settings("raw", Preset(raw: new RawDevelopOptions { Demosaic = demosaic }));
        Assert.Equal(quality, settings.GetDefine(MagickFormat.Dng, "interpolation-quality"));
    }

    [Fact]
    public void A_preset_without_settings_decodes_as_before()
    {
        var settings = ImageReader.Settings("raw", Preset());
        Assert.Equal(("true", "false", "3"), (settings.GetDefine(MagickFormat.Dng, "use-camera-wb"),
            settings.GetDefine(MagickFormat.Dng, "use-auto-wb"), settings.GetDefine(MagickFormat.Dng, "interpolation-quality")));
    }

    [Fact]
    public void A_preset_without_settings_reads_the_pixels_main_read()
    {
        // As before #1551: LibRaw with the camera's white balance, sRGB and AHD, its BT.709 curve turned into sRGB.
        var dng = Dng();
        using var before = new MagickImageCollection();
        var settings = new MagickReadSettings { Format = MagickFormat.Dng };
        settings.SetDefines(new DngReadDefines
        {
            UseCameraWhiteBalance = true,
            UseAutoWhiteBalance = false,
            OutputColor = DngOutputColor.SRGB,
            InterpolationQuality = DngInterpolation.Ahd,
            DisableAutoBrightness = false,
        });
        before.Read(dng, settings);
        RawTone.ToSrgb(before);
        Assert.Equal(before[0].GetPixels().ToByteArray(PixelMapping.RGB)!, ReadRgb(dng, "raw", Preset()));
    }

    [Theory]
    [InlineData(200, 0, 20)] // a dark frame (#1890): noise of 0.3 % of the sensor's range stays nearly black
    [InlineData(2000, 100, 255)] // a flat picture five stops too dark is brightened as before
    public void A_dark_frame_stays_dark_and_a_dark_photo_is_brightened(int brightest, int from, int to)
    {
        var path = Path.Combine(fx.NewFolder(), "dark.dng");
        File.WriteAllBytes(path, GraphicsBuilders.NoiseDng(60, 40, brightest));
        Assert.InRange(ReadRgb(path, "raw", Preset()).Average(v => (double)v), from, to);
    }

    private string BayerDng()
    {
        var path = Path.Combine(fx.NewFolder(), "sensor.dng");
        File.WriteAllBytes(path, GraphicsBuilders.BayerDng(48, 32));
        return path;
    }

    [Fact]
    public void A_conversion_reads_the_RAW_with_the_white_balance_chosen()
    {
        // The warm scene stays warm as shot; auto white balance takes the cast out.
        var dng = BayerDng();
        var shot = Mean(ReadRgb(dng, "raw", Preset(raw: new RawDevelopOptions { WhiteBalance = RawWhiteBalance.AsShot })));
        var auto = Mean(ReadRgb(dng, "raw", Preset(raw: new RawDevelopOptions { WhiteBalance = RawWhiteBalance.Auto })));
        Assert.True(shot.R - shot.B > auto.R - auto.B + 20, $"as shot {shot}, auto {auto}");
    }

    [Fact]
    public void A_conversion_reads_the_RAW_with_the_demosaicing_chosen()
    {
        var dng = BayerDng();
        Assert.NotEqual(ReadRgb(dng, "raw", Preset(raw: new RawDevelopOptions { Demosaic = RawDemosaic.Ahd })),
            ReadRgb(dng, "raw", Preset(raw: new RawDevelopOptions { Demosaic = RawDemosaic.Linear })));
    }

    [Fact]
    public void Neutral_settings_read_the_same_pixels_as_none()
    {
        var dng = Dng();
        var asking = Preset(raw: new RawDevelopOptions());
        asking.Image.AdjustEachRaw = true;
        Assert.Equal(ReadRgb(dng, "raw", Preset()), ReadRgb(dng, "raw", asking));
    }

    /// <summary>
    /// Cancelling a conversion reaches the Camera RAW settings: a cancelled read with noise reduction stops instead of
    /// developing the picture (KnifeLemon's review of #2069).
    /// </summary>
    [Fact]
    public void A_cancelled_read_with_settings_stops()
    {
        var dng = Dng();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ImageReader.Read(dng, "raw", Preset("jpg", new RawDevelopOptions { NoiseReduction = 50 }), cancel.Token).Dispose());
    }

    [Fact]
    public void A_picture_preset_develops_the_RAW()
    {
        var dng = Dng();
        var plain = ReadRgb(dng, "raw", Preset("jpg"));
        var brighter = ReadRgb(dng, "raw", Preset("jpg", new RawDevelopOptions { Exposure = 1 }));
        Assert.True(brighter.Average(v => (double)v) > plain.Average(v => (double)v) + 10);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("mp4")]
    [InlineData("svg")]
    public void Other_targets_decode_the_RAW_as_before(string target)
    {
        var dng = Dng();
        Assert.Equal(ReadRgb(dng, "raw", Preset(target)), ReadRgb(dng, "raw", Preset(target, new RawDevelopOptions { Exposure = 1 })));
    }

    [Fact]
    public void Other_pictures_are_not_developed()
    {
        var path = Path.Combine(fx.NewFolder(), "photo.png");
        using (var image = new MagickImage(new MagickColor(100, 120, 140), 8, 8))
            image.Write(path, MagickFormat.Png);
        Assert.Equal(ReadRgb(path, "png", Preset("jpg")), ReadRgb(path, "png", Preset("jpg", new RawDevelopOptions { Exposure = 1 })));
    }

    /// <summary>
    /// A RAW is developed whichever engine writes the picture: ImageMagick (PNG, TIFF), the ICNS writer and the HEIC
    /// writer read it each at its own call site.
    /// </summary>
    [Theory]
    [InlineData("png")]
    [InlineData("tiff")]
    [InlineData("icns")]
    [InlineData("heic")]
    public async Task A_RAW_converted_to_a_picture_is_developed(string target)
    {
        if (target == "heic" && Media.FfmpegConverter.Locate() is null)
            Assert.Skip("No FFmpeg on this computer.");
        var dng = Dng();
        async Task<double> Mean(RawDevelopOptions? raw)
        {
            var job = await fx.ConvertAsync([dng], Preset(target, raw));
            Assert.Equal(Core.Conversion.JobState.Completed, job.State);
            var output = job.Outputs.Single();
            if (target == "icns") // which ImageMagick isn't allowed to open: converted back as Filee does
                output = (await fx.ConvertAsync([output], Preset("png"))).Outputs.Single();
            using var pictures = new MagickImageCollection(output);
            return pictures[0].GetPixels().ToByteArray(PixelMapping.RGB)!.Average(v => (double)v);
        }
        Assert.True(await Mean(new RawDevelopOptions { Exposure = -1 }) < await Mean(null) - 10);
    }

    [Fact]
    public async Task RAWs_merged_into_one_picture_are_developed()
    {
        var folder = fx.NewFolder();
        string[] raws = [Path.Combine(folder, "1.dng"), Path.Combine(folder, "2.dng")];
        foreach (var raw in raws)
            File.WriteAllBytes(raw, GraphicsBuilders.LinearDng(60, 40, 1));
        async Task<double> Mean(RawDevelopOptions? raw)
        {
            var preset = Preset("png", raw);
            preset.Image.JoinIntoOne = true;
            preset.Output.FileNamePattern = raw is null ? "{name}_plain" : "{name}_developed";
            var job = await fx.ConvertAsync(raws, preset);
            Assert.Equal(Core.Conversion.JobState.Completed, job.State);
            using var merged = new MagickImage(Assert.Single(job.Outputs));
            return merged.GetPixels().ToByteArray(PixelMapping.RGB)!.Average(v => (double)v);
        }
        Assert.True(await Mean(new RawDevelopOptions { Exposure = -1 }) < await Mean(null) - 10);
    }

    private static byte[] Jpeg(int width, int height, MagickColor colour)
    {
        using var image = new MagickImage(colour, (uint)width, (uint)height);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>
    /// A camera DNG (red left, blue right) whose embedded JPEG is green, <paramref name="jpeg"/> by size.
    /// </summary>
    private string CameraDng(int width, int height, byte[] jpeg, ushort orientation = 1)
    {
        var path = Path.Combine(fx.NewFolder(), "camera.dng");
        File.WriteAllBytes(path, GraphicsBuilders.CameraDng(width, height, orientation, jpeg));
        return path;
    }

    private static Preset CameraJpeg(RawDevelopOptions? more = null)
    {
        var raw = more ?? new RawDevelopOptions();
        raw.Picture = RawPicture.CameraJpeg;
        return Preset("jpg", raw);
    }

    private static (double R, double G, double B) Mean(byte[] rgb) =>
        (Enumerable.Range(0, rgb.Length / 3).Average(i => (double)rgb[i * 3]),
         Enumerable.Range(0, rgb.Length / 3).Average(i => (double)rgb[i * 3 + 1]),
         Enumerable.Range(0, rgb.Length / 3).Average(i => (double)rgb[i * 3 + 2]));

    [Theory]
    [InlineData(120, 80)]
    [InlineData(116, 77)] // a few pixels short, as cameras write it (6048 of a NEF's 6064)
    public void The_camera_JPEG_is_used_when_it_is_the_picture_s_size(int width, int height)
    {
        var dng = CameraDng(120, 80, Jpeg(width, height, MagickColors.Lime));
        using var images = ImageReader.Read(dng, "raw", CameraJpeg(), TestContext.Current.CancellationToken);
        Assert.Single(images);
        Assert.Equal(((uint)width, (uint)height), (images[0].Width, images[0].Height));
        var (r, g, b) = Mean(images[0].GetPixels().ToByteArray(PixelMapping.RGB)!);
        Assert.True(g > 200 && r < 50 && b < 50, $"{r:F0} {g:F0} {b:F0}");
    }

    [Fact]
    public void The_camera_JPEG_is_not_developed_further()
    {
        // The camera's look is the point: no tone fix for LibRaw's curve, and the sliders (hidden for it) don't apply.
        // A grey JPEG wouldn't do: LibRaw finds no thumbnail in a one-channel JPEG, so the RAW would be decoded.
        var dng = CameraDng(120, 80, Jpeg(120, 80, new MagickColor(90, 100, 110)));
        var plain = ReadRgb(dng, "raw", CameraJpeg());
        var withSliders = ReadRgb(dng, "raw", CameraJpeg(new RawDevelopOptions { Exposure = 2, Saturation = 50 }));
        Assert.Equal(plain, withSliders);
        Assert.InRange(Mean(plain).G, 97, 103);
    }

    [Theory]
    [InlineData(60, 40)] // half the size
    [InlineData(100, 66)] // a sixth smaller
    public void A_noticeably_smaller_camera_JPEG_decodes_the_RAW_instead(int width, int height)
    {
        var dng = CameraDng(120, 80, Jpeg(width, height, MagickColors.Lime));
        using var images = ImageReader.Read(dng, "raw", CameraJpeg(), TestContext.Current.CancellationToken);
        Assert.Equal((120u, 80u), (images[0].Width, images[0].Height));
        var (r, g, b) = Mean(images[0].GetPixels().ToByteArray(PixelMapping.RGB)!);
        Assert.True(r > g && b > g, $"the RAW's red and blue: {r:F0} {g:F0} {b:F0}");
    }

    /// <summary>
    /// A conversion says so when the camera's JPEG isn't there to use, and the RAW data was developed instead; not when
    /// it was used, nor when the preset develops the RAW anyway.
    /// </summary>
    [Fact]
    public async Task A_conversion_says_when_the_RAW_had_no_camera_JPEG_to_use()
    {
        async Task<List<string>> Notices(byte[] thumbnail, Preset preset)
        {
            var notices = new List<string>();
            using var images = await Metadata.RawExif.ReadImagesAsync(CameraDng(120, 80, thumbnail), "raw", "jpg", preset, () => null,
                null, notices.Add, TestContext.Current.CancellationToken);
            return notices;
        }

        Assert.Equal(["notice.raw_camera_jpeg_missing"], await Notices(Jpeg(60, 40, MagickColors.Lime), CameraJpeg()));
        Assert.Empty(await Notices(Jpeg(120, 80, MagickColors.Lime), CameraJpeg()));
        Assert.Empty(await Notices(Jpeg(60, 40, MagickColors.Lime), new Preset { TargetFormat = "jpg" }));
    }

    /// <summary>
    /// The notice reaches the conversion whichever engine writes the picture: ImageMagick's (JPG) and the ICNS writer,
    /// which reads the RAW at its own call site.
    /// </summary>
    [Theory]
    [InlineData("jpg")]
    [InlineData("icns")]
    public async Task A_conversion_without_the_camera_JPEG_says_so(string target)
    {
        var preset = CameraJpeg();
        preset.TargetFormat = target;
        var job = await fx.ConvertAsync([CameraDng(120, 80, Jpeg(60, 40, MagickColors.Lime))], preset);
        Assert.Equal(Core.Conversion.JobState.Completed, job.State);
        Assert.Equal("notice.raw_camera_jpeg_missing", job.Files.Single().NoticeKey);
    }

    [Fact]
    public void A_broken_camera_JPEG_decodes_the_RAW_instead()
    {
        byte[] broken = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
        var dng = CameraDng(120, 80, broken);
        using var images = ImageReader.Read(dng, "raw", CameraJpeg(), TestContext.Current.CancellationToken);
        Assert.Equal((120u, 80u), (images[0].Width, images[0].Height));
    }

    [Fact]
    public void A_RAW_without_a_JPEG_decodes_the_RAW()
    {
        using var images = ImageReader.Read(Dng(120, 80), "raw", CameraJpeg(), TestContext.Current.CancellationToken);
        Assert.Equal((120u, 80u), (images[0].Width, images[0].Height));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(3)]
    public void The_camera_JPEG_turns_as_the_RAW_does(ushort orientation)
    {
        var dng = CameraDng(120, 80, Jpeg(120, 80, MagickColors.Lime), orientation);
        using var developed = ImageReader.Read(dng, "raw", Preset("jpg"), TestContext.Current.CancellationToken);
        using var camera = ImageReader.Read(dng, "raw", CameraJpeg(), TestContext.Current.CancellationToken);
        Assert.Equal(developed[0].Orientation, camera[0].Orientation);
        Assert.NotEqual(ImageMagick.Orientation.Undefined, camera[0].Orientation);
    }

    [Fact]
    public void The_camera_JPEG_keeps_the_RAW_s_XMP()
    {
        var dng = CameraDng(120, 80, Jpeg(120, 80, MagickColors.Lime));
        using var developed = ImageReader.Read(dng, "raw", Preset("jpg"), TestContext.Current.CancellationToken);
        using var camera = ImageReader.Read(dng, "raw", CameraJpeg(), TestContext.Current.CancellationToken);
        var xmp = developed[0].GetXmpProfile();
        Assert.NotNull(xmp);
        Assert.Equal(xmp.ToByteArray(), camera[0].GetXmpProfile()?.ToByteArray());
    }
}
