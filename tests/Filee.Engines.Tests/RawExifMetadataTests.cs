// Camera RAW → picture keeps the RAW's EXIF (#1545): with "Keep metadata (EXIF)" on, the camera's EXIF (exposure, lens,
// dates, GPS, copyright …) goes into the converted picture, without the maker notes and the embedded previews, and saying
// the picture is upright. Filee reads it itself (CameraExifMetadataTests); a RAW it finds none in goes to ExifTool, and
// without one, or when it fails, the picture converts without it. The class name ends in MetadataTests so CI's Linux job,
// which has ExifTool, runs it; most tests need one on this computer (PATH or FILEE_TEST_EXIFTOOL) to read the output.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Metadata;
using Filee.Engines.Upscale;
using ImageMagick;
using Microsoft.Extensions.Logging;
using static Filee.Engines.Tests.MetadataTests;

namespace Filee.Engines.Tests;

public class RawExifMetadataTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Thumbnail()
    {
        using var image = new MagickImage(MagickColors.Orange, 16, 12);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>A camera DNG (<see cref="GraphicsBuilders.CameraDng"/>) named <paramref name="name"/>.</summary>
    private string CameraRaw(string name = "shot.dng", ushort orientation = 1, string? description = null)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, GraphicsBuilders.CameraDng(60, 40, orientation, Thumbnail(), description));
        return path;
    }

    /// <summary>
    /// <see cref="CameraRaw"/> without the pointer to its EXIF directory (its tag is an unknown one), so Filee finds none
    /// of the camera's fields and asks ExifTool. The picture still reads.
    /// </summary>
    private string RawWithoutExif()
    {
        var path = CameraRaw();
        var bytes = File.ReadAllBytes(path);
        var pointer = bytes.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x69, 0x87, 4, 0, 1, 0, 0, 0]);
        Assert.True(pointer > 0);
        bytes[pointer]++;
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// The engines, ImageMagick and FFmpeg (HEIC) finding ExifTool with <paramref name="locate"/> and logging to
    /// <paramref name="log"/>.
    /// </summary>
    private ConverterCatalog With(Func<string?> locate, HardwareEncodingTests.ListLogger? log = null) =>
        new(fx.Converters.Select(c => c switch
        {
            MagickImageConverter => new MagickImageConverter(log) { LocateExifTool = locate },
            Media.FfmpegConverter => new Media.FfmpegConverter(log) { LocateExifTool = locate },
            _ => c,
        }).ToList());

    /// <summary>Waits until the fake ExifTool has made <paramref name="path"/>, 30 s at most.</summary>
    private static async Task WaitForAsync(string path)
    {
        for (var waited = 0; !File.Exists(path) && waited < 30_000; waited += 50)
            await Task.Delay(50, Token);
        Assert.True(File.Exists(path), "ExifTool never started");
    }

    private static async Task<IReadOnlyList<MetadataField>> FieldsAsync(string exifTool, string path) =>
        await ExifTool.ReadAsync(exifTool, path, Token);

    private static void AssertDone(ConversionJob job) =>
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.State} {f.ErrorKey} {f.ErrorDetail}")));

    /// <summary>The camera's EXIF as <see cref="GraphicsBuilders.CameraDng"/> writes it.</summary>
    private static void AssertCameraExif(IReadOnlyList<MetadataField> fields)
    {
        Assert.Equal("Filee", ValueOf(fields, "IFD0:Make"));
        Assert.Equal("Test", ValueOf(fields, "IFD0:Model"));
        Assert.Equal("Kim Test", ValueOf(fields, "IFD0:Artist"));
        Assert.Equal("CC0", ValueOf(fields, "IFD0:Copyright"));
        Assert.Equal("0.8", ValueOf(fields, "ExifIFD:ExposureTime"));
        Assert.Equal("6.3", ValueOf(fields, "ExifIFD:FNumber"));
        Assert.Equal("100", ValueOf(fields, "ExifIFD:ISO"));
        Assert.Equal("85.0 mm", ValueOf(fields, "ExifIFD:FocalLength"));
        Assert.Equal("Filee 85mm F1.8", ValueOf(fields, "ExifIFD:LensModel"));
        Assert.Equal("2024:05:06 07:08:09", ValueOf(fields, "ExifIFD:DateTimeOriginal"));
        Assert.Equal("45 deg 30' 0.00\"", ValueOf(fields, "GPS:GPSLatitude"));
        Assert.StartsWith("N", ValueOf(fields, "GPS:GPSLatitudeRef"));
        Assert.Equal("73 deg 34' 0.00\"", ValueOf(fields, "GPS:GPSLongitude"));
        Assert.StartsWith("W", ValueOf(fields, "GPS:GPSLongitudeRef"));
        // Never the maker notes or a preview.
        Assert.DoesNotContain(fields, f => f.Tag.StartsWith("MakerNote", StringComparison.Ordinal) || f.Family == "MakerNotes");
        Assert.DoesNotContain(fields, f => f.Group == "IFD1" || f.Tag is "ThumbnailImage" or "PreviewImage" or "JpgFromRaw" or "OtherImage");
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("avif")]
    [InlineData("jxl")]
    public async Task Raw_exif_reaches_the_output(string target)
    {
        var exifTool = ExifToolOrSkip();
        var raw = CameraRaw();

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = target }, With(() => exifTool));

        AssertDone(job);
        var fields = await FieldsAsync(exifTool, job.Outputs.Single());
        AssertCameraExif(fields);
        // The XMP got through before, and still does.
        Assert.Equal("3", ValueOf(fields, "XMP-xmp:Rating"));
        Assert.True(ValueOf(fields, "IFD0:Orientation") is null or "Horizontal (normal)", ValueOf(fields, "IFD0:Orientation"));
        // The picture's own width, not the RAW's.
        Assert.Equal("60", ValueOf(fields, "ExifIFD:ExifImageWidth"));
        AssertSaysThePicturesOwn(fields);
    }

    [Fact]
    public async Task The_camera_JPEG_gets_the_RAW_s_exif_too()
    {
        // "Picture: Camera's JPEG" (#1551): the embedded JPEG carries no metadata of its own; the RAW's is copied.
        var exifTool = ExifToolOrSkip();
        using var jpeg = new MagickImage(MagickColors.Lime, 60, 40);
        var raw = Path.Combine(fx.NewFolder(), "camera.dng");
        File.WriteAllBytes(raw, GraphicsBuilders.CameraDng(60, 40, 1, jpeg.ToByteArray(MagickFormat.Jpeg)));
        var preset = new Preset
        {
            TargetFormat = "jpg",
            Image = new ImageOptions { Raw = new RawDevelopOptions { Picture = RawPicture.CameraJpeg } },
        };

        var job = await fx.ConvertAsync([raw], preset, With(() => exifTool));

        AssertDone(job);
        using (var output = new MagickImage(job.Outputs.Single()))
            Assert.True(output.GetPixels().GetPixel(30, 20).GetChannel(1) > 200, "the camera's green JPEG");
        var fields = await FieldsAsync(exifTool, job.Outputs.Single());
        AssertCameraExif(fields);
        Assert.Equal("3", ValueOf(fields, "XMP-xmp:Rating"));
        Assert.Equal("60", ValueOf(fields, "ExifIFD:ExifImageWidth"));
        AssertSaysThePicturesOwn(fields);
    }

    /// <summary>The colour of the JPEG in <see cref="TaggedCameraRaw"/>, which it holds in Adobe RGB or sRGB.</summary>
    private static readonly MagickColor CameraGreen = MagickColor.FromRgb(60, 160, 60);

    /// <summary>
    /// A camera DNG whose JPEG is <see cref="CameraGreen"/>, with its own colour <paramref name="profile"/> or none,
    /// and the RAW's colour space set to <paramref name="tags"/> by ExifTool.
    /// </summary>
    private async Task<string> TaggedCameraRaw(string exifTool, IColorProfile? profile, params string[] tags)
    {
        using var jpeg = new MagickImage(CameraGreen, 60, 40);
        if (profile is not null)
            jpeg.SetProfile(profile);
        var raw = Path.Combine(fx.NewFolder(), "camera.dng");
        File.WriteAllBytes(raw, GraphicsBuilders.CameraDng(60, 40, 1, jpeg.ToByteArray(MagickFormat.Jpeg)));
        var result = await Infrastructure.ProcessRunner.RunAsync(exifTool, ["-overwrite_original", .. tags, raw],
            TimeSpan.FromMinutes(1), Token);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return raw;
    }

    /// <summary>The camera's JPEG of <paramref name="raw"/>, read as a conversion reads it; its middle pixel.</summary>
    private static (byte R, byte G, byte B, bool HasProfile) CameraJpegPixel(string raw, Func<string?> locate)
    {
        using var images = ImageReader.ReadRaw(raw, new RawDevelopOptions { Picture = RawPicture.CameraJpeg }, Token, locate);
        Assert.True(images[0].Format is MagickFormat.Jpeg or MagickFormat.Jpg, "the camera's JPEG was read");
        var pixel = images[0].GetPixels().GetPixel(30, 20).ToColor()!;
        return (pixel.R, pixel.G, pixel.B, images[0].GetColorProfile() is not null);
    }

    /// <summary><see cref="CameraGreen"/> held in Adobe RGB, as sRGB.</summary>
    private static (byte R, byte G, byte B) AdobeGreenInSrgb()
    {
        using var image = new MagickImage(CameraGreen, 1, 1);
        image.SetProfile(ColorProfiles.AdobeRGB1998);
        image.TransformColorSpace(ColorProfiles.SRGB);
        var pixel = image.GetPixels().GetPixel(0, 0).ToColor()!;
        return (pixel.R, pixel.G, pixel.B);
    }

    private static void AssertNear((byte R, byte G, byte B) expected, (byte R, byte G, byte B, bool) actual) =>
        Assert.True(Math.Abs(expected.R - actual.R) <= 3 && Math.Abs(expected.G - actual.G) <= 3 && Math.Abs(expected.B - actual.B) <= 3,
            $"expected about {expected}, got {actual}");

    /// <summary>
    /// A camera set to Adobe RGB records it in its EXIF (Sony: "Uncalibrated" and the interoperability index R03) or in
    /// its maker notes (Canon, Nikon, Pentax, which ExifTool prints as "Adobe RGB", as it does an EXIF colour space of
    /// 2). Its JPEG holds Adobe RGB values with no profile, and the converted picture says sRGB, so they're turned into
    /// sRGB: measured on a Canon EOS 6D CR2 from raw.pixls.us, whose JPEG came out 18% less colourful without.
    /// </summary>
    [Theory]
    [InlineData("-ExifIFD:ColorSpace#=65535", "-InteropIFD:InteropIndex=R03")]
    [InlineData("-ExifIFD:ColorSpace#=2")]
    // A Canon EOS 6D's: "Uncalibrated" with the sRGB index R98, its maker notes saying Adobe RGB (the XMP stands in).
    [InlineData("-ExifIFD:ColorSpace#=65535", "-InteropIFD:InteropIndex=R98", "-XMP-exif:ColorSpace#=2")]
    // A DNG says what its preview holds, which wins over the camera's own setting.
    [InlineData("-ExifIFD:ColorSpace#=1", "-PreviewColorSpace#=3")]
    public async Task The_camera_JPEG_of_an_Adobe_RGB_shot_is_turned_into_sRGB(params string[] tags)
    {
        var exifTool = ExifToolOrSkip();
        var raw = await TaggedCameraRaw(exifTool, null, tags);

        var pixel = CameraJpegPixel(raw, () => exifTool);

        var srgb = AdobeGreenInSrgb();
        Assert.True(Math.Abs(srgb.R - CameraGreen.R) > 10, "the test colour differs between the two");
        AssertNear(srgb, pixel);
        Assert.False(pixel.HasProfile, "sRGB like a decoded picture, which carries no profile");
    }

    /// <summary>
    /// An sRGB shot's JPEG is used as it is, and so is one whose colour space isn't known to be Adobe RGB
    /// ("Uncalibrated" alone, with the sRGB index R98). An EXIF saying sRGB wins over another field saying Adobe RGB: a
    /// Samsung NX300's maker notes do, and its JPEG measured sRGB (an NX300 SRW from raw.pixls.us); the XMP stands in
    /// for them here. A DNG's preview said to be sRGB is used as it is, as an Adobe-converted DNG of an Adobe RGB shot
    /// can have one.
    /// </summary>
    [Theory]
    [InlineData("-ExifIFD:ColorSpace#=1")]
    [InlineData("-ExifIFD:ColorSpace#=65535", "-InteropIFD:InteropIndex=R98")]
    [InlineData("-ExifIFD:ColorSpace#=1", "-XMP-exif:ColorSpace#=2")]
    [InlineData("-ExifIFD:ColorSpace#=65535", "-InteropIFD:InteropIndex=R03", "-PreviewColorSpace#=2")]
    public async Task The_camera_JPEG_of_an_sRGB_shot_is_used_as_it_is(params string[] tags)
    {
        var exifTool = ExifToolOrSkip();
        var raw = await TaggedCameraRaw(exifTool, null, tags);

        AssertNear((CameraGreen.R, CameraGreen.G, CameraGreen.B), CameraJpegPixel(raw, () => exifTool));
    }

    /// <summary>A read cancelled while ExifTool reads the colour space stops, not going on with the JPEG.</summary>
    [Fact]
    public async Task A_cancelled_camera_JPEG_read_stops()
    {
        var exifTool = ExifToolOrSkip();
        var raw = await TaggedCameraRaw(exifTool, null, "-ExifIFD:ColorSpace#=2");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        Assert.ThrowsAny<OperationCanceledException>(() => ImageReader.ReadRaw(raw,
            new RawDevelopOptions { Picture = RawPicture.CameraJpeg }, cancelled.Token, () => exifTool).Dispose());
    }

    /// <summary>A JPEG with a colour profile of its own says what it holds, so it's kept with it.</summary>
    [Fact]
    public async Task A_camera_JPEG_with_its_own_profile_keeps_it()
    {
        var exifTool = ExifToolOrSkip();
        var raw = await TaggedCameraRaw(exifTool, ColorProfiles.AppleRGB, "-ExifIFD:ColorSpace#=2");

        var pixel = CameraJpegPixel(raw, () => exifTool);

        AssertNear((CameraGreen.R, CameraGreen.G, CameraGreen.B), pixel);
        Assert.True(pixel.HasProfile);
    }

    /// <summary>
    /// Without ExifTool a colour space Filee doesn't read (here only the XMP's) can't be told, so the JPEG is used as it
    /// is (ENGINES.md).
    /// </summary>
    [Fact]
    public async Task Without_ExifTool_the_camera_JPEG_is_used_as_it_is()
    {
        var exifTool = ExifToolOrSkip();
        var raw = await TaggedCameraRaw(exifTool, null, "-ExifIFD:ColorSpace#=65535", "-InteropIFD:InteropIndex=R98", "-XMP-exif:ColorSpace#=2");

        AssertNear((CameraGreen.R, CameraGreen.G, CameraGreen.B), CameraJpegPixel(raw, () => null));
    }

    /// <summary>
    /// The output's resolution and colour space are the decoded picture's, not the RAW's: the picture has no density,
    /// so never 0 dpi (ImageMagick rewrites a copied resolution to its own), and LibRaw decodes to sRGB.
    /// </summary>
    private static void AssertSaysThePicturesOwn(IReadOnlyList<MetadataField> fields)
    {
        Assert.Null(ValueOf(fields, "IFD0:XResolution"));
        Assert.Null(ValueOf(fields, "IFD0:YResolution"));
        Assert.Equal("sRGB", ValueOf(fields, "ExifIFD:ColorSpace"));
        Assert.Null(ValueOf(fields, "ExifIFD:Gamma"));
    }

    [Fact]
    public async Task Raw_exif_of_a_turned_shot_says_upright()
    {
        var exifTool = ExifToolOrSkip();
        // Orientation 6: the camera was turned; the picture is rotated 90° clockwise for display.
        var raw = CameraRaw(orientation: 6);

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = "jpg" }, With(() => exifTool));

        AssertDone(job);
        var output = job.Outputs.Single();
        using (var result = new MagickImage(output))
        {
            Assert.Equal((40u, 60u), (result.Width, result.Height));
            var top = result.GetPixels().GetPixel(20, 10).ToColor()!;
            Assert.True(top.R > top.B + 60, "top should be red: " + top);
        }
        var fields = await FieldsAsync(exifTool, output);
        AssertCameraExif(fields);
        Assert.Equal("Horizontal (normal)", ValueOf(fields, "IFD0:Orientation"));
        Assert.DoesNotContain(fields, f => f.Tag == "Orientation" && f.Value != "Horizontal (normal)");
    }

    [Fact]
    public async Task Raw_exif_is_not_copied_without_keep_metadata()
    {
        var exifTool = ExifToolOrSkip();
        var raw = CameraRaw();
        var asked = 0;

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = "jpg", Image = { KeepMetadata = false } },
            With(() => { asked++; return exifTool; }));

        AssertDone(job);
        var fields = await FieldsAsync(exifTool, job.Outputs.Single());
        Assert.DoesNotContain(fields, f => f.Family is "EXIF" or "XMP" || f.Group == "GPS");
        Assert.Equal(0, asked);
    }

    /// <summary>The file the tests below use reads as a picture; needs no ExifTool.</summary>
    [Fact]
    public async Task Raw_without_exif_converts()
    {
        var job = await fx.ConvertAsync([RawWithoutExif()], new Preset { TargetFormat = "jpg" }, With(() => null));

        AssertDone(job);
        Assert.Null(job.Files.Single().NoticeKey);
    }

    [Fact]
    public async Task Raw_without_exif_and_exiftool_converts_as_before()
    {
        var exifTool = ExifToolOrSkip();
        var raw = RawWithoutExif();

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = "jpg" }, With(() => null));

        AssertDone(job);
        var fields = await FieldsAsync(exifTool, job.Outputs.Single());
        Assert.Null(ValueOf(fields, "ExifIFD:ExposureTime"));
        Assert.Equal("3", ValueOf(fields, "XMP-xmp:Rating"));
        Assert.Null(job.Files.Single().NoticeKey);
    }

    /// <summary>The engines as Filee sets them up copy the EXIF.</summary>
    [Fact]
    public async Task Raw_exif_comes_through_filees_own_engines()
    {
        var exifTool = ExifToolOrSkip();

        var job = await fx.ConvertAsync([CameraRaw()], new Preset { TargetFormat = "jpg" });

        AssertDone(job);
        AssertCameraExif(await FieldsAsync(exifTool, job.Outputs.Single()));
    }

    [Fact]
    public async Task Only_raw_sources_run_exiftool()
    {
        var exifTool = ExifToolOrSkip();
        var png = EngineFixture.MakeImage(fx.NewFolder(), "plain.png", MagickFormat.Png);
        var asked = 0;

        var job = await fx.ConvertAsync([png], new Preset { TargetFormat = "jpg" }, With(() => { asked++; return exifTool; }));

        AssertDone(job);
        Assert.Equal(0, asked);
    }

    /// <summary>
    /// A program in place of ExifTool, a shell script (not on Windows, which runs no scripts this way).
    /// </summary>
    private string FakeExifTool(string body)
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("A shell script stands in for ExifTool.");
        var path = Path.Combine(fx.NewFolder(), "exiftool");
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows()) // for the analyzer: Assert.Skip has thrown on Windows
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("echo 'Error: File format error' >&2; exit 1")]
    // Something that isn't EXIF, short and long. (Output past ExifTool's limits is MetadataTests' ReadAsync tests: the
    // same runner.)
    [InlineData("printf 'NOT-EXIF-AT-ALL'")]
    [InlineData("head -c 200000 /dev/zero")]
    public async Task Raw_exif_failure_leaves_the_conversion_as_before(string script)
    {
        var exifTool = ExifToolOrSkip();
        var raw = RawWithoutExif();
        var fake = script == "missing" ? Path.Combine(fx.NewFolder(), "no-exiftool-here") : FakeExifTool(script);
        var log = new HardwareEncodingTests.ListLogger();
        var before = WorkFolders();

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = "jpg" }, With(() => fake, log));

        AssertDone(job);
        // Told with the file's result, as a lost subtitle track is, and the reason logged.
        Assert.Equal("notice.raw_exif_not_copied", job.Files.Single().NoticeKey);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(raw, StringComparison.Ordinal));
        await AssertNoWorkFolderLeftAsync(before);
        var output = job.Outputs.Single();
        var fields = await FieldsAsync(exifTool, output);
        Assert.Null(ValueOf(fields, "ExifIFD:ExposureTime"));
        Assert.Equal("3", ValueOf(fields, "XMP-xmp:Rating"));
        // What isn't EXIF is never written as EXIF.
        Assert.Equal(-1, File.ReadAllBytes(output).AsSpan().IndexOf("NOT-EXIF"u8));
        Assert.DoesNotContain(fields, f => f.Family == "ExifTool" && f.Tag is "Warning" or "Error");
    }

    [Theory]
    [InlineData("jpg", false)]
    [InlineData("png", true)]
    public async Task Raw_exif_too_large_for_a_jpeg_is_left_out_of_it(string target, bool kept)
    {
        var exifTool = ExifToolOrSkip();
        // A description longer than a JPEG's EXIF segment holds (64 KB): ImageMagick leaves it out of a JPEG whole, as
        // it does a PNG's EXIF of that size, and keeps it in a PNG.
        var raw = CameraRaw(description: new string('x', 70_000));

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = target }, With(() => exifTool));

        AssertDone(job);
        var output = job.Outputs.Single();
        using (var result = new MagickImage(output))
            Assert.Equal((60u, 40u), (result.Width, result.Height));
        var fields = await FieldsAsync(exifTool, output);
        Assert.Equal(kept, ValueOf(fields, "ExifIFD:ExposureTime") == "0.8");
        Assert.Equal("3", ValueOf(fields, "XMP-xmp:Rating"));
        Assert.DoesNotContain(fields, f => f.Family == "ExifTool" && f.Tag is "Warning" or "Error");
    }

    [Fact]
    public async Task Raw_exif_block_says_upright_without_maker_notes_or_previews()
    {
        var exifTool = ExifToolOrSkip();
        // As a Samsung SRW, whose thumbnail ExifTool would move from IFD1's sub-directory into IFD1.
        var raw = CameraRaw("shot.srw", orientation: 6);
        Assert.NotNull(ValueOf(await FieldsAsync(exifTool, raw), "SubIFD:ThumbnailImage"));

        var block = (await ExifTool.ExifBlockAsync(exifTool, raw, Token))!;

        var copy = Path.Combine(fx.NewFolder(), "block.exif");
        await File.WriteAllBytesAsync(copy, block, Token);
        var fields = await FieldsAsync(exifTool, copy);
        AssertCameraExif(fields);
        Assert.Equal("Horizontal (normal)", ValueOf(fields, "IFD0:Orientation"));
        // The values themselves, not ExifTool's rounded print of them (1/1.3 s is printed 0.8).
        var exposure = new ExifProfile([.. "Exif\0\0"u8, .. block]).GetValue(ExifTag.ExposureTime)!.Value;
        Assert.Equal(10.0 / 13, exposure.ToDouble(), 6);
        // The DNG's own make-up (sizes, colour matrices, the pixels' place) is the RAW's, not the picture's.
        Assert.DoesNotContain(fields, f => f.Tag is "DNGVersion" or "ColorMatrix1" or "StripOffsets" or "ImageWidth" or "BitsPerSample");
    }

    /// <summary>
    /// A file whose camera fields aren't EXIF (a Canon CRW, an old Sigma X3F, a Kyocera RAW keep them in their own
    /// format) has none to copy: no block holding only what ExifTool would write itself.
    /// </summary>
    [Fact]
    public async Task A_file_without_exif_has_no_block_to_copy()
    {
        var exifTool = ExifToolOrSkip();
        var path = Path.Combine(fx.NewFolder(), "plain.png");
        using (var image = new MagickImage(MagickColors.Orange, 8, 8))
            await image.WriteAsync(path, MagickFormat.Png, Token);

        Assert.Null(await ExifTool.ExifBlockAsync(exifTool, path, Token));
    }

    /// <summary>
    /// A RAW with camera EXIF but no make or model (as some tools write it) still has its EXIF copied.
    /// </summary>
    [Fact]
    public async Task Raw_exif_without_make_or_model_is_copied()
    {
        var exifTool = ExifToolOrSkip();
        var raw = CameraRaw();
        using (var strip = System.Diagnostics.Process.Start(exifTool, ["-q", "-overwrite_original", "-IFD0:Make=", "-IFD0:Model=", raw])!)
            await strip.WaitForExitAsync(Token);
        Assert.Null(ValueOf(await FieldsAsync(exifTool, raw), "IFD0:Make"));

        var block = await ExifTool.ExifBlockAsync(exifTool, raw, Token);

        Assert.NotNull(block);
        Assert.Equal(10.0 / 13, new ExifProfile([.. "Exif\0\0"u8, .. block]).GetValue(ExifTag.ExposureTime)!.Value.ToDouble(), 6);
    }

    /// <summary>A RAW with no EXIF to copy converts without a notice: nothing was lost.</summary>
    [Fact]
    public async Task Raw_with_no_exif_to_copy_has_no_notice()
    {
        ExifToolOrSkip();
        // What ExifTool says, with exit code 2, when "-if" leaves the file out; read again, the file shows no error.
        var fake = FakeExifTool("if grep -qx -- -if args.txt; then echo '    1 files failed condition'; exit 2; fi");

        var job = await fx.ConvertAsync([RawWithoutExif()], new Preset { TargetFormat = "jpg" }, With(() => fake));

        AssertDone(job);
        Assert.Null(job.Files.Single().NoticeKey);
    }

    /// <summary>
    /// A target that doesn't carry a JPEG's EXIF (TIFF, BMP, …) gets no EXIF from a RAW either: ExifTool isn't run, and
    /// its failing can't say the EXIF wasn't copied.
    /// </summary>
    [Theory]
    [InlineData("tiff")]
    [InlineData("bmp")]
    [InlineData("pdf")]
    [InlineData("svg")]
    [InlineData("ico")]
    [InlineData("icns")]
    [InlineData("gif")]
    [InlineData("jp2")]
    [InlineData("psd")]
    [InlineData("mp4")]
    [InlineData("docx")]
    public async Task Raw_to_a_format_without_exif_runs_no_exiftool(string target)
    {
        if (target == "mp4" && Media.FfmpegConverter.Locate() is null)
            Assert.Skip("No FFmpeg on this computer.");
        var asked = 0;

        var job = await fx.ConvertAsync([CameraRaw()], new Preset { TargetFormat = target },
            With(() => { asked++; return Path.Combine(fx.NewFolder(), "no-exiftool-here"); }));

        AssertDone(job);
        Assert.Equal(0, asked);
        Assert.Null(job.Files.Single().NoticeKey);
    }

    /// <summary>The animated formats ImageMagick writes a JPEG's EXIF into get a RAW's too.</summary>
    [Theory]
    [InlineData("apng")]
    [InlineData("mng")]
    public async Task Raw_exif_reaches_an_animation_format(string target)
    {
        var exifTool = ExifToolOrSkip();

        var job = await fx.ConvertAsync([CameraRaw()], new Preset { TargetFormat = target }, With(() => exifTool));

        AssertDone(job);
        AssertCameraExif(await FieldsAsync(exifTool, job.Outputs.Single()));
    }

    /// <summary>
    /// Pictures that become a video are pictures on the way, not outputs: no ExifTool, and no notice on the video.
    /// </summary>
    [Fact]
    public async Task Raws_made_into_a_video_run_no_exiftool()
    {
        if (Media.FfmpegConverter.Locate() is null)
            Assert.Skip("No FFmpeg on this computer.");
        var asked = 0;
        var preset = new Preset { TargetFormat = "mp4", Media = { Slideshow = true, SlideSeconds = 1 } };

        var job = await fx.ConvertAsync([CameraRaw("one.dng"), CameraRaw("two.dng")], preset,
            With(() => { asked++; return Path.Combine(fx.NewFolder(), "no-exiftool-here"); }));

        AssertDone(job);
        Assert.Equal(0, asked);
        Assert.All(job.Files, f => Assert.Null(f.NoticeKey));
    }

    /// <summary>
    /// A file ExifTool can't read is a failure to copy (the notice), not a file without EXIF, although ExifTool leaves
    /// both out of "-if" the same way.
    /// </summary>
    [Fact]
    public async Task A_raw_exiftool_cannot_read_is_not_taken_for_one_without_exif()
    {
        var exifTool = ExifToolOrSkip();
        var path = Path.Combine(fx.NewFolder(), "garbled.dng");
        File.WriteAllBytes(path, [.. Enumerable.Range(0, 4096).Select(i => (byte)(i * 7919 % 251))]);

        await Assert.ThrowsAsync<IOException>(() => ExifTool.ExifBlockAsync(exifTool, path, Token));
    }

    /// <summary>
    /// A Panasonic RW2 keeps its sensor's colour pattern in IFD0 as a number (4: blue, green / green, red), where an
    /// EXIF CFAPattern is a table: copied as it is, it would be a broken field in the picture.
    /// </summary>
    [Fact]
    public async Task Raw_exif_of_a_panasonic_raw_has_no_broken_field()
    {
        var exifTool = ExifToolOrSkip();
        var raw = Path.Combine(fx.NewFolder(), "shot.rw2");
        File.WriteAllBytes(raw, [
            .. "IIU\0"u8, 8, 0, 0, 0,
            2, 0,
            9, 0, 3, 0, 1, 0, 0, 0, 4, 0, 0, 0, // CFAPattern 4
            0x0f, 1, 2, 0, 10, 0, 0, 0, 38, 0, 0, 0, // Make
            0, 0, 0, 0,
            .. "Panasonic\0"u8]);

        var block = (await ExifTool.ExifBlockAsync(exifTool, raw, Token))!;

        var copy = Path.Combine(fx.NewFolder(), "block.exif");
        await File.WriteAllBytesAsync(copy, block, Token);
        var fields = await FieldsAsync(exifTool, copy);
        Assert.Equal("Panasonic", ValueOf(fields, "IFD0:Make"));
        Assert.Null(ValueOf(fields, "ExifTool:Warning"));
    }

    [Fact]
    public async Task Raw_exif_copy_passes_a_cancel_on()
    {
        ExifToolOrSkip();
        var folder = fx.NewFolder();
        var started = Path.Combine(folder, "started");
        var fake = FakeExifTool($"touch '{started}'; sleep 30");
        using var cancel = new CancellationTokenSource();

        var read = RawExif.ReadAsync(RawWithoutExif(), "raw", "jpg", new ImageOptions(), () => fake, null, null, cancel.Token);
        await WaitForAsync(started);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(20), Token));
    }

    [Fact]
    public async Task Raw_exif_cancel_stops_exiftool()
    {
        ExifToolOrSkip();
        var folder = fx.NewFolder();
        var started = Path.Combine(folder, "started");
        var finished = Path.Combine(folder, "finished");
        // Ends well inside the wait below unless it is stopped.
        var fake = FakeExifTool($"touch '{started}'; sleep 5; touch '{finished}'");
        var raw = RawWithoutExif();
        var before = WorkFolders();

        var catalog = With(() => fake);
        await using var queue = new JobQueue(catalog, null);
        var job = new ConversionJob([raw], new Preset { TargetFormat = "jpg" }, "raw");
        var run = queue.RunAsync(job);
        await WaitForAsync(started);
        var cancelled = DateTime.UtcNow;
        job.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(20), Token);

        Assert.Equal(FileState.Cancelled, job.Files.Single().State);
        Assert.Empty(job.Outputs);
        var wait = cancelled + TimeSpan.FromSeconds(7) - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, Token);
        Assert.False(File.Exists(finished), "ExifTool went on after the cancel");
        await AssertNoWorkFolderLeftAsync(before);
    }

    [Fact]
    public async Task Raw_exif_stops_with_a_raw_that_cannot_be_read()
    {
        ExifToolOrSkip();
        var folder = fx.NewFolder();
        var finished = Path.Combine(folder, "finished");
        // Slow enough that the picture's read has failed before it would end.
        var fake = FakeExifTool($"sleep 5; touch '{finished}'");
        var raw = Path.Combine(folder, "broken.dng");
        File.WriteAllBytes(raw, [.. "II*\0"u8, .. new byte[200]]);
        var before = WorkFolders();

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = "jpg" }, With(() => fake));

        Assert.Equal(FileState.Failed, job.Files.Single().State);
        await Task.Delay(TimeSpan.FromSeconds(6), Token);
        Assert.False(File.Exists(finished), "ExifTool went on after the picture couldn't be read");
        await AssertNoWorkFolderLeftAsync(before);
    }

    /// <summary>
    /// ExifTool's work folders for RAW EXIF in the temporary folder: this test run's, not those of another run at once.
    /// </summary>
    private static HashSet<string> WorkFolders() =>
        [.. Directory.EnumerateDirectories(Path.GetTempPath(), ExifTool.ExifBlockWorkPrefix + "*")];

    /// <summary>
    /// No work folder made since <paramref name="before"/> is left. Another test converting a RAW at the same time
    /// (with Filee's own ExifTool) has its own for a moment, so a new one fails only if it is still there 10 s on.
    /// </summary>
    private static async Task AssertNoWorkFolderLeftAsync(HashSet<string> before)
    {
        var left = WorkFolders().Except(before).ToList();
        for (var waited = 0; left.Count > 0 && waited < 10_000; waited += 100)
        {
            await Task.Delay(100, Token);
            left = [.. left.Where(Directory.Exists)];
        }
        Assert.Empty(left);
    }

    [Theory]
    // ExifTool expands %f and %e in the file it copies from. (Not %d: ImageMagick numbers frames with it when it
    // writes the output.)
    [InlineData("100%f %e.dng")]
    [InlineData("-x.dng")]
    [InlineData("café 写真 صورة 📷.dng")]
    [InlineData("two  spaces .dng")]
    public async Task Raw_exif_reads_any_file_name(string name)
    {
        var exifTool = ExifToolOrSkip();
        var raw = CameraRaw(name);
        var before = WorkFolders();

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = "jpg" }, With(() => exifTool));

        AssertDone(job);
        AssertCameraExif(await FieldsAsync(exifTool, job.Outputs.Single()));
        // Filee read that one; ExifTool, asked for others, takes the name too.
        Assert.NotNull(await ExifTool.ExifBlockAsync(exifTool, raw, Token));
        await AssertNoWorkFolderLeftAsync(before);
    }

    [Fact]
    public async Task Raw_exif_counts_in_the_size_limit()
    {
        var exifTool = ExifToolOrSkip();
        var path = Path.Combine(fx.NewFolder(), "big.dng");
        File.WriteAllBytes(path, GraphicsBuilders.CameraDng(900, 600, 1, Thumbnail()));
        var unlimited = await fx.ConvertAsync([path], new Preset { TargetFormat = "jpg", Image = { Quality = 100 } }, With(() => exifTool));
        AssertDone(unlimited);
        // Only a picture larger than the limit is fitted to it.
        var unlimitedSize = new FileInfo(unlimited.Outputs.Single()).Length;
        Assert.True(unlimitedSize > 8_000, $"{unlimitedSize} bytes");
        var preset = new Preset { TargetFormat = "jpg", Image = { Quality = 100, MaxSizeMb = 0.008 } };

        var job = await fx.ConvertAsync([path], preset, With(() => exifTool));

        AssertDone(job);
        var output = job.Outputs.Single();
        var size = new FileInfo(output).Length;
        Assert.True(size <= 8_000, $"{size} bytes");
        AssertCameraExif(await FieldsAsync(exifTool, output));
    }

    [Fact]
    public async Task Raw_exif_reaches_a_heic()
    {
        var exifTool = ExifToolOrSkip();
        if (Media.FfmpegConverter.Locate() is null)
            Assert.Skip("No FFmpeg on this computer.");
        var raw = CameraRaw(orientation: 6);

        var job = await fx.ConvertAsync([raw], new Preset { TargetFormat = "heic" }, With(() => exifTool));

        AssertDone(job);
        var fields = await FieldsAsync(exifTool, job.Outputs.Single());
        AssertCameraExif(fields);
        Assert.Equal("Horizontal (normal)", ValueOf(fields, "IFD0:Orientation"));
        // The upright picture's own size, not the RAW's.
        Assert.Equal("40", ValueOf(fields, "ExifIFD:ExifImageWidth"));
        Assert.Equal("60", ValueOf(fields, "ExifIFD:ExifImageHeight"));
        AssertSaysThePicturesOwn(fields);
    }

    /// <summary>
    /// The HEIC writer gives any source's EXIF the picture's own size, a JPEG's too, as ImageMagick does.
    /// </summary>
    [Fact]
    public async Task A_jpeg_to_heic_says_its_own_size()
    {
        var exifTool = ExifToolOrSkip();
        if (Media.FfmpegConverter.Locate() is null)
            Assert.Skip("No FFmpeg on this computer.");
        var jpg = Path.Combine(fx.NewFolder(), "photo.jpg");
        using (var image = new MagickImage(MagickColors.Teal, 60, 40))
            image.Write(jpg, MagickFormat.Jpeg);
        // A size that isn't the picture's, written by ExifTool (ImageMagick would put the right one).
        using (var write = System.Diagnostics.Process.Start(exifTool,
            ["-overwrite_original", "-Make=Filee", "-ExifImageWidth=9999", "-ExifImageHeight=9999", jpg])!)
            await write.WaitForExitAsync(Token);
        Assert.Equal("9999", ValueOf(await FieldsAsync(exifTool, jpg), "ExifIFD:ExifImageWidth"));

        var job = await fx.ConvertAsync([jpg], new Preset { TargetFormat = "heic" }, With(() => exifTool));

        AssertDone(job);
        var fields = await FieldsAsync(exifTool, job.Outputs.Single());
        Assert.Equal("Filee", ValueOf(fields, "IFD0:Make"));
        Assert.Equal("60", ValueOf(fields, "ExifIFD:ExifImageWidth"));
        Assert.Equal("40", ValueOf(fields, "ExifIFD:ExifImageHeight"));
    }

    /// <summary>
    /// The Upscale tool reads the picture, takes its EXIF aside while upscayl works on a PNG, and puts it back: a RAW's
    /// goes through as a JPEG's does. upscayl itself isn't needed: the picture, read by UpscalerEngine's own read step,
    /// stands in for its result.
    /// </summary>
    [Fact]
    public async Task Raw_exif_reaches_an_upscaled_picture()
    {
        var exifTool = ExifToolOrSkip();
        var raw = CameraRaw(orientation: 6);
        var preset = BuiltInData.UpscalePresets().Single();
        var folder = fx.NewFolder();
        var png = Path.Combine(folder, "upscayl-in.png");
        var output = Path.Combine(folder, "upscaled.jpg");

        using (var images = await new UpscalerEngine { LocateExifTool = () => exifTool }.ReadAsync(raw, "raw", "jpg", preset, null, Token))
        {
            var (frameExif, icc) = UpscalerEngine.PrepareFrame(images[0], png);
            using var upscaled = new MagickImage(png);
            UpscalerEngine.FinishImage(upscaled, preset, "jpg", frameExif, icc);
            ImageEncoder.WriteImage(upscaled, output, "jpg");
        }

        var fields = await FieldsAsync(exifTool, output);
        AssertCameraExif(fields);
        Assert.Equal("Horizontal (normal)", ValueOf(fields, "IFD0:Orientation"));
    }
}
