// GeoTIFF band split and stack presets (#155): RasterBands option serialization/cloning, Maps (geo) preset-level
// field gating, built-in placement after geo-colours-viridis, schema 115 migration, StacksBands, AskedLocation /
// AskedCompression, and JobQueue stacking through IRasterBandStacker.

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

    [Fact]
    public void Built_in_band_presets_sit_after_viridis_and_take_no_donut_slot()
    {
        var presets = BuiltInData.CreatePresets();
        var ids = presets.Select(p => p.Id).ToList();
        var viridis = ids.IndexOf("geo-colours-viridis");

        Assert.True(viridis >= 0);
        Assert.Equal(["geo-split-bands", "geo-stack-bands"], ids.Skip(viridis + 1).Take(2));

        var split = presets.Single(p => p.Id == "geo-split-bands");
        var stack = presets.Single(p => p.Id == "geo-stack-bands");

        Assert.Equal(
            (PresetKind.Convert, "tiff", RasterBands.Split, "preset.geo_split_bands", OutputLocation.Subfolder, "{name}", "geo", false),
            (split.Kind, split.TargetFormat, split.Image.RasterBands, split.NameKey, split.Output.Location, split.Output.SubfolderName, split.FieldId, split.StacksBands));
        Assert.Equal(
            (PresetKind.Convert, "tiff", RasterBands.Stack, "preset.geo_stack_bands", "{name}_stacked", "geo", true),
            (stack.Kind, stack.TargetFormat, stack.Image.RasterBands, stack.NameKey, stack.Output.FileNamePattern, stack.FieldId, stack.StacksBands));

        Assert.All(BuiltInData.CreateProfiles(), p =>
            Assert.DoesNotContain("geo-split-bands", p.PresetIds.Concat(p.BackPresetIds ?? [])));
        Assert.All(BuiltInData.CreateProfiles(), p =>
            Assert.DoesNotContain("geo-stack-bands", p.PresetIds.Concat(p.BackPresetIds ?? [])));
    }

    [Fact]
    public void Migration_from_114_adds_both_presets_once_without_changing_any_donut()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id is "geo-split-bands" or "geo-stack-bands");
        var profiles = BuiltInData.CreateProfiles();
        var beforeSlots = Slots(profiles);

        Assert.True(SettingsMigrations.ApplyToLibrary(114, presets, profiles));
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        Assert.Equal(beforeSlots, Slots(profiles));

        // Idempotent on a second run.
        Assert.False(SettingsMigrations.ApplyToLibrary(114, presets, profiles));
    }

    [Fact]
    public void Preset_field_gating_hides_band_presets_when_geo_is_off_and_shows_when_geo_is_on()
    {
        var split = BuiltInData.CreatePresets().Single(p => p.Id == "geo-split-bands");
        var stack = BuiltInData.CreatePresets().Single(p => p.Id == "geo-stack-bands");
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
        var split = BuiltInData.CreatePresets().Single(p => p.Id == "geo-split-bands").Clone();
        var stack = BuiltInData.CreatePresets().Single(p => p.Id == "geo-stack-bands").Clone();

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
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "geo-stack-bands");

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
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "geo-stack-bands");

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
