using System.Text.Json;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

/// <summary>A preset's Camera RAW settings (#1551): how they are stored, read and kept within their ranges.</summary>
public sealed class RawDevelopOptionsTests
{
    [Fact]
    public void Presets_saved_before_the_settings_develop_as_today()
    {
        var presets = JsonSerializer.Deserialize("""
            [ { "id": "old", "targetFormat": "jpg", "image": { "quality": 80 } } ]
            """, FileeJsonContext.Default.ListPreset)!;

        var image = presets[0].Image;
        Assert.Equal(80, image.Quality);
        Assert.Null(image.Raw);
        Assert.True(image.RawSettings.IsNeutral);
        Assert.False(image.AdjustEachRaw);
    }

    [Fact]
    public void Default_settings_are_neutral_and_are_not_written()
    {
        Assert.True(new RawDevelopOptions().IsNeutral);
        var written = JsonSerializer.Serialize(new Preset(), FileeJsonContext.Default.Preset);
        Assert.DoesNotContain("\"raw\"", written);
    }

    [Theory]
    [InlineData(nameof(RawDevelopOptions.Exposure))]
    [InlineData(nameof(RawDevelopOptions.Temperature))]
    [InlineData(nameof(RawDevelopOptions.Tint))]
    [InlineData(nameof(RawDevelopOptions.Contrast))]
    [InlineData(nameof(RawDevelopOptions.Highlights))]
    [InlineData(nameof(RawDevelopOptions.Shadows))]
    [InlineData(nameof(RawDevelopOptions.Whites))]
    [InlineData(nameof(RawDevelopOptions.Blacks))]
    [InlineData(nameof(RawDevelopOptions.Saturation))]
    [InlineData(nameof(RawDevelopOptions.Sharpening))]
    [InlineData(nameof(RawDevelopOptions.NoiseReduction))]
    [InlineData(nameof(RawDevelopOptions.WhiteBalance))]
    [InlineData(nameof(RawDevelopOptions.Demosaic))]
    [InlineData(nameof(RawDevelopOptions.Picture))]
    public void Any_one_setting_changed_is_not_neutral(string name)
    {
        var options = new RawDevelopOptions();
        var property = typeof(RawDevelopOptions).GetProperty(name)!;
        object value = property.PropertyType == typeof(double) ? 0.5
            : property.PropertyType == typeof(int) ? 10
            : Enum.GetValues(property.PropertyType).GetValue(1)!;
        property.SetValue(options, value);
        Assert.False(options.IsNeutral);
    }

    [Fact]
    public void Adjusting_each_picture_alone_changes_no_pixel()
    {
        Assert.True(new ImageOptions { AdjustEachRaw = true }.RawSettings.IsNeutral);
    }

    [Fact]
    public void Every_setting_is_written_and_read_back_by_name()
    {
        var preset = new Preset
        {
            Id = "raw",
            TargetFormat = "jpg",
            Image = new ImageOptions
            {
                Raw = new RawDevelopOptions
                {
                    Picture = RawPicture.CameraJpeg,
                    WhiteBalance = RawWhiteBalance.Auto,
                    Temperature = 5,
                    Tint = -7,
                    Exposure = 0.5,
                    Contrast = 30,
                    Highlights = -40,
                    Shadows = 25,
                    Whites = 10,
                    Blacks = -15,
                    Saturation = 20,
                    Sharpening = 40,
                    NoiseReduction = 15,
                    Demosaic = RawDemosaic.Dcb,
                },
                AdjustEachRaw = true,
            },
        };

        var written = JsonSerializer.Serialize(preset, FileeJsonContext.Default.Preset);
        Assert.Contains("\"picture\": \"CameraJpeg\"", written);
        Assert.Contains("\"demosaic\": \"Dcb\"", written);
        Assert.Contains("\"adjustEachRaw\": true", written);
        var image = JsonSerializer.Deserialize(written, FileeJsonContext.Default.Preset)!.Image;
        var raw = image.Raw!;

        Assert.Equal(
            (RawPicture.CameraJpeg, RawWhiteBalance.Auto, 5, -7, 0.5, 30, -40, 25, 10, -15, 20, 40, 15, RawDemosaic.Dcb, true),
            (raw.Picture, raw.WhiteBalance, raw.Temperature, raw.Tint, raw.Exposure, raw.Contrast, raw.Highlights, raw.Shadows,
                raw.Whites, raw.Blacks, raw.Saturation, raw.Sharpening, raw.NoiseReduction, raw.Demosaic, image.AdjustEachRaw));
    }

    [Fact]
    public void Names_from_a_newer_Filee_read_as_the_defaults()
    {
        var raw = JsonSerializer.Deserialize("""
            [ { "id": "x", "targetFormat": "jpg", "image": { "raw": {
                "picture": "Hologram", "whiteBalance": "Flash", "demosaic": "Amaze", "contrast": 12 } } } ]
            """, FileeJsonContext.Default.ListPreset)![0].Image.Raw!;

        Assert.Equal((RawPicture.Develop, RawWhiteBalance.AsShot, RawDemosaic.Ahd, 12),
            (raw.Picture, raw.WhiteBalance, raw.Demosaic, raw.Contrast));
    }

    [Fact]
    public void A_hand_edited_preset_is_kept_within_the_ranges()
    {
        var clamped = new RawDevelopOptions
        {
            Temperature = 500,
            Tint = -500,
            Exposure = 9,
            Contrast = 101,
            Highlights = -101,
            Shadows = 1000,
            Whites = -1000,
            Blacks = 200,
            Saturation = -200,
            Sharpening = -5,
            NoiseReduction = 250,
            Picture = (RawPicture)42,
            WhiteBalance = (RawWhiteBalance)42,
            Demosaic = (RawDemosaic)42,
        }.Clamped();

        Assert.Equal((100, -100, RawDevelopOptions.MaxExposure, 100, -100, 100, -100, 100, -100, 0, 100),
            (clamped.Temperature, clamped.Tint, clamped.Exposure, clamped.Contrast, clamped.Highlights, clamped.Shadows,
                clamped.Whites, clamped.Blacks, clamped.Saturation, clamped.Sharpening, clamped.NoiseReduction));
        Assert.Equal((RawPicture.Develop, RawWhiteBalance.AsShot, RawDemosaic.Ahd),
            (clamped.Picture, clamped.WhiteBalance, clamped.Demosaic));
        Assert.Equal(-RawDevelopOptions.MaxExposure, new RawDevelopOptions { Exposure = -9 }.Clamped().Exposure);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void An_exposure_that_is_not_a_number_is_none(double exposure)
    {
        Assert.Equal(0, new RawDevelopOptions { Exposure = exposure }.Clamped().Exposure);
    }

    [Fact]
    public void Exposure_is_kept_in_hundredths_of_a_stop()
    {
        Assert.Equal(0.33, new RawDevelopOptions { Exposure = 0.3333333 }.Clamped().Exposure);
    }

    [Fact]
    public void A_copied_preset_has_its_own_settings()
    {
        var image = new ImageOptions { Raw = new RawDevelopOptions { Contrast = 10 } };
        var copy = image.Clone();
        copy.Raw!.Contrast = 50;
        Assert.Equal(10, image.Raw.Contrast);
    }

    [Theory]
    [InlineData("jpg", true)]
    [InlineData("png", true)]
    [InlineData("heic", true)]
    [InlineData("icns", true)]
    [InlineData("tiff", true)]
    [InlineData(BuiltInData.SameAsSource, false)] // a RAW kept a RAW: nothing writes one
    [InlineData("pdf", false)]
    [InlineData("mp4", false)]
    [InlineData("svg", false)]
    [InlineData("obj", false)]
    public void The_settings_develop_only_into_pictures(string target, bool develops)
    {
        var preset = new Preset { TargetFormat = target, Image = new ImageOptions { Raw = new RawDevelopOptions { Contrast = 20 } } };
        Assert.Equal(develops ? 20 : 0, preset.RawDevelopment.Contrast);
    }

    [Fact]
    public void A_tool_develops_nothing()
    {
        var tool = BuiltInData.CreatePresets().First(p => p.IsBackgroundTool);
        tool.Image.Raw = new RawDevelopOptions { Exposure = 1 };
        Assert.True(tool.RawDevelopment.IsNeutral);
    }
}
