// "Frames to video" (#2033): preset availability and editor visibility / save behaviour for ShowFrameSequence.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using FakeConverter = Filee.App.Tests.PresetAvailabilityTests.FakeConverter;

namespace Filee.App.Tests;

public class FrameSequenceEditorTests
{
    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.FramesToVideoId);

    [AvaloniaFact]
    public void Editor_shows_frame_rate_only_for_frame_sequence_on_supported_video_targets()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();

        var preset = BuiltIn().Clone();
        var vm = new PresetEditorViewModel(preset, loc);

        Assert.True(vm.ShowFrameSequence);
        Assert.False(vm.ShowSlideshow);
        Assert.False(vm.ShowVideoMaxSize);
        Assert.False(vm.ShowVideoSplit);
        Assert.False(vm.ShowAskCompressionMedia);
        Assert.Equal(25, vm.SequenceFrameRate);

        // Switching to another supported video target keeps ShowFrameSequence visible and saves the updated fps.
        vm.Target = vm.Targets.Single(t => t.Value == "mov");
        Assert.True(vm.ShowFrameSequence);
        vm.SequenceFrameRate = 30;
        Assert.True(vm.Apply());
        Assert.Equal("mov", preset.TargetFormat);
        Assert.True(preset.Media.FrameSequence);
        Assert.Equal(30, preset.Media.SequenceFrameRate);

        // Switching away to a non-sequence target hides the option and clears FrameSequence on Apply.
        var away = BuiltIn().Clone();
        var awayVm = new PresetEditorViewModel(away, loc);
        awayVm.SequenceFrameRate = 60;
        awayVm.Target = awayVm.Targets.Single(t => t.Value == "jpg");
        Assert.False(awayVm.ShowFrameSequence);
        Assert.True(awayVm.Apply());
        Assert.False(away.Media.FrameSequence);
        Assert.Equal(MediaOptions.DefaultSequenceFrameRate, away.Media.SequenceFrameRate);

        // Ordinary video and slideshow presets never show the frame-sequence card.
        Assert.False(new PresetEditorViewModel(new Preset { TargetFormat = "mp4" }, loc).ShowFrameSequence);
        Assert.False(new PresetEditorViewModel(BuiltInData.CreatePresets().Single(p => p.Id == "video-from-images"), loc).ShowFrameSequence);
    }

    [AvaloniaFact]
    public void Availability_accepts_images_with_ffmpeg_and_refuses_non_images()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltIn();
        var catalog = new ConverterCatalog([
            new FakeConverter("ffmpeg", ("png", "mp4")),
            new FakeConverter("magick", ("jpg", "png"), ("exr", "png")),
        ]);
        var availability = new PresetAvailability(catalog, loc, []);
        var (png, jpg, mp3, pdf) = (FormatRegistry.Get("png"), FormatRegistry.Get("jpg"), FormatRegistry.Get("mp3"), FormatRegistry.Get("pdf"));

        Assert.Null(availability.Check(preset, [png]));
        Assert.Null(availability.Check(preset, [jpg]));
        Assert.Equal(loc["error.no_route"], availability.Check(preset, [mp3]));
        Assert.Equal(loc["error.no_route"], availability.Check(preset, [pdf]));
    }
}
