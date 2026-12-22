using System.IO;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Upscale;
using ImageMagick;
using ImageMagick.Drawing;
using Xunit;

namespace Filee.Engines.Tests;

public class UpscalerTests
{
    [Fact]
    public void Catalog_contains_curated_models_with_valid_metadata()
    {
        var models = UpscaleModels.All;
        Assert.NotEmpty(models);
        Assert.True(models.Count >= 9);

        foreach (var model in models)
        {
            Assert.False(string.IsNullOrWhiteSpace(model.Id));
            Assert.False(string.IsNullOrWhiteSpace(model.Name));
            Assert.True(model.Scale >= 2);
            Assert.False(string.IsNullOrWhiteSpace(model.License));
            Assert.False(string.IsNullOrWhiteSpace(model.Author));
            Assert.False(string.IsNullOrWhiteSpace(model.Description));
            Assert.True(model.ParamSize > 0);
            Assert.Equal(64, model.ParamSha256.Length);
            Assert.True(model.BinSize > 0);
            Assert.Equal(64, model.BinSha256.Length);
            Assert.EndsWith(".bin", model.BinFileName);
            Assert.EndsWith(".param", model.ParamFileName);
        }
    }

    [Fact]
    public void Catalog_contains_only_permissive_and_free_licenses()
    {
        var models = UpscaleModels.All;
        // All models must allow commercial use (no CC-BY-NC)
        Assert.All(models, m =>
        {
            Assert.Contains(m.License, new[] { "WTFPL", "BSD-3-Clause", "CC-BY-4.0" });
            Assert.DoesNotContain("NC", m.License);
        });
    }

    [Theory]
    [InlineData("png", true)]
    [InlineData("jpg", true)]
    [InlineData("jpeg", true)]
    [InlineData("webp", true)]
    [InlineData("avif", true)]
    [InlineData("heic", true)]
    [InlineData("ico", true)]
    [InlineData("bmp", true)]
    [InlineData("tiff", true)]
    [InlineData("pdf", false)]
    [InlineData("docx", false)]
    [InlineData("txt", false)]
    [InlineData("mp4", false)]
    [InlineData("xlsx", false)]
    public void CanUpscale_validates_image_formats(string format, bool expected)
    {
        Assert.Equal(expected, UpscaleTool.CanUpscale(format));
    }

    [Fact]
    public void TargetFor_handles_same_as_source_and_explicit_targets()
    {
        Assert.Equal("png", UpscaleTool.TargetFor("png", BuiltInData.SameAsSource));
        Assert.Equal("jpg", UpscaleTool.TargetFor("jpg", BuiltInData.SameAsSource));
        Assert.Equal("webp", UpscaleTool.TargetFor("png", "webp"));
        Assert.Equal("jpg", UpscaleTool.TargetFor("png", "jpg"));
        // #1956: JPEG XL pictures stay JPEG XL.
        Assert.Equal("jxl", UpscaleTool.TargetFor("jxl", BuiltInData.SameAsSource));
        Assert.Equal("jxl", UpscaleTool.TargetFor("png", "jxl"));
    }

    [Fact]
    public void An_upscaled_picture_with_transparency_keeps_it_as_jpeg_xl()
    {
        // #1956: what the upscaler hands back is written like the other targets, alpha included.
        var dir = Path.Combine(Path.GetTempPath(), $"test-upscale-jxl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var upscaled = new MagickImage(MagickColors.Transparent, 32, 32);
            upscaled.Draw(new Drawables().FillColor(MagickColors.Red).Rectangle(8, 8, 23, 23));
            var preset = BuiltInData.UpscalePresets().Single();
            UpscalerEngine.FinishImage(upscaled, preset, "jxl", null, null);
            var output = Path.Combine(dir, "out.jxl");

            var written = ImageEncoder.Write([upscaled], "jxl", new SinglePath(output), preset.Image);

            Assert.Equal(output, Assert.Single(written));
            using var back = new MagickImage(output);
            Assert.Equal(MagickFormat.Jxl, back.Format);
            Assert.Equal(32u, back.Width);
            Assert.True(back.HasAlpha);
            Assert.True(back.GetPixels().GetPixel(0, 0).GetChannel(3) < 10); // a transparent corner
            Assert.True(back.GetPixels().GetPixel(16, 16).GetChannel(3) > 245); // the opaque square
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class SinglePath(string path) : Filee.Core.Conversion.IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }

    [Fact]
    public void TargetFor_falls_back_to_png_for_unsupported_writable_formats()
    {
        // Unsupported writable formats fall back to PNG
        Assert.Equal("png", UpscaleTool.TargetFor("gif", BuiltInData.SameAsSource));
        Assert.Equal("png", UpscaleTool.TargetFor("psd", BuiltInData.SameAsSource));
        Assert.Equal("png", UpscaleTool.TargetFor("heic", BuiltInData.SameAsSource));
        Assert.Equal("png", UpscaleTool.TargetFor("tga", BuiltInData.SameAsSource));
        Assert.Equal("png", UpscaleTool.TargetFor("jp2", BuiltInData.SameAsSource));

        // Supported target formats preserve their format
        Assert.Equal("png", UpscaleTool.TargetFor("png", BuiltInData.SameAsSource));
        Assert.Equal("jpg", UpscaleTool.TargetFor("jpg", BuiltInData.SameAsSource));
        Assert.Equal("webp", UpscaleTool.TargetFor("webp", BuiltInData.SameAsSource));
        Assert.Equal("avif", UpscaleTool.TargetFor("avif", BuiltInData.SameAsSource));
        Assert.Equal("bmp", UpscaleTool.TargetFor("bmp", BuiltInData.SameAsSource));
        Assert.Equal("tiff", UpscaleTool.TargetFor("tiff", BuiltInData.SameAsSource));
        Assert.Equal("ico", UpscaleTool.TargetFor("ico", BuiltInData.SameAsSource));

        // Explicitly chosen targets are respected
        Assert.Equal("webp", UpscaleTool.TargetFor("gif", "webp"));
        Assert.Equal("jpg", UpscaleTool.TargetFor("psd", "jpg"));
    }

    [Fact]
    public void AutoOrient_and_profiles_are_applied_correctly_on_portrait_image()
    {
        // Stored landscape (200x100), but marked with orientation RightTop (6) to be viewed as portrait
        var inputPath = Path.Combine(Path.GetTempPath(), $"test-orient-in-{Guid.NewGuid():N}.jpg");
        var tempInput = Path.Combine(Path.GetTempPath(), $"test-orient-temp-{Guid.NewGuid():N}.png");
        var finalOutput = Path.Combine(Path.GetTempPath(), $"test-orient-out-{Guid.NewGuid():N}.png");
        try
        {
            using (var img = new MagickImage(MagickColors.Blue, 200, 100))
            {
                var exif = new ExifProfile();
                exif.SetValue(ExifTag.Make, "FileePhone");
                exif.SetValue(ExifTag.Orientation, (ushort)Orientation.RightTop);
                img.SetProfile(exif);
                img.SetProfile(ColorProfiles.AdobeRGB1998);
                img.Orientation = Orientation.RightTop;
                img.Write(inputPath, MagickFormat.Jpeg);
            }

            var preset = BuiltInData.UpscalePresets().Single();
            using var images = ImageReader.Read(inputPath, "jpg", preset, TestContext.Current.CancellationToken);
            var frames = ImageEncoder.SelectFrames(images, "jpg", "png");
            Assert.NotEmpty(frames);

            // 1. PrepareFrame must AutoOrient and extract profiles into the temporary PNG
            var (exifProfile, iccProfile) = UpscalerEngine.PrepareFrame(frames[0], tempInput);

            using (var prepared = new MagickImage(tempInput))
            {
                // After PrepareFrame, the pixels are physically upright (100x200) and orientation tag is reset
                Assert.Equal((100u, 200u), (prepared.Width, prepared.Height));
                Assert.True(prepared.Orientation is Orientation.TopLeft or Orientation.Undefined);
            }

            Assert.NotNull(exifProfile);
            Assert.Equal("FileePhone", exifProfile.GetValue(ExifTag.Make)?.Value);
            Assert.NotNull(iccProfile);

            // 2. FinishImage must write out the finished picture preserving metadata and upright dimensions
            using (var upscaledSimulated = new MagickImage(tempInput))
            {
                UpscalerEngine.FinishImage(upscaledSimulated, preset, "png", exifProfile, iccProfile);
                ImageEncoder.WriteImage(upscaledSimulated, finalOutput, "png");
            }

            using (var result = new MagickImage(finalOutput))
            {
                Assert.Equal((100u, 200u), (result.Width, result.Height));
                Assert.True(result.Orientation is Orientation.TopLeft or Orientation.Undefined);
                var resultExif = result.GetExifProfile();
                Assert.NotNull(resultExif);
                Assert.Equal("FileePhone", resultExif.GetValue(ExifTag.Make)?.Value);
                Assert.NotNull(result.GetColorProfile());
            }
        }
        finally
        {
            if (File.Exists(inputPath)) File.Delete(inputPath);
            if (File.Exists(tempInput)) File.Delete(tempInput);
            if (File.Exists(finalOutput)) File.Delete(finalOutput);
        }
    }

    [Theory]
    [InlineData(0, "vulkan driver loaded", false)]
    [InlineData(0, "", false)]
    [InlineData(-1, "", true)]
    [InlineData(255, "", true)]
    [InlineData(1, "Invalid GPU Device", true)]
    [InlineData(1, "no gpu device found", true)]
    [InlineData(1, "vkCreateInstance failed", true)]
    [InlineData(1, "failed to create instance", true)]
    [InlineData(1, "some random io error", false)]
    [InlineData(-1073741819, "[0 AMD Radeon(TM) 660M]  queueC=1[1]  queueG=0[1]  queueT=2[1]\nvkAllocateMemory failed -2", false)]
    public void IsVulkanRefusal_detects_exit_codes_and_errors(int exitCode, string stderr, bool expected)
    {
        Assert.Equal(expected, UpscalerEngine.IsVulkanRefusal(exitCode, stderr));
    }

    [Theory]
    [InlineData(-1073741819, "[0 AMD Radeon(TM) 660M]  queueC=1[1]  queueG=0[1]  queueT=2[1]\nvkAllocateMemory failed -2", true)]
    [InlineData(0, "vkAllocateMemory failed -2", true)]
    [InlineData(1, "vkAllocateMemory failed -1", true)]
    [InlineData(1, "VKALLOCATEMEMORY FAILED -2", true)]
    [InlineData(1, "VK_ERROR_OUT_OF_DEVICE_MEMORY", true)]
    [InlineData(0, "vk_error_out_of_host_memory", true)]
    [InlineData(1, "some random io error", false)]
    [InlineData(0, "", false)]
    [InlineData(1, "Invalid GPU Device", false)]
    [InlineData(1, "no gpu device found", false)]
    [InlineData(1, "vkCreateInstance failed", false)]
    [InlineData(1, "failed to create instance", false)]
    [InlineData(1, "vulkan driver loaded", false)]
    public void IsOutOfGraphicsMemory_detects_ncnn_and_vulkan_memory_errors(int exitCode, string stderr, bool expected)
    {
        Assert.Equal(expected, UpscalerEngine.IsOutOfGraphicsMemory(exitCode, stderr));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(-5)]
    public void OutOfGraphicsMemoryRefusal_uses_automatic_tile_key_when_no_tile_was_chosen(int tileSize)
    {
        var refusal = UpscalerEngine.OutOfGraphicsMemoryRefusal(tileSize);

        Assert.Equal("error.upscale_out_of_gpu_memory", refusal.ErrorKey);
        Assert.Null(refusal.Detail);
    }

    [Theory]
    [InlineData(512, "512")]
    [InlineData(256, "256")]
    [InlineData(128, "128")]
    [InlineData(64, "64")]
    [InlineData(32, "32")]
    public void OutOfGraphicsMemoryRefusal_uses_tile_key_and_number_detail_when_tile_was_chosen(int tileSize, string expectedDetail)
    {
        var refusal = UpscalerEngine.OutOfGraphicsMemoryRefusal(tileSize);

        Assert.Equal("error.upscale_out_of_gpu_memory_tile", refusal.ErrorKey);
        Assert.Equal(expectedDetail, refusal.Detail);
    }

    [Fact]
    public void ColorSpaceMatches_rejects_cmyk_profile_for_srgb()
    {
        // CMYK profile must not match sRGB image
        var cmykProfile = ColorProfiles.USWebCoatedSWOP;
        Assert.False(UpscalerEngine.ColorSpaceMatches(cmykProfile, ColorSpace.sRGB));
        Assert.False(UpscalerEngine.ColorSpaceMatches(cmykProfile, ColorSpace.RGB));

        // sRGB profile matches sRGB and RGB
        var srgbProfile = ColorProfiles.AdobeRGB1998;
        Assert.True(UpscalerEngine.ColorSpaceMatches(srgbProfile, ColorSpace.sRGB));
        Assert.True(UpscalerEngine.ColorSpaceMatches(srgbProfile, ColorSpace.RGB));
    }

    [Fact]
    public void ConversionOf_creates_valid_upscale_preset()
    {
        var tool = BuiltInData.UpscalePresets().Single();
        var preset = UpscaleTool.ConversionOf(tool, "png", "4xLSDIRCompactC3", 4);

        Assert.Equal(PresetKind.Convert, preset.Kind);
        Assert.Null(preset.Tool);
        Assert.Equal("png", preset.TargetFormat);
        Assert.True(preset.Upscale.Enabled);
        Assert.Equal("4xLSDIRCompactC3", preset.Upscale.Model);
        Assert.Equal(4, preset.Upscale.Scale);
        Assert.Equal(0, preset.Upscale.TileSize);

        var tiled = UpscaleTool.ConversionOf(tool, "png", "4xLSDIRCompactC3", 4, 256);
        Assert.Equal(256, tiled.Upscale.TileSize);

        var invalidTile = UpscaleTool.ConversionOf(tool, "png", "4xLSDIRCompactC3", 4, 100);
        Assert.Equal(0, invalidTile.Upscale.TileSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(-5)]
    public void Arguments_omits_tile_flag_for_automatic_or_unsupported_tile_size(int tileSize)
    {
        var args = UpscalerEngine.Arguments("in.png", "out.png", "models", "4xLSDIRCompactC3", 4, tileSize);

        Assert.DoesNotContain("-t", args);
        Assert.Equal(["-i", "in.png", "-o", "out.png", "-m", "models", "-n", "4xLSDIRCompactC3", "-s", "4", "-f", "png", "-v"], args);
    }

    [Theory]
    [InlineData(512)]
    [InlineData(256)]
    [InlineData(128)]
    [InlineData(64)]
    [InlineData(32)]
    public void Arguments_passes_tile_flag_for_supported_tile_sizes(int tileSize)
    {
        var args = UpscalerEngine.Arguments("in.png", "out.png", "models", "4xLSDIRCompactC3", 4, tileSize);

        var index = args.IndexOf("-t");
        Assert.True(index >= 0);
        Assert.Equal(tileSize.ToString(System.Globalization.CultureInfo.InvariantCulture), args[index + 1]);
    }

    [Fact]
    public void UpscalerConverter_metadata_and_edges()
    {
        var converter = new UpscalerConverter();
        Assert.Equal("upscaler", converter.Id);
        Assert.Equal("Upscayl (AI image upscaler)", converter.DisplayName);
        Assert.Equal(1, converter.MaxParallelism);
        Assert.NotEmpty(converter.Edges);

        // Edges exist for common readable formats to every target
        foreach (var target in UpscaleTool.Targets)
        {
            Assert.Contains(converter.Edges, e => e.From == "png" && e.To == target && e.Upscale);
            Assert.Contains(converter.Edges, e => e.From == "jpg" && e.To == target && e.Upscale);
            Assert.Contains(converter.Edges, e => e.From == "gif" && e.To == target && e.Upscale);
            Assert.Contains(converter.Edges, e => e.From == "psd" && e.To == target && e.Upscale);
        }

        var status = converter.GetStatus();
        if (UpscalerConverter.LocateExecutable() is null)
            Assert.Equal("engine.reason.not_installed", status.ReasonKey);
        else
            Assert.True(status.IsAvailable);
    }

    [Fact]
    public void An_animated_avif_is_read_as_a_sequence_and_stays_animated()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"test-upscale-avis-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var animated = Path.Combine(dir, "anim.avif");
            using (var collection = new MagickImageCollection())
            {
                foreach (var color in new[] { MagickColors.Red, MagickColors.Blue })
                    collection.Add(new MagickImage(color, 16, 16) { AnimationDelay = 10 });
                collection.Write(animated, MagickFormat.Avif);
            }
            var still = Path.Combine(dir, "still.avif");
            using (var image = new MagickImage(MagickColors.Green, 16, 16))
                image.Write(still, MagickFormat.Avif);

            Assert.Equal("avis", UpscalerEngine.ReadFormat("avif", animated));
            Assert.Equal("avif", UpscalerEngine.ReadFormat("avif", still));
            Assert.Equal("png", UpscalerEngine.ReadFormat("png", still));

            // Read as "avis", every frame is upscaled and written back as one animation, not as _p1, _p2 stills.
            using var images = new MagickImageCollection(animated);
            Assert.True(ImageEncoder.KeepsAnimation("avis", "avif"));
            Assert.Equal(2, ImageEncoder.SelectFrames(images, "avis", "avif").Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MaxFrames_limit_is_300()
    {
        Assert.Equal(300, UpscalerEngine.MaxFrames);
    }

    [Fact]
    public async Task RealUpscale_processes_image_when_binary_available()
    {
        var bin = UpscalerConverter.LocateExecutable();
        Assert.SkipUnless(bin is not null && File.Exists(bin), "upscayl-bin is not installed on this PC.");

        var installed = UpscaleModels.InstalledModels;
        Assert.SkipUnless(installed.Count > 0, "No upscale model is installed on this PC.");

        var engine = new UpscalerEngine();
        var tempIn = Path.Combine(Path.GetTempPath(), $"test-in-{Guid.NewGuid():N}.png");
        var tempOut = Path.Combine(Path.GetTempPath(), $"test-out-{Guid.NewGuid():N}.png");
        var workDir = Path.Combine(Path.GetTempPath(), $"test-work-{Guid.NewGuid():N}");

        try
        {
            using (var img = new MagickImage(MagickColors.Red, 64, 64))
            {
                img.Write(tempIn);
            }

            var progressReports = new List<double>();
            var progress = new Progress<double>(p => progressReports.Add(p));
            var tool = BuiltInData.UpscalePresets().Single();

            await engine.UpscaleAsync(
                tempIn,
                tempOut,
                "png",
                "png",
                installed[0].Id,
                2,
                tool.Upscale.TileSize,
                workDir,
                tool,
                progress,
                TestContext.Current.CancellationToken);

            Assert.True(File.Exists(tempOut));
            using var result = new MagickImage(tempOut);
            Assert.Equal(128u, result.Width);
            Assert.Equal(128u, result.Height);
            Assert.NotEmpty(progressReports);
        }
        finally
        {
            if (File.Exists(tempIn)) File.Delete(tempIn);
            if (File.Exists(tempOut)) File.Delete(tempOut);
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
        }
    }
}
