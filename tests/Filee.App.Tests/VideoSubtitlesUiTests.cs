// "Add subtitles to video" (#2563): preset availability, live donut offering for video + subtitle selections, and
// editor behavior for the burn-in option.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;
using FakeConverter = Filee.App.Tests.PresetAvailabilityTests.FakeConverter;

namespace Filee.App.Tests;

public class VideoSubtitlesUiTests
{
    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.AddSubtitlesId);

    [AvaloniaFact]
    public void Availability_offers_preset_only_for_one_video_and_text_subtitles()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltIn();
        var catalog = new ConverterCatalog([
            new FakeConverter("ffmpeg", ("mp4", "mp4"), ("mkv", "mkv")),
        ]);
        var availability = new PresetAvailability(catalog, loc, []);
        var (mp4, mkv, srt, ass, sup, png, pdf) = (FormatRegistry.Get("mp4"), FormatRegistry.Get("mkv"),
            FormatRegistry.Get("srt"), FormatRegistry.Get("ass"), FormatRegistry.Get("sup"),
            FormatRegistry.Get("png"), FormatRegistry.Get("pdf"));

        // Format-list checks (palette / availability)
        Assert.Null(availability.Check(preset, [mp4, srt]));
        Assert.Null(availability.Check(preset, [srt, mkv]));
        Assert.Null(availability.Check(preset, [mp4, srt, ass]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [mp4]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [srt]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [mp4, mkv]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [srt, ass]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [mp4, png]));
        Assert.Equal(loc["error.unsupported_subtitle"], availability.Check(preset, [mp4, sup]));
        Assert.Equal(loc["error.unsupported_subtitle"], availability.Check(preset, [mp4, sup], ["movie.mp4", "movie.sup"]));

        // Exact drop-list checks (live donut)
        Assert.Null(availability.Check(preset, [mp4, srt], ["movie.mp4", "movie.srt"]));
        Assert.Null(availability.Check(preset, [mp4, srt, ass], ["movie.mp4", "movie.en.srt", "movie.ko.ass"]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [mp4, srt], ["a.mp4", "b.mp4", "movie.srt"]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [mp4, srt], ["movie.mp4", "movie.srt", "readme.pdf"]));
        Assert.Equal(loc["error.video_subtitles_pair"], availability.Check(preset, [mp4, srt, png], ["movie.mp4", "movie.srt", "cover.png"]));
        Assert.Equal(loc["error.unsupported_subtitle"], availability.Check(preset, [mp4, sup], ["movie.mp4", "movie.sup"]));

        // Tooltip usable formats list videos and text subtitles when FFmpeg is available.
        var usable = availability.UsableFormats(preset, [mp4, mkv, srt, ass, sup, png, pdf]);
        Assert.Contains(mp4, usable);
        Assert.Contains(mkv, usable);
        Assert.Contains(srt, usable);
        Assert.Contains(ass, usable);
        Assert.DoesNotContain(sup, usable);
        Assert.DoesNotContain(png, usable);
        Assert.DoesNotContain(pdf, usable);
    }

    [AvaloniaFact]
    public void Availability_needs_ffmpeg_and_offers_it_as_optional_package()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltIn();
        var missing = new ConverterCatalog([
            new FakeConverter("magick", ("jpg", "png")),
            new FakeConverter("ffmpeg", ("mp4", "mp4")) { Available = false },
        ]);
        var package = new EnginePackage("test-ffmpeg", [], 0, ["ffmpeg"]);
        var state = new EnginePackageState(package, loc) { Status = EnginePackageStatus.NotInstalled };
        var availability = new PresetAvailability(missing, loc, [state]);
        var (mp4, srt) = (FormatRegistry.Get("mp4"), FormatRegistry.Get("srt"));

        Assert.Equal(loc.Format("engine.reason.needs_package", state.Name), availability.Check(preset, [mp4, srt]));
        Assert.Equal(loc.Format("engine.reason.needs_package", state.Name), availability.Check(preset, [mp4, srt], ["movie.mp4", "movie.srt"]));
        Assert.Empty(availability.UsableFormats(preset, [mp4, srt]));
    }

    [AvaloniaFact]
    public void Live_donut_offers_preset_for_exact_pair_and_greys_out_extra_files()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var catalog = new ConverterCatalog([
            new FakeConverter("ffmpeg", ("mp4", "mp4"), ("mkv", "mkv")),
        ]);
        var availability = new PresetAvailability(catalog, loc, []);
        var tempDir = Path.Combine(Path.GetTempPath(), "filee-vs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new UserDataStore(tempDir);
            store.Load();
            var radial = new RadialViewModel(store, loc, availability);

            radial.Load(["movie.mp4", "movie.en.srt"], clickMode: true);
            var pairItem = Assert.Single(radial.Items, item => item.Id == BuiltInData.AddSubtitlesId);
            Assert.True(pairItem.IsEnabled);

            radial.Load(["movie.mp4", "movie.en.srt", "movie.ko.srt"], clickMode: true);
            var multiItem = Assert.Single(radial.Items, item => item.Id == BuiltInData.AddSubtitlesId);
            Assert.True(multiItem.IsEnabled);

            radial.Load(["movie.mp4", "movie.en.srt", "cover.png"], clickMode: true);
            var extraItem = Assert.Single(radial.Items, item => item.Id == BuiltInData.AddSubtitlesId);
            Assert.False(extraItem.IsEnabled);
            Assert.Equal(loc["error.video_subtitles_pair"], extraItem.DisabledReason);

            radial.Load(["movie.mp4", "cover.png"], clickMode: true);
            var noSubtitle = Assert.Single(radial.Items, item => item.Id == BuiltInData.AddSubtitlesId);
            Assert.False(noSubtitle.IsEnabled);
            Assert.Equal(loc["error.video_subtitles_pair"], noSubtitle.DisabledReason);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void Editor_exposes_burn_option_and_clears_flags_on_non_video_targets()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();

        var preset = BuiltIn().Clone();
        var vm = new PresetEditorViewModel(preset, loc);

        Assert.True(vm.ShowBurnSubtitles);
        Assert.False(vm.BurnSubtitles);
        Assert.True(vm.ShowMediaQuality);
        Assert.True(vm.ShowMaxHeight);
        Assert.True(vm.ShowVideoCodec);
        Assert.False(vm.ShowVideoMaxSize);
        Assert.False(vm.ShowVideoSplit);
        Assert.False(vm.ShowAskCompressionMedia);
        Assert.False(vm.ShowRemoveAudio);
        Assert.False(vm.ShowTurnUpright);
        Assert.False(vm.ShowReadPictureSubtitles);
        Assert.False(vm.ShowHardwareEncoding);
        Assert.False(vm.ShowHdrVideo);

        vm.BurnSubtitles = true;
        vm.Target = vm.Targets.Single(t => t.Value == "mkv");
        Assert.True(vm.Apply());
        Assert.Equal("mkv", preset.TargetFormat);
        Assert.True(preset.Media.AddSubtitles);
        Assert.True(preset.Media.BurnSubtitles);
        Assert.False(preset.Media.PictureAudioVideo);

        // A soft track remains the default when the switch is off.
        var soft = BuiltIn().Clone();
        var softVm = new PresetEditorViewModel(soft, loc);
        softVm.Target = softVm.Targets.Single(t => t.Value == "webm");
        Assert.True(softVm.Apply());
        Assert.True(soft.Media.AddSubtitles);
        Assert.False(soft.Media.BurnSubtitles);
        Assert.False(softVm.ShowHardwareEncoding);
        Assert.False(softVm.ShowTurnUpright);
        Assert.False(softVm.ShowAskCompressionMedia);

        var away = BuiltIn().Clone();
        var awayVm = new PresetEditorViewModel(away, loc);
        awayVm.BurnSubtitles = true;
        awayVm.Target = awayVm.Targets.Single(t => t.Value == "jpg");
        Assert.False(awayVm.ShowBurnSubtitles);
        Assert.True(awayVm.Apply());
        Assert.False(away.Media.AddSubtitles);
        Assert.False(away.Media.BurnSubtitles);
        Assert.False(new PresetEditorViewModel(new Preset { TargetFormat = "mp4" }, loc).ShowBurnSubtitles);
    }
}
