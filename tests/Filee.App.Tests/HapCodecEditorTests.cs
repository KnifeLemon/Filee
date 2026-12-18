// The preset editor's HAP video codec choices for MOV (#2331): hides rate-control controls, shows the large-files hint,
// and saves only the controls that remain shown.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Localization;
using Filee.Core.Presets;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class HapCodecEditorTests
{
    private static (Preset Mov, PresetEditorViewModel Vm) MovEditor()
    {
        TestServices.EnsureInitialized("en");
        var mov = new Preset { TargetFormat = "mov", Name = "MOV" };
        return (mov, new PresetEditorViewModel(mov, AppHost.Get<ILocalizer>()));
    }

    [AvaloniaFact]
    public void Mov_offers_hap_flavours_hides_rate_controls_and_shows_hint()
    {
        var (mov, vm) = MovEditor();
        Assert.Equal([VideoCodec.Default, VideoCodec.Hevc, VideoCodec.Hap, VideoCodec.HapAlpha, VideoCodec.HapQ],
            vm.VideoCodecs.Select(c => c.Value));
        Assert.Equal("HAP", vm.VideoCodecs.Single(c => c.Value == VideoCodec.Hap).Label);
        Assert.Equal("HAP Alpha", vm.VideoCodecs.Single(c => c.Value == VideoCodec.HapAlpha).Label);
        Assert.Equal("HAP Q", vm.VideoCodecs.Single(c => c.Value == VideoCodec.HapQ).Label);

        // Before picking HAP, rate controls are visible and the HAP hint is hidden.
        Assert.False(vm.ShowHapHint);
        Assert.True(vm.ShowMediaQuality);
        Assert.True(vm.ShowMediaQualityRow);
        Assert.True(vm.ShowMaxHeight);
        Assert.True(vm.ShowVideoMaxSize);
        Assert.True(vm.ShowVideoBitrate);
        Assert.True(vm.ShowAudioBitrate);
        Assert.True(vm.ShowHardwareEncoding);
        Assert.True(vm.ShowAskCompressionMedia);

        // Set non-default values before switching to HAP, to verify Apply clears hidden options.
        vm.MediaQuality = vm.MediaQualities.Single(q => q.Value == MediaQuality.Small);
        vm.VideoMaxSize = 50;
        vm.VideoBitrateMbps = 10;
        vm.ConstantBitrate = true;
        vm.AudioBitrate = vm.AudioBitrates.Single(b => b.Value == 192);
        vm.HardwareEncoding = true;
        vm.AskCompression = true;

        foreach (var hap in new[] { VideoCodec.Hap, VideoCodec.HapAlpha, VideoCodec.HapQ })
        {
            vm.VideoCodecChoice = vm.VideoCodecs.Single(c => c.Value == hap);
            Assert.True(vm.ShowHapHint);
            Assert.False(vm.ShowMediaQuality);
            Assert.True(vm.ShowMediaQualityRow); // Max height stays visible
            Assert.True(vm.ShowMaxHeight);
            Assert.False(vm.ShowVideoMaxSize);
            Assert.False(vm.ShowVideoBitrate);
            Assert.False(vm.ShowAudioBitrate);
            Assert.False(vm.ShowHardwareEncoding);
            Assert.False(vm.ShowAskCompressionMedia);
        }

        Assert.True(vm.Apply());
        Assert.Equal(VideoCodec.HapQ, mov.Media.VideoCodec);
        Assert.Equal(MediaQuality.Balanced, mov.Media.Quality);
        Assert.Equal(0, mov.Media.MaxSizeMb);
        Assert.Equal(0, mov.Media.MaxSizePercent);
        Assert.Equal(0, mov.Media.VideoBitrateKbps);
        Assert.False(mov.Media.ConstantBitrate);
        Assert.Equal(0, mov.Media.AudioBitrateKbps);
        Assert.False(mov.Media.HardwareEncoding);
        Assert.False(mov.AskCompression);

        // Switching to MP4 drops HAP, hides the hint and restores the rate controls.
        vm.Target = vm.Targets.Single(t => t.Value == "mp4");
        Assert.False(vm.ShowHapHint);
        Assert.Equal(VideoCodec.Default, vm.VideoCodecChoice.Value);
        Assert.True(vm.ShowMediaQuality);
        Assert.True(vm.ShowVideoMaxSize);
        Assert.True(vm.ShowVideoBitrate);
        Assert.True(vm.ShowHardwareEncoding);
    }
}
