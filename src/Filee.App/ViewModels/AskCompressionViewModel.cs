// "Choose the compression" (#1353, #2092): the files dropped on a preset that asks for its compression (Preset.AskCompression),
// the setting of each kind among them (the preset editor's own controls), the size they will roughly come to, and — when
// the drop holds only pictures — a real before/after preview at the quality on the slider with the exact output size.

using System.Windows.Input;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Engines.Magick;

namespace Filee.App.ViewModels;

/// <summary>
/// What the window answered: the settings for this conversion, and whether they also go into the preset (off unless
/// the user ticks it: watch folders and the command line use the preset too).
/// </summary>
public sealed record CompressionAnswer(CompressionChoice Choice, bool Remember);

/// <summary>The pictures shown in the before/after preview, and how to open one (overridable in tests).</summary>
/// <param name="Files">The picture files in the drop, in the order dropped.</param>
/// <param name="Open">Reads one picture; the default is <see cref="CompressionPreviewSession.Open"/>.</param>
public sealed record CompressionPreviewOptions(IReadOnlyList<string> Files,
    Func<string, Preset, CancellationToken, CompressionPreviewSession?>? Open = null);

public sealed partial class AskCompressionViewModel : ObservableObject, IDisposable
{
    /// <summary>How long the slider rests before the size is estimated again: one encode per stop, not per step.</summary>
    internal static readonly TimeSpan EstimateDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>How long the slider rests before the whole picture is encoded for the exact size.</summary>
    internal static readonly TimeSpan FullEncodeDelay = TimeSpan.FromMilliseconds(300);

    private readonly ILocalizer _loc;
    private readonly Preset _preset;
    private readonly Func<CompressionChoice, CancellationToken, Task<long?>> _estimate;
    private readonly TimeSpan _delay;
    private readonly TimeSpan _regionDelay;
    private readonly TimeSpan _fullDelay;
    private readonly CompressionPreviewOptions? _preview;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _regionCts;
    private CancellationTokenSource? _fullCts;
    private CompressionPreviewSession? _session;
    private bool _disposed;
    private double _viewportWidth, _viewportHeight, _scaling = 1;

    /// <param name="files">The dropped files a level is chosen for (AskedCompression.KindOf), in the order dropped.</param>
    /// <param name="sourceBytes">Their size now.</param>
    /// <param name="estimate">About what they come to with a choice (CompressionEstimator.EstimateAsync); null when unknown.</param>
    /// <param name="delay">The rest before estimating again; <see cref="EstimateDelay"/> unless a test sets it.</param>
    /// <param name="preview">When the drop holds pictures, the files to show and the session opener.</param>
    /// <param name="isForPreset">Opened from the preset editor's "Adjust with a preview…": no "Remember", no total estimate.</param>
    public AskCompressionViewModel(Preset preset, IReadOnlyList<string> files, long sourceBytes,
        Func<CompressionChoice, CancellationToken, Task<long?>> estimate, ILocalizer loc, TimeSpan? delay = null,
        CompressionPreviewOptions? preview = null, bool isForPreset = false,
        TimeSpan? regionDelay = null, TimeSpan? fullDelay = null)
    {
        _loc = loc;
        _preset = preset;
        _estimate = estimate;
        _delay = delay ?? EstimateDelay;
        _regionDelay = regionDelay ?? TimeSpan.Zero;
        _fullDelay = fullDelay ?? FullEncodeDelay;
        _preview = preview;
        IsForPreset = isForPreset;
        var kinds = AskedCompression.KindsOf(preset, files);
        ShowImage = kinds.Contains(CompressionKind.Image);
        ShowVideo = kinds.Contains(CompressionKind.Video);
        ShowAudio = kinds.Contains(CompressionKind.Audio);
        ShowPdf = kinds.Contains(CompressionKind.Pdf);
        OnlyIfSmaller = preset.KeepsSmallerOriginal;
        SourceBytes = sourceBytes;
        FilesText = files.Count == 1 ? Path.GetFileName(files[0]) : loc.Format("compression.files", files.Count);
        SizeNowText = loc.Format("compression.size_now", AskedCompression.SizeText(sourceBytes));
        HintText = loc[ShowVideo ? "compression.estimate_hint_video" : "compression.estimate_hint"];

        var start = CompressionChoice.Of(preset);
        _quality = Math.Clamp(start.ImageQuality, 1, 100);
        VideoQualities = Enum.GetValues<MediaQuality>().Select(v => new Choice<MediaQuality>(v, loc[$"presets.media_quality.{v}"])).ToList();
        _videoQuality = VideoQualities.First(q => q.Value == start.VideoQuality);
        AudioBitrates = [.. PresetEditorViewModel.BitrateSteps.Append(start.AudioBitrateKbps).Distinct()
            .Select(k => new Choice<int>(k, k == 0 ? loc["presets.audio_bitrate.auto"] : $"{k} kbps"))];
        _audioBitrate = AudioBitrates.First(b => b.Value == start.AudioBitrateKbps);
        // "Don't compress" is no level for a compression: a preset saved with it starts at Balanced.
        PdfLevels = Enum.GetValues<PdfCompression>().Where(v => v != PdfCompression.None)
            .Select(v => new Choice<PdfCompression>(v, loc[$"presets.pdf_compression.{v}"])).ToList();
        _pdfLevel = PdfLevels.FirstOrDefault(l => l.Value == start.Pdf) ?? PdfLevels.First(l => l.Value == PdfCompression.Ebook);
        PrevCommand = new RelayCommand(() => Navigate(-1), () => CanGoPrev);
        NextCommand = new RelayCommand(() => Navigate(1), () => CanGoNext);
        if (_preview is not null)
        {
            PictureCount = _preview.Files.Count;
            CurrentIndex = 0;
            ShowAllEstimate = PictureCount > 1 && !isForPreset;
            WorkingText = loc["compression.working"];
            _ = LoadAsync();
        }
        if (!IsPicturePreview || ShowAllEstimate)
            _ = EstimateAsync(TimeSpan.Zero);
    }

    /// <summary>The file's name, or "3 files".</summary>
    public string FilesText { get; }

    /// <summary>"Size now: 100 MB".</summary>
    public string SizeNowText { get; }

    public long SourceBytes { get; }

    /// <summary>The preset keeps the original when the result isn't smaller (Preset.KeepsSmallerOriginal).</summary>
    public bool OnlyIfSmaller { get; }

    public bool ShowImage { get; }
    public bool ShowVideo { get; }
    public bool ShowAudio { get; }
    public bool ShowPdf { get; }

    /// <summary>Under the estimate: what it rests on (a video's picture changes it the most).</summary>
    public string HintText { get; }

    /// <summary>True when the window shows the before/after picture preview instead of the small window.</summary>
    public bool IsPicturePreview => _preview is not null;

    /// <summary>Opened from the preset editor: choosing a quality by eye, without changing the preset itself.</summary>
    public bool IsForPreset { get; }

    [ObservableProperty] private int _quality;

    public IReadOnlyList<Choice<MediaQuality>> VideoQualities { get; }

    [ObservableProperty] private Choice<MediaQuality> _videoQuality;

    public IReadOnlyList<Choice<int>> AudioBitrates { get; }

    [ObservableProperty] private Choice<int> _audioBitrate;

    public IReadOnlyList<Choice<PdfCompression>> PdfLevels { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PdfHint))]
    private Choice<PdfCompression> _pdfLevel;

    public string PdfHint => _loc[HintKey(PdfLevel.Value)];

    /// <summary>What a level does to the text, which only <see cref="PdfCompression.Pages"/> gives up.</summary>
    internal static string HintKey(PdfCompression level) =>
        level == PdfCompression.Pages ? "presets.pdf_compression_hint.Pages" : "presets.pdf_compression_hint";

    /// <summary>"About 30.0 MB (70% smaller)", "Estimating the size…", or why there is none.</summary>
    [ObservableProperty] private string _estimateText = "";

    /// <summary>The estimate in bytes, null while it is worked out or when there is none.</summary>
    [ObservableProperty] private long? _estimatedBytes;

    [ObservableProperty] private bool _isEstimating;

    /// <summary>"Remember for this preset": the settings also go into the preset as saved. Off by default.</summary>
    [ObservableProperty] private bool _remember;

    // The before/after preview.
    public int PictureCount { get; }
    public bool ShowAllEstimate { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CounterText), nameof(CanGoPrev), nameof(CanGoNext))]
    private int _currentIndex;

    public string CounterText => _loc.Format("compression.counter", CurrentIndex + 1, PictureCount);
    public bool CanGoPrev => CurrentIndex > 0;
    public bool CanGoNext => CurrentIndex + 1 < PictureCount;

    public ICommand PrevCommand { get; }
    public ICommand NextCommand { get; }

    [ObservableProperty] private RawCompare _compare = RawCompare.Split;
    [ObservableProperty] private CompareZoom _zoom;
    [ObservableProperty] private double _splitPosition = 0.5;

    [ObservableProperty] private Bitmap? _beforeImage;
    [ObservableProperty] private Bitmap? _afterImage;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AfterLabel), nameof(ThisPictureText), nameof(ThisPictureHint))]
    private long? _exactBytes;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AfterLabel), nameof(ThisPictureHint))]
    private int _exactQuality;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AfterLabel), nameof(ThisPictureText), nameof(ThisPictureHint))]
    private bool _isComputingExact;

    [ObservableProperty] private string? _workingText;
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private bool _isAnimation;

    /// <summary>Top-left pill on the picture: "Original · 1.3 MB".</summary>
    public string BeforeLabel { get; private set; } = "";

    /// <summary>Top-right pill: "Quality 60 · 429 KB" (or "Quality 40 · …" while working).</summary>
    public string AfterLabel => _session is null ? "" :
        !IsComputingExact && ExactBytes is { } bytes ? _loc.Format("compression.compressed_tag", ExactQuality, AskedCompression.SizeText(bytes))
        : _loc.Format("compression.compressed_working_tag", EffectiveQuality);

    /// <summary>The quality really used on this picture before a size limit can lower it.</summary>
    public int EffectiveQuality => _session?.EffectiveQuality(_preset.Image, Quality) ?? Quality;

    public string ThisPictureHeading => _loc["compression.this_picture"];

    /// <summary>The exact size of the picture shown, or that it is being worked out.</summary>
    public string ThisPictureText
    {
        get
        {
            if (IsComputingExact)
                return _loc["compression.working"];
            if (ErrorText is not null)
                return _loc["compression.preview_error"];
            if (_session is null)
                return _loc["compression.unknown"];
            if (ExactBytes is not { } bytes)
                return _loc["compression.too_large"];
            var source = CurrentSourceBytes();
            var smaller = AskedCompression.PercentSmaller(source, bytes);
            if (smaller > 0)
                return _loc.Format("compression.exact", AskedCompression.SizeText(bytes), smaller);
            return OnlyIfSmaller ? _loc["compression.not_smaller_kept"] : _loc.Format("compression.exact_not_smaller", AskedCompression.SizeText(bytes));
        }
    }

    /// <summary>Under the exact size: what it means, and any limit on the preview.</summary>
    public string ThisPictureHint
    {
        get
        {
            if (_session is null || ExactBytes is null)
                return "";
            var hint = _loc["compression.exact_hint"];
            if (ExactQuality < EffectiveQuality)
                hint += " " + _loc["compression.limit_hint"];
            if (IsAnimation)
                hint += " " + _loc["compression.animation_hint"];
            return hint;
        }
    }

    public string AllFilesHeading => _loc.Format("compression.all_files", PictureCount);

    partial void OnQualityChanged(int value)
    {
        if (IsPicturePreview)
        {
            _ = RenderAsync();
            _ = ComputeExactAsync(_fullDelay);
        }
        if (!IsPicturePreview || ShowAllEstimate)
            _ = EstimateAsync(_delay);
    }

    partial void OnVideoQualityChanged(Choice<MediaQuality>? oldValue, Choice<MediaQuality> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => VideoQuality = v))
            _ = EstimateAsync(TimeSpan.Zero);
    }

    partial void OnAudioBitrateChanged(Choice<int>? oldValue, Choice<int> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => AudioBitrate = v))
            _ = EstimateAsync(TimeSpan.Zero);
    }

    partial void OnPdfLevelChanged(Choice<PdfCompression>? oldValue, Choice<PdfCompression> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => PdfLevel = v))
            _ = EstimateAsync(TimeSpan.Zero);
    }

    partial void OnCurrentIndexChanged(int value)
    {
        ((RelayCommand)PrevCommand).NotifyCanExecuteChanged();
        ((RelayCommand)NextCommand).NotifyCanExecuteChanged();
    }

    /// <summary>Steps through the pictures in the drop; the total estimate still covers all of them.</summary>
    private void Navigate(int step)
    {
        if (_preview is null)
            return;
        var next = CurrentIndex + step;
        if (next < 0 || next >= PictureCount)
            return;
        CurrentIndex = next;
        ExactBytes = null;
        IsComputingExact = false;
        WorkingText = null;
        ErrorText = null;
        BeforeImage?.Dispose();
        AfterImage?.Dispose();
        (BeforeImage, AfterImage) = (null, null);
        OnPropertyChanged(nameof(ThisPictureText));
        OnPropertyChanged(nameof(ThisPictureHint));
        _ = LoadAsync();
    }

    partial void OnCompareChanged(RawCompare value) => _ = RenderAsync();

    partial void OnZoomChanged(CompareZoom value) => _ = RenderAsync();

    /// <summary>The settings chosen.</summary>
    public CompressionChoice Result() => new(Quality, VideoQuality.Value, AudioBitrate.Value, PdfLevel.Value);

    /// <summary>The settings chosen, and whether the preset keeps them.</summary>
    public CompressionAnswer Answer() => new(Result(), Remember);

    /// <summary>The estimate for the settings as they are now; one started before it is dropped.</summary>
    internal async Task EstimateAsync(TimeSpan delay)
    {
        _pending?.Cancel();
        var pending = _pending = new CancellationTokenSource();
        var choice = Result();
        IsEstimating = true;
        EstimatedBytes = null;
        EstimateText = _loc["compression.estimating"];
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, pending.Token);
            var estimate = await _estimate(choice, pending.Token);
            if (pending.IsCancellationRequested)
                return;
            EstimatedBytes = estimate;
            EstimateText = Describe(estimate);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!pending.IsCancellationRequested)
                EstimateText = _loc["compression.unknown"];
        }
        finally
        {
            if (pending == _pending)
                IsEstimating = false;
        }
    }

    private string Describe(long? estimate)
    {
        if (estimate is not { } bytes || SourceBytes <= 0)
            return _loc["compression.unknown"];
        var smaller = AskedCompression.PercentSmaller(SourceBytes, bytes);
        if (smaller > 0)
            return _loc.Format("compression.estimate", AskedCompression.SizeText(bytes), smaller);
        return OnlyIfSmaller ? _loc["compression.not_smaller_kept"] : _loc.Format("compression.not_smaller", AskedCompression.SizeText(bytes));
    }

    /// <summary>The area of the compare control, in device-independent pixels, and its display scale.</summary>
    internal void SetViewport(double width, double height, double scaling)
    {
        if (Math.Abs(width - _viewportWidth) < 0.5 && Math.Abs(height - _viewportHeight) < 0.5
            && Math.Abs(scaling - _scaling) < 1e-4)
            return;
        (_viewportWidth, _viewportHeight, _scaling) = (width, height, scaling);
        if (IsPicturePreview)
            _ = RenderAsync();
    }

    /// <summary>Pans the zoomed picture by <paramref name="delta"/> device-independent pixels.</summary>
    internal void Pan(Vector delta)
    {
        if (Zoom == CompareZoom.Fit || _session is null || _viewportWidth <= 0)
            return;
        var scale = ZoomScale();
        if (scale <= 0)
            return;
        PanX = Math.Clamp(PanX - delta.X / (scale * Math.Max(1, _session.OutputWidth)), 0, 1);
        PanY = Math.Clamp(PanY - delta.Y / (scale * Math.Max(1, _session.OutputHeight)), 0, 1);
        _ = RenderAsync();
    }

    /// <summary>Centre of the visible area in the output picture, from 0 to 1.</summary>
    private double PanX { get; set; } = 0.5;
    private double PanY { get; set; } = 0.5;

    private double ZoomScale()
    {
        if (_session is null || _viewportWidth <= 0 || _viewportHeight <= 0)
            return 0;
        return Zoom switch
        {
            CompareZoom.Hundred => 1 / Math.Max(0.01, _scaling),
            CompareZoom.TwoHundred => 2 / Math.Max(0.01, _scaling),
            _ => Math.Min(_viewportWidth / Math.Max(1, _session.OutputWidth), _viewportHeight / Math.Max(1, _session.OutputHeight)),
        };
    }

    private CompressionPreviewSession? OpenSession(string path)
    {
        var open = _preview?.Open ?? CompressionPreviewSession.Open;
        return open(path, _preset, CancellationToken.None);
    }

    private long CurrentSourceBytes()
    {
        var path = _preview?.Files[CurrentIndex];
        return path is not null && File.Exists(path) ? new FileInfo(path).Length : 0;
    }

    private async Task LoadAsync()
    {
        if (_preview is null)
            return;
        _sessionCts?.Cancel();
        var cts = _sessionCts = new CancellationTokenSource();
        var path = _preview.Files[CurrentIndex];
        CompressionPreviewSession? session = null;
        try
        {
            session = await Task.Run(() => OpenSession(path), cts.Token);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            WorkingText = null;
            ErrorText = _loc["compression.preview_error"];
            return;
        }
        if (cts.IsCancellationRequested || _disposed)
        {
            session?.Dispose();
            return;
        }
        var old = _session;
        _session = session;
        old?.Dispose();
        IsAnimation = session?.IsAnimation == true;
        ErrorText = session is null ? _loc["compression.preview_error"] : null;
        WorkingText = null;
        BeforeLabel = _loc.Format("compression.original_tag", AskedCompression.SizeText(CurrentSourceBytes()));
        (PanX, PanY) = (0.5, 0.5);
        OnPropertyChanged(nameof(BeforeLabel));
        OnPropertyChanged(nameof(AfterLabel));
        OnPropertyChanged(nameof(EffectiveQuality));
        OnPropertyChanged(nameof(ThisPictureText));
        OnPropertyChanged(nameof(ThisPictureHint));
        if (session is not null)
        {
            await RenderAsync();
            await ComputeExactAsync(_fullDelay);
        }
    }

    /// <summary>Renders the visible region at the quality currently on the slider, on a worker thread.</summary>
    internal async Task RenderAsync()
    {
        if (_session is not { } session || _viewportWidth <= 0 || _viewportHeight <= 0)
            return;
        _regionCts?.Cancel();
        var cts = _regionCts = new CancellationTokenSource();
        var quality = !IsComputingExact && ExactBytes is not null ? ExactQuality : EffectiveQuality;
        var zoom = Zoom;
        var (viewportW, viewportH, scaling) = (_viewportWidth, _viewportHeight, _scaling);
        var (panX, panY) = (PanX, PanY);
        try
        {
            if (_regionDelay > TimeSpan.Zero)
                await Task.Delay(_regionDelay, cts.Token);
            var (x, y, w, h) = Region(session, viewportW, viewportH, scaling, zoom, panX, panY);
            var (before, after) = await Task.Run(() => session.RenderRegion(_preset, x, y, w, h, quality,
                zoom != CompareZoom.Fit, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _disposed)
            {
                before.Dispose();
                after.Dispose();
                return;
            }
            var beforeBitmap = HideService.ToBitmap(before);
            var afterBitmap = HideService.ToBitmap(after);
            before.Dispose();
            after.Dispose();
            var oldBefore = BeforeImage;
            var oldAfter = AfterImage;
            (BeforeImage, AfterImage) = (beforeBitmap, afterBitmap);
            oldBefore?.Dispose();
            oldAfter?.Dispose();
            ErrorText = null;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!cts.IsCancellationRequested)
                ErrorText = _loc["compression.preview_error"];
        }
    }

    /// <summary>The visible box in output pixels, from the zoom level, viewport and pan.</summary>
    private static (int X, int Y, int Width, int Height) Region(CompressionPreviewSession session,
        double viewportW, double viewportH, double scaling, CompareZoom zoom, double panX, double panY)
    {
        double scale = zoom switch
        {
            CompareZoom.Hundred => 1 / Math.Max(0.01, scaling),
            CompareZoom.TwoHundred => 2 / Math.Max(0.01, scaling),
            _ => Math.Min(viewportW / Math.Max(1, session.OutputWidth), viewportH / Math.Max(1, session.OutputHeight)),
        };
        var viewW = Math.Max(1, viewportW / scale);
        var viewH = Math.Max(1, viewportH / scale);
        var x = (int)Math.Clamp(Math.Round(panX * session.OutputWidth - viewW / 2), 0, Math.Max(0, session.OutputWidth - viewW));
        var y = (int)Math.Clamp(Math.Round(panY * session.OutputHeight - viewH / 2), 0, Math.Max(0, session.OutputHeight - viewH));
        var w = (int)Math.Max(1, Math.Round(Math.Min(viewW, session.OutputWidth - x)));
        var h = (int)Math.Max(1, Math.Round(Math.Min(viewH, session.OutputHeight - y)));
        return (x, y, w, h);
    }

    /// <summary>
    /// Encodes the whole picture once the slider rests to show its exact size and the quality really used. A newer
    /// position replaces the one waiting; the old picture stays on screen until the new one is ready.
    /// </summary>
    internal async Task ComputeExactAsync(TimeSpan delay)
    {
        if (_session is null)
            return;
        _fullCts?.Cancel();
        var cts = _fullCts = new CancellationTokenSource();
        var applied = AskedCompression.Apply(_preset, Result());
        IsComputingExact = true;
        WorkingText = _loc["compression.working"];
        OnPropertyChanged(nameof(AfterLabel));
        OnPropertyChanged(nameof(ThisPictureText));
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cts.Token);
            if (cts.IsCancellationRequested || _disposed)
                return;
            var result = await Task.Run(() => _session?.EncodeFull(applied, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _disposed || result is null)
                return;
            ExactBytes = result.Bytes;
            ExactQuality = result.Quality;
            IsComputingExact = false;
            WorkingText = null;
            if (result.Bytes is not null)
                await RenderAsync();
            else
                ErrorText = null;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!cts.IsCancellationRequested)
            {
                IsComputingExact = false;
                WorkingText = null;
                ErrorText = _loc["compression.preview_error"];
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        CancelAndDispose(ref _pending);
        CancelAndDispose(ref _sessionCts);
        CancelAndDispose(ref _regionCts);
        CancelAndDispose(ref _fullCts);
        _session?.Dispose();
        _session = null;
        BeforeImage?.Dispose();
        AfterImage?.Dispose();
        BeforeImage = null;
        AfterImage = null;
    }

    private static void CancelAndDispose(ref CancellationTokenSource? field)
    {
        var cts = field;
        field = null;
        if (cts is null)
            return;
        cts.Cancel();
        cts.Dispose();
    }
}
