// Visual evidence for the "Copy image" donut action (#1597): renders the toolbar editor with the action in the
// available-actions palette, and the image donut with the action on its front face.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public sealed class ImageClipboardVisualTests
{
    [AvaloniaFact]
    public void Copy_image_slice_renders_in_the_donut_and_in_the_toolbar_palette()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var images = store.Profiles.Single(p => p.Id == "images");
        var action = BuiltInData.CopyImageId;
        var savedFront = images.PresetIds.ToList();
        var dir = Directory.CreateTempSubdirectory("filee-copy-image-visual-").FullName;
        try
        {
            using (var png = new ImageMagick.MagickImage(ImageMagick.MagickColors.Transparent, 32, 32))
                png.Write(Path.Combine(dir, "picture.png"), ImageMagick.MagickFormat.Png);

            // First: the action is in the available actions palette of Settings → Donut toolbar.
            images.PresetIds.Remove(action);
            using var main = new MainWindowViewModel(AppHost.Services, AppHost.Get<Filee.Core.Localization.ILocalizer>(),
                AppHost.Get<UpdateService>(), store);
            main.Navigate("toolbar");
            var window = new MainWindow { DataContext = main, Width = 1080, Height = 820 };
            window.Show();
            RenderTests.Pump();
            if (main.CurrentPage is ToolbarPageViewModel toolbar)
            {
                toolbar.SelectedProfile = toolbar.Profiles.Single(p => p.Profile.Id == "images");
                for (var i = 0; i < 60 && !toolbar.HasJudgement("images", action); i++)
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs(Avalonia.Threading.DispatcherPriority.Background);
                toolbar.SelectedTab = toolbar.Tabs.FirstOrDefault(t => t.Id == PaletteTab.Edit);
                RenderTests.Pump();
                Assert.True(toolbar.VisiblePalette.Any(chip => chip.PresetId == action),
                    $"Palette={toolbar.Palette.Count}, Visible={toolbar.VisiblePalette.Count}, " +
                    $"Tab={toolbar.SelectedTab?.Id}, Judged={toolbar.HasJudgement("images", action)}");
                toolbar.PaletteSearch = "Copy image";
                RenderTests.Pump();
                Assert.Single(toolbar.VisiblePalette, chip => chip.PresetId == action);
            }
            RenderTests.Save(window, "issue-1597-toolbar-en.png");
            window.Close();

            // Then: placed on the front face of the image donut, with its clip icon and caption.
            images.PresetIds.Add(action);
            var vm = AppHost.Get<RadialViewModel>();
            vm.Load([Path.Combine(dir, "picture.png")], clickMode: true);
            var donut = new RadialWindow { DataContext = vm };
            donut.Show();
            donut.DonutControl.SetExternalHighlight(vm.Items.Count - 1);
            RenderTests.Pump();
            Assert.Contains(vm.Items, item => item.Id == action && item.Caption == "Clipboard" && item.IsEnabled);
            RenderTests.Save(donut, "issue-1597-donut-en.png");
            donut.Close();
        }
        finally
        {
            images.PresetIds.Clear();
            images.PresetIds.AddRange(savedFront);
            Directory.Delete(dir, true);
        }
    }
}
