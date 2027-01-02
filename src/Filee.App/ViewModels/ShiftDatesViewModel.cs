// State of the "Shift dates" window (#2094): every photo's dates read with ExifTool, many files to a run, off the UI
// thread; how to shift them (move by an amount, set the first photo's time, change the time zone only) and which dates;
// each photo before and after, and why one is left as it is. Shift starts one ordinary conversion (MetadataTool) of the
// photos that change, carrying each one's own values (MetadataEdits.PerFile), into copies or in the originals' place,
// shown in the toast. Without ExifTool the window offers it and reads nothing, as the Metadata window does.

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Metadata;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>How the window reads dates; tests stand in for ExifTool.</summary>
public sealed class ShiftDatesEngines
{
    /// <summary>
    /// ExifTool's program, looked for again each time (it may have been installed since); null without it.
    /// </summary>
    public Func<string?> Locate { get; init; } = ExifTool.Locate;

    /// <summary>The ExifTool found can't run: it is a Perl script, on a computer without Perl.</summary>
    public Func<string, bool> NeedsPerl { get; init; } = ExifTool.NeedsPerl;

    /// <summary>The dates of every file (<see cref="ExifTool.ReadFieldsAsync"/>).</summary>
    public ReadDates Read { get; init; } =
        (exifTool, paths, progress, cancellationToken) => ExifTool.ReadFieldsAsync(exifTool, paths, DateShift.Fields, progress, cancellationToken);

    /// <summary>
    /// Reads the dates of these files with this ExifTool: each path's fields, or why it couldn't be read.
    /// </summary>
    public delegate Task<IReadOnlyDictionary<string, (IReadOnlyDictionary<string, string>? Fields, string? Error)>> ReadDates(
        string exifTool, IReadOnlyList<string> paths, IProgress<int>? progress, CancellationToken cancellationToken);
}

/// <summary>A zone in the window's lists: "UTC+09:00".</summary>
public sealed record ShiftZone(TimeSpan Offset)
{
    public string Label => "UTC" + DateShift.ZoneText(Offset).Replace('-', '−');

    public override string ToString() => Label;
}

public sealed partial class ShiftDatesViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// A file given: its row, why it is left alone before any setting counts, its dates, what it gets.
    /// </summary>
    private sealed class Photo(string path, ShiftDatesRowViewModel row)
    {
        public string Path { get; } = path;
        public ShiftDatesRowViewModel Row { get; } = row;

        /// <summary>Not a photo, a kind ExifTool doesn't write, unreadable; null when it is read (or to be).</summary>
        public string? SkipKey { get; set; }

        /// <summary>Its dates as read; null when not read (no ExifTool yet, not a photo, unreadable).</summary>
        public PhotoDates? Dates { get; set; }

        /// <summary>Why ExifTool couldn't read it, in its own words; null when it could.</summary>
        public string? ReadError { get; set; }

        /// <summary>The file as it was just before its dates were read.</summary>
        public FileVersion? ReadAs { get; set; }

        /// <summary>Its date fields as read (<see cref="DateShift.Fields"/>); null when not read.</summary>
        public IReadOnlyDictionary<string, string>? Fields { get; set; }

        public DateShiftPlan? Plan { get; set; }
    }

    /// <summary>How a date is shown in the list: the same in every language, so photos line up.</summary>
    private const string ShownDate = "yyyy-MM-dd HH:mm:ss";

    private readonly int _fileCount;
    private readonly Preset _tool;
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly ShiftDatesEngines _engines;
    private readonly Action<IReadOnlyList<string>, Preset> _export;
    private readonly ILogger? _log;
    private readonly CancellationTokenSource _closing = new();
    private bool _closed;

    /// <summary>Every file given, in the order of the rows.</summary>
    private List<Photo> _photos;

    public ShiftDatesViewModel(IReadOnlyList<string> files, Preset tool, ILocalizer loc, UserDataStore store, ShiftDatesEngines engines,
        Action<IReadOnlyList<string>, Preset> export, ILogger? log = null)
    {
        // A file given twice is one photo.
        files = [.. files.DistinctBy(Path.GetFullPath, FileSystemPaths.Comparer)];
        _fileCount = files.Count;
        _tool = tool;
        _loc = loc;
        _store = store;
        _engines = engines;
        _export = export;
        _log = log;
        _replaceOriginal = MetadataTool.ReplacesOriginal(tool);
        var here = Zones.FirstOrDefault(z => z.Offset == TimeZoneInfo.Local.GetUtcOffset(DateTime.Now)) ?? Zones.First(z => z.Offset == TimeSpan.Zero);
        _zone = here;
        _fromZone = here;
        _photos = [.. files.Select(f => new Photo(f, new ShiftDatesRowViewModel(f)))];
        _rows = [.. _photos.Select(p => p.Row)];
        loc.LanguageChanged += OnLanguageChanged;
        _ = ReadAsync();
    }

    /// <summary>Every zone offered (<see cref="DateShift.Zones"/>).</summary>
    public IReadOnlyList<ShiftZone> Zones { get; } = [.. DateShift.Zones.Select(z => new ShiftZone(z))];

    /// <summary>Forward or back, for Move by.</summary>
    public IReadOnlyList<string> Signs { get; } = ["+", "−"];

    /// <summary>Why Shift couldn't start, kept until it is tried again; "" when nothing went wrong.</summary>
    [ObservableProperty] private string _error = "";

    /// <summary>Every file given, in the order of their date taken; those left alone after them.</summary>
    [ObservableProperty] private IReadOnlyList<ShiftDatesRowViewModel> _rows;

    // ───────── How ─────────

    [ObservableProperty]
    private bool _isMoveBy = true;

    [ObservableProperty]
    private bool _isFirstPhoto;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DatesLocked), nameof(ShiftDatesShown), nameof(WriteZoneShown))]
    private bool _isZoneOnly;

    /// <summary>0: forward (+), 1: back (−).</summary>
    [ObservableProperty] private int _signIndex;

    [ObservableProperty] private decimal? _days = 0;
    [ObservableProperty] private decimal? _hours = 0;
    [ObservableProperty] private decimal? _minutes = 0;
    [ObservableProperty] private decimal? _seconds = 0;

    /// <summary>The first photo's new time as typed, "yyyy-MM-dd HH:mm:ss" (its clock as read until changed).</summary>
    [ObservableProperty] private string _firstPhotoTime = "";

    /// <summary>
    /// The first photo, and when it was taken, for Set the first photo's time; "" before the dates are read.
    /// </summary>
    [ObservableProperty] private string _firstPhotoText = "";

    /// <summary>What is wrong with <see cref="FirstPhotoTime"/>, or "".</summary>
    [ObservableProperty] private string _firstPhotoError = "";

    // ───────── Clock from a photo (G3) ─────────

    [ObservableProperty] private string _clockPhotoTime = "";
    [ObservableProperty] private string _phoneTime = "";
    [ObservableProperty] private string _clockFromText = "";
    [ObservableProperty] private string _clockFromError = "";

    /// <summary>The zone written, and the one Change the time zone only converts to.</summary>
    [ObservableProperty] private ShiftZone _zone;

    /// <summary>Change the time zone only: the zone of a date that says none.</summary>
    [ObservableProperty] private ShiftZone _fromZone;

    // ───────── Which dates ─────────

    /// <summary>Date taken, digitised and modified move.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShiftDatesShown))]
    private bool _shiftDates = true;

    /// <summary>The time-zone fields are written.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WriteZoneShown))]
    private bool _writeZone;

    /// <summary>
    /// The file's dates on disk become the new date taken: offered only with <see cref="ReplaceOriginal"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileDatesShown))]
    private bool _fileDates;

    /// <summary>
    /// "Replace the original": each copy takes its photo's place, the original to the Recycle Bin / Trash.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileDatesShown))]
    private bool _replaceOriginal;

    /// <summary>
    /// Change the time zone only moves the dates and writes the zone: both are on and can't be turned off.
    /// </summary>
    public bool DatesLocked => IsZoneOnly;

    public bool ShiftDatesShown
    {
        get => IsZoneOnly || ShiftDates;
        set
        {
            if (!IsZoneOnly)
                ShiftDates = value;
        }
    }

    public bool WriteZoneShown
    {
        get => IsZoneOnly || WriteZone;
        set
        {
            if (!IsZoneOnly)
                WriteZone = value;
        }
    }

    /// <summary>
    /// A copy gets its dates on disk as any converted file does: they are set on the file in the original's place (or
    /// on the copy kept instead when the Trash refuses the original, which stands in for it).
    /// </summary>
    public bool FileDatesShown
    {
        get => ReplaceOriginal && FileDates;
        set
        {
            if (ReplaceOriginal)
                FileDates = value;
        }
    }

    // ───────── Reading, ExifTool ─────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingText))]
    [NotifyCanExecuteChangedFor(nameof(ShiftCommand))]
    private bool _isReading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingText))]
    private int _filesRead;

    /// <summary>No ExifTool, or one that can't run: nothing is read until it is installed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(CanInstall))]
    [NotifyCanExecuteChangedFor(nameof(ShiftCommand))]
    private bool _needsExifTool;

    /// <summary>ExifTool is there as a Perl script, and no Perl to run it: installing it again wouldn't help.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(CanInstall))]
    private bool _lacksPerl;

    /// <summary>From one zone to the other: "→", or "←" where the line reads right to left.</summary>
    public string ZoneArrow => CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? "←" : "→";

    public string ReadingText => IsReading ? _loc.Format("shift.reading", FilesRead, PhotoCount) : "";

    public string Notice => NeedsExifTool ? _loc[LacksPerl ? "shift.needs_perl" : "shift.needs_exiftool"] : "";

    /// <summary>Install ExifTool is offered: it would read the dates.</summary>
    public bool CanInstall => NeedsExifTool && !LacksPerl;

    // ───────── What happens ─────────

    /// <summary>"44 files · 2026-06-14 – 2026-06-16 (camera time)".</summary>
    [ObservableProperty] private string _details = "";

    /// <summary>"42 photos change · 2 left as they are".</summary>
    [ObservableProperty] private string _summary = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShiftText))]
    [NotifyCanExecuteChangedFor(nameof(ShiftCommand))]
    private int _changeCount;

    public string ShiftText => ChangeCount == 1 ? _loc["shift.save_one"] : _loc.Format("shift.save", ChangeCount);

    /// <summary>The files ExifTool is asked about: pictures of a kind it writes.</summary>
    private int PhotoCount => _photos.Count(p => p.SkipKey is null);

    /// <summary>Raised on close and once the shift has started.</summary>
    public event Action? CloseRequested;

    /// <summary>Opens Settings → Engines (Install ExifTool).</summary>
    public event Action? InstallRequested;

    // Choosing how turns one on and another off: worked out once, when one alone is on.
    partial void OnIsMoveByChanged(bool value) => ReplanHow();
    partial void OnIsFirstPhotoChanged(bool value) => ReplanHow();
    partial void OnIsZoneOnlyChanged(bool value) => ReplanHow();
    partial void OnSignIndexChanged(int value) => Replan();
    partial void OnDaysChanged(decimal? value) => Replan();
    partial void OnHoursChanged(decimal? value) => Replan();
    partial void OnMinutesChanged(decimal? value) => Replan();
    partial void OnSecondsChanged(decimal? value) => Replan();
    partial void OnFirstPhotoTimeChanged(string value) => Replan();
    partial void OnZoneChanged(ShiftZone value) => Replan();
    partial void OnFromZoneChanged(ShiftZone value) => Replan();
    partial void OnShiftDatesChanged(bool value) => Replan();
    partial void OnWriteZoneChanged(bool value) => Replan();
    partial void OnFileDatesChanged(bool value) => Replan();

    partial void OnReplaceOriginalChanged(bool value)
    {
        Remember();
        Replan();
    }

    /// <summary>
    /// Reads every photo's dates (pictures of a kind ExifTool writes), off the UI thread; stops when the window closes.
    /// </summary>
    private async Task ReadAsync()
    {
        foreach (var photo in _photos)
        {
            var format = FormatRegistry.Detect(photo.Path);
            photo.SkipKey = format?.Category != FormatCategory.Image ? "shift.skip_not_photo"
                : !ExifTool.WritesFile(photo.Path) ? "shift.skip_unwritable"
                : null;
            photo.Dates = null;
            photo.Fields = null;
            photo.ReadError = null;
        }
        var exifTool = _engines.Locate();
        var lacksPerl = exifTool is not null && _engines.NeedsPerl(exifTool);
        NeedsExifTool = exifTool is null || lacksPerl;
        LacksPerl = lacksPerl;
        var asked = _photos.Where(p => p.SkipKey is null).ToList();
        if (NeedsExifTool || asked.Count == 0)
        {
            Show();
            return;
        }
        IsReading = true;
        FilesRead = 0;
        Show();
        try
        {
            // Each file as it is before its dates are read: one changed after (by another job) is left alone.
            var versions = await Task.Run(() => asked.Select(p => FileVersion.Of(p.Path)).ToList(), _closing.Token);
            for (var i = 0; i < asked.Count; i++)
                asked[i].ReadAs = versions[i];
            var read = await _engines.Read(exifTool!, [.. asked.Select(p => p.Path)], new Progress<int>(n => FilesRead = n), _closing.Token);
            if (_closed)
                return;
            foreach (var photo in asked)
            {
                if (read.TryGetValue(photo.Path, out var result) && result.Fields is { } fields)
                {
                    photo.Fields = fields;
                    photo.Dates = PhotoDates.Of(fields);
                }
                else
                {
                    photo.SkipKey = "shift.skip_unreadable";
                    _log?.LogInformation("Could not read the dates of {File}: {Error}", photo.Row.Name, result.Error);
                    // The row is the file's: its name, not its folder (ExifTool's error output names the whole path).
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
                photo.SkipKey = "shift.skip_unreadable";
        }
        // The first photo at the top, those left alone after the photos.
        _photos = [.. _photos.OrderBy(p => p.Dates?.Taken is null).ThenBy(p => p.Dates?.Taken?.Clock)];
        Rows = [.. _photos.Select(p => p.Row)];
        // The first photo's time starts as it is, to change (set while still reading, so the rows are worked out once),
        // unless one was typed while the dates were read.
        if (FirstPhotoTime.Length == 0 && _photos[0].Dates?.Taken is { } first)
            FirstPhotoTime = first.Clock.ToString(ShownDate, CultureInfo.InvariantCulture);
        IsReading = false;
        Show();
    }

    /// <summary>
    /// What the settings ask for, or null while they ask for nothing that can be done (a time mistyped).
    /// </summary>
    private DateShiftSettings? Settings()
    {
        FirstPhotoError = "";
        var mode = IsZoneOnly ? DateShiftMode.ZoneOnly : IsFirstPhoto ? DateShiftMode.FirstPhoto : DateShiftMode.MoveBy;
        DateTime firstTime = default;
        if (mode == DateShiftMode.FirstPhoto
            && !DateTime.TryParseExact(WesternDigits(FirstPhotoTime.Trim()), ShownDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out firstTime))
        {
            FirstPhotoError = _loc["shift.first_invalid"];
            return null;
        }
        // Whole numbers, as the boxes show them.
        static double Whole(decimal? value) => (double)decimal.Round(value ?? 0, MidpointRounding.AwayFromZero);
        var amount = TimeSpan.FromDays(Whole(Days)) + TimeSpan.FromHours(Whole(Hours)) + TimeSpan.FromMinutes(Whole(Minutes))
                     + TimeSpan.FromSeconds(Whole(Seconds));
        return new DateShiftSettings
        {
            Mode = mode,
            Amount = SignIndex == 1 ? -amount : amount,
            FirstPhotoTime = firstTime,
            FromZone = FromZone.Offset,
            Zone = Zone.Offset,
            ShiftDates = ShiftDates,
            WriteZone = WriteZone,
            FileDates = FileDatesShown,
        };
    }

    /// <summary>
    /// <paramref name="text"/> with every script's digits (as an Arabic, Persian, Hindi, Bengali, Thai or full-width
    /// keyboard types them) as 0–9.
    /// </summary>
    internal static string WesternDigits(string text) => string.Create(text.Length, text, (chars, from) =>
    {
        for (var i = 0; i < from.Length; i++)
            chars[i] = CharUnicodeInfo.GetDecimalDigitValue(from[i]) is var digit and >= 0 ? (char)('0' + digit) : from[i];
    });

    /// <summary>
    /// The amount boxes' text: a whole number shown with 0–9, typed in any script's digits
    /// (<see cref="WesternDigits"/>). Either way round, as the box asks: text becomes a number, a number text.
    /// </summary>
    public static Avalonia.Data.Converters.IValueConverter Amount { get; } = new AmountText();

    private sealed class AmountText : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            string text => decimal.Parse(WesternDigits(text.Trim()), NumberStyles.Integer, culture),
            decimal number => number.ToString("0", culture),
            _ => null,
        };

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Convert(value, targetType, parameter, culture);
    }

    /// <summary>Works out every photo's new dates again, after a setting changed.</summary>
    private void Replan()
    {
        if (!IsReading)
            Show();
    }

    private void ReplanHow()
    {
        if ((IsMoveBy ? 1 : 0) + (IsFirstPhoto ? 1 : 0) + (IsZoneOnly ? 1 : 0) == 1)
            Replan();
    }

    /// <summary>Each row's dates and why one is left alone, the line above the list and the counts.</summary>
    private void Show()
    {
        var settings = Settings();
        var takens = _photos.Select(p => p.Dates?.Taken).ToList();
        var amount = settings is null ? TimeSpan.Zero : DateShift.AmountFor(settings, takens);
        var changes = 0;
        var left = 0;
        foreach (var photo in _photos)
        {
            var row = photo.Row;
            var plan = photo.Dates is { } dates && settings is not null ? DateShift.Plan(dates, settings, amount) : null;
            photo.Plan = plan;
            row.Now = photo.Dates?.Taken is { } taken ? Shown(taken) : "";
            row.Reason = photo.ReadError is { } error ? _loc.Format("shift.skip_unreadable_why", error)
                : photo.SkipKey is { } key ? _loc[key]
                : IsReading || NeedsExifTool ? ""
                : photo.Dates is { Taken: null } ? _loc["shift.skip_no_date"]
                : plan?.Skip == DateShiftSkip.OutOfRange ? _loc["shift.skip_out_of_range"]
                : "";
            row.After = plan?.After is { } after ? Shown(after) : "";
            row.Changes = plan?.Changes == true;
            row.Spoken = row.IsLeft ? $"{row.Name}, {row.Reason}"
                : row.Now.Length == 0 ? row.Name
                : $"{row.Name}, {_loc["shift.col_now"]} {row.Now}, {_loc["shift.col_after"]} {row.After}";
            changes += row.Changes ? 1 : 0;
            left += row.IsLeft ? 1 : 0;
        }
        ChangeCount = changes;
        Summary = IsReading || NeedsExifTool ? ""
            : left == 0 ? _loc.Format(changes == 1 ? "shift.summary_one" : "shift.summary", changes)
            : _loc.Format((changes == 1 ? "shift.summary_one_left" : "shift.summary_left") + (left == 1 ? "_one" : ""), changes, left);
        var dated = takens.Where(t => t is not null).Select(t => t!.Value.Clock).ToList();
        var count = _fileCount == 1 ? _loc["shift.files_one"] : _loc.Format("shift.files", _fileCount);
        var (min, max) = dated.Count == 0 ? default : (dated.Min(), dated.Max());
        Details = dated.Count == 0 ? count
            : min.Date == max.Date ? _loc.Format("shift.files_day", count, Day(min))
            : _loc.Format("shift.files_days", count, Day(min), Day(max));
        FirstPhotoText = DateShift.FirstOf(takens) is { } first
            ? _loc.Format("shift.first_is", _photos[first].Row.Name, Shown(takens[first]!.Value))
            : "";
    }

    /// <summary>"2026-06-14 09:33:18 UTC+09:00": the date as its clock reads, with its zone when it has one.</summary>
    private static string Shown(DateValue date) =>
        Isolated(date.Clock.ToString(ShownDate, CultureInfo.InvariantCulture) + (date.Zone is { } zone ? " " + new ShiftZone(zone).Label : ""));

    private static string Day(DateTime date) => Isolated(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>
    /// In a right-to-left UI a date is set apart as left to right, or "2026-06-14 02:31:05" would come out reordered
    /// around its digits ("02:31:05 2026-06-14", "14-06-2026"); left to right there is nothing to add. Isolated (U+2066
    /// … U+2069), not marked as LocalizationService.LeftToRight does: two dates in one line ("{1} – {2}") stay two.
    /// </summary>
    private static string Isolated(string text) =>
        CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? $"\u2066{text}\u2069" : text;

    // ───────── Clock from a photo (G3) ─────────

    private TimeSpan? _clockOffsetFromPhoto;

    partial void OnPhoneTimeChanged(string value) => PreviewClockFromPhoto();

    /// <summary>Compares the phone's time in the reference photo with the camera's date taken.</summary>
    public void PreviewClockFromPhoto()
    {
        ClockFromError = "";
        _clockOffsetFromPhoto = null;
        var photo = _photos.FirstOrDefault(p => p.Dates is not null);
        if (photo?.Fields is { } fields && DateShift.TakenOf(fields) is { } taken)
        {
            ClockPhotoTime = Shown(taken);
            if (DateTime.TryParseExact(WesternDigits(PhoneTime.Trim()), ShownDate, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var phone))
            {
                _clockOffsetFromPhoto = Geotag.OffsetFromPhoto(fields, phone);
                if (_clockOffsetFromPhoto is { } value)
                {
                    var abs = value.Duration();
                    ClockFromText = (value < TimeSpan.Zero ? "−" : "+")
                                    + $"{abs.Days * 24 + abs.Hours} h {abs.Minutes} min {abs.Seconds} s";
                }
            }
            else if (PhoneTime.Length > 0)
            {
                ClockFromError = _loc["clock.from_invalid"];
            }
        }
    }

    [RelayCommand]
    private void UseClockFromPhoto()
    {
        PreviewClockFromPhoto();
        if (_clockOffsetFromPhoto is not { } offset)
            return;
        var abs = offset.Duration();
        IsMoveBy = true;
        SignIndex = offset < TimeSpan.Zero ? 1 : 0;
        Days = (int)(abs.Days * 24 + abs.Hours) / 24;
        Hours = (int)(abs.Days * 24 + abs.Hours) % 24;
        Minutes = abs.Minutes;
        Seconds = abs.Seconds;
    }

    // ───────── Shift ─────────

    private bool CanShift() => !IsReading && !NeedsExifTool && ChangeCount > 0;

    /// <summary>
    /// Starts one conversion of the photos that change (shown in the toast), each with its own values, and closes. When
    /// it can't be started, the window stays and says so.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanShift))]
    private void Shift()
    {
        var edits = new MetadataEdits();
        var files = new List<string>();
        foreach (var photo in _photos)
        {
            if (photo.Plan is not { Changes: true } plan)
                continue;
            files.Add(photo.Path);
            edits.PerFile[Path.GetFullPath(photo.Path)] = new FileEdits
            {
                Set = plan.Set,
                FileDate = plan.FileDate,
                ReadAs = photo.ReadAs,
                ReadFields = photo.Fields is { } fields ? new FieldsRead(DateShift.Fields, fields) : null,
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
            _log?.LogError(ex, "Could not start shifting the dates");
            Error = _loc["error.conversion_failed"];
            return;
        }
        Close();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    [RelayCommand]
    private void Install() => InstallRequested?.Invoke();

    /// <summary>
    /// ExifTool may have been installed since the window opened (Install ExifTool): the dates are read with it.
    /// </summary>
    public async Task RecheckEngineAsync()
    {
        // Without Perl it is looked at once, to say so; what it said already, it doesn't say again each time.
        if (NeedsExifTool && !IsReading && !_closed && _engines.Locate() is { } exifTool && !(LacksPerl && _engines.NeedsPerl(exifTool)))
            await ReadAsync();
    }

    /// <summary>
    /// Keeps "Replace the original" in the tool, as given to this window and as saved, and writes the library.
    /// </summary>
    private void Remember()
    {
        MetadataTool.Remember(_tool, ReplaceOriginal);
        if (_store.FindPreset(_tool.Id) is not { IsShiftDatesTool: true } saved)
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
        OnPropertyChanged(nameof(ShiftText));
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(ReadingText));
        OnPropertyChanged(nameof(ZoneArrow));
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

/// <summary>A photo in the list: its date taken now and after, or why it is left as it is.</summary>
public sealed partial class ShiftDatesRowViewModel(string path) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = System.IO.Path.GetFileName(path);

    /// <summary>The row as a screen reader reads it: the photo, its date now and after, or why it is left.</summary>
    [ObservableProperty] private string _spoken = "";

    [ObservableProperty] private string _now = "";

    [ObservableProperty] private string _after = "";

    /// <summary>Why the photo is left as it is, or "".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLeft))]
    private string _reason = "";

    /// <summary>Something of it would be written.</summary>
    public bool Changes { get; set; }

    public bool IsLeft => Reason.Length > 0;
}
