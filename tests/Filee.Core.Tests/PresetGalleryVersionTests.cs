// The lowest Filee a shared preset.json needs (#1530): 2.5.0, the first with the gallery, unless the file has a field,
// format, extension or settings schema a later Filee added. 2.5.0 fails such a file (field.unknown and the like), so the
// gallery must not list it as installable there. A preset.json that targets a feature Juanvert removed (archive
// options, a palette/model/data format, a chemistry/mind-map/video extension) is refused outright instead, with the
// check's usual code, never derived a version and never a crash.

using System.Text.Json.Nodes;
using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Profiles;

namespace Filee.Core.Tests;

public sealed class PresetGalleryVersionTests
{
    /// <summary>
    /// The Photo preset as Filee 2.5.0 exported it: its settings schema and none of the fields added since, which an
    /// export of this Filee writes even when they are off.
    /// </summary>
    private static JsonObject AsTheFirstVersionWroteIt(ToolbarProfile? profile = null)
    {
        var root = GalleryFiles.Node(GalleryFiles.Bundle([GalleryFiles.Photo()], profile));
        root["settingsSchema"] = SharedPresetVersions.Schemas[0].Schema;
        var preset = root["presets"]![0]!.AsObject();
        foreach (var path in SharedPresetVersions.Fields.Keys.Select(p => p["presets[].".Length..].Split('.')))
        {
            var node = preset;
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

    private static void AssertRefused(JsonNode root, string code, string path)
    {
        var result = SharedBundleCheck.Check(GalleryFiles.Bytes(root));
        Assert.False(result.Ok, "expected " + code);
        Assert.Contains(result.Errors, e => e.Code == code && e.Path == path);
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
    [InlineData("image.rasterColours", "\"Terrain\"")]
    [InlineData("image.rasterColours", "\"Off\"")]
    [InlineData("image.rasterBands", "\"Split\"")]
    [InlineData("image.rasterBands", "\"Off\"")]
    public void A_preset_with_a_field_added_in_2_6_0_needs_2_6_0(string field, string value)
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), field, JsonNode.Parse(value));
        Assert.Equal("2.6.0", MinVersion(root));
    }

    [Theory]
    [InlineData("\"BACKUP\"")]
    [InlineData("\"\"")] // the field itself, even empty: the whole archive object is left out in Juanvert
    public void A_preset_with_archive_options_is_refused_in_juanvert(string value)
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "archive.isoVolumeLabel", JsonNode.Parse(value));
        AssertRefused(root, "field.left_out", "presets[0].archive");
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
    [InlineData("true")]
    [InlineData("false")] // the field itself, as with the 2.6.0 and 2.7.0 ones
    public void A_preset_with_remove_background_ai_needs_2_8_0(string value)
    {
        var root = AsTheFirstVersionWroteIt();
        PresetGalleryCheckTests.Set(root["presets"]![0]!.AsObject(), "image.removeBackgroundAi", JsonNode.Parse(value));
        Assert.Equal("2.8.0", MinVersion(root));
    }

    [Theory]
    [InlineData("gpl")] // a palette, added in 2.6.0 and removed in Juanvert
    [InlineData("smd")] // a game model
    [InlineData("nex")] // a data format
    public void A_preset_that_writes_a_format_juanvert_removed_is_refused(string target)
    {
        var root = AsTheFirstVersionWroteIt();
        root["presets"]![0]!["targetFormat"] = target;
        AssertRefused(root, "preset.target_unknown", "presets[0].targetFormat");
    }

    [Theory]
    [InlineData("hgt")] // a format added in 2.6.0
    [InlineData("xlsb")]
    [InlineData("jsp")] // an extension added in 2.6.0 to a format 2.5.0 knew
    [InlineData("CXLOG")]
    public void A_donut_with_an_extension_added_in_2_6_0_needs_2_6_0(string extension)
    {
        static ToolbarProfile Donut(params List<string> extensions) =>
            new() { Id = "d", Name = "D", Extensions = extensions, PresetIds = ["insta"], BackPresetIds = [] };
        Assert.Equal("2.5.0", MinVersion(AsTheFirstVersionWroteIt(Donut("jpg"))));
        Assert.Equal("2.6.0", MinVersion(AsTheFirstVersionWroteIt(Donut("jpg", extension))));
    }

    [Theory]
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

    [Theory]
    [InlineData("fa")] // a FASTA extension, added in 2.6.0 and removed in Juanvert
    [InlineData("skill")]
    [InlineData("mol")] // a chemistry format, added in 2.7.0
    [InlineData("xmind")] // a mind map
    [InlineData("trp")] // a TS video extension (#1649)
    [InlineData("ts")]
    public void A_donut_with_an_extension_juanvert_removed_is_refused(string extension)
    {
        var donut = new ToolbarProfile { Id = "d", Name = "D", Extensions = ["jpg", extension], PresetIds = ["insta"], BackPresetIds = [] };
        AssertRefused(AsTheFirstVersionWroteIt(donut), "profile.extension_unknown", "profiles[0].extensions");
    }

    [Fact]
    public void A_preset_with_a_settings_schema_newer_than_2_5_0_reads_needs_2_6_0()
    {
        var root = AsTheFirstVersionWroteIt();
        root["settingsSchema"] = SharedPresetVersions.Schemas[0].Schema + 1;
        Assert.Equal("2.6.0", MinVersion(root));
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
        // The allow-list had this many fields before the ones listed in SharedPresetVersions.Fields; one added since
        // must be listed there with the version it ships in, or the gallery lists presets with it as installable on
        // Filee that fails them. Juanvert's allow-list is smaller than 2.5.0's (the media, archive and CAD objects
        // are single left-out tombstones now), so the baseline is Juanvert's, not 2.5.0's 249.
        const int fieldsBeforeTheListedAdditions = 188;
        Assert.Equal(fieldsBeforeTheListedAdditions, SharedPresetRules.Paths(SharedPresetRules.BundleFields).Count() - SharedPresetVersions.Fields.Count);
    }
}
