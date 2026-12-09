// "Clean": the conversion the tool becomes, how it is saved, and the tool arriving in libraries from before it
// (settings schema 120).

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Redaction;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class CleanToolTests
{
    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanId);

    private static RoutePlanner Planner() => new([new SameFormat()]);

    /// <summary>A converter that writes every picture format and PDF as itself, as the real engines do.</summary>
    private sealed class SameFormat : IConverter
    {
        public string Id => "same";
        public string DisplayName => "Same";
        public int MaxParallelism => 1;
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new("png", "png"), new("jpg", "jpg"), new("pdf", "pdf")];
        public EngineStatus GetStatus() => EngineStatus.Available();
        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    [Fact]
    public void The_tool_is_built_in_names_copies_dot_clean_and_is_on_no_donut()
    {
        var tool = Tool();
        Assert.True(tool.IsCleanTool);
        Assert.Equal("{name}.clean", tool.Output.FileNamePattern);
        Assert.Equal(CleanMode.Auto, tool.Clean!.Mode);
        Assert.Equal(HideStyle.Box, tool.Clean!.Style);
        Assert.DoesNotContain(BuiltInData.CreateProfiles(), p => p.PresetIds.Contains(tool.Id) || p.BackPresetIds?.Contains(tool.Id) == true);
    }

    [Theory]
    [InlineData("png", true)]
    [InlineData("jpg", true)]
    [InlineData("pdf", true)]
    [InlineData("docx", false)]
    [InlineData("mp4", false)]
    public void Pictures_and_pdfs_can_be_cleaned(string format, bool can) => Assert.Equal(can, CleanTool.CanClean(format));

    [Fact]
    public void A_picture_becomes_a_conversion_with_its_boxes_without_metadata()
    {
        var tool = Tool();
        tool.Image.KeepMetadata = true; // even a tool edited to keep it
        tool.Output.OnlyIfSmaller = true;
        var areas = new[] { new HiddenArea { X = 0.1, Y = 0.1, Width = 0.2, Height = 0.05 }, new HiddenArea { X = 2, Y = 2, Width = 1, Height = 1 } };
        var conversion = CleanTool.ConversionOf(tool, "png", Planner(), areas, targetBytes: 200_000);

        Assert.Equal(PresetKind.Convert, conversion.Kind);
        Assert.Null(conversion.Tool);
        Assert.Equal(BuiltInData.SameAsSource, conversion.TargetFormat);
        var area = Assert.Single(conversion.Image.HiddenAreas!); // the one off the picture is gone
        Assert.Equal(HideStyle.Box, area.Style);
        Assert.False(conversion.Image.KeepMetadata);
        Assert.False(conversion.Output.OnlyIfSmaller);
        Assert.False(conversion.Output.ReplaceOriginal);
        Assert.Equal(200_000, conversion.Image.TargetSizeBytes);
        Assert.False(conversion.Pdf.RemoveMetadata);
        Assert.True(tool.IsCleanTool, "the tool itself is left as it is");
    }

    [Fact]
    public void A_pdf_takes_out_the_reviewed_parts_and_is_never_shrunk()
    {
        var tool = Tool();
        tool.Clean!.Style = HideStyle.Pixelate;
        tool.Clean!.TargetSize = "100 KB";
        PdfPageArea[] reviewed =
        [
            new() { Page = 2, Area = new HiddenArea { X = 0.5, Y = 0.5, Width = 0.1, Height = 0.1 } },
            new() { Page = 0, Area = new HiddenArea { X = 2, Y = 2, Width = 1, Height = 1 } }, // off the page
        ];
        var conversion = CleanTool.ConversionOf(tool, "pdf", Planner(), null, 100_000, reviewed);
        Assert.Equal("pdf", conversion.TargetFormat);
        Assert.True(conversion.Pdf.RemoveMetadata);
        Assert.Equal(PdfCompression.None, conversion.Pdf.Compression);
        Assert.Null(conversion.Image.TargetSizeBytes); // a size typed for pictures never reaches a PDF
        var redact = Assert.IsType<PdfRedaction>(conversion.Pdf.Redact);
        Assert.Equal(HideStyle.Pixelate, redact.Style);
        Assert.Equal(2, Assert.Single(redact.Areas).Page);

        // A copy of the conversion doesn't share its parts.
        var copy = conversion.Clone();
        copy.Pdf.Redact!.Areas.Clear();
        Assert.Single(conversion.Pdf.Redact!.Areas);

        // Nothing reviewed: only the metadata goes.
        Assert.Null(CleanTool.ConversionOf(tool, "pdf", Planner(), null).Pdf.Redact);
    }

    [Fact]
    public void Remembered_choices_survive_a_save()
    {
        var tool = Tool();
        CleanTool.Remember(tool, CleanMode.Manual, HideStyle.Blur, " 200 KB ");
        tool.Clean!.DisabledDetectors = ["high-entropy"];
        var json = JsonSerializer.Serialize(tool, FileeJsonContext.Default.Preset);
        var read = JsonSerializer.Deserialize(json, FileeJsonContext.Default.Preset)!;
        Assert.Equal(CleanMode.Manual, read.Clean!.Mode);
        Assert.Equal(HideStyle.Blur, read.Clean!.Style);
        Assert.Equal("200 KB", read.Clean!.TargetSize);
        Assert.Equal(["high-entropy"], read.Clean!.DisabledDetectors);
    }

    [Fact]
    public void Only_the_clean_tool_writes_its_options()
    {
        // A shared preset writes every field: one "clean" on every preset would ask every installer for the release
        // that brought Clean.
        foreach (var preset in BuiltInData.CreatePresets().Where(p => p.Id != BuiltInData.CleanId))
            Assert.DoesNotContain("\"clean\"", JsonSerializer.Serialize(preset, FileeJsonContext.Default.Preset));
        Assert.Contains("\"clean\"", JsonSerializer.Serialize(Tool(), FileeJsonContext.Default.Preset));
        Assert.Null(CleanTool.ConversionOf(Tool(), "png", Planner(), []).Clean);
    }

    [Fact]
    public void A_tool_saved_without_options_gets_them()
    {
        var tool = Tool();
        tool.Clean = null;
        Assert.Equal(CleanMode.Auto, CleanTool.OptionsOf(tool).Mode);
        Assert.NotNull(tool.Clean);
    }

    [Fact]
    public void A_mode_from_a_newer_filee_reads_as_auto()
    {
        var read = JsonSerializer.Deserialize("""{"id":"x","clean":{"mode":"Magic"}}""", FileeJsonContext.Default.Preset)!;
        Assert.Equal(CleanMode.Auto, read.Clean!.Mode);
    }

    [Fact]
    public void Suggestions_are_parts_of_the_picture_in_the_style_asked_for()
    {
        var page = new RecognizedPage(1000, 100, [new TextLine([new TextWord("me@x.io", new TextBox(100, 40, 100, 20))])]);
        var (hit, area) = Assert.Single(CleanTool.Suggest(page, PiiDetectors.All, HideStyle.Blur));
        Assert.Equal(PiiKind.Email, hit.Kind);
        Assert.Equal(HideStyle.Blur, area.Style);
        Assert.InRange(area.X, 0.09, 0.1);
    }

    [Fact]
    public void A_library_from_before_gets_the_tool_after_pixelate_blur_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets().Where(p => p.Id != BuiltInData.CleanId).ToList();
        var profiles = BuiltInData.CreateProfiles();
        var before = JsonSerializer.Serialize(profiles, FileeJsonContext.Default.ListToolbarProfile);

        Assert.True(SettingsMigrations.ApplyToLibrary(119, presets, profiles));
        var at = presets.FindIndex(p => p.Id == BuiltInData.CleanId);
        Assert.Equal("tool-hide", presets[at - 1].Id);
        Assert.Equal(before, JsonSerializer.Serialize(profiles, FileeJsonContext.Default.ListToolbarProfile));

        // Run again: nothing more.
        var count = presets.Count;
        SettingsMigrations.ApplyToLibrary(119, presets, profiles);
        Assert.Equal(count, presets.Count);
    }
}
