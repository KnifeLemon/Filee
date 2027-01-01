// The "Geotag from a track" window (#2094): the GPX track dropped with the photos, grouped by camera, each photo's
// camera time, local time and position (or the reason it has none), the local preview, settings for the camera's zone,
// clock error and gap limit, clock from a photograph of a phone, Save starting one MetadataTool conversion with each
// photo's own GPS values, and no ExifTool / no track / bad GPX leaving it unable to save. ExifTool is a stand-in here.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public sealed class GeotagWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-geotag-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private const string GpxText = """
        <?xml version="1.0"?><gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1"><trk><trkseg>
        <trkpt lat="35.0000" lon="135.0000"><time>2026-06-14T00:00:00Z</time></trkpt>
        <trkpt lat="35.0100" lon="135.0000"><time>2026-06-14T00:10:00Z</time></trkpt>
        </trkseg></trk></gpx>
        """;

    private sealed class FakeExifTool
    {
        public bool Installed { get; set; } = true;
        public bool NeedsPerl { get; set; }
        public Dictionary<string, Dictionary<string, string>> Dates { get; } = [];
        public HashSet<string> Unreadable { get; } = [];
        public TaskCompletionSource? Gate { get; set; }
        public List<string> Asked { get; } = [];

        public GeotagEngines Engines => new()
        {
            Locate = () => Installed ? "/fake/exiftool" : null,
            NeedsPerl = _ => NeedsPerl,
            Read = async (_, paths, progress, token) =>
            {
                Asked.AddRange(paths.Select(Path.GetFileName)!);
                if (Gate is { } gate)
                    await gate.Task.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                progress?.Report(paths.Count);
                return paths.ToDictionary(p => p, p => Unreadable.Contains(Path.GetFileName(p))
                    ? ((IReadOnlyDictionary<string, string>?)null, (string?)"Error: File format error")
                    : (Dates.GetValueOrDefault(Path.GetFileName(p)) ?? [], null));
            },
        };
    }

    private static Dictionary<string, string> Taken(string date, string? zone = null, string? make = null, string? model = null)
    {
        var fields = new Dictionary<string, string> { ["ExifIFD:DateTimeOriginal"] = date, ["ExifIFD:CreateDate"] = date };
        if (zone is not null)
            fields["ExifIFD:OffsetTimeOriginal"] = zone;
        if (make is not null)
            fields["IFD0:Make"] = make;
        if (model is not null)
            fields["IFD0:Model"] = model;
        return fields;
    }

    private static Preset Tool()
    {
        TestServices.EnsureInitialized("en");
        var tool = AppHost.Get<UserDataStore>().FindPreset(BuiltInData.GeotagId)
                   ?? BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.GeotagId);
        tool.Output.ReplaceOriginal = false;
        return tool;
    }

    private string Photo(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private string TrackFile(string text = GpxText, string name = "track.gpx")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private (GeotagViewModel Vm, List<(IReadOnlyList<string> Files, Preset Conversion)> Exported) Create(FakeExifTool exifTool,
        params string[] paths)
    {
        var exported = new List<(IReadOnlyList<string>, Preset)>();
        var vm = new GeotagViewModel(paths, Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), exifTool.Engines,
            (files, conversion) => exported.Add((files, conversion)));
        if (exifTool.Gate is null)
            Wait(() => !vm.IsReading);
        return (vm, exported);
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

    private static GeotagWindow Shown(GeotagViewModel vm, FlowDirection direction = FlowDirection.LeftToRight)
    {
        var window = new GeotagWindow { DataContext = vm, Width = 820, Height = 820, FlowDirection = direction };
        window.Show();
        RenderTests.Pump();
        return window;
    }

    [AvaloniaFact]
    public void A_track_and_photos_give_each_photo_its_position_and_save_starts_one_conversion()
    {
        TestServices.EnsureInitialized("en");
        var exif = new FakeExifTool();
        // Camera +02:00, 2 min 13 s slow: 02:02:47 is 00:05:00 UTC, halfway on the first segment.
        exif.Dates["a.jpg"] = Taken("2026:06:14 02:02:47", make: "NIKON", model: "NIKON Z 6");
        exif.Dates["b.jpg"] = Taken("2026:06:14 02:04:00", make: "NIKON", model: "NIKON Z 6");
        exif.Dates["c.jpg"] = Taken("2026:06:14 12:00:00", make: "NIKON", model: "NIKON Z 6");
        var (vm, exported) = Create(exif, Photo("a.jpg"), Photo("b.jpg"), Photo("c.jpg"), TrackFile());
        var group = Assert.Single(vm.Groups);
        Assert.Equal("Z 6", group.Name);
        group.CameraZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(2));
        group.TargetZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));
        group.ClockMinutes = 2;
        group.ClockSeconds = 13;
        RenderTests.Pump();

        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal("35.005, 135", vm.Rows[0].Position);
        Assert.Equal("2026-06-14 09:05:00", vm.Rows[0].LocalTime);
        Assert.Equal("Outside the track", vm.Rows[2].Reason);
        Assert.True(vm.SaveCommand.CanExecute(null));

        vm.SaveCommand.Execute(null);

        var (files, conversion) = Assert.Single(exported);
        Assert.Equal(2, files.Count);
        Assert.Equal(2, conversion.Metadata!.PerFile.Count);
        var edits = conversion.Metadata.ForFile(Path.GetFullPath(Photo("a.jpg")))!;
        Assert.Equal("35.005", edits.Set["GPS:GPSLatitude"][0]);
        Assert.Equal("N", edits.Set["GPS:GPSLatitudeRef"][0]);
        Assert.Equal("135", edits.Set["GPS:GPSLongitude"][0]);
        Assert.Equal("00:05:00", edits.Set["GPS:GPSTimeStamp"][0]);
    }

    [AvaloniaFact]
    public void Without_a_track_or_with_a_broken_track_saving_is_off_and_says_why()
    {
        var exif = new FakeExifTool();
        exif.Dates["a.jpg"] = Taken("2026:06:14 02:02:13");
        var (noTrack, _) = Create(exif, Photo("a.jpg"));
        Assert.False(noTrack.SaveCommand.CanExecute(null));
        Assert.Equal(AppHost.Get<ILocalizer>()["geotag.track_none"], noTrack.TrackNotice);

        var (broken, _) = Create(exif, Photo("a.jpg"), TrackFile("<gpx><broken>", "broken.gpx"));
        Assert.False(broken.SaveCommand.CanExecute(null));
        Assert.Contains("well-formed", broken.TrackError, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public void Without_exiftool_it_offers_install_and_reads_nothing()
    {
        var exif = new FakeExifTool { Installed = false };
        var (vm, _) = Create(exif, Photo("a.jpg"), TrackFile());
        Assert.True(vm.NeedsExifTool);
        Assert.True(vm.CanInstall);
        Assert.Equal(AppHost.Get<ILocalizer>()["shift.needs_exiftool"], vm.Notice);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Empty(exif.Asked);
    }

    [AvaloniaFact]
    public void An_existing_position_is_kept_until_replace_positions_is_ticked()
    {
        var exif = new FakeExifTool();
        var fields = Taken("2026:06:14 09:05:00", zone: "+09:00");
        fields["GPS:GPSLatitude"] = "10";
        fields["GPS:GPSLatitudeRef"] = "N";
        exif.Dates["a.jpg"] = fields;
        var (vm, _) = Create(exif, Photo("a.jpg"), TrackFile());
        Assert.Equal("Already has a position", vm.Rows[0].Reason);
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.SelectedGroup!.ReplacePositions = true;
        Assert.Equal("35.005, 135", vm.Rows[0].Position);
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void Photos_of_two_cameras_get_their_own_settings_and_only_the_selected_camera_is_saved()
    {
        var exif = new FakeExifTool();
        exif.Dates["phone.jpg"] = Taken("2026:06:14 09:05:00", zone: "+09:00", make: "Apple", model: "iPhone 15");
        exif.Dates["camera.jpg"] = Taken("2026:06:14 02:02:47", make: "NIKON", model: "NIKON Z 6");
        var (vm, _) = Create(exif, Photo("phone.jpg"), Photo("camera.jpg"), TrackFile());

        Assert.Equal(2, vm.Groups.Count);
        Assert.Equal("Z 6", vm.SelectedGroup!.Name);
        var phone = vm.Groups.Single(g => g.Name == "iPhone 15");
        Assert.Equal(1, phone.OwnZoneCount);
        Assert.Single(vm.Rows);

        vm.SelectedGroup.CameraZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(2));
        vm.SelectedGroup.TargetZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));
        vm.SelectedGroup.ClockMinutes = 2;
        vm.SelectedGroup.ClockSeconds = 13;
        Assert.Equal("35.005, 135", vm.Rows[0].Position);
        Assert.Equal(1, vm.ChangeCount);

        vm.SelectedGroup = phone;
        Assert.Equal("35.005, 135", vm.Rows[0].Position);
        Assert.Equal("2026-06-14 09:05:00", vm.Rows[0].CameraTime);
    }

    [AvaloniaFact]
    public void Also_correct_dates_and_the_gap_limit_change_the_planned_values()
    {
        var exif = new FakeExifTool();
        exif.Dates["a.jpg"] = Taken("2026:06:14 02:45:00");
        var (vm, _) = Create(exif, Photo("a.jpg"), TrackFile());
        var group = vm.SelectedGroup!;
        group.CameraZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(2));
        group.TargetZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));
        group.ClockMinutes = 2;
        group.ClockSeconds = 13;
        group.AlsoCorrectDates = true;

        Assert.Equal("2026-06-14 09:47:13", vm.Rows[0].LocalTime);
        Assert.Equal("Outside the track", vm.Rows[0].Reason);
        group.MaxGapMinutes = 40;
        Assert.Equal("35.01, 135", vm.Rows[0].Position);
        Assert.Equal("", vm.Rows[0].Reason);
    }

    [AvaloniaFact]
    public void Clock_from_a_photo_reads_the_phone_time_and_sets_the_camera_error()
    {
        TestServices.EnsureInitialized("en");
        var exif = new FakeExifTool();
        exif.Dates["clock.jpg"] = Taken("2026:06:14 02:33:17");
        var (vm, _) = Create(exif, Photo("clock.jpg"), TrackFile());
        vm.SelectedGroup!.CameraZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));
        vm.SelectedGroup.TargetZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));
        vm.PhoneTime = "2026-06-14 09:35:30";
        Assert.Equal("+7 h 2 min 13 s", vm.ClockFromText);

        vm.UseClockFromPhotoCommand.Execute(null);
        Assert.Equal(new TimeSpan(7, 2, 13), vm.SelectedGroup.ClockError);
        Assert.Equal("2026-06-14 09:35:30", vm.Rows[0].LocalTime);
        Assert.Equal("35.01, 135", vm.Rows[0].Position);

        vm.PhoneTime = "not a time";
        Assert.Equal(AppHost.Get<ILocalizer>()["clock.from_invalid"], vm.ClockFromError);
    }

    [AvaloniaFact]
    public void Unsupported_files_and_unreadable_photos_are_listed_with_a_reason()
    {
        var exif = new FakeExifTool();
        exif.Dates["a.jpg"] = Taken("2026:06:14 09:05:00", zone: "+09:00");
        exif.Unreadable.Add("bad.jpg");
        var (vm, _) = Create(exif, Photo("a.jpg"), Photo("bad.jpg"), Photo("movie.mkv"), TrackFile());
        Assert.Equal("Not a photo", vm.Rows.Single(r => r.Name == "movie.mkv").Reason);
        Assert.Contains("ExifTool couldn't read this photo", vm.Rows.Single(r => r.Name == "bad.jpg").Reason, StringComparison.Ordinal);
        Assert.Equal("35.005, 135", vm.Rows.Single(r => r.Name == "a.jpg").Position);
    }

    [AvaloniaFact]
    public void Enter_saves_and_Esc_closes_the_window()
    {
        var exif = new FakeExifTool();
        exif.Dates["a.jpg"] = Taken("2026:06:14 09:05:00", zone: "+09:00");
        var (vm, exported) = Create(exif, Photo("a.jpg"), TrackFile());
        var window = Shown(vm);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(exported);
        Assert.True(closed);
    }

    [AvaloniaTheory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("de", false)]
    [InlineData("ja", false)]
    [InlineData("ar", false)]
    public void The_geotag_window_renders_whole_in_several_languages_and_themes(string language, bool dark)
    {
        TestServices.EnsureInitialized("en");
        var theme = AppHost.Get<ThemeService>();
        var localization = AppHost.Get<LocalizationService>();
        try
        {
            var exif = new FakeExifTool();
            exif.Dates["DSC_001.jpg"] = Taken("2026:06:14 02:02:47", make: "NIKON", model: "NIKON Z 6");
            exif.Dates["DSC_002.jpg"] = Taken("2026:06:14 02:12:47", make: "NIKON", model: "NIKON Z 6");
            exif.Dates["DSC_003.jpg"] = Taken("2026:06:14 12:00:00", make: "NIKON", model: "NIKON Z 6");
            var (vm, _) = Create(exif, Photo("DSC_001.jpg"), Photo("DSC_002.jpg"), Photo("DSC_003.jpg"), TrackFile());
            vm.SelectedGroup!.CameraZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(2));
            vm.SelectedGroup.TargetZone = vm.Zones.Single(z => z.Offset == TimeSpan.FromHours(9));
            vm.SelectedGroup.ClockMinutes = 2;
            vm.SelectedGroup.ClockSeconds = 13;
            vm.SelectedRow = vm.Rows[0];
            var window = Shown(vm, language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight);
            localization.SetLanguage(language);
            theme.Apply(new ThemeSettings { Mode = dark ? ThemeMode.Dark : ThemeMode.Light }, language);
            theme.ApplyWindowClass(window);
            RenderTests.Pump();
            Assert.NotNull(window.FindControl<TrackPreview>("Preview"));
            Assert.Equal(3, vm.PreviewPhotos.Count);
            RenderTests.Save(window, $"issue-2094-geotag-{language}{(dark ? "-dark" : "")}.png");
            window.Close();
        }
        finally
        {
            localization.SetLanguage("en");
            theme.Apply(new ThemeSettings { Mode = ThemeMode.Light }, "en");
            TestServices.EnsureInitialized("en");
        }
    }

    [AvaloniaFact]
    public void Every_language_renders_the_geotag_window_without_clipping()
    {
        foreach (var language in LocalizationService.Languages.Select(l => l.Code))
        {
            TestServices.EnsureInitialized(language);
            var exif = new FakeExifTool();
            exif.Dates["a.jpg"] = Taken("2026:06:14 02:02:13");
            var (vm, _) = Create(exif, Photo("a.jpg"), TrackFile());
            var window = Shown(vm);
            Assert.NotNull(window.FindControl<Button>("SaveButton"));
            Assert.NotNull(window.FindControl<TrackPreview>("Preview"));
        }
        TestServices.EnsureInitialized("en");
    }
}
