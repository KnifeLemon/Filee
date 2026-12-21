// Fields and grades of every format Juanvert knows (#844, cut down to the Juanvert scope: documents, PDF, images,
// spreadsheets and Markdown): the table is complete, and IsShown hides a format only when every field it belongs
// to can be turned off and is off. The cad, model3d, font, video-pro and audio-pro fields went with their formats.
//
// The id lists below are pinned on purpose (#844): adding a format or changing a grade or field must update them, so the
// change shows up in review. They are written out here, not computed from FormatFields.

using Filee.Core.Formats;

namespace Filee.Core.Tests;

public class FormatFieldsTests
{
    private static readonly FileFormat[] Formats = [.. FormatRegistry.Known.Where(f => f.Id != FormatRegistry.Folder)];

    private static readonly string[] TurnOffFields =
        ["geo", "game", "design", "science", "developer", "writing", "legacy"];

    private static HashSet<string> Off(params string[] fields) => new(fields);

    private static string[] Hidden(IReadOnlySet<string> turnedOff) =>
        [.. Formats.Where(f => !FormatFields.IsShown(f.Id, turnedOff)).Select(f => f.Id).Order(StringComparer.Ordinal)];

    private static string[] Sorted(string[] ids) => [.. ids.Order(StringComparer.Ordinal)];

    // Every specialist and legacy format.
    private static readonly string[] HiddenWithEverythingOff =
    [
        "602", "adoc", "ai", "ani", "blp", "cal", "cdr", "cgm", "cur", "cwk", "dbk", "dcm", "dds", "dot",
        "eps", "exr", "fits", "fodg", "fodp", "fods", "fodt", "hdr", "hgt", "icns", "ilbm", "ipynb", "jp2", "kra",
        "lwp", "man", "mcw", "mediawiki", "miff", "mng", "omv", "org", "pam", "pcd", "pcx", "pdn", "pfm", "ppm",
        "ps", "psb", "psd", "psw", "qoi", "ras", "raw", "rst", "sda", "sdc", "sdw", "sgi", "tex", "textile",
        "typ", "vtf", "wbmp", "wmf", "wpd", "xbm", "xcf", "xlt", "xpm"
    ];

    public static TheoryData<string, string[]> HiddenWithOneFieldOff => new()
    {
        { "geo", ["hgt"] },
        { "game", ["blp", "dds", "vtf"] },
        { "design", ["ai", "cdr", "eps", "exr", "hdr", "kra", "pdn", "ps", "psb", "psd", "raw", "xcf"] },
        { "science", ["dcm", "fits", "omv"] },
        { "developer", ["ani", "cur", "fodg", "fodp", "fods", "fodt", "icns", "man", "miff", "pam", "pfm", "ppm", "qoi", "xbm", "xpm"] },
        { "writing", ["adoc", "cgm", "dbk", "mediawiki", "org", "rst", "tex", "textile", "typ"] },
        { "legacy", ["602", "cal", "cwk", "dot", "lwp", "mcw", "mng", "pcx", "psw", "ras", "sda", "sdc", "sdw", "sgi", "wbmp", "wmf", "wpd", "xlt"] },
    };

    public static TheoryData<string, string[]> FieldMembers => new()
    {
        { "geo", ["hgt"] },
        { "game", ["blp", "dds", "ilbm", "tga", "vtf"] },
        { "design", ["ai", "cdr", "eps", "exr", "hdr", "jp2", "kra", "pcd", "pdn", "ps", "psb", "psd", "raw", "xcf"] },
        { "science", ["dcm", "fits", "ipynb", "jp2", "omv"] },
        { "developer", ["ani", "cur", "fodg", "fodp", "fods", "fodt", "icns", "ipynb", "man", "miff", "pam", "pfm", "ppm", "qoi", "xbm", "xpm"] },
        { "writing", ["adoc", "cgm", "dbk", "mediawiki", "org", "rst", "tex", "textile", "typ"] },
        { "legacy", ["602", "cal", "cwk", "dot", "ilbm", "lwp", "mcw", "mng", "pcd", "pcx", "psw", "ras", "sda", "sdc", "sdw", "sgi", "wbmp", "wmf", "wpd", "xlt"] },
    };

    // Every format registered when the admission rule came in (#844): they aren't held to it.
    private static readonly HashSet<string> FormatsBeforeAdmissionRule =
    [
        "png", "jpg", "webp", "tiff", "bmp", "gif", "ico", "avif", "heic", "jxl", "jp2", "psd", "psb", "tga",
        "ppm", "icns", "apng", "mng", "qoi", "dds", "pcx", "cur", "xpm", "xbm", "wbmp", "pam", "pfm", "sgi",
        "ras", "miff", "dcm", "pcd", "exr", "hdr", "fits", "jxr", "xcf", "livp", "raw", "svg", "svgz", "eps",
        "ps", "ai", "emf", "wmf", "cdr", "cgm", "vsd", "odg", "fodg", "pdf", "docx", "docm", "dotx", "dotm",
        "doc", "dot", "odt", "fodt", "ott", "rtf", "wps", "ofd", "wpd", "lwp", "abw", "pages", "sdw", "cwk",
        "mcw", "602", "psw", "pub", "eml", "msg", "hwpx", "hwp", "xlsx", "xlsm", "xltx", "xls", "xlt", "ods",
        "ots", "fods", "csv", "tsv", "et", "numbers", "sdc", "pptx", "pptm", "potx", "potm", "ppsx", "ppt", "odp",
        "otp", "fodp", "key", "dps", "sda", "txt", "md", "html", "mhtml", "rst", "tex", "org", "adoc", "typ",
        "mediawiki", "dbk", "ipynb", "textile", "man", "opml"
    ];

    [Fact]
    public void Every_format_has_a_grade_and_at_least_one_known_field()
    {
        var fieldIds = FormatFields.All.Select(f => f.Id).ToHashSet();

        foreach (var format in Formats)
        {
            FormatFields.GradeOf(format);
            var fields = FormatFields.Of(format);
            Assert.NotEmpty(fields);
            Assert.All(fields, field => Assert.Contains(field.Id, fieldIds));
        }
    }

    [Fact]
    public void Field_ids_are_unique() =>
        Assert.Equal(FormatFields.All.Count, FormatFields.All.Select(f => f.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

    [Fact]
    public void Grade_counts_match_the_published_table()
    {
        var counts = Formats.GroupBy(FormatFields.GradeOf).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(
            new Dictionary<FormatGrade, int>
            {
                [FormatGrade.Everyday] = 13,
                [FormatGrade.General] = 58,
                [FormatGrade.Specialist] = 45,
                [FormatGrade.Legacy] = 20,
            },
            counts);
    }

    [Fact]
    public void Turning_every_field_off_hides_exactly_the_specialist_and_legacy_formats() =>
        Assert.Equal(Sorted(HiddenWithEverythingOff), Hidden(Off(TurnOffFields)));

    [Theory]
    [MemberData(nameof(HiddenWithOneFieldOff))]
    public void Turning_one_field_off_hides_only_the_formats_nobody_else_makes(string field, string[] hidden) =>
        Assert.Equal(Sorted(hidden), Hidden(Off(field)));

    [Fact]
    public void A_format_in_two_fields_hides_only_when_both_are_off()
    {
        // JPEG 2000 belongs to design and science.
        Assert.True(FormatFields.IsShown("jp2", Off("design")));
        Assert.True(FormatFields.IsShown("jp2", Off("science")));
        Assert.False(FormatFields.IsShown("jp2", Off("design", "science")));
    }

    [Theory]
    [MemberData(nameof(FieldMembers))]
    public void Fields_that_can_be_turned_off_hold_the_published_formats(string field, string[] members) =>
        Assert.Equal(
            Sorted(members),
            Formats.Where(f => FormatFields.Of(f).Any(x => x.Id == field)).Select(f => f.Id).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("tga", new[] { "image", "game" })]
    [InlineData("png", new[] { "image" })]
    public void Formats_get_their_exact_fields(string id, string[] fields) =>
        Assert.Equal(fields, FormatFields.Of(FormatRegistry.Get(id)).Select(f => f.Id));

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("webp")]
    [InlineData("gif")]
    [InlineData("heic")]
    [InlineData("pdf")]
    [InlineData("docx")]
    [InlineData("hwpx")]
    [InlineData("hwp")]
    [InlineData("xlsx")]
    [InlineData("csv")]
    [InlineData("pptx")]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("svg")]
    public void Everyday_formats_stay_with_every_field_off(string id) =>
        Assert.True(FormatFields.IsShown(id, Off(TurnOffFields)));

    [Fact]
    public void Turning_off_fields_that_cant_be_turned_off_or_dont_exist_hides_nothing() =>
        Assert.Empty(Hidden(Off("image", "vector", "pdf", "document", "spreadsheet", "presentation", "text", "no-such-field")));

    [Fact]
    public void Ids_ignore_case()
    {
        Assert.False(FormatFields.IsShown("JP2", Off("design", "science")));
        Assert.False(FormatFields.IsShown("jp2", Off("DESIGN", "Science")));
        Assert.True(FormatFields.IsShown("JP2", Off("DESIGN")));
    }

    [Theory]
    [InlineData("no-such-format")]
    [InlineData("*")]
    // Folder is grouped with documents, which can't be turned off today; this guards the folder target if that changes.
    [InlineData(FormatRegistry.Folder)]
    public void Ids_that_arent_formats_are_always_shown(string id) =>
        Assert.True(FormatFields.IsShown(id, Off([.. TurnOffFields, "document"])));

    [Fact]
    public void Specialist_and_legacy_formats_belong_only_to_fields_that_can_be_turned_off() =>
        Assert.All(
            Formats.Where(f => FormatFields.GradeOf(f) is FormatGrade.Specialist or FormatGrade.Legacy),
            f => Assert.All(FormatFields.Of(f), field => Assert.True(field.CanTurnOff, $"{f.Id} is in {field.Id}")));

    [Fact]
    public void Legacy_formats_belong_to_the_legacy_field() =>
        Assert.All(
            Formats.Where(f => FormatFields.GradeOf(f) == FormatGrade.Legacy),
            f => Assert.Contains(FormatFields.Of(f), field => field.Id == "legacy"));

    [Fact]
    public void Everyday_and_general_formats_belong_to_a_field_that_cant_be_turned_off() =>
        Assert.All(
            Formats.Where(f => FormatFields.GradeOf(f) is FormatGrade.Everyday or FormatGrade.General),
            f => Assert.Contains(FormatFields.Of(f), field => !field.CanTurnOff));

    [Fact]
    public void New_specialist_and_legacy_outputs_go_only_into_fields_that_are_off_by_default() =>
        Assert.All(
            Formats.Where(f => f.Writable && !FormatsBeforeAdmissionRule.Contains(f.Id)
                && FormatFields.GradeOf(f) is FormatGrade.Specialist or FormatGrade.Legacy),
            f => Assert.All(FormatFields.Of(f), field => Assert.True(field.CanTurnOff && !field.OnByDefault, $"{f.Id} is in {field.Id}")));

    [Fact]
    public void Only_the_extra_fields_can_be_turned_off_and_only_developer_starts_on()
    {
        Assert.Equal(TurnOffFields.Order(StringComparer.Ordinal), FormatFields.All.Where(f => f.CanTurnOff).Select(f => f.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["developer"], FormatFields.All.Where(f => f.CanTurnOff && f.OnByDefault).Select(f => f.Id));
        Assert.All(FormatFields.All.Where(f => !f.CanTurnOff), f => Assert.True(f.OnByDefault, f.Id));
    }

    [Fact]
    public void The_folder_target_has_no_grade() =>
        Assert.Throws<KeyNotFoundException>(() => FormatFields.GradeOf(FormatRegistry.Get(FormatRegistry.Folder)));
}
