// "Read QR code" (#875): palette-only no-output action, image-only availability, safe links, result cards and toast.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using Filee.Core.Web;
using ImageMagick;
using ZXing;
using ZXing.Common;
using ZXing.Rendering;

namespace Filee.App.Tests;

public sealed class ReadCodeActionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "filee-read-code-action-" + Guid.NewGuid().ToString("N"));

    public ReadCodeActionTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData("https://example.com/menu", CodeLinkKind.Web)]
    [InlineData("http://example.com/path?a=1", CodeLinkKind.Web)]
    [InlineData("mailto:someone@example.com", CodeLinkKind.Mailto)]
    [InlineData("file:///C:/secret.txt", CodeLinkKind.None)]
    [InlineData("javascript:alert(1)", CodeLinkKind.None)]
    [InlineData("WIFI:S:MyNet;T:WPA;P:secret;;", CodeLinkKind.None)]
    [InlineData("Hall B · Row 4 · Seat 12", CodeLinkKind.None)]
    [InlineData("http://", CodeLinkKind.None)]
    [InlineData("mailto:", CodeLinkKind.None)]
    public void Only_http_https_and_mailto_links_may_be_opened(string text, CodeLinkKind expected)
    {
        Assert.Equal(expected, CodeLink.KindOf(text));
        Assert.Equal(new DecodedCode(text, CodeSymbology.Qr).IsLink, expected != CodeLinkKind.None);
    }

    [Fact]
    public void Read_code_is_a_built_in_action_in_the_actions_palette_on_no_donut()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ReadCodeId);
        Assert.Equal(PresetKind.Action, preset.Kind);
        Assert.Equal(Preset.ReadCodeAction, preset.Action);
        Assert.Equal(Preset.ActionTarget, preset.TargetFormat);
        Assert.Equal("preset.read_code", preset.NameKey);
        Assert.Equal(PaletteTab.Actions, ToolbarPageViewModel.TabOf(preset));
        Assert.All(BuiltInData.CreateProfiles(), profile =>
            Assert.DoesNotContain(BuiltInData.ReadCodeId, profile.PresetIds.Concat(profile.BackPresetIds ?? [])));
    }

    [AvaloniaFact]
    public void Read_code_is_usable_on_pictures_and_greyed_on_other_files()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var availability = new PresetAvailability(new ConverterCatalog([]), loc, []);
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ReadCodeId);
        var png = FormatRegistry.Get("png");
        var pdf = FormatRegistry.Get("pdf");

        Assert.Null(availability.Check(preset, [png]));
        Assert.Null(availability.Check(preset, [png, pdf]));
        Assert.Equal(loc["error.images_only"], availability.Check(preset, [pdf]));
        Assert.Equal(loc["error.images_only"], availability.Check(preset, [FormatRegistry.Get("folder")]));
        Assert.Null(availability.ForPalette([png, pdf]).Judge(preset).Reason);
    }

    [Fact]
    public void Non_pictures_among_the_dropped_files_are_left_out()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ReadCodeId);
        var sources = RadialController.SourcesFor(preset,
            [Path.Combine(_folder, "menu.png"), Path.Combine(_folder, "receipt.pdf"), _folder]);
        Assert.Equal([Path.Combine(_folder, "menu.png")], sources);
    }

    [Fact]
    public void Migration_168_adds_the_action_to_existing_libraries_without_touching_donuts()
    {
        var presets = BuiltInData.CreatePresets().Where(p => p.Id != BuiltInData.ReadCodeId).ToList();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.BackPresetIds ??= [];
        static List<(string Id, string Front, string Back, string Extensions)> Snapshot(IEnumerable<ToolbarProfile> list) =>
            [.. list.Select(p => (p.Id, string.Join(",", p.PresetIds), string.Join(",", p.BackPresetIds ?? []),
                string.Join(",", p.Extensions)))];
        var before = Snapshot(profiles);

        Assert.True(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion - 1, presets, profiles));
        Assert.Contains(presets, p => p.Id == BuiltInData.ReadCodeId);
        Assert.Equal(before, Snapshot(profiles));
    }

    [AvaloniaFact]
    public void Codes_notice_titles_copy_and_open_link_only_for_safe_schemes()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var copied = new List<string>();
        var opened = new List<Uri>();
        var dismissed = 0;
        var codes = new[]
        {
            new DecodedCode("https://example.com/menu", CodeSymbology.Qr),
            new DecodedCode("Hall B · Row 4 · Seat 12", CodeSymbology.DataMatrix),
        };
        var notice = new CodesNotice(Path.Combine(_folder, "poster.jpg"), codes, loc, _ => dismissed++,
            copy: text => { copied.Add(text); return Task.CompletedTask; },
            open: uri => { opened.Add(uri); return Task.CompletedTask; });

        Assert.Equal("2 codes in poster.jpg", notice.Title);
        Assert.True(notice.HasCodes);
        Assert.True(notice.CanCopyAll);
        Assert.Null(notice.Hint);
        Assert.True(notice.Rows[0].IsLink);
        Assert.NotNull(notice.Rows[0].OpenLinkCommand);
        Assert.False(notice.Rows[1].IsLink);
        Assert.Null(notice.Rows[1].OpenLinkCommand);

        notice.Rows[0].CopyCommand.Execute(null);
        Assert.Equal(["https://example.com/menu"], copied);
        notice.Rows[0].OpenLinkCommand!.Execute(null);
        Assert.Equal("https://example.com/menu", Assert.Single(opened).ToString());

        notice.CopyAllCommand.Execute(null);
        Assert.Contains("https://example.com/menu" + Environment.NewLine + "Hall B · Row 4 · Seat 12", copied);
        notice.DismissCommand.Execute(null);
        Assert.Equal(1, dismissed);

        var one = new CodesNotice(Path.Combine(_folder, "menu.png"), [codes[0]], loc, _ => { });
        Assert.Equal("QR code in menu.png", one.Title);
        Assert.False(one.CanCopyAll);
        var empty = new CodesNotice(Path.Combine(_folder, "receipt.jpg"), [], loc, _ => { });
        Assert.Equal("No code found in receipt.jpg", empty.Title);
        Assert.Equal(loc["toast.read_code.empty_hint"], empty.Hint);
    }

    [AvaloniaFact]
    public void Toast_window_shows_selectable_code_rows_with_copy_and_open_link()
    {
        TestServices.EnsureInitialized("en");
        var service = AppHost.Get<ConversionService>();
        service.ToastJobs.Clear();
        service.CodeNotices.Clear();
        var toast = new ToastWindow { DataContext = service };
        try
        {
            var notice = new CodesNotice(Path.Combine(_folder, "poster.jpg"),
                [new DecodedCode("https://example.com/menu", CodeSymbology.Qr),
                 new DecodedCode("Hall B · Row 4 · Seat 12", CodeSymbology.DataMatrix)],
                AppHost.Get<ILocalizer>(), n => service.CodeNotices.Remove(n));
            service.CodeNotices.Insert(0, notice);
            Pump();

            Assert.True(toast.IsVisible);
            var title = toast.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "2 codes in poster.jpg");
            Assert.NotNull(title);
            var texts = toast.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Select(t => t.Text).ToList();
            Assert.Contains("https://example.com/menu", texts);
            Assert.Contains("Hall B · Row 4 · Seat 12", texts);
            var openButtons = toast.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && Equals(b.Content, AppHost.Get<ILocalizer>()["toast.read_code.open_link"])).ToList();
            Assert.Single(openButtons);
        }
        finally
        {
            service.CodeNotices.Clear();
            toast.Close();
        }
    }

    [AvaloniaFact]
    public void Read_codes_shows_one_card_per_picture_via_vision_or_zxing()
    {
        TestServices.EnsureInitialized("en");
        var visionFile = Path.Combine(_folder, "vision.png");
        using (var image = new MagickImage(MagickColors.White, 300, 300))
            image.Write(visionFile);
        var png = WriteQr("https://example.com/menu", 360);
        var blank = Path.Combine(_folder, "receipt.png");
        using (var image = new MagickImage(MagickColors.White, 300, 300))
            image.Write(blank);

        // A platform reader (Apple Vision) supplies one result; the other pictures fall back to ZXing.Net.
        var platform = new VisionPlatform(path => Path.GetFileName(path) == "vision.png"
            ? [new DecodedCode("https://example.com/vision", CodeSymbology.Qr)]
            : null);
        var service = MakeService(platform);
        try
        {
            service.ReadCodes([visionFile, png, blank]);
            WaitFor(() => service.CodeNotices.Count == 3);
            Assert.Contains(service.CodeNotices, n => n.HasCodes && n.Rows[0].Text == "https://example.com/vision");
            Assert.Contains(service.CodeNotices, n => n.HasCodes && n.Rows[0].Text == "https://example.com/menu");
            Assert.Contains(service.CodeNotices, n => !n.HasCodes && n.Title == "No code found in receipt.png");
        }
        finally { service.CancelReading(); }
    }

    [AvaloniaFact]
    public void Cards_with_codes_stay_until_closed_while_no_code_cards_dismiss()
    {
        TestServices.EnsureInitialized("en");
        var blank = Path.Combine(_folder, "receipt.png");
        using (var image = new MagickImage(MagickColors.White, 300, 300))
            image.Write(blank);
        var png = WriteQr("https://example.com/menu", 360);

        var service = MakeService(new NullPlatformServices());
        var dismissals = new List<Action>();
        service.ScheduleToastDismissal = (action, _) =>
        {
            dismissals.Add(action);
            return new Disposable();
        };
        try
        {
            service.ReadCodes([blank, png]);
            WaitFor(() => service.CodeNotices.Count == 2);
            Assert.Single(dismissals);
            dismissals[0]();
            Assert.Single(service.CodeNotices);
            Assert.True(service.CodeNotices[0].HasCodes);
            Assert.Equal("QR code in " + Path.GetFileName(png), service.CodeNotices[0].Title);
        }
        finally { service.CancelReading(); }
    }

    private ConversionService MakeService(IPlatformServices platform) =>
        new(AppHost.Get<JobQueue>(), AppHost.Get<UserDataStore>(), AppHost.Get<ILocalizer>(), platform,
            AppHost.Get<WebDownloader>());

    private string WriteQr(string text, int size)
    {
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = size, Height = size, Margin = 8 },
            Renderer = new PixelDataRenderer { Foreground = PixelDataRenderer.Color.Black, Background = PixelDataRenderer.Color.White },
        };
        var pixels = writer.Write(text);
        // PixelDataRenderer writes BGRA32; convert to RGB24 for ImageMagick's raw reader.
        var rgb = new byte[pixels.Width * pixels.Height * 3];
        for (int i = 0, p = 0; i < rgb.Length; i += 3, p += 4)
        {
            rgb[i] = pixels.Pixels[p + 2];
            rgb[i + 1] = pixels.Pixels[p + 1];
            rgb[i + 2] = pixels.Pixels[p];
        }
        var settings = new MagickReadSettings
        {
            Format = MagickFormat.Rgb,
            Width = (uint)pixels.Width,
            Height = (uint)pixels.Height,
        };
        using var image = new MagickImage(rgb, settings);
        var path = Path.Combine(_folder, $"qr-{Guid.NewGuid():N}.png");
        image.Write(path);
        return path;
    }

    private static void WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    private static void Pump()
    {
        for (var i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private sealed class VisionPlatform(Func<string, IReadOnlyList<DecodedCode>?> read) : IPlatformServices
    {
        private readonly NullPlatformServices _inner = new();

        public IReadOnlyList<DecodedCode>? ReadCodes(string path) => read(path);
        public bool IsFileManagerAt(int x, int y) => _inner.IsFileManagerAt(x, y);
        public string? ProcessNameAt(int x, int y) => _inner.ProcessNameAt(x, y);
        public IReadOnlyList<string> GetFileManagerSelection() => _inner.GetFileManagerSelection();
        public void SetStartWithSystem(bool enabled, string executablePath) => _inner.SetStartWithSystem(enabled, executablePath);
        public void SetContextMenu(bool enabled, string executablePath, string label) => _inner.SetContextMenu(enabled, executablePath, label);
        public ModernContextMenuState GetModernContextMenuState(string executablePath) => _inner.GetModernContextMenuState(executablePath);
        public Task<ModernContextMenuResult> SetModernContextMenuAsync(bool enabled, string executablePath) =>
            _inner.SetModernContextMenuAsync(enabled, executablePath);
        public void RaiseTopmost(nint windowHandle) => _inner.RaiseTopmost(windowHandle);
        public void RevealInFileManager(string path) => _inner.RevealInFileManager(path);
        public void OpenFile(string path) => _inner.OpenFile(path);
        public int SystemDragThreshold => _inner.SystemDragThreshold;
        public bool PrefersReducedMotion => _inner.PrefersReducedMotion;
    }

    private sealed class Disposable : IDisposable
    {
        public void Dispose() { }
    }
}
