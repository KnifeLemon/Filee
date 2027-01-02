// The Shift dates window (#2094): every file listed, the photos in the order they were taken, each with its date taken
// now and after, or why it is left as it is (not a photo, a kind ExifTool doesn't write, unreadable, no date); Shift
// starts one conversion of the photos that change, each with its own values, and closes; nothing to change, a time
// mistyped, a read still going or no ExifTool keep it off. The file's dates on disk only with Replace the original,
// which is remembered in this tool alone. Without ExifTool it is offered and nothing is read; closing stops a read. The
// keys, a language change, every language whole on screen. ExifTool is a stand-in here.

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

namespace Filee.App.Tests;

public sealed class ShiftDatesWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-shift-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static Dictionary<string, string> Taken(string date, string? zone = null)
    {
        var fields = new Dictionary<string, string> { ["ExifIFD:DateTimeOriginal"] = date, ["ExifIFD:CreateDate"] = date };
        if (zone is not null)
            fields["ExifIFD:OffsetTimeOriginal"] = zone;
        return fields;
    }

    /// <summary>ExifTool, as a stand-in: the dates of each file by its name.</summary>
    private sealed class FakeExifTool
    {
        public bool Installed { get; set; } = true;
        public bool NeedsPerl { get; set; }
        public Dictionary<string, Dictionary<string, string>> Dates { get; } = [];

        /// <summary>Names it can't read.</summary>
        public HashSet<string> Unreadable { get; } = [];

        /// <summary>A read waits for this before it answers (null: answers at once).</summary>
        public TaskCompletionSource? Gate { get; set; }

        public CancellationToken LastToken { get; private set; }
        public int Reads { get; private set; }
        public List<string> Asked { get; } = [];

        public ShiftDatesEngines Engines => new()
        {
            Locate = () => Installed ? "/fake/exiftool" : null,
            NeedsPerl = _ => NeedsPerl,
            Read = async (_, paths, progress, token) =>
            {
                Reads++;
                LastToken = token;
                Asked.AddRange(paths.Select(Path.GetFileName)!);
                if (Gate is { } gate)
                    await gate.Task.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                progress?.Report(paths.Count);
                return paths.ToDictionary(p => p, p => Unreadable.Contains(Path.GetFileName(p))
                    // As ExifTool says it on its error output: with the path (forward slashes on Windows).
                    ? ((IReadOnlyDictionary<string, string>?)null, (string?)$"Error: File format error - {Path.GetFullPath(p).Replace('\\', '/')}")
                    : (Dates.GetValueOrDefault(Path.GetFileName(p)) ?? [], null));
            },
        };
    }

    private static Preset Tool()
    {
        TestServices.EnsureInitialized("en");
        var tool = AppHost.Get<UserDataStore>().FindPreset(BuiltInData.ShiftDatesId)
                   ?? BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);
        tool.Output.ReplaceOriginal = false;
        return tool;
    }

    private List<string> Files(params string[] names) => [.. names.Select(name =>
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    })];

    private (ShiftDatesViewModel Vm, List<(IReadOnlyList<string> Files, Preset Conversion)> Exported) Create(FakeExifTool exifTool,
        params string[] names)
    {
        var exported = new List<(IReadOnlyList<string>, Preset)>();
        var vm = new ShiftDatesViewModel(Files(names), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), exifTool.Engines,
            (files, conversion) => exported.Add((files, conversion)));
        if (exifTool.Gate is null)
            Wait(() => !vm.IsReading);
        return (vm, exported);
    }

    /// <summary>Three photos a camera set two hours behind took, a minute apart, given out of order.</summary>
    private static FakeExifTool ThreePhotos()
    {
        var exifTool = new FakeExifTool();
        exifTool.Dates["b.jpg"] = Taken("2026:06:14 02:32:05");
        exifTool.Dates["a.jpg"] = Taken("2026:06:14 02:31:05");
        exifTool.Dates["c.heic"] = Taken("2026:06:15 23:20:00");
        return exifTool;
    }

    private static ShiftDatesWindow Shown(ShiftDatesViewModel vm, Avalonia.Media.FlowDirection direction = Avalonia.Media.FlowDirection.LeftToRight)
    {
        var window = new ShiftDatesWindow { DataContext = vm, Width = 760, Height = 780, FlowDirection = direction };
        window.Show();
        RenderTests.Pump();
        return window;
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

    private static ShiftDatesRowViewModel Row(ShiftDatesViewModel vm, string name) => vm.Rows.Single(r => r.Name == name);

    [AvaloniaFact]
    public void Photos_are_listed_in_the_order_taken_with_their_dates_now_and_after()
    {
        var (vm, _) = Create(ThreePhotos(), "b.jpg", "c.heic", "a.jpg");
        vm.Hours = 7;
        vm.Minutes = 2;
        vm.Seconds = 13;

        Assert.Equal(["a.jpg", "b.jpg", "c.heic"], vm.Rows.Select(r => r.Name));
        Assert.Equal("2026-06-14 02:31:05", Row(vm, "a.jpg").Now);
        Assert.Equal("2026-06-14 09:33:18", Row(vm, "a.jpg").After);
        // Past midnight, into the next day.
        Assert.Equal("2026-06-16 06:22:13", Row(vm, "c.heic").After);
        Assert.Equal("3 files · 2026-06-14 – 2026-06-15 (camera time)", vm.Details);
        Assert.Equal("3 photos change", vm.Summary);
        Assert.Equal("Shift 3 photos", vm.ShiftText);
        // Back by the same amount.
        vm.SignIndex = 1;
        Assert.Equal("2026-06-13 19:28:52", Row(vm, "a.jpg").After);
    }

    [AvaloniaFact]
    public void Photos_that_cant_be_shifted_are_listed_with_why()
    {
        var exifTool = ThreePhotos();
        exifTool.Dates["nodate.jpg"] = new() { ["ExifIFD:DateTimeOriginal"] = "0000:00:00 00:00:00" };
        exifTool.Dates["edge.jpg"] = Taken("9999:12:31 23:00:00");
        exifTool.Unreadable.Add("broken.jpg");
        var (vm, exported) = Create(exifTool, "a.jpg", "nodate.jpg", "edge.jpg", "broken.jpg", "old.bmp", "clip.mov", "notes.txt");
        vm.Hours = 2;

        Assert.Equal("No date to change", Row(vm, "nodate.jpg").Reason);
        Assert.Equal("The new date would be outside the calendar", Row(vm, "edge.jpg").Reason);
        // ExifTool's own words for why.
        // The row names no folder: the file is the row's own.
        Assert.Equal("Couldn't be read: Error: File format error - broken.jpg", Row(vm, "broken.jpg").Reason);
        Assert.Equal("ExifTool can't write this kind of file", Row(vm, "old.bmp").Reason);
        Assert.Equal("Only photos are shifted", Row(vm, "clip.mov").Reason);
        Assert.Equal("Only photos are shifted", Row(vm, "notes.txt").Reason);
        // ExifTool is asked only about the photos it writes.
        Assert.Equal(["a.jpg", "nodate.jpg", "edge.jpg", "broken.jpg"], exifTool.Asked);
        // Those with a date first, in the order taken; the rest after.
        Assert.Equal("a.jpg", vm.Rows[0].Name);
        Assert.Equal("edge.jpg", vm.Rows[1].Name);
        Assert.Equal("1 photo changes · 6 left as they are", vm.Summary);

        vm.ShiftCommand.Execute(null);
        var (files, _) = Assert.Single(exported);
        Assert.Equal(["a.jpg"], files.Select(Path.GetFileName));
    }

    [AvaloniaFact]
    public void Shift_starts_one_job_of_the_photos_that_change_each_with_its_own_dates_and_closes()
    {
        var exifTool = ThreePhotos();
        exifTool.Dates["none.jpg"] = [];
        var (vm, exported) = Create(exifTool, "a.jpg", "b.jpg", "c.heic", "none.jpg");
        var closed = 0;
        vm.CloseRequested += () => closed++;
        vm.Hours = 7;

        vm.ShiftCommand.Execute(null);

        var (files, conversion) = Assert.Single(exported);
        Assert.Equal(["a.jpg", "b.jpg", "c.heic"], files.Select(Path.GetFileName));
        Assert.Equal(PresetKind.Convert, conversion.Kind);
        Assert.False(conversion.Output.ReplaceOriginal);
        var edits = conversion.Metadata!;
        Assert.Empty(edits.Set);
        Assert.Equal(["2026:06:14 09:31:05"], edits.PerFile[Path.GetFullPath(files[0])].Set["ExifIFD:DateTimeOriginal"]);
        Assert.Equal(["2026:06:14 09:32:05"], edits.PerFile[Path.GetFullPath(files[1])].Set["ExifIFD:CreateDate"]);
        Assert.Equal(["2026:06:16 06:20:00"], edits.PerFile[Path.GetFullPath(files[2])].Set["ExifIFD:DateTimeOriginal"]);
        Assert.All(edits.PerFile.Values, own => Assert.Null(own.FileDate));
        // Each photo as it was read, so a photo changed since is left alone.
        Assert.All(files, file => Assert.Equal(FileVersion.Of(file), edits.PerFile[Path.GetFullPath(file)].ReadAs));
        Assert.All(edits.PerFile.Values, own => Assert.NotNull(own.ReadAs));
        // And its dates as read: a photo whose dates changed with its size and time put back is left alone too.
        Assert.Equal(DateShift.Fields, edits.PerFile[Path.GetFullPath(files[0])].ReadFields!.Keys);
        Assert.Equal(exifTool.Dates["a.jpg"], edits.PerFile[Path.GetFullPath(files[0])].ReadFields!.Values);
        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public void Nothing_to_change_disables_shift()
    {
        var (vm, exported) = Create(ThreePhotos(), "a.jpg", "b.jpg");

        Assert.False(vm.ShiftCommand.CanExecute(null));
        vm.Seconds = 1;
        Assert.True(vm.ShiftCommand.CanExecute(null));
        // Neither the dates nor the zone: nothing would be written.
        vm.ShiftDates = false;
        Assert.False(vm.ShiftCommand.CanExecute(null));
        vm.WriteZone = true;
        Assert.True(vm.ShiftCommand.CanExecute(null));
        vm.ShiftCommand.Execute(null);
        var set = Assert.Single(exported).Conversion.Metadata!.PerFile.Values.First().Set;
        Assert.Equal([DateShift.ZoneText(vm.Zone.Offset)], set["ExifIFD:OffsetTimeOriginal"]);
        Assert.False(set.ContainsKey("ExifIFD:DateTimeOriginal"));
    }

    [AvaloniaFact]
    public void Set_the_first_photos_time_moves_the_others_with_it_and_a_time_mistyped_disables_shift()
    {
        var (vm, exported) = Create(ThreePhotos(), "b.jpg", "a.jpg", "c.heic");
        vm.IsMoveBy = false;
        vm.IsFirstPhoto = true;

        // It starts as it is: nothing changes yet.
        Assert.Equal("2026-06-14 02:31:05", vm.FirstPhotoTime);
        Assert.Equal("First photo: a.jpg, taken 2026-06-14 02:31:05", vm.FirstPhotoText);
        Assert.False(vm.ShiftCommand.CanExecute(null));

        vm.FirstPhotoTime = "2026-06-14 09:33:18";
        Assert.Equal("2026-06-14 09:34:18", Row(vm, "b.jpg").After);
        Assert.True(vm.ShiftCommand.CanExecute(null));

        foreach (var typed in new[] { "2026-13-40 09:00:00", "", "14/06/2026 09:33", "2026-06-14T09:33:18" })
        {
            vm.FirstPhotoTime = typed;
            Assert.Equal("Type the time as 2026-06-14 09:33:18", vm.FirstPhotoError);
            Assert.False(vm.ShiftCommand.CanExecute(null));
            Assert.Equal("", Row(vm, "a.jpg").After);
        }
        vm.FirstPhotoTime = " 2026-06-14 09:33:18 ";
        Assert.Equal("", vm.FirstPhotoError);
        vm.ShiftCommand.Execute(null);
        Assert.Single(exported);
    }

    [AvaloniaFact]
    public void Time_zone_only_converts_and_keeps_the_dates_and_the_zone_on()
    {
        var exifTool = new FakeExifTool();
        exifTool.Dates["camera.jpg"] = Taken("2026:06:14 02:31:00", "+02:00");
        // A phone writes the zone of each of its dates.
        exifTool.Dates["phone.jpg"] = new(Taken("2026:06:14 09:31:00", "+09:00")) { ["ExifIFD:OffsetTimeDigitized"] = "+09:00" };
        var (vm, exported) = Create(exifTool, "camera.jpg", "phone.jpg");
        vm.ShiftDates = false;
        vm.IsMoveBy = false;
        vm.IsZoneOnly = true;
        vm.Zone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));

        Assert.True(vm.DatesLocked);
        Assert.True(vm.ShiftDatesShown);
        Assert.True(vm.WriteZoneShown);
        vm.ShiftDatesShown = false;
        Assert.True(vm.ShiftDatesShown);
        Assert.Equal("2026-06-14 09:31:00 UTC+09:00", Row(vm, "camera.jpg").After);
        // Already in that zone: it stays as it is.
        Assert.False(Row(vm, "phone.jpg").Changes);
        vm.ShiftCommand.Execute(null);
        Assert.Equal(["camera.jpg"], Assert.Single(exported).Files.Select(Path.GetFileName));
        // Back to Move by, the choices made before come back.
        vm.IsZoneOnly = false;
        vm.IsMoveBy = true;
        Assert.False(vm.ShiftDatesShown);
    }

    [AvaloniaFact]
    public void Disk_dates_only_with_replace_the_original()
    {
        var (vm, exported) = Create(ThreePhotos(), "a.jpg");
        vm.Hours = 7;
        vm.FileDatesShown = true;
        Assert.False(vm.FileDatesShown);

        vm.ReplaceOriginal = true;
        vm.FileDatesShown = true;
        Assert.True(vm.FileDatesShown);
        vm.ReplaceOriginal = false;
        Assert.False(vm.FileDatesShown);
        vm.ShiftCommand.Execute(null);
        Assert.Null(exported[^1].Conversion.Metadata!.PerFile.Values.Single().FileDate);

        var (again, exportedAgain) = Create(ThreePhotos(), "a.jpg");
        try
        {
            again.Hours = 7;
            again.ReplaceOriginal = true;
            again.FileDatesShown = true;
            again.ShiftCommand.Execute(null);
            var conversion = Assert.Single(exportedAgain).Conversion;
            Assert.True(conversion.Output.ReplaceOriginal);
            var taken = new DateTime(2026, 6, 14, 9, 31, 5, DateTimeKind.Local);
            Assert.Equal(TimeZoneInfo.ConvertTimeToUtc(taken), conversion.Metadata!.PerFile.Values.Single().FileDate);
        }
        finally
        {
            // Remembered in the shared tool: never left ticked for later tests.
            again.ReplaceOriginal = false;
        }
    }

    [AvaloniaFact]
    public void Dates_in_the_list_show_whole_at_the_usual_size()
    {
        var exifTool = new FakeExifTool();
        exifTool.Dates["DSC_0412.JPG"] = Taken("2026:06:14 02:31:05");
        exifTool.Dates["IMG_2201.HEIC"] = Taken("2026:06:16 08:12:44", "+09:00");
        var (vm, _) = Create(exifTool, "DSC_0412.JPG", "IMG_2201.HEIC");
        vm.Hours = 7;
        var window = Shown(vm);
        try
        {
            var dates = window.FindControl<ListBox>("Photos")!.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && t.Text?.StartsWith("2026", StringComparison.Ordinal) == true).ToList();
            Assert.Equal(4, dates.Count);
            Assert.All(dates, text => Assert.All(text.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"'{text.Text}' is cut off")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Replace_the_original_is_remembered_in_this_tool_alone()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var metadata = store.FindPreset(BuiltInData.MetadataId)!;
        var metadataReplaces = metadata.Output.ReplaceOriginal;
        var (vm, _) = Create(ThreePhotos(), "a.jpg");
        try
        {
            vm.ReplaceOriginal = true;
            Assert.True(store.FindPreset(BuiltInData.ShiftDatesId)!.Output.ReplaceOriginal);
            Assert.Equal(metadataReplaces, metadata.Output.ReplaceOriginal);
            // On disk too.
            var reread = new UserDataStore(store.Directory);
            reread.Load();
            Assert.True(reread.FindPreset(BuiltInData.ShiftDatesId)!.Output.ReplaceOriginal);
            // The palette opens the window with the saved tool: ticked again.
            using var next = new ShiftDatesViewModel(Files("b.jpg"), store.FindPreset(BuiltInData.ShiftDatesId)!, AppHost.Get<ILocalizer>(), store,
                ThreePhotos().Engines, (_, _) => { });
            Assert.True(next.ReplaceOriginal);
        }
        finally
        {
            vm.ReplaceOriginal = false;
            vm.Dispose();
        }
        Assert.False(store.FindPreset(BuiltInData.ShiftDatesId)!.Output.ReplaceOriginal);
    }

    [AvaloniaFact]
    public async Task Without_exiftool_the_window_offers_it_and_reads_once_it_is_installed()
    {
        var exifTool = ThreePhotos();
        exifTool.Installed = false;
        var (vm, _) = Create(exifTool, "a.jpg", "b.jpg");
        var installs = 0;
        vm.InstallRequested += () => installs++;

        Assert.True(vm.NeedsExifTool);
        Assert.True(vm.CanInstall);
        Assert.Equal("The photos' dates can't be read without ExifTool. Install it in Settings › Engines.", vm.Notice);
        Assert.Equal(0, exifTool.Reads);
        vm.Hours = 1;
        Assert.False(vm.ShiftCommand.CanExecute(null));
        Assert.All(vm.Rows, r => Assert.Equal("", r.Reason));
        vm.InstallCommand.Execute(null);
        Assert.Equal(1, installs);

        // Still missing: coming back to the window reads nothing.
        await vm.RecheckEngineAsync();
        Assert.Equal(0, exifTool.Reads);
        exifTool.Installed = true;
        await vm.RecheckEngineAsync();
        Wait(() => !vm.IsReading);
        Assert.False(vm.NeedsExifTool);
        Assert.Equal(1, exifTool.Reads);
        Assert.Equal("2026-06-14 03:31:05", Row(vm, "a.jpg").After);
        Assert.True(vm.ShiftCommand.CanExecute(null));
        // Once read, coming back doesn't read again.
        await vm.RecheckEngineAsync();
        Assert.Equal(1, exifTool.Reads);
    }

    [AvaloniaFact]
    public async Task Without_perl_the_window_says_so_without_offering_exiftool()
    {
        var exifTool = ThreePhotos();
        exifTool.NeedsPerl = true;
        var (vm, _) = Create(exifTool, "a.jpg");

        Assert.True(vm.NeedsExifTool);
        Assert.False(vm.CanInstall);
        Assert.Equal("To read the photos' dates, ExifTool needs Perl, which isn't on this computer.", vm.Notice);
        await vm.RecheckEngineAsync();
        Assert.Equal(0, exifTool.Reads);
    }

    [AvaloniaFact]
    public void Closing_while_reading_stops_it_and_nothing_is_shifted()
    {
        var exifTool = ThreePhotos();
        exifTool.Gate = new TaskCompletionSource();
        var (vm, exported) = Create(exifTool, "a.jpg", "b.jpg");
        var window = Shown(vm);
        Wait(() => exifTool.Reads == 1);
        Assert.True(vm.IsReading);
        Assert.Equal("Reading the dates… 0 of 2", vm.ReadingText);
        vm.Hours = 1;
        Assert.False(vm.ShiftCommand.CanExecute(null));

        Key(window, Avalonia.Input.Key.Escape);

        Assert.False(window.IsVisible);
        Assert.True(exifTool.LastToken.IsCancellationRequested);
        exifTool.Gate.SetResult();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(exported);
    }

    [AvaloniaFact]
    public void Enter_shifts_and_Esc_closes()
    {
        var (vm, exported) = Create(ThreePhotos(), "a.jpg", "b.jpg");
        var window = Shown(vm);
        try
        {
            window.Activate();
            Key(window, Avalonia.Input.Key.Enter);
            // Nothing to change yet.
            Assert.Empty(exported);
            Assert.True(window.IsVisible);
            vm.Hours = 1;
            window.FindControl<RadioButton>("MoveByChoice")!.Focus();
            Key(window, Avalonia.Input.Key.Enter);
            Assert.Single(exported);
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Enter_and_Esc_go_to_an_open_list_not_the_window(bool enter)
    {
        var (vm, exported) = Create(ThreePhotos(), "a.jpg", "b.jpg");
        var window = Shown(vm);
        try
        {
            vm.Hours = 1;
            var signs = window.GetVisualDescendants().OfType<ComboBox>().First(c => ReferenceEquals(c.ItemsSource, vm.Signs));
            signs.IsDropDownOpen = true;
            RenderTests.Pump();
            var item = signs.ContainerFromIndex(1)!;
            item.Focus();
            RenderTests.Pump();

            Key(window, enter ? Avalonia.Input.Key.Enter : Avalonia.Input.Key.Escape);

            Assert.True(window.IsVisible);
            Assert.Empty(exported);
        }
        finally
        {
            window.Close();
        }
    }

    public static TheoryData<string> AllLanguages => new(LocalizationService.Languages.Select(l => l.Code));

    [AvaloniaTheory]
    [MemberData(nameof(AllLanguages))]
    public void At_its_smallest_the_window_keeps_some_photos_and_every_option_in_reach(string language)
    {
        var direction = language == "ar" || language == "fa" ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        // Taller than it gets: the notice offering ExifTool, the first photo's time mistyped with its error, and the
        // footer's line for a Shift that couldn't start (in use only with ExifTool, so never with the notice).
        var exifTool = ThreePhotos();
        exifTool.Installed = false;
        var (vm, _) = Create(exifTool, "a.jpg", "b.jpg");
        var languages = AppHost.Get<LocalizationService>();
        var window = new ShiftDatesWindow { DataContext = vm, FlowDirection = direction };
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.Show();
        try
        {
            languages.SetLanguage(language);
            vm.IsFirstPhoto = true;
            vm.FirstPhotoTime = "x";
            vm.Error = AppHost.Get<ILocalizer>()["error.conversion_failed"];
            RenderTests.Pump();
            Assert.Contains(window.FindControl<Control>("Footer")!.GetVisualDescendants().OfType<TextBlock>(), line => line.Text == vm.Error && line.IsVisible);
            Assert.True(window.Bounds.Height <= window.MinHeight + 1, $"{window.Bounds.Height}");
            var list = window.FindControl<ListBox>("Photos")!;
            Assert.True(list.Bounds.Height >= 96, $"{language}: the list is {list.Bounds.Height} px high");
            var footer = window.FindControl<Control>("Footer")!;
            var footerTop = footer.TranslatePoint(default, window)!.Value.Y;
            var options = window.FindControl<ScrollViewer>("Options")!;
            var optionsBottom = options.TranslatePoint(new Point(0, options.Bounds.Height), window)!.Value.Y;
            Assert.True(optionsBottom <= list.TranslatePoint(default, window)!.Value.Y, $"{language}: the options run into the photos");
            Assert.True(list.TranslatePoint(new Point(0, list.Bounds.Height), window)!.Value.Y <= footerTop + 0.5, $"{language}: the photos run under the buttons");
            // The last option scrolls into view when Tab reaches it.
            var disk = window.FindControl<CheckBox>("DiskBox")!;
            disk.IsEnabled = true;
            disk.Focus(NavigationMethod.Tab);
            RenderTests.Pump();
            var diskBottom = disk.TranslatePoint(new Point(0, disk.Bounds.Height), window)!.Value.Y;
            Assert.True(diskBottom <= optionsBottom + 0.5, $"{language}: the last option stays out of view ({diskBottom} under {optionsBottom})");
        }
        finally
        {
            languages.SetLanguage("en");
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_time_typed_while_reading_is_kept()
    {
        var exifTool = ThreePhotos();
        exifTool.Gate = new TaskCompletionSource();
        var (vm, _) = Create(exifTool, "a.jpg", "b.jpg");
        Wait(() => exifTool.Reads == 1);
        vm.IsFirstPhoto = true;
        vm.FirstPhotoTime = "2026-06-14 09:00:00";

        exifTool.Gate.SetResult();
        Wait(() => !vm.IsReading);

        Assert.Equal("2026-06-14 09:00:00", vm.FirstPhotoTime);
        Assert.Equal("2026-06-14 09:00:00", Row(vm, "a.jpg").After);
        vm.Dispose();
    }

    [AvaloniaFact]
    public void Amounts_are_whole_numbers_of_any_size()
    {
        var (vm, _) = Create(ThreePhotos(), "a.jpg");
        var window = Shown(vm);
        try
        {
            vm.Hours = 30;
            vm.Minutes = 90;
            RenderTests.Pump();
            var boxes = window.GetVisualDescendants().OfType<NumericUpDown>().ToList();
            Assert.All(boxes, box => Assert.Same(ShiftDatesViewModel.Amount, box.TextConverter));
            Assert.Equal(30, vm.Hours);
            Assert.Equal(90, vm.Minutes);
            Assert.Equal("2026-06-15 10:01:05", Row(vm, "a.jpg").After);
            // A fraction set some other way counts as the box shows it.
            vm.Minutes = 0;
            vm.Hours = 1.5m;
            Assert.Equal("2026-06-14 04:31:05", Row(vm, "a.jpg").After);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Each_photo_is_read_out_whole_and_the_window_opens_on_how()
    {
        var exifTool = ThreePhotos();
        exifTool.Dates["nodate.jpg"] = [];
        var (vm, _) = Create(exifTool, "a.jpg", "nodate.jpg");
        vm.Hours = 1;
        var window = Shown(vm);
        try
        {
            var list = window.FindControl<ListBox>("Photos")!;
            var names = Enumerable.Range(0, vm.Rows.Count).Select(i => Avalonia.Automation.AutomationProperties.GetName(list.ContainerFromIndex(i)!)).ToList();
            Assert.Equal(["a.jpg, Now 2026-06-14 02:31:05, After 2026-06-14 03:31:05", "nodate.jpg, No date to change"], names);
            var how = window.FindControl<RadioButton>("MoveByChoice")!;
            Assert.Same(how, window.FocusManager?.GetFocusedElement());
            // Focus starts there for the keyboard and a screen reader, without the keyboard's outline around it.
            Assert.DoesNotContain(":focus-visible", how.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void One_left_alone_is_said_as_one()
    {
        var exifTool = ThreePhotos();
        exifTool.Dates["nodate.jpg"] = [];
        var (vm, _) = Create(exifTool, "a.jpg", "b.jpg", "nodate.jpg");
        vm.Hours = 1;
        Assert.Equal("2 photos change · 1 left as it is", vm.Summary);
        var (one, _) = Create(exifTool, "a.jpg", "nodate.jpg");
        one.Hours = 1;
        Assert.Equal("1 photo changes · 1 left as it is", one.Summary);
        vm.Dispose();
        one.Dispose();
    }

    [AvaloniaFact]
    public void A_shift_that_cant_start_says_so_until_it_is_tried_again()
    {
        var vm = new ShiftDatesViewModel(Files("a.jpg"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), ThreePhotos().Engines,
            (_, _) => throw new IOException("disk full"));
        Wait(() => !vm.IsReading);
        vm.Hours = 1;

        vm.ShiftCommand.Execute(null);

        Assert.Equal("The engine reported an error", vm.Error);
        vm.Hours = 2;
        Assert.Equal("The engine reported an error", vm.Error);
        Assert.Equal("1 photo changes", vm.Summary);
        vm.Dispose();
    }

    [AvaloniaTheory]
    [InlineData("7")]
    [InlineData("۷")]
    [InlineData("٧")]
    [InlineData("७")]
    [InlineData("৭")]
    [InlineData("๗")]
    [InlineData("１２")]
    public void Amounts_typed_in_any_scripts_digits_are_read(string typed)
    {
        var (vm, _) = Create(ThreePhotos(), "a.jpg");
        var window = Shown(vm);
        try
        {
            var hours = window.GetVisualDescendants().OfType<NumericUpDown>()
                .Single(box => Avalonia.Automation.AutomationProperties.GetName(box) == AppHost.Get<ILocalizer>()["shift.hours"]);

            hours.Text = typed;
            RenderTests.Pump();

            var expected = typed == "１２" ? 12 : 7;
            Assert.Equal(expected, vm.Hours);
            Assert.True(vm.ShiftCommand.CanExecute(null));
            // What isn't a number leaves the amount as it was.
            hours.Text = "x";
            RenderTests.Pump();
            Assert.Equal(expected, vm.Hours);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("۲۰۲۶-۰۶-۱۴ ۰۹:۳۳:۱۸")]
    [InlineData("٢٠٢٦-٠٦-١٤ ٠٩:٣٣:١٨")]
    [InlineData("२०२६-०६-१४ ०९:३३:१८")]
    [InlineData("২০২৬-০৬-১৪ ০৯:৩৩:১৮")]
    [InlineData("๒๐๒๖-๐๖-๑๔ ๐๙:๓๓:๑๘")]
    public void A_time_typed_in_any_scripts_digits_is_read(string typed)
    {
        var (vm, _) = Create(ThreePhotos(), "a.jpg");
        vm.IsFirstPhoto = true;

        vm.FirstPhotoTime = typed;

        Assert.Equal("", vm.FirstPhotoError);
        Assert.Equal("2026-06-14 09:33:18", Row(vm, "a.jpg").After);
        vm.Dispose();
    }

    [AvaloniaFact]
    public void The_toast_offers_no_retry_for_a_photo_changed_since_its_dates_were_read()
    {
        // Retried, the job carries the same dates as read and is refused again: the window is to be opened again.
        var edits = new MetadataEdits();
        edits.PerFile[Path.GetFullPath("C:/one.jpg")] = new FileEdits { Set = { ["ExifIFD:DateTimeOriginal"] = ["2026:06:14 09:33:18"] } };
        var job = new Filee.Core.Conversion.ConversionJob(["C:/one.jpg"], MetadataTool.ConversionOf(Tool(), edits, replaceOriginal: false), "Shift dates");
        job.Files[0].State = Filee.Core.Conversion.FileState.Failed;
        job.Files[0].ErrorKey = "error.file_changed";
        typeof(Filee.Core.Conversion.ConversionJob).GetProperty(nameof(job.State))!.SetValue(job, Filee.Core.Conversion.JobState.Failed);

        Assert.False(new JobViewModel(job, AppHost.Get<ILocalizer>(), AppHost.Get<Filee.Core.Platform.IPlatformServices>(), _ => { }, retry: _ => { }).CanRetry);
        job.Files[0].ErrorKey = "error.conversion_failed";
        Assert.True(new JobViewModel(job, AppHost.Get<ILocalizer>(), AppHost.Get<Filee.Core.Platform.IPlatformServices>(), _ => { }, retry: _ => { }).CanRetry);
    }

    [AvaloniaFact]
    public void A_file_given_twice_is_listed_and_shifted_once()
    {
        var (vm, exported) = Create(ThreePhotos(), "a.jpg", "a.jpg", "b.jpg");
        vm.Hours = 1;

        Assert.Equal(["a.jpg", "b.jpg"], vm.Rows.Select(r => r.Name));
        Assert.StartsWith("2 files", vm.Details, StringComparison.Ordinal);
        vm.ShiftCommand.Execute(null);
        Assert.Equal(["a.jpg", "b.jpg"], Assert.Single(exported).Files.Select(Path.GetFileName));
    }

    [AvaloniaFact]
    public void The_palette_opens_it_opening_it_again_replaces_it_and_install_goes_to_the_engines()
    {
        var tool = Tool();
        var windows = AppHost.Get<WindowService>();

        windows.ShowTool(Files("first.jpg"), tool, null);
        RenderTests.Pump();
        var earlier = windows.ShiftDatesWindow!;
        Assert.True(earlier.IsVisible);
        windows.ShowTool(Files("second.jpg"), tool, null);
        RenderTests.Pump();
        var later = windows.ShiftDatesWindow!;

        Assert.NotSame(earlier, later);
        Assert.False(earlier.IsVisible);
        Assert.Equal(["second.jpg"], ((ShiftDatesViewModel)later.DataContext!).Rows.Select(r => r.Name));
        try
        {
            ((ShiftDatesViewModel)later.DataContext!).InstallCommand.Execute(null);
            RenderTests.Pump();
            Assert.Equal("engines", ((MainWindowViewModel)windows.Main!.DataContext!).SelectedItem.Key);
        }
        finally
        {
            windows.Main?.Close();
            later.Close();
            RenderTests.Pump();
        }
        Assert.Null(windows.ShiftDatesWindow);
    }

    [AvaloniaFact]
    public void Coming_back_to_the_window_reads_the_dates_once_exiftool_is_there()
    {
        var exifTool = ThreePhotos();
        exifTool.Installed = false;
        var (vm, _) = Create(exifTool, "a.jpg");
        var window = Shown(vm);
        try
        {
            Assert.True(vm.NeedsExifTool);
            exifTool.Installed = true;

            window.Activate();
            Wait(() => exifTool.Reads == 1 && !vm.IsReading);

            Assert.False(vm.NeedsExifTool);
            Assert.Equal("2026-06-14 02:31:05", Row(vm, "a.jpg").Now);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Its_texts_follow_a_language_change()
    {
        var exifTool = ThreePhotos();
        exifTool.Dates["nodate.jpg"] = [];
        var (vm, _) = Create(exifTool, "a.jpg", "nodate.jpg");
        var languages = AppHost.Get<LocalizationService>();
        try
        {
            vm.Hours = 1;
            languages.SetLanguage("de");
            var loc = AppHost.Get<ILocalizer>();
            Assert.Equal("Kein Datum zum Ändern", Row(vm, "nodate.jpg").Reason);
            Assert.Equal(loc["shift.save_one"], vm.ShiftText);
            Assert.Equal(loc.Format("shift.summary_one_left_one", 1, 1), vm.Summary);
            Assert.StartsWith(loc.Format("shift.files", 2), vm.Details, StringComparison.Ordinal);
        }
        finally
        {
            languages.SetLanguage("en");
            vm.Dispose();
        }
    }

    [AvaloniaFact]
    public void Dates_keep_their_own_order_in_a_right_to_left_UI()
    {
        var (vm, _) = Create(ThreePhotos(), "a.jpg", "c.heic");
        var languages = AppHost.Get<LocalizationService>();
        try
        {
            vm.Hours = 1;
            languages.SetLanguage("ar");
            // Set apart as left to right, or "2026-06-14 02:31:05" would come out as "02:31:05 2026-06-14", and
            // "2026-06-14" as "14-06-2026".
            Assert.Equal("\u20662026-06-14 02:31:05\u2069", Row(vm, "a.jpg").Now);
            Assert.Equal("\u20662026-06-14 03:31:05\u2069", Row(vm, "a.jpg").After);
            Assert.Contains("\u20662026-06-14\u2069", vm.Details, StringComparison.Ordinal);
            Assert.Contains("\u20662026-06-15\u2069", vm.Details, StringComparison.Ordinal);
            // From the zone on the right to the one on the left.
            Assert.Equal("←", vm.ZoneArrow);
            languages.SetLanguage("en");
            Assert.Equal("2026-06-14 02:31:05", Row(vm, "a.jpg").Now);
            Assert.Equal("→", vm.ZoneArrow);
        }
        finally
        {
            languages.SetLanguage("en");
            vm.Dispose();
        }
    }

    public static TheoryData<string> Languages => new(LocalizationService.Languages.Select(l => l.Code));

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public void Every_text_of_the_window_shows_whole_in_every_language(string language)
    {
        var direction = language == "ar" || language == "fa" ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        var exifTool = ThreePhotos();
        exifTool.Dates["nodate.jpg"] = [];
        foreach (var installed in new[] { true, false })
        {
            exifTool.Installed = installed;
            var (vm, _) = Create(exifTool, "a.jpg", "b.jpg", "c.heic", "nodate.jpg", "clip.mov");
            vm.Hours = 7;
            var window = Shown(vm, direction);
            var languages = AppHost.Get<LocalizationService>();
            try
            {
                languages.SetLanguage(language);
                RenderTests.Pump();
                if (language != "en")
                    Assert.NotEqual("Which dates", AppHost.Get<ILocalizer>()["shift.which"]);
                foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)
                             && t.GetVisualAncestors().OfType<ListBox>().FirstOrDefault() is null))
                {
                    var what = $"{language}, {(installed ? "read" : "no ExifTool")}: '{text.Text}'";
                    Assert.All(text.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, what + " is cut off"));
                    Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1, what + " is wider than its place");
                    var holder = text.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c is Button or CheckBox or RadioButton);
                    if (holder is Button)
                        Assert.True(text.TextLayout.TextLines.Count == 1, what + " breaks onto another line");
                }
                foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(c => c is Button or CheckBox or RadioButton or TextBox or ComboBox
                             && c.IsEffectivelyVisible))
                {
                    var at = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);
                    Assert.True(at.Left >= -1 && at.Right <= window.Bounds.Width + 1, $"{language}: {control} runs out of the window");
                }
                RenderTests.Save(window, $"shift-dates-{(installed ? "read" : "needs-exiftool")}-{language}.png");
            }
            finally
            {
                languages.SetLanguage("en");
                window.Close();
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Screenshot(ThemeMode mode)
    {
        TestServices.EnsureInitialized("en");
        var theme = AppHost.Get<ThemeService>();
        try
        {
            var exifTool = new FakeExifTool();
            exifTool.Dates["DSC_0412.JPG"] = Taken("2026:06:14 02:31:05");
            exifTool.Dates["DSC_0436.JPG"] = Taken("2026:06:14 05:40:51");
            exifTool.Dates["DSC_0611.NEF"] = Taken("2026:06:15 23:20:00");
            exifTool.Dates["IMG_2201.HEIC"] = Taken("2026:06:16 08:12:44", "+09:00");
            // As many as the list shows at its usual size, so the video left as it is shows too.
            var (vm, _) = Create(exifTool, "DSC_0412.JPG", "DSC_0611.NEF", "IMG_2201.HEIC", "DSC_0437.MOV");
            vm.Hours = 7;
            vm.Minutes = 2;
            vm.Seconds = 13;
            vm.WriteZone = true;
            vm.Zone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));
            // After the tool is made: making it applies the saved theme.
            theme.Apply(new ThemeSettings { Mode = mode }, "en");
            var window = new ShiftDatesWindow { DataContext = vm };
            theme.ApplyWindowClass(window);
            window.Show();
            RenderTests.Pump();
            RenderTests.Save(window, $"shift-dates-{mode.ToString().ToLowerInvariant()}.png");
            window.Close();
        }
        finally
        {
            theme.Apply(new ThemeSettings { Mode = ThemeMode.Light }, "en");
        }
    }

    [AvaloniaFact]
    public void Clock_from_a_photo_sets_the_shift_amount()
    {
        TestServices.EnsureInitialized("en");
        var exifTool = new FakeExifTool();
        exifTool.Dates["clock.jpg"] = Taken("2026:06:14 02:33:17");
        var (vm, _) = Create(exifTool, "clock.jpg");
        vm.PhoneTime = "2026-06-14 09:35:30";

        Assert.Equal("+7 h 2 min 13 s", vm.ClockFromText);
        vm.UseClockFromPhotoCommand.Execute(null);
        Assert.Equal("2026-06-14 09:35:30", vm.Rows[0].After);

        vm.PhoneTime = "not a time";
        Assert.Equal(AppHost.Get<ILocalizer>()["clock.from_invalid"], vm.ClockFromError);
    }

    [AvaloniaFact]
    public void The_clock_from_a_photo_card_renders_for_the_visual_record()
    {
        TestServices.EnsureInitialized("en");
        var exifTool = new FakeExifTool();
        exifTool.Dates["DSC_0412.JPG"] = Taken("2026:06:14 02:33:17");
        var (vm, _) = Create(exifTool, "DSC_0412.JPG", "DSC_0436.JPG", "DSC_0611.NEF", "IMG_2201.HEIC", "DSC_0437.MOV");
        vm.Hours = 7;
        vm.Minutes = 2;
        vm.Seconds = 13;
        vm.PhoneTime = "2026-06-14 09:35:30";
        vm.UseClockFromPhotoCommand.Execute(null);
        var window = new ShiftDatesWindow { DataContext = vm };
        window.Show();
        RenderTests.Pump();
        RenderTests.Save(window, "issue-2094-shift-clock-en.png");
        window.Close();
    }
}
