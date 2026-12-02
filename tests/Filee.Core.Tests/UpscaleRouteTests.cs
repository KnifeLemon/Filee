using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Xunit;

namespace Filee.Core.Tests;

public sealed class UpscaleRouteTests
{
    private sealed class DummyUpscalerConverter : IConverter
    {
        public string Id => "upscaler";
        public string DisplayName => "Upscayl (AI image upscaler)";
        public int MaxParallelism => 1;
        public IReadOnlyList<ConversionEdge> Edges { get; } =
        [
            new("jpg", "jpg", Cost: 900, DirectOnly: true, Upscale: true),
            new("jpg", "png", Cost: 900, DirectOnly: true, Upscale: true),
            new("png", "png", Cost: 900, DirectOnly: true, Upscale: true),
        ];

        public EngineStatus GetStatus() => EngineStatus.Available();
        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    [Fact]
    public void RoutePlanner_ignores_upscale_edges_during_normal_planning()
    {
        var planner = new RoutePlanner([new DummyUpscalerConverter()]);
        var normalRoute = planner.Plan("jpg", "jpg", upscale: false);
        Assert.Null(normalRoute);
    }

    [Fact]
    public void RoutePlanner_routes_to_upscaler_when_upscale_flag_is_true()
    {
        var planner = new RoutePlanner([new DummyUpscalerConverter()]);
        var upscaleRoute = planner.Plan("jpg", "jpg", upscale: true);
        Assert.NotNull(upscaleRoute);
        Assert.Equal("upscaler", upscaleRoute.Steps[0].Converter.Id);
        Assert.True(upscaleRoute.Steps[0].Upscale);
    }

    [Fact]
    public void Preset_UpscaleTool_sets_upscale_flag_and_model()
    {
        var tool = BuiltInData.UpscalePresets()[0];
        var conversion = UpscaleTool.ConversionOf(tool, "png", "4xLSDIRCompactC3", 4);

        Assert.Equal(PresetKind.Convert, conversion.Kind);
        Assert.Null(conversion.Tool);
        Assert.Equal("png", conversion.TargetFormat);
        Assert.True(conversion.Upscale.Enabled);
        Assert.Equal("4xLSDIRCompactC3", conversion.Upscale.Model);
        Assert.Equal(4, conversion.Upscale.Scale);
        Assert.Equal(0, conversion.Upscale.TileSize);

        var tiled = UpscaleTool.ConversionOf(tool, "png", "4xLSDIRCompactC3", 4, 256);
        Assert.Equal(256, tiled.Upscale.TileSize);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(512, 512)]
    [InlineData(256, 256)]
    [InlineData(128, 128)]
    [InlineData(64, 64)]
    [InlineData(32, 32)]
    [InlineData(100, 0)]
    [InlineData(-5, 0)]
    [InlineData(1024, 0)]
    public void EffectiveTileSize_accepts_offered_values_and_falls_back_to_automatic(int input, int expected)
    {
        Assert.Equal(expected, UpscaleOptions.EffectiveTileSize(input));
    }

    [Fact]
    public void UpscaleOptions_json_round_trip_and_clone_preserve_tile_size()
    {
        var original = new Preset
        {
            Id = "upscale-tiled",
            Name = "Upscale Tiled",
            TargetFormat = "png",
            Upscale = new UpscaleOptions
            {
                Enabled = true,
                Model = "4xLSDIRCompactC3",
                Scale = 4,
                TileSize = 128,
            },
        };

        var cloned = original.Clone();
        Assert.Equal(128, cloned.Upscale.TileSize);
        cloned.Upscale.TileSize = 64;
        Assert.Equal(128, original.Upscale.TileSize);

        var json = JsonSerializer.Serialize([original], FileeJsonContext.Default.ListPreset);
        var restored = JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset);
        Assert.NotNull(restored);
        Assert.Single(restored);
        Assert.Equal(128, restored[0].Upscale.TileSize);
    }

    [Fact]
    public void Preset_json_without_tile_size_reads_as_automatic()
    {
        const string json = """
            [
              {
                "id": "old-upscale",
                "name": "Upscale",
                "targetFormat": "png",
                "upscale": {
                  "enabled": true,
                  "model": "4xLSDIRCompactC3",
                  "scale": 4
                }
              }
            ]
            """;

        var restored = JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset);
        Assert.NotNull(restored);
        Assert.Single(restored);
        Assert.Equal(0, restored[0].Upscale.TileSize);
    }
}
