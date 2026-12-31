// "Picture + audio to video" (#2562): preset availability, live donut offering for mixed selections, and editor behavior.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using FakeConverter = Filee.App.Tests.PresetAvailabilityTests.FakeConverter;

namespace Filee.App.Tests;

public class PictureAudioVideoUiTests
{
    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.PictureAudioVideoId);

    [AvaloniaFact]
    public void Availability_offers_preset_only_for_one_picture_and_one_audio()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltIn();
        var catalog = new ConverterCatalog([
            new FakeConverter("ffmpeg", ("png", "mp4"), ("mp3", "mp4"), ("wav", "mp4")),
            new FakeConverter("magick", ("jpg", "png")),
        ]);
        var availability = new PresetAvailability(catalog, loc, []);
        var (png, jpg, mp3, wav, mp4) = (FormatRegistry.Get("png"), FormatRegistry.Get("jpg"),
            FormatRegistry.Get("mp3"), FormatRegistry.Get("wav"), FormatRegistry.Get("mp4"));

        // Format-list checks (palette / availability)
        Assert.Null(availability.Check(preset, [png, mp3]));
        Assert.Null(availability.Check(preset, [mp3, jpg]));
        Assert.Equal(loc["error.picture_audio_pair"], availability.Check(preset, [png]));
        Assert.Equal(loc["error.picture_audio_pair"], availability.Check(preset, [mp3]));
        Assert.Equal(loc["error.picture_audio_pair"], availability.Check(preset, [png, jpg]));
        Assert.Equal(loc["error.picture_audio_pair"], availability.Check(preset, [mp3, wav]));
        Assert.Equal(loc["error.picture_audio_pair"], availability.Check(preset, [png, mp4]));

        // Exact drop-list checks (live donut)
        Assert.Null(availability.Check(preset, [png, mp3], ["cover.png", "song.mp3"]));
        Assert.Null(availability.Check(preset, [mp3, jpg], ["song.mp3", "photo.jpg"]));
        Assert.Equal(loc["error.picture_audio_pair"], availability.Check(preset, [png, mp3], ["a.png", "b.png", "song.mp3"]));
        Assert.Equal(loc["error.picture_audio_pair"], availability.Check(preset, [png, mp3], ["a.png", "s1.mp3", "s2.mp3"]));

        // Tooltip usable formats list images and audio when FFmpeg is available.
        var usable = availability.UsableFormats(preset, [png, jpg, mp3, wav, mp4]);
        Assert.Contains(png, usable);
        Assert.Contains(jpg, usable);
        Assert.Contains(mp3, usable);
        Assert.Contains(wav, usable);
        Assert.DoesNotContain(mp4, usable);
    }

    [AvaloniaFact]
    public void Live_donut_offers_preset_for_exact_pair_and_greys_out_two_pictures_plus_audio()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var catalog = new ConverterCatalog([
            new FakeConverter("ffmpeg", ("png", "mp4"), ("mp3", "mp4")),
            new FakeConverter("magick", ("jpg", "png")),
        ]);
        var availability = new PresetAvailability(catalog, loc, []);
        var tempDir = Path.Combine(Path.GetTempPath(), "filee-pav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new UserDataStore(tempDir);
            store.Load();
            var radial = new RadialViewModel(store, loc, availability);

            radial.Load(["cover.png", "song.mp3"], clickMode: true);
            var pairItem = Assert.Single(radial.Items, item => item.Id == BuiltInData.PictureAudioVideoId);
            Assert.True(pairItem.IsEnabled);

            radial.Load(["a.png", "b.png", "song.mp3"], clickMode: true);
            var extraPicItem = Assert.Single(radial.Items, item => item.Id == BuiltInData.PictureAudioVideoId);
            Assert.False(extraPicItem.IsEnabled);
            Assert.Equal(loc["error.picture_audio_pair"], extraPicItem.DisabledReason);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void Editor_exposes_media_options_and_clears_flag_on_non_video_targets()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();

        var preset = BuiltIn().Clone();
        var vm = new PresetEditorViewModel(preset, loc);

        Assert.True(vm.ShowMaxHeight);
        Assert.True(vm.ShowMediaQuality);
        Assert.True(vm.ShowVideoCodec);
        Assert.False(vm.ShowVideoMaxSize);
        Assert.False(vm.ShowVideoSplit);
        Assert.False(vm.ShowAskCompressionMedia);
        Assert.False(vm.ShowRemoveAudio);
        Assert.False(vm.ShowTurnUpright);
        Assert.False(vm.ShowReadPictureSubtitles);

        vm.Target = vm.Targets.Single(t => t.Value == "mkv");
        Assert.True(vm.Apply());
        Assert.Equal("mkv", preset.TargetFormat);
        Assert.True(preset.Media.PictureAudioVideo);

        var away = BuiltIn().Clone();
        var awayVm = new PresetEditorViewModel(away, loc);
        awayVm.Target = awayVm.Targets.Single(t => t.Value == "jpg");
        Assert.True(awayVm.Apply());
        Assert.False(away.Media.PictureAudioVideo);
    }
}
