using Filee.Core.Presets;

namespace Filee.Core.Tests;

/// <summary>
/// "Adjust each picture before converting" (#1551): which drops open Develop RAW, and the preset each RAW runs with.
/// </summary>
public sealed class AskedRawTests
{
    private static Preset Preset(string target = "jpg", bool adjust = true) =>
        new() { Id = "raw-jpg", TargetFormat = target, Image = new ImageOptions { Raw = new RawDevelopOptions { Contrast = 10 }, AdjustEachRaw = adjust } };

    [Fact]
    public void A_picture_preset_that_adjusts_each_asks()
    {
        Assert.True(AskedRaw.Asks(Preset()));
        // "Same as source" keeps a RAW a RAW, which nothing writes: nothing to develop into.
        Assert.False(AskedRaw.Asks(Preset(BuiltInData.SameAsSource)));
    }

    [Fact]
    public void Without_the_setting_nothing_is_asked()
    {
        Assert.False(AskedRaw.Asks(Preset(adjust: false)));
        Assert.False(AskedRaw.Asks(new Preset { TargetFormat = "jpg" }));
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("mp4")]
    public void A_preset_that_doesn_t_develop_doesn_t_ask(string target)
    {
        Assert.False(AskedRaw.Asks(Preset(target)));
    }

    /// <summary>
    /// A preset that makes one file of all the pictures (a multi-page TIFF, joined pictures) converts them together
    /// with its settings: a picture adjusted on its own would be a file of its own.
    /// </summary>
    [Fact]
    public void A_preset_that_makes_one_file_of_them_all_doesn_t_ask()
    {
        var tiff = Preset("tiff");
        tiff.Image.MultiPageTiff = true;
        Assert.False(AskedRaw.Asks(tiff));
        tiff.Image.MultiPageTiff = false;
        Assert.True(AskedRaw.Asks(tiff));

        var joined = Preset("png");
        joined.Image.JoinIntoOne = true;
        Assert.False(AskedRaw.Asks(joined));
    }

    /// <summary>
    /// A TIFF preset that splits or stacks a GeoTIFF's bands neither develops nor asks: the editor hides its Camera RAW
    /// card, and a RAW has no bands to split.
    /// </summary>
    [Theory]
    [InlineData(RasterBands.Split)]
    [InlineData(RasterBands.Stack)]
    public void A_preset_that_works_on_raster_bands_doesn_t_develop_or_ask(RasterBands bands)
    {
        var tiff = Preset("tiff");
        tiff.Image.RasterBands = bands;
        Assert.Equal((false, true), (AskedRaw.Asks(tiff), tiff.RawDevelopment.IsNeutral));
    }

    [Fact]
    public void A_group_doesn_t_ask()
    {
        var group = Preset();
        group.Kind = PresetKind.Group;
        Assert.False(AskedRaw.Asks(group));
    }

    [Theory]
    [InlineData("shot.nef", true)]
    [InlineData("shot.CR3", true)]
    [InlineData("shot.dng", true)]
    [InlineData("shot.jpg", false)]
    [InlineData("shot.png", false)]
    public void Only_camera_RAW_files_are_adjusted(string file, bool raw)
    {
        Assert.Equal(raw, AskedRaw.IsRaw(file));
    }

    [Fact]
    public void Each_RAW_runs_with_its_own_settings_without_asking_again()
    {
        var preset = Preset();
        var chosen = new RawDevelopOptions { Exposure = 0.5 };

        var run = AskedRaw.Apply(preset, chosen);

        Assert.Equal((0.5, 0, false), (run.Image.Raw!.Exposure, run.Image.Raw.Contrast, run.Image.AdjustEachRaw));
        Assert.False(AskedRaw.Asks(run));
        // The saved preset and the chosen settings are left alone.
        Assert.Equal((10, true), (preset.Image.Raw!.Contrast, preset.Image.AdjustEachRaw));
        Assert.Equal(0.5, chosen.Exposure);
        Assert.NotSame(chosen, run.Image.Raw);
    }

    [Fact]
    public void The_other_files_run_with_the_preset_s_own_settings()
    {
        var run = AskedRaw.Apply(Preset(), Preset().Image.RawSettings);
        Assert.Equal((10, false), (run.Image.Raw!.Contrast, run.Image.AdjustEachRaw));
    }
}
