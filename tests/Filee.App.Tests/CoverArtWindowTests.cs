// The Cover art window (#2260): single-song and album captions, cover stack of up to 3 distinct covers, Save disabled
// until a picture is chosen, exports (files, CoverEdit bytes, ReplaceOriginal, Remove only for songs with a picture),
// keeping the earlier picture on failure, damaged songs, closing while reading, language change and RTL, remembered
// Replace the original, failed export, Enter/Esc focus rules, ShowTool window lifecycle, every text whole in every
// language, and light/dark screenshots matching the approved sketch.

using System.Buffers.Binary;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Media;
using ImageMagick;
using ImageMagick.Drawing;

namespace Filee.App.Tests;

public sealed class CoverArtWindowTests : IDisposable
{
    private static readonly byte[] MpegFrame = [0xFF, 0xFB, 0x90, 0x00, 0, 0, 0, 0];

    private readonly string _folder = Directory.CreateTempSubdirectory("filee-cover-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static Preset Tool()
    {
        TestServices.EnsureInitialized("en");
        var tool = AppHost.Get<UserDataStore>().FindPreset(BuiltInData.CoverArtId)
                   ?? BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CoverArtId);
        tool.Output.ReplaceOriginal = false;
        return tool;
    }

    private static void Wait(Func<bool> done, int seconds = 5)
    {
        for (var i = 0; i < seconds * 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Assert.True(done());
    }

    private static void Key(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        if (window.IsVisible)
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static CoverArtWindow Shown(CoverArtViewModel vm, Avalonia.Media.FlowDirection direction = Avalonia.Media.FlowDirection.LeftToRight)
    {
        var window = new CoverArtWindow { DataContext = vm, FlowDirection = direction };
        window.Show();
        RenderTests.Pump();
        return window;
    }

    private (CoverArtViewModel Vm, List<(IReadOnlyList<string> Files, Preset Conversion)> Exported) Create(
        IReadOnlyList<string> files,
        Func<string, CancellationToken, Task<EmbeddedCover?>>? readCover = null,
        bool wait = true)
    {
        var exported = new List<(IReadOnlyList<string>, Preset)>();
        var vm = new CoverArtViewModel(files, Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(),
            (paths, conversion) => exported.Add((paths, conversion)), readCover: readCover);
        if (wait)
            Wait(() => !vm.IsReading);
        return (vm, exported);
    }

    // ───────── Drawn sample pictures and minimal audio files (no FFmpeg) ─────────

    private static byte[] DrawMountainCover(uint size, MagickFormat format = MagickFormat.Jpeg)
    {
        using var img = new MagickImage(new MagickColor("#20344a"), size, size);
        double s = size / 100.0;
        new Drawables()
            .FillColor(new MagickColor("#e9b872"))
            .Circle(66 * s, 36 * s, 83 * s, 36 * s)
            .FillColor(new MagickColor("#3f6b78"))
            .Polygon(new PointD(0, 74 * s), new PointD(28 * s, 48 * s), new PointD(46 * s, 66 * s), new PointD(66 * s, 44 * s), new PointD(100 * s, 78 * s), new PointD(100 * s, 100 * s), new PointD(0, 100 * s))
            .FillColor(new MagickColor("#16222f"))
            .Polygon(new PointD(0, 88 * s), new PointD(34 * s, 66 * s), new PointD(60 * s, 84 * s), new PointD(82 * s, 70 * s), new PointD(100 * s, 84 * s), new PointD(100 * s, 100 * s), new PointD(0, 100 * s))
            .Draw(img);
        return img.ToByteArray(format);
    }

    private static byte[] DrawRingsCover(uint size, MagickFormat format = MagickFormat.Png)
    {
        using var img = new MagickImage(new MagickColor("#d9673f"), size, size);
        double s = size / 100.0;
        new Drawables()
            .FillColor(new MagickColor("#f3dfc1")).Circle(50 * s, 50 * s, 84 * s, 50 * s)
            .FillColor(new MagickColor("#d9673f")).Circle(50 * s, 50 * s, 72 * s, 50 * s)
            .FillColor(new MagickColor("#27384a")).Circle(50 * s, 50 * s, 60 * s, 50 * s)
            .Draw(img);
        return img.ToByteArray(format);
    }

    private static byte[] DrawMeadowCover(uint size, MagickFormat format = MagickFormat.Jpeg)
    {
        using var img = new MagickImage(new MagickColor("#6f9a7d"), size, size);
        double s = size / 100.0;
        new Drawables()
            .FillColor(new MagickColor("#2f4a3c")).Rectangle(0, 60 * s, 100 * s, 100 * s)
            .FillColor(new MagickColor("#f4efe0")).Circle(30 * s, 34 * s, 41 * s, 34 * s)
            .Draw(img);
        return img.ToByteArray(format);
    }

    private static byte[] SolidPng(MagickColor color, uint width = 80, uint height = 60)
    {
        using var img = new MagickImage(color, width, height);
        return img.ToByteArray(MagickFormat.Png);
    }

    private string WritePicture(string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string WriteMp3(string name, byte[]? coverBytes = null, string mime = "image/jpeg")
    {
        var path = Path.Combine(_folder, name);
        if (coverBytes is null)
        {
            File.WriteAllBytes(path, MpegFrame);
            return path;
        }
        byte[] body = [0, .. Encoding.ASCII.GetBytes(mime), 0, 3, 0, .. coverBytes];
        byte[] frameSize = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(frameSize, (uint)body.Length);
        byte[] frame = [.. "APIC"u8, .. frameSize, 0, 0, .. body];
        var tagSize = frame.Length;
        byte[] header = [.. "ID3"u8, 3, 0, 0, (byte)(tagSize >> 21 & 0x7F), (byte)(tagSize >> 14 & 0x7F), (byte)(tagSize >> 7 & 0x7F), (byte)(tagSize & 0x7F)];
        File.WriteAllBytes(path, [.. header, .. frame, .. MpegFrame]);
        return path;
    }

    private string WriteFlac(string name, byte[]? coverBytes = null, string mime = "image/jpeg")
    {
        var path = Path.Combine(_folder, name);
        byte[] streamInfo = [coverBytes is null ? (byte)0x80 : (byte)0x00, 0, 0, 2, 1, 2];
        if (coverBytes is null)
        {
            File.WriteAllBytes(path, [.. "fLaC"u8, .. streamInfo, 0xFF, 0xF8, 1, 2]);
            return path;
        }
        var mimeBytes = Encoding.ASCII.GetBytes(mime);
        var pic = new byte[32 + mimeBytes.Length + coverBytes.Length];
        var at = 0;
        void PutU32(int value)
        {
            BinaryPrimitives.WriteInt32BigEndian(pic.AsSpan(at), value);
            at += 4;
        }
        PutU32(3);
        PutU32(mimeBytes.Length);
        mimeBytes.CopyTo(pic, at);
        at += mimeBytes.Length;
        PutU32(0);
        PutU32(0);
        PutU32(0);
        PutU32(24);
        PutU32(0);
        PutU32(coverBytes.Length);
        coverBytes.CopyTo(pic, at);
        byte[] picHeader = [0x86, (byte)(pic.Length >> 16), (byte)(pic.Length >> 8), (byte)pic.Length];
        File.WriteAllBytes(path, [.. "fLaC"u8, .. streamInfo, .. picHeader, .. pic, 0xFF, 0xF8, 1, 2]);
        return path;
    }

    // ───────── Captions, stack and Save/Remove state ─────────

    [AvaloniaFact]
    public void Single_song_and_album_captions_and_cover_stack()
    {
        var a = DrawMountainCover(200, MagickFormat.Jpeg);
        var b = DrawRingsCover(120, MagickFormat.Png);
        var c = DrawMeadowCover(120, MagickFormat.Jpeg);
        var d = SolidPng(MagickColors.Violet, 100, 100);

        // One song with a cover: single image fills the square, no extra-songs pill.
        var (one, _) = Create([WriteFlac("01 - Morning Tide.flac", a, "image/jpeg")]);
        try
        {
            Assert.Equal("01 - Morning Tide.flac", one.FileName);
            Assert.Equal("", one.SongsText);
            Assert.Equal("200 × 200, JPG", one.NowCaption);
            Assert.True(one.HasSingleNowCover);
            Assert.False(one.HasCoverStack);
            Assert.False(one.ShowNoCover);
            Assert.Equal("Save", one.SaveText);
            Assert.False(one.SaveCommand.CanExecute(null));
            Assert.True(one.RemoveCommand.CanExecute(null));
        }
        finally
        {
            one.Dispose();
        }

        // One song without a cover: muted "No cover", Remove disabled.
        var (empty, _) = Create([WriteMp3("bare.mp3")]);
        try
        {
            Assert.Equal("No cover", empty.NowCaption);
            Assert.True(empty.ShowNoCover);
            Assert.False(empty.HasSingleNowCover);
            Assert.False(empty.HasCoverStack);
            Assert.False(empty.RemoveCommand.CanExecute(null));
        }
        finally
        {
            empty.Dispose();
        }

        // Two songs: one has a cover, one has none.
        var (pair, _) = Create([WriteMp3("01.mp3", a), WriteMp3("02.mp3")]);
        try
        {
            Assert.Equal("and 1 more song", pair.SongsText);
            Assert.Equal("200 × 200, JPG, 1 song has none", pair.NowCaption);
            Assert.True(pair.HasSingleNowCover);
            Assert.Equal("Save 2 songs", pair.SaveText);
        }
        finally
        {
            pair.Dispose();
        }

        // Four distinct covers + two without: stack keeps only the first 3 bitmaps, caption reports all 4 and 2 none.
        var (album, _) = Create([
            WriteMp3("s1.mp3", a), WriteMp3("s2.mp3", a),
            WriteMp3("s3.mp3", b, "image/png"), WriteMp3("s4.mp3", c),
            WriteMp3("s5.mp3", d, "image/png"), WriteMp3("s6.mp3"), WriteMp3("s7.mp3"),
        ]);
        try
        {
            Assert.Equal("and 6 more songs", album.SongsText);
            Assert.Equal("4 different covers, 2 songs have none", album.NowCaption);
            Assert.False(album.HasSingleNowCover);
            Assert.True(album.HasCoverStack);
            Assert.Equal(3, album.NowCovers.Count);
            Assert.Equal(3, album.StackItems.Count);
            Assert.Equal(166, album.StackSize);
            Assert.Equal([(36d, 0d), (18d, 18d), (0d, 36d)], album.StackItems.Select(i => (i.Left, i.Top)));
            Assert.Equal("Save 7 songs", album.SaveText);
        }
        finally
        {
            album.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Choosing_clearing_and_exporting_save_and_remove()
    {
        var withCover = WriteMp3("01.mp3", DrawMountainCover(120));
        var withoutCover = WriteMp3("02.mp3");
        var smallPic = WritePicture("small.png", SolidPng(MagickColors.Coral, 120, 90));
        var largePic = WritePicture("album.png", DrawRingsCover(1600, MagickFormat.Png));

        var (vm, exported) = Create([withCover, withoutCover]);
        var closed = 0;
        vm.CloseRequested += () => closed++;
        try
        {
            Assert.False(vm.CanSave);
            Assert.False(vm.SaveCommand.CanExecute(null));
            Assert.Equal("JPG, PNG, WebP, BMP, GIF or TIFF", vm.NewCaption);
            Assert.Equal("", vm.NewShrunkCaption);

            await vm.ChooseAsync(smallPic);
            Assert.True(vm.CanSave);
            Assert.True(vm.SaveCommand.CanExecute(null));
            Assert.Equal("small.png, 120 × 90", vm.NewCaption);
            Assert.Equal("", vm.NewShrunkCaption);

            vm.ClearPictureCommand.Execute(null);
            Assert.False(vm.CanSave);
            Assert.Equal("JPG, PNG, WebP, BMP, GIF or TIFF", vm.NewCaption);

            // Large picture (> 1500 px): shrunk caption appears with saved dimensions.
            await vm.ChooseAsync(largePic);
            Assert.Equal("album.png, 1600 × 1600", vm.NewCaption);
            Assert.Equal("Large picture: saved as JPG, 1500 × 1500", vm.NewShrunkCaption);

            vm.ReplaceOriginal = true;
            vm.SaveCommand.Execute(null);

            var (savedFiles, savedPreset) = Assert.Single(exported);
            Assert.Equal([withCover, withoutCover], savedFiles);
            Assert.True(savedPreset.Output.ReplaceOriginal);
            Assert.NotNull(savedPreset.CoverEdit?.Bytes);
            Assert.Equal(("image/jpeg", 1500, 1500), (savedPreset.CoverEdit!.MimeType, savedPreset.CoverEdit.Width, savedPreset.CoverEdit.Height));
            Assert.Equal(1, closed);

            // Remove exports ONLY the songs that have a picture.
            exported.Clear();
            closed = 0;
            vm.ReplaceOriginal = false;
            vm.RemoveCommand.Execute(null);

            var (removedFiles, removedPreset) = Assert.Single(exported);
            Assert.Equal([withCover], removedFiles);
            Assert.False(removedPreset.Output.ReplaceOriginal);
            Assert.Null(removedPreset.CoverEdit?.Bytes);
            Assert.Equal(1, closed);
        }
        finally
        {
            vm.ReplaceOriginal = false;
            vm.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Failing_picture_shows_error_and_keeps_earlier_picture()
    {
        var song = WriteMp3("01.mp3");
        var good = WritePicture("good.png", SolidPng(MagickColors.Teal, 100, 80));
        var bad = WritePicture("broken.png", Encoding.UTF8.GetBytes("not a picture"));
        var (vm, _) = Create([song]);
        try
        {
            await vm.ChooseAsync(good);
            var earlier = vm.Picture;
            Assert.NotNull(earlier);
            Assert.Equal("", vm.Error);

            await vm.ChooseAsync(bad);
            Assert.Same(earlier, vm.Picture);
            Assert.True(vm.CanSave);
            Assert.Equal("good.png, 100 × 80", vm.NewCaption);
            Assert.Equal("The picture could not be read or its type is not supported", vm.Error);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [AvaloniaFact]
    public void Damaged_songs_are_not_counted_as_none_and_all_damaged_shows_unreadable()
    {
        var good = WriteMp3("good.mp3", DrawMountainCover(100));
        var broken = Path.Combine(_folder, "broken.mp3");
        File.WriteAllText(broken, "not audio");

        var (mixed, _) = Create([good, broken]);
        try
        {
            Assert.Equal("100 × 100, JPG", mixed.NowCaption);
            Assert.True(mixed.RemoveCommand.CanExecute(null));
        }
        finally
        {
            mixed.Dispose();
        }

        var (onlyBroken, _) = Create([broken]);
        try
        {
            Assert.Equal("This audio file is damaged or built in a way Filee can't change safely", onlyBroken.NowCaption);
            Assert.False(onlyBroken.ShowNoCover);
            Assert.False(onlyBroken.RemoveCommand.CanExecute(null));
        }
        finally
        {
            onlyBroken.Dispose();
        }
    }

    [AvaloniaFact]
    public void Closing_while_reading_cancels_the_read()
    {
        var gate = new TaskCompletionSource();
        CancellationToken observed = default;
        var started = false;
        var song = WriteMp3("01.mp3");
        var (vm, exported) = Create([song], readCover: async (_, ct) =>
        {
            observed = ct;
            started = true;
            await gate.Task.WaitAsync(ct);
            return null;
        }, wait: false);
        var window = Shown(vm);
        Wait(() => started);
        Assert.True(vm.IsReading);
        Assert.Equal("", vm.NowCaption);
        Assert.False(vm.RemoveCommand.CanExecute(null));

        Key(window, Avalonia.Input.Key.Escape);

        Assert.False(window.IsVisible);
        Assert.True(observed.IsCancellationRequested);
        gate.SetResult();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(exported);
    }

    [AvaloniaFact]
    public async Task Texts_and_arrow_follow_language_change()
    {
        var song1 = WriteMp3("01.mp3", DrawMountainCover(100));
        var song2 = WriteMp3("02.mp3");
        var pic = WritePicture("big.png", DrawRingsCover(1600, MagickFormat.Png));
        var (vm, _) = Create([song1, song2]);
        await vm.ChooseAsync(pic);
        var languages = AppHost.Get<LocalizationService>();
        try
        {
            languages.SetLanguage("de");
            var loc = AppHost.Get<ILocalizer>();
            Assert.Equal(loc["cover.and_one"], vm.SongsText);
            Assert.Equal(loc.Format("cover.save_many", 2), vm.SaveText);
            Assert.Contains(loc["cover.none_one"], vm.NowCaption);
            Assert.Equal(loc.Format("cover.large", 1500, 1500), vm.NewShrunkCaption);
            Assert.Equal("→", vm.Arrow);

            languages.SetLanguage("ar");
            Assert.Equal("←", vm.Arrow);
            Assert.Contains("\u2066100 × 100\u2069", vm.NowCaption);
            Assert.Contains("\u20661600 × 1600\u2069", vm.NewCaption);
        }
        finally
        {
            languages.SetLanguage("en");
            vm.Dispose();
        }
    }

    [AvaloniaFact]
    public void Replace_the_original_is_remembered_in_this_tool_alone()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var shift = store.FindPreset(BuiltInData.ShiftDatesId)!;
        var shiftBefore = shift.Output.ReplaceOriginal;
        var song = WriteMp3("01.mp3");
        var (vm, _) = Create([song]);
        try
        {
            vm.ReplaceOriginal = true;
            Assert.True(store.FindPreset(BuiltInData.CoverArtId)!.Output.ReplaceOriginal);
            Assert.Equal(shiftBefore, shift.Output.ReplaceOriginal);

            var reread = new UserDataStore(store.Directory);
            reread.Load();
            Assert.True(reread.FindPreset(BuiltInData.CoverArtId)!.Output.ReplaceOriginal);

            using var next = new CoverArtViewModel([song], store.FindPreset(BuiltInData.CoverArtId)!, AppHost.Get<ILocalizer>(), store, (_, _) => { });
            Assert.True(next.ReplaceOriginal);
        }
        finally
        {
            vm.ReplaceOriginal = false;
            vm.Dispose();
        }
        Assert.False(store.FindPreset(BuiltInData.CoverArtId)!.Output.ReplaceOriginal);
    }

    [AvaloniaFact]
    public async Task Failed_export_shows_error_and_keeps_window_open()
    {
        var song = WriteMp3("01.mp3", DrawMountainCover(80));
        var pic = WritePicture("cover.png", SolidPng(MagickColors.Blue, 80, 80));
        var vm = new CoverArtViewModel([song], Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(),
            (_, _) => throw new IOException("disk full"));
        Wait(() => !vm.IsReading);
        var closed = 0;
        vm.CloseRequested += () => closed++;
        try
        {
            await vm.ChooseAsync(pic);
            vm.SaveCommand.Execute(null);
            Assert.Equal("The engine reported an error", vm.Error);
            Assert.Equal(0, closed);

            vm.RemoveCommand.Execute(null);
            Assert.Equal("The engine reported an error", vm.Error);
            Assert.Equal(0, closed);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Enter_saves_only_when_no_other_button_has_focus_and_Esc_closes()
    {
        var song = WriteMp3("01.mp3", DrawMountainCover(80));
        var pic = WritePicture("cover.png", SolidPng(MagickColors.Green, 80, 80));
        var (vm, exported) = Create([song]);
        await vm.ChooseAsync(pic);
        var window = Shown(vm);
        try
        {
            window.Activate();
            // Cancel has focus: Enter presses Cancel, not Save.
            window.FindControl<Button>("CancelButton")!.Focus();
            RenderTests.Pump();
            Key(window, Avalonia.Input.Key.Enter);
            Assert.Empty(exported);
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
        }

        // Focus on ReplaceBox: Enter triggers default Save and closes.
        var (vm2, exported2) = Create([song]);
        await vm2.ChooseAsync(pic);
        var window2 = Shown(vm2);
        try
        {
            window2.Activate();
            window2.FindControl<CheckBox>("ReplaceBox")!.Focus();
            RenderTests.Pump();
            Key(window2, Avalonia.Input.Key.Enter);
            Assert.Single(exported2);
            Assert.False(window2.IsVisible);
        }
        finally
        {
            window2.Close();
        }
    }

    [AvaloniaFact]
    public void ShowTool_opens_window_and_replaces_an_earlier_one()
    {
        var tool = Tool();
        var windows = AppHost.Get<WindowService>();
        var first = WriteMp3("first.mp3");
        var second = WriteMp3("second.mp3");

        windows.ShowTool([first], tool, null);
        RenderTests.Pump();
        var earlier = windows.CoverArtWindow!;
        Assert.True(earlier.IsVisible);

        windows.ShowTool([second], tool, null);
        RenderTests.Pump();
        var later = windows.CoverArtWindow!;
        Assert.NotSame(earlier, later);
        Assert.False(earlier.IsVisible);
        Assert.Equal("second.mp3", ((CoverArtViewModel)later.DataContext!).FileName);

        later.Close();
        RenderTests.Pump();
        Assert.Null(windows.CoverArtWindow);
    }

    public static TheoryData<string> AllLanguages => new(LocalizationService.Languages.Select(l => l.Code));

    [AvaloniaTheory]
    [MemberData(nameof(AllLanguages))]
    public async Task Every_text_shows_whole_in_every_language(string language)
    {
        var direction = language == "ar" || language == "fa" ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        var a = DrawMountainCover(100);
        var b = DrawRingsCover(100);
        var large = WritePicture("album.png", DrawRingsCover(1600, MagickFormat.Png));
        var songs = new[] { WriteMp3("01 - Morning Tide.mp3", a), WriteMp3("02.mp3", b), WriteMp3("03.mp3") };
        var (vm, _) = Create(songs);
        var languages = AppHost.Get<LocalizationService>();
        var window = Shown(vm, direction);
        try
        {
            languages.SetLanguage(language);
            RenderTests.Pump();
            if (language != "en")
                Assert.NotEqual("Remove cover", AppHost.Get<ILocalizer>()["cover.remove"]);

            // Check both empty-New state and chosen-large-cover state.
            for (var step = 0; step < 2; step++)
            {
                if (step == 1)
                {
                    await vm.ChooseAsync(large);
                    RenderTests.Pump();
                }
                foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
                {
                    var what = $"{language} (step {step}): '{text.Text}'";
                    Assert.All(text.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, what + " is cut off"));
                    Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1, what + " is wider than its place");
                    var holder = text.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c is Button or CheckBox);
                    if (holder is Button)
                        Assert.True(text.TextLayout.TextLines.Count == 1, what + " breaks onto another line");
                }
                foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(c => c is Button or CheckBox && c.IsEffectivelyVisible))
                {
                    var at = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);
                    Assert.True(at.Left >= -1 && at.Right <= window.Bounds.Width + 1, $"{language} (step {step}): {control.Name} runs out of the window");
                }
            }
        }
        finally
        {
            languages.SetLanguage("en");
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public async Task Screenshot(ThemeMode mode)
    {
        TestServices.EnsureInitialized("en");
        var theme = AppHost.Get<ThemeService>();
        var mountain = DrawMountainCover(1000, MagickFormat.Jpeg);
        var ringsSmall = DrawRingsCover(400, MagickFormat.Png);
        var ringsLarge = DrawRingsCover(3000, MagickFormat.Png);
        var meadow = DrawMeadowCover(400, MagickFormat.Jpeg);

        var singleSong = WriteFlac("01 - Morning Tide.flac", mountain, "image/jpeg");
        var albumSongs = new List<string>
        {
            WriteMp3("01 - Morning Tide.mp3", mountain),
            WriteMp3("02.mp3", ringsSmall, "image/png"),
            WriteMp3("03.mp3", meadow),
            WriteMp3("04.mp3"),
            WriteMp3("05.mp3"),
        };
        for (var i = 6; i <= 12; i++)
            albumSongs.Add(WriteMp3($"{i:00}.mp3", mountain));
        var chosenPath = WritePicture("album.png", ringsLarge);

        try
        {
            // 1. One song, it already has a cover.
            var (oneVm, _) = Create([singleSong]);
            theme.Apply(new ThemeSettings { Mode = mode }, "en");
            var oneWindow = new CoverArtWindow { DataContext = oneVm };
            theme.ApplyWindowClass(oneWindow);
            oneWindow.Show();
            RenderTests.Pump();
            RenderTests.Save(oneWindow, $"cover-art-one-{mode.ToString().ToLowerInvariant()}.png");
            oneWindow.Close();

            // 2. An album, a large picture is chosen.
            var (albumVm, _) = Create(albumSongs);
            await albumVm.ChooseAsync(chosenPath);
            theme.Apply(new ThemeSettings { Mode = mode }, "en");
            var albumWindow = new CoverArtWindow { DataContext = albumVm };
            theme.ApplyWindowClass(albumWindow);
            albumWindow.Show();
            RenderTests.Pump();
            RenderTests.Save(albumWindow, $"cover-art-album-{mode.ToString().ToLowerInvariant()}.png");
            albumWindow.Close();
        }
        finally
        {
            theme.Apply(new ThemeSettings { Mode = ThemeMode.Light }, "en");
        }
    }
}
