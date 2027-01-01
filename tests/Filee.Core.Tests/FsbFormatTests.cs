// FMOD sound banks (.fsb, #2706): a read-only specialist audio format for games and sound design, learned by existing
// libraries on schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class FsbFormatTests
{
    [Theory]
    [InlineData("bank.fsb")]
    [InlineData("BANK.FSB")]
    public void Fmod_sound_banks_are_read_only_specialist_audio(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("fsb", FormatCategory.Audio, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["game", "audio-pro"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void A_bank_is_not_treated_as_a_sound_by_media_tools()
    {
        Assert.False(FormatRegistry.IsSound("fsb"));
        Assert.False(ClipTool.IsSound("fsb"));
        Assert.False(AskedRingtone.IsSound("bank.fsb"));
        Assert.False(new Preset { TargetFormat = "srt", Media = { Caption = true } }.CaptionsVideo("fsb"));
    }

    [Fact]
    public void Existing_libraries_learn_fsb_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var audio = profiles.Single(p => p.Id == "audio");
        audio.Extensions.Remove("fsb");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("fsb", audio.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        audio.Extensions.Remove("fsb");
        profiles.Insert(0, new ToolbarProfile { Id = "my-banks", Name = "Game banks", Extensions = ["FSB"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("fsb", audio.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-banks", ProfileSelector.Select(profiles, ["bank.fsb"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_167_learn_fsb_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e.Equals("fsb", StringComparison.OrdinalIgnoreCase));
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var audio = upgraded.Profiles.Single(p => p.Id == "audio").Extensions;
        Assert.Contains("fsb", audio);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        audio.Remove("fsb");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("fsb", reloaded.Profiles.Single(p => p.Id == "audio").Extensions);
    }

    [Fact]
    public void Shared_preset_versions_lists_fsb_under_next() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["fsb"]);
}
