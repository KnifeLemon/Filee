// Raw GSM 06.10 recordings (.gsm, #2595): a read-only legacy telephony audio format on the audio donut, learned by
// existing libraries on schema 159 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class GsmFormatTests
{
    [Theory]
    [InlineData("call.gsm")]
    [InlineData("CALL.GSM")]
    public void Gsm_is_read_only_legacy_audio_on_the_audio_donut(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("gsm", FormatCategory.Audio, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Legacy, FormatFields.GradeOf(format));
        Assert.Equal(["legacy"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Raw_gsm_is_a_sound_stream() => Assert.True(FormatRegistry.IsSound("gsm"));

    [Fact]
    public void Existing_libraries_learn_gsm_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var audio = profiles.Single(p => p.Id == "audio");
        audio.Extensions.Remove("gsm");

        Assert.True(SettingsMigrations.ApplyToLibrary(158, presets, profiles));
        Assert.Contains("gsm", audio.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(158, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(159, presets, profiles));

        audio.Extensions.Remove("gsm");
        profiles.Insert(0, new ToolbarProfile { Id = "my-calls", Name = "Call recordings", Extensions = ["GSM"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(158, presets, profiles));
        Assert.DoesNotContain("gsm", audio.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-calls", ProfileSelector.Select(profiles, ["call.gsm"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_158_learn_gsm_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 158;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e.Equals("gsm", StringComparison.OrdinalIgnoreCase));
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var audio = upgraded.Profiles.Single(p => p.Id == "audio").Extensions;
        Assert.Contains("gsm", audio);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        audio.Remove("gsm");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("gsm", reloaded.Profiles.Single(p => p.Id == "audio").Extensions);
    }

    [Fact]
    public void Shared_preset_versions_lists_gsm_under_next() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["gsm"]);
}
