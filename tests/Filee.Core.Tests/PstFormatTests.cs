// Outlook mailbox files (.pst, #1056): read-only general document format on the documents donut, learned by existing
// libraries on schema 120 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class PstFormatTests
{
    [Theory]
    [InlineData("archive.pst")]
    [InlineData("MAILBOX.PST")]
    public void Outlook_mailboxes_are_read_only_general_documents(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("pst", FormatCategory.Document, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["document"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_pst_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("pst");

        Assert.True(SettingsMigrations.ApplyToLibrary(119, presets, profiles));
        Assert.Contains("pst", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(119, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));

        office.Extensions.Remove("pst");
        profiles.Insert(0, new ToolbarProfile { Id = "my-mail", Name = "Mail", Extensions = ["PST"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(119, presets, profiles));
        Assert.DoesNotContain("pst", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-mail", ProfileSelector.Select(profiles, ["archive.pst"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_pst_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 119;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("pst");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var office = upgraded.Profiles.Single(p => p.Id == "office").Extensions;
        Assert.Contains("pst", office);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        office.Remove("pst");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("pst", reloaded.Profiles.Single(p => p.Id == "office").Extensions);
    }
}
