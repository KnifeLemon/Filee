// State for the Excel → PDF print studio: a non-destructive plan per sheet and previews rendered by the same engine
// as the final PDF (Filee's sheet printer, or LibreOffice when chosen: SpreadsheetPrintService). The thumbnail strip
// only renders the pages its list shows (RequestThumbnail) and lets go of those it scrolls away from
// (ReleaseThumbnail); a caption under the preview names the engine that drew it.

using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Office.Sheets;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

public sealed record SpreadsheetChoice<T>(T Value, string Label);

public sealed partial class SpreadsheetPreviewPage(int number) : ObservableObject, IDisposable
{
    public int Number { get; } = number;
    [ObservableProperty] private Bitmap? _thumbnail;
    public void Dispose()
    {
        var thumbnail = Thumbnail;
        Thumbnail = null;
        thumbnail?.Dispose();
    }
}

public sealed partial class SpreadsheetSheetPlan : ObservableObject
{
    private readonly Action _changed;
    private readonly ILocalizer _loc;
    private bool _suppressChanges;
    private bool _writePrintArea;
    public SpreadsheetSheetPlan(SpreadsheetSheetInfo sheet, ILocalizer loc, Action changed,
        SpreadsheetPrintRegion? initial = null, string? name = null, bool isAddedRegion = false)
    {
        Sheet = sheet;
        _loc = loc;
        _changed = changed;
        Name = name ?? sheet.Name;
        var source = initial ?? SpreadsheetPrintRegion.FromSource(sheet);
        _range = source.Range;
        _paper = source.Paper;
        _orientation = source.Orientation;
        _scaleMode = source.ScaleMode;
        _scalePercent = source.ScalePercent;
        _fitWidth = source.FitWidth;
        _fitHeight = source.FitHeight;
        _order = source.Order;
        _marginLeftMm = source.MarginLeftMm;
        _marginRightMm = source.MarginRightMm;
        _marginTopMm = source.MarginTopMm;
        _marginBottomMm = source.MarginBottomMm;
        _keepManualBreaks = source.KeepManualBreaks;
        _writePrintArea = isAddedRegion || source.WritePrintArea;
        IsAddedRegion = isAddedRegion;
    }

    public SpreadsheetSheetInfo Sheet { get; }
    public string Name { get; }
    public bool IsAddedRegion { get; }
    public string SourceSummary => $"{Sheet.UsedRange} · {Sheet.UsedRows} × {Sheet.UsedColumns}";
    public bool HasWarning => ScaleMode == SpreadsheetScaleMode.Source
        && (Sheet.HasSuspiciousScale || Sheet.HasWideUnboundedRange);
    public string Warning => !HasWarning ? "" : Sheet.HasSuspiciousScale
        ? _loc.Format("sheet_studio.warning_scale", Sheet.PageSetup.ScalePercent ?? 0)
        : Sheet.HasWideUnboundedRange ? _loc["sheet_studio.warning_wide"] : "";

    [ObservableProperty] private bool _included = true;
    [ObservableProperty] private string _range;
    [ObservableProperty] private SpreadsheetPaper _paper;
    [ObservableProperty] private SpreadsheetPageOrientation _orientation;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning), nameof(Warning))]
    private SpreadsheetScaleMode _scaleMode;
    [ObservableProperty] private int _scalePercent;
    [ObservableProperty] private int _fitWidth;
    [ObservableProperty] private int _fitHeight;
    [ObservableProperty] private SpreadsheetPageOrder _order;
    [ObservableProperty] private double _marginLeftMm;
    [ObservableProperty] private double _marginRightMm;
    [ObservableProperty] private double _marginTopMm;
    [ObservableProperty] private double _marginBottomMm;
    [ObservableProperty] private bool _includeHidden;
    [ObservableProperty] private bool _keepManualBreaks;

    partial void OnIncludedChanged(bool value) => _changed();
    partial void OnRangeChanged(string value)
    {
        if (!_suppressChanges)
            _writePrintArea = true;
        _changed();
    }
    partial void OnPaperChanged(SpreadsheetPaper value) => _changed();
    partial void OnOrientationChanged(SpreadsheetPageOrientation value) => _changed();
    partial void OnScaleModeChanged(SpreadsheetScaleMode value) => _changed();
    partial void OnScalePercentChanged(int value) => _changed();
    partial void OnFitWidthChanged(int value) => _changed();
    partial void OnFitHeightChanged(int value) => _changed();
    partial void OnOrderChanged(SpreadsheetPageOrder value) => _changed();
    partial void OnMarginLeftMmChanged(double value) => _changed();
    partial void OnMarginRightMmChanged(double value) => _changed();
    partial void OnMarginTopMmChanged(double value) => _changed();
    partial void OnMarginBottomMmChanged(double value) => _changed();
    partial void OnIncludeHiddenChanged(bool value) => _changed();
    partial void OnKeepManualBreaksChanged(bool value) => _changed();

    public SpreadsheetPrintRegion ToRegion() => new(Sheet, Range.Trim(), Paper, Orientation, ScaleMode,
        ScalePercent, FitWidth, FitHeight, Order, MarginLeftMm, MarginRightMm, MarginTopMm, MarginBottomMm,
        IncludeHidden, KeepManualBreaks, _writePrintArea);

    public void SetRangeExplicitly(string range)
    {
        _writePrintArea = true;
        if (Range == range)
            _changed();
        else
            Range = range;
    }

    public void Reset()
    {
        var source = SpreadsheetPrintRegion.FromSource(Sheet);
        _suppressChanges = true;
        try
        {
            Range = source.Range;
            Paper = source.Paper;
            Orientation = source.Orientation;
            ScaleMode = source.ScaleMode;
            ScalePercent = source.ScalePercent;
            FitWidth = source.FitWidth;
            FitHeight = source.FitHeight;
            Order = source.Order;
            MarginLeftMm = source.MarginLeftMm;
            MarginRightMm = source.MarginRightMm;
            MarginTopMm = source.MarginTopMm;
            MarginBottomMm = source.MarginBottomMm;
            IncludeHidden = source.IncludeHidden;
            KeepManualBreaks = source.KeepManualBreaks;
            _writePrintArea = source.WritePrintArea;
        }
        finally { _suppressChanges = false; }
        _changed();
    }
}

public sealed partial class SpreadsheetPrintStudioViewModel : ObservableObject, IDisposable
{
    private readonly SpreadsheetPrintService _service;
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly ILogger? _log;
    private readonly string _file;
    private SpreadsheetWorkbookInfo? _workbook;
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _pageCancellation;
    private CancellationTokenSource? _exportCancellation;
    private SpreadsheetRenderedRegion? _rendered;
    private CancellationTokenSource? _thumbnailCancellation;
    private readonly List<SpreadsheetPreviewPage> _wantedThumbnails = [];
    /// <summary>The pages the strip has items for: only these keep (or get) a thumbnail.</summary>
    private readonly HashSet<SpreadsheetPreviewPage> _shownPages = [];
    /// <summary>The region whose thumbnails are being rendered; null when none are.</summary>
    private SpreadsheetRenderedRegion? _thumbnailsFor;
    private bool _closed;

    /// <summary>Thumbnails rendered per PDFium document load.</summary>
    private const int ThumbnailBatch = 8;

    public SpreadsheetPrintStudioViewModel(string file, SpreadsheetPrintService service, ILocalizer loc, UserDataStore store,
        ILogger<SpreadsheetPrintStudioViewModel>? log = null)
    {
        _service = service;
        _loc = loc;
        _store = store;
        _log = log;
        _file = file;
        Papers = SpreadsheetPaper.All.Select(paper => new SpreadsheetChoice<SpreadsheetPaper>(paper,
            paper == SpreadsheetPaper.Source ? loc["sheet_studio.from_workbook"] : paper.Name)).ToArray();
        Orientations =
        [
            new(SpreadsheetPageOrientation.Source, loc["sheet_studio.from_workbook"]),
            new(SpreadsheetPageOrientation.Portrait, loc["sheet_studio.portrait"]),
            new(SpreadsheetPageOrientation.Landscape, loc["sheet_studio.landscape"]),
        ];
        ScaleModes =
        [
            new(SpreadsheetScaleMode.Source, loc["sheet_studio.from_workbook"]),
            new(SpreadsheetScaleMode.FitToPages, loc["sheet_studio.fit_pages"]),
            new(SpreadsheetScaleMode.Percent, loc["sheet_studio.exact_scale"]),
        ];
        PageOrders =
        [
            new(SpreadsheetPageOrder.Source, loc["sheet_studio.from_workbook"]),
            new(SpreadsheetPageOrder.DownThenOver, loc["sheet_studio.down_over"]),
            new(SpreadsheetPageOrder.OverThenDown, loc["sheet_studio.over_down"]),
        ];
        FileName = Path.GetFileName(file);
        IsBusy = true;
        Status = loc["sheet_studio.rendering"];
        Initialization = InitializeAsync();
    }

    private const string PresetId = "tool-sheet-studio";

    public string FileName { get; }
    internal Task Initialization { get; }
    public ObservableCollection<SpreadsheetSheetPlan> Sheets { get; } = [];
    public ObservableCollection<SpreadsheetPreviewPage> Pages { get; } = [];
    public IReadOnlyList<SpreadsheetChoice<SpreadsheetPaper>> Papers { get; private set; } = [];
    public IReadOnlyList<SpreadsheetChoice<SpreadsheetPageOrientation>> Orientations { get; private set; } = [];
    public IReadOnlyList<SpreadsheetChoice<SpreadsheetScaleMode>> ScaleModes { get; private set; } = [];
    public IReadOnlyList<SpreadsheetChoice<SpreadsheetPageOrder>> PageOrders { get; private set; } = [];

    [ObservableProperty] private SpreadsheetSheetPlan? _selectedSheet;
    [ObservableProperty] private SpreadsheetPreviewPage? _selectedPage;
    [ObservableProperty] private Bitmap? _previewImage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isExporting;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private double _exportProgress;
    [ObservableProperty] private bool _onePdfPerSheet;

    /// <summary>Which engine drew the preview (the built-in sheet printer or LibreOffice); empty before the first one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewEngine))]
    private string _previewEngine = "";

    public bool HasPreviewEngine => PreviewEngine.Length > 0;

    /// <summary>What the printer left out of the previewed or exported pages (charts, …); empty when nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _notice = "";

    public bool HasNotice => Notice.Length > 0;

    public bool CanExport => _workbook is not null && !IsBusy && !IsExporting && Sheets.Any(sheet => sheet.Included);
    public bool CanRemoveSelectedRegion => SelectedSheet is { } selected
        && selected.IsAddedRegion;

    partial void OnSelectedSheetChanged(SpreadsheetSheetPlan? value)
    {
        OnPropertyChanged(nameof(CanRemoveSelectedRegion));
        SchedulePreview();
    }
    partial void OnSelectedPageChanged(SpreadsheetPreviewPage? value) => ScheduleLargePreview(value);
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanExport));
    partial void OnIsExportingChanged(bool value) => OnPropertyChanged(nameof(CanExport));

    [RelayCommand]
    private void UseContentRange()
    {
        if (SelectedSheet is { } selected)
            selected.SetRangeExplicitly(selected.Sheet.UsedRange);
    }

    [RelayCommand]
    private void ResetSheet()
    {
        if (SelectedSheet is not { } selected)
            return;
        selected.Reset();
    }

    [RelayCommand]
    private void ApplySuggestedFix()
    {
        if (SelectedSheet is not { } selected)
            return;
        selected.SetRangeExplicitly(selected.Sheet.UsedRange);
        selected.ScaleMode = SpreadsheetScaleMode.FitToPages;
        selected.FitWidth = selected.Sheet.UsedColumns > 60 ? 2 : 1;
        selected.FitHeight = 0;
        if (selected.Sheet.UsedColumns > 20)
            selected.Orientation = SpreadsheetPageOrientation.Landscape;
        if (selected.Paper == SpreadsheetPaper.Source)
            selected.Paper = selected.Sheet.PageSetup.Paper == SpreadsheetPaper.Source
                ? SpreadsheetPaper.A4 : selected.Sheet.PageSetup.Paper;
        selected.KeepManualBreaks = false;
    }

    [RelayCommand]
    private void AddRegion()
    {
        if (SelectedSheet is not { } selected)
            return;
        var number = Sheets.Count(item => item.Sheet.Index == selected.Sheet.Index) + 1;
        var duplicate = new SpreadsheetSheetPlan(selected.Sheet, _loc, SchedulePreview, selected.ToRegion(),
            _loc.Format("sheet_studio.region_name", selected.Sheet.Name, number), isAddedRegion: true);
        var index = Sheets.IndexOf(selected) + 1;
        Sheets.Insert(index, duplicate);
        SelectedSheet = duplicate;
        OnPropertyChanged(nameof(CanRemoveSelectedRegion));
    }

    [RelayCommand]
    private void RemoveRegion()
    {
        if (SelectedSheet is not { IsAddedRegion: true } selected)
            return;
        var index = Sheets.IndexOf(selected);
        Sheets.Remove(selected);
        SelectedSheet = Sheets[Math.Min(index, Sheets.Count - 1)];
        OnPropertyChanged(nameof(CanRemoveSelectedRegion));
    }

    [RelayCommand]
    private void MoveRegionUp() => MoveRegion(-1);

    [RelayCommand]
    private void MoveRegionDown() => MoveRegion(1);

    private void MoveRegion(int direction)
    {
        if (SelectedSheet is not { } selected)
            return;
        var index = Sheets.IndexOf(selected);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= Sheets.Count)
            return;
        Sheets.Move(index, target);
        SelectedSheet = selected;
    }

    public async Task ExportAsync(string outputPath)
    {
        if (IsExporting || _workbook is null)
            return;
        var regions = Sheets.Where(sheet => sheet.Included).Select(sheet => sheet.ToRegion()).ToArray();
        if (regions.Any(region => !SpreadsheetPrintInspector.IsValidRange(region.Range)))
        {
            Status = _loc["sheet_studio.invalid_range"];
            return;
        }
        IsExporting = true;
        _previewCancellation?.Cancel();
        _pageCancellation?.Cancel();
        _exportCancellation = new CancellationTokenSource();
        ExportProgress = 0;
        var onePerSheet = OnePdfPerSheet;
        Status = _loc[onePerSheet ? "sheet_studio.exporting_each" : "sheet_studio.exporting"];
        try
        {
            var progress = new Progress<double>(value => ExportProgress = value * 100);
            // The tool's own output setting, as for every other Filee output; Rename when it was never changed.
            var conflict = _store.FindPreset(PresetId)?.Output.Conflict ?? ConflictPolicy.Rename;
            var notices = new List<string>();
            LeftOutNotice? leftOut = null;
            var outputs = await _service.ExportAsync(_workbook, regions, outputPath, onePerSheet, conflict, progress,
                notices.Add, notice => leftOut = notice, _exportCancellation.Token);
            Notice = NoticeText(notices, leftOut);
            if (outputs.Count == 0)
            {
                Status = _loc["toast.skipped"];
                return;
            }
            Status = outputs.Count == 1
                ? _loc.Format("sheet_studio.exported", Path.GetFileName(outputs[0]))
                : _loc.Format("sheet_studio.exported_files", outputs.Count);
            try
            {
                _store.AddHistory(new HistoryEntry
                {
                    JobId = Guid.NewGuid().ToString("N")[..12],
                    FinishedAt = DateTime.Now,
                    PresetId = PresetId,
                    PresetName = _loc["preset.sheet_studio"],
                    State = JobState.Completed,
                    Sources = [_workbook.Path],
                    Outputs = [.. outputs],
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The PDFs are already safely in place; a history write must not turn that success into an error.
                _log?.LogWarning(ex, "Could not record spreadsheet studio export in history");
            }
        }
        catch (OperationCanceledException)
        {
            Status = _loc["common.cancel"];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not export spreadsheet print plan for {File}", _workbook.Path);
            Status = FailureStatus(ex);
        }
        finally
        {
            IsExporting = false;
            _exportCancellation?.Dispose();
            _exportCancellation = null;
            if (!_closed)
                SchedulePreview();
        }
    }

    public void CancelExport() => _exportCancellation?.Cancel();

    /// <summary>The usual reasoned error for a refused workbook (too large, too complex), else "conversion failed".</summary>
    private string FailureStatus(Exception ex) => ex.GetBaseException() is ConversionRefusedException refused
        ? FailureText.Reason(_loc, refused.ErrorKey, refused.Detail)
        : _loc["error.conversion_failed"];

    private string NoticeText(IEnumerable<string> keys, LeftOutNotice? leftOut)
    {
        var sentences = keys.Distinct().Select(key => _loc[key]);
        return string.Join(" ", leftOut is null ? sentences : sentences.Append(_loc.LeftOut(leftOut)));
    }

    private void SchedulePreview()
    {
        OnPropertyChanged(nameof(CanExport));
        if (_closed || IsExporting || _workbook is null || SelectedSheet is null)
            return;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _pageCancellation?.Cancel();
        _pageCancellation?.Dispose();
        _pageCancellation = null;
        IsBusy = false;
        _previewCancellation = new CancellationTokenSource();
        _ = PreviewAfterDelayAsync(SelectedSheet, _previewCancellation.Token);
    }

    private async Task PreviewAfterDelayAsync(SpreadsheetSheetPlan sheet, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(350, cancellationToken);
            if (!SpreadsheetPrintInspector.IsValidRange(sheet.Range))
            {
                Status = _loc["sheet_studio.invalid_range"];
                return;
            }
            IsBusy = true;
            Status = _loc["sheet_studio.rendering"];
            var engine = _service.EngineFor(_workbook!);
            var rendered = await _service.RenderAsync(_workbook!, sheet.ToRegion(), cancellationToken);
            if (_closed || cancellationToken.IsCancellationRequested)
            {
                SpreadsheetPrintService.Release(rendered);
                return;
            }
            ClearPages();
            SpreadsheetPrintService.Release(_rendered);
            _rendered = rendered;
            _thumbnailCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            for (var pageNumber = 1; pageNumber <= rendered.Preview.PageCount; pageNumber++)
                Pages.Add(new SpreadsheetPreviewPage(pageNumber));
            SelectedPage = Pages.FirstOrDefault();
            Status = _loc.Format("sheet_studio.page_count", Pages.Count);
            Notice = NoticeText(rendered.Notices, rendered.LeftOut);
            PreviewEngine = EngineCaption(engine);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not render spreadsheet preview for {File}", _file);
            Status = FailureStatus(ex);
            Notice = "";
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
                IsBusy = false;
        }
    }

    /// <summary>The caption naming the engine that drew the preview.</summary>
    private string EngineCaption(SpreadsheetPrintEngine? engine) => engine switch
    {
        SpreadsheetPrintEngine.BuiltIn => _loc["sheet_studio.drawn_by_builtin"],
        SpreadsheetPrintEngine.LibreOffice => _loc["sheet_studio.drawn_by_libreoffice"],
        _ => "",
    };

    private async Task InitializeAsync()
    {
        try
        {
            var workbook = await Task.Run(() => _service.Inspect(_file));
            if (_closed)
                return;
            _workbook = workbook;
            foreach (var sheet in workbook.Sheets.Where(sheet => !sheet.IsHidden))
                Sheets.Add(new SpreadsheetSheetPlan(sheet, _loc, SchedulePreview));
            SelectedSheet = Sheets.FirstOrDefault();
            if (SelectedSheet is null)
                Status = _loc["error.unsupported_source"];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not inspect spreadsheet {File}", _file);
            Status = _loc["error.conversion_failed"];
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanExport));
        }
    }

    /// <summary>
    /// Asks for the thumbnail of a page the strip shows (its list realised the page's item): a long sheet's hundreds
    /// of pages are only rendered as they scroll into view, a few at a time.
    /// </summary>
    public void RequestThumbnail(SpreadsheetPreviewPage page)
    {
        _shownPages.Add(page);
        if (_closed || page.Thumbnail is not null || _rendered is not { } rendered
            || _thumbnailCancellation is not { IsCancellationRequested: false } cancellation
            || !Pages.Contains(page) || _wantedThumbnails.Contains(page))
            return;
        _wantedThumbnails.Add(page);
        if (_thumbnailsFor != rendered)
            _ = LoadThumbnailsAsync(rendered, cancellation.Token);
    }

    /// <summary>
    /// Lets go of the thumbnail of a page the strip no longer shows (its list cleared the page's item), so scrolling
    /// through a long sheet keeps only the pages in view in memory; it is rendered again when it comes back.
    /// </summary>
    public void ReleaseThumbnail(SpreadsheetPreviewPage page)
    {
        _shownPages.Remove(page);
        _wantedThumbnails.Remove(page);
        var old = page.Thumbnail;
        page.Thumbnail = null;
        old?.Dispose();
    }

    private async Task LoadThumbnailsAsync(SpreadsheetRenderedRegion rendered, CancellationToken cancellationToken)
    {
        _thumbnailsFor = rendered;
        try
        {
            while (_wantedThumbnails.Count > 0 && !_closed && !cancellationToken.IsCancellationRequested
                   && _rendered == rendered)
            {
                var batch = _wantedThumbnails.Take(ThumbnailBatch).ToArray();
                _wantedThumbnails.RemoveRange(0, batch.Length);
                var numbers = batch.Select(page => page.Number).ToArray();
                var bitmaps = await Task.Run(() => rendered.Preview.RenderThumbnails(220, numbers, cancellationToken)
                    .Select(page =>
                    {
                        using var stream = new MemoryStream(page.Png, writable: false);
                        return (page.PageNumber, Image: new Bitmap(stream));
                    }).ToArray(), cancellationToken);
                foreach (var (pageNumber, bitmap) in bitmaps)
                {
                    if (_closed || cancellationToken.IsCancellationRequested || _rendered != rendered
                        || batch.FirstOrDefault(page => page.Number == pageNumber) is not { } page || !Pages.Contains(page)
                        || !_shownPages.Contains(page))
                    {
                        bitmap.Dispose();
                        continue;
                    }
                    var old = page.Thumbnail;
                    page.Thumbnail = bitmap;
                    old?.Dispose();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not render spreadsheet preview thumbnails for {File}", _file);
        }
        finally
        {
            if (_thumbnailsFor == rendered)
                _thumbnailsFor = null;
        }
    }

    private void ScheduleLargePreview(SpreadsheetPreviewPage? page)
    {
        _pageCancellation?.Cancel();
        _pageCancellation?.Dispose();
        _pageCancellation = null;
        if (_closed || page is null || _rendered is not { } rendered)
            return;
        _pageCancellation = new CancellationTokenSource();
        _ = LoadLargePreviewAsync(rendered, page.Number, _pageCancellation.Token);
    }

    private async Task LoadLargePreviewAsync(SpreadsheetRenderedRegion rendered, int pageNumber,
        CancellationToken cancellationToken)
    {
        try
        {
            var bitmap = await RenderBitmapAsync(rendered.Preview, pageNumber, 1400, cancellationToken);
            if (_closed || cancellationToken.IsCancellationRequested || _rendered != rendered
                || SelectedPage?.Number != pageNumber)
            {
                bitmap.Dispose();
                return;
            }
            var old = PreviewImage;
            PreviewImage = bitmap;
            old?.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not render spreadsheet preview page {Page}", pageNumber);
        }
    }

    private static Task<Bitmap> RenderBitmapAsync(Filee.Engines.Pdf.PdfPreviewDocument document, int pageNumber,
        int maxLongEdge, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var rendered = document.RenderPage(pageNumber, maxLongEdge, cancellationToken);
        using var stream = new MemoryStream(rendered.Png, writable: false);
        return new Bitmap(stream);
    }, cancellationToken);

    private void ClearPages()
    {
        _thumbnailCancellation?.Cancel();
        _thumbnailCancellation?.Dispose();
        _thumbnailCancellation = null;
        _wantedThumbnails.Clear();
        _shownPages.Clear();
        foreach (var page in Pages) page.Dispose();
        Pages.Clear();
        var preview = PreviewImage;
        PreviewImage = null;
        preview?.Dispose();
    }

    public void Dispose()
    {
        _closed = true;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _pageCancellation?.Cancel();
        _pageCancellation?.Dispose();
        _exportCancellation?.Cancel();
        ClearPages();
        SpreadsheetPrintService.Release(_rendered);
    }
}
