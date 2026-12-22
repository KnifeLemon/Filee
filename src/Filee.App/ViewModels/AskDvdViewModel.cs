// "Choose the DVD title": the titles of a DVD-Video disc image dropped on a video, audio or subtitle preset (AskedDvd),
// the longest chosen to start with, and the audio and subtitle tracks of the title chosen, all ticked to start with. The
// title list can be typed in: a number picks that title. The tracks are read with ffprobe each time the title changes.
// For a subtitle target (SRT, TXT …) only the subtitle tracks show: each one ticked becomes its own file, read with
// OCR, and those in the preset's OCR language are ticked to start with (else the first), as without the window. For MP4,
// MOV and WebM, which can't hold pictures, the tracks ticked the same way are read as text when an OCR engine is there.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Data.Converters;
using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Engines.Media;

namespace Filee.App.ViewModels;

/// <summary>A title of the disc in the list: its number, length and chapters.</summary>
public sealed record DvdTitleChoice(int Number, string Label)
{
    public override string ToString() => Label;
}

/// <summary>An audio or subtitle track of the title chosen, ticked to keep it.</summary>
public sealed partial class DvdTrackChoice(int id, string label) : ObservableObject
{
    public int Id => id;
    public string Label => label;

    [ObservableProperty]
    private bool _keep = true;
}

public sealed partial class AskDvdViewModel : ObservableObject, IDisposable
{
    private readonly ILocalizer _loc;
    private readonly Func<int, CancellationToken, Task<DvdVideoIso.Tracks>> _readTracks;
    private CancellationTokenSource? _reading;

    /// <param name="path">The disc image, or a DVD folder's (or a disc in the drive's) VIDEO_TS.IFO.</param>
    /// <param name="titles">Its titles (DvdVideoIso.TitlesOf), at least one.</param>
    /// <param name="readTracks">The tracks of a title (DvdVideoIso.TracksAsync); a test gives its own.</param>
    /// <param name="target">The preset's target: a video keeps subtitles, and only MKV keeps a DVD's, which are pictures;
    /// a subtitle target reads them with OCR.</param>
    /// <param name="index">Which of the discs dropped together this is, from 0.</param>
    /// <param name="total">How many discs were dropped together.</param>
    /// <param name="ocrLanguages">For a subtitle target, or a video target that reads them as text, the preset's OCR
    /// languages (Tesseract codes): the tracks in one of them are ticked to start with.</param>
    /// <param name="readsAsText">An OCR engine is there: MP4, MOV and WebM take the subtitles read as text.</param>
    internal AskDvdViewModel(string path, IReadOnlyList<DvdVideoIso.Title> titles,
        Func<int, CancellationToken, Task<DvdVideoIso.Tracks>> readTracks, ILocalizer loc, string target = "mkv", int index = 0, int total = 1,
        IReadOnlyList<string>? ocrLanguages = null, bool readsAsText = false)
    {
        _loc = loc;
        ReadsSubtitles = AskedDvd.ReadsSubtitles(target);
        _ocrLanguages = ocrLanguages ?? [];
        ShowsSubtitles = ReadsSubtitles || FormatRegistry.FindById(target)?.Category == FormatCategory.Video;
        ReadsAsText = readsAsText && MediaEncoding.TextSubtitleEncoder(target) is not null;
        KeepsSubtitles = ReadsSubtitles || target == "mkv" || ReadsAsText;
        _readTracks = readTracks;
        // A DVD in the drive goes by its disc's name, not "VIDEO_TS.IFO" (#1606).
        FileName = DvdVideoFolders.DiscOf(path)?.Label ?? Path.GetFileName(path);
        Position = total > 1 ? loc.Format("pages.file_of", index + 1, total) : "";
        Titles = [.. titles.Select(t => new DvdTitleChoice(t.Number, loc.Format("dvd.title_item", t.Number, Length(t.Length), t.Chapters)))];
        var initial = DvdVideoIso.DefaultTitle(titles, path).Number;
        SummaryText = loc.Format("dvd.titles_found", titles.Count);
        _selectedTitle = Titles.First(t => t.Number == initial);
        _titleText = _selectedTitle.Label;
        _ = ReadTracksAsync(initial);
    }

    public string FileName { get; }

    /// <summary>"File 2 of 3" when several discs were dropped together; empty for one.</summary>
    public string Position { get; }
    public bool ShowsPosition => Position.Length > 0;

    /// <summary>"12 titles": under the file name.</summary>
    public string SummaryText { get; }

    public IReadOnlyList<DvdTitleChoice> Titles { get; }

    [ObservableProperty]
    private DvdTitleChoice? _selectedTitle;

    /// <summary>
    /// The text of the title box: a title's label when one is picked from the list, or what the user types. A number in
    /// it picks that title.
    /// </summary>
    [ObservableProperty]
    private string _titleText;

    /// <summary>A video or subtitle target: the subtitle column shows. An audio target has none to keep.</summary>
    public bool ShowsSubtitles { get; }

    /// <summary>A subtitle target (SRT, TXT …): the subtitle tracks ticked are read with OCR, and there is no audio.</summary>
    public bool ReadsSubtitles { get; }

    private readonly IReadOnlyList<string> _ocrLanguages;

    /// <summary>The audio column shows for a video or audio target.</summary>
    public bool ShowsAudio => !ReadsSubtitles;

    /// <summary>The subtitle card's column: the first one when it is alone (a subtitle target).</summary>
    public int SubtitleColumn => ReadsSubtitles ? 0 : 1;

    /// <summary>The subtitle card's column span: both columns when it is alone.</summary>
    public int SubtitleSpan => ReadsSubtitles ? 2 : 1;

    /// <summary>
    /// MKV: a DVD's subtitles are pictures, which the other video targets can't hold (they are left out), unless they
    /// are read as text (<see cref="ReadsAsText"/>).
    /// </summary>
    public bool KeepsSubtitles { get; }

    /// <summary>MP4, MOV, WebM with an OCR engine: the subtitles ticked are read as text, which takes longer.</summary>
    public bool ReadsAsText { get; }

    /// <summary>The audio card's column span: both columns when the subtitle card is hidden (an audio target).</summary>
    public static readonly IValueConverter SpanWhenAlone = new FuncValueConverter<bool, int>(showsSubtitles => showsSubtitles ? 1 : 2);

    /// <summary>The hint under the subtitles when the target can't keep them.</summary>
    public bool ShowsMkvHint => ShowsSubtitles && !KeepsSubtitles;

    /// <summary>The hint under the subtitles for a subtitle target: each track ticked is its own file, read with OCR.</summary>
    public bool ShowsOcrHint => ReadsSubtitles;

    /// <summary>The hint under the subtitles for MP4, MOV, WebM: read as text, slower; MKV keeps them as pictures, faster.</summary>
    public bool ShowsAsTextHint => ReadsAsText;

    public ObservableCollection<DvdTrackChoice> AudioTracks { get; } = [];
    public ObservableCollection<DvdTrackChoice> SubtitleTracks { get; } = [];

    /// <summary>The tracks of the title chosen are being read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid), nameof(ShowsNoAudio), nameof(ShowsNoSubtitles))]
    private bool _isReading;

    /// <summary>What went wrong reading the tracks, or what is typed that names no title; empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    private string _status = "";

    public bool ShowsNoAudio => !IsReading && AudioTracks.Count == 0;
    public bool ShowsNoSubtitles => !IsReading && SubtitleTracks.Count == 0;

    /// <summary>
    /// A title is chosen and its tracks are read (for a subtitle target, one of its subtitle tracks ticked): Start
    /// converts it.
    /// </summary>
    public bool IsValid => SelectedTitle is not null && !IsReading && Status.Length == 0
        && (!ReadsSubtitles || SubtitleTracks.Any(t => t.Keep));

    partial void OnSelectedTitleChanged(DvdTitleChoice? value)
    {
        if (value is null)
            return;
        if (TitleText != value.Label)
            TitleText = value.Label;
        _ = ReadTracksAsync(value.Number);
    }

    partial void OnTitleTextChanged(string value)
    {
        if (SelectedTitle is { } selected && value == selected.Label)
            return;
        // Typed: the first number is the title ("3", "Title 3", "title 3 …").
        var match = Regex.Match(value ?? "", @"\d+");
        var number = match.Success && int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
        if (Titles.FirstOrDefault(t => t.Number == number) is { } title)
        {
            Status = "";
            if (title != SelectedTitle)
                SelectedTitle = title;
        }
        else if (!string.IsNullOrWhiteSpace(value))
        {
            SelectedTitle = null;
            Status = _loc.Format("dvd.no_such_title", Titles.Max(t => t.Number));
        }
    }

    private async Task ReadTracksAsync(int title)
    {
        _reading?.Cancel();
        _reading?.Dispose();
        var reading = _reading = new CancellationTokenSource();
        IsReading = true;
        Status = "";
        AudioTracks.Clear();
        SubtitleTracks.Clear();
        try
        {
            var tracks = await _readTracks(title, reading.Token);
            if (reading.IsCancellationRequested)
                return;
            foreach (var audio in tracks.Audio)
                AudioTracks.Add(new DvdTrackChoice(audio.Id, TrackLabel(audio)));
            // Read with OCR, each track takes a while: those in the OCR language to start with, not all of them.
            var readsWithOcr = ReadsSubtitles || ReadsAsText;
            var ticked = readsWithOcr ? DvdSubtitles.Preselected([.. tracks.Subtitles.Select(s => s.Language)], _ocrLanguages) : [];
            for (var i = 0; i < tracks.Subtitles.Count; i++)
            {
                var subtitle = tracks.Subtitles[i];
                var choice = new DvdTrackChoice(subtitle.Id, TrackLabel(subtitle)) { Keep = readsWithOcr ? ticked.Contains(i) : KeepsSubtitles };
                choice.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IsValid));
                SubtitleTracks.Add(choice);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException)
        {
            if (!reading.IsCancellationRequested)
                Status = _loc["dvd.tracks_failed"];
        }
        if (!reading.IsCancellationRequested)
            IsReading = false;
    }

    /// <summary>"Français · AC-3 5.1", "English · DVD subtitles": the language by its own name, then the format.</summary>
    internal string TrackLabel(DvdVideoIso.Track track)
    {
        var language = LanguageName(track.Language) ?? _loc["dvd.unknown_language"];
        var format = track.Codec switch
        {
            "ac3" => "AC-3",
            "eac3" => "E-AC-3",
            "dts" => "DTS",
            "mp2" => "MPEG",
            "pcm_dvd" or "pcm_s16be" or "pcm_s24be" => "LPCM",
            "dvd_subtitle" => null,
            { } other => other.ToUpperInvariant(),
            null => null,
        };
        var channels = track.Channels switch
        {
            <= 0 => null,
            1 => "1.0",
            2 => "2.0",
            >= 6 => $"{track.Channels - 1}.1",
            var c => $"{c}.0",
        };
        var detail = string.Join(' ', new[] { format, channels }.Where(s => s is not null));
        return detail.Length > 0 ? $"{language} · {detail}" : language;
    }

    /// <summary>
    /// A DVD's language code (ISO 639-2, the bibliographic "fre" or the terminology "fra") as the language calls itself
    /// ("français"), first letter capitalized; null for none or one .NET doesn't know.
    /// </summary>
    internal static string? LanguageName(string? code)
    {
        if (DvdSubtitles.TerminologyCode(code) is not { } terminology)
            return null;
        code = terminology;
        var culture = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .FirstOrDefault(c => c.ThreeLetterISOLanguageName == code || c.TwoLetterISOLanguageName == code);
        if (culture is null || culture.Equals(CultureInfo.InvariantCulture))
            return code;
        var name = culture.NativeName;
        return name.Length > 0 ? char.ToUpper(name[0], culture) + name[1..] : code;
    }

    private static string Length(TimeSpan length) =>
        length.TotalHours >= 1 ? length.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : length.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>The title and the tracks kept; null when no title is chosen or its tracks aren't read yet.</summary>
    public DvdChoice? Result() => IsValid && SelectedTitle is { } title
        ? new DvdChoice(title.Number, [.. AudioTracks.Where(t => t.Keep).Select(t => t.Id)], [.. SubtitleTracks.Where(t => t.Keep).Select(t => t.Id)])
        : null;

    public void Dispose()
    {
        _reading?.Cancel();
        _reading?.Dispose();
        _reading = null;
    }
}
