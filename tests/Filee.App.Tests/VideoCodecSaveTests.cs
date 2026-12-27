// The Presets page keeps the video codec: the editor's hidden Live Photo codec list shares the value and lacks AV1 and HAP (#2611).

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.App.Views.Pages;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

[Collection("Motion")]
public sealed class VideoCodecSaveTests
{
    [AvaloniaTheory]
    [InlineData("mp4", VideoCodec.Hevc)]
    [InlineData("mp4", VideoCodec.Av1)]
    [InlineData("webm", VideoCodec.Av1)]
    [InlineData("mov", VideoCodec.HapQ)]
    public void The_chosen_codec_stays_after_saving_on_the_page(string target, VideoCodec codec)
    {
        TestServices.EnsureInitialized("en");
        var folder = Directory.CreateTempSubdirectory("filee-video-codec-").FullName;
        try
        {
            var store = new UserDataStore(folder);
            store.Presets.Clear();
            store.Presets.Add(new Preset { Id = "video", Name = "Video", TargetFormat = target });
            store.SaveLibrary();
            var vm = new PresetsPageViewModel(store, AppHost.Get<ILocalizer>(), AppHost.Get<WindowService>());
            var window = new Window { Width = 1100, Height = 900, Content = new PresetsPage { DataContext = vm } };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            vm.Editor!.VideoCodecChoice = vm.Editor.VideoCodecs.Single(c => c.Value == codec);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(codec, vm.Editor.VideoCodecChoice.Value);

            // Saving opens the preset in a new editor; a second save writes what that one shows.
            for (var save = 0; save < 2; save++)
            {
                vm.SaveCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SaveResult.Succeeded, vm.SaveResult);
                Assert.Equal(codec, vm.Editor!.VideoCodecChoice.Value);
                Assert.Equal(codec, store.FindPreset("video")!.Media.VideoCodec);
            }
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // The other way round: the hidden list of video codecs has only the usual one for a picture.
    [AvaloniaFact]
    public void The_codec_of_a_live_photo_stays_after_saving_on_the_page()
    {
        TestServices.EnsureInitialized("en");
        var folder = Directory.CreateTempSubdirectory("filee-video-codec-").FullName;
        try
        {
            var store = new UserDataStore(folder);
            store.Presets.Clear();
            store.Presets.Add(new Preset { Id = "photo", Name = "Photo", TargetFormat = "jpg", Media = { LivePhoto = LivePhotoKind.Apple } });
            store.SaveLibrary();
            var vm = new PresetsPageViewModel(store, AppHost.Get<ILocalizer>(), AppHost.Get<WindowService>());
            var window = new Window { Width = 1100, Height = 900, Content = new PresetsPage { DataContext = vm } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.Editor!.IsLivePhoto);

            vm.Editor.LivePhotoCodecChoice = vm.Editor.LivePhotoCodecs.Single(c => c.Value == VideoCodec.Hevc);
            for (var save = 0; save < 2; save++)
            {
                vm.SaveCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SaveResult.Succeeded, vm.SaveResult);
                Assert.Equal(VideoCodec.Hevc, vm.Editor!.LivePhotoCodecChoice.Value);
                Assert.Equal(VideoCodec.Hevc, store.FindPreset("photo")!.Media.VideoCodec);
            }
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
