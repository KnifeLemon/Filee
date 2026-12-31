// Sounds of console games (#2057), read only: Nintendo's streams (.brstm, .bcstm, .bfstm), Sega's ADX and PlayStation's
// VAG open the audio donut, which existing libraries learn without taking a donut of the user's own.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class GameSoundFormatsTests
{
    private static readonly string[] Added = ["brstm", "bcstm", "bfstm", "adx", "vag"];

    [Theory]
    [InlineData("theme.brstm", "brstm")]
    [InlineData("theme.BCSTM", "brstm")]
    [InlineData("theme.bfstm", "brstm")]
    [InlineData("theme.adx", "adx")]
    [InlineData("voice.VAG", "vag")]
    public void Game_sounds_are_read_only_specialist_sounds_on_the_audio_donut(string file, string id)
    {
        var format = FormatRegistry.Detect(file)!;
        Assert.Equal((id, FormatCategory.Audio, false, true), (format.Id, format.Category, format.Writable, format.IsSound));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["game"], FormatFields.Of(format).Select(field => field.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats[id]);
    }

    [Fact]
    public void Version_167_libraries_learn_them_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var audio = profiles.Single(p => p.Id == "audio");
        audio.Extensions.RemoveAll(Added.Contains);
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.All(Added, ext => Assert.Contains(ext, audio.Extensions));
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        audio.Extensions.Remove("adx");
        profiles.Insert(0, new ToolbarProfile { Id = "my-games", Extensions = ["ADX"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("adx", audio.Extensions);
    }
}
