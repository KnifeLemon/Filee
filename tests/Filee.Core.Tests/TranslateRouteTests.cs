using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using Xunit;

namespace Filee.Core.Tests;

public class TranslateRouteTests
{
    private sealed class DummyTranslateConverter : IConverter
    {
        public string Id => "translator";
        public string DisplayName => "Translator";
        public int MaxParallelism => 1;

        public IReadOnlyList<ConversionEdge> Edges { get; } =
        [
            new("epub", "epub", Cost: 10, Translate: true),
            new("md", "md", Cost: 10, Translate: true),
            new("txt", "txt", Cost: 10, Translate: true),
            new("docx", "docx", Cost: 10, Translate: true),
            new("epub", "docx", Cost: 12, Translate: true),
        ];

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([step.Output.Allocate(step.To) ?? ""]);

        public EngineStatus GetStatus() => EngineStatus.Available("Translate", "1.0");
    }

    [Fact]
    public void BuiltIn_translate_preset_is_gone_in_juanvert()
    {
        // Translation was cut with its engine: no built-in preset, and the id stays on the removed list so the
        // prune of an old library (schema 143) recognizes the preset an older Filee saved.
        Assert.Null(BuiltInData.CreatePresets().FirstOrDefault(p => p.Id == "translate"));
        Assert.Contains(BuiltInData.RemovedBuiltInPresets, p => p.Id == "translate");
    }

    [Theory]
    [InlineData("epub", false)]
    [InlineData("md", false)]
    [InlineData("txt", false)]
    [InlineData("docx", false)]
    [InlineData("pdf", false)]
    [InlineData("json", false)]
    [InlineData("yaml", false)]
    [InlineData("srt", false)]
    [InlineData("vtt", false)]
    [InlineData("png", false)]
    [InlineData("mp4", false)]
    [InlineData("zip", false)]
    public void TranslatesDocument_is_off_since_translation_was_cut(string format, bool expected)
    {
        var preset = new Preset
        {
            Id = "test-translate",
            Translate = { Enabled = true, TargetLanguage = "hi" }
        };

        Assert.Equal(expected, preset.TranslatesDocument(format));
    }

    [Fact]
    public void RoutePlanner_routes_to_translator_when_translate_flag_is_true()
    {
        var planner = new RoutePlanner([new DummyTranslateConverter()]);

        // Regular route without translate should return null (translate edges are excluded from normal routes)
        var normalRoute = planner.Plan("epub", "epub", translate: false);
        Assert.Null(normalRoute);

        // With translate: true, it finds the route
        var translateRoute = planner.Plan("epub", "epub", translate: true);
        Assert.NotNull(translateRoute);
        Assert.Equal("translator", translateRoute.Steps[0].Converter.Id);
        Assert.True(translateRoute.Steps[0].Translate);
    }

    [Fact]
    public void Fresh_install_profiles_offer_no_translate_slice()
    {
        var profiles = BuiltInData.CreateProfiles();
        Assert.All(profiles, profile =>
        {
            Assert.DoesNotContain("translate", profile.PresetIds);
            Assert.DoesNotContain("translate", profile.BackPresetIds ?? []);
        });
        // The donuts that used to offer it on their back face: ebooks and hwp are gone, text and office stay.
        Assert.DoesNotContain(profiles, p => p.Id is "ebooks" or "hwp");
        Assert.Contains(profiles, p => p.Id == "text");
        Assert.Contains(profiles, p => p.Id == "office");
    }
}
