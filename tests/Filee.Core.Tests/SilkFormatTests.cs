// SILK v3 voice messages (.silk, #2147): a read-only general audio input on the audio donut, decoded by Filee itself
// and learned by existing libraries on schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class SilkFormatTests
{
    [Theory]
    [InlineData("voice.silk")]
    [InlineData("VOICE.SILK")]
    public void Silk_is_a_read_only_general_audio_input_on_the_audio_donut(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("silk", "SILK", FormatCategory.Audio, false), (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["audio"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void A_voice_message_is_not_treated_as_a_sound_by_ffmpeg_tools()
    {
        Assert.False(FormatRegistry.IsSound("silk"));
        Assert.False(ClipTool.IsSound("silk"));
        Assert.False(AskedRingtone.IsSound("voice.silk"));
        Assert.False(new Preset { TargetFormat = "srt", Media = { Caption = true } }.CaptionsVideo("silk"));
    }

    [Fact]
    public void Existing_libraries_learn_silk_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var audio = profiles.Single(p => p.Id == "audio");
        audio.Extensions.Remove("silk");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("silk", audio.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        audio.Extensions.Remove("silk");
        profiles.Insert(0, new ToolbarProfile { Id = "my-voices", Name = "Voices", Extensions = ["SILK"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("silk", audio.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-voices", ProfileSelector.Select(profiles, ["voice.silk"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_167_learn_silk_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e.Equals("silk", StringComparison.OrdinalIgnoreCase));
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var audio = upgraded.Profiles.Single(p => p.Id == "audio").Extensions;
        Assert.Contains("silk", audio);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        audio.Remove("silk");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("silk", reloaded.Profiles.Single(p => p.Id == "audio").Extensions);
    }

    [Fact]
    public void Shared_preset_versions_lists_silk_under_next() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["silk"]);
}
