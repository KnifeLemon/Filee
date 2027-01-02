// The lowest Filee a shared preset.json needs (#1530): 2.5.0, the first with the gallery, unless the file has a field,
// format, extension, tool or settings schema a later Filee added. 2.5.0 fails such a file (field.unknown and the like),
// so the gallery must not list it as installable there.

using System.Text.Json.Nodes;
using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;

namespace Filee.Core.Tests;

public sealed class PresetGalleryVersionTests
{
    /// <summary>
    /// The Photo preset as Filee 2.5.0 exported it: its settings schema and none of the fields added since, which an
    /// export of this Filee writes even when they are off.
    /// </summary>
    private static JsonObject AsTheFirstVersionWroteIt(ToolbarProfile? profile = null, Preset? preset = null)
    {
        var root = GalleryFiles.Node(GalleryFiles.Bundle([preset ?? GalleryFiles.Photo()], profile));
        root["settingsSchema"] = SharedPresetVersions.Schemas[0].Schema;
        var written = root["presets"]![0]!.AsObject();
        foreach (var path in SharedPresetVersions.Fields.Keys.Select(p => p["presets[].".Length..].Split('.')))
        {
            var node = written;
            foreach (var part in path[..^1])
                node = node?[part] as JsonObject;
            node?.Remove(path[^1]);
        }
        return root;
    }

    private static string MinVersion(JsonNode root)
    {
        var result = SharedBundleCheck.Check(GalleryFiles.Bytes(root));
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        return result.Derived!.MinVersion;
    }

    [Fact]
    public void A_preset_with_only_the_fields_of_2_5_0_needs_2_5_0()
    {
        Assert.Equal("2.5.0", MinVersion(AsTheFirstVersionWroteIt()));
    }

    [Fact]
    public void A_preset_from_before_settings_schemas_needs_2_5_0()
    {
        var root = AsTheFirstVersionWroteIt();
        root.Remove("settingsSchema");
        Assert.Equal("2.5.0", MinVersion(root));
    }

    [Theory]
    [InlineData("media.turnUpright", "true")]
    [InlineData("media.turnUpright", "false")] // 2.5.0 fails the field itself, whatever its value
    [InlineData("media.clip.music.loop", "true")]
    [InlineData("media.dvd", "null")]
    [InlineData("image.rasterColours", "\"Terrain\"")]
    [InlineData("image.rasterColours", "\"Off\"")]
    [InlineData("image.rasterBands", "\"Split\"")]
    [InlineData("image.rasterBands", "\"Off\"")]
    [InlineData("archive.isoVolumeLabel", "\"BACKUP\"")]
    [InlineData("archive.isoVolumeLabel", "\"\"")]
    public void A_preset_with_a_field_added_in_2_6_0_needs_2_6_0(string field, string value)
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), field, JsonNode.Parse(value));
        Assert.Equal("2.6.0", MinVersion(root));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void A_preset_with_blank_page_between_files_option_needs_2_7_0(string value)
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "pdf.insertBlankPageBetweenFiles", JsonNode.Parse(value));
        Assert.Equal("2.7.0", MinVersion(root));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")] // the field itself, as with the 2.6.0 ones
    public void A_preset_with_one_file_per_range_needs_2_7_0(string value)
    {
        var root = AsTheFirstVersionWroteIt();
        Assert.NotEqual("2.7.0", MinVersion(root));
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "pdf.splitRanges", JsonNode.Parse(value));
        Assert.Equal("2.7.0", MinVersion(root));
    }

    [Theory]
    [InlineData("gpl")]
    [InlineData("smd")]
    [InlineData("nex")]
    public void A_preset_that_writes_a_format_added_in_2_6_0_needs_2_6_0(string target)
    {
        var root = AsTheFirstVersionWroteIt();
        root["presets"]![0]!["targetFormat"] = target;
        Assert.Equal("2.6.0", MinVersion(root));
    }

    /// <summary>Embroidery was read before 2.8.0, never written: 2.7.0 fails the target, but knows the extension.</summary>
    [Theory]
    [InlineData("dst", "2.5.0")]
    [InlineData("jef", "2.6.0")]
    [InlineData("pes", "2.6.0")]
    public void A_preset_that_writes_embroidery_needs_2_8_0_and_a_donut_for_it_does_not(string format, string donutNeeds)
    {
        var donut = new ToolbarProfile { Id = "d", Name = "D", Extensions = [format], PresetIds = ["insta"], BackPresetIds = [] };
        Assert.Equal(donutNeeds, MinVersion(AsTheFirstVersionWroteIt(donut)));

        var root = AsTheFirstVersionWroteIt();
        root["presets"]![0]!["targetFormat"] = format;
        Assert.Equal("2.8.0", MinVersion(root));
    }

    [Theory]
    [InlineData("hgt")] // a format added in 2.6.0
    [InlineData("fa")]
    [InlineData("xlsb")]
    [InlineData("jsp")] // an extension added in 2.6.0 to a format 2.5.0 knew
    [InlineData("CXLOG")]
    [InlineData("skill")]
    public void A_donut_with_an_extension_added_in_2_6_0_needs_2_6_0(string extension)
    {
        static ToolbarProfile Donut(params List<string> extensions) =>
            new() { Id = "d", Name = "D", Extensions = extensions, PresetIds = ["insta"], BackPresetIds = [] };
        Assert.Equal("2.5.0", MinVersion(AsTheFirstVersionWroteIt(Donut("jpg"))));
        Assert.Equal("2.6.0", MinVersion(AsTheFirstVersionWroteIt(Donut("jpg", extension))));
    }

    [Theory]
    [InlineData("mol")] // a format added in 2.7.0
    [InlineData("xmind")]
    [InlineData("jsx")] // an extension added in 2.7.0 to a format 2.6.0 knew
    public void A_donut_with_an_extension_added_in_2_7_0_needs_2_7_0(string extension)
    {
        var donut = new ToolbarProfile { Id = "d", Name = "D", Extensions = ["jpg", extension], PresetIds = ["insta"], BackPresetIds = [] };
        Assert.Equal("2.7.0", MinVersion(AsTheFirstVersionWroteIt(donut)));
    }

    /// <summary>.tsx is an extension added in 2.8.0 to a format 2.7.0 knew.</summary>
    [Fact]
    public void A_donut_with_tsx_needs_2_8_0()
    {
        var donut = new ToolbarProfile { Id = "d", Name = "D", Extensions = ["jpg", "tsx"], PresetIds = ["insta"], BackPresetIds = [] };
        Assert.Equal("2.8.0", MinVersion(AsTheFirstVersionWroteIt(donut)));
    }

    /// <summary>.trp (#1649) is a TS extension 2.6.0 refuses (profile.extension_unknown).</summary>
    [Fact]
    public void A_donut_with_trp_needs_2_7_0()
    {
        var donut = new ToolbarProfile { Id = "d", Name = "D", Extensions = ["mp4", "trp"], PresetIds = ["insta"], BackPresetIds = [] };
        Assert.Equal("2.7.0", MinVersion(AsTheFirstVersionWroteIt(donut)));
    }

    [Fact]
    public void A_tool_added_after_2_5_0_needs_the_filee_it_came_with()
    {
        // Clean came with 2.7.0, Shift dates (#2094) with 2.8.0 and Cover art (#2260) with 2.9.0: an older Filee fails
        // a tool it doesn't know (preset.tool_not_allowed).
        var coverArt = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CoverArtId);
        Assert.Equal("2.9.0", MinVersion(AsTheFirstVersionWroteIt(preset: coverArt)));
        var shiftDates = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);
        Assert.Equal("2.8.0", MinVersion(AsTheFirstVersionWroteIt(preset: shiftDates)));
        var clean = BuiltInData.CreatePresets().Single(p => p.IsCleanTool);
        Assert.Equal("2.7.0", MinVersion(AsTheFirstVersionWroteIt(preset: clean)));
        var metadata = BuiltInData.CreatePresets().Single(p => p.IsMetadataTool);
        Assert.Equal("2.5.0", MinVersion(AsTheFirstVersionWroteIt(preset: metadata)));
    }

    [Fact]
    public void A_tool_added_to_the_allow_list_says_which_filee_first_reads_it()
    {
        // 2.5.0 shared these nine tools (the crop twice, as null and "crop"); one added since must be listed in
        // SharedPresetVersions.Tools with the version it ships in.
        const int toolsIn2_5_0 = 9;
        Assert.Equal(toolsIn2_5_0, SharedPresetRules.Tools.Count - SharedPresetVersions.Tools.Count);
        Assert.All(SharedPresetVersions.Tools.Keys, tool => Assert.Contains(tool, SharedPresetRules.Tools));
    }

    [Fact]
    public void A_preset_with_a_settings_schema_newer_than_2_5_0_reads_needs_2_6_0()
    {
        var root = AsTheFirstVersionWroteIt();
        root["settingsSchema"] = SharedPresetVersions.Schemas[0].Schema + 1;
        Assert.Equal("2.6.0", MinVersion(root));
    }

    [Fact]
    public void A_preset_with_clip_music_songs_needs_2_7_0()
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "media.clip.music.songs", JsonNode.Parse("[]"));
        Assert.Equal("2.7.0", MinVersion(root));
    }

    [Fact]
    public void A_booklet_preset_needs_the_next_version()
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "pdf.sheetOrder", JsonValue.Create("Booklet"));
        Assert.Equal(SharedPresetVersions.BookletOrder, MinVersion(root));
    }

    [Fact]
    public void A_preset_that_interleaves_backs_needs_the_next_version()
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "pdf.interleaveBacks", JsonValue.Create(true));
        Assert.Equal(SharedPresetVersions.Fields["presets[].pdf.interleaveBacks"], MinVersion(root));
    }

    [Theory]
    [InlineData("Hap")]
    [InlineData("HapAlpha")]
    [InlineData("HapQ")]
    public void A_preset_with_a_hap_video_codec_needs_2_7_0(string codec)
    {
        var root = AsTheFirstVersionWroteIt();
        root["presets"]![0]!["targetFormat"] = "mov";
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "media.videoCodec", JsonValue.Create(codec));
        Assert.Equal("2.7.0", MinVersion(root));
    }

    [Theory]
    [InlineData("Automatic")]
    [InlineData("AlwaysSdr")]
    [InlineData("KeepHdr")]
    public void A_preset_with_the_HDR_choice_needs_the_next_version(string choice)
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "media.hdrVideo", JsonValue.Create(choice));
        Assert.Equal(SharedPresetVersions.Next, MinVersion(root));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void A_preset_that_adds_or_burns_subtitles_needs_the_next_version(string value)
    {
        foreach (var field in new[] { "media.addSubtitles", "media.burnSubtitles" })
        {
            var root = AsTheFirstVersionWroteIt();
            PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), field, JsonNode.Parse(value));
            Assert.Equal(SharedPresetVersions.Next, MinVersion(root));
        }
    }

    [Fact]
    public void Every_listed_field_format_and_extension_is_one_the_app_knows()
    {
        var paths = SharedPresetRules.Paths(SharedPresetRules.BundleFields).Select(p => p.Path).ToHashSet(StringComparer.Ordinal);
        Assert.All(SharedPresetVersions.Fields.Keys, field => Assert.Contains(field, paths));
        Assert.All(SharedPresetVersions.Formats.Keys, id => Assert.NotNull(FormatRegistry.FindById(id)));
        Assert.All(SharedPresetVersions.Extensions.Keys, extension =>
            Assert.DoesNotContain(Assert.IsType<FileFormat>(FormatRegistry.FindByExtension(extension)).Id, SharedPresetVersions.Formats.Keys));
    }

    [Fact]
    public void A_field_added_to_the_allow_list_says_which_filee_first_reads_it()
    {
        // The allow-list of 2.5.0 had this many fields; one added since must be listed in SharedPresetVersions.Fields with
        // the version it ships in, or the gallery lists presets with it as installable on Filee that fails them.
        const int fieldsIn2_5_0 = 249;
        Assert.Equal(fieldsIn2_5_0, SharedPresetRules.Paths(SharedPresetRules.BundleFields).Count() - SharedPresetVersions.Fields.Count);
    }
}
