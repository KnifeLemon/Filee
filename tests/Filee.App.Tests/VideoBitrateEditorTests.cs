// The preset editor's video bitrate (#1616): not saved for parts (copied, never encoded), and CBR only where the
// codec takes it.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Localization;
using Filee.Core.Presets;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class VideoBitrateEditorTests
{
    private static (Preset Mp4, PresetEditorViewModel Vm) Editor()
    {
        TestServices.EnsureInitialized("en");
        var mp4 = BuiltInData.CreatePresets().Single(p => p.Id == "to-mp4");
        return (mp4, new PresetEditorViewModel(mp4, AppHost.Get<ILocalizer>()));
    }

    [AvaloniaFact]
    public void Parts_save_no_bitrate()
    {
        var (mp4, vm) = Editor();
        vm.VideoBitrateMbps = 2;
        vm.VideoOutput = vm.VideoOutputChoices.Single(c => c.Value);
        Assert.True(vm.VideoBitrateBlockedBySplit);

        Assert.True(vm.Apply());

        Assert.Equal(0, mp4.Media.VideoBitrateKbps);
        Assert.False(mp4.Media.ConstantBitrate);
    }

    [AvaloniaFact]
    public void Cbr_is_not_saved_for_a_codec_that_cant_take_it()
    {
        var (mp4, vm) = Editor();
        vm.VideoBitrateMbps = 2;
        vm.ConstantBitrate = true;
        Assert.True(vm.CanConstantBitrate);
        vm.VideoCodecChoice = vm.VideoCodecs.Single(c => c.Value == VideoCodec.Av1);
        Assert.False(vm.CanConstantBitrate);

        Assert.True(vm.Apply());

        Assert.Equal(2000, mp4.Media.VideoBitrateKbps);
        Assert.False(mp4.Media.ConstantBitrate);
    }
}
