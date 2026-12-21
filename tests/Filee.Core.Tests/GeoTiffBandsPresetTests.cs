// GeoTIFF band split and stack (#155): the built-in band presets are out of Juanvert scope and no migration
// adds them back, but the RasterBands option stays on Preset, so its serialization/cloning, Maps (geo)
// preset-level field gating, StacksBands, AskedLocation / AskedCompression, and JobQueue stacking through
// IRasterBandStacker are still pinned here with hand-made presets.

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class GeoTiffBandsPresetTests
{
    private static List<string> Slots(IEnumerable<ToolbarProfile> profiles) =>
        [.. profiles.Select(p => $"{p.Id}: {string.Join(",", p.PresetIds)} | {string.Join(",", p.BackPresetIds ?? [])}")];

    private static Preset BandPreset(RasterBands mode) => new()
    {
        Id = mode == RasterBands.Stack ? "geo-stack-bands" : "geo-split-bands",
        TargetFormat = "tiff",
        Image = { RasterBands = mode },
        Output = { FileNamePattern = mode == RasterBands.Stack ? "{name}_stacked" : "{name}" },
    };

    [Fact]
    public void Band_presets_are_not_built_in_in_juanvert()
    {
        var ids = BuiltInData.CreatePresets().Select(p => p.Id).ToList();

        Assert.DoesNotContain("geo-split-bands", ids);
        Assert.DoesNotContain("geo-stack-bands", ids);
        Assert.All(BuiltInData.CreateProfiles(), p =>
            Assert.DoesNotContain("geo-split-bands", p.PresetIds.Concat(p.BackPresetIds ?? [])));
        Assert.All(BuiltInData.CreateProfiles(), p =>
            Assert.DoesNotContain("geo-stack-bands", p.PresetIds.Concat(p.BackPresetIds ?? [])));
    }

    [Fact]
    public void Migration_from_114_does_not_add_band_presets_in_juanvert()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var beforeIds = presets.Select(p => p.Id).ToList();
        var beforeSlots = Slots(profiles);

        Assert.False(SettingsMigrations.ApplyToLibrary(114, presets, profiles));
        Assert.Equal(beforeIds, presets.Select(p => p.Id));
        Assert.Equal(beforeSlots, Slots(profiles));
    }

    [Fact]
    public void Preset_field_gating_hides_band_presets_when_geo_is_off_and_shows_when_geo_is_on()
    {
        var split = BandPreset(RasterBands.Split);
        var stack = BandPreset(RasterBands.Stack);
        var plainTiff = BuiltInData.CreatePresets().Single(p => p.Id == "to-tiff");

        var geoOff = new HashSet<string>(["geo"], StringComparer.OrdinalIgnoreCase);
        var noneOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Assert.False(FormatFields.IsShown(split, geoOff));
        Assert.False(FormatFields.IsShown(stack, geoOff));
        Assert.True(FormatFields.IsShown(plainTiff, geoOff));

        Assert.True(FormatFields.IsShown(split, noneOff));
        Assert.True(FormatFields.IsShown(stack, noneOff));
        Assert.Null(plainTiff.FieldId);
    }

    [Theory]
    [InlineData("tiff", RasterBands.Stack, true)]
    [InlineData("tiff", RasterBands.Split, false)]
    [InlineData("tiff", RasterBands.Off, false)]
    [InlineData("png", RasterBands.Stack, false)]
    [InlineData("*", RasterBands.Stack, false)]
    public void StacksBands_requires_tiff_target_and_stack_mode(string target, RasterBands mode, bool expected)
    {
        var preset = new Preset { TargetFormat = target, Image = { RasterBands = mode } };
        Assert.Equal(expected, preset.StacksBands);
    }

    [Fact]
    public void Stack_makes_one_result_and_neither_band_preset_asks_compression()
    {
        var split = BandPreset(RasterBands.Split);
        var stack = BandPreset(RasterBands.Stack);

        Assert.True(AskedLocation.MakesOneResult(stack, 3));
        Assert.False(AskedLocation.MakesOneResult(BuiltInData.CreatePresets().Single(p => p.Id == "to-tiff"), 3));

        split.AskCompression = true;
        stack.AskCompression = true;
        Assert.False(AskedCompression.Asks(split));
        Assert.False(AskedCompression.Asks(stack));
    }

    [Fact]
    public void Raster_bands_round_trips_in_json_reads_unknown_as_off_and_clones()
    {
        const string json = """
        [
          { "id": "old", "targetFormat": "tiff", "image": {} },
          { "id": "newer", "targetFormat": "tiff", "image": { "rasterBands": "Merge" } },
          { "id": "split", "targetFormat": "tiff", "image": { "rasterBands": "Split" } },
          { "id": "stack", "targetFormat": "tiff", "image": { "rasterBands": "Stack" } }
        ]
        """;

        var list = JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!;
        var byId = list.ToDictionary(p => p.Id, p => p.Image.RasterBands);

        Assert.Equal(RasterBands.Off, byId["old"]);
        Assert.Equal(RasterBands.Off, byId["newer"]);
        Assert.Equal(RasterBands.Split, byId["split"]);
        Assert.Equal(RasterBands.Stack, byId["stack"]);

        var cloned = list.Single(p => p.Id == "stack").Clone();
        Assert.Equal(RasterBands.Stack, cloned.Image.RasterBands);
        Assert.Equal("geo", cloned.FieldId);
        Assert.True(cloned.StacksBands);
    }

    [Fact]
    public async Task JobQueue_stacks_bands_in_order_into_one_file_named_after_the_first()
    {
        using var dir = new TempDir();
        var first = dir.File("red.tif");
        var second = dir.File("nir.tif");
        var stacker = new FakeRasterBandStacker();
        await using var queue = new JobQueue(new ConverterCatalog([stacker]));
        var preset = BandPreset(RasterBands.Stack);

        var job = new ConversionJob([first, second], preset, "Stack bands");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        var output = Assert.Single(job.Outputs);
        Assert.Equal("red_stacked.tiff", Path.GetFileName(output));
        Assert.Equal([first, second], stacker.Inputs);
        Assert.All(job.Files, f => Assert.Equal(FileState.Done, f.State));
        Assert.Equal("red.tif|nir.tif", await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task JobQueue_stack_refusal_fails_every_file_and_leaves_no_output()
    {
        using var dir = new TempDir();
        var first = dir.File("a.tif");
        var second = dir.File("b.tif");
        var stacker = new FakeRasterBandStacker
        {
            Refusal = new ConversionRefusedException("error.raster_size_mismatch", "2×2 vs 3×2"),
        };
        await using var queue = new JobQueue(new ConverterCatalog([stacker]));
        var preset = BandPreset(RasterBands.Stack);

        var job = new ConversionJob([first, second], preset, "Stack bands");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.All(job.Files, f => Assert.Equal(("error.raster_size_mismatch", "2×2 vs 3×2"), (f.ErrorKey, f.ErrorDetail)));
        Assert.Empty(job.Outputs);
        Assert.False(File.Exists(Path.Combine(dir.Path, "a_stacked.tiff")));
    }

    /// <summary>Test double for GeoTIFF band stacking: records inputs and writes their file names.</summary>
    private sealed class FakeRasterBandStacker : IConverter, IRasterBandStacker
    {
        public string Id => "fake-stacker";
        public string DisplayName => Id;
        public IReadOnlyList<ConversionEdge> Edges => [];
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Exception? Refusal { get; init; }
        public List<string> Inputs { get; } = [];

        public async Task StackAsync(IReadOnlyList<string> inputPaths, string outputPath, ImageOptions options,
            IProgress<double>? progress, CancellationToken cancellationToken)
        {
            await File.WriteAllTextAsync(outputPath, "", cancellationToken);
            if (Refusal is not null)
                throw Refusal;
            Inputs.AddRange(inputPaths);
            await File.WriteAllTextAsync(outputPath, string.Join("|", inputPaths.Select(Path.GetFileName)), cancellationToken);
        }
    }
}
