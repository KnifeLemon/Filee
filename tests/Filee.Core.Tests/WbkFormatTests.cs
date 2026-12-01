// Word backup copies (.wbk, #1840): a read-only document format on the documents donut, learned by existing libraries
// without taking custom claims. Unlike .p7m, .wbk is not in FormatRegistry.Envelopes (Word names backups "Backup of X.wbk").

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class WbkFormatTests
{
    [Theory]
    [InlineData("Backup of Report.wbk")]
    [InlineData("BACKUP.WBK")]
    public void A_wbk_uses_the_documents_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("wbk"), FormatRegistry.Detect(file));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void A_wbk_is_a_read_only_general_document_format()
    {
        var wbk = FormatRegistry.Get("wbk");
        Assert.Equal(FormatCategory.Document, wbk.Category);
        Assert.False(wbk.Writable);
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(wbk));
        Assert.Equal(["document"], FormatFields.Of(wbk).Select(f => f.Id));
        Assert.Equal("Backup of Report", FormatRegistry.NameWithoutExtension("Backup of Report.wbk"));
        Assert.Equal("report.docx", FormatRegistry.NameWithoutExtension("report.docx.wbk"));
    }

    [Fact]
    public void Version_107_libraries_learn_wbk_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("wbk");

        Assert.True(SettingsMigrations.ApplyToLibrary(107, presets, profiles));
        Assert.Contains("wbk", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(107, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(108, presets, profiles));

        office.Extensions.Remove("wbk");
        profiles.Insert(0, new ToolbarProfile { Id = "my-wbk", Extensions = ["WBK"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(107, presets, profiles));
        Assert.DoesNotContain("wbk", office.Extensions); // the user's own donut has it
        Assert.Equal("my-wbk", ProfileSelector.Select(profiles, ["Backup of Report.wbk"])?.Id);
    }
}
