// Word backup copies (.wbk, #1840): a read-only document format. In Juanvert the office donut only claims the
// DOCX family, so a .wbk falls back to the mixed donut and existing libraries do not learn it; a custom claim
// still wins. Unlike .p7m, .wbk is not in FormatRegistry.Envelopes (Word names backups "Backup of X.wbk").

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
    public void A_wbk_falls_back_to_the_mixed_donut_in_juanvert(string file)
    {
        Assert.Same(FormatRegistry.Get("wbk"), FormatRegistry.Detect(file));
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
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
    public void Version_107_libraries_do_not_learn_wbk_in_juanvert()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("wbk");

        Assert.False(SettingsMigrations.ApplyToLibrary(107, presets, profiles));
        Assert.DoesNotContain("wbk", office.Extensions);
        profiles.Insert(0, new ToolbarProfile { Id = "my-wbk", Extensions = ["WBK"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(107, presets, profiles));
        Assert.DoesNotContain("wbk", office.Extensions); // the user's own donut has it
        Assert.Equal("my-wbk", ProfileSelector.Select(profiles, ["Backup of Report.wbk"])?.Id);
    }
}
