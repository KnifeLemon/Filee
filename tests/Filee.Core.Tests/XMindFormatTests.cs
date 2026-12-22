// XMind mind maps (.xmind, #1004): a read-only document format in the documents field (read as an outline and drawn
// by the built-in engines), learned by existing libraries on schema 122 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class XMindFormatTests
{
    [Theory]
    [InlineData("brainstorm.xmind")]
    [InlineData("PROJECT.XMIND")]
    public void Xmind_files_are_read_only_document_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("xmind", "XMind", FormatCategory.Document, false),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["document"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_xmind_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("xmind");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("xmind", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        office.Extensions.Remove("xmind");
        profiles.Insert(0, new ToolbarProfile { Id = "my-maps", Name = "Mind Maps", Extensions = ["XMIND"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("xmind", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-maps", ProfileSelector.Select(profiles, ["plan.xmind"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_xmind_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("xmind");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var office = upgraded.Profiles.Single(p => p.Id == "office").Extensions;
        Assert.Contains("xmind", office);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        office.Remove("xmind");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("xmind", reloaded.Profiles.Single(p => p.Id == "office").Extensions);
    }

    [Fact]
    public void Shared_preset_versions_lists_xmind_under_next()
    {
        Assert.True(SharedPresetVersions.Formats.TryGetValue("xmind", out var version));
        Assert.Equal("2.7.0", version);
    }
}
