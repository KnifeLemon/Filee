// Deterministic tests of the "Web page slices" preset options, group, migration and route gating (#1701).

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Xunit;

namespace Filee.Core.Tests;

public sealed class ImageSlicesTests
{
    private sealed class DummySlicerConverter : IConverter
    {
        public string Id => "magick";
        public string DisplayName => "ImageMagick";
        public int MaxParallelism => 1;
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new("png", "png", Slices: true)];
        public EngineStatus GetStatus() => EngineStatus.Available();
        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    [Theory]
    [InlineData("2.35:1", 2.35)]
    [InlineData("16:9", 16d / 9)]
    [InlineData("9:16", 9d / 16)]
    [InlineData("4:3", 4d / 3)]
    [InlineData("3:4", 3d / 4)]
    [InlineData("1:1", 1d)]
    [InlineData(" 1.5 : 1 ", 1.5)]
    public void Ratios_parse_to_their_width_over_height(string ratio, double expected)
    {
        Assert.True(ImageSlicesOptions.TryParseRatio(ratio, out var parsed));
        Assert.Equal(expected, parsed, 10);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("16")]
    [InlineData("1:0")]
    [InlineData("-1:2")]
    [InlineData("a:b")]
    [InlineData("1:2:3")]
    [InlineData("NaN:1")]
    public void Bad_ratios_are_refused(string? ratio)
    {
        Assert.False(ImageSlicesOptions.TryParseRatio(ratio, out _));
    }

    [Fact]
    public void Built_in_presets_have_the_six_ratios_and_one_group()
    {
        Assert.Equal(["2.35:1", "16:9", "9:16", "4:3", "3:4", "1:1"], ImageSlicesOptions.Ratios);
        var presets = BuiltInData.CreatePresets();
        var slices = presets.Where(p => p.SlicesPicture).ToList();
        Assert.Equal(6, slices.Count);
        Assert.Equal(ImageSlicesOptions.Ratios, slices.Select(p => p.Image.Slices!.Ratio));
        Assert.All(slices, p =>
        {
            Assert.Equal("png", p.TargetFormat);
            Assert.Equal("#FFFFFF", p.Image.Slices!.EffectiveBackground);
            Assert.Equal(40, p.Image.Slices.EffectiveMaxTiles);
            Assert.Equal(100, p.Image.Slices.EffectiveScalePercent);
            Assert.Equal(0, p.Image.Slices.EffectiveOverlapPercent);
            Assert.Equal(OutputLocation.Subfolder, p.Output.Location);
            Assert.Equal("{name}_slices", p.Output.SubfolderName);
            Assert.Equal("filmstrip", p.Icon);
        });
        var group = Assert.Single(presets, p => p.Id == BuiltInData.ImageSlicesGroupId);
        Assert.Equal(PresetKind.Group, group.Kind);
        Assert.Equal(slices.Select(p => p.Id), group.SubPresetIds);
        Assert.Equal("filmstrip", group.Icon);
    }

    [Fact]
    public void Options_clone_json_round_trip_and_read_leniently()
    {
        var options = new ImageSlicesOptions
        {
            Ratio = "9:16",
            Background = "#123456",
            MaxTiles = 12,
            OverlapPercent = 10,
            ScalePercent = 75,
        };
        Assert.Equal(options.Ratio, options.Clone().Ratio);
        var preset = new Preset { Id = "custom", Name = "Custom", TargetFormat = "png", Image = { Slices = options } };
        var copy = preset.Clone();
        copy.Image.Slices!.Ratio = "1:1";
        Assert.Equal("9:16", preset.Image.Slices.Ratio);

        var json = JsonSerializer.Serialize([preset], FileeJsonContext.Default.ListPreset);
        var restored = Assert.Single(JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!);
        Assert.Equal(options.Ratio, restored.Image.Slices!.Ratio);
        Assert.Equal("#123456", restored.Image.Slices.Background);
        Assert.Equal(12, restored.Image.Slices.MaxTiles);
        Assert.Equal(10, restored.Image.Slices.OverlapPercent);
        Assert.Equal(75, restored.Image.Slices.ScalePercent);

        var handEdited = JsonSerializer.Deserialize("""[{"id":"x","targetFormat":"png","image":{"slices":{"maxTiles":999,"overlapPercent":-4,"scalePercent":0,"background":"red"}}}]""",
            FileeJsonContext.Default.ListPreset)!;
        var clamped = Assert.Single(handEdited).Image.Slices!;
        Assert.Equal(40, clamped.EffectiveMaxTiles);
        Assert.Equal(0, clamped.EffectiveOverlapPercent);
        Assert.Equal(25, clamped.EffectiveScalePercent);
        Assert.Equal("#FFFFFF", clamped.EffectiveBackground);
    }

    [Fact]
    public void Ordinary_presets_do_not_carry_slice_options()
    {
        var presets = BuiltInData.CreatePresets().Where(p => !p.SlicesPicture).ToList();
        var json = JsonSerializer.Serialize(presets, FileeJsonContext.Default.ListPreset);
        Assert.DoesNotContain("\"slices\"", json);
    }

    [Fact]
    public void Route_planner_gates_slicing_edges()
    {
        var planner = new RoutePlanner([new DummySlicerConverter()]);
        Assert.Null(planner.Plan("png", "png"));
        Assert.NotNull(planner.Plan("png", "png", slices: true));
        Assert.True(planner.Plan("png", "png", slices: true)!.Steps[0].Slices);
        Assert.Null(planner.Plan("png", "jpg", slices: true));
        Assert.True(planner.CanConvert("png", "png", slices: true));
    }

    [Fact]
    public void Migration_168_adds_the_presets_to_an_existing_library_without_changing_donuts()
    {
        var presets = BuiltInData.CreatePresets().Where(p => !p.SlicesPicture).ToList();
        var profiles = BuiltInData.CreateProfiles();
        // The control runs the same earlier steps with the slice presets already present, so only v168 can differ.
        var controlPresets = BuiltInData.CreatePresets();
        var controlProfiles = BuiltInData.CreateProfiles();
        SettingsMigrations.ApplyToLibrary(167, controlPresets, controlProfiles);

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Equal(BuiltInData.ImageSlicesPresets().Select(p => p.Id),
            presets.Where(p => p.SlicesPicture || p.Id == BuiltInData.ImageSlicesGroupId).Select(p => p.Id));
        Assert.Equal(controlProfiles.Select(p => (p.Id, p.PresetIds.ToList(), p.BackPresetIds!.ToList())),
            profiles.Select(p => (p.Id, p.PresetIds.ToList(), p.BackPresetIds!.ToList())));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
    }

    [Fact]
    public void Shared_preset_allow_list_accepts_the_built_in_options_and_checks_their_ranges()
    {
        var bundle = GalleryFiles.Bundle(BuiltInData.ImageSlicesPresets());
        Assert.True(SharedBundleCheck.Check(bundle).Ok,
            string.Join("; ", SharedBundleCheck.Check(bundle).Errors.Select(e => e.Code)));

        var badRatio = GalleryFiles.With(p => p["image"]!["slices"]!["ratio"] = "many", BuiltInData.ImageSlicesPresets()[0]);
        Assert.Contains(SharedBundleCheck.Check(badRatio).Errors, e => e.Code == "field.value");
        var badTiles = GalleryFiles.With(p => p["image"]!["slices"]!["maxTiles"] = 99, BuiltInData.ImageSlicesPresets()[0]);
        Assert.Contains(SharedBundleCheck.Check(badTiles).Errors, e => e.Code == "field.range");
        using var document = JsonDocument.Parse(GalleryFiles.Bundle(BuiltInData.ImageSlicesPresets()[0]));
        var minVersion = SharedPresetVersions.OfFields(document.RootElement);
        Assert.Equal(new Version(SharedPresetVersions.Next), minVersion);
    }
}
