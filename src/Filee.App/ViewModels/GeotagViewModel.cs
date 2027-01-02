// State of the "Geotag from a track" window (#2094): a GPX track dropped with the photos (or chosen here), every
// photo's dates read with ExifTool, grouped by camera because a phone and a camera need different settings, and each
// photo's position matched by Filee on the track and drawn locally. Saving starts one ordinary MetadataTool conversion
// of the photos that change, with each photo's own GPS (and optional date) values. No map tiles, nothing online.

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Controls;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Metadata;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>How the window reads the photos and the GPX track; tests stand in for ExifTool and disk.</summary>
public sealed class GeotagEngines
{
    public Func<string?> Locate { get; init; } = ExifTool.Locate;

    public Func<string, bool> NeedsPerl { get; init; } = ExifTool.NeedsPerl;

    public ReadDates Read { get; init; } =
        (exifTool, paths, progress, cancellationToken) => ExifTool.ReadFieldsAsync(exifTool, paths, Geotag.Fields, progress, cancellationToken);

    /// <summary>Reads one GPX track (<see cref="GpxTrack.Load"/>).</summary>
    public Func<string, GpxTrack> ReadTrack { get; init; } = path => GpxTrack.Load(path);

    public delegate Task<IReadOnlyDictionary<string, (IReadOnlyDictionary<string, string>? Fields, string? Error)>> ReadDates(
        string exifTool, IReadOnlyList<string> paths, IProgress<int>? progress, CancellationToken cancellationToken);
}

/// <summary>A camera's own settings: the zone it was set to, its clock error, and how far a track point may be.</summary>
public sealed partial class CameraGroupViewModel(string id, string name, ShiftZone cameraZone, ShiftZone targetZone, ILocalizer loc) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;

    [ObservableProperty] private ShiftZone _cameraZone = cameraZone;
    [ObservableProperty] private ShiftZone _targetZone = targetZone;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClockError))]
    private int _clockHours;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClockError))]
    private decimal? _clockMinutes = 0;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClockError))]
    private decimal? _clockSeconds = 0;

    /// <summary>0: camera clock behind (+), 1: ahead (−).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClockError))]
    private int _clockSignIndex;

    [ObservableProperty] private decimal? _maxGapMinutes = (decimal)GpxTrack.MaxPhotoGap.TotalMinutes;

    [ObservableProperty] private bool _replacePositions;
    [ObservableProperty] private bool _alsoCorrectDates;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileDatesShown))]
    private bool _fileDates;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileDatesShown))]
    private bool _replaceOriginal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details))]
    private int _count;

    /// <summary>How many photos in this group store their own offset and so need no correction.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details))]
    private int _ownZoneCount;

    public string Details => loc.Format("geotag.group_photos", Count)
        + (OwnZoneCount == 0 ? "" : " · " + loc.Format("geotag.group_own", OwnZoneCount));

    public override string ToString() => Name;

    public void Refresh() => OnPropertyChanged(nameof(Details));

    public bool FileDatesShown
    {
        get => ReplaceOriginal && FileDates;
        set { if (ReplaceOriginal) FileDates = value; }
    }

    /// <summary>Camera time + this = the clock it should have shown.</summary>
    public TimeSpan ClockError
    {
        get
        {
            static double Whole(decimal? value) => (double)decimal.Round(value ?? 0, MidpointRounding.AwayFromZero);
            var amount = TimeSpan.FromHours(Math.Abs(ClockHours)) + TimeSpan.FromMinutes(Math.Abs(Whole(ClockMinutes)))
                         + TimeSpan.FromSeconds(Math.Abs(Whole(ClockSeconds)));
            return ClockSignIndex == 1 ? -amount : amount;
        }
        set
        {
            ClockSignIndex = value < TimeSpan.Zero ? 1 : 0;
            var abs = value.Duration();
            ClockHours = (int)abs.TotalHours;
            ClockMinutes = abs.Minutes;
            ClockSeconds = abs.Seconds;
        }
    }

    public GeotagSettings Settings(FileDatesOption fileDates) => new()
    {
        CameraZone = CameraZone.Offset,
        TargetZone = TargetZone.Offset,
        ClockOffset = ClockError,
        MaxGap = TimeSpan.FromMinutes((double)decimal.Round(MaxGapMinutes ?? 30, MidpointRounding.AwayFromZero)),
        ReplacePositions = ReplacePositions,
        CorrectDates = AlsoCorrectDates,
        FileDates = fileDates == FileDatesOption.Apply && FileDatesShown,
    };

}

/// <summary>Whether a geotag run may set the replaced original's dates on disk.</summary>
public enum FileDatesOption
{
    Preview,
    Apply,
}

public sealed partial class GeotagViewModel : ObservableObject, IDisposable
{
    /// <summary>One file given: its row, why it is left alone, its dates and what it gets.</summary>
    private sealed class Photo(string path, GeotagRowViewModel row)
    {
        public string Path { get; } = path;
        public GeotagRowViewModel Row { get; } = row;
        public string? SkipKey { get; set; }
        public string? ReadError { get; set; }
        public FileVersion? ReadAs { get; set; }
        public IReadOnlyDictionary<string, string>? Fields { get; set; }
        public CameraGroupViewModel? Group { get; set; }
        public GeotagPlan? Plan { get; set; }
    }

    private const string ShownDate = "yyyy-MM-dd HH:mm:ss";

    private readonly int _fileCount;
    private readonly Preset _tool;
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly GeotagEngines _engines;
    private readonly Action<IReadOnlyList<string>, Preset> _export;
    private readonly ILogger? _log;
    private readonly CancellationTokenSource _closing = new();
    private bool _closed;
    private List<Photo> _photos;
    private string? _trackPath;
    private string? _trackError;

    public GeotagViewModel(IReadOnlyList<string> files, Preset tool, ILocalizer loc, UserDataStore store, GeotagEngines engines,
        Action<IReadOnlyList<string>, Preset> export, ILogger? log = null)
    {
        files = [.. files.DistinctBy(Path.GetFullPath, FileSystemPaths.Comparer)];
        _fileCount = files.Count;
        _tool = tool;
        _loc = loc;
        _store = store;
        _engines = engines;
        _export = export;
        _log = log;
        _replaceOriginal = MetadataTool.ReplacesOriginal(tool);
        _photos = [];
        _rows = [];
        _groups = [];
        loc.LanguageChanged += OnLanguageChanged;
        _ = ReadAsync(files);
    }

    public IReadOnlyList<ShiftZone> Zones { get; } = [.. DateShift.Zones.Select(z => new ShiftZone(z))];
    public IReadOnlyList<string> Signs { get; } = ["+", "−"];

    [ObservableProperty] private string _error = "";
    [ObservableProperty] private IReadOnlyList<CameraGroupViewModel> _groups;
    [ObservableProperty] private CameraGroupViewModel? _selectedGroup;
    [ObservableProperty] private IReadOnlyList<GeotagRowViewModel> _rows;
    [ObservableProperty] private GeotagRowViewModel? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrackInfo), nameof(TrackError), nameof(PreviewPhotos))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private GpxTrack? _track;

    [ObservableProperty] private string _trackName = "";
    [ObservableProperty] private bool _isReading;
    [ObservableProperty] private int _filesRead;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(CanInstall), nameof(TrackNotice), nameof(PreviewPhotos))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _needsExifTool;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice))]
    private bool _lacksPerl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int _changeCount;

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _clockFromText = "";
    [ObservableProperty] private string _clockFromError = "";
    [ObservableProperty] private string _clockPhotoTime = "";
    [ObservableProperty] private string _phoneTime = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileDatesShown))]
    private bool _replaceOriginal;

    [ObservableProperty] private bool _fileDates;

    public bool FileDatesShown
    {
        get => ReplaceOriginal && FileDates;
        set { if (ReplaceOriginal) FileDates = value; }
    }

    public string ReadingText => IsReading ? _loc.Format("geotag.reading", FilesRead, _photos.Count) : "";
    public string Notice => NeedsExifTool ? _loc[LacksPerl ? "shift.needs_perl" : "shift.needs_exiftool"] : "";
    public bool CanInstall => NeedsExifTool && !LacksPerl;
    public string TrackInfo => Track is null ? "" : _loc.Format("geotag.track_points", Track.PointCount, Shown(Track.FirstUtc), Shown(Track.LastUtc));
    public string TrackError => _trackError is null ? "" : _loc.Format("geotag.track_error", _trackError);
    public string TrackNotice => _trackError is null && Track is null ? _loc["geotag.track_none"] : "";
    public string SaveText => ChangeCount == 1 ? _loc["geotag.save_one"] : _loc.Format("geotag.save", ChangeCount);

    public IReadOnlyList<TrackPreviewPhoto> PreviewPhotos => _photos.Select(p => new TrackPreviewPhoto(
        p.Plan?.Position?.Latitude, p.Plan?.Position?.Longitude,
        p.Plan?.PositionSkip == GeotagSkip.HasPosition ? TrackPreviewKind.Kept
            : p.Plan?.Position is not null ? TrackPreviewKind.Placed
            : p.SkipKey is null && p.Fields is not null ? TrackPreviewKind.Outside : TrackPreviewKind.Skipped,
        SelectedRow is not null && ReferenceEquals(p.Row, SelectedRow))).ToList();

    /// <summary>"Clock from a photo": the photos of the chosen camera group to pick a reference from.</summary>
    public IReadOnlyList<GeotagRowViewModel> ClockPhotos => Rows;

    public event Action? CloseRequested;
    public event Action? InstallRequested;
    public event Func<Task<string?>>? ChooseTrackRequested;

    // ───────── Reading ─────────

    private async Task ReadAsync(IReadOnlyList<string> files)
    {
        IsReading = true;
        Show();
        try
        {
            await ReadCoreAsync(files);
        }
        finally
        {
            IsReading = false;
            if (!_closed)
            {
                BuildGroups();
                Show();
            }
        }
    }

    private async Task ReadCoreAsync(IReadOnlyList<string> files)
    {
        var gpxFiles = files.Where(f => Path.GetExtension(f).Equals(".gpx", StringComparison.OrdinalIgnoreCase)).ToList();
        var other = files.Where(f => !gpxFiles.Contains(f)).ToList();
        foreach (var gpx in gpxFiles)
        {
            try
            {
                var loaded = await Task.Run(() => _engines.ReadTrack(gpx), _closing.Token);
                if (Track is null || loaded.PointCount > Track.PointCount)
                {
                    _trackError = null;
                    _trackPath = gpx;
                    TrackName = Path.GetFileName(gpx);
                    Track = loaded;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _trackError ??= ex.Message;
                if (Track is null)
                    TrackName = Path.GetFileName(gpx);
            }
        }
        _photos = [.. other.Select(f => new Photo(f, new GeotagRowViewModel(f)))];
        foreach (var photo in _photos)
        {
            var format = FormatRegistry.Detect(photo.Path);
            photo.SkipKey = format?.Category != FormatCategory.Image ? "geotag.skip_not_photo"
                : !ExifTool.WritesFile(photo.Path) ? "geotag.skip_unwritable"
                : null;
        }
        var exifTool = _engines.Locate();
        var lacksPerl = exifTool is not null && _engines.NeedsPerl(exifTool);
        NeedsExifTool = exifTool is null || lacksPerl;
        LacksPerl = lacksPerl;
        var asked = _photos.Where(p => p.SkipKey is null).ToList();
        if (!NeedsExifTool && asked.Count > 0)
        {
            try
            {
                var versions = await Task.Run(() => asked.Select(p => FileVersion.Of(p.Path)).ToList(), _closing.Token);
                for (var i = 0; i < asked.Count; i++)
                    asked[i].ReadAs = versions[i];
                var read = await _engines.Read(exifTool!, [.. asked.Select(p => p.Path)], new Progress<int>(n => FilesRead = n), _closing.Token);
                if (_closed)
                    return;
                foreach (var photo in asked)
                {
                    if (read.TryGetValue(photo.Path, out var result) && result.Fields is { } fields)
                        photo.Fields = fields;
                    else
                    {
                        photo.SkipKey = "geotag.skip_unreadable";
                        _log?.LogInformation("Could not read the dates of {File}: {Error}", photo.Row.Name, result.Error);
                        var full = Path.GetFullPath(photo.Path);
                        photo.ReadError = result.Error?.Replace(full, photo.Row.Name).Replace(full.Replace('\\', '/'), photo.Row.Name);
                    }
                }
            }
            catch (OperationCanceledException) when (_closed)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_closed)
                    return;
                _log?.LogWarning(ex, "Could not read the photos' dates");
                foreach (var photo in asked)
                    photo.SkipKey = "geotag.skip_unreadable";
            }
        }
    }

    /// <summary>Picks a zone from the track's longitude, as a hint for a trip (not an online map).</summary>
    private static ShiftZone SuggestedZone(GpxTrack? track)
    {
        var center = track?.Bounds is { } b ? (b.West + b.East) / 2 : TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalHours * 15;
        var hours = Math.Clamp((int)Math.Round(center / 15.0), -12, 14);
        var offset = TimeSpan.FromHours(hours);
        return new ShiftZone(DateShift.Zones.MinBy(z => (z - offset).Duration().Ticks));
    }

    private void BuildGroups()
    {
        var local = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        var here = new ShiftZone(DateShift.Zones.MinBy(z => (z - local).Duration().Ticks));
        var suggested = SuggestedZone(Track);
        var byCamera = new Dictionary<string, CameraGroupViewModel>(StringComparer.Ordinal);
        foreach (var photo in _photos)
        {
            var (_, model) = photo.Fields is { } fields ? Geotag.CameraOf(fields) : (null, null);
            var name = model ?? _loc["geotag.camera_none"];
            var id = model ?? "";
            if (!byCamera.TryGetValue(id, out var group))
            {
                group = new CameraGroupViewModel(id, name, here, suggested, _loc)
                {
                    ReplaceOriginal = ReplaceOriginal,
                };
                group.PropertyChanged += (_, _) => { if (ReferenceEquals(group, SelectedGroup)) Show(); };
                byCamera[id] = group;
            }
            photo.Group = group;
            group.Count++;
            if (photo.Fields is { } f && f.ContainsKey("ExifIFD:OffsetTimeOriginal"))
                group.OwnZoneCount++;
        }
        var groups = byCamera.Values.OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
        // A fresh empty drop still offers one group so the settings are visible.
        if (groups.Count == 0)
            groups.Add(new CameraGroupViewModel("", _loc["geotag.camera_none"], here, suggested, _loc) { ReplaceOriginal = ReplaceOriginal });
        Groups = groups;
        SelectedGroup = groups[0];
    }

    // ───────── Replan ─────────

    partial void OnPhoneTimeChanged(string value) => PreviewClockFromPhoto();

    partial void OnSelectedGroupChanged(CameraGroupViewModel? value) => Show();
    partial void OnSelectedRowChanged(GeotagRowViewModel? value) => OnPropertyChanged(nameof(PreviewPhotos));
    partial void OnReplaceOriginalChanged(bool value)
    {
        Remember();
        foreach (var group in Groups)
            group.ReplaceOriginal = value;
        Show();
    }
    partial void OnFileDatesChanged(bool value)
    {
        if (ReplaceOriginal && SelectedGroup is { } group)
            group.FileDates = value;
        Show();
    }

    private void Show()
    {
        var group = SelectedGroup;
        var settings = group?.Settings(ReplaceOriginal ? FileDatesOption.Apply : FileDatesOption.Preview);
        var changes = 0;
        var left = 0;
        foreach (var photo in _photos)
        {
            var row = photo.Row;
            var plan = photo.Fields is { } fields && settings is not null && Track is not null
                ? Geotag.Plan(fields, Track, settings with
                {
                    FileDates = ReplaceOriginal && FileDates && ReferenceEquals(photo.Group, group),
                })
                : null;
            photo.Plan = plan;
            row.CameraTime = photo.Fields is not null ? Shown(DateShift.TakenOf(photo.Fields)) : "";
            row.LocalTime = plan?.LocalTime is { } local ? Shown(local) : "";
            row.Position = plan?.Position is { } point
                ? Isolated($"{point.Latitude:0.#####}, {point.Longitude:0.#####}")
                : "";
            row.Kind = plan?.PositionSkip == GeotagSkip.HasPosition ? TrackPreviewKind.Kept
                : plan?.Position is not null ? TrackPreviewKind.Placed : TrackPreviewKind.Skipped;
            row.Reason = photo.ReadError is { } error ? _loc.Format("geotag.skip_unreadable_why", error)
                : photo.SkipKey is { } key ? _loc[key]
                : IsReading || NeedsExifTool ? ""
                : plan?.Skip switch
                {
                    GeotagSkip.NoDate => _loc["geotag.skip_no_date"],
                    GeotagSkip.OutOfRange => _loc["geotag.skip_out_of_range"],
                    GeotagSkip.NoTrack => _loc["geotag.skip_no_track"],
                    GeotagSkip.HasPosition when !settings!.ReplacePositions => _loc["geotag.skip_has_position"],
                    GeotagSkip.OutsideTrack when !settings!.CorrectDates || !plan.Changes => _loc["geotag.skip_outside"],
                    _ => "",
                };
            if (plan?.PositionSkip == GeotagSkip.OutsideTrack && plan.Changes && row.Reason.Length == 0)
                row.Reason = _loc["geotag.skip_outside"];
            row.Spoken = row.IsLeft ? $"{row.Name}, {row.Reason}"
                : row.Position.Length > 0 ? $"{row.Name}, {_loc["geotag.col_position"]} {row.Position}"
                : row.Name;
            if (ReferenceEquals(photo.Group, group))
            {
                changes += plan?.Changes == true ? 1 : 0;
                left += row.IsLeft ? 1 : 0;
            }
        }
        var rows = _photos.Where(p => ReferenceEquals(p.Group, group)).Select(p => p.Row).ToList();
        Rows = rows;
        if (SelectedRow is null || !rows.Contains(SelectedRow))
            SelectedRow = null;
        ChangeCount = changes;
        Summary = IsReading || NeedsExifTool || Track is null ? ""
            : _loc.Format("geotag.summary", changes, left);
        ClockFromText = group is { } chosen ? FormatClockOffset(chosen.ClockError) : "";
        OnPropertyChanged(nameof(PreviewPhotos));
        OnPropertyChanged(nameof(ClockPhotos));
    }

    private static string Shown(DateValue? date) => date is null ? "" : Isolated(date.Value.Clock.ToString(ShownDate, CultureInfo.InvariantCulture));

    private static string Shown(DateTime? utc) => utc is null ? "" : Isolated(utc.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

    private static string Isolated(string text) =>
        CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? $"\u2066{text}\u2069" : text;

    // ───────── Clock from a photo (G3) ─────────

    private TimeSpan? _clockOffsetFromPhoto;

    /// <summary>Reads the time on a photo of a phone clock and shows how far the camera's clock was off.</summary>
    public void PreviewClockFromPhoto()
    {
        ClockFromError = "";
        _clockOffsetFromPhoto = null;
        var photo = _photos.FirstOrDefault(p => ReferenceEquals(p.Row, SelectedRow)) ?? _photos.FirstOrDefault(p => ReferenceEquals(p.Group, SelectedGroup));
        if (photo?.Fields is { } fields && DateShift.TakenOf(fields) is { } taken)
        {
            ClockPhotoTime = Shown(taken);
            if (DateTime.TryParseExact(ShiftDatesViewModel.WesternDigits(PhoneTime.Trim()), ShownDate, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var phone))
            {
                _clockOffsetFromPhoto = Geotag.OffsetFromPhoto(fields, phone);
                if (_clockOffsetFromPhoto is { } value)
                    ClockFromText = FormatClockOffset(value);
            }
            else if (PhoneTime.Length > 0)
            {
                ClockFromError = _loc["clock.from_invalid"];
            }
        }
    }

    private static string FormatClockOffset(TimeSpan value)
    {
        var abs = value.Duration();
        return (value < TimeSpan.Zero ? "−" : "+") + $"{abs.Days * 24 + abs.Hours} h {abs.Minutes} min {abs.Seconds} s";
    }

    [RelayCommand]
    private void UseClockFromPhoto()
    {
        PreviewClockFromPhoto();
        if (_clockOffsetFromPhoto is { } offset && SelectedGroup is not null)
        {
            SelectedGroup.ClockError = offset;
            Show();
        }
    }

    [RelayCommand]
    private async Task ChooseTrackAsync()
    {
        if (ChooseTrackRequested is null)
            return;
        var path = await ChooseTrackRequested();
        if (path is null)
            return;
        try
        {
            _trackError = null;
            _trackPath = path;
            TrackName = Path.GetFileName(path);
            Track = await Task.Run(() => _engines.ReadTrack(path), _closing.Token);
            Show();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _trackError = ex.Message;
            Track = null;
            Show();
        }
    }

    // ───────── Save ─────────

    private bool CanSave() => !IsReading && !NeedsExifTool && Track is not null && ChangeCount > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        var edits = new MetadataEdits();
        var files = new List<string>();
        foreach (var photo in _photos)
        {
            if (photo.Plan is not { Changes: true } plan || !ReferenceEquals(photo.Group, SelectedGroup))
                continue;
            files.Add(photo.Path);
            edits.PerFile[Path.GetFullPath(photo.Path)] = new FileEdits
            {
                Set = plan.Set,
                FileDate = plan.FileDate,
                ReadAs = photo.ReadAs,
                ReadFields = photo.Fields is { } fields ? new FieldsRead(Geotag.Fields, fields) : null,
            };
        }
        if (files.Count == 0)
            return;
        Error = "";
        try
        {
            _export(files, MetadataTool.ConversionOf(_tool, edits, ReplaceOriginal));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not start geotagging the photos");
            Error = _loc["error.conversion_failed"];
            return;
        }
        Close();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    [RelayCommand]
    private void Install() => InstallRequested?.Invoke();

    public async Task RecheckEngineAsync()
    {
        if (NeedsExifTool && !IsReading && !_closed && _engines.Locate() is { } exifTool && !(LacksPerl && _engines.NeedsPerl(exifTool)))
            await ReadAsync([.. _photos.Select(p => p.Path), .. (_trackPath is { } gpx ? new[] { gpx } : [])]);
    }

    private void Remember()
    {
        MetadataTool.Remember(_tool, ReplaceOriginal);
        if (_store.FindPreset(_tool.Id) is not { IsGeotagTool: true } saved)
            return;
        MetadataTool.Remember(saved, ReplaceOriginal);
        try
        {
            _store.SaveLibrary();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(ex, "Could not remember Replace the original");
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(TrackNotice));
        OnPropertyChanged(nameof(SaveText));
        foreach (var group in Groups)
            group.Refresh();
        Show();
    }

    public void Dispose()
    {
        var wasOpen = !_closed;
        _closed = true;
        if (wasOpen)
        {
            _closing.Cancel();
            _closing.Dispose();
        }
        _loc.LanguageChanged -= OnLanguageChanged;
    }
}

/// <summary>A photo in the table: its camera time, local time, position or why it is left out.</summary>
public sealed partial class GeotagRowViewModel(string path) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    [ObservableProperty] private string _cameraTime = "";
    [ObservableProperty] private string _localTime = "";
    [ObservableProperty] private string _position = "";
    [ObservableProperty] private string _reason = "";
    [ObservableProperty] private string _spoken = "";
    [ObservableProperty] private TrackPreviewKind _kind = TrackPreviewKind.Skipped;
    public bool IsLeft => Reason.Length > 0;
}
