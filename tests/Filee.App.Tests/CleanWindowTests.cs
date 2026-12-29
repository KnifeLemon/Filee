// "Clean" in the Pixelate / blur window: what text recognition finds is boxed (auto) or a click away (manual), each found
// item can be left in view, the size to shrink to is checked, and saving starts Clean's conversion. A recognizer of the
// test's own stands in for Windows' or Tesseract, so the boxes are known.

using System.IO;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Core.Settings;
using Filee.Core.Shrink;
using ImageMagick;
using static Filee.App.Tests.RenderTests;
using Border = Avalonia.Controls.Border;

namespace Filee.App.Tests;

public class CleanWindowTests
{
    /// <summary>Reads an e-mail address and an IP address off any 1600 × 1000 picture, at known places.</summary>
    private sealed class FakeOcr : IOcrProvider
    {
        public int Reads;

        /// <summary>The pictures asked for, in order.</summary>
        public List<string> Paths { get; } = [];
        public string Id => "fake";
        public bool IsAvailable => true;

        /// <summary>Holds the read until it is completed (a slow recognizer).</summary>
        public TaskCompletionSource? Gate;

        /// <summary>The gated read doesn't notice that it was cancelled until the gate opens.</summary>
        public bool StopsLate;

        /// <summary>Addresses read besides the two, in a grid (past the window's frame limit).</summary>
        public int ExtraAddresses;

        public async Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct)
        {
            Reads++;
            Paths.Add(Path.GetFileName(imagePath));
            if (Gate is { } gate)
                await (StopsLate ? gate.Task : gate.Task.WaitAsync(ct));
            List<TextLine> lines =
            [
                new TextLine([new TextWord("Mail", new TextBox(100, 100, 80, 30)), new TextWord("jane@corp.io", new TextBox(200, 100, 240, 30))]),
                new TextLine([new TextWord("Server", new TextBox(100, 300, 120, 30)), new TextWord("10.20.30.40", new TextBox(240, 300, 220, 30))]),
                new TextLine([new TextWord("Nothing", new TextBox(100, 500, 140, 30)), new TextWord("here", new TextBox(260, 500, 80, 30))]),
            ];
            for (var i = 0; i < ExtraAddresses; i++)
                lines.Add(new TextLine([new TextWord($"u{i}@x.io", new TextBox(600 + i % 10 * 95, 560 + i / 10 * 30, 90, 20))]));
            return new RecognizedPage(1600, 1000, lines);
        }
    }

    private static string Picture(string folder, string name = "shot.png")
    {
        var path = Path.Combine(folder, name);
        using var image = new MagickImage(new MagickColor("#F4F1EA"), 1600, 1000);
        image.Write(path, MagickFormat.Png);
        return path;
    }

    private static void WithWindow(string language, CleanMode mode, Action<HideWindow, HideWindowViewModel, FakeOcr, List<(string Path, Preset Conversion)>> act,
        string targetSize = "", Action<FakeOcr>? setUp = null, bool twoPictures = false)
    {
        TestServices.EnsureInitialized(language);
        var store = AppHost.Get<UserDataStore>();
        var tool = BuiltInData.CleanPresets().Single();
        tool.Clean!.Mode = mode;
        tool.Clean!.TargetSize = targetSize;
        var folder = Directory.CreateTempSubdirectory("filee-clean-").FullName;
        var ocr = new FakeOcr();
        setUp?.Invoke(ocr);
        var exported = new List<(string, Preset)>();
        HideWindow? window = null;
        try
        {
            var clean = new CleanContext(ocr, SizePresets.BuiltIn,
                (path, areas, bytes) => CleanTool.ConversionOf(tool, "png", new Filee.Core.Conversion.RoutePlanner([]), areas, bytes));
            var vm = new HideWindowViewModel(twoPictures ? [Picture(folder), Picture(folder, "second.png")] : [Picture(folder)], tool, AppHost.Get<ILocalizer>(), store,
                _ => BuiltInData.SameAsSource, (path, conversion) => exported.Add((path, conversion)), clean: clean);
            window = new HideWindow { DataContext = vm, Width = 1040, Height = 720 };
            window.Show();
            WaitFor(() => vm.PreviewImage is not null && !vm.IsBusy && (ocr.Gate is not null || !vm.IsFinding));
            act(window, vm, ocr, exported);
        }
        finally
        {
            if (window?.IsVisible == true)
                window.Close();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void Auto_mode_boxes_what_it_finds_and_each_box_can_be_turned_off()
    {
        WithWindow("en", CleanMode.Auto, (window, vm, ocr, exported) =>
        {
            Assert.True(vm.IsClean);
            Assert.Equal("Clean", vm.WindowTitle);
            Assert.Equal(1, ocr.Reads);
            Assert.Equal(2, vm.Findings.Count);
            Assert.Equal(["Email", "IP address"], vm.Findings.Select(f => f.Kind));
            Assert.Equal(2, vm.Areas.Count);
            Assert.DoesNotContain("jane@corp.io", vm.Findings[0].Text); // masked in the list
            Assert.Equal(HideStyle.Box, vm.Style);                       // a solid box by default
            Assert.False(vm.ShowBlurWarning);

            // The IP address may stay visible.
            vm.Findings[1].IsOn = false;
            Assert.Equal(1, vm.Areas.Count);
            vm.Findings[1].IsOn = true;
            Assert.Equal(2, vm.Areas.Count);
            vm.Findings[1].IsOn = false;

            Pump();
            Save(window, "clean-auto-en.png");

            vm.SaveCommand.Execute(null);
            WaitFor(() => exported.Count == 1);
            var conversion = exported[0].Conversion;
            var area = Assert.Single(conversion.Image.HiddenAreas!);
            Assert.InRange(area.X, 200.0 / 1600 - 0.01, 200.0 / 1600);   // the address, with its padding
            Assert.Equal(HideStyle.Box, area.Style);
            Assert.False(conversion.Image.KeepMetadata);
            Assert.Equal("{name}.clean", conversion.Output.FileNamePattern);
        });
    }

    [AvaloniaFact]
    public void Manual_mode_reads_nothing_until_asked()
    {
        WithWindow("en", CleanMode.Manual, (_, vm, ocr, _) =>
        {
            Assert.Equal(0, ocr.Reads);
            Assert.Empty(vm.Findings);
            Assert.True(vm.CanSave, "Clean saves without a box too: the metadata goes");
            vm.FindCommand.Execute(null);
            WaitFor(() => !vm.IsFinding && vm.Findings.Count == 2);
            Assert.Equal(1, ocr.Reads);
        });
    }

    [AvaloniaTheory]
    [InlineData("en", CleanMode.Manual, 1040, 720)]
    [InlineData("en", CleanMode.Auto, 680, 500)]
    [InlineData("ar", CleanMode.Manual, 1040, 720)] // the card is on the left
    [InlineData("ar", CleanMode.Auto, 680, 500)]
    public void The_card_leaves_the_whole_picture_free(string language, CleanMode mode, double width, double height)
    {
        WithWindow(language, mode, (window, vm, _, _) =>
        {
            window.Width = width;
            window.Height = height;
            Dispatcher.UIThread.RunJobs();
            var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CleanPanel");
            Assert.True(card.IsEffectivelyVisible);
            var canvas = window.HideCanvas;
            Rect InWindow(Visual visual, Rect place) => place.TransformToAABB(visual.TransformToVisual(window)!.Value);
            var picture = InWindow(canvas, canvas.CalculateImageBounds());
            var panel = InWindow(card, new Rect(card.Bounds.Size));
            Assert.False(picture.Intersects(panel), $"picture {picture}, card {panel}");
            Assert.True(picture.Width > 250, $"picture {picture}");
            Save(window, $"clean-card-{language}-{mode}-{width}.png");
        });
    }

    [AvaloniaFact]
    public void Save_waits_until_the_picture_is_read()
    {
        var gate = new TaskCompletionSource();
        WithWindow("en", CleanMode.Auto, (_, vm, _, exported) =>
        {
            WaitFor(() => vm.IsFinding);
            Assert.False(vm.CanSave);
            Assert.False(vm.SaveCommand.CanExecute(null));
            vm.SaveCommand.Execute(null);
            Pump();
            Assert.Empty(exported);

            gate.SetResult();
            WaitFor(() => !vm.IsFinding);
            Assert.True(vm.CanSave);
            vm.SaveCommand.Execute(null);
            WaitFor(() => exported.Count == 1);
            Assert.Equal(2, exported[0].Conversion.Image.HiddenAreas!.Count);
        }, setUp: ocr => ocr.Gate = gate);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)] // the first read fails, after the second one has started
    public void Skip_while_a_picture_is_read_reads_the_next_one(bool firstFails)
    {
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        WithWindow("en", CleanMode.Auto, (_, vm, ocr, exported) =>
        {
            WaitFor(() => vm.IsFinding);
            ocr.Gate = second;
            vm.SkipCommand.Execute(null);
            // The first recognizer hasn't stopped yet, and the second picture is read all the same.
            WaitFor(() => ocr.Reads == 2 && !vm.IsBusy);
            Assert.Equal(["shot.png", "second.png"], ocr.Paths);
            Assert.True(vm.IsFinding);
            Assert.False(vm.CanSave);

            // The old run's end changes nothing: no boxes of the first picture, no error, and Save still waits.
            if (firstFails)
                first.SetException(new InvalidOperationException("stopped"));
            else
                first.SetResult();
            for (var i = 0; i < 10; i++)
            {
                Pump();
                Thread.Sleep(10);
            }
            Assert.Empty(vm.Findings);
            Assert.True(vm.IsFinding);
            Assert.False(vm.CanSave);
            Assert.Equal(AppHost.Get<ILocalizer>()["clean.reading"], vm.FindStatus);

            second.SetResult();
            WaitFor(() => !vm.IsFinding);
            Assert.Equal(2, vm.Findings.Count);
            vm.SaveCommand.Execute(null);
            WaitFor(() => exported.Count == 1);
            Assert.Equal("second.png", Path.GetFileName(exported[0].Path));
            Assert.Equal(2, exported[0].Conversion.Image.HiddenAreas!.Count);
        }, setUp: ocr => (ocr.Gate, ocr.StopsLate) = (first, true), twoPictures: true);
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
    public void A_moved_frame_is_still_the_one_turned_off_and_on()
    {
        WithWindow("en", CleanMode.Auto, (_, vm, _, _) =>
        {
            var email = vm.Findings[0];
            // The user nudges the address's frame a little, then unticks it: that frame goes, none other.
            var index = Enumerable.Range(0, vm.Areas.Count).Single(i => vm.Areas.Areas[i] == email.Area);
            vm.Areas.Set(index, email.Area.Translate(new Vector(0.004, 0.002)));
            email.IsOn = false;
            Assert.Equal(1, vm.Areas.Count);
            email.IsOn = true;
            Assert.Equal(2, vm.Areas.Count);
        });
    }

    [AvaloniaFact]
    public void Finds_past_the_frame_limit_are_counted_not_dropped_silently()
    {
        WithWindow("en", CleanMode.Auto, (_, vm, _, _) =>
        {
            Assert.Equal(HideAreaSet.MaxAreas, vm.Areas.Count);
            var unboxed = 2 + 120 - HideAreaSet.MaxAreas;
            Assert.Equal(AppHost.Get<ILocalizer>().Format("clean.found_unboxed", HideAreaSet.MaxAreas, unboxed), vm.FindStatus);
        }, setUp: ocr => ocr.ExtraAddresses = 120);
    }

    [AvaloniaFact]
    public void Blur_shows_the_warning()
    {
        WithWindow("en", CleanMode.Manual, (_, vm, _, _) =>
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
        WithWindow("en", CleanMode.Manual, (_, vm, _, exported) =>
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
            Assert.Equal("20 MB", vm.TargetSize);
            vm.SaveCommand.Execute(null);
            WaitFor(() => exported.Count == 1);
            Assert.Equal(20_000_000, exported[0].Conversion.Image.TargetSizeBytes);
        }, targetSize: "200 KB");
    }

    [AvaloniaFact]
    public void A_right_to_left_language_shows_the_panel()
    {
        WithWindow("ar", CleanMode.Auto, (window, vm, _, _) =>
        {
            Assert.Equal(2, vm.Findings.Count);
            Pump();
            Save(window, "clean-auto-ar.png");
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

    [Theory]
    [InlineData("jane@corp.io", "ja••@co••.io")]
    [InlineData("10.20.30.40", "10.20.30.40")]
    [InlineData("4111 1111 1111 1111", "41•• 11•• 11•• 11••")]
    [InlineData("alice", "al•••")]
    public void Found_text_is_masked_in_the_list(string text, string masked) =>
        Assert.Equal(masked, HideWindowViewModel.Mask(text));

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
