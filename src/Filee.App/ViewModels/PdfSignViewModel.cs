// "Sign PDF" window (#2290): signatures drawn, typed or taken from a photo are placed on the pages of a PDF and saved
// into a new file. The original is never written, whatever the preset's output rule says, and the signature itself is
// kept nowhere: it lives as long as the window.

using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Pdf;
using Filee.Engines.Pdf.Signing;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>A signature put on one page, where it is in fractions of the page as shown (0, 0 is the top left).</summary>
public sealed partial class SignaturePlacement(int pageIndex, RectD bounds, SignatureArt art) : ObservableObject
{
    public int PageIndex { get; } = pageIndex;

    [ObservableProperty]
    private RectD _bounds = bounds;

    [ObservableProperty]
    private SignatureArt _art = art;

    public PlacedSignature ToPlaced() => new(PageIndex, Bounds, Art);
}

public sealed partial class PdfSignViewModel : ObservableObject, IDisposable
{
    /// <summary>How wide a new signature is, as a part of the page's width, unless that makes it too tall.</summary>
    internal const double NewWidth = 0.3;

    /// <summary>How tall a new signature may be, as a part of the page's height.</summary>
    internal const double NewMaxHeight = 0.15;

    /// <summary>The smallest a signature can be made, as a part of the page's width or height.</summary>
    internal const double MinSize = 0.02;

    /// <summary>How large a page is rendered while it fits the window, in pixels along its longest side.</summary>
    internal const int PreviewSize = 1600;

    /// <summary>The most a zoomed-in page is rendered at: about 350 dpi for an A4 page, under 50 MB.</summary>
    internal const int MaxPreviewSize = 4096;

    /// <summary>The page fills the room it has at 1 and can be shown four times as large.</summary>
    internal const double MinZoom = 1, MaxZoom = 4;

    /// <summary>One press of a zoom button or key.</summary>
    internal const double ZoomStep = 1.25;

    private readonly Preset _preset;
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly ILogger? _log;
    private PdfPreviewSource? _source;
    private int _previewRequest;
    private int _previewSize = PreviewSize;
    private bool _closed;

    public PdfSignViewModel(string file, Preset preset, ILocalizer loc, UserDataStore store, ILogger? log = null)
    {
        SourcePath = file;
        _preset = preset;
        _loc = loc;
        _store = store;
        _log = log;
        Placements.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(PagePlacements));
        };
    }

    /// <summary>The PDF being signed. It is only read.</summary>
    public string SourcePath { get; }

    public string FileName => Path.GetFileName(SourcePath);

    /// <summary>Every signature placed, on any page.</summary>
    public ObservableCollection<SignaturePlacement> Placements { get; } = [];

    /// <summary>The signatures on the page shown.</summary>
    public IReadOnlyList<SignaturePlacement> PagePlacements => [.. Placements.Where(p => p.PageIndex == PageIndex)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _pageCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageText))]
    [NotifyPropertyChangedFor(nameof(PagePlacements))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _pageIndex;

    public string PageText => PageCount == 0 ? "" : _loc.Format("pdf_sign.page", PageIndex + 1, PageCount);

    /// <summary>The page shown, as it is displayed: rotated and cropped.</summary>
    [ObservableProperty]
    private Bitmap? _pagePreview;

    /// <summary>The page's width over its height, as it is displayed.</summary>
    [ObservableProperty]
    private double _pageAspect = 1 / Math.Sqrt(2);

    [ObservableProperty]
    private bool _isPageLoading;

    /// <summary>How large the page is shown: 1 fits the room it has, 2 twice that.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    [NotifyCanExecuteChangedFor(nameof(ZoomInCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomOutCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomFitCommand))]
    private double _zoom = MinZoom;

    public string ZoomText => _loc.Format("pdf_sign.zoom_level", (int)Math.Round(Zoom * 100));

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveSelectedCommand))]
    private SignaturePlacement? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlueInk))]
    [NotifyPropertyChangedFor(nameof(IsBlackInk))]
    private InkColor _ink = InkColor.Blue;

    public bool IsBlueInk
    {
        get => Ink == InkColor.Blue;
        set
        {
            if (value)
                Ink = InkColor.Blue;
        }
    }

    public bool IsBlackInk
    {
        get => Ink == InkColor.Black;
        set
        {
            if (value)
                Ink = InkColor.Black;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _status;

    public bool HasStatus => !string.IsNullOrEmpty(Status);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isBusy;

    public bool CanSave => !IsBusy && Placements.Count > 0;

    /// <summary>Opens the PDF and shows its first page.</summary>
    public async Task LoadAsync()
    {
        IsPageLoading = true;
        try
        {
            _source = await Task.Run(() => PdfPreviewSource.Open(SourcePath));
            if (_closed)
                return;
            PageCount = _source.PageCount;
            await ShowPageAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not open {Path} to sign it", SourcePath);
            Status = _loc.Format("pdf_sign.unreadable", FileName);
            IsPageLoading = false;
        }
    }

    partial void OnPageIndexChanged(int value)
    {
        Selected = null;
        _ = ShowPageAsync();
    }

    /// <summary>Keeps a zoom asked for within <see cref="MinZoom"/> and <see cref="MaxZoom"/>.</summary>
    internal static double ClampZoom(double zoom) =>
        double.IsFinite(zoom) ? Math.Clamp(zoom, MinZoom, MaxZoom) : MinZoom;

    /// <summary>Shows the page at <paramref name="zoom"/>, kept within the limits.</summary>
    public void ZoomTo(double zoom) => Zoom = ClampZoom(zoom);

    private bool CanZoomIn() => Zoom < MaxZoom;

    private bool CanZoomOut() => Zoom > MinZoom;

    [RelayCommand(CanExecute = nameof(CanZoomIn))]
    private void ZoomIn() => ZoomTo(Zoom * ZoomStep);

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    private void ZoomOut() => ZoomTo(Zoom / ZoomStep);

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    private void ZoomFit() => ZoomTo(MinZoom);

    /// <summary>
    /// Renders the page again for <paramref name="pixels"/> on screen along its longest side (call it once the zoom has
    /// settled), between <see cref="PreviewSize"/> and <see cref="MaxPreviewSize"/>. It only does so when the page
    /// would come out clearly sharper, or when zooming back out lets go of a much larger picture.
    /// </summary>
    public Task RenderForAsync(int pixels)
    {
        var size = Math.Clamp(pixels, PreviewSize, MaxPreviewSize);
        var worth = size > _previewSize ? size >= _previewSize * 1.15 : size <= _previewSize / 2;
        if (!worth)
            return Task.CompletedTask;
        _previewSize = size;
        return ShowPageAsync(quietly: true);
    }

    /// <summary>The size the page is rendered at, along its longest side.</summary>
    internal int RenderedSize => _previewSize;

    partial void OnInkChanged(InkColor value)
    {
        // The ink chosen goes for the signature being placed as well as the next one.
        if (Selected is { } selected)
            selected.Art = selected.Art.WithInk(value);
    }

    // Quietly: the page is already shown and only becomes sharper, so "Loading" isn't put over it.
    private async Task ShowPageAsync(bool quietly = false)
    {
        if (_source is null || _closed)
            return;
        var request = Interlocked.Increment(ref _previewRequest);
        var index = PageIndex;
        var size = _previewSize;
        if (!quietly)
            IsPageLoading = true;
        try
        {
            // 150 dpi is enough to fit the window; zoomed in, the size alone sets how sharp it gets.
            var preview = await Task.Run(() => _source.Preview(index, size, maxDpi: size > PreviewSize ? 600 : 150));
            if (request != _previewRequest || _closed)
                return;
            using var stream = new MemoryStream(preview.Png);
            var previous = PagePreview;
            PagePreview = new Bitmap(stream);
            PageAspect = (double)preview.Width / preview.Height;
            previous?.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not show page {Page} of {Path}", index + 1, SourcePath);
        }
        finally
        {
            if (request == _previewRequest)
                IsPageLoading = false;
        }
    }

    private bool CanGoBack() => PageIndex > 0;

    private bool CanGoForward() => PageIndex < PageCount - 1;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void PreviousPage() => PageIndex--;

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void NextPage() => PageIndex++;

    /// <summary>Puts a new signature in the middle of the page shown and selects it.</summary>
    public SignaturePlacement Place(SignatureArt art)
    {
        var placement = new SignaturePlacement(PageIndex, NewBounds(art, PageAspect), art.WithInk(Ink));
        Placements.Add(placement);
        Selected = placement;
        Status = null;
        return placement;
    }

    /// <summary>Where a new signature goes: centred, as wide as <see cref="NewWidth"/> unless too tall, unstretched.</summary>
    internal static RectD NewBounds(SignatureArt art, double pageAspect)
    {
        // Heights are fractions of the page's height, which is 1 / pageAspect page widths.
        var artAspect = art.Width / art.Height;
        var width = NewWidth;
        var height = width / artAspect * pageAspect;
        if (height > NewMaxHeight)
        {
            height = NewMaxHeight;
            width = height * artAspect / pageAspect;
        }
        return new((1 - width) / 2, (1 - height) / 2, width, height);
    }

    /// <summary>Moves or resizes a signature, kept within its page.</summary>
    public void Move(SignaturePlacement placement, RectD bounds) => placement.Bounds = Fit(bounds);

    internal static RectD Fit(RectD bounds)
    {
        var width = Math.Clamp(bounds.Width, MinSize, 1);
        var height = Math.Clamp(bounds.Height, MinSize, 1);
        return new(Math.Clamp(bounds.X, 0, 1 - width), Math.Clamp(bounds.Y, 0, 1 - height), width, height);
    }

    private bool HasSelected() => Selected is not null;

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void RemoveSelected()
    {
        if (Selected is { } selected)
            Placements.Remove(selected);
        Selected = null;
    }

    /// <summary>
    /// Saves a signed copy next to the original (or where the preset says), never over it. Returns true when the
    /// copy was written.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (IsBusy)
            return false;
        if (Placements.Count == 0)
        {
            Status = _loc["pdf_sign.nothing_placed"];
            return false;
        }
        var applied = _store.Settings.WithDefaultOutput(_preset);
        var output = ResolveOutput(applied, SourcePath, _loc.DisplayName(applied), File.Exists);
        if (output is null)
        {
            Status = _loc["toast.skipped"];
            return false;
        }

        IsBusy = true;
        Status = _loc["pdf_sign.saving"];
        try
        {
            var folder = Path.GetDirectoryName(output);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            var signatures = Placements.Select(p => p.ToPlaced()).ToList();
            await Task.Run(() => PdfSignatureStamper.Stamp(SourcePath, output, signatures));
            PreserveDates(output, applied);
            _store.AddHistory(new HistoryEntry
            {
                JobId = Guid.NewGuid().ToString("N")[..10],
                FinishedAt = DateTime.Now,
                PresetId = _preset.Id,
                PresetName = _loc.DisplayName(_preset),
                State = JobState.Completed,
                Sources = [SourcePath],
                Outputs = [output],
            });
            Status = _loc.Format("pdf_sign.saved", Path.GetFileName(output));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not save signed PDF");
            Status = _loc["error.conversion_failed"];
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Where the signed copy goes. The output rule is followed for the folder and name, but nothing in it may touch
    /// the original: replacing, trashing or moving it is turned off, and a name that comes out as the original's
    /// gets a number instead.
    /// </summary>
    internal static string? ResolveOutput(Preset applied, string source, string presetName, Func<string, bool> exists)
    {
        var rule = applied.Clone().Output;
        rule.ReplaceOriginal = false;
        rule.TrashOriginalAfterConvert = false;
        rule.MoveInsteadOfCopy = false;
        rule.AskEveryTime = false;
        rule.ZipResult = false;
        rule.OnlyIfSmaller = false;
        var tokens = new OutputPathResolver.Tokens(source, presetName, 1, DateTime.Now);
        var output = OutputPathResolver.Resolve(rule, tokens, "pdf", exists);
        if (output is not null && SamePath(output, source))
        {
            rule.Conflict = ConflictPolicy.Rename;
            output = OutputPathResolver.Resolve(rule, tokens, "pdf", path => SamePath(path, source) || exists(path));
        }
        return output is null || SamePath(output, source) ? null : output;
    }

    private static bool SamePath(string a, string b) =>
        FileSystemPaths.Comparer.Equals(Path.GetFullPath(a), Path.GetFullPath(b));

    private void PreserveDates(string output, Preset preset)
    {
        if (!preset.Output.KeepDates && !_store.Settings.KeepFileDates)
            return;
        try
        {
            File.SetCreationTimeUtc(output, File.GetCreationTimeUtc(SourcePath));
            File.SetLastWriteTimeUtc(output, File.GetLastWriteTimeUtc(SourcePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogDebug(ex, "Could not preserve file timestamps for {Path}", output);
        }
    }

    public void Dispose()
    {
        if (_closed)
            return;
        _closed = true;
        Interlocked.Increment(ref _previewRequest);
        PagePreview?.Dispose();
        PagePreview = null;
        Placements.Clear();
    }
}
