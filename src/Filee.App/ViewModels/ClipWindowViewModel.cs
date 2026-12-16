// State of the "Cut a clip" window: one video at a time on a timeline of small pictures with the loudness of its
// sound, the clip between its start and end cut into pieces (ClipCutter), the playhead, the large picture of the frame
// being looked at or of the clip playing with its sound, and the conversion that writes the clip.

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Media;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>What the arrow keys move and the large picture shows: an end of the clip, or the playhead.</summary>
public enum ClipHandle
{
    Start,
    End,
    Playhead,
}

public sealed partial class ClipWindowViewModel : ObservableObject, IDisposable
{
    /// <summary>Pictures on the timeline.</summary>
    public const int ThumbnailCount = 16;

    /// <summary>Steps of the sound's loudness drawn on the timeline.</summary>
    public const int LoudnessSteps = 480;

    /// <summary>Pictures of the clip's own stretch of the video, for the sequence.</summary>
    public const int DetailCount = 14;

    /// <summary>Steps of the loudness of the clip's own stretch (A1) and of the music (A2).</summary>
    public const int DetailLoudnessSteps = 400;

    /// <summary>How long the clip's ends rest before the sequence's pictures of it are taken again.</summary>
    private static readonly TimeSpan DetailDelay = TimeSpan.FromMilliseconds(350);

    /// <summary>Height of a timeline picture (twice its size on screen, for high-DPI displays).</summary>
    private const int ThumbnailHeight = 96;

    /// <summary>Height of the large picture of the frame looked at.</summary>
    private const int PreviewHeight = 720;

    /// <summary>Height of the pictures while the clip plays (smaller: they come 25 times a second).</summary>
    private const int PlayHeight = 360;

    /// <summary>FFmpeg runs at the same time while the timeline fills: one per picture would starve the window.</summary>
    private const int ParallelThumbnails = 3;

    /// <summary>How long a fade lasts when switched on.</summary>
    public const double FadeSeconds = 1;

    /// <summary>How long a short message (silences removed, nothing to cut) stays.</summary>
    private static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(4);

    /// <summary>How long a handle rests before its exact frame is taken (the nearest timeline picture shows meanwhile).</summary>
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(90);

    /// <summary>The clip a video starts with: its first this many seconds, or all of a shorter one.</summary>
    public const double FirstClipLength = 30;

    /// <summary>The quick lengths, in seconds from the start handle.</summary>
    public static IReadOnlyList<double> QuickLengths { get; } = [15, 30, 60];

    private readonly IReadOnlyList<string> _files;
    private readonly Preset _tool;
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly IVideoFrameSource _frames;
    private readonly Func<string, string> _targetFor;
    private readonly Action<string, Preset> _export;
    private readonly ILogger? _log;
    private readonly string _workFolder;
    private readonly bool _ringtone;

    /// <summary>
    /// Where "Mark this frame" puts the frames it takes, and Annotate, which opens them (the frame and a note about
    /// it); null: no marking.
    /// </summary>
    private readonly MarkedFrames? _marks;
    private readonly Action<string, string?>? _annotate;
    private readonly Action<IReadOnlyList<string>, Preset>? _exportFrames;

    /// <summary>
    /// Cancelled when the window closes, unless it closed after the last video (F, then Enter): a frame being taken
    /// still opens after Save or Skip moves on, and after the last one.
    /// </summary>
    private readonly CancellationTokenSource _markCts = new();

    /// <summary>The window closed after the last video, which keeps a frame being taken.</summary>
    private bool _keepsMarking;

    private CancellationTokenSource _fileCts = new();
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _playCts;
    private CancellationTokenSource? _detailCts;
    private ClipEdit? _edit;
    private (double Start, double End) _detailWanted;
    private int _detailNumber;
    private int _trimIndex = -1;
    private bool _trimEnd;
    private ClipCutter? _cutter;
    private VideoSummary? _video;
    private Bitmap? _ownPreview;   // a frame taken for the large picture (not a timeline one), disposed with it
    private readonly WriteableBitmap?[] _playFrames = new WriteableBitmap?[2]; // what plays, written in turn
    private readonly Lock _playFramesLock = new();
    private int _playFrame;
    private int _previewNumber;
    private bool _syncing;
    private bool _closed;

    [ObservableProperty] private int _currentIndex;
    [ObservableProperty] private string _currentFileName = "";
    [ObservableProperty] private string _counterText = "";
    [ObservableProperty] private bool _hasMultipleFiles;
    [ObservableProperty] private string _saveText = "";

    /// <summary>Reading the video (its length): the timeline and the buttons wait.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(MarkFrameCommand))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    [NotifyPropertyChangedFor(nameof(Can15))]
    [NotifyPropertyChangedFor(nameof(Can30))]
    [NotifyPropertyChangedFor(nameof(Can60))]
    private double _duration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartText))]
    [NotifyPropertyChangedFor(nameof(PreviewTime))]
    [NotifyPropertyChangedFor(nameof(PreviewLabel))]
    [NotifyPropertyChangedFor(nameof(FrameTimeText))]
    private double _start;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndText))]
    [NotifyPropertyChangedFor(nameof(PreviewTime))]
    [NotifyPropertyChangedFor(nameof(PreviewLabel))]
    [NotifyPropertyChangedFor(nameof(FrameTimeText))]
    private double _end;

    /// <summary>How long the clip plays (its pieces at their speeds, without those cut out).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LengthText))]
    private double _length;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStartActive))]
    [NotifyPropertyChangedFor(nameof(IsEndActive))]
    [NotifyPropertyChangedFor(nameof(PreviewTime))]
    [NotifyPropertyChangedFor(nameof(PreviewLabel))]
    [NotifyPropertyChangedFor(nameof(FrameTimeText))]
    [NotifyPropertyChangedFor(nameof(IsMarkerFrame))]
    private ClipHandle _activeHandle;

    /// <summary>Where the playhead stands in the video: where the blade cuts and playing starts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayheadText))]
    [NotifyPropertyChangedFor(nameof(PreviewTime))]
    [NotifyPropertyChangedFor(nameof(PreviewLabel))]
    [NotifyPropertyChangedFor(nameof(FrameTimeText))]
    private double _playhead;

    /// <summary>The pieces between the start and the end (a copy, new after each change).</summary>
    [ObservableProperty] private IReadOnlyList<ClipPiece> _pieces = [];

    /// <summary>The piece the volume, speed and Delete apply to, or -1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteText))]
    private int _selectedIndex = -1;

    /// <summary>Every selected piece (in order), with <see cref="SelectedIndex"/> the one clicked last; empty: none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteText))]
    [NotifyPropertyChangedFor(nameof(SelectionText))]
    private IReadOnlyList<int> _selectedIndices = [];

    /// <summary>Playing is about to start (FFmpeg seeks and starts): the window says so until the first picture.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isBuffering;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isAddingMusic;

    /// <summary>The track selected in the sequence: a piece's pictures, its sound, or the music.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteText))]
    [NotifyPropertyChangedFor(nameof(IsMusicSelected))]
    private ClipLane _selectedLane;

    /// <summary>The playhead in the sequence: seconds into the clip as it plays.</summary>
    [ObservableProperty] private double _sequencePlayhead;

    /// <summary>The music under the clip (a copy), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMusic))]
    [NotifyPropertyChangedFor(nameof(LoopMusic))]
    private ClipMusic? _music;

    /// <summary>The loudness of the music playlist, for A2.</summary>
    [ObservableProperty] private IReadOnlyList<float> _musicLoudness = [];

    /// <summary>The songs on A2 in the order they play (#1432), for the music list card.</summary>
    public ObservableCollection<ClipMusicItem> MusicSongs { get; } = [];

    /// <summary>How many songs are on A2.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMultipleMusicSongs))]
    [NotifyPropertyChangedFor(nameof(MusicSpoken))]
    private int _musicCount;

    /// <summary>The music list card is open.</summary>
    [ObservableProperty] private bool _isMusicListOpen;

    /// <summary>Per-song loudness cached by path so reordering or removing a song updates A2 at once.</summary>
    private readonly Dictionary<string, float[]> _songLoudness = new(Filee.Core.Platform.FileSystemPaths.Comparer);

    /// <summary>The loudness of the clip's stretch of the video (<see cref="DetailStart"/> to <see cref="DetailEnd"/>), for A1.</summary>
    [ObservableProperty] private IReadOnlyList<float> _detailLoudness = [];

    /// <summary>The stretch of the video <see cref="DetailThumbnails"/> and <see cref="DetailLoudness"/> show.</summary>
    [ObservableProperty] private double _detailStart;

    [ObservableProperty] private double _detailEnd;

    /// <summary>The file has a picture; a sound alone shows its waveform in place of the pictures.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSoundOnly))]
    [NotifyPropertyChangedFor(nameof(TimelineHeight))]
    [NotifyPropertyChangedFor(nameof(ShowsMarkFrame))]
    [NotifyPropertyChangedFor(nameof(FrameTimeText))]
    [NotifyPropertyChangedFor(nameof(IsMarkerFrame))]
    [NotifyPropertyChangedFor(nameof(PreviewLabel))]
    [NotifyCanExecuteChangedFor(nameof(MarkFrameCommand))]
    private bool _hasPicture = true;

    /// <summary>The loudness of the sound over the video (0 to 1), empty until read or without sound.</summary>
    [ObservableProperty] private IReadOnlyList<float> _loudness = [];

    /// <summary>The large picture: the frame looked at, or the clip playing.</summary>
    [ObservableProperty] private Bitmap? _preview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayToolTip))]
    private bool _isPlaying;

    /// <summary>
    /// The magnet: a piece cut out closes up (else its time stays as a pause), and handles and the playhead snap to
    /// cuts and to each other.
    /// </summary>
    [ObservableProperty] private bool _isMagnet = true;

    /// <summary>The timeline shows the clip and a little around it instead of the whole video (Z).</summary>
    [ObservableProperty] private bool _isZoomed;

    /// <summary>The stretch of the video the timeline shows (all of it unless zoomed).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ViewStartText))]
    private double _viewStart;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ViewEndText))]
    private double _viewEnd;

    /// <summary>Copy the streams (fast, cut at key frames) rather than encode the clip. Remembered in the tool.</summary>
    [ObservableProperty] private bool _isFast = true;

    /// <summary>True when the clip can be copied: one stretch as recorded, no fades.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FastToolTip))]
    private bool _canFast = true;

    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _hasGaps;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isFindingSilence;

    /// <summary>"Mark this frame" is taking the frame at full size.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(MarkFrameCommand))]
    private bool _isMarkingFrame;

    /// <summary>A short note after an action (silences removed, nowhere to cut), shown for a moment.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusNotice))]
    private string _statusNotice = "";

    /// <summary>Every file is done and some could not be opened: the window stays on <see cref="Problems"/> until closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(MarkFrameCommand))]
    private bool _isFinished;

    [ObservableProperty] private string _summary = "";

    /// <summary>The timeline's pictures, in order; null until taken (or when FFmpeg found none).</summary>
    public ObservableCollection<Bitmap?> Thumbnails { get; } = [];

    /// <summary>Pictures of the clip's stretch of the video, for V1 (new ones once its ends rest).</summary>
    [ObservableProperty] private IReadOnlyList<Bitmap?> _detailThumbnails = [];

    /// <summary>"file: reason" for each file that could not be opened.</summary>
    public ObservableCollection<string> Problems { get; } = [];

    /// <summary>The speeds a piece can play at.</summary>
    public IReadOnlyList<Choice<double>> Speeds { get; } =
        ClipPart.Speeds.Select(s => new Choice<double>(s, s.ToString("0.##", CultureInfo.CurrentCulture) + "×")).ToList();

    public bool HasStatusNotice => !string.IsNullOrWhiteSpace(StatusNotice);
    public bool HasMusic => Music is not null;
    public bool HasMultipleMusicSongs => MusicCount > 1;

    /// <summary>What a screen reader says for the Music button ("Music", or "Music: 3" with several songs).</summary>
    public string MusicSpoken => MusicCount > 1 ? _loc.Format("clip.music_spoken", MusicCount) : _loc["clip.music"];

    /// <summary>The patterns the music picker shows: every audio format (<see cref="MergeOrderViewModel.MusicPatterns"/>) plus common videos.</summary>
    public static IReadOnlyList<string> MusicPatterns { get; } =
        [.. MergeOrderViewModel.MusicPatterns.Concat(["*.mp4", "*.mkv", "*.mov", "*.webm"]).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>What the window is busy with ("Preparing…" before the clip plays), or empty.</summary>
    /// <summary>The music picker's title and the name of the files it lists.</summary>
    public string MusicPickerTitle => _loc["clip.music_pick"];

    public string MusicFilesName => _loc["clip.music_files"];

    public string BusyText => IsBuffering ? _loc["clip.preparing"]
        : IsFindingSilence ? _loc["clip.finding_silence"]
        : IsAddingMusic ? _loc["clip.loading_music"]
        : IsMarkingFrame ? _loc["clip.marking_frame"]
        : "";

    public bool IsBusy => IsBuffering || IsFindingSilence || IsAddingMusic || IsMarkingFrame;

    /// <summary>"3 pieces selected" when several are, else empty.</summary>
    public string SelectionText => SelectedIndices.Count > 1 ? _loc.Format("clip.selected_count", SelectedIndices.Count) : "";

    /// <summary>The pieces the piece actions apply to: the selection, or the current piece.</summary>
    public IReadOnlyList<int> Targets =>
        SelectedIndices.Count > 0 ? SelectedIndices.Where(i => i < Pieces.Count).ToList()
        : CurrentPiece >= 0 ? [CurrentPiece] : [];
    public bool IsMusicSelected => SelectedLane == ClipLane.Music && HasMusic;
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public bool IsEditing => !IsFinished;
    public bool CanEdit => !IsFinished && !IsLoading;
    public bool IsStartActive => ActiveHandle == ClipHandle.Start;
    public bool IsEndActive => ActiveHandle == ClipHandle.End;
    public string StartText => ClipRange.Display(Start);
    public string EndText => ClipRange.Display(End);
    public string LengthText => ClipRange.Display(Length);
    public string DurationText => ClipRange.Display(Duration);
    public string PlayheadText => ClipRange.Display(Playhead);

    /// <summary>
    /// The time beside Play: the time of the frame in the large picture, so of the frame "Mark this frame" takes: the
    /// start's, or the clip's last frame for the end, while that handle is chosen (<see cref="IsMarkerFrame"/>), else
    /// the playhead's; a sound, with no picture, always the playhead's.
    /// </summary>
    public string FrameTimeText => IsMarkerFrame ? ClipRange.Display(PreviewTime) : PlayheadText;

    /// <summary>
    /// The picture shows the start's or the end's frame: the time beside Play is tinted as that field is.
    /// </summary>
    public bool IsMarkerFrame => HasPicture && ActiveHandle is ClipHandle.Start or ClipHandle.End;

    /// <summary>"Mark this frame" under the picture: a video's frames, with Annotate to open them in.</summary>
    public bool ShowsMarkFrame => HasPicture && _marks is not null && _annotate is not null && !_ringtone;
    public string ViewStartText => ClipRange.Display(ViewStart);
    public string ViewEndText => ClipRange.Display(ViewEnd);
    public bool Can15 => Duration > QuickLengths[0];
    public bool Can30 => Duration > QuickLengths[1];
    public bool Can60 => Duration > LongLength;

    /// <summary>The longest quick length: 60 s for a clip, the 40 s an iPhone takes for a ringtone.</summary>
    public double LongLength => _ringtone ? MediaOptions.MaxRingtoneLength : QuickLengths[2];

    public string LongLengthParameter => LongLength.ToString(CultureInfo.InvariantCulture);

    /// <summary>Taller for a sound: the timeline is its waveform.</summary>
    public double TimelineHeight => HasPicture ? 58 : 110;

    /// <summary>The window picks the part of a sound that becomes an iPhone ringtone: no editing, only the part.</summary>
    public bool IsRingtone => _ringtone;

    /// <summary>The whole editor (pieces, volume, speed, music, fades) is shown: not when only a ringtone's part is chosen.</summary>
    public bool ShowsEditor => !_ringtone;

    /// <summary>The window shows a waveform in place of the pictures.</summary>
    public bool IsSoundOnly => !HasPicture;

    /// <summary>"At most 40 seconds", under the ringtone's part.</summary>
    public string RingtoneLimitText => _loc.Format("clip.ringtone_limit", (int)MediaOptions.MaxRingtoneLength);
    public string PlayToolTip => _loc[IsPlaying ? "clip.pause" : "clip.play"];
    public string FastToolTip => _loc[CanFast ? "clip.fast_hint" : "clip.fast_needs_encode"];

    /// <summary>The piece the piece controls apply to: the selected one, else the one at the playhead, else the first.</summary>
    public int CurrentPiece =>
        SelectedIndex >= 0 && SelectedIndex < Pieces.Count ? SelectedIndex
        : _cutter?.IndexAt(Playhead) is >= 0 and var at ? at
        : Pieces.Count > 0 ? 0 : -1;

    /// <summary>What Delete does to the selection: cut a piece out, close its gap, put it back, mute its sound, take the music away.</summary>
    public string DeleteText => SelectedIndices.Count > 1 && !IsMusicSelected
        ? $"{_loc[DeleteKey()]} ({SelectedIndices.Count})"
        : _loc[DeleteKey()];

    private string DeleteKey()
    {
        if (IsMusicSelected)
            return "clip.remove_music";
        if (CurrentPiece < 0 || CurrentPiece >= Pieces.Count)
            return "clip.delete";
        var piece = Pieces[CurrentPiece];
        if (piece.State == ClipPieceState.Blank)
            return "clip.close_gap";
        if (piece.State == ClipPieceState.Removed)
            return "clip.restore";
        if (SelectedLane == ClipLane.Audio)
            return piece.Muted ? "clip.unmute" : "clip.mute";
        return "clip.delete";
    }

    /// <summary>The volume slider: the music's when it is selected, else the current piece's (0 to 2, 200 %).</summary>
    public double SelectedVolume
    {
        get => IsMusicSelected ? Music!.Volume : CurrentPiece >= 0 ? Pieces[CurrentPiece].Volume : 1;
        set
        {
            if (_syncing || _cutter is null)
                return;
            StopPlaying();
            if (IsMusicSelected)
                _cutter.SetMusicVolume(value);
            else
            {
                var targets = Targets;
                _cutter.Batch(() =>
                {
                    foreach (var index in targets)
                        _cutter.SetVolume(index, value);
                }, join: "volume " + string.Join(",", targets));
            }
        }
    }

    /// <summary>The current piece's own sound is muted (its picture plays).</summary>
    public bool IsCurrentMuted
    {
        get => CurrentPiece >= 0 && CurrentPiece < Pieces.Count && Pieces[CurrentPiece].Muted;
        set
        {
            if (_syncing || _cutter is null || CurrentPiece < 0)
                return;
            StopPlaying();
            var targets = Targets;
            _cutter.Batch(() =>
            {
                foreach (var index in targets)
                    _cutter.SetMuted(index, value);
            });
        }
    }

    public string VolumeText => $"{Math.Round(SelectedVolume * 100).ToString(CultureInfo.CurrentCulture)} %";

    /// <summary>The current piece's speed.</summary>
    public Choice<double>? SelectedSpeed
    {
        get
        {
            var speed = CurrentPiece >= 0 ? Pieces[CurrentPiece].Speed : 1;
            return Speeds.MinBy(s => Math.Abs(s.Value - speed));
        }
        set
        {
            if (_syncing || _cutter is null || CurrentPiece < 0 || value is null)
                return;
            StopPlaying();
            var targets = Targets;
            _cutter.Batch(() =>
            {
                foreach (var index in targets)
                    _cutter.SetSpeed(index, value.Value);
            });
        }
    }

    /// <summary>The clip fades in from black and silence.</summary>
    public bool HasFadeIn
    {
        get => _cutter?.FadeIn > 0;
        set
        {
            if (_syncing || _cutter is null)
                return;
            StopPlaying();
            _cutter.FadeIn = value ? FadeSeconds : 0;
        }
    }

    /// <summary>The clip fades out to black and silence.</summary>
    public bool HasFadeOut
    {
        get => _cutter?.FadeOut > 0;
        set
        {
            if (_syncing || _cutter is null)
                return;
            StopPlaying();
            _cutter.FadeOut = value ? FadeSeconds : 0;
        }
    }

    /// <summary>
    /// The time of the frame in the large picture: the start, the clip's last frame for the end (the end itself is just
    /// after it), or the playhead; never past the video's last frame.
    /// </summary>
    public double PreviewTime
    {
        get
        {
            var frame = _video?.FrameLength ?? 1 / 30.0;
            var time = ActiveHandle switch
            {
                ClipHandle.Start => Start,
                ClipHandle.End => Math.Max(Start, End - frame),
                _ => Playhead,
            };
            return Math.Clamp(time, 0, _video?.LastFrameTime ?? Math.Max(0, Duration));
        }
    }

    /// <summary>
    /// "Start 0:12.4": which frame the large picture shows, what a screen reader says for the time beside Play.
    /// </summary>
    public string PreviewLabel => IsMarkerFrame
        ? $"{_loc[ActiveHandle == ClipHandle.Start ? "clip.start" : "clip.end"]} {FrameTimeText}"
        : $"{_loc["clip.playhead"]} {PlayheadText}";

    /// <summary>"15 s", "30 s", "60 s" on the quick length buttons.</summary>
    public string Length15Text => _loc.Format("clip.seconds", QuickLengths[0]);
    public string Length30Text => _loc.Format("clip.seconds", QuickLengths[1]);
    public string Length60Text => _loc.Format("clip.seconds", LongLength);

    public event Action? CloseRequested;

    /// <summary>A song was moved in the A2 playlist: its new index and whether it moved up.</summary>
    public event Action<int, bool>? MusicSongMoved;

    /// <summary>A song was removed from the A2 playlist at its former index while songs remain.</summary>
    public event Action<int>? MusicSongRemoved;

    /// <param name="files">The videos, one after the other.</param>
    /// <param name="tool">The "Cut a clip" preset: name, output rule and the media options of an encoded clip.</param>
    /// <param name="frames">Length, pictures, sound and playing of a video (FFmpeg).</param>
    /// <param name="targetFor">The format a clip of the file at a path is written in.</param>
    /// <param name="export">Starts the conversion that writes a clip (the file, the conversion's preset).</param>
    /// <param name="ringtone">
    /// <paramref name="tool"/> is a ringtone preset (<see cref="AskedRingtone"/>) and the window only picks the part of each sound.
    /// </param>
    /// <param name="marks">Where "Mark this frame" writes its frames; used with <paramref name="annotate"/>.</param>
    /// <param name="annotate">
    /// Opens a frame "Mark this frame" took in Annotate, with a note about it; null: the window offers no marking.
    /// </param>
    /// <param name="exportFrames">
    /// Starts the export of the marked frames (their copies in time order, the export's preset).
    /// </param>
    public ClipWindowViewModel(IReadOnlyList<string> files, Preset tool, ILocalizer loc, UserDataStore store, IVideoFrameSource frames,
        Func<string, string> targetFor, Action<string, Preset> export, ILogger? log = null, bool ringtone = false,
        MarkedFrames? marks = null, Action<string, string?>? annotate = null, Action<IReadOnlyList<string>, Preset>? exportFrames = null)
    {
        _ringtone = ringtone;
        _marks = marks;
        _annotate = annotate;
        _exportFrames = exportFrames;
        if (marks is not null)
            marks.CopiesChanged += OnCopiesChanged;
        _files = files;
        _tool = tool;
        _loc = loc;
        _store = store;
        _frames = frames;
        _targetFor = targetFor;
        _export = export;
        _log = log;
        _isFast = !tool.Media.ExactCut;
        _hasMultipleFiles = files.Count > 1;
        // Named like a job's work folder, so the sweep after a crash (JobQueue.DeleteStaleWorkFolders) takes it too.
        _workFolder = Path.Combine(Filee.Core.Conversion.JobQueue.DefaultWorkRoot, Guid.NewGuid().ToString("N")[..10]);
        loc.LanguageChanged += OnLanguageChanged;
        _ = LoadFileAsync(0);
    }

    /// <summary>Opens file <paramref name="index"/>: its length, the first clip, and the timeline filling in.</summary>
    public async Task LoadFileAsync(int index)
    {
        if (_closed)
            return;
        StopPlaying();
        if (index < 0 || index >= _files.Count)
        {
            Finish();
            return;
        }

        await _fileCts.CancelAsync();
        _fileCts.Dispose();
        _fileCts = new CancellationTokenSource();
        var ct = _fileCts.Token;
        _previewCts?.Cancel();

        IsLoading = true;
        CurrentIndex = index;
        var path = _files[index];
        CurrentFileName = Path.GetFileName(path);
        CounterText = _loc.Format("crop.page_counter", index + 1, _files.Count);
        SaveText = _loc[index < _files.Count - 1 ? "clip.save_next" : "clip.save"];
        ClearPictures();
        UseCutter(null);
        // The last video's list, ticks and export go at once, not when the next one has been read.
        _trayCts?.Cancel();
        ShowMarkedFrames([]);
        Loudness = [];
        _songLoudness.Clear();
        MusicLoudness = [];
        IsMusicListOpen = false;
        _detailWanted = default;
        var oldDetail = DetailThumbnails;
        DetailThumbnails = [];
        DetailLoudness = [];
        foreach (var picture in oldDetail)
            picture?.Dispose();

        VideoSummary video;
        try
        {
            Directory.CreateDirectory(_workFolder);
            video = await _frames.ProbeAsync(path, ct);
            if (video.Duration <= 0)
                throw new InvalidDataException("The file doesn't say how long it is.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not open {File} to cut a clip", path);
            if (_closed || ct.IsCancellationRequested)
                return;
            AddProblem(path, ex is InvalidDataException ? "error.unsupported_source" : "error.conversion_failed");
            await LoadFileAsync(index + 1);
            return;
        }
        if (ct.IsCancellationRequested)
            return;

        _video = video;
        HasPicture = video.HasPicture;
        _ = ReloadMarkedFramesAsync();
        Duration = video.Duration;
        ViewEnd = video.Duration;
        SelectedLane = ClipLane.Video;
        SelectedIndices = [];
        var first = _ringtone ? Math.Clamp(_tool.Media.RingtoneLength, MediaOptions.MinRingtoneLength, MediaOptions.MaxRingtoneLength) : FirstClipLength;
        // In ringtone mode the first part starts where the preset's own part does.
        var from = _ringtone ? Math.Clamp(_tool.Media.RingtoneStart, 0, Math.Max(0, video.Duration - first)) : 0;
        UseCutter(new ClipCutter(video.Duration, new ClipRange(from, Math.Min(video.Duration, from + first))));
        ActiveHandle = ClipHandle.Start;
        Playhead = 0;
        SelectedIndex = -1;
        IsLoading = false;
        SchedulePreview(immediately: true);
        _ = ReadLoudnessAsync(path, video.Duration, ct);
        // A sound has no pictures to take: its waveform is the timeline.
        if (video.HasPicture)
            await FillTimelineAsync(path, video.Duration, ct);
    }

    /// <summary>Takes the timeline's pictures, a few at a time, each shown as soon as it is there.</summary>
    private async Task FillTimelineAsync(string path, double duration, CancellationToken ct)
    {
        var folder = Path.Combine(_workFolder, CurrentIndex.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        using var gate = new SemaphoreSlim(ParallelThumbnails);
        var tasks = Enumerable.Range(0, ThumbnailCount).Select(async i =>
        {
            await gate.WaitAsync(ct);
            string? file = null;
            try
            {
                var output = Path.Combine(folder, $"thumb_{i:00}.jpg");
                if (await _frames.WriteFrameAsync(path, VideoFrames.ThumbnailTime(i, ThumbnailCount, duration), output, ThumbnailHeight, ct))
                    file = output;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                _log?.LogDebug(ex, "No timeline picture {Index} of {File}", i, path);
            }
            finally
            {
                gate.Release();
            }
            if (file is null || ct.IsCancellationRequested || _closed)
                return;
            var bitmap = Load(file);
            if (bitmap is null)
                return;
            if (ct.IsCancellationRequested || _closed || i >= Thumbnails.Count)
            {
                bitmap.Dispose();
                return;
            }
            Thumbnails[i] = bitmap;
            // The large picture shows the nearest timeline picture until its own frame is there.
            if (Preview is null)
                Preview = bitmap;
        }).ToList();
        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            // Another file opened, or the window closed.
        }
    }

    private async Task ReadLoudnessAsync(string path, double duration, CancellationToken ct)
    {
        try
        {
            var loudness = await _frames.ReadLoudnessAsync(path, 0, duration, LoudnessSteps, _workFolder, ct);
            if (!ct.IsCancellationRequested && !_closed)
                Loudness = loudness;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogDebug(ex, "No loudness of {File}", path);
        }
    }

    // ───────────────────────── The clip and its pieces ─────────────────────────

    private void UseCutter(ClipCutter? cutter)
    {
        if (_cutter is not null)
            _cutter.Changed -= Sync;
        _cutter = cutter;
        if (cutter is not null)
            cutter.Changed += Sync;
        Sync();
    }

    /// <summary>Everything shown of the clip, after a change.</summary>
    private void Sync()
    {
        _syncing = true;
        try
        {
            var cutter = _cutter;
            _edit = cutter?.ToEdit();
            Pieces = cutter?.Pieces.ToList() ?? [];
            Music = cutter?.Music;
            RefreshMusicSongs();
            if (!HasMusic)
                IsMusicListOpen = false;
            MusicLoudness = CombineMusicLoudness(Music, _songLoudness);
            Start = cutter?.Start ?? 0;
            End = cutter?.End ?? 0;
            Length = cutter?.Length ?? 0;
            CanUndo = cutter?.CanUndo == true;
            CanRedo = cutter?.CanRedo == true;
            HasGaps = cutter?.HasGaps == true;
            CanFast = cutter is null || _edit!.IsPlainCut;
            FitView(refit: false);
            SequencePlayhead = _edit?.ClipTimeAt(Playhead) ?? 0;
            SequenceMarkedTimes = InClip(MarkedTimes);
            if (cutter is not null && (cutter.Start, cutter.End) != _detailWanted)
                ScheduleDetail();
            if (SelectedIndex >= Pieces.Count)
                SelectedIndex = Pieces.Count - 1;
            if (SelectedIndices.Any(i => i >= Pieces.Count))
                SelectedIndices = SelectedIndices.Where(i => i < Pieces.Count).ToList();
            OnPropertyChanged(nameof(SelectedVolume));
            OnPropertyChanged(nameof(VolumeText));
            OnPropertyChanged(nameof(SelectedSpeed));
            OnPropertyChanged(nameof(HasFadeIn));
            OnPropertyChanged(nameof(HasFadeOut));
            OnPropertyChanged(nameof(DeleteText));
            OnPropertyChanged(nameof(CurrentPiece));
            OnPropertyChanged(nameof(IsCurrentMuted));
            OnPropertyChanged(nameof(IsMusicSelected));
        }
        finally
        {
            _syncing = false;
        }
    }

    partial void OnIsZoomedChanged(bool value) => FitView(refit: true);

    /// <summary>The zoom button (Z): the clip close up, or the whole video.</summary>
    [RelayCommand]
    public void ToggleZoom() => IsZoomed = !IsZoomed;

    /// <summary>
    /// The timeline's view: the whole video, or zoomed the clip with a little room around it. Zoomed, it is fitted
    /// again only when the clip no longer fits (<paramref name="refit"/>: always), so a handle dragged to the view's
    /// edge doesn't move the view under the pointer.
    /// </summary>
    private void FitView(bool refit)
    {
        if (!IsZoomed || _cutter is null || Duration <= 0)
        {
            ViewStart = 0;
            ViewEnd = Duration;
            return;
        }
        var start = _cutter.Start;
        var end = _cutter.End;
        if (!refit && start >= ViewStart - 1e-9 && end <= ViewEnd + 1e-9 && ViewEnd > ViewStart)
            return;
        var room = Math.Max((end - start) * 0.15, 1);
        ViewStart = Math.Max(0, start - room);
        ViewEnd = Math.Min(Duration, end + room);
    }

    partial void OnSelectedIndexChanged(int value) => RefreshPieceControls();
    partial void OnPlayheadChanged(double value)
    {
        SequencePlayhead = _edit?.ClipTimeAt(value) ?? 0;
        if (SelectedIndex < 0)
            RefreshPieceControls();
    }

    partial void OnSelectedLaneChanged(ClipLane value) => RefreshPieceControls();

    private void RefreshPieceControls()
    {
        _syncing = true;
        try
        {
            OnPropertyChanged(nameof(CurrentPiece));
            OnPropertyChanged(nameof(SelectedVolume));
            OnPropertyChanged(nameof(VolumeText));
            OnPropertyChanged(nameof(SelectedSpeed));
            OnPropertyChanged(nameof(DeleteText));
            OnPropertyChanged(nameof(IsCurrentMuted));
            OnPropertyChanged(nameof(Targets));
        }
        finally
        {
            _syncing = false;
        }
    }

    // ───────────────────────── The sequence ─────────────────────────

    /// <summary>A piece (or the music) clicked in the sequence: it is what the volume, speed and Delete apply to.</summary>
    public void SelectPiece(int index, ClipLane lane) => SelectPiece(index, lane, ClipSelect.Only);

    /// <summary>
    /// A piece clicked: <see cref="ClipSelect.Only"/> selects it alone, <see cref="ClipSelect.Toggle"/> (Ctrl) adds it
    /// to the selection or takes it out, <see cref="ClipSelect.Range"/> (Shift) selects every piece from the last one
    /// clicked to it.
    /// </summary>
    public void SelectPiece(int index, ClipLane lane, ClipSelect mode)
    {
        if (!CanEdit)
            return;
        SelectedLane = lane;
        if (lane == ClipLane.Music || index < 0 || index >= Pieces.Count)
        {
            SelectedIndices = [];
            RefreshPieceControls();
            return;
        }
        var anchor = SelectedIndex >= 0 && SelectedIndex < Pieces.Count ? SelectedIndex : index;
        SelectedIndices = mode switch
        {
            ClipSelect.Toggle => SelectedIndices.Contains(index)
                ? SelectedIndices.Where(i => i != index).ToList()
                : [.. SelectedIndices.Append(index).Order()],
            ClipSelect.Range => Enumerable.Range(Math.Min(anchor, index), Math.Abs(anchor - index) + 1)
                .Where(i => Pieces[i].State != ClipPieceState.Removed).ToList(),
            _ => [index],
        };
        if (mode != ClipSelect.Range)
            SelectedIndex = SelectedIndices.Contains(index) ? index : SelectedIndices.LastOrDefault(-1);
        RefreshPieceControls();
    }

    /// <summary>
    /// The pieces a drag across the sequence covered, from <paramref name="from"/> to <paramref name="to"/> seconds
    /// into the clip, selected (added to the selection with <paramref name="add"/>, Ctrl).
    /// </summary>
    public void SelectAcross(double from, double to, ClipLane lane, bool add = false)
    {
        if (!CanEdit || lane == ClipLane.Music)
            return;
        var (low, high) = (Math.Min(from, to), Math.Max(from, to));
        var covered = new List<int>();
        var at = 0.0;
        for (var i = 0; i < Pieces.Count; i++)
        {
            var length = Pieces[i].Length;
            if (length > 0 && at < high && at + length > low)
                covered.Add(i);
            at += length;
        }
        SelectedLane = lane;
        SelectedIndices = add ? [.. SelectedIndices.Union(covered).Order()] : covered;
        if (covered.Count > 0)
            SelectedIndex = covered[^1];
        RefreshPieceControls();
    }

    /// <summary>Ctrl+A: every piece of the clip (gaps too) selected.</summary>
    [RelayCommand]
    public void SelectAll()
    {
        if (!CanEdit)
            return;
        SelectedLane = ClipLane.Video;
        SelectedIndices = Enumerable.Range(0, Pieces.Count).Where(i => Pieces[i].State != ClipPieceState.Removed).ToList();
        RefreshPieceControls();
    }

    /// <summary>Back to the one piece clicked last (Esc with several selected). False when there were not several.</summary>
    public bool CollapseSelection()
    {
        if (SelectedIndices.Count <= 1)
            return false;
        SelectedIndices = SelectedIndex >= 0 ? [SelectedIndex] : [];
        RefreshPieceControls();
        return true;
    }

    /// <summary>The playhead put in the sequence, <paramref name="seconds"/> into the clip as it plays.</summary>
    public void MoveSequencePlayhead(double seconds)
    {
        if (!CanEdit || _edit is null || !double.IsFinite(seconds))
            return;
        MovePlayhead(_edit.SourceTimeAt(Math.Clamp(seconds, 0, _edit.Length)));
    }

    /// <summary>An edge of piece <paramref name="index"/> starts to be dragged (its end, or its start).</summary>
    public void BeginTrim(int index, bool end)
    {
        StopPlaying();
        _trimIndex = index;
        _trimEnd = end;
    }

    /// <summary>
    /// The dragged edge is at <paramref name="seconds"/> of the video: outwards it takes back what was cut next to the
    /// piece, inwards it cuts that much out. The large picture shows the frame at the edge.
    /// </summary>
    public void Trim(double seconds)
    {
        if (!CanEdit || _cutter is null || _trimIndex < 0 || !double.IsFinite(seconds))
            return;
        var at = _cutter.TrimEdge(_trimIndex, _trimEnd, seconds);
        if (!double.IsFinite(at))
            return;
        // Pieces cut out before it may have been used up: find the piece again by its edge.
        var pieces = _cutter.Pieces;
        var index = -1;
        for (var i = 0; i < pieces.Count; i++)
        {
            if (Math.Abs((_trimEnd ? pieces[i].End : pieces[i].Start) - at) < 1e-9 && pieces[i].IsKept)
                index = i;
        }
        if (index >= 0)
        {
            _trimIndex = index;
            SelectedIndex = index;
        }
        Playhead = _trimEnd ? Math.Max(0, at - (_video?.FrameLength ?? 1 / 30.0)) : at;
        ActiveHandle = ClipHandle.Playhead;
        SchedulePreview();
    }

    /// <summary>Closes the gap piece <paramref name="index"/> left: what follows moves up.</summary>
    public void CloseGap(int index)
    {
        if (CanEdit && _cutter is not null)
        {
            StopPlaying();
            _cutter.CloseGap(index);
        }
    }

    /// <summary>A piece's volume line dragged on A1.</summary>
    public void SetPieceVolume(int index, double volume)
    {
        if (CanEdit && _cutter is not null)
        {
            StopPlaying();
            _cutter.SetVolume(index, volume);
        }
    }

    /// <summary>Puts the sound of the file at <paramref name="path"/> under the clip as music (A2), appended to any songs already there.</summary>
    public Task AddMusicAsync(string path) => AddMusicAsync([path]);

    /// <summary>
    /// Appends the sound of each file in <paramref name="paths"/> to the music on A2 (#1432), in order. Files without
    /// readable sound are refused with <c>clip.no_music</c> while any valid songs picked alongside them are kept.
    /// </summary>
    public async Task AddMusicAsync(IEnumerable<string> paths)
    {
        if (!CanEdit || _ringtone || _cutter is null)
            return;
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (list.Count == 0)
            return;
        StopPlaying();
        var cutter = _cutter;
        var ct = _fileCts.Token;
        IsAddingMusic = true;
        var added = new List<ClipSong>();
        var anyFailed = false;
        try
        {
            foreach (var path in list)
            {
                try
                {
                    var length = await _frames.ReadSoundLengthAsync(path, ct);
                    if (ct.IsCancellationRequested || !ReferenceEquals(cutter, _cutter))
                        return;
                    added.Add(new ClipSong { Path = path, Length = length });
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _log?.LogWarning(ex, "Could not add {File} as music", path);
                    anyFailed = true;
                }
            }
            if (added.Count > 0)
            {
                cutter.AddMusicSongs(added);
                SelectedLane = ClipLane.Music;
                RefreshPieceControls();
                foreach (var song in added)
                {
                    if (_songLoudness.ContainsKey(song.Path))
                        continue;
                    try
                    {
                        var loudness = await _frames.ReadLoudnessAsync(song.Path, 0, song.Length, DetailLoudnessSteps, _workFolder, ct);
                        if (ct.IsCancellationRequested || !ReferenceEquals(cutter, _cutter))
                            return;
                        _songLoudness[song.Path] = loudness;
                        MusicLoudness = CombineMusicLoudness(cutter.Music, _songLoudness);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        _log?.LogDebug(ex, "No loudness of music {File}", song.Path);
                    }
                }
            }
            if (anyFailed)
                ShowMessage(_loc["clip.no_music"]);
        }
        finally
        {
            IsAddingMusic = false;
        }
    }

    /// <summary>Opens or closes the A2 music playlist card.</summary>
    [RelayCommand]
    public void ToggleMusicList()
    {
        IsTrayOpen = false;
        IsExporting = false;
        IsMusicListOpen = !IsMusicListOpen && HasMusic;
    }

    /// <summary>Moves a song one place earlier in the A2 playlist.</summary>
    [RelayCommand]
    public void MoveMusicSongUp(ClipMusicItem? item)
    {
        if (!CanEdit || _cutter is null || item is not { CanMoveUp: true })
            return;
        StopPlaying();
        var to = item.Index - 1;
        if (_cutter.MoveMusicSong(item.Index, to))
            MusicSongMoved?.Invoke(to, true);
    }

    /// <summary>Moves a song one place later in the A2 playlist.</summary>
    [RelayCommand]
    public void MoveMusicSongDown(ClipMusicItem? item)
    {
        if (!CanEdit || _cutter is null || item is not { CanMoveDown: true })
            return;
        StopPlaying();
        var to = item.Index + 1;
        if (_cutter.MoveMusicSong(item.Index, to))
            MusicSongMoved?.Invoke(to, false);
    }

    /// <summary>Removes one song from the A2 playlist (taking the music away when it was the last).</summary>
    [RelayCommand]
    public void RemoveMusicSong(ClipMusicItem? item)
    {
        if (!CanEdit || _cutter is null || item is null)
            return;
        StopPlaying();
        var index = item.Index;
        if (_cutter.RemoveMusicSong(index))
        {
            if (_cutter.Music is null)
                SelectedLane = ClipLane.Video;
            else
                MusicSongRemoved?.Invoke(index);
        }
    }

    /// <summary>Takes all music away from A2.</summary>
    [RelayCommand]
    public void RemoveMusic()
    {
        if (CanEdit && _cutter?.Music is not null)
        {
            StopPlaying();
            IsMusicListOpen = false;
            _cutter.SetMusic(null);
            MusicLoudness = [];
            SelectedLane = ClipLane.Video;
        }
    }

    private void RefreshMusicSongs()
    {
        var songs = Music?.Playlist ?? [];
        MusicSongs.Clear();
        for (var i = 0; i < songs.Count; i++)
        {
            var name = Path.GetFileName(songs[i].Path);
            MusicSongs.Add(new ClipMusicItem(i, songs.Count, songs[i], _loc.Format("home.queue_remove_file", name)));
        }
        MusicCount = songs.Count;
    }

    /// <summary>
    /// Combines the cached per-song loudness arrays in playlist order, proportional to each song's length, so A2 draws
    /// the whole list (and any repeats) back to back. Returns the song's own array for a single song.
    /// </summary>
    private static IReadOnlyList<float> CombineMusicLoudness(ClipMusic? music, Dictionary<string, float[]> cache)
    {
        if (music is null)
            return [];
        var songs = music.Playlist;
        if (songs.Count == 0)
            return [];
        if (songs.Count == 1)
            return cache.TryGetValue(songs[0].Path, out var single) ? single : [];
        var total = music.TotalLength;
        if (total <= 0)
            return [];
        var any = false;
        var combined = new float[DetailLoudnessSteps];
        var cursor = 0.0;
        for (var s = 0; s < songs.Count; s++)
        {
            var start = (int)Math.Round(cursor / total * DetailLoudnessSteps);
            cursor += songs[s].Length;
            var end = s == songs.Count - 1 ? DetailLoudnessSteps : (int)Math.Round(cursor / total * DetailLoudnessSteps);
            if (!cache.TryGetValue(songs[s].Path, out var levels) || levels.Length == 0 || end <= start)
                continue;
            any = true;
            var span = end - start;
            for (var i = 0; i < span; i++)
                combined[start + i] = levels[(int)((long)i * levels.Length / span)];
        }
        return any ? combined : [];
    }

    /// <summary>The music dragged to start <paramref name="offset"/> seconds into the clip.</summary>
    public void MoveMusic(double offset)
    {
        if (CanEdit && _cutter is not null)
        {
            StopPlaying();
            _cutter.MoveMusic(offset);
        }
    }

    /// <summary>The music plays again from its start until the clip ends (#1432), or stops when it ends.</summary>
    public bool LoopMusic
    {
        get => Music?.Loop == true;
        set
        {
            if (_syncing || !CanEdit || _cutter?.Music is null || _cutter.Music.Loop == value)
                return;
            StopPlaying();
            _cutter.SetMusicLoop(value);
        }
    }

    /// <summary>The music's volume line dragged on A2.</summary>
    public void SetMusicVolume(double volume)
    {
        if (CanEdit && _cutter is not null)
        {
            StopPlaying();
            _cutter.SetMusicVolume(volume);
        }
    }

    /// <summary>Takes new pictures and loudness of the clip's stretch of the video once its ends rest.</summary>
    private void ScheduleDetail()
    {
        if (_cutter is null || _closed || _video is not { HasPicture: true } || _ringtone)
            return;
        _detailWanted = (_cutter.Start, _cutter.End);
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_fileCts.Token);
        _detailCts = cts;
        _ = TakeDetailAsync(_files[CurrentIndex], _detailWanted.Start, _detailWanted.End, DetailThumbnails.Count == 0 ? TimeSpan.Zero : DetailDelay, cts.Token);
    }

    private async Task TakeDetailAsync(string path, double start, double end, TimeSpan delay, CancellationToken ct)
    {
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct);
            var folder = Path.Combine(_workFolder, "detail" + (++_detailNumber).ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            var loudness = _frames.ReadLoudnessAsync(path, start, end, DetailLoudnessSteps, folder, ct);
            var pictures = new Bitmap?[DetailCount];
            var span = (end - start) / DetailCount;
            for (var i = 0; i < DetailCount; i++)
            {
                var output = Path.Combine(folder, $"d_{i:00}.jpg");
                if (await _frames.WriteFrameAsync(path, start + span * (i + 0.5), output, ThumbnailHeight, ct))
                    pictures[i] = Load(output);
            }
            var levels = await loudness;
            if (ct.IsCancellationRequested || _closed)
            {
                foreach (var picture in pictures)
                    picture?.Dispose();
                return;
            }
            var old = DetailThumbnails;
            DetailStart = start;
            DetailEnd = end;
            DetailThumbnails = pictures;
            DetailLoudness = levels;
            foreach (var picture in old)
                picture?.Dispose();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogDebug(ex, "No pictures of the clip of {File}", path);
        }
    }

    /// <summary>
    /// Moves <paramref name="handle"/> to <paramref name="seconds"/> and makes it the active one. An end moved past the
    /// other takes the clip along at its length; the playhead goes anywhere in the video.
    /// </summary>
    public void MoveHandle(ClipHandle handle, double seconds)
    {
        if (!CanEdit || _cutter is null || !double.IsFinite(seconds))
            return;
        StopPlaying();
        ActiveHandle = handle;
        switch (handle)
        {
            case ClipHandle.Start:
                // A ringtone is at most 40 s: the dragged handle stops there instead of the end being dropped at Save.
                _cutter.MoveStart(_ringtone ? Math.Max(seconds, _cutter.End - MediaOptions.MaxRingtoneLength) : seconds);
                break;
            case ClipHandle.End:
                _cutter.MoveEnd(_ringtone ? Math.Min(seconds, _cutter.Start + MediaOptions.MaxRingtoneLength) : seconds);
                break;
            default:
                Playhead = Math.Clamp(seconds, 0, Duration);
                SelectedIndex = _cutter.IndexAt(Playhead);
                if (SelectedIndices.Count > 0 && !SelectedIndices.Contains(SelectedIndex))
                    SelectedIndices = [];
                if (SelectedLane == ClipLane.Music)
                    SelectedLane = ClipLane.Video;
                break;
        }
        SchedulePreview();
    }

    /// <summary>Puts the playhead at <paramref name="seconds"/> and selects the piece there (a click on the timeline).</summary>
    public void MovePlayhead(double seconds) => MoveHandle(ClipHandle.Playhead, seconds);

    /// <summary>Moves the whole clip, cuts and all, so that it starts at <paramref name="start"/>.</summary>
    public void MoveClip(double start)
    {
        if (!CanEdit || _cutter is null || !double.IsFinite(start))
            return;
        StopPlaying();
        _cutter.Move(start);
        SchedulePreview();
    }

    /// <summary>Moves the active handle by <paramref name="seconds"/> (arrow keys: 0.1 s, with Shift 1 s).</summary>
    public void Nudge(double seconds) =>
        MoveHandle(ActiveHandle, ActiveHandle switch { ClipHandle.Start => Start, ClipHandle.End => End, _ => Playhead } + seconds);

    /// <summary>Makes <paramref name="handle"/> the one the arrow keys move and the large picture shows.</summary>
    public void Activate(ClipHandle handle)
    {
        if (!CanEdit || ActiveHandle == handle)
            return;
        ActiveHandle = handle;
        SchedulePreview();
    }

    [RelayCommand]
    private void ActivateStart() => Activate(ClipHandle.Start);

    [RelayCommand]
    private void ActivateEnd() => Activate(ClipHandle.End);

    /// <summary>A quick length button: its seconds (<see cref="QuickLengths"/>) as text.</summary>
    [RelayCommand]
    private void QuickLength(string seconds)
    {
        if (double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            SetLength(value);
    }

    /// <summary>
    /// The end <paramref name="seconds"/> after the start; when the video ends sooner, its last
    /// <paramref name="seconds"/>. The end becomes the active handle, to see where the clip now ends.
    /// </summary>
    public void SetLength(double seconds)
    {
        if (!CanEdit || _cutter is null || seconds <= 0)
            return;
        StopPlaying();
        _cutter.SetLength(_ringtone ? Math.Min(seconds, MediaOptions.MaxRingtoneLength) : seconds);
        ActiveHandle = ClipHandle.End;
        SchedulePreview();
    }

    /// <summary>The blade (C): cuts the piece at the playhead in two.</summary>
    [RelayCommand]
    public void Split()
    {
        if (!CanEdit || _ringtone || _cutter is null)
            return;
        StopPlaying();
        if (_cutter.Split(Playhead))
            SelectedIndex = _cutter.IndexAt(Playhead);
        else
            ShowMessage(_loc["clip.cannot_cut"]);
    }

    /// <summary>
    /// Delete, on what is selected: a piece is cut out and leaves a gap (with <paramref name="closeUp"/>, Shift+Delete,
    /// what follows moves up at once); a gap is closed; a piece cut out is put back; on A1 the piece's sound is muted or
    /// unmuted; on A2 the music is taken away.
    /// </summary>
    public void Delete(bool closeUp)
    {
        if (!CanEdit || _ringtone || _cutter is null)
            return;
        StopPlaying();
        if (IsMusicSelected)
        {
            RemoveMusic();
            return;
        }
        var targets = Targets;
        if (targets.Count == 0)
            return;
        var first = Pieces[targets[0]];
        var refused = false;
        _cutter.Batch(() =>
        {
            foreach (var index in targets)
            {
                var piece = _cutter.Pieces[index];
                if (piece.State == ClipPieceState.Blank)
                    _cutter.CloseGap(index);
                else if (piece.State == ClipPieceState.Removed)
                    _cutter.Restore(index);
                else if (SelectedLane == ClipLane.Audio)
                    _cutter.SetMuted(index, !first.Muted);
                else if (!_cutter.Remove(index, closeUp))
                    refused = true;
            }
        });
        if (refused)
            ShowMessage(_loc["clip.last_piece"]);
        OnPropertyChanged(nameof(DeleteText));
    }

    [RelayCommand]
    private void DeleteSelected() => Delete(closeUp: false);

    [RelayCommand]
    public void Undo()
    {
        if (CanEdit && _cutter is not null)
        {
            StopPlaying();
            _cutter.Undo();
        }
    }

    [RelayCommand]
    public void Redo()
    {
        if (CanEdit && _cutter is not null)
        {
            StopPlaying();
            _cutter.Redo();
        }
    }

    /// <summary>Closes the pauses left by pieces cut out with the magnet off.</summary>
    [RelayCommand]
    public void CloseGaps()
    {
        if (CanEdit && !_ringtone && _cutter is not null)
        {
            StopPlaying();
            _cutter.CloseGaps();
        }
    }

    /// <summary>Finds the silent stretches of the clip and takes them out (one undo puts them back).</summary>
    [RelayCommand]
    public async Task RemoveSilenceAsync()
    {
        if (!CanEdit || _ringtone || _cutter is null || IsFindingSilence)
            return;
        StopPlaying();
        var cutter = _cutter;
        var ct = _fileCts.Token;
        IsFindingSilence = true;
        try
        {
            var silences = await _frames.FindSilencesAsync(_files[CurrentIndex], cutter.Start, cutter.End, ct);
            if (ct.IsCancellationRequested || _closed || !ReferenceEquals(cutter, _cutter))
                return;
            var removed = cutter.RemoveSilences(silences);
            ShowMessage(removed > 0 ? _loc.Format("clip.silence_removed", removed) : _loc["clip.no_silence"]);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not find the silences of {File}", _files[CurrentIndex]);
            ShowMessage(_loc["clip.no_silence"]);
        }
        finally
        {
            IsFindingSilence = false;
        }
    }

    partial void OnIsFastChanged(bool value)
    {
        // Remembered for next time, in the tool as saved (and in the one given to this window, maybe the same).
        if (_store.FindPreset(_tool.Id) is { IsClipTool: true } saved && saved.Media.ExactCut == value)
        {
            saved.Media.ExactCut = !value;
            _tool.Media.ExactCut = !value;
            try
            {
                _store.SaveLibrary();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log?.LogWarning(ex, "Could not remember the clip's cut");
            }
        }
        _tool.Media.ExactCut = !value;
    }

    // ───────────────────────── Playing ─────────────────────────

    /// <summary>Space: plays the clip as it will be written, with its sound, from the playhead (or its start); again stops.</summary>
    [RelayCommand]
    public void PlayPause()
    {
        if (IsPlaying)
            StopPlaying();
        else
            _ = PlayAsync();
    }

    private async Task PlayAsync()
    {
        if (!CanEdit || _cutter is null || _closed)
            return;
        var edit = _cutter.ToEdit();
        var from = Playhead > edit.Start && Playhead < edit.End ? edit.ClipTimeAt(Playhead) : 0;
        if (from >= edit.Length - 0.05)
            from = 0;
        _previewCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_fileCts.Token);
        _playCts = cts;
        IsPlaying = true;
        IsBuffering = true;
        ActiveHandle = ClipHandle.Playhead;
        Playhead = edit.SourceTimeAt(from);
        var path = _files[CurrentIndex];
        try
        {
            await _frames.PlayAsync(path, edit.From(from), PlayHeight,
                (pixels, width, height, seconds) => ShowFrame(pixels, width, height, edit.SourceTimeAt(from + seconds), cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not play the clip of {File}", path);
            ShowMessage(_loc["clip.cannot_play"]);
        }
        finally
        {
            if (ReferenceEquals(_playCts, cts))
            {
                _playCts = null;
                IsPlaying = false;
                IsBuffering = false;
                if (!_closed && !cts.IsCancellationRequested)
                    SchedulePreview(immediately: true);
            }
            cts.Dispose();
        }
    }

    /// <summary>Stops the clip playing; the playhead stays where it got to.</summary>
    public void StopPlaying()
    {
        if (_playCts is not { } cts)
            return;
        _playCts = null;
        cts.Cancel();
        IsPlaying = false;
        IsBuffering = false;
        if (!_closed)
            SchedulePreview(immediately: true);
    }

    /// <summary>A picture of the clip playing (on a worker thread): written into a frame not on screen, then shown.</summary>
    private void ShowFrame(byte[] pixels, int width, int height, double sourceTime, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || _closed)
            return;
        if (width <= 0 || height <= 0)
        {
            // A sound has no pictures: only the playhead moves.
            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested || _closed)
                    return;
                IsBuffering = false;
                Playhead = sourceTime;
            });
            return;
        }
        WriteableBitmap bitmap;
        lock (_playFramesLock)
        {
            _playFrame = 1 - _playFrame;
            bitmap = _playFrames[_playFrame] is { } existing && existing.PixelSize == new PixelSize(width, height)
                ? existing
                : _playFrames[_playFrame] = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var buffer = bitmap.Lock();
            var row = width * 4;
            for (var y = 0; y < height; y++)
                Marshal.Copy(pixels, y * row, buffer.Address + y * buffer.RowBytes, row);
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (ct.IsCancellationRequested || _closed)
                return;
            SetPreview(bitmap, own: false);
            IsBuffering = false;
            Playhead = sourceTime;
        });
    }

    // ───────────────────────── Saving ─────────────────────────

    /// <summary>
    /// Starts the conversion that writes the clip (its progress shows in the toast, where it can be cancelled), then
    /// opens the next video or closes.
    /// </summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        if (!CanEdit || _closed || _cutter is null || CurrentIndex >= _files.Count)
            return;
        StopPlaying();
        var path = _files[CurrentIndex];
        var tool = _tool.Clone();
        tool.Media.ExactCut = !IsFast;
        try
        {
            // A ringtone is the ordinary M4R conversion of the part between the handles; the clip tool encodes a clip.
            _export(path, _ringtone
                ? AskedRingtone.Apply(_tool, _cutter.Start, _cutter.End - _cutter.Start)
                : ClipTool.ConversionOf(tool, _targetFor(path), _cutter.ToEdit()));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not start cutting a clip of {File}", path);
            AddProblem(path, "error.conversion_failed");
        }
        await LoadFileAsync(CurrentIndex + 1);
    }

    /// <summary>Leaves this video as it is and opens the next one.</summary>
    [RelayCommand]
    public async Task SkipAsync()
    {
        if (IsFinished || _closed)
            return;
        await LoadFileAsync(CurrentIndex + 1);
    }

    // ───────────────────────── Mark this frame ─────────────────────────

    private bool CanMarkFrame() => ShowsMarkFrame && CanEdit && !IsMarkingFrame && !_closed;

    /// <summary>
    /// "Mark this frame" (F): the frame in the large picture at the size the video is shown at, opened in Annotate.
    /// While the clip plays, playing stops first, on the frame shown. The window stays open, to mark more; a frame
    /// being taken still opens when the window moves to the next video or closes (F, then Enter).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanMarkFrame))]
    public async Task MarkFrameAsync()
    {
        if (!CanMarkFrame() || _marks is null || _annotate is null)
            return;
        StopPlaying();
        var video = _files[CurrentIndex];
        var seconds = PreviewTime;
        string? frame = null;
        void Discard()
        {
            if (frame is not null)
                _marks.Discard(frame);
        }
        void Fail()
        {
            Discard();
            if (!_closed)
                ShowMessage(_loc["clip.mark_frame_failed"]);
        }
        IsMarkingFrame = true;
        try
        {
            // Its number is counted meanwhile (packets only, usually well under a second); the save waits for it. Not
            // with the window's token: a frame still in Annotate after this window closes keeps its number.
            frame = _marks.NewPath(video, seconds, _video?.Duration ?? 0, counting => _frames.FrameNumberAsync(video, seconds, counting));
            var still = await _frames.WriteStillAsync(video, seconds, frame, _markCts.Token);
            // Dropped meanwhile: the window closed, or Filee is quitting and took the frames.
            if (_markCts.IsCancellationRequested || !_marks.IsWanted(frame))
                Discard();
            else if (still.Written)
                // Said in Annotate, which opens over this window.
                _annotate(frame, still.ColorsNotConverted ? _loc["clip.mark_frame_hdr"] : null);
            else
            {
                // FFmpeg said why in the log; the window may have closed (F, then Enter) and can't say it.
                _log?.LogWarning("Could not mark the frame at {Seconds} s of {File}", seconds, video);
                Fail();
            }
        }
        catch (OperationCanceledException) when (_markCts.IsCancellationRequested)
        {
            Discard();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not mark the frame at {Seconds} s of {File}", seconds, video);
            Fail();
        }
        finally
        {
            IsMarkingFrame = false;
        }
    }

    // ───────────────────────── The marked frames (#1205 step 3) ─────────────────────────

    /// <summary>The file open now.</summary>
    internal string? CurrentFile => CurrentIndex < _files.Count ? _files[CurrentIndex] : null;

    /// <summary>The video's marked copies, in time order, as the list beside "Mark this frame" shows them.</summary>
    public ObservableCollection<MarkedFrameItem> MarkedFrames { get; } = [];

    /// <summary>How many there are: the button's badge.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMarkedFrames))]
    [NotifyPropertyChangedFor(nameof(MarkedFramesSpoken))]
    [NotifyPropertyChangedFor(nameof(ExportFramesText))]
    private int _markedCount;

    /// <summary>The list's export button: "Export 3 frames…".</summary>
    public string ExportFramesText => MarkedCount == 1 ? _loc["clip.export_frames_one"] : _loc.Format("clip.export_frames", MarkedCount);

    /// <summary>What a screen reader says for the button: "Marked frames: 3".</summary>
    public string MarkedFramesSpoken => _loc.Format("clip.marked_frames_spoken", MarkedCount);

    /// <summary>The "Marked frames" button shows: a video with marked copies, where frames can be marked.</summary>
    public bool HasMarkedFrames => MarkedCount > 0 && ShowsMarkFrame;

    /// <summary>The list is open.</summary>
    [ObservableProperty] private bool _isTrayOpen;

    /// <summary>The marked frames' times in the video: the overview's ticks.</summary>
    [ObservableProperty] private IReadOnlyList<double> _markedTimes = [];

    /// <summary>Those inside the clip, as times in the clip: the sequence's ticks.</summary>
    [ObservableProperty] private IReadOnlyList<double> _sequenceMarkedTimes = [];

    /// <summary>The export card is open.</summary>
    [ObservableProperty] private bool _isExporting;

    /// <summary>The export is one PDF (true) or a folder of PNGs; the choice is remembered.</summary>
    public bool ExportAsPdf
    {
        get => _store.Settings.FrameExportAsPdf;
        set
        {
            if (_store.Settings.FrameExportAsPdf == value)
                return;
            _store.Settings.FrameExportAsPdf = value;
            _store.SaveQuietly(); // read only here: nothing else re-applies the settings for it
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExportAsPngs));
            OnPropertyChanged(nameof(ExportTarget));
        }
    }

    public bool ExportAsPngs
    {
        get => !ExportAsPdf;
        set => ExportAsPdf = !value;
    }

    /// <summary>
    /// What the export makes, next to the video, as it will be named: "Site walk frames.pdf", or the folder "Site walk
    /// frames", with " (2)" when that is taken.
    /// </summary>
    public string ExportTarget => CurrentFile is { } video ? Path.GetFileName(FrameExport.Target(video, ExportAsPdf, ExportFolders.ContainsKey)) : "";

    /// <summary>
    /// The PNG folders handed to exports, made only when their jobs run: by any Cut a clip window while Filee runs, so
    /// an export queued before the window was closed and opened again keeps its folder to itself.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> ExportFolders = new(Filee.Core.Platform.FileSystemPaths.Comparer);

    private CancellationTokenSource? _trayCts;

    /// <summary>A copy was saved or removed (on another thread): the list reads again if it is this video's.</summary>
    private void OnCopiesChanged(string video) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && CurrentFile is { } open && Filee.Core.Platform.FileSystemPaths.Comparer.Equals(Path.GetFullPath(video), Path.GetFullPath(open)))
            _ = ReloadMarkedFramesAsync();
    });

    /// <summary>
    /// Reads the video's marked copies again (off the UI thread) and shows them; their pictures are read once the list
    /// is open.
    /// </summary>
    internal async Task ReloadMarkedFramesAsync()
    {
        _trayCts?.Cancel();
        if (_closed)
            return; // the window has let its list go already
        if (_marks is null || _video is not { HasPicture: true } video || CurrentFile is not { } path)
        {
            ShowMarkedFrames([]);
            return;
        }
        var cts = _trayCts = new CancellationTokenSource();
        var tool = _store.AnnotateToolAsSaved();
        IReadOnlyList<MarkedCopy> copies;
        try
        {
            copies = await _marks.CopiesOfAsync(path, video.Duration, tool, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not read the marked frames of {File}", path);
            return;
        }
        if (cts.IsCancellationRequested || _closed)
            return;
        ShowMarkedFrames(copies);
        if (IsTrayOpen)
            ReadThumbnails();
    }

    /// <summary>
    /// Shows <paramref name="copies"/>: a copy listed already, unchanged, keeps its row and its picture, so a save or a
    /// remove reads only what is new.
    /// </summary>
    private void ShowMarkedFrames(IReadOnlyList<MarkedCopy> copies)
    {
        var word = _loc["clip.frame_number"];
        var kept = MarkedFrames.ToDictionary(item => item.Copy);
        MarkedFrames.Clear();
        foreach (var copy in copies)
            MarkedFrames.Add(kept.Remove(copy, out var item) ? item
                : new MarkedFrameItem(copy, FrameTags.Label(copy.Facts, word, CultureInfo.CurrentCulture),
                    !string.IsNullOrWhiteSpace(copy.Facts.Note) ? copy.Facts.Note.Trim() : _loc["clip.marked_no_note"], _loc["clip.remove_marked"]));
        foreach (var gone in kept.Values)
            gone.Thumbnail?.Dispose();
        MarkedCount = copies.Count;
        MarkedTimes = [.. copies.Select(c => c.Facts.FrameSeconds)];
        SequenceMarkedTimes = InClip(MarkedTimes);
        if (copies.Count == 0)
            IsTrayOpen = IsExporting = false;
    }

    /// <summary>
    /// The times of <paramref name="times"/> in the clip (as the sequence lays it out), for those it keeps.
    /// </summary>
    private List<double> InClip(IReadOnlyList<double> times) =>
        _edit is { } edit ? [.. times.Where(t => edit.Parts.Any(p => t >= p.Start && t <= p.End)).Select(edit.ClipTimeAt)] : [];

    partial void OnIsTrayOpenChanged(bool value)
    {
        if (value)
            ReadThumbnails();
    }

    /// <summary>Reads the pictures the list doesn't have yet, a few at a time, off the UI thread.</summary>
    private void ReadThumbnails()
    {
        var ct = _trayCts?.Token ?? CancellationToken.None;
        foreach (var item in MarkedFrames.Where(item => item.Thumbnail is null && !item.Reading).ToList())
        {
            item.Reading = true;
            _ = ThumbnailAsync(item, ct);
        }
    }

    /// <summary>
    /// At most this many listed pictures are read at once (the timeline's own pictures go three at a time too).
    /// </summary>
    private readonly SemaphoreSlim _thumbnailGate = new(ParallelThumbnails);

    private async Task ThumbnailAsync(MarkedFrameItem item, CancellationToken ct)
    {
        try
        {
            await _thumbnailGate.WaitAsync(ct);
            try
            {
                var bitmap = await Task.Run(() =>
                {
                    using var file = File.OpenRead(item.Copy.Path);
                    return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(file, ThumbnailWidth);
                }, ct);
                if (ct.IsCancellationRequested || _closed)
                    bitmap.Dispose();
                else
                    item.Thumbnail = bitmap;
            }
            finally
            {
                _thumbnailGate.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
        }
        finally
        {
            item.Reading = false;
            // Cut short by a reload (a save, a ✕) whose own read skipped it while this one ran: read again for the
            // list.
            if (ct.IsCancellationRequested && !_closed && IsTrayOpen && item.Thumbnail is null && MarkedFrames.Contains(item))
                ReadThumbnails();
        }
    }

    /// <summary>
    /// How wide a listed frame's picture is decoded, in pixels (twice what it shows at, for sharp screens).
    /// </summary>
    private const int ThumbnailWidth = 144;

    [RelayCommand]
    private void ToggleTray()
    {
        IsExporting = false;
        IsMusicListOpen = false;
        IsTrayOpen = !IsTrayOpen && HasMarkedFrames;
    }

    /// <summary>A row clicked: the playhead goes to that frame, and the list closes.</summary>
    [RelayCommand]
    private void GoToMarkedFrame(MarkedFrameItem? item)
    {
        if (item is null || _closed)
            return;
        IsTrayOpen = false;
        ActiveHandle = ClipHandle.Playhead;
        // The copy keeps the frame's time as the playhead had it, so the picture shows that frame.
        MovePlayhead(item.Copy.Facts.FrameSeconds);
    }

    /// <summary>
    /// The ✕: the copy to the Trash (off the UI thread: a network drive can be slow), or what stopped it said.
    /// </summary>
    [RelayCommand]
    private async Task RemoveMarkedFrameAsync(MarkedFrameItem? item)
    {
        if (item is null || _marks is not { } marks || CurrentFile is not { } video)
            return;
        if (await Task.Run(() => marks.Remove(item.Copy, video)) is { } refusal && !_closed)
            ShowMessage(_loc[refusal.ReasonKey]);
    }

    [RelayCommand]
    private void OpenExport()
    {
        if (!HasMarkedFrames || _exportFrames is null)
            return;
        IsTrayOpen = false;
        OnPropertyChanged(nameof(ExportTarget));
        IsExporting = true;
    }

    [RelayCommand]
    private void CancelExport() => IsExporting = false;

    /// <summary>Export: one job over the copies in time order, shown in the toast like any other.</summary>
    [RelayCommand]
    private void Export()
    {
        if (!IsExporting || _exportFrames is null || CurrentFile is not { } video)
            return;
        IsExporting = false;
        var word = _loc["clip.frame_number"];
        Preset preset;
        if (ExportAsPdf)
            preset = FrameExport.Pdf(video, FrameExport.UsesLetter(RegionInfo.CurrentRegion), word);
        else
        {
            // A folder handed to an export still queued isn't made yet: the next export takes the next name, and a
            // cancelled one leaves no empty folder.
            var folder = FrameExport.Target(video, pdf: false, ExportFolders.ContainsKey);
            ExportFolders[folder] = true;
            preset = FrameExport.Pngs(video, word, folder);
        }
        _exportFrames([.. MarkedFrames.Select(item => item.Copy.Path)], preset);
    }

    /// <summary>
    /// Close (Esc). Clips already started go on in the toast; a frame still being taken is dropped, unless the window
    /// shows the summary after the last video.
    /// </summary>
    [RelayCommand]
    public void Cancel() => Close();

    /// <summary>Closes the window.</summary>
    private void Close()
    {
        Shutdown();
        CloseRequested?.Invoke();
    }

    // ───────────────────────── The large picture ─────────────────────────

    /// <summary>
    /// Shows the timeline picture nearest the frame looked at at once, and takes that exact frame once the handle rests
    /// for a moment.
    /// </summary>
    private void SchedulePreview(bool immediately = false)
    {
        if (_closed || _video is not { HasPicture: true } || IsPlaying)
            return;
        var nearest = NearestThumbnail(PreviewTime);
        if (nearest is not null && !ReferenceEquals(nearest, Preview) && !immediately)
            SetPreview(nearest, own: false);

        _previewCts?.Cancel();
        _previewCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_fileCts.Token);
        _previewCts = cts;
        _ = TakePreviewAsync(_files[CurrentIndex], PreviewTime, immediately ? TimeSpan.Zero : PreviewDelay, cts.Token);
    }

    private async Task TakePreviewAsync(string path, double seconds, TimeSpan delay, CancellationToken ct)
    {
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct);
            var output = Path.Combine(_workFolder, $"frame_{++_previewNumber}.jpg");
            if (!await _frames.WriteFrameAsync(path, seconds, output, PreviewHeight, ct) || ct.IsCancellationRequested || _closed)
                return;
            if (Load(output) is { } bitmap)
            {
                if (ct.IsCancellationRequested || _closed || IsPlaying)
                    bitmap.Dispose();
                else
                    SetPreview(bitmap, own: true);
            }
            TryDelete(output);
        }
        catch (OperationCanceledException)
        {
            // The handle moved on.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogDebug(ex, "No frame at {Seconds} s of {File}", seconds, path);
        }
    }

    private Bitmap? NearestThumbnail(double seconds)
    {
        if (Thumbnails.Count == 0 || Duration <= 0)
            return null;
        var index = Math.Clamp((int)(seconds / Duration * Thumbnails.Count), 0, Thumbnails.Count - 1);
        // The nearest one that is there already, looking outwards.
        for (var d = 0; d < Thumbnails.Count; d++)
        {
            if (index - d >= 0 && Thumbnails[index - d] is { } before)
                return before;
            if (index + d < Thumbnails.Count && Thumbnails[index + d] is { } after)
                return after;
        }
        return null;
    }

    private void SetPreview(Bitmap bitmap, bool own)
    {
        var old = _ownPreview;
        Preview = bitmap;
        _ownPreview = own ? bitmap : null;
        if (old is not null && !ReferenceEquals(old, bitmap))
            old.Dispose();
    }

    private static Bitmap? Load(string file)
    {
        try
        {
            return new Bitmap(file);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    // ───────────────────────── Files, messages and the end ─────────────────────────

    private void ShowMessage(string text)
    {
        Message = text;
        _ = ClearMessageLaterAsync(text);
    }

    private async Task ClearMessageLaterAsync(string text)
    {
        try
        {
            await Task.Delay(MessageTime, _fileCts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        if (Message == text)
            Message = "";
    }

    private void AddProblem(string path, string key)
    {
        var line = $"{Path.GetFileName(path)}: {_loc[key]}";
        Problems.Add(line);
        StatusNotice = line;
    }

    /// <summary>
    /// Closes after the last file, or stays open on the summary when a file could not be opened. Either way, a frame
    /// still being taken opens in Annotate, also when the summary is then closed.
    /// </summary>
    private void Finish()
    {
        _keepsMarking = true;
        if (Problems.Count == 0)
        {
            Close();
            return;
        }
        IsLoading = false;
        Summary = _loc.Format("toast.done_errors", Problems.Count, _files.Count);
        StatusNotice = "";
        HasMultipleFiles = false;
        ClearPictures(keepCount: false);
        IsFinished = true;
    }

    private void ClearPictures(bool keepCount = true)
    {
        _video = null;
        var own = _ownPreview;
        _ownPreview = null;
        Preview = null;
        own?.Dispose();
        var old = Thumbnails.ToList();
        Thumbnails.Clear();
        if (keepCount)
        {
            for (var i = 0; i < ThumbnailCount; i++)
                Thumbnails.Add(null);
        }
        foreach (var bitmap in old)
            bitmap?.Dispose();
    }

    private void Shutdown()
    {
        if (_closed)
            return;
        _closed = true;
        if (_marks is not null)
            _marks.CopiesChanged -= OnCopiesChanged;
        _trayCts?.Cancel();
        foreach (var item in MarkedFrames)
            item.Thumbnail?.Dispose();
        if (!_keepsMarking)
            _markCts.Cancel();
        _playCts?.Cancel();
        _detailCts?.Cancel();
        _fileCts.Cancel();
        _previewCts?.Cancel();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!IsFinished && CurrentIndex < _files.Count)
        {
            CounterText = _loc.Format("crop.page_counter", CurrentIndex + 1, _files.Count);
            SaveText = _loc[CurrentIndex < _files.Count - 1 ? "clip.save_next" : "clip.save"];
        }
        OnPropertyChanged(nameof(PreviewLabel));
        OnPropertyChanged(nameof(Length15Text));
        OnPropertyChanged(nameof(Length30Text));
        OnPropertyChanged(nameof(Length60Text));
        OnPropertyChanged(nameof(PlayToolTip));
        OnPropertyChanged(nameof(FastToolTip));
        OnPropertyChanged(nameof(DeleteText));
        OnPropertyChanged(nameof(BusyText));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(MusicSpoken));
        RefreshMusicSongs();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The work folder goes when the window closes.
        }
    }

    public void Dispose()
    {
        Shutdown();
        _loc.LanguageChanged -= OnLanguageChanged;
        UseCutter(null);
        ClearPictures(keepCount: false);
        lock (_playFramesLock)
        {
            foreach (var frame in _playFrames)
                frame?.Dispose();
            Array.Clear(_playFrames);
        }
        _detailCts?.Dispose();
        foreach (var picture in DetailThumbnails)
            picture?.Dispose();
        DetailThumbnails = [];
        _previewCts?.Dispose();
        _fileCts.Dispose();
        // FFmpeg may still hold a picture for a moment after it was cancelled: the folder goes a little later.
        var folder = _workFolder;
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 5 && Directory.Exists(folder); attempt++)
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1));
                }
            }
        });
    }
}
