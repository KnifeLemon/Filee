using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class PageRangeTests
{
    [Theory]
    [InlineData("", 5, new[] { 0, 1, 2, 3, 4 })]
    [InlineData("2", 5, new[] { 1 })]
    [InlineData("2-4", 5, new[] { 1, 2, 3 })]
    [InlineData("4-", 5, new[] { 3, 4 })]
    [InlineData("-2", 5, new[] { 0, 1 })]
    [InlineData("5,1, 3", 5, new[] { 0, 2, 4 })]
    [InlineData("4-2", 5, new[] { 1, 2, 3 })]
    [InlineData("9-12", 5, new[] { 0, 1, 2, 3, 4 })] // nothing valid → everything
    [InlineData("x, 2", 5, new[] { 1 })]
    public void Parses_ranges(string expression, int pages, int[] expected) =>
        Assert.Equal(expected, PageRange.Parse(expression, pages));

    // What Parse has always returned, kept as it is now that one file per range (#1832) reads the same parts.
    [Theory]
    [InlineData("   ", 4, new[] { 0, 1, 2, 3 })]
    [InlineData("5-", 7, new[] { 4, 5, 6 })]
    [InlineData("-5", 7, new[] { 0, 1, 2, 3, 4 })]
    [InlineData("0", 3, new[] { 0, 1, 2 })] // no page 0 → everything
    [InlineData("3-1", 5, new[] { 0, 1, 2 })]
    [InlineData("4-9", 5, new[] { 3, 4 })]
    [InlineData("2, 6-9", 5, new[] { 1 })]
    [InlineData("3, 1-4, 3, 2-3", 5, new[] { 0, 1, 2, 3 })]
    [InlineData("abc, 2, 4-x, 1--3, 5", 5, new[] { 1, 4 })]
    [InlineData("abc, x-y", 3, new[] { 0, 1, 2 })]
    [InlineData("1-3", 0, new int[0])]
    public void Parse_reads_as_it_always_has(string expression, int pages, int[] expected) =>
        Assert.Equal(expected, PageRange.Parse(expression, pages));

    [Fact]
    public void Parse_costs_only_the_pages_chosen() =>
        Assert.Equal([0], PageRange.Parse("1", int.MaxValue));

    // #2298: odd, even and reverse, the same words in every language.
    [Theory]
    [InlineData("odd", 5, new[] { 0, 2, 4 })]
    [InlineData("even", 5, new[] { 1, 3 })]
    [InlineData("EVEN", 6, new[] { 1, 3, 5 })]
    [InlineData("2-5 odd", 6, new[] { 2, 4 })] // the odd pages of the span: 3 and 5
    [InlineData("odd 2-5", 6, new[] { 2, 4 })]
    [InlineData("1-4 even, 6", 7, new[] { 1, 3, 5 })]
    [InlineData("odd even", 3, new[] { 0, 1, 2 })]
    [InlineData("reverse", 3, new[] { 0, 1, 2 })] // Parse keeps page order; Ordered turns it round
    [InlineData("2-3 reverse", 5, new[] { 1, 2 })]
    [InlineData("odd, banana", 3, new[] { 0, 2 })] // another word is ignored, like any invalid part
    [InlineData("even", 1, new[] { 0 })] // no even page: every page, like any range that picks nothing
    public void Parses_page_words(string expression, int pages, int[] expected) =>
        Assert.Equal(expected, PageRange.Parse(expression, pages));

    [Theory]
    [InlineData("reverse", 4, new[] { 3, 2, 1, 0 })]
    [InlineData("1-10 reverse", 4, new[] { 3, 2, 1, 0 })]
    [InlineData("2-3, reverse", 5, new[] { 2, 1 })] // a part of its own turns the whole range
    [InlineData("odd reverse", 5, new[] { 4, 2, 0 })]
    [InlineData("Reverse even", 6, new[] { 5, 3, 1 })]
    [InlineData("2-3", 5, new[] { 1, 2 })]
    [InlineData("", 3, new[] { 0, 1, 2 })]
    public void Orders_reversed_ranges_last_page_first(string expression, int pages, int[] expected) =>
        Assert.Equal(expected, PageRange.Ordered(expression, pages));

    [Theory]
    [InlineData("1-6 odd, 7-10", 10, "0 2 4|6 7 8 9")]
    [InlineData("odd, even", 5, "0 2 4|1 3")]
    [InlineData("2 odd, 3", 5, "2")] // no odd page in the first part: no file of it
    [InlineData("1-3, 4-5 reverse", 5, "2 1 0|4 3")] // one reverse turns every file
    [InlineData("1-3, reverse", 5, "2 1 0")]
    [InlineData("reverse", 3, "2 1 0")]
    public void One_file_per_range_takes_page_words(string expression, int pages, string files) =>
        Assert.Equal(files, string.Join('|', PageRange.Parts(expression, pages).Select(part => string.Join(' ', part))));

    // A preset saves the range as typed, so Parse reads what Check accepts, not only ASCII.
    [Theory]
    [InlineData("١-٣", 5, "0 1 2")] // Arabic-Indic digits
    [InlineData("1，3", 5, "0|2")] // full-width comma
    [InlineData("२–४ odd", 5, "2")] // Devanagari digits, en dash: the odd page of 2-4
    [InlineData("1-2、 ٤ reverse", 5, "1 0|3")] // ideographic comma; reverse turns each part
    [InlineData("１—３، 5", 5, "0 1 2|4")] // full-width digits, em dash, Arabic comma
    public void Reads_the_digits_dashes_and_commas_Check_accepts(string expression, int pages, string files)
    {
        Assert.Equal(files, string.Join('|', PageRange.Parts(expression, pages).Select(part => string.Join(' ', part))));
        Assert.Equal(files.Replace('|', ' ').Split(' ').Select(int.Parse).Order(), PageRange.Parse(expression, pages));
    }

    [Fact]
    public void Ordered_reads_native_digits_too() =>
        Assert.Equal([2, 1, 0], PageRange.Ordered("١-٣ reverse", 5));

    [Fact]
    public void Split_parts_of_a_reversed_range_start_at_the_last_page() =>
        Assert.Equal([[4, 3], [2, 1], [0]], PageGroups.Of("reverse", 5, new Presets.PdfOptions { SplitPages = true, SplitEvery = 2 }));

    [Theory]
    [InlineData("odd", 5, 3)]
    [InlineData("even", 5, 2)]
    [InlineData("reverse", 5, 5)]
    [InlineData("1-4 odd, 9", 10, 3)]
    [InlineData("１－４ even", 10, 2)] // full-width digits and dash
    public void Checks_page_words(string expression, int pages, int count)
    {
        var check = PageRange.Check(expression, pages);
        Assert.True(check.IsValid, expression);
        Assert.Equal(count, check.Pages);
    }

    [Theory]
    [InlineData("odds")]
    [InlineData("impair")] // the words stay English in every UI language
    [InlineData("1-3 banana")]
    [InlineData("odd, x")]
    public void Refuses_other_words(string expression) =>
        Assert.Equal(PageRangeProblem.Invalid, PageRange.Check(expression, 10).Problem);

    [Theory]
    [InlineData("odd", true)]
    [InlineData("1-3 Reverse", true)]
    [InlineData("1-3, 5", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Knows_a_range_with_words(string? expression, bool words) =>
        Assert.Equal(words, PageRange.UsesWords(expression));
}

public class FormatRegistryTests
{
    [Theory]
    [InlineData("a.JPEG", "jpg")]
    [InlineData("b.tif", "tiff")]
    [InlineData("c.HWPX", "hwpx")]
    [InlineData(".md", "md")]
    [InlineData("DSCF0001.HIF", "heic")] // Fujifilm's HEIF
    [InlineData("anim.apng", "apng")]
    [InlineData("scan.dicom", "dcm")]
    [InlineData("texture.rgb", "sgi")]
    [InlineData("archive.001", "split")]
    [InlineData("archive.7z.001", "split")]
    [InlineData("archive.zip.001", "split")]
    [InlineData("archive.tar.001", "split")]
    [InlineData("sketch.kra~", "kra")] // Krita's backup of the previous save
    [InlineData("template.ait", "ai")] // Adobe Illustrator template
    [InlineData("my-skill.skill", "zip")] // AI agent skill package
    [InlineData("MY-SKILL.SKILL", "zip")]
    public void Detects_formats(string path, string id) => Assert.Equal(id, FormatRegistry.Detect(path)?.Id);

    [Fact]
    public void Unknown_extension_is_null() => Assert.Null(FormatRegistry.Detect("x.xyz"));

    [Fact]
    public void Extensions_are_unique() =>
        Assert.Equal(
            FormatRegistry.Known.Where(f => f.Readable).SelectMany(f => f.Extensions).Count(),
            FormatRegistry.Known.Where(f => f.Readable).SelectMany(f => f.Extensions).Distinct(StringComparer.OrdinalIgnoreCase).Count());
}

public class BuiltInDataTests
{
    [Fact]
    public void Profiles_only_reference_existing_presets()
    {
        var ids = BuiltInData.CreatePresets().Select(p => p.Id).ToHashSet();
        foreach (var profile in BuiltInData.CreateProfiles())
            Assert.All(profile.PresetIds, id => Assert.Contains(id, ids));
    }

    [Theory]
    [InlineData("\"left90\"", ImageRotation.Left90)]
    [InlineData("\"Rotate180\"", ImageRotation.Rotate180)]
    [InlineData("3", ImageRotation.Rotate180)]
    [InlineData("\"Left90, Rotate180\"", ImageRotation.None)] // flags OR'd into another value
    [InlineData("\"2\"", ImageRotation.None)] // a number in a string isn't a name
    [InlineData("\"Sideways\"", ImageRotation.None)]
    [InlineData("null", ImageRotation.None)]
    public void Saved_enum_values_are_read_by_name_and_anything_else_is_the_default(string json, ImageRotation expected)
    {
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new LenientEnumJsonConverter<ImageRotation>() } };
        Assert.Equal(expected, System.Text.Json.JsonSerializer.Deserialize<ImageRotation>(json, options));
    }

    [Fact]
    public void A_group_clone_keeps_its_kind_and_members()
    {
        var group = new Preset { Kind = PresetKind.Group, SubPresetIds = ["to-png", "to-jpg"] };
        var clone = group.Clone();
        Assert.True(clone.IsGroup);
        Assert.Equal(["to-png", "to-jpg"], clone.SubPresetIds);
        clone.SubPresetIds.Add("to-webp");
        Assert.Equal(2, group.SubPresetIds.Count); // a copy, not the same list
        Assert.False(new Preset { SubPresetIds = ["to-png"] }.IsGroup); // members alone don't make a group
    }

    [Fact]
    public void Built_in_groups_fan_out_existing_conversions_on_one_default_donut()
    {
        var presets = BuiltInData.CreatePresets().ToDictionary(p => p.Id);
        var groups = presets.Values.Where(p => p.IsGroup).ToList();
        Assert.NotEmpty(groups);
        foreach (var group in groups)
        {
            Assert.InRange(group.SubPresetIds.Count, 1, Preset.MaxSubPresets);
            Assert.All(group.SubPresetIds, id => Assert.False(presets[id].IsGroup, id));
        }
        Assert.Equal(["embroidery"], BuiltInData.CreateProfiles()
            .Where(p => p.PresetIds.Any(id => presets[id].IsGroup)).Select(p => p.Id));
    }

    [Fact]
    public void Only_compress_into_one_archive_presets_take_folders()
    {
        var presets = BuiltInData.CreatePresets().ToDictionary(p => p.Id);
        Assert.True(presets["zip-all"].PacksIntoOneArchive);
        Assert.False(presets["to-zip"].PacksIntoOneArchive); // one archive for each file
        Assert.False(presets["extract"].PacksIntoOneArchive); // a folder is no archive to pack into
        Assert.False(presets["to-pdf"].PacksIntoOneArchive);
        Assert.False(new Preset { TargetFormat = "pdf", Archive = { CombineIntoOne = true } }.PacksIntoOneArchive);
    }

    [Fact]
    public void Preset_ids_are_unique()
    {
        var presets = BuiltInData.CreatePresets();
        Assert.Equal(presets.Count, presets.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void Exactly_one_fallback_profile() =>
        Assert.Single(BuiltInData.CreateProfiles(), p => p.IsFallback);

    [Fact]
    public void Preset_targets_are_known_formats()
    {
        foreach (var preset in BuiltInData.CreatePresets())
        {
            if (preset.IsGroup)
                Assert.Equal(Preset.GroupTarget, preset.TargetFormat); // none an older Filee could run it with
            else if (preset.IsCopyToFolder)
                Assert.Equal(Preset.CopyTarget, preset.TargetFormat);
            else if (preset.IsAction)
                Assert.Equal(Preset.ActionTarget, preset.TargetFormat);
            else
                Assert.True(preset.TargetFormat == BuiltInData.SameAsSource || FormatRegistry.FindById(preset.TargetFormat) is not null, preset.Id);
        }
    }

    [Theory]
    [InlineData("mp4", "png", true)]
    [InlineData("mkv", "jpg", true)]
    [InlineData("mov", "webp", false)] // frames are PNG or JPG only
    [InlineData("mp4", "jpeg", false)] // a format id, not an extension
    [InlineData("gif", "png", false)] // a picture, not a video
    [InlineData("mp3", "png", false)]
    public void Every_frame_is_saved_for_videos_to_png_or_jpg(string source, string target, bool expected)
    {
        Assert.Equal(expected, new Preset { TargetFormat = target, Media = { SaveEveryFrame = true } }.SavesFramesOf(source));
        Assert.False(new Preset { TargetFormat = target }.SavesFramesOf(source));
    }

    [Fact]
    public void Extract_frames_preset_is_properly_configured()
    {
        var presets = BuiltInData.CreatePresets();
        var pngPreset = Assert.Single(presets, p => p.Id == "extract-frames-png" || p.NameKey == "preset.extract_frames_png");

        Assert.Equal("png", pngPreset.TargetFormat);
        Assert.True(pngPreset.Media.SaveEveryFrame);
        Assert.Equal(1, pngPreset.Media.FrameInterval);

        var jpgPreset = Assert.Single(presets, p => p.Id == "extract-frames-jpg" || p.NameKey == "preset.extract_frames_jpg");

        Assert.Equal("jpg", jpgPreset.TargetFormat);
        Assert.True(jpgPreset.Media.SaveEveryFrame);
        Assert.Equal(1, jpgPreset.Media.FrameInterval);
        Assert.Equal(90, jpgPreset.Image.Quality);

        // Ensure they are NOT added to any default donut profile to prevent accidental frame splitting
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
        {
            Assert.DoesNotContain(pngPreset.Id, profile.PresetIds);
            Assert.DoesNotContain(jpgPreset.Id, profile.PresetIds);
        }
    }
}
