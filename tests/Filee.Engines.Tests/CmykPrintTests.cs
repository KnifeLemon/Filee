// CMYK JPG and TIFF for print (#1027): an RGB or grey picture is converted through an ICC print profile (built-in,
// installed automatically or an ICC file of one's own) and carries that profile; a picture that already is CMYK keeps
// its ink values and embedded profile; missing, unreadable or non-CMYK profiles and targets that can't hold CMYK are
// refused with a clear reason.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public sealed class CmykPrintTests : IClassFixture<EngineFixture>, IDisposable
{
    private readonly EngineFixture _fx;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "filee-cmyk-tests", Guid.NewGuid().ToString("N")[..8]);

    public CmykPrintTests(EngineFixture fx)
    {
        _fx = fx;
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static MagickImage RgbPicture(string colour = "#E02020", uint width = 32, uint height = 32, IColorProfile? profile = null)
    {
        var image = new MagickImage(new MagickColor(colour), width, height);
        image.SetProfile(profile ?? ColorProfiles.SRGB);
        return image;
    }

    private static ImageOptions Cmyk(string? profile = null) =>
        new() { ColorMode = ImageColorMode.Cmyk, CmykProfile = profile ?? PrinterProfiles.Default, Quality = 95 };

    private static string ProfileName(IMagickImage<byte> image) => image.GetColorProfile()?.Description ?? "";

    private static (byte C, byte M, byte Y, byte K) Ink(IMagickImage<byte> image, int x = 16, int y = 16)
    {
        var colour = image.GetPixels().GetPixel(x, y).ToColor()!;
        return (colour.R, colour.G, colour.B, colour.K);
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    private static void AssertDone(ConversionJob job)
    {
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
    }

    [Fact]
    public async Task Rgb_png_becomes_cmyk_jpg_with_the_built_in_fogra39_profile()
    {
        var input = PathOf("red.png");
        using (var source = RgbPicture())
            source.Write(input, MagickFormat.Png);
        var preset = new Preset
        {
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = PrinterProfiles.Default, Quality = 95 },
        };

        var job = await _fx.ConvertAsync([input], preset);

        AssertDone(job);
        using var result = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal(MagickFormat.Jpeg, result.Format);
        Assert.Equal(ColorSpace.CMYK, result.ColorSpace);
        Assert.Equal(4u, result.ChannelCount);
        var profile = result.GetColorProfile();
        Assert.NotNull(profile);
        Assert.Equal(ColorSpace.CMYK, profile.ColorSpace);
        Assert.Contains("FOGRA39", ProfileName(result), StringComparison.OrdinalIgnoreCase);
        // The sRGB red (#E02020) becomes a red ink: little cyan and black, much magenta and yellow.
        var (c, m, y, k) = Ink(result);
        Assert.True(c < 90 && m > 190 && y > 190 && k < 40, $"CMYK = {c},{m},{y},{k}");
    }

    [Fact]
    public async Task The_jpg_holds_a_real_icc_profile_that_other_programs_can_read()
    {
        var input = PathOf("photo.png");
        using (var source = RgbPicture("#1D9E75", 48, 32))
            source.Write(input, MagickFormat.Png);
        var preset = new Preset
        {
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = PrinterProfiles.Default, Quality = 92 },
        };

        var job = await _fx.ConvertAsync([input], preset);

        AssertDone(job);
        var bytes = File.ReadAllBytes(Assert.Single(job.Outputs));
        // Photoshop-style CMYK JPEG: the Adobe APP14 marker and an ICC_PROFILE APP2 segment follow the SOI marker.
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xD8, bytes[1]);
        Assert.Contains("ICC_PROFILE\0"u8.ToArray(), bytes);
        Assert.Contains("Adobe"u8.ToArray(), bytes);
        using var result = new MagickImage(bytes);
        Assert.Equal(ColorSpace.CMYK, result.ColorSpace);
        Assert.Equal(ColorProfiles.CoatedFOGRA39.ToByteArray(), result.GetColorProfile()!.ToByteArray());
    }

    [Fact]
    public void An_embedded_wide_gamut_profile_is_the_conversion_s_source()
    {
        using var srgb = RgbPicture();
        using var adobe = RgbPicture(profile: ColorProfiles.AdobeRGB1998);
        Assert.NotNull(adobe.GetColorProfile());
        ImageEncoder.ApplyOptions(srgb, Cmyk(), "jpg");
        ImageEncoder.ApplyOptions(adobe, Cmyk(), "jpg");

        Assert.Equal(ColorSpace.CMYK, srgb.ColorSpace);
        Assert.Equal(ColorSpace.CMYK, adobe.ColorSpace);
        Assert.Equal(ColorSpace.CMYK, srgb.GetColorProfile()!.ColorSpace);
        Assert.Equal(ColorSpace.CMYK, adobe.GetColorProfile()!.ColorSpace);
        // The same sRGB numbers read through Adobe RGB convert to different ink: the picture's own profile was used.
        Assert.NotEqual(Ink(srgb), Ink(adobe));
        Assert.Contains("FOGRA39", ProfileName(adobe), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Grey_pictures_become_neutral_cmyk_with_the_profile()
    {
        using var grey = new MagickImage(MagickColors.Gray, 24, 24);
        grey.ColorSpace = ColorSpace.Gray;
        grey.ColorType = ColorType.Grayscale;

        ImageEncoder.ApplyOptions(grey, Cmyk(), "jpg");

        Assert.Equal(ColorSpace.CMYK, grey.ColorSpace);
        Assert.Equal(ColorSpace.CMYK, grey.GetColorProfile()!.ColorSpace);
        var (c, m, y, k) = Ink(grey, 12, 12);
        // Mid grey is printed with black and a grey-balanced mix: magenta and yellow about equal, cyan a little higher.
        Assert.True(Math.Abs(m - y) <= 12 && c >= m - 6 && c <= m + 40, $"CMYK = {c},{m},{y},{k}");
        Assert.True(k > 0 || c > 0, $"CMYK = {c},{m},{y},{k}");
    }

    [Fact]
    public void Transparency_is_flattened_onto_the_background_before_cmyk_conversion()
    {
        using var clear = new MagickImage(MagickColors.Transparent, 24, 24);
        clear.Alpha(AlphaAction.Set);

        ImageEncoder.ApplyOptions(clear, Cmyk(), "jpg");

        Assert.Equal(ColorSpace.CMYK, clear.ColorSpace);
        var (c, m, y, k) = Ink(clear, 12, 12);
        // White paper is no ink at all, not a dark or tinted box from mixing alpha into CMYK channels.
        Assert.True(c <= 4 && m <= 4 && y <= 4 && k <= 4, $"CMYK = {c},{m},{y},{k}");
    }

    [Fact]
    public async Task Existing_cmyk_jpg_keeps_its_ink_values_and_embedded_profile()
    {
        var input = PathOf("already-cmyk.jpg");
        byte[] swop;
        var before = new byte[4];
        using (var source = RgbPicture("#C03020"))
        {
            source.TransformColorSpace(ColorProfiles.SRGB, ColorProfiles.USWebCoatedSWOP);
            source.Quality = 95;
            swop = source.GetColorProfile()!.ToByteArray();
            source.Write(input, MagickFormat.Jpeg);
        }
        using (var readBack = new MagickImage(input))
        {
            var pixel = Ink(readBack);
            before = [pixel.C, pixel.M, pixel.Y, pixel.K];
        }
        var preset = new Preset
        {
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = PrinterProfiles.Fogra39, Quality = 95 },
        };

        var job = await _fx.ConvertAsync([input], preset);

        AssertDone(job);
        using var result = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal(ColorSpace.CMYK, result.ColorSpace);
        // Even though the preset names FOGRA39, the picture's own SWOP inks and profile are kept.
        Assert.Contains("SWOP", ProfileName(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(swop, result.GetColorProfile()!.ToByteArray());
        var (c, m, y, k) = Ink(result);
        Assert.InRange(c, before[0] - 3, before[0] + 3);
        Assert.InRange(m, before[1] - 3, before[1] + 3);
        Assert.InRange(y, before[2] - 3, before[2] + 3);
        Assert.InRange(k, before[3] - 3, before[3] + 3);
    }

    [Fact]
    public void Existing_cmyk_tiff_keeps_its_exact_ink_values_and_profile_when_written_as_tiff()
    {
        using var source = RgbPicture("#20C0E0");
        source.TransformColorSpace(ColorProfiles.SRGB, ColorProfiles.USWebCoatedSWOP);
        var before = Ink(source);
        var profile = source.GetColorProfile()!.ToByteArray();

        ImageEncoder.ApplyOptions(source, Cmyk(PrinterProfiles.Fogra39), "tiff");

        Assert.Equal(ColorSpace.CMYK, source.ColorSpace);
        Assert.Equal(profile, source.GetColorProfile()!.ToByteArray());
        Assert.Equal(before, Ink(source));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Removing_metadata_keeps_or_strips_the_embedded_cmyk_profile_as_chosen(bool keepMetadata, bool keepColorProfile)
    {
        using var source = RgbPicture();
        source.TransformColorSpace(ColorProfiles.SRGB, ColorProfiles.USWebCoatedSWOP);
        var options = Cmyk();
        options.KeepMetadata = keepMetadata;
        options.KeepColorProfile = keepColorProfile;

        ImageEncoder.ApplyOptions(source, options, "jpg");

        Assert.Equal(ColorSpace.CMYK, source.ColorSpace);
        Assert.Equal(keepMetadata || keepColorProfile, source.GetColorProfile() is not null);
    }

    [Fact]
    public void The_swop_choice_and_a_profile_file_of_one_s_own_are_used()
    {
        using var swop = RgbPicture();
        ImageEncoder.ApplyOptions(swop, Cmyk(PrinterProfiles.Swop), "jpg");
        Assert.Contains("SWOP", ProfileName(swop), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ColorProfiles.USWebCoatedSWOP.ToByteArray(), swop.GetColorProfile()!.ToByteArray());

        var file = PathOf("My Print Profile.icc");
        var bytes = ColorProfiles.USWebCoatedSWOP.ToByteArray();
        File.WriteAllBytes(file, bytes);
        Assert.Equal(ProfileFileState.Ok, PrinterProfiles.Inspect(file, out var name));
        Assert.Contains("SWOP", name, StringComparison.OrdinalIgnoreCase);

        using var own = RgbPicture();
        ImageEncoder.ApplyOptions(own, Cmyk(file), "jpg");
        Assert.Equal(ColorSpace.CMYK, own.ColorSpace);
        Assert.Equal(bytes, own.GetColorProfile()!.ToByteArray());
    }

    [Fact]
    public void A_tiff_target_also_holds_cmyk_with_the_profile()
    {
        using var source = RgbPicture("#1D9E75", 40, 24);

        ImageEncoder.ApplyOptions(source, Cmyk(), "tiff");

        Assert.Equal(ColorSpace.CMYK, source.ColorSpace);
        Assert.Contains("FOGRA39", ProfileName(source), StringComparison.OrdinalIgnoreCase);
        var path = PathOf("print.tiff");
        source.Write(path, MagickFormat.Tiff);
        using var back = new MagickImage(path);
        Assert.Equal(ColorSpace.CMYK, back.ColorSpace);
        Assert.Contains("FOGRA39", ProfileName(back), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rgb_mode_leaves_rgb_pictures_rgb_and_cmyk_pictures_cmyk_as_before()
    {
        using var rgb = RgbPicture();
        ImageEncoder.ApplyOptions(rgb, new ImageOptions(), "jpg");
        Assert.Equal(ColorSpace.sRGB, rgb.ColorSpace);

        using var cmyk = RgbPicture();
        cmyk.TransformColorSpace(ColorProfiles.SRGB, ColorProfiles.USWebCoatedSWOP);
        var before = Ink(cmyk);
        ImageEncoder.ApplyOptions(cmyk, new ImageOptions(), "jpg");
        Assert.Equal(ColorSpace.CMYK, cmyk.ColorSpace);
        Assert.Contains("SWOP", ProfileName(cmyk), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Ink(cmyk));
    }

    [Theory]
    [InlineData("missing.icc", "error.cmyk_profile_missing")]
    [InlineData("plain.txt", "error.cmyk_profile_invalid")]
    [InlineData("rgb.icc", "error.cmyk_profile_invalid")]
    [InlineData("broken.icc", "error.cmyk_profile_invalid")]
    public void A_missing_invalid_or_non_cmyk_profile_is_refused_with_a_clear_reason(string file, string errorKey)
    {
        var path = PathOf(file);
        if (file == "plain.txt")
            File.WriteAllText(path, "not a colour profile");
        else if (file == "rgb.icc")
            File.WriteAllBytes(path, ColorProfiles.SRGB.ToByteArray());
        else if (file == "broken.icc")
            File.WriteAllBytes(path, ColorProfiles.CoatedFOGRA39.ToByteArray()[..200]);
        using var source = RgbPicture();

        var refused = Assert.Throws<ConversionRefusedException>(() => ImageEncoder.ApplyOptions(source, Cmyk(path), "jpg"));

        Assert.Equal(errorKey, refused.ErrorKey);
        Assert.Equal(file, refused.Detail);
        Assert.Equal(ColorSpace.sRGB, source.ColorSpace);
    }

    [Theory]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("bmp")]
    public void A_target_that_cannot_hold_cmyk_is_refused_instead_of_written_as_rgb(string target)
    {
        using var source = RgbPicture();

        var refused = Assert.Throws<ConversionRefusedException>(() => ImageEncoder.ApplyOptions(source, Cmyk(), target));

        Assert.Equal("error.cmyk_target", refused.ErrorKey);
        Assert.Equal(target.ToUpperInvariant(), refused.Detail);
        Assert.Equal(ColorSpace.sRGB, source.ColorSpace);
    }

    [Fact]
    public async Task A_job_with_a_missing_profile_fails_the_file_and_writes_nothing()
    {
        var input = PathOf("source.png");
        using (var source = RgbPicture())
            source.Write(input, MagickFormat.Png);
        var missing = PathOf("no-such-profile.icc");
        var preset = new Preset
        {
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = missing },
            Output = { Location = OutputLocation.SameFolder },
        };

        var job = await _fx.ConvertAsync([input], preset);

        var file = job.Files.Single();
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.cmyk_profile_missing", file.ErrorKey);
        Assert.Equal("no-such-profile.icc", file.ErrorDetail);
        Assert.Empty(job.Outputs);
    }
}
