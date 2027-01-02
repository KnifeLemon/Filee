// Standard MIDI (.mid, .midi), MusicXML (.musicxml) and compressed MusicXML (.mxl): specialist audio-pro formats,
// palette-only MIDI/MusicXML presets, shared preset versions, and non-waveform audio guards.

using System.Text;
using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MidiFormatTests
{
    [Theory]
    [InlineData("sonata.mid")]
    [InlineData("SONATA.MIDI")]
    public void Midi_files_are_read_and_write_specialist_audio_pro_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("mid", "MIDI", FormatCategory.Audio, true),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["audio-pro"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Theory]
    [InlineData("score.musicxml")]
    [InlineData("SCORE.MUSICXML")]
    public void MusicXml_files_are_writable_specialist_audio_pro_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("musicxml", "MusicXML", FormatCategory.Audio, true),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["audio-pro"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Theory]
    [InlineData("score.mxl")]
    [InlineData("SCORE.MXL")]
    public void Mxl_files_are_writable_specialist_audio_pro_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("mxl", "MXL (compressed MusicXML)", FormatCategory.Audio, true, true),
            (format.Id, format.DisplayName, format.Category, format.Writable, format.Readable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["audio-pro"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("audio", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Uncompressed_musicxml_saved_as_xml_is_detected_and_opens_the_audio_donut()
    {
        using var dir = new TempDir();
        var profiles = BuiltInData.CreateProfiles();
        var score = Path.Combine(dir.Path, "score.xml");
        File.WriteAllText(score, "<?xml version=\"1.0\"?>\n<!-- comment -->\n<!DOCTYPE score-partwise PUBLIC \"-//Recordare//DTD MusicXML 4.0 Partwise//EN\" \"http://www.musicxml.org/dtds/partwise.dtd\">\n<score-partwise version=\"4.0\"><part-list/></score-partwise>");
        Assert.Equal("musicxml", FormatRegistry.Detect(score)?.Id);
        Assert.Equal("audio", ProfileSelector.Select(profiles, [score])?.Id);

        var timewise = Path.Combine(dir.Path, "timewise.xml");
        File.WriteAllText(timewise, "<score-timewise version=\"4.0\"/>");
        Assert.Equal("musicxml", FormatRegistry.Detect(timewise)?.Id);

        var bom = Path.Combine(dir.Path, "bom.xml");
        File.WriteAllBytes(bom, [.. new UTF8Encoding(true).GetPreamble(), .. new UTF8Encoding(false).GetBytes("<score-partwise/>")]);
        Assert.Equal("musicxml", FormatRegistry.Detect(bom)?.Id);

        var utf16 = Path.Combine(dir.Path, "utf16.xml");
        File.WriteAllBytes(utf16, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<score-partwise/>")]);
        Assert.Equal("musicxml", FormatRegistry.Detect(utf16)?.Id);

        var data = Path.Combine(dir.Path, "config.xml");
        File.WriteAllText(data, "<configuration><value>1</value></configuration>");
        Assert.Equal("xml", FormatRegistry.Detect(data)?.Id);
        Assert.Equal("data", ProfileSelector.Select(profiles, [data])?.Id);
        Assert.Equal("xml", FormatRegistry.Detect(Path.Combine(dir.Path, "missing.xml"))?.Id);
        Assert.Equal("xml", FormatRegistry.FindByExtension("xml")?.Id);
    }

    [Fact]
    public void Built_in_musicxml_preset_lives_in_the_palette_after_ringtone_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var ids = presets.Select(p => p.Id).ToList();

        Assert.Equal(ids.IndexOf(BuiltInData.RingtoneId) + 1, ids.IndexOf("to-musicxml"));
        var preset = presets.Single(p => p.Id == "to-musicxml");
        Assert.Equal("MusicXML", preset.Name);
        Assert.Equal("musicxml", preset.TargetFormat);
        Assert.DoesNotContain(BuiltInData.CreateProfiles(),
            p => p.PresetIds.Contains("to-musicxml") || p.BackPresetIds?.Contains("to-musicxml") == true);
    }

    [Fact]
    public void Built_in_midi_preset_lives_in_the_palette_after_musicxml_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var ids = presets.Select(p => p.Id).ToList();

        Assert.Equal(ids.IndexOf("to-musicxml") + 1, ids.IndexOf("to-mid"));
        var preset = presets.Single(p => p.Id == "to-mid");
        Assert.Equal("MIDI", preset.Name);
        Assert.Equal("mid", preset.TargetFormat);
        Assert.DoesNotContain(BuiltInData.CreateProfiles(),
            p => p.PresetIds.Contains("to-mid") || p.BackPresetIds?.Contains("to-mid") == true);
    }

    [Fact]
    public void Built_in_mxl_preset_lives_in_the_palette_after_midi_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var ids = presets.Select(p => p.Id).ToList();

        Assert.Equal(ids.IndexOf("to-mid") + 1, ids.IndexOf("to-mxl"));
        var preset = presets.Single(p => p.Id == "to-mxl");
        Assert.Equal("MXL", preset.Name);
        Assert.Equal("mxl", preset.TargetFormat);
        Assert.DoesNotContain(BuiltInData.CreateProfiles(),
            p => p.PresetIds.Contains("to-mxl") || p.BackPresetIds?.Contains("to-mxl") == true);
    }

    [Fact]
    public void Existing_libraries_learn_the_mxl_target_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == "to-mxl");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Single(presets, p => p.Id == "to-mxl");
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
    }

    [Fact]
    public void Existing_libraries_learn_midi_and_musicxml_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "to-musicxml");
        var profiles = BuiltInData.CreateProfiles();
        var audio = profiles.Single(p => p.Id == "audio");
        string[] added = ["mid", "midi", "musicxml"];
        audio.Extensions.RemoveAll(added.Contains);

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains(presets, p => p.Id == "to-musicxml");
        Assert.All(added, ext => Assert.Contains(ext, audio.Extensions));
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        audio.Extensions.Remove("mid");
        profiles.Insert(0, new ToolbarProfile { Id = "my-scores", Name = "Scores", Extensions = ["MID"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("mid", audio.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-scores", ProfileSelector.Select(profiles, ["etude.mid"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_midi_and_musicxml_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        store.Presets.RemoveAll(p => p.Id == "to-musicxml");
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e is "mid" or "midi" or "musicxml");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var audio = upgraded.Profiles.Single(p => p.Id == "audio").Extensions;
        Assert.Contains("mid", audio);
        Assert.Contains("midi", audio);
        Assert.Contains("musicxml", audio);
        Assert.NotNull(upgraded.FindPreset("to-musicxml"));
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        audio.Remove("mid");
        upgraded.Presets.RemoveAll(p => p.Id == "to-musicxml");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("mid", reloaded.Profiles.Single(p => p.Id == "audio").Extensions);
        Assert.Null(reloaded.FindPreset("to-musicxml"));
    }

    [Fact]
    public void Existing_libraries_learn_mxl_and_the_midi_target_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var audio = profiles.Single(p => p.Id == "audio");
        audio.Extensions.Remove("mxl");
        presets.RemoveAll(p => p.Id == "to-mid");

        Assert.True(SettingsMigrations.ApplyToLibrary(157, presets, profiles));
        Assert.Contains("mxl", audio.Extensions);
        Assert.Single(presets, p => p.Id == "to-mid");
        Assert.False(SettingsMigrations.ApplyToLibrary(157, presets, profiles));

        audio.Extensions.Remove("mxl");
        profiles.Insert(0, new ToolbarProfile { Id = "my-scores", Name = "Scores", Extensions = ["MXL"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(157, presets, profiles));
        Assert.DoesNotContain("mxl", audio.Extensions, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Shared_preset_versions_lists_mid_musicxml_and_mxl()
    {
        Assert.True(SharedPresetVersions.Formats.TryGetValue("mid", out var midVersion));
        Assert.Equal("2.7.0", midVersion);
        Assert.True(SharedPresetVersions.Formats.TryGetValue("musicxml", out var xmlVersion));
        Assert.Equal("2.7.0", xmlVersion);
        Assert.Equal("2.9.0", SharedPresetVersions.Formats["mxl"]);
        Assert.Equal("2.9.0", SharedPresetVersions.Targets["mid"]);
        var bundle = new PresetBundle
        {
            Presets = [new Preset { Id = "shared-to-mid", TargetFormat = "mid" }],
            Profiles = [new ToolbarProfile { Id = "shared-scores", Extensions = ["mxl"] }],
        };
        Assert.Equal("2.9.0", SharedPresetVersions.Of(bundle, new Version("2.5.0")));
        var mxlTarget = new PresetBundle
        {
            Presets = [new Preset { Id = "shared-to-mxl", TargetFormat = "mxl" }],
            Profiles = [new ToolbarProfile { Id = "shared-scores", Extensions = ["musicxml"] }],
        };
        Assert.Equal("2.9.0", SharedPresetVersions.Of(mxlTarget, new Version("2.5.0")));
    }

    [Fact]
    public void Midi_and_musicxml_are_not_treated_as_waveform_audio_by_media_tools()
    {
        Assert.True(FormatRegistry.IsSound("mp3"));
        Assert.True(FormatRegistry.IsSound("wav"));
        Assert.False(FormatRegistry.IsSound("png"));
        Assert.False(FormatRegistry.IsSound("mid"));
        Assert.False(FormatRegistry.IsSound("musicxml"));
        Assert.False(FormatRegistry.IsSound("mxl"));
        Assert.False(FormatRegistry.Get("mid").IsSound);
        Assert.False(FormatRegistry.Get("musicxml").IsSound);
        Assert.False(FormatRegistry.Get("mxl").IsSound);

        Assert.False(AskedRingtone.IsSound("song.mid"));
        Assert.False(AskedRingtone.IsSound("song.musicxml"));
        Assert.False(AskedDvd.Asks(new Preset { TargetFormat = "musicxml" }));
        Assert.Null(AskedCompression.KindOf(new Preset { TargetFormat = "musicxml" }, "song.mid"));
        Assert.False(ClipTool.IsSound("mid"));
        Assert.False(ClipTool.IsSound("musicxml"));

        var caption = new Preset { TargetFormat = "srt", Media = { Caption = true } };
        Assert.False(caption.CaptionsVideo("mid"));
        Assert.False(caption.CaptionsVideo("musicxml"));

        var clip = new Preset { TargetFormat = "mp3", Media = { Clip = ClipEdit.Of(new ClipRange(0, 5)) } };
        Assert.False(clip.CutsClipOf("mid"));
        Assert.False(clip.CutsClipOf("musicxml"));
    }
}
