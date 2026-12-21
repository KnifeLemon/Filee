// "Clean" in the Pixelate / blur window, manual only in Juanvert (text recognition is out of scope): the boxes are
// drawn by hand, the size to shrink to is checked, and saving starts Clean's conversion.

using System.IO;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Shrink;
using ImageMagick;
using static Filee.App.Tests.RenderTests;

namespace Filee.App.Tests;

public class CleanWindowTests
{
    private static string Picture(string folder, string name = "shot.png")
    {
        var path = Path.Combine(folder, name);
        using var image = new MagickImage(new MagickColor("#F4F1EA"), 1600, 1000);
        image.Write(path, MagickFormat.Png);
        return path;
    }

    private static void WithWindow(string language, Action<HideWindow, HideWindowViewModel, List<(string Path, Preset Conversion)>> act,
        string targetSize = "")
    {
        TestServices.EnsureInitialized(language);
        var store = AppHost.Get<UserDataStore>();
        var tool = BuiltInData.CleanPresets().Single();
        tool.Clean!.Mode = CleanMode.Manual;
        tool.Clean!.TargetSize = targetSize;
        var folder = Directory.CreateTempSubdirectory("filee-clean-").FullName;
        var exported = new List<(string, Preset)>();
        HideWindow? window = null;
        try
        {
            var clean = new CleanContext(SizePresets.BuiltIn,
                (path, areas, bytes) => CleanTool.ConversionOf(tool, "png", new Filee.Core.Conversion.RoutePlanner([]), areas, bytes));
            var vm = new HideWindowViewModel([Picture(folder)], tool, AppHost.Get<ILocalizer>(), store,
                _ => BuiltInData.SameAsSource, (path, conversion) => exported.Add((path, conversion)), clean: clean);
            window = new HideWindow { DataContext = vm, Width = 1040, Height = 720 };
            window.Show();
            WaitFor(() => vm.PreviewImage is not null && !vm.IsBusy);
            act(window, vm, exported);
        }
        finally
        {
            if (window?.IsVisible == true)
                window.Close();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void Manual_mode_saves_without_a_box_too()
    {
        WithWindow("en", (window, vm, exported) =>
        {
            Assert.True(vm.IsClean);
            Assert.Equal("Clean", vm.WindowTitle);
            Assert.Equal(0, vm.Areas.Count);
            Assert.Equal(HideStyle.Box, vm.Style);                       // a solid box by default
            Assert.False(vm.ShowBlurWarning);
            Assert.True(vm.CanSave, "Clean saves without a box too: the metadata goes");

            Pump();
            Save(window, "clean-manual-en.png");

            vm.SaveCommand.Execute(null);
            WaitFor(() => exported.Count == 1);
            var conversion = exported[0].Conversion;
            Assert.Empty(conversion.Image.HiddenAreas!);
            Assert.False(conversion.Image.KeepMetadata);
            Assert.Equal("{name}.clean", conversion.Output.FileNamePattern);
        });
    }

    [AvaloniaFact]
    public void The_slice_takes_pictures_and_pdfs_and_nothing_else()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var clean = BuiltInData.CleanPresets().Single();
        var availability = new PresetAvailability(new ConverterCatalog([]), loc, []);
        var (jpg, pdf, mp3) = (FormatRegistry.Get("jpg"), FormatRegistry.Get("pdf"), FormatRegistry.Get("mp3"));

        Assert.Null(availability.Check(clean, [jpg]));
        Assert.Null(availability.Check(clean, [pdf]));
        Assert.Null(availability.Check(clean, [mp3, jpg]));
        Assert.Equal(loc["error.unsupported_source"], availability.Check(clean, [mp3]));
    }

    [AvaloniaFact]
    public void Blur_shows_the_warning()
    {
        WithWindow("en", (_, vm, _) =>
        {
            vm.SetStyle(HideStyle.Blur);
            Assert.True(vm.ShowBlurWarning);
            vm.SetStyle(HideStyle.Box);
            Assert.False(vm.ShowBlurWarning);
        });
    }

    [AvaloniaFact]
    public void The_size_to_shrink_to_goes_with_the_conversion_or_stops_a_save_that_isnt_one()
    {
        WithWindow("en", (_, vm, exported) =>
        {
            Assert.Equal("200 KB", vm.TargetSize);
            Assert.Equal("= 200 KB", vm.SizeHint);
            vm.TargetSize = "lots";
            vm.SaveCommand.Execute(null);
            Pump();
            Assert.Empty(exported);
            Assert.True(vm.HasStatusNotice);

            // Built-in presets show in the UI language.
            var discord = vm.SizePresets.Single(p => p.Id == "discord");
            Assert.Equal(AppHost.Get<ILocalizer>()["clean.size.discord"], discord.Name);
            vm.PickedSizePreset = discord;
            Assert.Equal("10 MB", vm.TargetSize);
            vm.SaveCommand.Execute(null);
            WaitFor(() => exported.Count == 1);
            Assert.Equal(10_000_000, exported[0].Conversion.Image.TargetSizeBytes);
        }, targetSize: "200 KB");
    }

    [AvaloniaFact]
    public void A_right_to_left_language_shows_the_panel()
    {
        WithWindow("ar", (window, vm, _) =>
        {
            Assert.True(vm.IsClean);
            Pump();
            Save(window, "clean-manual-ar.png");
        });
    }

    [Fact]
    public void Clean_with_filee_hands_its_files_over_for_clean()
    {
        var file = Path.GetTempFileName();
        try
        {
            var clean = CommandLine.Parse(["--clean", file]);
            Assert.True(clean.Clean);
            Assert.Equal([Path.GetFullPath(file)], clean.ConvertFiles);
            Assert.False(CommandLine.Parse(["--convert", file]).Clean);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
            Dispatcher.UIThread.RunJobs();
    }

    private static void WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 3000 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Assert.True(condition());
    }
}
