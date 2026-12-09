// Final Cut Pro XML (.fcpxml) and Final Cut Pro 7 XML (fcp7xml, .xml) registration, fields, shared preset versions,
// built-in palette preset, and settings schema 121 → 122 migration (#588).

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class FcpXmlFormatTests
{
    [Theory]
    [InlineData("cut.fcpxml")]
    [InlineData("EDIT.FCPXML")]
    public void Fcpxml_is_a_read_only_specialist_data_format_in_video_pro(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("fcpxml", "Final Cut Pro XML", FormatCategory.Data, false, true),
            (format.Id, format.DisplayName, format.Category, format.Writable, format.Readable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["video-pro"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Fcp7xml_is_output_only_with_xml_extension_and_plain_xml_stays_generic()
    {
        var fcp7 = FormatRegistry.Get("fcp7xml");
        Assert.Equal(("Final Cut Pro 7 XML (Premiere)", FormatCategory.Data, "xml", true, false),
            (fcp7.DisplayName, fcp7.Category, fcp7.PrimaryExtension, fcp7.Writable, fcp7.Readable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(fcp7));
        Assert.Equal(["video-pro"], FormatFields.Of(fcp7).Select(f => f.Id));
        Assert.False(FormatFields.IsShown("fcp7xml", new HashSet<string> { "video-pro" }));
        Assert.True(FormatFields.IsShown("fcp7xml", new HashSet<string>()));

        // Plain .xml files must still detect as generic XML, never as fcp7xml.
        Assert.Equal("xml", FormatRegistry.Detect("config.xml")?.Id);
        Assert.Equal("xml", FormatRegistry.Detect("SEQUENCE.XML")?.Id);
        Assert.Equal("xml", FormatRegistry.FindByExtension("xml")?.Id);
    }

    [Fact]
    public void Built_in_fcp7xml_preset_lives_in_the_palette_only_and_versions_target_next()
    {
        var presets = BuiltInData.CreatePresets();
        var preset = Assert.Single(presets, p => p.Id == "to-fcp7xml");
        Assert.Equal("fcp7xml", preset.TargetFormat);

        Assert.DoesNotContain(BuiltInData.CreateProfiles(),
            p => p.PresetIds.Contains("to-fcp7xml") || p.BackPresetIds?.Contains("to-fcp7xml") == true);

        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["fcpxml"]);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["fcp7xml"]);
    }

    [Fact]
    public void Migration_121_to_122_learns_fcpxml_and_adds_preset_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "to-fcp7xml");
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        data.Extensions.Remove("fcpxml");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        Assert.Contains("fcpxml", data.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        data.Extensions.Remove("fcpxml");
        profiles.Insert(0, new ToolbarProfile { Id = "my-edits", Name = "Edits", Extensions = ["FCPXML"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("fcpxml", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-edits", ProfileSelector.Select(profiles, ["cut.fcpxml"])?.Id);
    }

    [Fact]
    public void Saved_libraries_upgrade_from_121_to_122_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        store.Presets.RemoveAll(p => p.Id == "to-fcp7xml");
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("fcpxml");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);
        Assert.Contains(upgraded.Presets, p => p.Id == "to-fcp7xml");
        Assert.Contains("fcpxml", upgraded.Profiles.Single(p => p.Id == "data").Extensions);

        upgraded.Profiles.Single(p => p.Id == "data").Extensions.Remove("fcpxml");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("fcpxml", reloaded.Profiles.Single(p => p.Id == "data").Extensions);
    }
}
