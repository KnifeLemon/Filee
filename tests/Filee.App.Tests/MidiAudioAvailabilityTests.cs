// MIDI sound output (#2314): the audio donut already accepts .mid files and offers WAV / MP3 and the other audio
// targets; the built-in MIDI engine makes WAV available without any optional engine, and FFmpeg unlocks the rest.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Engines.Music;
using FakeConverter = Filee.App.Tests.PresetAvailabilityTests.FakeConverter;

namespace Filee.App.Tests;

public class MidiAudioAvailabilityTests
{
    [AvaloniaFact]
    public void Audio_donut_offers_wav_built_in_and_mp3_once_ffmpeg_is_available()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var mid = FormatRegistry.Get("mid");
        var midi = new MidiConverter();
        var ffmpeg = new FakeConverter("ffmpeg", ("wav", "mp3"), ("wav", "flac"), ("wav", "opus")) { Available = false };
        var catalog = new ConverterCatalog([midi, ffmpeg]);
        var availability = new PresetAvailability(catalog, loc, []);

        var audio = BuiltInData.CreateProfiles().Single(p => p.Id == "audio");
        Assert.Contains("mid", audio.Extensions);
        Assert.Contains("midi", audio.Extensions);
        Assert.Contains("to-wav", audio.PresetIds);
        Assert.Contains("to-mp3", audio.PresetIds);

        Assert.Null(availability.Check(new Preset { TargetFormat = "wav" }, [mid]));
        Assert.NotNull(availability.Check(new Preset { TargetFormat = "mp3" }, [mid]));
        Assert.NotNull(availability.Check(new Preset { TargetFormat = "musicxml" }, [FormatRegistry.Get("musicxml")]));

        ffmpeg.Available = true;
        catalog.Refresh();
        Assert.Null(availability.Check(new Preset { TargetFormat = "wav" }, [mid]));
        Assert.Null(availability.Check(new Preset { TargetFormat = "mp3" }, [mid]));
        Assert.Null(availability.Check(new Preset { TargetFormat = "flac" }, [mid]));
        Assert.Null(availability.Check(new Preset { TargetFormat = "opus" }, [mid]));
        Assert.NotNull(availability.Check(new Preset { TargetFormat = "wav" }, [FormatRegistry.Get("musicxml")]));
    }
}
