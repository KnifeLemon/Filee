// Generic backup copies (.bak, #1085): a read-only document format on the documents donut, named after the file
// inside like .p7m (report.pdf.bak → report, photo.bak → photo), and learned by existing libraries without taking
// custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class BakFormatTests
{
    [Theory]
    [InlineData("report.pdf.bak")]
    [InlineData("PHOTO.BAK")]
    [InlineData("archive.tar.gz.bak")]
    public void A_bak_uses_the_documents_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("bak"), FormatRegistry.Detect(file));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void A_bak_is_a_read_only_general_document_format_named_after_the_file_inside()
    {
        var bak = FormatRegistry.Get("bak");
        Assert.Equal(FormatCategory.Document, bak.Category);
        Assert.False(bak.Writable);
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(bak));
        Assert.Equal(["document"], FormatFields.Of(bak).Select(f => f.Id));
        Assert.True(FormatRegistry.IsNamedEnvelope("bak"));
    }

    [Theory]
    [InlineData("report.pdf.bak", "report")]
    [InlineData("report.PDF.BAK", "report")]
    [InlineData("photo.bak", "photo")]
    [InlineData("report.final.bak", "report.final")]
    [InlineData("archive.tar.gz.bak", "archive")]
    [InlineData("report.pdf.bak.bak", "report")]
    public void Output_names_drop_bak_and_any_known_inner_extension(string file, string expectedName) =>
        Assert.Equal(expectedName, FormatRegistry.NameWithoutExtension(file));

    [Fact]
    public void Version_120_libraries_learn_bak_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("bak");

        Assert.True(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.Contains("bak", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));

        office.Extensions.Remove("bak");
        profiles.Insert(0, new ToolbarProfile { Id = "my-bak", Extensions = ["BAK"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.DoesNotContain("bak", office.Extensions); // the user's own donut has it
        Assert.Equal("my-bak", ProfileSelector.Select(profiles, ["report.pdf.bak"])?.Id);
    }
}
