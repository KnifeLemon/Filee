// Editable view of one Preset. Shared by the Presets page and the preset popup (right-click / ✎ on the donut),
// so both always show exactly the same editor.
//
// Works on a clone; Apply() copies the edits back into the original preset (Cancel = just drop the VM).

using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.ViewModels;

/// <summary>What item templates show of a <see cref="Choice{T}"/> (XAML can't name a generic type).</summary>
public interface IChoice
{
    string Label { get; }

    /// <summary>Secondary text shown right-aligned, e.g. the category of a format.</summary>
    string? Detail { get; }
}

/// <summary>The unit of a picture's size range in the preset editor (#662); the preset itself keeps megabytes.</summary>
public enum FileSizeUnit
{
    /// <summary>1,000 bytes.</summary>
    KB,
    /// <summary>1,000,000 bytes.</summary>
    MB,
}

/// <summary>A value with a localized label for combo boxes.</summary>
public sealed record Choice<T>(T Value, string Label, string? Detail = null) : IChoice
{
    public override string ToString() => Label;
}

/// <summary>Selections bound to properties that always hold a value (a choice, the open page).</summary>
public static class Choices
{
    /// <summary>
    /// For the OnXxxChanged(oldValue, newValue) hook of such a property. A combo box or list box sets null when it
    /// loses its selection (the selected item toggled off, its items replaced): the previous value is put back through
    /// <paramref name="restore"/>, which also shows it in the control again. Returns true then, so the hook stops.
    /// </summary>
    public static bool Restore<T>(T? oldValue, T? newValue, Action<T> restore) where T : class
    {
        if (newValue is not null || oldValue is null)
            return false;
        restore(oldValue);
        return true;
    }
}

public sealed partial class PresetEditorViewModel : ObservableObject
{
    private static readonly HashSet<string> LossyTargets = ["jpg", "webp", "avif", "jxl"];

    private readonly Preset _original;
    private readonly Preset _edit;
    private readonly ILocalizer _loc;

    /// <summary>"From the preset gallery (…)" for a preset installed from there (#1530); null for every other.</summary>
    public string? GalleryNote { get; }

    public PresetEditorViewModel(Preset preset, ILocalizer loc, IReadOnlySet<string>? turnedOff = null)
    {
        _original = preset;
        _edit = preset.Clone();
        _loc = loc;
        Labels = new SliceLabelFields(preset, loc);
        GalleryNote = preset.Gallery is { } gallery ? loc.Format("presets.from_gallery", gallery) : null;

        // ~150 formats in registry order, which groups them by category; the category is shown next to each name
        // and typing the first letters of a name jumps to it.
        Targets =
        [
            new Choice<string>(BuiltInData.SameAsSource, loc["presets.same_as_source"]),
            .. FormatRegistry.Known
                // No archive targets: the folder (extract) target is always "shown" by FormatFields, so it is
                // excluded here by hand; the archive formats proper follow their field switch.
                .Where(f => f.Writable && f.Id != FormatRegistry.Folder && (turnedOff is null || FormatFields.IsShown(f.Id, turnedOff)))
                .Select(f => new Choice<string>(
                    f.Id,
                    f.DisplayName,
                    FormatLabels.Category(loc, f.Category))),
        ];
        if (preset.IsCopyToFolder)
            Targets = [new Choice<string>(Preset.CopyTarget, loc["presets.copy_to_folder"])];
        ResizeModes = Enum.GetValues<ResizeMode>().Select(v => new Choice<ResizeMode>(v, loc[$"presets.resize.{v}"])).ToList();
        ResizeFilters = Enum.GetValues<ResizeFilter>().Select(v => new Choice<ResizeFilter>(v, loc[$"presets.resize_filter.{v}"])).ToList();
        Rotations = Enum.GetValues<ImageRotation>().Select(v => new Choice<ImageRotation>(v, loc[$"presets.rotation.{v}"])).ToList();
        Flips = Enum.GetValues<ImageFlip>().Select(v => new Choice<ImageFlip>(v, loc[$"presets.flip.{v}"])).ToList();
        PageSizes = Enum.GetValues<PdfPageSize>().Select(v => new Choice<PdfPageSize>(v, loc[$"presets.page_size.{v}"])).ToList();
        CompressionLevels = Enum.GetValues<PdfCompression>().Select(v => new Choice<PdfCompression>(v, loc[$"presets.pdf_compression.{v}"])).ToList();
        // "Ask every time" (#521) is a bool of its own on the preset (OutputRule.AskEveryTime): its choice has no location.
        Locations = [.. Enum.GetValues<OutputLocation>().Select(v => new Choice<OutputLocation?>(v, loc[$"presets.location.{v}"])),
            new Choice<OutputLocation?>(null, loc["presets.location.Ask"])];
        Conflicts = Enum.GetValues<ConflictPolicy>().Select(v => new Choice<ConflictPolicy>(v, loc[$"presets.conflict.{v}"])).ToList();
        if (preset.IsCopyToFolder)
        {
            Locations = Locations.Where(l => l.Value is null or OutputLocation.CustomFolder).ToList();
            Conflicts = Conflicts.Where(c => c.Value == ConflictPolicy.Rename).ToList();
            _edit.Output.Location = OutputLocation.CustomFolder;
            _edit.Output.Conflict = ConflictPolicy.Rename;
        }
        TiffCompressions = Enum.GetValues<TiffCompression>().Select(v => new Choice<TiffCompression>(v, v.ToString().ToUpperInvariant())).ToList();
        FitsTiffModes = Enum.GetValues<FitsTiffMode>().Select(v => new Choice<FitsTiffMode>(v, loc[$"presets.fits_tiff.{v}"])).ToList();
        RawPictures = [new(Core.Presets.RawPicture.Develop, loc["raw.develop"]), new(Core.Presets.RawPicture.CameraJpeg, loc["raw.camera_jpeg"])];
        RasterColourModes = Enum.GetValues<RasterColours>().Select(v => new Choice<RasterColours>(v, loc[$"presets.raster_colours.{v}"])).ToList();
        CleanScanModes = Enum.GetValues<CleanScanMode>().Select(v => new Choice<CleanScanMode>(v, loc[$"presets.clean_scan.{v}"])).ToList();
        MergedCellsChoices = Enum.GetValues<MergedCells>().Select(v => new Choice<MergedCells>(v, loc[$"presets.merged_cells.{v}"])).ToList();
        // A ratio set outside the editor (a hand-edited preset file) is offered too, instead of being lost.
        // "Pages per sheet" (#737): a number set outside the editor (a hand-edited preset file) is offered too.
        SheetLayouts = [.. PdfOptions.SheetLayouts.Append(_edit.Pdf.PagesPerSheet).Where(n => n is > 1 and <= 16).Distinct().Order()
            .Select(n => new Choice<int>(n, $"{n}"))];
        PageOutputChoices =
        [
            new(ViewModels.PageOutput.OnePdf, loc["pages.one_pdf"]),
            new(ViewModels.PageOutput.EachPage, loc["presets.split"]),
            new(ViewModels.PageOutput.Groups, loc["pages.groups"]),
        ];
        GroupKinds = PageOutputs.Kinds(loc);
        SheetPapers = Enum.GetValues<PdfSheetPaper>().Select(v => new Choice<PdfSheetPaper>(v, loc[$"presets.sheet_paper.{v}"])).ToList();
        SheetOrientations = Enum.GetValues<PdfSheetOrientation>().Select(v => new Choice<PdfSheetOrientation>(v, loc[$"presets.sheet_orientation.{v}"])).ToList();
        SheetOrders = Enum.GetValues<PdfSheetOrder>().Select(v => new Choice<PdfSheetOrder>(v, loc[$"presets.sheet_order.{v}"])).ToList();
        TraceModes = Enum.GetValues<TracingMode>().Select(v => new Choice<TracingMode>(v, loc[$"presets.trace_mode.{v}"])).ToList();
        GcodeViews = Enum.GetValues<GcodeView>().Select(v => new Choice<GcodeView>(v, loc[$"presets.gcode_view.{v}"])).ToList();
        // G-code belongs to the 3D and CAD fields only: with both off, its card is left out like its files' slots.
        _gcodeShown = turnedOff is null || FormatFields.IsShown("gcode", turnedOff);
        // Colour-mapped raster previews belong to the Maps field: hidden while Maps is off unless already chosen.
        _geoShown = turnedOff is null || !turnedOff.Contains("geo", StringComparer.OrdinalIgnoreCase);
        // A speed set outside the editor (a hand-edited preset file) is offered too, instead of being lost.
        AnimationSpeeds = [.. ImageOptions.AnimationSpeeds.Append(_edit.Image.PlaybackSpeed).Distinct().Order()
            .Select(s => new Choice<double>(s, s == 1 ? loc["presets.animation_speed.original"] : SpeedLabel(s)))];
        _name = string.IsNullOrWhiteSpace(_edit.Name) ? loc.DisplayName(_edit) : _edit.Name;
        if (FormatRegistry.FindById(_edit.TargetFormat) is { Writable: true } hidden
            && turnedOff is not null && !FormatFields.IsShown(hidden.Id, turnedOff))
        {
            _target = new Choice<string>(hidden.Id, hidden.DisplayName, FormatLabels.Category(loc, hidden.Category));
            _hiddenTarget = hidden.DisplayName;
            _hiddenTargetNote = loc.Format("presets.target_hidden", hidden.DisplayName);
        }
        else
            _target = Targets.FirstOrDefault(t => t.Value == _edit.TargetFormat) ?? Targets.First(t => t.Value == BuiltInData.SameAsSource);
        _resize = ResizeModes.First(r => r.Value == (_edit.Image.CustomSize is not null ? ResizeMode.Custom
            : _edit.Image.ClampedMinShortEdge is not null ? ResizeMode.MinShortEdge
            : _edit.Image.Resize));
        _rotation = Rotations.FirstOrDefault(r => r.Value == _edit.Image.Rotation) ?? Rotations[0];
        _flip = Flips.FirstOrDefault(f => f.Value == _edit.Image.Flip) ?? Flips[0];
        _pageSize = PageSizes.First(p => p.Value == _edit.Pdf.PageSize);
        _compressionLevel = CompressionLevels.FirstOrDefault(c => c.Value == _edit.Pdf.Compression) ?? CompressionLevels[0];
        _compressWithGhostscript = _edit.Pdf.CompressWithGhostscript;
        _flattenPdf = _edit.Pdf.Flatten;
        _watermark = _edit.Pdf.Watermark;
        _pageNumbers = _edit.Pdf.PageNumbers;
        _pdfPassword = _edit.Pdf.Password;
        _location = _edit.Output.AskEveryTime ? Locations[^1] : Locations.First(l => l.Value == _edit.Output.Location);
        _conflict = Conflicts.First(c => c.Value == _edit.Output.Conflict);
        _tiffCompression = TiffCompressions.First(t => t.Value == _edit.Image.TiffCompression);
        _resizeFilter = ResizeFilters.FirstOrDefault(f => f.Value == _edit.Image.ResizeFilter) ?? ResizeFilters[0];
        _fitsTiffMode = FitsTiffModes.FirstOrDefault(m => m.Value == _edit.Image.FitsTiff) ?? FitsTiffModes[0];
        _fitsDebayer = _edit.Image.FitsDebayer;
        _raw = _edit.Image.RawSettings;
        _rawOpened = JsonSerializer.Serialize(_raw);
        _rawPicture = RawPictures.First(p => p.Value == _raw.Picture);
        _rawAdjustEach = _edit.Image.AdjustEachRaw;
        _rasterColours = RasterColourModes.FirstOrDefault(m => m.Value == _edit.Image.RasterColours) ?? RasterColourModes[0];
        _cleanScan = CleanScanModes.FirstOrDefault(m => m.Value == _edit.Image.CleanScan) ?? CleanScanModes[0];
        _mergedCells = MergedCellsChoices.FirstOrDefault(m => m.Value == _edit.Document.MergedCells) ?? MergedCellsChoices[0];
        _pagesPerSheet = SheetLayouts.FirstOrDefault(c => c.Value == _edit.Pdf.PagesPerSheet) ?? SheetLayouts.First(c => c.Value == 4);
        _sheetPaper = SheetPapers.FirstOrDefault(c => c.Value == _edit.Pdf.SheetPaper) ?? SheetPapers[0];
        _sheetOrientation = SheetOrientations.FirstOrDefault(c => c.Value == _edit.Pdf.SheetOrientation) ?? SheetOrientations[0];
        _sheetOrder = SheetOrders.FirstOrDefault(c => c.Value == _edit.Pdf.SheetOrder) ?? SheetOrders[0];
        _sheetMarginMm = _edit.Pdf.SheetMarginMm;
        _sheetGapMm = _edit.Pdf.SheetGapMm;
        _sheetBorders = _edit.Pdf.SheetBorders;
        TranslationLanguageChoices =
        [
            new Choice<string>("en", "English"),
            new Choice<string>("es", "Español"),
            new Choice<string>("fr", "Français"),
            new Choice<string>("de", "Deutsch"),
            new Choice<string>("zh", "中文"),
            new Choice<string>("hi", "हिन्दी"),
            new Choice<string>("ja", "日本語"),
            new Choice<string>("ko", "한국어"),
            new Choice<string>("ru", "Русский"),
            new Choice<string>("uk", "Українська"),
            new Choice<string>("pt", "Português"),
            new Choice<string>("ar", "العربية"),
            new Choice<string>("fa", "فارسی"),
            new Choice<string>("it", "Italiano"),
            new Choice<string>("nl", "Nederlands"),
            new Choice<string>("pl", "Polski"),
            new Choice<string>("tr", "Türkçe"),
            new Choice<string>("ne", "नेपाली"),
            new Choice<string>("th", "ไทย"),
            new Choice<string>("id", "Bahasa Indonesia"),
            new Choice<string>("vi", "Tiếng Việt"),
            new Choice<string>("bn", "বাংলা")
        ];
        _targetLanguage = TranslationLanguageChoices.FirstOrDefault(l => string.Equals(l.Value, _edit.Translate.TargetLanguage, StringComparison.OrdinalIgnoreCase))
            ?? TranslationLanguageChoices[0];
        _traceMode = TraceModes.First(m => m.Value == _edit.Trace.Mode);
        _gcodeView = GcodeViews.FirstOrDefault(v => v.Value == _edit.Gcode.View) ?? GcodeViews[0];
        _animationSpeed = AnimationSpeeds.First(s => s.Value == _edit.Image.PlaybackSpeed);
        _traceColors = Math.Clamp(_edit.Trace.Colors, TracingOptions.MinColors, TracingOptions.MaxColors);
        _traceDetail = Math.Clamp(_edit.Trace.Detail, 0, 100);
        _limitPathCommands = _edit.Trace.LimitPathCommands;
        _quality = _edit.Image.Quality;
        // In KB when the size that's set (the maximum, else the minimum) is under 1 MB: 0.05 MB reads as 50 KB.
        var shown = _edit.Image.MaxSizeMb > 0 ? _edit.Image.MaxSizeMb : _edit.Image.MinSizeMb;
        _imageSizeUnit = SizeUnits[shown is > 0 and < 1 ? 0 : 1];
        var perMegabyte = _imageSizeUnit.Value == FileSizeUnit.KB ? 1000m : 1m;
        _imageMaxSize = (decimal)_edit.Image.MaxSizeMb * perMegabyte;
        _imageMinSize = (decimal)_edit.Image.MinSizeMb * perMegabyte;
        _resizePercent = _edit.Image.ResizePercent;
        _longEdge = _edit.Image.LongEdge;
        _width = _edit.Image.Width;
        _customWidth = _edit.Image.CustomSize?.Width ?? 1920;
        _customHeight = _edit.Image.CustomSize?.Height ?? 1080;
        _lockAspect = _edit.Image.CustomSize?.LockAspect ?? false;
        _shrinkOnly = _edit.Image.CustomSize?.ShrinkOnly ?? false;
        // A side left empty is stored as the largest one (CustomImageSize.FreeSide) and comes back empty.
        if (_lockAspect && _customWidth >= CustomImageSize.FreeSide)
            _customWidth = null;
        if (_lockAspect && _customHeight >= CustomImageSize.FreeSide)
            _customHeight = null;
        _maxSizeKeepsPixels = _edit.Image.MaxSizeKeepsPixels;
        _minShortEdge = _edit.Image.ClampedMinShortEdge ?? 1080;
        _setDpi = _edit.Image.Dpi.HasValue;
        _dpi = _edit.Image.Dpi ?? 300;
        _keepMetadata = _edit.Image.KeepMetadata;
        _keepColorProfile = _edit.Image.KeepColorProfile;
        _grayscale = _edit.Image.Grayscale;
        _removeBackground = _edit.Image.RemoveBackground;
        _backgroundTolerance = _edit.Image.BackgroundTolerance;
        _keepEnclosedBackground = _edit.Image.KeepEnclosedBackground;
        _background = _edit.Image.Background;
        _webpLossless = _edit.Image.WebpLossless;
        _multiPageTiff = _edit.Image.MultiPageTiff;
        _icoSizes = string.Join(", ", _edit.Image.IcoSizes);
        _merge = _edit.Pdf.MergeIntoSingle;
        _sourceBookmarks = _edit.Pdf.SourceBookmarks;
        _insertBlankPageBetweenFiles = _edit.Pdf.InsertBlankPageBetweenFiles;
        _normalizeMergePaper = _edit.Pdf.NormalizeMergePaper;
        _mergePaper = SheetPapers.First(c => c.Value == _edit.Pdf.MergePaper);
        _mergeOrientation = SheetOrientations.First(c => c.Value == _edit.Pdf.MergeOrientation);
        _marginMm = _edit.Pdf.MarginMm;
        _renderDpi = _edit.Pdf.RenderDpi;
        _pageRange = _edit.Pdf.PageRange;
        _askPageRange = _edit.Pdf.AskPageRange;
        _askCompression = _edit.AskCompression;
        _pageOutput = PageOutputChoices.First(c => c.Value == PageOutputs.Of(_edit.Pdf));
        _groupKind = GroupKinds.First(k => k.Value == PageOutputs.KindOf(_edit.Pdf));
        _groupSize = PageOutputs.SizeOf(_edit.Pdf);
        _combinePages = _edit.Pdf.CombinePages;
        _trimPageMargins = _edit.Pdf.TrimPageMargins;
        _splitTallImage = _edit.Pdf.SplitTallImage;
        _pdfA = _edit.Document.PdfA;
        _leaveOutPictures = _edit.Document.LeaveOutPictures;
        _subfolderName = _edit.Output.SubfolderName;
        _subfolderOnlyForSeveralFiles = _edit.Output.SubfolderOnlyForSeveralFiles;
        _customFolder = _edit.Output.CustomFolder;
        _pattern = _edit.Output.FileNamePattern;
        _keepDates = _edit.Output.KeepDates;
        _zipResult = _edit.Output.ZipResult;
        _replaceOriginal = _edit.Output.ReplaceOriginal;
        _trashOriginal = _edit.Output.TrashOriginalAfterConvert;
        _moveInsteadOfCopy = _edit.Output.MoveInsteadOfCopy;
        _browserSaveFolder = _edit.Output.BrowserSaveFolder;
    }

    public string PresetId => _original.Id;
    public bool IsCopyToFolder => _original.IsCopyToFolder;
    public bool ShowConversionOutput => !IsCopyToFolder;
    public string? DestinationError => IsCopyToFolder && Location.Value is not null && !BrowserSaveFolder && string.IsNullOrWhiteSpace(CustomFolder)
        ? _loc["presets.copy_choose_folder"] : null;

    public bool IsTool => _original.IsTool;
    public bool CanChangeTarget => !IsTool;
    public bool ShowReplaceOriginal => !IsCopyToFolder;

    public IReadOnlyList<Choice<string>> Targets { get; }
    public IReadOnlyList<Choice<ResizeMode>> ResizeModes { get; }

    /// <summary>Turning and mirroring: what the built-in rotate / flip presets do, for any image preset.</summary>
    public IReadOnlyList<Choice<ImageRotation>> Rotations { get; }
    public IReadOnlyList<Choice<ImageFlip>> Flips { get; }
    public IReadOnlyList<Choice<PdfPageSize>> PageSizes { get; }

    public IReadOnlyList<Choice<string>> TranslationLanguageChoices { get; }

    [ObservableProperty] private Choice<string> _targetLanguage;

    // Translation is out of scope (Fase 1): the card never shows, and saving a preset turns it off.
    public bool ShowTranslate => false;

    [ObservableProperty] private string _testTranslationResult = "";
    [ObservableProperty] private bool _isTestingTranslation;
    [ObservableProperty] private bool _testTranslationHasError;

    [RelayCommand]
    public Task TestTranslationAsync()
    {
        // No translator engine any more (Fase 1); the card is hidden, this only keeps the binding honest.
        TestTranslationResult = _loc["error.no_route"];
        TestTranslationHasError = true;
        return Task.CompletedTask;
    }

    /// <summary>PDF → PDF: don't compress, or the level (pictures at 72, 150 or 300 dpi).</summary>
    public IReadOnlyList<Choice<PdfCompression>> CompressionLevels { get; }
    public IReadOnlyList<Choice<OutputLocation?>> Locations { get; }
    public IReadOnlyList<Choice<ConflictPolicy>> Conflicts { get; }
    public IReadOnlyList<Choice<TiffCompression>> TiffCompressions { get; }
    public IReadOnlyList<Choice<ResizeFilter>> ResizeFilters { get; }

    /// <summary>FITS → TIFF: the data as it is, or stretched (ImageOptions.FitsTiff).</summary>
    public IReadOnlyList<Choice<FitsTiffMode>> FitsTiffModes { get; }
    public IReadOnlyList<Choice<RawPicture>> RawPictures { get; }

    /// <summary>Single-band GeoTIFF / SRTM .hgt → PNG: colour ramp or off (ImageOptions.RasterColours).</summary>
    public IReadOnlyList<Choice<RasterColours>> RasterColourModes { get; }

    /// <summary>Pictures: "Clean up as a scan" off, colour, grey or black and white (ImageOptions.CleanScan, #1512).</summary>
    public IReadOnlyList<Choice<CleanScanMode>> CleanScanModes { get; }

    /// <summary>Tables → spreadsheet: which merged cells stay merged (DocumentOptions.MergedCells).</summary>
    public IReadOnlyList<Choice<MergedCells>> MergedCellsChoices { get; }
    public IReadOnlyList<Choice<int>> SheetLayouts { get; }

    /// <summary>PDF → PDF: one PDF, one file per page, or several pages per file (#1259).</summary>
    public IReadOnlyList<Choice<PageOutput>> PageOutputChoices { get; }
    public IReadOnlyList<Choice<PageGroupKind>> GroupKinds { get; }

    public IReadOnlyList<Choice<PdfSheetPaper>> SheetPapers { get; }
    public IReadOnlyList<Choice<PdfSheetOrientation>> SheetOrientations { get; }
    public IReadOnlyList<Choice<PdfSheetOrder>> SheetOrders { get; }
    public IReadOnlyList<Choice<TracingMode>> TraceModes { get; }

    /// <summary>What a G-code file shows: from above, isometric, the slicer's preview (GcodeOptions.View).</summary>
    public IReadOnlyList<Choice<GcodeView>> GcodeViews { get; }

    private readonly bool _gcodeShown;
    private readonly bool _geoShown;

    /// <summary>Playback speeds of animations, 0.25× to 4× (ImageOptions.AnimationSpeed).</summary>
    public IReadOnlyList<Choice<double>> AnimationSpeeds { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(NameError), nameof(IsValid))]
    private string _name;

    partial void OnNameChanged(string value) => Labels.NameChanged(value);

    /// <summary>The slice's icon, short name and what it shows.</summary>
    public SliceLabelFields Labels { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowImage), nameof(ShowTurnForPdf), nameof(ShowQuality), nameof(ShowTiff), nameof(ShowRasterBandsTiff), nameof(ShowMultiPageTiff), nameof(ShowRawAdjustEach), nameof(ShowWebp), nameof(ShowIco),
        nameof(ShowFitsTiff), nameof(ShowFitsDebayer), nameof(ShowCameraRaw), nameof(ShowRasterColours),
        nameof(ShowZipResult), nameof(ShowPdf), nameof(ShowPdfBuild), nameof(ShowSourceBookmarks), nameof(ShowMergePaper), nameof(ShowMergePaperSettings),
        nameof(ShowDocument), nameof(ShowLeaveOutPictures), nameof(ShowPdfSplit), nameof(ShowPageGroups), nameof(ShowGroupSize),
        nameof(ShowPerRangeHint), nameof(PageRangeHint), nameof(ShowPdfCombine),
        nameof(ShowAskPages), nameof(ShowAskPagesHint), nameof(ShowAskCompressionImage), nameof(ShowAskCompressionPdf),
        nameof(ShowPdfCompression), nameof(ShowPdfCompressionOptions), nameof(ShowPdfFlatten), nameof(ShowSheets), nameof(ShowPageSize), nameof(ShowPdfTablesNote), nameof(ShowMergedCells),
        nameof(ShowAnimationSpeed), nameof(ShowTrace), nameof(ShowGcode),
        nameof(ShowImageSize), nameof(SizeRangeError), nameof(CustomSizeError), nameof(IsValid))]
    private Choice<string> _target;

    // A target whose fields are all turned off isn't added to Targets (the list follows the switches), but it stays the
    // target: the box shows its name as a placeholder with a note, and Apply saves it unless another one is picked.
    [ObservableProperty] private string? _hiddenTarget;
    [ObservableProperty] private string? _hiddenTargetNote;

    /// <summary>The target box has no selection while the current target is hidden by its field switch.</summary>
    public Choice<string>? TargetSelection
    {
        get => HiddenTarget is null ? Target : null;
        set
        {
            if (value is null)
            {
                if (HiddenTarget is null)
                    OnPropertyChanged(nameof(TargetSelection));
                return;
            }
            HiddenTarget = null;
            HiddenTargetNote = null;
            Target = value;
        }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPercent), nameof(ShowLongEdge), nameof(ShowWidth), nameof(ShowCustom), nameof(ShowMinShortEdge), nameof(ShowResizeFilter))]
    [NotifyPropertyChangedFor(nameof(CustomSizeError), nameof(IsValid))]
    private Choice<ResizeMode> _resize;

    [ObservableProperty] private Choice<ImageRotation> _rotation;
    [ObservableProperty] private Choice<ImageFlip> _flip;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMargin))]
    private Choice<PdfPageSize> _pageSize;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowSubfolder), nameof(ShowCustomFolder), nameof(ShowBrowserSaveFolder))]
    [NotifyPropertyChangedFor(nameof(DestinationError), nameof(IsValid))]
    private Choice<OutputLocation?> _location;

    [ObservableProperty] private Choice<ConflictPolicy> _conflict;
    [ObservableProperty] private Choice<TiffCompression> _tiffCompression;
    [ObservableProperty] private Choice<ResizeFilter> _resizeFilter;
    [ObservableProperty] private Choice<FitsTiffMode> _fitsTiffMode;

    /// <summary>FITS → other pictures: debayer a colour camera's raw frame (ImageOptions.FitsDebayer).</summary>
    [ObservableProperty] private bool _fitsDebayer;

    /// <summary>
    /// The Camera RAW settings (#1551, ImageOptions.Raw): the picture here, the rest set in "Develop RAW".
    /// </summary>
    private RawDevelopOptions _raw;

    /// <summary>
    /// The settings as the editor opened or last saved them: a card left unchanged since doesn't write them back, so
    /// what "Save to preset" in Develop RAW saved meanwhile stays.
    /// </summary>
    private string _rawOpened;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(RawSummary), nameof(IsRawCameraJpeg))]
    private Choice<RawPicture> _rawPicture;

    /// <summary>"Adjust each picture before converting": dropped RAWs open "Develop RAW" first.</summary>
    [ObservableProperty] private bool _rawAdjustEach;

    partial void OnRawPictureChanged(Choice<RawPicture>? oldValue, Choice<RawPicture> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => RawPicture = v))
            _raw.Picture = newValue.Value;
    }

    /// <summary>The settings set in "Develop RAW", in a line.</summary>
    public string RawSummary => RawDevelopViewModel.SettingsLine(_raw, _loc);

    /// <summary>
    /// The camera's JPEG is used: its note says the settings below still develop a file without one at full size.
    /// </summary>
    public bool IsRawCameraJpeg => RawPicture is { Value: Core.Presets.RawPicture.CameraJpeg };

    /// <summary>
    /// "Adjust each picture" where it asks: not where all the pictures become one file (a multi-page TIFF, joined
    /// pictures), as <see cref="AskedRaw.Asks"/>.
    /// </summary>
    public bool ShowRawAdjustEach => !(MultiPageTiff && TargetId is "tiff") && !_original.Image.JoinIntoOne;

    /// <summary>The editor's Camera RAW settings, for "Develop RAW" to start from.</summary>
    internal RawDevelopOptions RawSettings => _raw.Clone();

    /// <summary>
    /// What "Adjust with a preview…" opens on: the RAW data developed, also under the camera's JPEG, whose settings
    /// still develop a file without one at full size.
    /// </summary>
    internal RawDevelopOptions RawSettingsForPreview
    {
        get
        {
            var settings = RawSettings;
            settings.Picture = Core.Presets.RawPicture.Develop;
            return settings;
        }
    }

    /// <summary>
    /// Takes the settings adjusted in the preview; the picture chosen on the card (the camera's JPEG) stays.
    /// </summary>
    internal void UsePreviewSettings(RawDevelopOptions settings)
    {
        var kept = settings.Clone();
        if (IsRawCameraJpeg)
            kept.Picture = Core.Presets.RawPicture.CameraJpeg;
        UseRawSettings(kept);
    }

    /// <summary>
    /// Takes the settings chosen in "Develop RAW" (within their ranges there; "Adjust each picture" stays).
    /// </summary>
    internal void UseRawSettings(RawDevelopOptions settings)
    {
        _raw = settings.Clone();
        RawPicture = RawPictures.First(p => p.Value == _raw.Picture);
        OnPropertyChanged(nameof(RawSummary));
    }

    /// <summary>
    /// Back to the settings that change nothing; the picture chosen above (the camera's JPEG) and "Adjust each
    /// picture" stay as they are.
    /// </summary>
    [RelayCommand]
    private void ResetRaw() => UseRawSettings(new RawDevelopOptions { Picture = _raw.Picture });
    [ObservableProperty] private Choice<RasterColours> _rasterColours;
    [ObservableProperty] private Choice<CleanScanMode> _cleanScan;
    [ObservableProperty] private int _quality;

    /// <summary>A picture's size range (#553, #662) in <see cref="ImageSizeUnit"/>; 0 or empty = none.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeRangeError), nameof(IsValid))] private decimal? _imageMinSize;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeRangeError), nameof(IsValid), nameof(HasImageMaxSize))] private decimal? _imageMaxSize;

    /// <summary>With a maximum: keep the pixels and lower only the quality (ImageOptions.MaxSizeKeepsPixels, #1270).</summary>
    [ObservableProperty] private bool _maxSizeKeepsPixels;

    /// <summary>A maximum is set, so keeping the pixels has something to do.</summary>
    public bool HasImageMaxSize => ImageMaxSize > 0;

    /// <summary>KB or MB, for both ends of the range; not saved (the preset keeps megabytes).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeFormat), nameof(SizeIncrement))] private Choice<FileSizeUnit> _imageSizeUnit;

    public IReadOnlyList<Choice<FileSizeUnit>> SizeUnits { get; } =
        [new(FileSizeUnit.KB, "KB"), new(FileSizeUnit.MB, "MB")];

    /// <summary>Every byte shows: 50.5 KB, or a precise size saved before.</summary>
    public string SizeFormat => ImageSizeUnit.Value == FileSizeUnit.KB ? "0.####" : "0.#######";
    public decimal SizeIncrement => ImageSizeUnit.Value == FileSizeUnit.KB ? 10 : 0.5m;

    /// <summary>4096 MB in either unit: what the boxes show is what is saved.</summary>
    public decimal SizeMaximum => ImageSizeUnit.Value == FileSizeUnit.KB ? 4_096_000 : 4096;

    /// <summary>The size range's boxes are shown (not for a format without a quality).</summary>
    public bool ShowImageSize => ShowImage && ShowQuality;

    /// <summary>A minimum over the maximum, while the boxes are shown; a maximum of 0 is no maximum.</summary>
    public string? SizeRangeError => ShowImageSize && ImageMaxSize > 0 && ImageMinSize > ImageMaxSize ? _loc["presets.size_range_invalid"] : null;

    [ObservableProperty] private int _resizePercent;
    [ObservableProperty] private int _longEdge;
    [ObservableProperty] private int _width;
    /// <summary>With Custom: the box, in px; one of them may be left empty while the aspect is kept (#1270).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CustomSizeError), nameof(IsValid))] private int? _customWidth;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CustomSizeError), nameof(IsValid))] private int? _customHeight;
    /// <summary>With Custom: keep each file's shape and fit inside, instead of stretching (ImageOptions.LockAspect).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CustomSizeError), nameof(IsValid))] private bool _lockAspect;
    /// <summary>With Custom and the aspect kept: never enlarge a picture that already fits (CustomImageSize.ShrinkOnly).</summary>
    [ObservableProperty] private bool _shrinkOnly;
    /// <summary>With MinShortEdge: the shortest the shorter edge may be (ImageOptions.MinShortEdge).</summary>
    [ObservableProperty] private int _minShortEdge;
    [ObservableProperty] private bool _setDpi;
    [ObservableProperty] private int _dpi;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeColorProfile), nameof(ColorProfileChecked))]
    private bool _keepMetadata;

    /// <summary>Keep the ICC colour profile when metadata is removed (ImageOptions.KeepColorProfile).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ColorProfileChecked))]
    private bool _keepColorProfile;

    /// <summary>The colour profile choice only matters while metadata is removed; kept metadata includes it.</summary>
    public bool CanChangeColorProfile => !KeepMetadata;

    /// <summary>What the checkbox shows: always ticked (and disabled) while all metadata is kept.</summary>
    public bool ColorProfileChecked
    {
        get => KeepMetadata || KeepColorProfile;
        set
        {
            if (!KeepMetadata)
                KeepColorProfile = value;
        }
    }
    [ObservableProperty] private bool _grayscale;
    [ObservableProperty] private bool _removeBackground;
    [ObservableProperty] private int _backgroundTolerance;
    [ObservableProperty] private bool _keepEnclosedBackground;
    [ObservableProperty] private string _background;
    [ObservableProperty] private bool _webpLossless;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowRawAdjustEach))] private bool _multiPageTiff;
    [ObservableProperty] private string _icoSizes;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowAskPages), nameof(ShowAskPagesHint), nameof(ShowSourceBookmarks),
        nameof(ShowMergePaper), nameof(ShowMergePaperSettings), nameof(ShowAskCompressionPdf), nameof(ShowPdfFlatten))]
    private bool _merge;
    [ObservableProperty] private bool _sourceBookmarks;
    [ObservableProperty] private bool _insertBlankPageBetweenFiles;

    /// <summary>Fit all merged pages to one paper without changing the image or N-up page settings.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMergePaperSettings))]
    private bool _normalizeMergePaper;

    /// <summary>The shared paper of the merged PDF, retained while its controls are hidden.</summary>
    [ObservableProperty] private Choice<PdfSheetPaper> _mergePaper;

    /// <summary>The shared orientation of the merged PDF, chosen once when automatic.</summary>
    [ObservableProperty] private Choice<PdfSheetOrientation> _mergeOrientation;
    [ObservableProperty] private double _marginMm;
    [ObservableProperty] private int _renderDpi;
    [ObservableProperty] private string _pageRange;

    /// <summary>"Ask every time" for the pages (PdfOptions.AskPageRange, #981).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowAskPagesHint))]
    private bool _askPageRange;

    /// <summary>
    /// One PDF, one file per page or several pages per file (PdfOptions.SplitPages, SplitEvery, SplitParts, SplitRanges).
    /// </summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPageGroups), nameof(ShowGroupSize), nameof(ShowPerRangeHint), nameof(PageRangeHint))]
    private Choice<PageOutput> _pageOutput;

    partial void OnPageOutputChanged(Choice<PageOutput>? oldValue, Choice<PageOutput> newValue) =>
        Choices.Restore(oldValue, newValue, v => PageOutput = v);

    /// <summary>With several pages per file: the number is the pages per file, or the equal parts; or a file per range.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowGroupSize), nameof(ShowPerRangeHint), nameof(PageRangeHint))]
    private Choice<PageGroupKind> _groupKind;

    partial void OnGroupKindChanged(Choice<PageGroupKind>? oldValue, Choice<PageGroupKind> newValue) =>
        Choices.Restore(oldValue, newValue, v => GroupKind = v);

    [ObservableProperty] private int _groupSize;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPdfCompressionOptions))]
    private Choice<PdfCompression> _compressionLevel;

    [ObservableProperty] private bool _compressWithGhostscript;

    [ObservableProperty] private bool _flattenPdf;

    /// <summary>A PDF target's finishing: watermark text, page numbers, a password to open it (PdfOptions).</summary>
    [ObservableProperty] private string _watermark;
    [ObservableProperty] private bool _pageNumbers;
    [ObservableProperty] private string _pdfPassword;

    /// <summary>AES-256 readers use at most 127 UTF-8 bytes of a password: the box takes no more.</summary>
    internal const int MaxPasswordBytes = 127;

    partial void OnPdfPasswordChanged(string value)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(value) <= MaxPasswordBytes)
            return;
        var bytes = 0;
        var fits = string.Concat(value.EnumerateRunes().TakeWhile(r => (bytes += r.Utf8SequenceLength) <= MaxPasswordBytes));
        PdfPassword = fits;
    }

    /// <summary>PDF → image: one tall image of all pages.</summary>
    [ObservableProperty] private bool _combinePages;
    [ObservableProperty] private bool _trimPageMargins;
    [ObservableProperty] private bool _splitTallImage;
    [ObservableProperty] private bool _pdfA;

    /// <summary>Markdown: the text only, no picture folder next to it (DocumentOptions.LeaveOutPictures).</summary>
    [ObservableProperty] private bool _leaveOutPictures;
    [ObservableProperty] private string _subfolderName;
    /// <summary>The subfolder only for a file that becomes several (OutputRule.SubfolderOnlyForSeveralFiles).</summary>
    [ObservableProperty] private bool _subfolderOnlyForSeveralFiles;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DestinationError), nameof(IsValid))]
    private string _customFolder;
    [ObservableProperty] private string _pattern;
    [ObservableProperty] private bool _keepDates;
    /// <summary>Geospatial targets: the result is saved as one ZIP (OutputRule.ZipResult).</summary>
    [ObservableProperty] private bool _zipResult;
    /// <summary>The result takes the original's place, which goes to the Recycle Bin / Trash (OutputRule.ReplaceOriginal).</summary>
    [ObservableProperty] private bool _replaceOriginal;
    /// <summary>The original goes to the Recycle Bin / Trash after a conversion to another format (OutputRule.TrashOriginalAfterConvert, #1387).</summary>
    [ObservableProperty] private bool _trashOriginal;
    /// <summary>Copy to folder: the files are moved instead of copied (OutputRule.MoveInsteadOfCopy, #856).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CopyHint), nameof(CopyAction))]
    private bool _moveInsteadOfCopy;
    /// <summary>Copy to folder: into the folder for files from a browser (OutputRule.BrowserSaveFolder, #1617).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowCustomFolder), nameof(DestinationError), nameof(IsValid))]
    private bool _browserSaveFolder;

    /// <summary>Copy to folder's Action: copy (the default) or move.</summary>
    public IReadOnlyList<Choice<bool>> CopyActions =>
        [new(false, _loc["presets.copy_to_folder"]), new(true, _loc["presets.move_to_folder"])];

    public Choice<bool> CopyAction
    {
        get => CopyActions[MoveInsteadOfCopy ? 1 : 0];
        set
        {
            if (value is not null)
                MoveInsteadOfCopy = value.Value;
        }
    }

    /// <summary>What Copy to folder does with the originals, as the box below it is set.</summary>
    public string CopyHint => _loc[MoveInsteadOfCopy ? "presets.move_hint" : "presets.copy_hint"];
    [ObservableProperty] private Choice<MergedCells> _mergedCells;
    /// <summary>"Pages per sheet" (#737), for the presets that make sheets (<see cref="ShowSheets"/>).</summary>
    [ObservableProperty] private Choice<int> _pagesPerSheet;
    [ObservableProperty] private Choice<PdfSheetPaper> _sheetPaper;
    [ObservableProperty] private Choice<PdfSheetOrientation> _sheetOrientation;
    [ObservableProperty] private Choice<PdfSheetOrder> _sheetOrder;
    [ObservableProperty] private double _sheetMarginMm;
    [ObservableProperty] private double _sheetGapMm;
    [ObservableProperty] private bool _sheetBorders;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTraceColors))]
    private Choice<TracingMode> _traceMode;

    [ObservableProperty] private int _traceColors;
    [ObservableProperty] private Choice<GcodeView> _gcodeView;
    [ObservableProperty] private int _traceDetail;
    [ObservableProperty] private bool _limitPathCommands;
    [ObservableProperty] private Choice<double> _animationSpeed;

    // A combo box that loses its selection sets null: every choice keeps its value (see Choices.Restore).
    partial void OnTargetChanged(Choice<string>? oldValue, Choice<string> newValue)
    {
        Choices.Restore(oldValue, newValue, v => Target = v);
        OnPropertyChanged(nameof(TargetSelection));
    }

    /// <summary>
    /// Both ends keep their size in the other unit: 500 KB becomes 0.5 MB. The boxes' maximum is raised before the
    /// values grow and lowered after they shrink, so a box never cuts a value to the other unit's maximum.
    /// </summary>
    partial void OnImageSizeUnitChanged(Choice<FileSizeUnit>? oldValue, Choice<FileSizeUnit> newValue)
    {
        if (Choices.Restore(oldValue, newValue, v => ImageSizeUnit = v) || oldValue is null || oldValue.Value == newValue.Value)
            return;
        var toKilobytes = newValue.Value == FileSizeUnit.KB;
        if (toKilobytes)
            OnPropertyChanged(nameof(SizeMaximum));
        var factor = toKilobytes ? 1000m : 0.001m;
        ImageMinSize *= factor;
        ImageMaxSize *= factor;
        if (!toKilobytes)
            OnPropertyChanged(nameof(SizeMaximum));
    }
    partial void OnResizeChanged(Choice<ResizeMode>? oldValue, Choice<ResizeMode> newValue) => Choices.Restore(oldValue, newValue, v => Resize = v);
    partial void OnRotationChanged(Choice<ImageRotation>? oldValue, Choice<ImageRotation> newValue) => Choices.Restore(oldValue, newValue, v => Rotation = v);
    partial void OnFlipChanged(Choice<ImageFlip>? oldValue, Choice<ImageFlip> newValue) => Choices.Restore(oldValue, newValue, v => Flip = v);
    partial void OnPageSizeChanged(Choice<PdfPageSize>? oldValue, Choice<PdfPageSize> newValue) => Choices.Restore(oldValue, newValue, v => PageSize = v);
    partial void OnLocationChanged(Choice<OutputLocation?>? oldValue, Choice<OutputLocation?> newValue) => Choices.Restore(oldValue, newValue, v => Location = v);
    partial void OnConflictChanged(Choice<ConflictPolicy>? oldValue, Choice<ConflictPolicy> newValue) => Choices.Restore(oldValue, newValue, v => Conflict = v);
    partial void OnResizeFilterChanged(Choice<ResizeFilter>? oldValue, Choice<ResizeFilter> newValue) =>
        Choices.Restore(oldValue, newValue, v => ResizeFilter = v);
    partial void OnTiffCompressionChanged(Choice<TiffCompression>? oldValue, Choice<TiffCompression> newValue) =>
        Choices.Restore(oldValue, newValue, v => TiffCompression = v);
    partial void OnFitsTiffModeChanged(Choice<FitsTiffMode>? oldValue, Choice<FitsTiffMode> newValue) =>
        Choices.Restore(oldValue, newValue, v => FitsTiffMode = v);
    partial void OnCleanScanChanged(Choice<CleanScanMode>? oldValue, Choice<CleanScanMode> newValue) =>
        Choices.Restore(oldValue, newValue, v => CleanScan = v);

    partial void OnRasterColoursChanged(Choice<RasterColours>? oldValue, Choice<RasterColours> newValue) =>
        Choices.Restore(oldValue, newValue, v => RasterColours = v);
    partial void OnMergedCellsChanged(Choice<MergedCells>? oldValue, Choice<MergedCells> newValue) => Choices.Restore(oldValue, newValue, v => MergedCells = v);
    partial void OnPagesPerSheetChanged(Choice<int>? oldValue, Choice<int> newValue) => Choices.Restore(oldValue, newValue, v => PagesPerSheet = v);
    partial void OnSheetPaperChanged(Choice<PdfSheetPaper>? oldValue, Choice<PdfSheetPaper> newValue) => Choices.Restore(oldValue, newValue, v => SheetPaper = v);
    partial void OnSheetOrientationChanged(Choice<PdfSheetOrientation>? oldValue, Choice<PdfSheetOrientation> newValue) =>
        Choices.Restore(oldValue, newValue, v => SheetOrientation = v);
    partial void OnMergePaperChanged(Choice<PdfSheetPaper>? oldValue, Choice<PdfSheetPaper> newValue) =>
        Choices.Restore(oldValue, newValue, v => MergePaper = v);
    partial void OnMergeOrientationChanged(Choice<PdfSheetOrientation>? oldValue, Choice<PdfSheetOrientation> newValue) =>
        Choices.Restore(oldValue, newValue, v => MergeOrientation = v);
    partial void OnSheetOrderChanged(Choice<PdfSheetOrder>? oldValue, Choice<PdfSheetOrder> newValue) => Choices.Restore(oldValue, newValue, v => SheetOrder = v);
    partial void OnTraceModeChanged(Choice<TracingMode>? oldValue, Choice<TracingMode> newValue) => Choices.Restore(oldValue, newValue, v => TraceMode = v);
    partial void OnGcodeViewChanged(Choice<GcodeView>? oldValue, Choice<GcodeView> newValue) => Choices.Restore(oldValue, newValue, v => GcodeView = v);
    partial void OnCompressionLevelChanged(Choice<PdfCompression>? oldValue, Choice<PdfCompression> newValue) =>
        Choices.Restore(oldValue, newValue, v => CompressionLevel = v);
    partial void OnAnimationSpeedChanged(Choice<double>? oldValue, Choice<double> newValue) =>
        Choices.Restore(oldValue, newValue, v => AnimationSpeed = v);

    private string TargetId => Target.Value;
    private FormatCategory? TargetCategory => FormatRegistry.FindById(TargetId)?.Category;
    private bool TargetIsImage => TargetId == BuiltInData.SameAsSource || TargetCategory == FormatCategory.Image;
    /// <summary>GeoTIFF band split / stack presets are preset-driven while targeting TIFF; retargeting drops the band mode on save.</summary>
    private bool IsRasterBands => !IsTool && _edit.Image.RasterBands != Core.Presets.RasterBands.Off && TargetId == "tiff";

    /// <summary>A tool (Crop) keeps the source as it is: none of the image options apply.</summary>
    public bool ShowImage => !IsTool && !IsRasterBands && TargetIsImage;
    /// <summary>Images and PDFs (pictures placed on pages) can be turned and flipped.</summary>
    private bool CanTurn => TargetIsImage || TargetId == "pdf";
    /// <summary>Rotate and flip for a PDF target, which has no image card to show them in.</summary>
    public bool ShowTurnForPdf => TargetId == "pdf";
    public bool ShowQuality => !IsTool && !IsRasterBands && (TargetId == BuiltInData.SameAsSource || LossyTargets.Contains(TargetId));
    public bool ShowTiff => TargetId is "tiff" or BuiltInData.SameAsSource;
    /// <summary>TIFF compression for GeoTIFF band split / stack presets, where the rest of the image card is hidden.</summary>
    public bool ShowRasterBandsTiff => IsRasterBands && ShowTiff;
    public bool ShowWebp => TargetId is "webp" or BuiltInData.SameAsSource;
    public bool ShowMultiPageTiff => TargetId is "tiff";
    /// <summary>FITS (astronomy) → TIFF: linear or stretched, at the file's own depth.</summary>
    public bool ShowFitsTiff => !IsTool && TargetId is "tiff";
    /// <summary>FITS → any other picture is stretched; a colour camera's raw frame can be debayered or kept mono.</summary>
    public bool ShowFitsDebayer => !IsTool && TargetCategory == FormatCategory.Image && TargetId != "tiff";
    /// <summary>Camera RAW → pictures (#1551): as <see cref="Preset.RawDevelopment"/> applies them.</summary>
    // As Preset.DevelopsRaw: not "same as source", nor raster bands.
    public bool ShowCameraRaw => !IsTool && !IsRasterBands && TargetCategory == FormatCategory.Image;
    /// <summary>Colour-mapped PNG preview for single-band GeoTIFF / .hgt rasters (#155): shown when PNG and Maps is on (or already set).</summary>
    public bool ShowRasterColours => !IsTool && !IsRasterBands && TargetId == "png" && (_geoShown || _edit.Image.RasterColours != Core.Presets.RasterColours.Off);
    public bool ShowIco => TargetId == "ico";
    /// <summary>PDF options (also used when a PDF source becomes images) mean nothing for font, data, 3D and geospatial targets.</summary>
    public bool ShowPdf => !IsTool && !IsRasterBands && TargetCategory is not (FormatCategory.Font
        or FormatCategory.Data or FormatCategory.Model3D or FormatCategory.Geo);
    /// <summary>"Save as ZIP" is offered for geospatial targets, whose results are several files (a Shapefile) or travel zipped.</summary>
    public bool ShowZipResult => TargetCategory == FormatCategory.Geo;
    public bool ShowPdfBuild => TargetId == "pdf";
    public bool ShowSourceBookmarks => ShowPdfBuild && Merge;

    /// <summary>The merge paper option is offered only for a merged PDF.</summary>
    public bool ShowMergePaper => ShowPdfBuild && Merge;

    /// <summary>The shared paper and orientation are shown only while fitting is enabled.</summary>
    public bool ShowMergePaperSettings => ShowMergePaper && NormalizeMergePaper;

    /// <summary>Page size and margin of a PDF built from pictures.</summary>
    public bool ShowPageSize => ShowPdfBuild;
    public bool ShowPdfSplit => TargetId == "pdf";
    public bool ShowPageGroups => ShowPdfSplit && PageOutput.Value == ViewModels.PageOutput.Groups;

    /// <summary>A file per range (#1832) has no number; its hint says each range between commas is a file.</summary>
    public bool ShowPerRangeHint => ShowPdfSplit && PageOutputs.PerRange(PageOutput.Value, GroupKind.Value);
    public bool ShowGroupSize => ShowPageGroups && !ShowPerRangeHint;

    /// <summary>The hint in the empty Pages box: with a file per range it shows ranges that become files.</summary>
    public string PageRangeHint => _loc[ShowPerRangeHint ? "pages.range_hint_per_range" : "presets.page_range_hint"];

    /// <summary>
    /// "Ask every time" under Pages: wherever the pages are, except a merge, where one range would go for every file
    /// (AskedPages.Asks).
    /// </summary>
    public bool ShowAskPages => ShowPdf && !(TargetId == "pdf" && Merge);
    public bool ShowAskPagesHint => ShowAskPages && AskPageRange;

    /// <summary>
    /// "Ask every time" for the compression (Preset.AskCompression, #1353), under the setting it asks for: the picture
    /// quality or the PDF level. Not for a merge (AskedCompression.Asks).
    /// </summary>
    [ObservableProperty]
    private bool _askCompression;

    /// <summary>
    /// Only for the targets the window can estimate (AskedCompression.LossyImageTargets) or the source's own format.
    /// </summary>
    public bool ShowAskCompressionImage => ShowImage && ShowQuality && !_original.JoinsImages && !IsRasterBands
        && (TargetId == BuiltInData.SameAsSource || AskedCompression.LossyImageTargets.Contains(TargetId));
    public bool ShowAskCompressionPdf => ShowPdfCompression && !Merge;

    /// <summary>Compression is for PDF → PDF; Ghostscript and metadata only matter while it is on.</summary>
    public bool ShowPdfCompression => TargetId == "pdf";

    /// <summary>Flatten (#2140) is for PDF → PDF too, but not where files become one PDF: PDFs are merged as they are.</summary>
    public bool ShowPdfFlatten => ShowPdfCompression && !Merge;
    public bool ShowSheets => ShowPdfBuild && _original.Pdf.MakesSheets;

    /// <summary>XLSX: what a PDF, a Word document or a web page becomes (its tables, PdfTablesConverter and DocumentTablesConverter).</summary>
    public bool ShowPdfTablesNote => TargetId == "xlsx";

    /// <summary>The spreadsheets a document's tables become (PdfTablesConverter, DocumentTablesConverter): merged cells.</summary>
    public bool ShowMergedCells => TargetId is "xlsx" or "ods" or "csv";
    public bool ShowPdfCompressionOptions => ShowPdfCompression && CompressionLevel.Value != PdfCompression.None;

    /// <summary>PDF → a single-image format: the pages can be stacked into one tall image (TIFF, GIF, APNG and MNG keep pages).</summary>
    public bool ShowPdfCombine => TargetCategory == FormatCategory.Image
        && TargetId is not ("tiff" or "gif" or "apng" or "mng" or "ico" or "cur" or "icns" or "svg" or "pdf");
    public bool ShowDocument => TargetId == "pdf";
    /// <summary>Markdown can't hold pictures: they go into a folder next to it, or are left out.</summary>
    public bool ShowLeaveOutPictures => TargetId == "md";
    /// <summary>
    /// Playback speed: for the formats an animation stays animated in (an animated GIF, WebP, APNG, MNG or AVIF).
    /// Other targets get one frame.
    /// </summary>
    public bool ShowAnimationSpeed => TargetId is "gif" or "webp" or "apng" or "mng" or "jxl" or "avif" or BuiltInData.SameAsSource;
    /// <summary>
    /// Tracing options: raster images reach SVG only by tracing. For other sources (a drawing) the options
    /// are ignored.
    /// </summary>
    public bool ShowTrace => TargetId is "svg" or "svgz";

    /// <summary>The G-code view, for the targets a toolpath is drawn into, while the 3D or CAD field is on.</summary>
    public bool ShowGcode => _gcodeShown && !IsTool && !IsRasterBands && (TargetId is "pdf" or "svg" || TargetCategory == FormatCategory.Image);
    public bool ShowTraceColors => TraceMode.Value == TracingMode.Color;
    public bool ShowPercent => Resize.Value == ResizeMode.Percent;
    public bool ShowLongEdge => Resize.Value == ResizeMode.LongEdge;
    public bool ShowWidth => Resize.Value == ResizeMode.Width;
    public bool ShowCustom => Resize.Value == ResizeMode.Custom;
    public bool ShowMinShortEdge => Resize.Value == ResizeMode.MinShortEdge;
    public bool ShowResizeFilter => Resize.Value != ResizeMode.None;
    public bool ShowMargin => PageSize.Value != PdfPageSize.FitImage;
    public bool ShowSubfolder => Location.Value == OutputLocation.Subfolder;
    public bool ShowCustomFolder => Location.Value == OutputLocation.CustomFolder && !(IsCopyToFolder && BrowserSaveFolder);
    /// <summary>Copy to folder can save into the folder for files from a browser instead of a folder of its own (#1617).</summary>
    public bool ShowBrowserSaveFolder => IsCopyToFolder && Location.Value == OutputLocation.CustomFolder;

    /// <summary>An emptied box is no limit; at most 4 GB, the largest file FAT32 (and many sites) take.</summary>
    private static double SizeLimit(decimal? megabytes) => (double)Math.Clamp(megabytes ?? 0, 0, 4096);

    public string? NameError => string.IsNullOrWhiteSpace(Name) ? _loc["presets.name_required"] : null;
    public bool IsValid => NameError is null && SizeRangeError is null && DestinationError is null && CustomSizeError is null;

    /// <summary>
    /// The width × height boxes, while shown: a stretch needs both sides, a box that keeps the aspect at least one.
    /// </summary>
    public string? CustomSizeError => ShowImage && ShowCustom && (LockAspect ? CustomWidth is null && CustomHeight is null : CustomWidth is null || CustomHeight is null)
        ? _loc["presets.custom_size_missing"]
        : null;

    /// <summary>A size from the range's boxes in megabytes.</summary>
    private decimal? Megabytes(decimal? size) => ImageSizeUnit.Value == FileSizeUnit.KB ? size / 1000 : size;

    /// <summary>Writes the edits into the original preset. Returns false if the input is invalid.</summary>
    public bool Apply()
    {
        if (!IsValid)
            return false;

        // Keep a built-in preset's translatable name unless the user actually renamed it.
        if (_original.NameKey is null || Name.Trim() != _loc.DisplayName(_original))
            _original.Name = Name.Trim();
        Labels.Apply(_original);

        _original.TargetFormat = TargetId;
        var image = _original.Image;
        image.Quality = Math.Clamp(Quality, 1, 100);
        // Only where the field is shown, a limit left behind by a JPG target fits nothing.
        image.MaxSizeMb = ShowQuality ? SizeLimit(Megabytes(ImageMaxSize)) : 0;
        image.MinSizeMb = ShowImageSize ? SizeLimit(Megabytes(ImageMinSize)) : 0;
        image.MaxSizeKeepsPixels = image.MaxSizeMb > 0 && MaxSizeKeepsPixels;
        if (Resize.Value == ResizeMode.Custom)
        {
            // Custom sizing is stored as CustomSize with Resize None, never as a resize name an older version rejects
            // (it would read presets.json as broken and fall back to the built-in presets, and the next save would
            // write those over the user's own; issue #576).
            image.Resize = ResizeMode.None;
            // An empty side is free with the aspect kept (#1270). The card can be hidden for another target, where a box
            // nobody can fix falls back to the defaults instead of blocking the save.
            var (width, height) = (CustomWidth, CustomHeight);
            if (!LockAspect || width is null && height is null)
                (width, height) = (width ?? 1920, height ?? 1080);
            static int Side(int? side) => side is { } px ? Math.Clamp(px, CustomImageSize.MinSide, CustomImageSize.MaxSide) : CustomImageSize.FreeSide;
            image.CustomSize = new CustomImageSize { Width = Side(width), Height = Side(height), LockAspect = LockAspect, ShrinkOnly = LockAspect && ShrinkOnly };
            image.MinShortEdge = null;
        }
        else if (Resize.Value == ResizeMode.MinShortEdge)
        {
            // Stored the same way, as MinShortEdge with Resize None (issue #652).
            image.Resize = ResizeMode.None;
            image.CustomSize = null;
            image.MinShortEdge = Math.Clamp(MinShortEdge, CustomImageSize.MinSide, CustomImageSize.MaxSide);
        }
        else
        {
            image.Resize = Resize.Value;
            image.CustomSize = null;
            image.MinShortEdge = null;
        }
        // Only images and PDFs are turned; for any other target a rotation left over from an earlier target would make
        // every file fail ("can only turn images") with nothing on screen to turn it off.
        image.Rotation = CanTurn ? Rotation.Value : ImageRotation.None;
        image.Flip = CanTurn ? Flip.Value : ImageFlip.None;
        image.ResizePercent = Math.Clamp(ResizePercent, 1, 1000);
        image.LongEdge = Math.Clamp(LongEdge, 16, 20000);
        image.Width = Math.Clamp(Width, 16, 20000);
        image.Dpi = SetDpi ? Math.Clamp(Dpi, 36, 2400) : null;
        image.KeepMetadata = KeepMetadata;
        image.KeepColorProfile = KeepColorProfile;
        image.Grayscale = Grayscale;
        image.CleanScan = CleanScan.Value;
        image.RemoveBackground = RemoveBackground;
        image.BackgroundTolerance = Math.Clamp(BackgroundTolerance, 0, 100);
        image.KeepEnclosedBackground = KeepEnclosedBackground;
        image.Background = string.IsNullOrWhiteSpace(Background) ? "#FFFFFF" : Background.Trim();
        image.TiffCompression = TiffCompression.Value;
        // A filter hidden with "Original size" isn't kept: it would still apply to the format caps and the size fit.
        image.ResizeFilter = ShowResizeFilter ? ResizeFilter.Value : Filee.Core.Presets.ResizeFilter.Auto;
        image.WebpLossless = WebpLossless;
        image.MultiPageTiff = MultiPageTiff;
        image.FitsTiff = FitsTiffMode.Value;
        image.FitsDebayer = FitsDebayer;
        // Kept while hidden (another target): they come back with a picture target, and only a picture develops them.
        // Written only when the card changed them, so settings saved from Develop RAW meanwhile aren't put back.
        if (JsonSerializer.Serialize(_raw) is var raw && raw != _rawOpened)
            (image.Raw, _rawOpened) = (_raw.IsNeutral ? null : _raw.Clone(), raw);
        image.AdjustEachRaw = RawAdjustEach;
        image.RasterColours = ShowRasterColours ? RasterColours.Value : Core.Presets.RasterColours.Off;
        image.RasterBands = IsRasterBands ? _edit.Image.RasterBands : Core.Presets.RasterBands.Off;
        image.IcoSizes = IcoSizes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var v) ? v : 0)
            .Where(v => v is > 0 and <= 256)
            .Distinct()
            .ToList();
        if (image.IcoSizes.Count == 0)
            image.IcoSizes = [256, 48, 32, 16];
        // Only where the option is shown: a speed chosen for GIF and left behind by a JPG target saves nothing.
        image.AnimationSpeed = ShowAnimationSpeed ? AnimationSpeed.Value : 1;

        var pdf = _original.Pdf;
        pdf.MergeIntoSingle = Merge;
        pdf.SourceBookmarks = SourceBookmarks;
        pdf.InsertBlankPageBetweenFiles = InsertBlankPageBetweenFiles;
        pdf.NormalizeMergePaper = NormalizeMergePaper;
        pdf.MergePaper = MergePaper.Value;
        pdf.MergeOrientation = MergeOrientation.Value;
        pdf.PageSize = PageSize.Value;
        pdf.MarginMm = Math.Clamp(MarginMm, 0, 100);
        pdf.RenderDpi = Math.Clamp(RenderDpi, 36, 1200);
        pdf.PageRange = PageRange.Trim();
        pdf.AskPageRange = ShowAskPages && AskPageRange;
        _original.AskCompression = AskCompression && (ShowAskCompressionImage || ShowAskCompressionPdf);
        var (split, every, parts, ranges) = PageOutputs.Settings(PageOutput.Value, GroupKind.Value, GroupSize);
        pdf.SplitPages = split;
        // One PDF keeps the numbers of a split, as the pages window does, for when it is chosen again.
        if (split)
            (pdf.SplitEvery, pdf.SplitParts, pdf.SplitRanges) = (every, parts, ranges);
        pdf.CombinePages = CombinePages;
        pdf.TrimPageMargins = TrimPageMargins;
        pdf.SplitTallImage = SplitTallImage;
        pdf.Compression = CompressionLevel.Value;
        pdf.CompressWithGhostscript = CompressWithGhostscript;
        // Only where the box is shown (#2140): a PDF target without text recognition or merging.
        pdf.Flatten = ShowPdfFlatten && FlattenPdf;
        if (ShowSheets)
        {
            pdf.PagesPerSheet = PagesPerSheet.Value;
            pdf.SheetPaper = SheetPaper.Value;
            pdf.SheetOrientation = SheetOrientation.Value;
            pdf.SheetOrder = SheetOrder.Value;
            pdf.SheetMarginMm = Math.Clamp(SheetMarginMm, 0, 50);
            pdf.SheetGapMm = Math.Clamp(SheetGapMm, 0, 50);
            pdf.SheetBorders = SheetBorders;
        }
        // Only for a PDF target, where they are shown: a password left behind by it must not lock nothing.
        pdf.Watermark = ShowPdfBuild ? Watermark.Trim() : "";
        pdf.PageNumbers = ShowPdfBuild && PageNumbers;
        // PDF/A can't be encrypted, so the box is off while it is ticked.
        pdf.Password = ShowPdfBuild && !PdfA ? PdfPassword : "";
        pdf.PasswordLeftOut = false;
        // OCR is out of scope (Fase 1): no card shows it, and saving a preset turns it off.
        pdf.Ocr = false;
        _original.Document.PdfA = PdfA;
        // Only where the option is shown.
        _original.Document.LeaveOutPictures = ShowLeaveOutPictures && LeaveOutPictures;
        _original.Document.MergedCells = MergedCells.Value;

        _original.Trace.Mode = TraceMode.Value;
        _original.Trace.Colors = Math.Clamp(TraceColors, TracingOptions.MinColors, TracingOptions.MaxColors);
        _original.Trace.Detail = Math.Clamp(TraceDetail, 0, 100);
        _original.Trace.LimitPathCommands = LimitPathCommands;
        // A view kept while the card is hidden by the field switches: turning them on again shows it unchanged.
        _original.Gcode.View = !IsTool && !IsRasterBands && (TargetId is "pdf" or "svg" || TargetCategory == FormatCategory.Image) ? GcodeView.Value : default;
        _original.Translate.TargetLanguage = TargetLanguage.Value;
        _original.Translate.Enabled = ShowTranslate;

        var output = _original.Output;
        // Asking keeps the location it had: a Filee that can't ask (or one from before it) saves there.
        output.AskEveryTime = Location.Value is null;
        if (Location.Value is { } location)
            output.Location = location;
        output.SubfolderName = string.IsNullOrWhiteSpace(SubfolderName) ? "converted" : SubfolderName.Trim();
        // Only with a subfolder, where it is offered: a box ticked there must not stay on hidden behind another location.
        output.SubfolderOnlyForSeveralFiles = ShowSubfolder && SubfolderOnlyForSeveralFiles;
        output.CustomFolder = CustomFolder.Trim();
        output.FileNamePattern = string.IsNullOrWhiteSpace(Pattern) ? "{name}" : Pattern.Trim();
        output.Conflict = Conflict.Value;
        output.KeepDates = KeepDates;
        // Only for geospatial targets, where it is offered: a box ticked for Shapefile must not zip a later PNG.
        output.ZipResult = ShowZipResult && ZipResult;
        output.ReplaceOriginal = ShowReplaceOriginal && ReplaceOriginal;
        output.TrashOriginalAfterConvert = ShowReplaceOriginal && TrashOriginal;
        output.MoveInsteadOfCopy = IsCopyToFolder && MoveInsteadOfCopy;
        output.BrowserSaveFolder = ShowBrowserSaveFolder && BrowserSaveFolder;
        return true;
    }

    /// <summary>Playback multipliers using the user's regional decimal separator.</summary>
    private static string SpeedLabel(double speed) => speed.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "×";

}