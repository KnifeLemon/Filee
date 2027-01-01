// Editable view of one Preset. Shared by the Presets page and the preset popup (right-click / ✎ on the donut),
// so both always show exactly the same editor.
//
// Works on a clone; Apply() copies the edits back into the original preset (Cancel = just drop the VM).

using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Ocr;
using Filee.Engines.Translation;
using Filee.Engines.Upscale;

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

/// <summary>The unit of a video's size limit in the preset editor (#680); the preset itself keeps megabytes or a percentage.</summary>
public enum VideoSizeUnit
{
    MB,
    Percent,
}

/// <summary>
/// The number of a video split into parts in the preset editor (#1259): seconds or minutes per part, or the equal parts.
/// The preset itself keeps seconds (MediaOptions.SplitEverySeconds) or the parts (MediaOptions.SplitParts).
/// </summary>
public enum VideoSplitKind
{
    Seconds,
    Minutes,
    EqualParts,
}

/// <summary>A value with a localized label for combo boxes.</summary>
public sealed record Choice<T>(T Value, string Label, string? Detail = null) : IChoice
{
    public override string ToString() => Label;
}

/// <summary>
/// A language in the preset editor's OCR lists. Whether it needs a download depends on the other languages chosen
/// (<see cref="ShowDownload"/>), so the lists keep one object per language and only its <see cref="Detail"/> changes.
/// </summary>
/// <param name="download">The size of its download, or null when its data is there already.</param>
public sealed partial class OcrLanguageChoice(string value, string label, bool visionReads, string? download) : ObservableObject, IChoice
{
    public string Value => value;
    public string Label => label;

    /// <summary>Apple Vision reads it on this computer.</summary>
    public bool VisionReads => visionReads;

    [ObservableProperty] private string? _detail;

    /// <param name="tesseractReads">Tesseract reads the chosen languages, not Apple Vision: it needs the data of each.</param>
    public void ShowDownload(bool tesseractReads) => Detail = tesseractReads || !visionReads ? download : null;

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
    private static readonly HashSet<string> LossyTargets = ["jpg", "webp", "avif", "heic", "jxl"];

    /// <summary>Audio targets without a bitrate or quality to choose.</summary>
    private static readonly HashSet<string> LosslessAudioTargets = ["wav", "flac", "aiff", "wv", "tta", "w64"];

    /// <summary>Sentinel <see cref="Choice{T}.Value"/> for the custom maximum height item in <see cref="MaxHeights"/>.</summary>
    public const int CustomMaxHeightValue = -1;

    private static readonly int[] MaxHeightSteps = [0, 2160, 1440, 1080, 720, 480];
    /// <summary>
    /// The audio bitrates offered, 0 for the one the quality picks (also in the compression window, #1353). 32-64 kbit/s:
    /// speech (Opus is still clear at 32 kbit/s mono), small files.
    /// </summary>
    internal static readonly int[] BitrateSteps = [0, 32, 48, 64, 96, 128, 192, 256, 320];
    private static readonly int[] SampleRateSteps = [0, 8000, 16000, 22050, 44100, 48000];

    private readonly Preset _original;
    private readonly Preset _edit;
    private readonly ILocalizer _loc;

    /// <summary>"From the preset gallery (…)" for a preset installed from there (#1530); null for every other.</summary>
    public string? GalleryNote { get; }

    /// <summary>The Watermark card (#2093): a logo on every picture the preset writes.</summary>
    public WatermarkCardViewModel LogoWatermark { get; }

    /// <summary>
    /// With a watermark, a preset that replaces the originals or puts them in the Trash leaves only the watermarked
    /// pictures where they were: the card says so.
    /// </summary>
    public bool ShowWatermarkOriginalsHint => LogoWatermark.IsOn && ShowReplaceOriginal && (ReplaceOriginal || TrashOriginal);

    public PresetEditorViewModel(Preset preset, ILocalizer loc, IReadOnlySet<string>? turnedOff = null, bool folderInput = false)
        : this(preset, loc, turnedOff, null, folderInput)
    {
    }

    /// <param name="visionReads">Which languages Apple Vision reads, for tests; by default what this computer's does.</param>
    internal PresetEditorViewModel(Preset preset, ILocalizer loc, IReadOnlySet<string>? turnedOff, Func<string, bool>? visionReads,
        bool folderInput = false)
    {
        _original = preset;
        _edit = preset.Clone();
        _loc = loc;
        FolderInput = folderInput || preset.TargetFormat == "iso";
        Labels = new SliceLabelFields(preset, loc);
        LogoWatermark = new WatermarkCardViewModel(_edit.Image.Watermark, loc);
        LogoWatermark.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WatermarkCardViewModel.IsOn))
                OnPropertyChanged(nameof(ShowWatermarkOriginalsHint));
        };
        GalleryNote = preset.Gallery is { } gallery ? loc.Format("presets.from_gallery", gallery) : null;

        // ~150 formats in registry order, which groups them by category; the category is shown next to each name
        // and typing the first letters of a name jumps to it.
        Targets =
        [
            .. FolderInput ? Array.Empty<Choice<string>>() : [new Choice<string>(BuiltInData.SameAsSource, loc["presets.same_as_source"]),
                // #1490: a video's sound as it is; on other files the preset is greyed (PresetAvailability).
                new Choice<string>(BuiltInData.SameAsAudio, loc["presets.same_as_audio"], FormatLabels.Category(loc, FormatCategory.Video))],
            .. FormatRegistry.Known
                .Where(f => f.Writable && (!FolderInput || BuiltInData.SupportsFolderTarget(f.Id)) && (turnedOff is null || FormatFields.IsShown(f.Id, turnedOff)))
                .Select(f => new Choice<string>(
                    f.Id,
                    f.Id == FormatRegistry.Folder ? loc["presets.target_folder"] : f.DisplayName,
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
        // Each language under its own name; one not downloaded yet shows its size (it downloads with the first file).
        // On a Mac, Apple Vision reads the common languages without a download (ShowOcrDownloads).
        var vision = new VisionConverter();
        OcrHint = loc[vision.GetStatus().IsAvailable ? "presets.ocr_hint_macos" : "presets.ocr_hint"];
        OcrLanguageChoices = [.. OcrLanguages.All
            .OrderBy(l => l.Code != OcrLanguages.Default).ThenBy(l => l.NativeName, StringComparer.CurrentCulture)
            .Select(l => new OcrLanguageChoice(l.Code, l.NativeName, (visionReads ?? vision.Reads)(l.Code),
                OcrLanguages.IsInstalled(l.Code) ? null : loc.Format("presets.ocr_language_size", $"{l.Size / 1_000_000.0:0.#} MB")))];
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
        MediaQualities = Enum.GetValues<MediaQuality>().Select(v => new Choice<MediaQuality>(v, loc[$"presets.media_quality.{v}"])).ToList();
        MergedCellsChoices = Enum.GetValues<MergedCells>().Select(v => new Choice<MergedCells>(v, loc[$"presets.merged_cells.{v}"])).ToList();
        MaxHeights =
        [
            .. MaxHeightSteps.Select(h => new Choice<int>(h, h == 0 ? loc["presets.max_height.original"] : $"{h}p")),
            new Choice<int>(CustomMaxHeightValue, loc["presets.max_height.custom"]),
        ];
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
        VideoOutputChoices = [new(false, loc["presets.video_one"]), new(true, loc["presets.video_parts"])];
        VideoSplitKinds =
        [
            new(ViewModels.VideoSplitKind.Seconds, loc["presets.split_seconds"]),
            new(ViewModels.VideoSplitKind.Minutes, loc["presets.split_minutes"]),
            new(ViewModels.VideoSplitKind.EqualParts, loc["pages.equal_parts"]),
        ];
        HdrVideos = Enum.GetValues<HdrVideo>().Select(v => new Choice<HdrVideo>(v, loc[$"presets.hdr_video.{v}"])).ToList();
        SheetPapers = Enum.GetValues<PdfSheetPaper>().Select(v => new Choice<PdfSheetPaper>(v, loc[$"presets.sheet_paper.{v}"])).ToList();
        SheetOrientations = Enum.GetValues<PdfSheetOrientation>().Select(v => new Choice<PdfSheetOrientation>(v, loc[$"presets.sheet_orientation.{v}"])).ToList();
        SheetOrders = Enum.GetValues<PdfSheetOrder>().Select(v => new Choice<PdfSheetOrder>(v, loc[$"presets.sheet_order.{v}"])).ToList();
        CropFrames = [new(VideoCrop.Auto, loc["presets.crop_frame.auto"]),
            .. VideoCrop.Ratios.Append(_edit.Media.CropFrame).Where(r => VideoCrop.TryParseRatio(r, out _, out _)).Distinct()
                .Select(r => new Choice<string>(r, r))];
        CropPositions = VideoCrop.Positions.Select(p => new Choice<string>(p, loc[p.Length == 0 ? "presets.crop_position.center" : $"presets.crop_position.{p}"])).ToList();
        AudioBitrates = Steps(BitrateSteps, _edit.Media.AudioBitrateKbps, k => k == 0 ? loc["presets.audio_bitrate.auto"] : $"{k} kbps");
        AudioChannelChoices = new[] { 0, 1, 2 }.Select(c => new Choice<int>(c, loc[$"presets.audio_channels.{c}"])).ToList();
        SampleRates = Steps(SampleRateSteps, _edit.Media.AudioSampleRate,
            r => r == 0 ? loc["presets.sample_rate.source"] : $"{r / 1000.0:0.##} kHz");
        WavFormats = Enum.GetValues<WavSampleFormat>().Select(v => new Choice<WavSampleFormat>(v, loc[$"presets.wav_format.{v}"])).ToList();
        IsoFileSystems = Enum.GetValues<IsoFileSystem>().Select(v => new Choice<IsoFileSystem>(v, v == Core.Presets.IsoFileSystem.Joliet ? "ISO 9660 + Joliet" : "UDF 2.01")).ToList();
        ArchiveLevels = Enum.GetValues<ArchiveLevel>().Select(v => new Choice<ArchiveLevel>(v, loc[$"presets.archive_level.{v}"])).ToList();
        TraceModes = Enum.GetValues<TracingMode>().Select(v => new Choice<TracingMode>(v, loc[$"presets.trace_mode.{v}"])).ToList();
        // Version names stay as AutoCAD calls them, in every language.
        CadVersions = Enum.GetValues<CadVersion>().Select(v => new Choice<CadVersion>(v,
            v == Core.Presets.CadVersion.SameAsSource ? loc["presets.cad_version.same"] : "AutoCAD " + v.ToString()["AutoCad".Length..])).ToList();
        CadColorChoices = Enum.GetValues<CadColors>().Select(v => new Choice<CadColors>(v, loc[$"presets.cad_colors.{v}"])).ToList();
        ModelMeshQualities = new[] { MeshQuality.Coarse, MeshQuality.Normal, MeshQuality.Fine }
            .Select(v => new Choice<MeshQuality>(v, loc[$"presets.model_mesh_quality.{v}"])).ToList();
        FileUnits = Enum.GetValues<ModelUnit>().Select(v => new Choice<ModelUnit>(v, loc[$"presets.file_unit.{v}"])).ToList();
        _stepShown = turnedOff is null || FormatFields.IsShown("step", turnedOff);
        GcodeViews = Enum.GetValues<GcodeView>().Select(v => new Choice<GcodeView>(v, loc[$"presets.gcode_view.{v}"])).ToList();
        // G-code belongs to the 3D and CAD fields only: with both off, its card is left out like its files' slots.
        _gcodeShown = turnedOff is null || FormatFields.IsShown("gcode", turnedOff);
        // Colour-mapped raster previews belong to the Maps field: hidden while Maps is off unless already chosen.
        _geoShown = turnedOff is null || !turnedOff.Contains("geo", StringComparer.OrdinalIgnoreCase);
        // A speed set outside the editor (a hand-edited preset file) is offered too, instead of being lost.
        AnimationSpeeds = [.. ImageOptions.AnimationSpeeds.Append(_edit.Image.PlaybackSpeed).Distinct().Order()
            .Select(s => new Choice<double>(s, s == 1 ? loc["presets.animation_speed.original"] : SpeedLabel(s)))];
        SpokenLanguageChoices =
        [
            new Choice<string>(WhisperLanguages.Auto, loc["presets.spoken_language.auto"]),
            .. WhisperLanguages.All
                .OrderBy(l => l.DisplayName, StringComparer.CurrentCulture)
                .Select(l => new Choice<string>(l.Code, l.DisplayName))
        ];

        _name = string.IsNullOrWhiteSpace(_edit.Name) ? loc.DisplayName(_edit) : _edit.Name;
        if (FormatRegistry.FindById(_edit.TargetFormat) is { Writable: true } hidden
            && turnedOff is not null && !FormatFields.IsShown(hidden.Id, turnedOff))
        {
            _target = new Choice<string>(hidden.Id, hidden.DisplayName, FormatLabels.Category(loc, hidden.Category));
            _hiddenTarget = hidden.DisplayName;
            _hiddenTargetNote = loc.Format("presets.target_hidden", hidden.DisplayName);
        }
        else
            _target = Targets.FirstOrDefault(t => t.Value == _edit.TargetFormat) ?? Targets.First(t => t.Value == (FolderInput ? "iso" : BuiltInData.SameAsSource));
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
        _headerLeft = _edit.Pdf.HeaderLeft;
        _headerCenter = _edit.Pdf.HeaderCenter;
        _headerRight = _edit.Pdf.HeaderRight;
        _footerLeft = _edit.Pdf.FooterLeft;
        _footerCenter = _edit.Pdf.FooterCenter;
        _footerRight = _edit.Pdf.FooterRight;
        _pdfPassword = _edit.Pdf.Password;
        _ocr = _edit.Pdf.Ocr;
        var ocrLanguages = OcrLanguages.Parse(_edit.Pdf.OcrLanguage).Select(l => OcrLanguageChoices.First(c => c.Value == l.Code)).ToList();
        _ocrLanguage = ocrLanguages[0];
        MoreOcrLanguages = [.. ocrLanguages.Skip(1)];
        MoreOcrLanguages.CollectionChanged += (_, _) => RefreshOcrLanguagesToAdd();
        RefreshOcrLanguagesToAdd();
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
        _mediaQuality = MediaQualities.First(q => q.Value == _edit.Media.Quality);
        _mergedCells = MergedCellsChoices.FirstOrDefault(m => m.Value == _edit.Document.MergedCells) ?? MergedCellsChoices[0];
        var storedMaxHeight = _edit.Media.MaxHeight;
        if (MaxHeightSteps.Contains(storedMaxHeight))
        {
            _maxHeight = MaxHeights.First(h => h.Value == storedMaxHeight);
            _customMaxHeight = storedMaxHeight > 0 ? storedMaxHeight : 1080;
        }
        else
        {
            _maxHeight = MaxHeights.First(h => h.Value == CustomMaxHeightValue);
            _customMaxHeight = storedMaxHeight;
        }
        _cropFrame = CropFrames.FirstOrDefault(c => c.Value == _edit.Media.CropFrame) ?? CropFrames[0];
        _cropPosition = CropPositions.FirstOrDefault(c => c.Value == _edit.Media.CropPosition) ?? CropPositions[0];
        _pagesPerSheet = SheetLayouts.FirstOrDefault(c => c.Value == (_edit.Pdf.SheetOrder == PdfSheetOrder.Booklet ? 2 : _edit.Pdf.PagesPerSheet)) ?? SheetLayouts.First(c => c.Value == 4);
        _sheetPaper = SheetPapers.FirstOrDefault(c => c.Value == _edit.Pdf.SheetPaper) ?? SheetPapers[0];
        _sheetOrientation = SheetOrientations.FirstOrDefault(c => c.Value == _edit.Pdf.SheetOrientation) ?? SheetOrientations[0];
        _sheetOrder = SheetOrders.FirstOrDefault(c => c.Value == _edit.Pdf.SheetOrder) ?? SheetOrders[0];
        _sheetMarginMm = _edit.Pdf.SheetMarginMm;
        _sheetGapMm = _edit.Pdf.SheetGapMm;
        _sheetBorders = _edit.Pdf.SheetBorders;
        _audioBitrate = AudioBitrates.First(b => b.Value == _edit.Media.AudioBitrateKbps);
        _removeAudio = _edit.Media.RemoveAudio;
        _videoOutput = VideoOutputChoices[_edit.Media.Splits ? 1 : 0];
        // Whole minutes show as minutes; 90 seconds stays 90 seconds.
        var (splitKind, splitSize) = _edit.Media switch
        {
            { SplitParts: > 1 } m => (ViewModels.VideoSplitKind.EqualParts, m.SplitParts),
            { SplitEverySeconds: > 0 } m when m.SplitEverySeconds % 60 == 0 => (ViewModels.VideoSplitKind.Minutes, m.SplitEverySeconds / 60),
            { SplitEverySeconds: > 0 } m => (ViewModels.VideoSplitKind.Seconds, m.SplitEverySeconds),
            _ => (ViewModels.VideoSplitKind.Minutes, 10),
        };
        _videoSplitKind = VideoSplitKinds.First(k => k.Value == splitKind);
        _videoSplitSize = splitSize;
        _audioChannels = AudioChannelChoices.FirstOrDefault(c => c.Value == _edit.Media.AudioChannels) ?? AudioChannelChoices[0];
        _sampleRate = SampleRates.First(r => r.Value == _edit.Media.AudioSampleRate);
        _wavFormat = WavFormats.First(f => f.Value == _edit.Media.WavFormat);
        _videoCodecValue = _edit.Media.VideoCodec;
        _audioCodecValue = _edit.Media.AudioCodec;
        _hardwareEncoding = _edit.Media.HardwareEncoding;
        _videoBitrateMbps = _edit.Media.VideoBitrateKbps / 1000m;
        _constantBitrate = _edit.Media.ConstantBitrate;
        _turnUpright = _edit.Media.TurnUpright;
        _readPictureSubtitles = _edit.Media.ReadPictureSubtitles;
        _hdrVideo = HdrVideos.FirstOrDefault(c => c.Value == _edit.Media.HdrVideo) ?? HdrVideos[0];
        _caption = _edit.Media.Caption;
        _translateCaptions = _edit.Media.TranslateCaptions;
        _keepOriginalCaptions = _edit.Media.KeepOriginalCaptions;
        _spokenLanguage = SpokenLanguageChoices.FirstOrDefault(l => string.Equals(l.Value, _edit.Media.SpokenLanguage, StringComparison.OrdinalIgnoreCase))
            ?? SpokenLanguageChoices[0];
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
            new Choice<string>("bn", "বাংলা"),
            new Choice<string>("et", "Eesti")
        ];
        _targetLanguage = TranslationLanguageChoices.FirstOrDefault(l => string.Equals(l.Value, _edit.Translate.TargetLanguage, StringComparison.OrdinalIgnoreCase))
            ?? TranslationLanguageChoices[0];
        _upscaleScale = _edit.Upscale.Scale > 0 ? _edit.Upscale.Scale : 4;
        UpscaleTileSizes = UpscaleOptions.TileSizes
            .Select(size => new Choice<int>(size, size == 0 ? loc["upscale.tile_auto"] : $"{size} px"))
            .ToList();
        var effectiveTile = UpscaleOptions.EffectiveTileSize(_edit.Upscale.TileSize);
        _upscaleTileSize = UpscaleTileSizes.First(t => t.Value == effectiveTile);
        _selectedUpscaleModel = UpscaleModels.FirstOrDefault(m => string.Equals(m.Id, _edit.Upscale.Model, StringComparison.OrdinalIgnoreCase))
            ?? UpscaleModels.FirstOrDefault();
        _isoFileSystem = IsoFileSystems.First(v => v.Value == _edit.Archive.IsoFileSystem);
        _isoVolumeLabel = _edit.Archive.IsoVolumeLabel;
        _askIsoVolumeLabel = _edit.Archive.AskIsoVolumeLabel;
        _archiveLevel = ArchiveLevels.First(l => l.Value == _edit.Archive.Level);
        _combineIntoOne = _edit.Archive.CombineIntoOne;
        _saveEveryFrame = _edit.Media.SaveEveryFrame;
        _extractMotionPhoto = _edit.Media.ExtractMotionPhoto;
        _livePhotoValue = _edit.Media.LivePhoto;
        _livePhotoStart = _edit.Media.LivePhotoStart;
        _livePhotoLength = _edit.Media.LivePhotoLength;
        _livePhotoCover = _edit.Media.LivePhotoCover;
        _ringtoneStart = _edit.Media.RingtoneStart;
        _ringtoneLength = _edit.Media.RingtoneLength;
        _askRingtonePart = _edit.Media.AskRingtonePart;
        _frameInterval = _edit.Media.FrameInterval > 0 ? _edit.Media.FrameInterval : 1;
        _isSlideshow = _edit.Media.Slideshow;
        _slideSeconds = _edit.Media.SlideDuration;
        _crossfade = _edit.Media.Crossfade;
        _isFrameSequence = _edit.Media.FrameSequence;
        _sequenceFrameRate = _edit.Media.EffectiveSequenceFrameRate;
        _isPictureAudioVideo = _edit.Media.PictureAudioVideo;
        _traceMode = TraceModes.First(m => m.Value == _edit.Trace.Mode);
        _cadVersion = CadVersions.First(v => v.Value == _edit.Cad.Version);
        _cadColors = CadColorChoices.FirstOrDefault(c => c.Value == _edit.Cad.Colors) ?? CadColorChoices[0];
        _fileUnit = FileUnits.FirstOrDefault(u => u.Value == _edit.Model.FileUnit) ?? FileUnits[0];
        _modelMeshQuality = ModelMeshQualities.FirstOrDefault(v => v.Value == _edit.Model.MeshQuality)
            ?? ModelMeshQualities.Single(v => v.Value == MeshQuality.Normal);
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
        _videoSizeUnitChoice = _edit.Media.MaxSizePercent > 0 ? VideoSizeUnits[1] : VideoSizeUnits[0];
        _videoMaxSizeMb = _edit.Media.MaxSizeMb > 0 ? (decimal)_edit.Media.MaxSizeMb : null;
        _videoMaxSizePercent = _edit.Media.MaxSizePercent > 0 ? _edit.Media.MaxSizePercent : null;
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
        _interleaveBacks = _edit.Pdf.InterleaveBacks;
        _normalizeMergePaper = _edit.Pdf.NormalizeMergePaper;
        _mergePaper = SheetPapers.First(c => c.Value == _edit.Pdf.MergePaper);
        _mergeOrientation = SheetOrientations.First(c => c.Value == _edit.Pdf.MergeOrientation);
        _marginMm = _edit.Pdf.MarginMm;
        _renderDpi = _edit.Pdf.RenderDpi;
        _editableSlides = _edit.Pdf.EditableSlides;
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
        // "Run a program" (issue #966): read for every kind (the fields are empty for the others).
        // "*" (same as source) shows as an empty output-extension field.
        _programExecutable = _edit.Program.Executable;
        _programArguments = _edit.Program.Arguments;
        _programAllFiles = _edit.Program.AllFiles;
        _programTimeout = _edit.Program.TimeoutSeconds;
        _programOutputExt = _edit.TargetFormat == BuiltInData.SameAsSource ? "" : _edit.TargetFormat;
        _programAccepts = string.Join(", ", _edit.Program.Accepts);
    }

    public string PresetId => _original.Id;
    public bool IsCopyToFolder => _original.IsCopyToFolder;
    public bool ShowConversionOutput => !IsCopyToFolder;
    public string? DestinationError => IsCopyToFolder && Location.Value is not null && !BrowserSaveFolder && string.IsNullOrWhiteSpace(CustomFolder)
        ? _loc["presets.copy_choose_folder"] : null;

    public bool IsTool => _original.IsTool;
    public bool IsRunProgram => _original.IsRunProgram;
    public bool CanChangeTarget => !IsTool;
    /// <summary>Folder actions only offer directory-capable targets and preserve the source directory.</summary>
    public bool FolderInput { get; }
    public bool ShowTarget => !IsCopyToFolder && !IsRunProgram;
    // Dates, replacing originals and ZIP results are not honoured by a program run: hide those switches.
    public bool ShowKeepDates => ShowConversionOutput && !IsRunProgram;
    public bool ShowReplaceOriginal => !FolderInput && !IsCopyToFolder && !IsRunProgram;

    public IReadOnlyList<Choice<string>> Targets { get; }
    public IReadOnlyList<Choice<ResizeMode>> ResizeModes { get; }

    /// <summary>Turning and mirroring: what the built-in rotate / flip presets do, for any image preset.</summary>
    public IReadOnlyList<Choice<ImageRotation>> Rotations { get; }
    public IReadOnlyList<Choice<ImageFlip>> Flips { get; }
    public IReadOnlyList<Choice<PdfPageSize>> PageSizes { get; }

    /// <summary>Languages Tesseract reads (PdfOptions.OcrLanguage), English first.</summary>
    public IReadOnlyList<OcrLanguageChoice> OcrLanguageChoices { get; }

    /// <summary>Languages read next to <see cref="OcrLanguage"/>, for text that mixes them (#1123); PdfOptions.OcrLanguage holds them all.</summary>
    public ObservableCollection<OcrLanguageChoice> MoreOcrLanguages { get; }

    /// <summary>The languages not chosen yet, for the "add a language" list.</summary>
    public ObservableCollection<OcrLanguageChoice> OcrLanguagesToAdd { get; } = [];

    /// <summary>The spoken languages Whisper recognizes (MediaOptions.SpokenLanguage), Auto first.</summary>
    public IReadOnlyList<Choice<string>> SpokenLanguageChoices { get; }

    public IReadOnlyList<Choice<string>> TranslationLanguageChoices { get; }

    [ObservableProperty] private Choice<string> _targetLanguage;

    public bool ShowTranslate => _original.Id == "translate" || _edit.Translate.Enabled;

    [ObservableProperty] private string _testTranslationResult = "";
    [ObservableProperty] private bool _isTestingTranslation;
    [ObservableProperty] private bool _testTranslationHasError;

    [RelayCommand]
    public async Task TestTranslationAsync()
    {
        if (IsTestingTranslation) return;
        IsTestingTranslation = true;
        TestTranslationHasError = false;
        TestTranslationResult = _loc["engines.ollama.connecting"];

        try
        {
            var targetLang = TargetLanguage?.Value ?? "es";
            var preferred = AppHost.Get<UserDataStore>()?.Settings.PreferredTranslateModel;
            var model = !string.IsNullOrWhiteSpace(_edit.Translate.Model) ? _edit.Translate.Model
                : !string.IsNullOrWhiteSpace(preferred) ? preferred
                : await TranslationService.GetPreferredLocalOllamaModelAsync();
            var service = new TranslationService(new TranslateOptions { TargetLanguage = targetLang, Model = model });
            var sample = "Hello, world!";
            var translated = await service.TranslateTextAsync(sample, targetLang);
            TestTranslationResult = $"\"{sample}\" → \"{translated}\"  ({model ?? "local model"})";
            TestTranslationHasError = false;
        }
        catch (Exception ex)
        {
            TestTranslationResult = $"{_loc["engines.ollama.error"]} {ex.Message}";
            TestTranslationHasError = true;
        }
        finally
        {
            IsTestingTranslation = false;
        }
    }

    public bool ShowUpscale => _original.IsUpscaleTool || _edit.Upscale.Enabled;
    [ObservableProperty] private IReadOnlyList<UpscaleModel> _upscaleModels = Filee.Engines.Upscale.UpscaleModels.Choices;

    /// <summary>Lists the model just added with "Add model…" (#1869) and selects it.</summary>
    public void AddedUpscaleModel(UpscaleModel model)
    {
        UpscaleModels = Filee.Engines.Upscale.UpscaleModels.Choices;
        SelectedUpscaleModel = UpscaleModels.FirstOrDefault(m => string.Equals(m.Id, model.Id, StringComparison.OrdinalIgnoreCase));
    }
    public IReadOnlyList<Choice<int>> UpscaleTileSizes { get; }
    [ObservableProperty] private UpscaleModel? _selectedUpscaleModel;
    [ObservableProperty] private int _upscaleScale = 4;
    [ObservableProperty] private Choice<int> _upscaleTileSize = null!;


    /// <summary>What "Recognize text" needs: Tesseract, or on a Mac Apple Vision (Tesseract only for other languages).</summary>
    public string OcrHint { get; }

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
    public IReadOnlyList<Choice<MediaQuality>> MediaQualities { get; }

    /// <summary>Tables → spreadsheet: which merged cells stay merged (DocumentOptions.MergedCells).</summary>
    public IReadOnlyList<Choice<MergedCells>> MergedCellsChoices { get; }
    public IReadOnlyList<Choice<int>> MaxHeights { get; }
    /// <summary>"Crop video": the picture inside the black bars, or a ratio.</summary>
    public IReadOnlyList<Choice<string>> CropFrames { get; }
    /// <summary>"Crop video" to a ratio: where the box sits in the frame, the centre or a side or corner.</summary>
    public IReadOnlyList<Choice<string>> CropPositions { get; }
    public IReadOnlyList<Choice<int>> SheetLayouts { get; }

    /// <summary>PDF → PDF: one PDF, one file per page, or several pages per file (#1259).</summary>
    public IReadOnlyList<Choice<PageOutput>> PageOutputChoices { get; }
    public IReadOnlyList<Choice<PageGroupKind>> GroupKinds { get; }

    /// <summary>Video → video: one video, or several parts copied as they are (#1259).</summary>
    public IReadOnlyList<Choice<bool>> VideoOutputChoices { get; }
    public IReadOnlyList<Choice<VideoSplitKind>> VideoSplitKinds { get; }
    public IReadOnlyList<Choice<PdfSheetPaper>> SheetPapers { get; }
    public IReadOnlyList<Choice<PdfSheetOrientation>> SheetOrientations { get; }
    public IReadOnlyList<Choice<PdfSheetOrder>> SheetOrders { get; }
    public IReadOnlyList<Choice<int>> AudioBitrates { get; }
    public IReadOnlyList<Choice<HdrVideo>> HdrVideos { get; }
    public IReadOnlyList<Choice<int>> AudioChannelChoices { get; }
    public IReadOnlyList<Choice<int>> SampleRates { get; }
    public IReadOnlyList<Choice<WavSampleFormat>> WavFormats { get; }
    public IReadOnlyList<Choice<IsoFileSystem>> IsoFileSystems { get; }
    public IReadOnlyList<Choice<ArchiveLevel>> ArchiveLevels { get; }
    public IReadOnlyList<Choice<TracingMode>> TraceModes { get; }

    /// <summary>The AutoCAD version a DWG or DXF is written in (CadOptions.Version, #489).</summary>
    public IReadOnlyList<Choice<CadVersion>> CadVersions { get; }

    /// <summary>The colours a drawing is drawn in: as drawn, black and white, grayscale (CadOptions.Colors, #411).</summary>
    public IReadOnlyList<Choice<CadColors>> CadColorChoices { get; }

    /// <summary>What a G-code file shows: from above, isometric, the slicer's preview (GcodeOptions.View).</summary>
    public IReadOnlyList<Choice<GcodeView>> GcodeViews { get; }

    private readonly bool _gcodeShown;
    private readonly bool _stepShown;

    /// <summary>How finely the STEP importer meshes a solid.</summary>
    public IReadOnlyList<Choice<MeshQuality>> ModelMeshQualities { get; }
    public IReadOnlyList<Choice<ModelUnit>> FileUnits { get; }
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
        nameof(ShowAskPages), nameof(ShowAskPagesHint), nameof(ShowAskCompressionImage), nameof(ShowAskCompressionMedia), nameof(ShowAskCompressionPdf),
        nameof(ShowPdfCompression), nameof(ShowPdfCompressionOptions), nameof(ShowPdfFlatten), nameof(ShowSheets), nameof(ShowBookletHint), nameof(ShowOcr), nameof(ShowOcrSection),
        nameof(ShowOcrLanguage), nameof(ShowSubtitleOcrLanguage), nameof(ShowSubtitleOcrHeading), nameof(ShowSubtitleOcrHint), nameof(ShowPageSize), nameof(ShowPdfTablesNote), nameof(ShowEditableSlides), nameof(ShowMergedCells),
        nameof(ShowMedia), nameof(ShowMediaQuality), nameof(ShowMediaQualityRow), nameof(ShowMaxHeight), nameof(ShowVideoMaxSize), nameof(ShowAudioBitrate), nameof(ShowRemoveAudio),
        nameof(ShowVideoSplit), nameof(ShowVideoParts), nameof(ShowVideoBitrate), nameof(VideoBitrateBlockedBySplit), nameof(CanConstantBitrate),
        nameof(ShowAudioChannels), nameof(ShowWav), nameof(VideoCodecs), nameof(VideoCodecChoice), nameof(ShowVideoCodec), nameof(ShowHapHint), nameof(ShowHardwareEncoding), nameof(ShowTurnUpright), nameof(ShowReadPictureSubtitles), nameof(ShowHdrVideo), nameof(ShowCaption),
        nameof(AudioCodecs), nameof(AudioCodecChoice), nameof(ShowAudioCodec), nameof(ShowRingtone),
        nameof(ShowIso), nameof(IsoLabelError), nameof(ShowArchive), nameof(ShowArchiveOptions), nameof(ShowExtractNote),
        nameof(ShowSaveEveryFrame), nameof(ShowAnimationSpeed), nameof(ShowTrace), nameof(ShowCad), nameof(ShowCadColors), nameof(ShowGcode), nameof(ShowFileUnit), nameof(ShowStep), nameof(ShowExtractMotionPhoto), nameof(ShowSlideshow), nameof(ShowFrameSequence),
        nameof(ShowLivePhotoChoice), nameof(LivePhotoKinds), nameof(LivePhotoChoice), nameof(IsLivePhoto), nameof(LivePhotoHint),
        nameof(ShowImageSize), nameof(SizeRangeError), nameof(CustomSizeError), nameof(CustomMaxHeightError), nameof(IsValid))]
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

    private LivePhotoKind _livePhotoValue;

    /// <summary>What a video becomes for a JPG or HEIC target: one still frame, or a Live / Motion Photo it can be written as.</summary>
    public IReadOnlyList<Choice<LivePhotoKind>> LivePhotoKinds =>
        [.. Enum.GetValues<LivePhotoKind>()
            .Where(k => k == LivePhotoKind.None || MediaOptions.LivePhotoTargets(k).Contains(TargetId))
            .Select(k => new Choice<LivePhotoKind>(k, _loc[$"presets.live_photo.{k}"]))];

    /// <summary>The chosen kind; one the target can't be written as shows (and is saved) as None.</summary>
    public Choice<LivePhotoKind> LivePhotoChoice
    {
        get => LivePhotoKinds.FirstOrDefault(c => c.Value == _livePhotoValue) ?? LivePhotoKinds[0];
        set
        {
            // The combo box clears its selection while its list is replaced: announcing the value shows it again.
            if (value is null)
            {
                OnPropertyChanged();
                return;
            }
            if (value.Value == _livePhotoValue)
                return;
            _livePhotoValue = value.Value;
            OnPropertyChanged();
            foreach (var name in (string[])[nameof(IsLivePhoto), nameof(LivePhotoHint), nameof(ShowImage), nameof(ShowPdf), nameof(ShowSaveEveryFrame), nameof(ShowImageSize), nameof(SizeRangeError), nameof(CustomSizeError), nameof(CustomMaxHeightError), nameof(IsValid)])
                OnPropertyChanged(name);
        }
    }

    [ObservableProperty] private double _livePhotoStart;
    [ObservableProperty] private double _livePhotoLength;
    [ObservableProperty] private double _livePhotoCover;

    /// <summary>M4R (iPhone ringtone): where the ringtone starts in the sound, and how long it is (at most 40 s).</summary>
    [ObservableProperty] private double _ringtoneStart;
    [ObservableProperty] private double _ringtoneLength;

    /// <summary>"Ask every time" for the ringtone's part, in the Cut a clip window (MediaOptions.AskRingtonePart, #1291).</summary>
    [ObservableProperty] private bool _askRingtonePart;

    /// <summary>The clip's video codec: H.264, or HEVC for smaller files (MediaOptions.VideoCodec).</summary>
    public IReadOnlyList<Choice<VideoCodec>> LivePhotoCodecs =>
    [
        new(VideoCodec.Default, _loc["presets.video_codec.h264"]),
        new(VideoCodec.Hevc, _loc["presets.video_codec.hevc"]),
    ];

    public Choice<VideoCodec> LivePhotoCodecChoice
    {
        get => LivePhotoCodecs.FirstOrDefault(c => c.Value == _videoCodecValue) ?? LivePhotoCodecs[0];
        set
        {
            if (value is null)
            {
                OnPropertyChanged();
                return;
            }
            if (value.Value == _videoCodecValue)
                return;
            _videoCodecValue = value.Value;
            OnPropertyChanged();
        }
    }

    private VideoCodec _videoCodecValue;
    private AudioCodec _audioCodecValue;

    /// <summary>The video codecs the target can hold (H.264 / VP9, HEVC, AV1, HAP); one entry for most targets.</summary>
    public IReadOnlyList<Choice<VideoCodec>> VideoCodecs =>
        [.. MediaCodecs.VideoCodecsFor(TargetId).Select(c => new Choice<VideoCodec>(c, _loc[c switch
        {
            VideoCodec.Hevc => "presets.video_codec.hevc",
            VideoCodec.Av1 => "presets.video_codec.av1",
            VideoCodec.Hap => "presets.video_codec.hap",
            VideoCodec.HapAlpha => "presets.video_codec.hap_alpha",
            VideoCodec.HapQ => "presets.video_codec.hap_q",
            _ => TargetId == "webm" ? "presets.video_codec.vp9" : "presets.video_codec.h264",
        }]))];

    /// <summary>The chosen video codec; a codec the target can't hold shows (and is saved) as its usual one.</summary>
    public Choice<VideoCodec> VideoCodecChoice
    {
        get => VideoCodecs.FirstOrDefault(c => c.Value == _videoCodecValue) ?? VideoCodecs[0];
        set
        {
            // The combo box clears its selection while its list is replaced (or the selected item is toggled off):
            // announcing the value shows it again.
            if (value is null)
            {
                OnPropertyChanged();
                return;
            }
            if (value.Value == _videoCodecValue)
                return;
            _videoCodecValue = value.Value;
            OnPropertyChanged();
            foreach (var name in (string[])[
                nameof(ShowHapHint), nameof(ShowMediaQuality), nameof(ShowMediaQualityRow),
                nameof(ShowVideoMaxSize), nameof(ShowVideoBitrate), nameof(CanConstantBitrate),
                nameof(ShowAudioBitrate), nameof(ShowAskCompressionMedia), nameof(ShowHardwareEncoding),
                nameof(ShowMedia)])
                OnPropertyChanged(name);
        }
    }

    /// <summary>The audio codecs the target can hold (AAC or ALAC for M4A); one entry for most targets.</summary>
    public IReadOnlyList<Choice<AudioCodec>> AudioCodecs =>
        [.. MediaCodecs.AudioCodecsFor(TargetId).Select(c => new Choice<AudioCodec>(c, _loc[c == AudioCodec.Alac ? "presets.audio_codec.alac" : "presets.audio_codec.aac"]))];

    /// <summary>The chosen audio codec; ALAC is lossless, so it has no quality or bitrate.</summary>
    public Choice<AudioCodec> AudioCodecChoice
    {
        get => AudioCodecs.FirstOrDefault(c => c.Value == _audioCodecValue) ?? AudioCodecs[0];
        set
        {
            if (value is null)
            {
                OnPropertyChanged();
                return;
            }
            if (value.Value == _audioCodecValue)
                return;
            _audioCodecValue = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowMediaQuality));
            OnPropertyChanged(nameof(ShowMediaQualityRow));
            OnPropertyChanged(nameof(ShowAudioBitrate));
            OnPropertyChanged(nameof(ShowAskCompressionMedia));
            OnPropertyChanged(nameof(ShowMedia));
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

    /// <summary>4096 MB in either unit, as the video's box: what the boxes show is what is saved.</summary>
    public decimal SizeMaximum => ImageSizeUnit.Value == FileSizeUnit.KB ? 4_096_000 : 4096;

    /// <summary>The size range's boxes are shown (not for a Live / Motion Photo, nor a format without a quality).</summary>
    public bool ShowImageSize => ShowImage && ShowQuality;

    /// <summary>A minimum over the maximum, while the boxes are shown; a maximum of 0 is no maximum.</summary>
    public string? SizeRangeError => ShowImageSize && ImageMaxSize > 0 && ImageMinSize > ImageMaxSize ? _loc["presets.size_range_invalid"] : null;

    /// <summary>The unit of the video size limit: MB or % of original (#680).</summary>
    public IReadOnlyList<Choice<VideoSizeUnit>> VideoSizeUnits { get; } =
        [new(VideoSizeUnit.MB, "MB"), new(VideoSizeUnit.Percent, "%")];

    [ObservableProperty] private Choice<VideoSizeUnit> _videoSizeUnitChoice;

    /// <summary>Video size limit in MB (0 or empty = none, #553).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VideoMaxSize))] private decimal? _videoMaxSizeMb;

    /// <summary>Video size limit as percentage of original (1–99, 0 or empty = none, #680).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VideoMaxSize))] private decimal? _videoMaxSizePercent;

    /// <summary>The value bound to the video size NumericUpDown.</summary>
    public decimal? VideoMaxSize
    {
        get => VideoSizeUnitChoice.Value == VideoSizeUnit.Percent ? VideoMaxSizePercent : VideoMaxSizeMb;
        set
        {
            if (VideoSizeUnitChoice.Value == VideoSizeUnit.Percent)
                VideoMaxSizePercent = value;
            else
                VideoMaxSizeMb = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Maximum value for the video size NumericUpDown: 99 for %, 4096 for MB.</summary>
    public decimal VideoSizeMaximum => VideoSizeUnitChoice.Value == VideoSizeUnit.Percent ? 99 : 4096;
    public decimal VideoSizeIncrement => 1;
    public string VideoSizeFormat => VideoSizeUnitChoice.Value == VideoSizeUnit.Percent ? "0" : "0.#";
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
    [ObservableProperty] private bool _interleaveBacks;

    /// <summary>Fit all merged pages to one paper without changing the image or N-up page settings.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMergePaperSettings))]
    private bool _normalizeMergePaper;

    /// <summary>The shared paper of the merged PDF, retained while its controls are hidden.</summary>
    [ObservableProperty] private Choice<PdfSheetPaper> _mergePaper;

    /// <summary>The shared orientation of the merged PDF, chosen once when automatic.</summary>
    [ObservableProperty] private Choice<PdfSheetOrientation> _mergeOrientation;
    [ObservableProperty] private double _marginMm;
    [ObservableProperty] private int _renderDpi;

    /// <summary>PDF → PPTX: text boxes and pictures over the rest of the page, or each page as one picture (PdfOptions.EditableSlides).</summary>
    [ObservableProperty] private bool _editableSlides;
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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPdfCompressionOptions), nameof(PdfCompressionHint))]
    private Choice<PdfCompression> _compressionLevel;

    [ObservableProperty] private bool _compressWithGhostscript;

    [ObservableProperty] private bool _flattenPdf;

    /// <summary>A PDF target's finishing: watermark text, page numbers, a password to open it (PdfOptions).</summary>
    [ObservableProperty] private string _watermark;
    [ObservableProperty] private bool _pageNumbers;
    [ObservableProperty] private string _headerLeft;
    [ObservableProperty] private string _headerCenter;
    [ObservableProperty] private string _headerRight;
    [ObservableProperty] private string _footerLeft;
    [ObservableProperty] private string _footerCenter;
    [ObservableProperty] private string _footerRight;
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

    /// <summary>Recognize the text of scans and pictures (PdfOptions.Ocr), in <see cref="OcrLanguage"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPdfSplit), nameof(ShowPageGroups), nameof(ShowGroupSize), nameof(ShowPerRangeHint),
        nameof(PageRangeHint), nameof(ShowPdfCompression), nameof(ShowPdfCompressionOptions), nameof(ShowPdfFlatten), nameof(ShowPageSize), nameof(ShowOcrLanguage), nameof(ShowSubtitleOcrHint))]
    private bool _ocr;

    /// <summary>
    /// Text recognition makes the PDF itself (Tesseract): one file with each page the size of its scan or picture, so one
    /// file per page, compression (and with it removing metadata), page size and margin don't apply and are hidden.
    /// </summary>
    private bool Recognizes => ShowOcr && Ocr;
    [ObservableProperty] private OcrLanguageChoice _ocrLanguage;

    /// <summary>Picked in the "add a language" list, until <see cref="AddOcrLanguageCommand"/> adds it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddOcrLanguageCommand))]
    private OcrLanguageChoice? _ocrLanguageToAdd;

    public bool HasMoreOcrLanguages => MoreOcrLanguages.Count > 0;

    [RelayCommand(CanExecute = nameof(CanAddOcrLanguage))]
    private void AddOcrLanguage()
    {
        if (OcrLanguageToAdd is not { } language)
            return;
        OcrLanguageToAdd = null;
        MoreOcrLanguages.Add(language);
    }

    private bool CanAddOcrLanguage() => OcrLanguageToAdd is not null;

    [RelayCommand]
    private void RemoveOcrLanguage(OcrLanguageChoice language) => MoreOcrLanguages.Remove(language);

    partial void OnOcrLanguageChanged(OcrLanguageChoice? oldValue, OcrLanguageChoice newValue)
    {
        if (Choices.Restore(oldValue, newValue, v => OcrLanguage = v))
            return;
        // An added language made the main one trades places with it: the text still has the old main language.
        if (oldValue is not null && MoreOcrLanguages.IndexOf(newValue) is >= 0 and var index)
            MoreOcrLanguages[index] = oldValue;
        RefreshOcrLanguagesToAdd();
    }

    partial void OnOcrLanguageToAddChanged(OcrLanguageChoice? value) => ShowOcrDownloads();

    private void RefreshOcrLanguagesToAdd()
    {
        // In place, not cleared and filled again: a combo box drops its selection with its items, and a language picked
        // but not added yet stays picked while it is still in the list.
        var available = OcrLanguageChoices.Where(l => l != OcrLanguage && !MoreOcrLanguages.Contains(l)).ToList();
        for (var i = OcrLanguagesToAdd.Count - 1; i >= 0; i--)
        {
            if (!available.Contains(OcrLanguagesToAdd[i]))
                OcrLanguagesToAdd.RemoveAt(i);
        }
        for (var i = 0; i < available.Count; i++)
        {
            if (i == OcrLanguagesToAdd.Count || OcrLanguagesToAdd[i] != available[i])
                OcrLanguagesToAdd.Insert(i, available[i]);
        }
        if (OcrLanguageToAdd is { } picked && !available.Contains(picked))
            OcrLanguageToAdd = null;
        OnPropertyChanged(nameof(HasMoreOcrLanguages));
        ShowOcrDownloads();
    }

    /// <summary>
    /// One language Apple Vision doesn't read sends all the chosen ones to Tesseract, which needs the data of each
    /// (VisionConverter): then the languages Vision reads show their download too. Off a Mac that is always so.
    /// </summary>
    private void ShowOcrDownloads()
    {
        var tesseractReads = !OcrLanguage.VisionReads || MoreOcrLanguages.Any(l => !l.VisionReads) || OcrLanguageToAdd is { VisionReads: false };
        foreach (var language in OcrLanguageChoices)
            language.ShowDownload(tesseractReads);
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
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowWatermarkOriginalsHint))] private bool _replaceOriginal;
    /// <summary>The original goes to the Recycle Bin / Trash after a conversion to another format (OutputRule.TrashOriginalAfterConvert, #1387).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowWatermarkOriginalsHint))] private bool _trashOriginal;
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
    [ObservableProperty] private Choice<MediaQuality> _mediaQuality;
    [ObservableProperty] private Choice<MergedCells> _mergedCells;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCustomMaxHeight), nameof(CustomMaxHeightError), nameof(IsValid))]
    private Choice<int> _maxHeight;

    /// <summary>Custom maximum video height in pixels when <see cref="ShowCustomMaxHeight"/> is true (#2103).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomMaxHeightError), nameof(IsValid))]
    private int? _customMaxHeight;

    /// <summary>Smallest custom maximum height allowed in the editor, in pixels.</summary>
    public decimal MinMaxHeight => MediaOptions.MinHeightLimit;

    /// <summary>Largest custom maximum height allowed in the editor, in pixels.</summary>
    public decimal MaxMaxHeight => MediaOptions.MaxHeightLimit;

    /// <summary>True when "Custom" is selected in <see cref="MaxHeights"/> (#2103).</summary>
    public bool ShowCustomMaxHeight => MaxHeight?.Value == CustomMaxHeightValue;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowCropPosition))]
    private Choice<string> _cropFrame;
    [ObservableProperty] private Choice<string> _cropPosition;

    /// <summary>"Pages per sheet" (#737), for the presets that make sheets (<see cref="ShowSheets"/>).</summary>
    [ObservableProperty] private Choice<int> _pagesPerSheet;
    [ObservableProperty] private Choice<PdfSheetPaper> _sheetPaper;
    [ObservableProperty] private Choice<PdfSheetOrientation> _sheetOrientation;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBooklet), nameof(ShowBookletHint))] private Choice<PdfSheetOrder> _sheetOrder;
    [ObservableProperty] private double _sheetMarginMm;
    [ObservableProperty] private double _sheetGapMm;
    [ObservableProperty] private bool _sheetBorders;
    [ObservableProperty] private Choice<int> _audioBitrate;
    [ObservableProperty] private Choice<int> _audioChannels;
    [ObservableProperty] private Choice<int> _sampleRate;
    [ObservableProperty] private Choice<WavSampleFormat> _wavFormat;
    [ObservableProperty] private bool _removeAudio;

    /// <summary>One video or several parts (MediaOptions.SplitEverySeconds, SplitParts).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowVideoParts), nameof(VideoBitrateBlockedBySplit), nameof(ShowHdrVideo))]
    private Choice<bool> _videoOutput;

    partial void OnVideoOutputChanged(Choice<bool>? oldValue, Choice<bool> newValue) =>
        Choices.Restore(oldValue, newValue, v => VideoOutput = v);

    /// <summary>With several parts: the number is seconds or minutes per part, or the equal parts.</summary>
    [ObservableProperty] private Choice<VideoSplitKind> _videoSplitKind;

    partial void OnVideoSplitKindChanged(Choice<VideoSplitKind>? oldValue, Choice<VideoSplitKind> newValue) =>
        Choices.Restore(oldValue, newValue, v => VideoSplitKind = v);

    [ObservableProperty] private int _videoSplitSize;

    /// <summary>Encode H.264 / HEVC / AV1 on the graphics chip when one works (MediaOptions.HardwareEncoding).</summary>
    [ObservableProperty] private bool _hardwareEncoding;
    /// <summary>The video's bitrate in Mbit/s, 0 = off (MediaOptions.VideoBitrateKbps, #1616).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasVideoBitrate), nameof(CanConstantBitrate))] private decimal _videoBitrateMbps;
    /// <summary>Constant instead of average bitrate (MediaOptions.ConstantBitrate).</summary>
    [ObservableProperty] private bool _constantBitrate;
    /// <summary>Encode videos saved with a rotation note so they stand upright everywhere (MediaOptions.TurnUpright).</summary>
    [ObservableProperty] private bool _turnUpright;
    /// <summary>MP4, MOV, WebM: read Blu-ray and DVD subtitles as text with OCR (MediaOptions.ReadPictureSubtitles, #2320).</summary>
    [ObservableProperty] private bool _readPictureSubtitles;
    /// <summary>What an HDR video becomes (MediaOptions.HdrVideo, #2090).</summary>
    [ObservableProperty] private Choice<HdrVideo> _hdrVideo;

    partial void OnHdrVideoChanged(Choice<HdrVideo>? oldValue, Choice<HdrVideo> newValue) =>
        Choices.Restore(oldValue, newValue, v => HdrVideo = v);

    /// <summary>Burn subtitles from speech recognized by Whisper AI (MediaOptions.Caption).</summary>
    [ObservableProperty] private bool _caption;
    /// <summary>Then translate the captions into <see cref="TargetLanguage"/> (MediaOptions.TranslateCaptions, #1743).</summary>
    [ObservableProperty] private bool _translateCaptions;
    /// <summary>Save the untranslated captions too (MediaOptions.KeepOriginalCaptions).</summary>
    [ObservableProperty] private bool _keepOriginalCaptions;
    /// <summary>Language spoken in the audio for Whisper transcription (MediaOptions.SpokenLanguage).</summary>
    [ObservableProperty] private Choice<string> _spokenLanguage;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsoLabelError), nameof(IsValid), nameof(IsoLabelCounter), nameof(IsoLabelHint), nameof(IsoLabelLengthError))] private Choice<IsoFileSystem> _isoFileSystem;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsoLabelError), nameof(IsValid), nameof(IsoLabelCounter))] private string _isoVolumeLabel;
    [ObservableProperty] private bool _askIsoVolumeLabel;

    /// <summary>A custom label must fit without being silently changed by either descriptor.</summary>
    public string? IsoLabelError => ShowIso ? IsoLabelText.Error(IsoVolumeLabel, IsoFileSystem.Value, _loc) : null;
    public string IsoLabelCounter => IsoLabelText.Counter(IsoVolumeLabel, IsoFileSystem.Value);
    public string IsoLabelHint => IsoLabelText.Hint(IsoFileSystem.Value, _loc);
    public string IsoLabelLengthError => _loc.Format("error.iso_label_length", IsoFileSystem.Value == Filee.Core.Presets.IsoFileSystem.Joliet ? "Joliet" : "UDF 2.01");
    public string IsoLabelCharactersError => _loc["error.iso_label_characters"];

    partial void OnIsoFileSystemChanged(Choice<IsoFileSystem>? oldValue, Choice<IsoFileSystem> newValue) =>
        Choices.Restore(oldValue, newValue, value => IsoFileSystem = value);
    [ObservableProperty] private Choice<ArchiveLevel> _archiveLevel;
    [ObservableProperty] private bool _combineIntoOne;
    [ObservableProperty] private bool _saveEveryFrame;
    [ObservableProperty] private bool _extractMotionPhoto;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FrameEstimate))]
    private int _frameInterval = 1;

    /// <summary>"Video from images" (MediaOptions.Slideshow): how long each picture shows, and fades between them.</summary>
    private readonly bool _isSlideshow;
    [ObservableProperty] private double _slideSeconds;
    [ObservableProperty] private bool _crossfade;

    /// <summary>"Frames to video" (MediaOptions.FrameSequence): output video frame rate in fps.</summary>
    private readonly bool _isFrameSequence;

    /// <summary>"Picture + audio to video" (MediaOptions.PictureAudioVideo): one picture + one audio into a video.</summary>
    private readonly bool _isPictureAudioVideo;
    [ObservableProperty] private int _sequenceFrameRate;

    /// <summary>How many pictures a minute of 30 fps video gives at the chosen interval, and the limit per video.</summary>
    public string FrameEstimate => _loc.Format("presets.frame_estimate",
        (int)Math.Ceiling(1800.0 / Math.Clamp(FrameInterval, 1, 1000)), MediaOptions.MaxFrames.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTraceColors))]
    private Choice<TracingMode> _traceMode;

    [ObservableProperty] private int _traceColors;
    [ObservableProperty] private Choice<CadVersion> _cadVersion;
    [ObservableProperty] private Choice<CadColors> _cadColors;
    [ObservableProperty] private Choice<GcodeView> _gcodeView;
    [ObservableProperty] private Choice<MeshQuality> _modelMeshQuality;
    [ObservableProperty] private Choice<ModelUnit> _fileUnit;
    [ObservableProperty] private int _traceDetail;
    [ObservableProperty] private bool _limitPathCommands;
    [ObservableProperty] private Choice<double> _animationSpeed;

    // A combo box that loses its selection sets null: every choice keeps its value (see Choices.Restore).
    partial void OnTargetChanged(Choice<string>? oldValue, Choice<string> newValue)
    {
        Choices.Restore(oldValue, newValue, v => Target = v);
        OnPropertyChanged(nameof(TargetSelection));
    }

    partial void OnVideoSizeUnitChoiceChanged(Choice<VideoSizeUnit>? oldValue, Choice<VideoSizeUnit> newValue)
    {
        if (Choices.Restore(oldValue, newValue, v => VideoSizeUnitChoice = v) || oldValue is null || oldValue.Value == newValue.Value)
            return;
        var toPercent = newValue.Value == VideoSizeUnit.Percent;
        if (!toPercent)
            OnPropertyChanged(nameof(VideoSizeMaximum));
        OnPropertyChanged(nameof(VideoSizeIncrement));
        OnPropertyChanged(nameof(VideoSizeFormat));
        OnPropertyChanged(nameof(VideoMaxSize));
        if (toPercent)
            OnPropertyChanged(nameof(VideoSizeMaximum));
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
    partial void OnMediaQualityChanged(Choice<MediaQuality>? oldValue, Choice<MediaQuality> newValue) => Choices.Restore(oldValue, newValue, v => MediaQuality = v);
    partial void OnMaxHeightChanged(Choice<int>? oldValue, Choice<int> newValue)
    {
        if (Choices.Restore(oldValue, newValue, v => MaxHeight = v))
            return;
        if (newValue.Value == CustomMaxHeightValue && oldValue is not null && oldValue.Value != CustomMaxHeightValue)
            CustomMaxHeight = oldValue.Value > 0 ? oldValue.Value : 1080;
    }
    partial void OnCropFrameChanged(Choice<string>? oldValue, Choice<string> newValue) => Choices.Restore(oldValue, newValue, v => CropFrame = v);
    partial void OnCropPositionChanged(Choice<string>? oldValue, Choice<string> newValue) => Choices.Restore(oldValue, newValue, v => CropPosition = v);
    partial void OnPagesPerSheetChanged(Choice<int>? oldValue, Choice<int> newValue) => Choices.Restore(oldValue, newValue, v => PagesPerSheet = v);
    partial void OnSheetPaperChanged(Choice<PdfSheetPaper>? oldValue, Choice<PdfSheetPaper> newValue) => Choices.Restore(oldValue, newValue, v => SheetPaper = v);
    partial void OnSheetOrientationChanged(Choice<PdfSheetOrientation>? oldValue, Choice<PdfSheetOrientation> newValue) =>
        Choices.Restore(oldValue, newValue, v => SheetOrientation = v);
    partial void OnMergePaperChanged(Choice<PdfSheetPaper>? oldValue, Choice<PdfSheetPaper> newValue) =>
        Choices.Restore(oldValue, newValue, v => MergePaper = v);
    partial void OnMergeOrientationChanged(Choice<PdfSheetOrientation>? oldValue, Choice<PdfSheetOrientation> newValue) =>
        Choices.Restore(oldValue, newValue, v => MergeOrientation = v);
    partial void OnSheetOrderChanged(Choice<PdfSheetOrder>? oldValue, Choice<PdfSheetOrder> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => SheetOrder = v) && IsBooklet)
            PagesPerSheet = SheetLayouts.First(c => c.Value == 2);
    }
    partial void OnAudioBitrateChanged(Choice<int>? oldValue, Choice<int> newValue) => Choices.Restore(oldValue, newValue, v => AudioBitrate = v);
    partial void OnAudioChannelsChanged(Choice<int>? oldValue, Choice<int> newValue) => Choices.Restore(oldValue, newValue, v => AudioChannels = v);
    partial void OnSampleRateChanged(Choice<int>? oldValue, Choice<int> newValue) => Choices.Restore(oldValue, newValue, v => SampleRate = v);
    partial void OnWavFormatChanged(Choice<WavSampleFormat>? oldValue, Choice<WavSampleFormat> newValue) => Choices.Restore(oldValue, newValue, v => WavFormat = v);
    partial void OnArchiveLevelChanged(Choice<ArchiveLevel>? oldValue, Choice<ArchiveLevel> newValue) => Choices.Restore(oldValue, newValue, v => ArchiveLevel = v);
    partial void OnTraceModeChanged(Choice<TracingMode>? oldValue, Choice<TracingMode> newValue) => Choices.Restore(oldValue, newValue, v => TraceMode = v);
    partial void OnCadVersionChanged(Choice<CadVersion>? oldValue, Choice<CadVersion> newValue) => Choices.Restore(oldValue, newValue, v => CadVersion = v);
    partial void OnCadColorsChanged(Choice<CadColors>? oldValue, Choice<CadColors> newValue) => Choices.Restore(oldValue, newValue, v => CadColors = v);
    partial void OnFileUnitChanged(Choice<ModelUnit>? oldValue, Choice<ModelUnit> newValue) => Choices.Restore(oldValue, newValue, v => FileUnit = v);
    partial void OnModelMeshQualityChanged(Choice<MeshQuality>? oldValue, Choice<MeshQuality> newValue) => Choices.Restore(oldValue, newValue, v => ModelMeshQuality = v);
    partial void OnGcodeViewChanged(Choice<GcodeView>? oldValue, Choice<GcodeView> newValue) => Choices.Restore(oldValue, newValue, v => GcodeView = v);
    partial void OnCompressionLevelChanged(Choice<PdfCompression>? oldValue, Choice<PdfCompression> newValue) =>
        Choices.Restore(oldValue, newValue, v => CompressionLevel = v);
    partial void OnAnimationSpeedChanged(Choice<double>? oldValue, Choice<double> newValue) =>
        Choices.Restore(oldValue, newValue, v => AnimationSpeed = v);
    partial void OnUpscaleTileSizeChanged(Choice<int>? oldValue, Choice<int> newValue) =>
        Choices.Restore(oldValue, newValue, v => UpscaleTileSize = v);

    private string TargetId => Target.Value;
    private FormatCategory? TargetCategory => FormatRegistry.FindById(TargetId)?.Category;
    private bool TargetIsImage => TargetId == BuiltInData.SameAsSource || TargetCategory == FormatCategory.Image;
    /// <summary>A video target, or "Cut a clip", whose exact cuts are encoded with the video options.</summary>
    private bool TargetIsVideo => TargetCategory == FormatCategory.Video || _original.IsClipTool;
    private bool TargetIsAudio => FormatRegistry.IsSound(TargetId);
    /// <summary>A MOV target with one of the three HAP codecs chosen: no quality, size limit, bitrate or audio bitrate applies.</summary>
    private bool IsHapVideo => TargetIsVideo && MediaCodecs.IsHap(TargetId, _videoCodecValue);
    private bool TargetIsLossyMedia => (TargetIsVideo && !IsHapVideo && TargetId is not ("y4m" or "nut"))
        || (TargetIsAudio && !LosslessAudioTargets.Contains(TargetId) && MediaCodecs.Effective(TargetId, _audioCodecValue) != AudioCodec.Alac);

    /// <summary>GeoTIFF band split / stack presets are preset-driven while targeting TIFF; retargeting drops the band mode on save.</summary>
    private bool IsRasterBands => !IsTool && _edit.Image.RasterBands != Core.Presets.RasterBands.Off && TargetId == "tiff";

    /// <summary>A tool (Crop) keeps the source as it is: none of the image options apply.</summary>
    public bool ShowImage => !IsTool && !IsRasterBands && TargetIsImage && !IsLivePhoto;
    /// <summary>JPG and HEIC: a video can become a Live / Motion Photo instead of one still frame.</summary>
    public bool ShowLivePhotoChoice => !IsTool && LivePhotoKinds.Count > 1;
    /// <summary>A Live / Motion Photo is chosen and the target can be written as it: its clip options are shown.</summary>
    public bool IsLivePhoto => ShowLivePhotoChoice && _livePhotoValue != LivePhotoKind.None
        && MediaOptions.LivePhotoTargets(_livePhotoValue).Contains(TargetId);
    /// <summary>What the chosen kind writes and where it is expected to work.</summary>
    public string LivePhotoHint => _loc[_livePhotoValue == LivePhotoKind.Android ? "presets.live_photo_hint.android" : "presets.live_photo_hint.apple"];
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
    /// <summary>PDF options (also used when a PDF source becomes images) mean nothing for media, archive, font, subtitle, data, e-mail, 3D and geospatial targets.</summary>
    public bool ShowPdf => !IsTool && !IsLivePhoto && !IsRasterBands && TargetCategory is not (FormatCategory.Video or FormatCategory.Audio or FormatCategory.Archive or FormatCategory.Font
        or FormatCategory.Subtitle or FormatCategory.Data or FormatCategory.Model3D or FormatCategory.Geo) && TargetId != "eml";
    /// <summary>"Save as ZIP" is offered for geospatial targets, whose results are several files (a Shapefile) or travel zipped.</summary>
    public bool ShowZipResult => TargetCategory == FormatCategory.Geo && !IsRunProgram;
    public bool ShowPdfBuild => TargetId == "pdf";
    public bool ShowSourceBookmarks => ShowPdfBuild && Merge;

    /// <summary>The merge paper option is offered only for a merged PDF.</summary>
    public bool ShowMergePaper => ShowPdfBuild && Merge;

    /// <summary>The shared paper and orientation are shown only while fitting is enabled.</summary>
    public bool ShowMergePaperSettings => ShowMergePaper && NormalizeMergePaper;

    /// <summary>Page size and margin of a PDF built from pictures; not with text recognition (<see cref="Recognizes"/>).</summary>
    public bool ShowPageSize => ShowPdfBuild && !Recognizes;
    public bool ShowPdfSplit => TargetId == "pdf" && !Recognizes;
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
    /// quality, the video quality and audio bitrate, or the PDF level. Not for a merge (AskedCompression.Asks).
    /// </summary>
    [ObservableProperty]
    private bool _askCompression;

    /// <summary>
    /// Only for the targets the window can estimate (AskedCompression.LossyImageTargets) or the source's own format:
    /// a HEIC target keeps its quality slider, but would never open the window.
    /// </summary>
    public bool ShowAskCompressionImage => ShowImage && ShowQuality && !_original.JoinsImages && !IsRasterBands
        && (TargetId == BuiltInData.SameAsSource || AskedCompression.LossyImageTargets.Contains(TargetId));
    public bool ShowAskCompressionMedia => !IsTool && ShowMediaQuality && !_original.JoinsIntoOneMedia && !_original.EncodesFrameSequence && !_original.CombinesPictureAndAudio;
    public bool ShowAskCompressionPdf => ShowPdfCompression && !Merge;

    public string PdfCompressionHint => _loc[AskCompressionViewModel.HintKey(CompressionLevel.Value)];

    /// <summary>Compression is for PDF → PDF; Ghostscript and metadata only matter while it is on.</summary>
    public bool ShowPdfCompression => TargetId == "pdf" && !Recognizes;

    /// <summary>Flatten (#2140) is for PDF → PDF too, but not where files become one PDF: PDFs are merged as they are.</summary>
    public bool ShowPdfFlatten => ShowPdfCompression && !Merge;

    /// <summary>XLSX: what a PDF, a Word document or a web page becomes (its tables, PdfTablesConverter and DocumentTablesConverter).</summary>
    public bool ShowPdfTablesNote => TargetId == "xlsx";

    /// <summary>PPTX: whether a PDF's pages become editable slides or pictures (PdfSlidesConverter).</summary>
    public bool ShowEditableSlides => TargetId == "pptx";

    /// <summary>The spreadsheets a document's tables become (PdfTablesConverter, DocumentTablesConverter): merged cells.</summary>
    public bool ShowMergedCells => TargetId is "xlsx" or "ods" or "csv";
    public bool ShowPdfCompressionOptions => ShowPdfCompression && CompressionLevel.Value != PdfCompression.None;

    /// <summary>Text from scans goes into the formats Filee writes from a PDF's text itself (PdfOptions.OcrTargets).</summary>
    public bool ShowOcr => !IsTool && PdfOptions.OcrTargets.Contains(TargetId);

    /// <summary>
    /// Targets that read picture subtitles (.sup) with OCR without needing the document OCR switch: subtitle formats and
    /// TXT (<see cref="TesseractConverter"/> / <see cref="VisionConverter"/>).
    /// </summary>
    public bool ShowSubtitleOcrLanguage => !IsTool && (TargetCategory == FormatCategory.Subtitle || TargetId == "txt");

    /// <summary>Card heading when the "Recognize text" switch itself is hidden (subtitle targets).</summary>
    public bool ShowSubtitleOcrHeading => ShowSubtitleOcrLanguage && !ShowOcr;

    /// <summary>Subtitle-specific hint for the OCR language picker while document OCR is not switched on.</summary>
    public bool ShowSubtitleOcrHint => ShowSubtitleOcrLanguage && !Recognizes;

    /// <summary>OCR language rows: shown when PDF/document OCR is switched on, or always for subtitle and TXT targets.</summary>
    public bool ShowOcrLanguage => (ShowOcr && Ocr) || ShowSubtitleOcrLanguage;

    /// <summary>Shows the OCR card when either the document OCR switch or the subtitle OCR language picker applies.</summary>
    public bool ShowOcrSection => ShowOcr || ShowSubtitleOcrLanguage;

    /// <summary>PDF → a single-image format: the pages can be stacked into one tall image (TIFF, GIF, APNG and MNG keep pages).</summary>
    public bool ShowPdfCombine => TargetCategory == FormatCategory.Image
        && TargetId is not ("tiff" or "gif" or "apng" or "mng" or "ico" or "cur" or "icns" or "svg" or "pdf");
    public bool ShowDocument => TargetId == "pdf";
    /// <summary>Markdown can't hold pictures: they go into a folder next to it, or are left out.</summary>
    public bool ShowLeaveOutPictures => TargetId == "md";
    public bool ShowMedia => ShowCropFrame || ShowMediaQuality || ShowMaxHeight || ShowRemoveAudio || ShowTurnUpright || ShowReadPictureSubtitles || ShowAudioChannels || ShowVideoCodec || ShowAudioCodec || ShowCaption
        || ShowRingtone;
    /// <summary>An iPhone ringtone (M4R) is a part of the sound of at most 40 s: where it starts and how long it is.</summary>
    public bool ShowRingtone => !IsTool && TargetId == "m4r";
    /// <summary>Mono / stereo for every audio target but AMR, which is mono by definition.</summary>
    public bool ShowAudioChannels => TargetIsAudio && TargetId != "amr";
    /// <summary>Sample rate and sample format: the PCM of WAV and W64 takes any.</summary>
    public bool ShowWav => TargetId is "wav" or "w64";
    /// <summary>MP4, MKV, MOV and WebM can be written with HEVC, AV1 or HAP besides their usual codec.</summary>
    public bool ShowVideoCodec => TargetIsVideo && VideoCodecs.Count > 1;
    /// <summary>Short note under Video codec while a HAP flavour is chosen, warning that the files are large.</summary>
    public bool ShowHapHint => ShowVideoCodec && IsHapVideo;
    /// <summary>Hardware encoding applies to H.264, HEVC and AV1 only (not VP9, MPEG-2, HAP, …).</summary>
    public bool ShowHardwareEncoding => TargetIsVideo && !_isPictureAudioVideo && MediaCodecs.TakesHardwareEncoding(TargetId, _videoCodecValue);
    /// <summary>Turn phone videos upright: any video target (MediaOptions.TurnUpright, #1586).</summary>
    public bool ShowTurnUpright => TargetIsVideo && !_isPictureAudioVideo;

    /// <summary>Read picture subtitles as text: the video targets that hold text subtitles but not pictures (MP4, MOV, WebM).</summary>
    public bool ShowReadPictureSubtitles => TargetCategory == FormatCategory.Video && !_isPictureAudioVideo && Filee.Engines.Media.MediaEncoding.TextSubtitleEncoder(TargetId) is not null;
    /// <summary>
    /// The "Video colour" card: any video target made from videos. Not for one made from pictures, nor while the video
    /// is split into parts, which are copied as they are.
    /// </summary>
    public bool ShowHdrVideo => TargetIsVideo && !ShowVideoParts && !ShowSlideshow && !ShowFrameSequence && !_isPictureAudioVideo;
    /// <summary>
    /// Generate Whisper AI subtitles for speech, or its text alone for TXT. Not while the administrator policy turns AI
    /// off: the preset would count as an AI one and go from every list, where it couldn't be unticked again (#1592).
    /// </summary>
    public bool ShowCaption => !AiPolicy.DisablesAi && MediaOptions.CaptionTargets.Contains(TargetId);
    /// <summary>M4A / M4B can hold Apple Lossless besides AAC.</summary>
    public bool ShowAudioCodec => AudioCodecs.Count > 1;
    public bool ShowMediaQuality => TargetIsLossyMedia;
    /// <summary>Shows the row containing Media quality and Max height while at least one applies (HAP hides quality but keeps Max height).</summary>
    public bool ShowMediaQualityRow => ShowMediaQuality || ShowMaxHeight;
    public bool ShowMaxHeight => TargetIsVideo;
    /// <summary>"Crop video" presets (#830), which keep the video's own format.</summary>
    public bool ShowCropFrame => _original.CropsVideo;
    /// <summary>Where a ratio crop keeps its box (#1602); "remove black bars" has nothing to place.</summary>
    public bool ShowCropPosition => ShowCropFrame && VideoCrop.TryParseRatio(CropFrame.Value, out _, out _);

    /// <summary>"Pages per sheet": shown for the presets that put several PDF pages on a sheet, while they write a PDF.</summary>
    public bool ShowSheets => ShowPdfBuild && _original.Pdf.MakesSheets;

    /// <summary>A booklet (#2298) is always 2 pages on a landscape sheet: those two choices are fixed.</summary>
    public bool IsBooklet => SheetOrder.Value == PdfSheetOrder.Booklet;
    public bool ShowBookletHint => ShowSheets && IsBooklet;
    /// <summary>A size limit for a converted video; a clip is cut, not fitted.</summary>
    public bool ShowVideoMaxSize => TargetCategory == FormatCategory.Video && !_original.IsClipTool
        // Not where nothing fits it: a join, slideshow, frame sequence or picture+audio, or VOB, DV, HAP, Y4M and NUT, which have no bitrate control.
        && !_original.Media.JoinIntoOne && !_isSlideshow && !_isFrameSequence && !_isPictureAudioVideo && TargetId is not ("vob" or "dv" or "y4m" or "nut") && !IsHapVideo;
    public bool ShowAudioBitrate => TargetIsLossyMedia && TargetId is not ("y4m" or "ivf");
    /// <summary>A set video bitrate (#1616): where a size limit can be set too (not VOB or DV, whose rates are fixed).</summary>
    public bool ShowVideoBitrate => ShowVideoMaxSize;
    public bool HasVideoBitrate => VideoBitrateMbps > 0;
    /// <summary>Parts are copied as they are, never encoded, so there's no bitrate to set.</summary>
    public bool VideoBitrateBlockedBySplit => ShowVideoParts;
    /// <summary>CBR is written for H.264 and HEVC (x264 / x265; the targets that take hardware encoding, but AV1).</summary>
    public bool CanConstantBitrate => HasVideoBitrate && MediaCodecs.TakesHardwareEncoding(TargetId, _videoCodecValue)
        && MediaCodecs.Effective(TargetId, _videoCodecValue) != VideoCodec.Av1;
    public bool ShowRemoveAudio => TargetIsVideo && !_isPictureAudioVideo && TargetId is not ("y4m" or "ivf");

    /// <summary>
    /// Split into parts (#1259): a video converted to a video. Not for a tool (a clip is cut, not split), a join, a
    /// slideshow or "Crop video", which make one file of their own.
    /// </summary>
    public bool ShowVideoSplit => TargetCategory == FormatCategory.Video && !IsTool && !_original.Media.JoinIntoOne && !_isSlideshow && !_isFrameSequence && !_isPictureAudioVideo
        && !ShowCropFrame;
    public bool ShowVideoParts => ShowVideoSplit && VideoOutput.Value;
    /// <summary>ISO creation has no archive compression settings.</summary>
    public bool ShowIso => TargetId == "iso";
    public bool ShowArchive => TargetCategory == FormatCategory.Archive && TargetId != "iso";
    public bool ShowArchiveOptions => ShowArchive && TargetId != FormatRegistry.Folder;
    /// <summary>"Extract" has nothing to set; a line says what it does instead.</summary>
    public bool ShowExtractNote => TargetId == FormatRegistry.Folder;
    /// <summary>"Save every frame" of a video: PNG and JPG (format ids, <see cref="MediaOptions.FrameTargets"/>).</summary>
    public bool ShowSaveEveryFrame => !IsTool && !IsLivePhoto && MediaOptions.FrameTargets.Contains(TargetId);
    /// <summary>The slideshow options, for a preset that makes a video of pictures (MP4).</summary>
    public bool ShowSlideshow => _isSlideshow && MediaOptions.JoinTargets.Contains(TargetId) && TargetIsVideo;
    /// <summary>The frame-rate option for "Frames to video" on its supported video targets.</summary>
    public bool ShowFrameSequence => _isFrameSequence && MediaOptions.FrameSequenceTargets.Contains(TargetId);
    /// <summary>The video of a Live / Motion Photo: MP4 and MOV (<see cref="MediaOptions.MotionPhotoTargets"/>).</summary>
    public bool ShowExtractMotionPhoto => !IsTool && MediaOptions.MotionPhotoTargets.Contains(TargetId);
    /// <summary>
    /// Playback speed: for the formats an animation stays animated in (an animated GIF, WebP, APNG, MNG or AVIF, or a
    /// video made into a GIF or APNG). Other targets get one frame.
    /// </summary>
    public bool ShowAnimationSpeed => TargetId is "gif" or "webp" or "apng" or "mng" or "jxl" or "avif" or BuiltInData.SameAsSource;
    /// <summary>
    /// Tracing options: raster images reach SVG (and DXF / DWG through it) only by tracing. For other sources (a
    /// drawing, a CAD file) the options are ignored.
    /// </summary>
    public bool ShowTrace => TargetId is "svg" or "svgz" or "dxf" or "dwg";

    /// <summary>The AutoCAD version, for presets that write DWG or DXF.</summary>
    public bool ShowCad => !IsTool && TargetId is "dxf" or "dwg";

    /// <summary>The colours, for the targets a DWG or DXF is drawn into: PDF, SVG and pictures.</summary>
    public bool ShowCadColors => !IsTool && !IsRasterBands && (TargetId is "pdf" or "svg" || TargetCategory == FormatCategory.Image);

    /// <summary>The G-code view, for the targets a toolpath is drawn into, while the 3D or CAD field is on.</summary>
    public bool ShowGcode => _gcodeShown && ShowCadColors;

    /// <summary>The unit of 3D files that don't say theirs, for 3D targets: a picture looks the same in any unit.</summary>
    public bool ShowFileUnit => !IsTool && TargetCategory == FormatCategory.Model3D;

    /// <summary>Targets for which a STEP model can be meshed, while the 3D or CAD field is on.</summary>
    public bool ShowStep => _stepShown && CanMeshStep;

    private bool CanMeshStep => !IsTool && !IsRasterBands
        && (TargetId == "pdf" || TargetCategory is FormatCategory.Model3D or FormatCategory.Image);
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

    // ───────── "Run a program" (issue #966) ─────────

    /// <summary>The program card, instead of the conversion options: nothing else applies.</summary>
    public bool ShowProgram => IsRunProgram;
    public bool ShowProgramAccepts => IsRunProgram;
    public bool ShowProgramCommand => IsRunProgram && ProgramCommandPreview.Length > 0;

    /// <summary>The program to start, as a full path.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProgramCommandPreview), nameof(ProgramExecutableError), nameof(IsValid))]
    private string _programExecutable = "";

    /// <summary>The command line with the placeholders (<see cref="ProgramTool"/>), as the user typed it.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProgramCommandPreview), nameof(ProgramArgumentsError), nameof(IsValid))]
    private string _programArguments = "";

    /// <summary>Run once with all dropped files (<c>{inputs}</c>) instead of once per file (<c>{input}</c>).</summary>
    [ObservableProperty] private bool _programAllFiles;

    /// <summary>How long the program may run, in seconds; 0 = the default of ten minutes.</summary>
    [ObservableProperty] private int _programTimeout;

    /// <summary>The extension the file handed over as <c>{output}</c> gets; empty keeps the source's.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProgramOutputExtError), nameof(IsValid))]
    private string _programOutputExt = "";

    /// <summary>The formats the program takes, as a comma separated list of ids or extensions.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ProgramAcceptsError), nameof(IsValid))]
    private string _programAccepts = "";

    /// <summary>The command the preset will run, placeholders left visible for the always-on preview.</summary>
    public string ProgramCommandPreview
    {
        get
        {
            var executable = ProgramExecutable.Trim();
            if (executable.Length == 0)
                return "";
            return (executable.Contains(' ') ? $"\"{executable}\"" : executable)
                + (ProgramArguments.Trim().Length == 0 ? "" : " " + ProgramArguments.Trim());
        }
    }

    /// <summary><see cref="ProgramOutputExt"/> as it is saved: a plain extension without dot, or "same as source" when empty.</summary>
    private string OutputExtension
    {
        get
        {
            var ext = ProgramOutputExt.Trim().TrimStart('.').ToLowerInvariant();
            return ext.Length == 0 ? BuiltInData.SameAsSource : ext;
        }
    }

    /// <summary>Inline errors of the program card (the name field's pattern): null while the input is fine.</summary>
    public string? ProgramExecutableError => !IsRunProgram ? null
        : string.IsNullOrWhiteSpace(ProgramExecutable) ? _loc["presets.program_need_program"]
        : !ProgramTool.IsUsableExecutable(ProgramExecutable) ? _loc["presets.program_need_absolute"]
        : null;
    public string? ProgramArgumentsError => IsRunProgram && !ProgramTool.InputsAlone(ProgramArguments)
        ? _loc["presets.program_inputs_alone"] : null;
    public string? ProgramOutputExtError => IsRunProgram && !ProgramTool.IsValidOutputExtension(OutputExtension)
        ? _loc["presets.program_bad_ext"] : null;
    public string? ProgramAcceptsError => IsRunProgram && ProgramAccepts
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(a => ProgramTool.NormalizeAccept(a) is null)
        ? _loc["presets.program_bad_accepts"] : null;

    public string? NameError => string.IsNullOrWhiteSpace(Name) ? _loc["presets.name_required"] : null;
    public bool IsValid => NameError is null && SizeRangeError is null && DestinationError is null && CustomSizeError is null
        && CustomMaxHeightError is null && IsoLabelError is null
        && ProgramExecutableError is null && ProgramArgumentsError is null
        && ProgramOutputExtError is null && ProgramAcceptsError is null;

    /// <summary>
    /// The custom maximum height box, while shown: must be in <see cref="MediaOptions.MinHeightLimit"/>–<see cref="MediaOptions.MaxHeightLimit"/> (#2103).
    /// </summary>
    public string? CustomMaxHeightError => (ShowMaxHeight || IsLivePhoto) && ShowCustomMaxHeight
        && CustomMaxHeight is not (>= MediaOptions.MinHeightLimit and <= MediaOptions.MaxHeightLimit)
        ? _loc.Format("presets.max_height_invalid", MediaOptions.MinHeightLimit, MediaOptions.MaxHeightLimit)
        : null;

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

        // "Run a program" keeps an extension (the one {output} gets) instead of a format id.
        _original.TargetFormat = IsRunProgram ? OutputExtension : TargetId;
        var image = _original.Image;
        image.Quality = Math.Clamp(Quality, 1, 100);
        // Only where the field is shown, as with SaveEveryFrame below: a limit left behind by a JPG target fits nothing.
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
        // Only for pictures: on another target the files would fail ("works on images only") with the card hidden.
        image.Watermark = ShowImage ? LogoWatermark.ToOptions() : null;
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
        pdf.InterleaveBacks = InterleaveBacks;
        pdf.NormalizeMergePaper = NormalizeMergePaper;
        pdf.MergePaper = MergePaper.Value;
        pdf.MergeOrientation = MergeOrientation.Value;
        pdf.PageSize = PageSize.Value;
        pdf.MarginMm = Math.Clamp(MarginMm, 0, 100);
        pdf.RenderDpi = Math.Clamp(RenderDpi, 36, 1200);
        pdf.EditableSlides = EditableSlides;
        pdf.PageRange = PageRange.Trim();
        pdf.AskPageRange = ShowAskPages && AskPageRange;
        _original.AskCompression = AskCompression && (ShowAskCompressionImage || ShowAskCompressionMedia || ShowAskCompressionPdf);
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
        pdf.HeaderLeft = ShowPdfBuild ? HeaderLeft.Trim() : "";
        pdf.HeaderCenter = ShowPdfBuild ? HeaderCenter.Trim() : "";
        pdf.HeaderRight = ShowPdfBuild ? HeaderRight.Trim() : "";
        pdf.FooterLeft = ShowPdfBuild ? FooterLeft.Trim() : "";
        pdf.FooterCenter = ShowPdfBuild ? FooterCenter.Trim() : "";
        pdf.FooterRight = ShowPdfBuild ? FooterRight.Trim() : "";
        // PDF/A can't be encrypted, so the box is off while it is ticked.
        pdf.Password = ShowPdfBuild && !PdfA ? PdfPassword : "";
        pdf.PasswordLeftOut = false;
        // Only where the option is shown, as with SaveEveryFrame below.
        pdf.Ocr = Recognizes;
        AddOcrLanguage(); // picked in the list without pressing Add: it looks chosen, so it counts
        pdf.OcrLanguage = OcrLanguages.Join([OcrLanguage.Value, .. MoreOcrLanguages.Select(l => l.Value)]);
        if (pdf.Ocr)
        {
            // Hidden while text is recognized, so nothing is kept behind it that the PDF wouldn't do (Recognizes).
            pdf.SplitPages = false;
            pdf.Compression = PdfCompression.None;
            pdf.CompressWithGhostscript = false;
            pdf.PageSize = PdfPageSize.FitImage;
            pdf.MarginMm = 0;
        }
        _original.Document.PdfA = PdfA;
        // Only where the option is shown, as with SaveEveryFrame below.
        _original.Document.LeaveOutPictures = ShowLeaveOutPictures && LeaveOutPictures;
        _original.Document.MergedCells = MergedCells.Value;

        var media = _original.Media;
        media.Quality = ShowMediaQuality ? MediaQuality.Value : Core.Presets.MediaQuality.Balanced;
        media.MaxHeight = ShowCustomMaxHeight ? Math.Clamp(CustomMaxHeight ?? 1080, MediaOptions.MinHeightLimit, MediaOptions.MaxHeightLimit) : MaxHeight.Value;
        if (ShowCropFrame)
            media.CropFrame = CropFrame.Value;
        media.CropPosition = ShowCropPosition ? CropPosition.Value : "";
        if (ShowVideoMaxSize)
        {
            if (VideoSizeUnitChoice.Value == VideoSizeUnit.Percent)
            {
                media.MaxSizeMb = 0;
                media.MaxSizePercent = VideoMaxSizePercent is > 0 and < 100 ? (int)Math.Clamp(VideoMaxSizePercent.Value, 1, 99) : 0;
            }
            else
            {
                media.MaxSizePercent = 0;
                media.MaxSizeMb = SizeLimit(VideoMaxSizeMb);
            }
        }
        else
        {
            media.MaxSizeMb = 0;
            media.MaxSizePercent = 0;
        }
        media.AudioBitrateKbps = ShowAudioBitrate ? AudioBitrate.Value : 0;
        media.RemoveAudio = RemoveAudio;
        // Only where the option is shown, as with SaveEveryFrame below.
        (media.SplitEverySeconds, media.SplitParts) = !ShowVideoParts ? (0, 0) : VideoSplitKind.Value switch
        {
            ViewModels.VideoSplitKind.EqualParts => (0, Math.Clamp(VideoSplitSize, 2, MediaOptions.MaxSplitParts)),
            ViewModels.VideoSplitKind.Minutes => (Math.Clamp(VideoSplitSize, 1, 24 * 60) * 60, 0),
            _ => (Math.Clamp(VideoSplitSize, 1, 24 * 3600), 0),
        };
        media.AudioChannels = AudioChannels.Value;
        media.AudioSampleRate = SampleRate.Value;
        media.WavFormat = WavFormat.Value;
        // A Live Photo's clip is a MOV (or an MP4 in a Motion Photo): H.264 or HEVC, whatever the photo's format.
        media.VideoCodec = IsLivePhoto
            ? (_videoCodecValue == VideoCodec.Hevc ? VideoCodec.Hevc : VideoCodec.Default)
            : MediaCodecs.Effective(TargetId, _videoCodecValue);
        media.AudioCodec = MediaCodecs.Effective(TargetId, _audioCodecValue);
        media.HardwareEncoding = ShowHardwareEncoding && HardwareEncoding;
        media.VideoBitrateKbps = ShowVideoBitrate && !VideoBitrateBlockedBySplit ? (int)Math.Clamp(Math.Round(VideoBitrateMbps * 1000), 0, 200_000) : 0;
        media.ConstantBitrate = media.VideoBitrateKbps > 0 && CanConstantBitrate && ConstantBitrate;
        media.TurnUpright = ShowTurnUpright && TurnUpright;
        // As it was where the option isn't shown (MKV, a sound target), like RemoveAudio.
        media.ReadPictureSubtitles = ReadPictureSubtitles;
        media.HdrVideo = ShowHdrVideo ? HdrVideo.Value : Core.Presets.HdrVideo.Automatic;
        media.Caption = ShowCaption && Caption;
        // The language is the Translate one (TargetLanguage, saved below), so there's one list of languages.
        media.TranslateCaptions = media.Caption && TranslateCaptions;
        media.KeepOriginalCaptions = media.TranslateCaptions && KeepOriginalCaptions;
        media.SpokenLanguage = SpokenLanguage.Value;
        // Only where the option is shown: a box ticked for PNG and left behind by another target saves nothing.
        media.SaveEveryFrame = ShowSaveEveryFrame && SaveEveryFrame;
        media.FrameInterval = media.SaveEveryFrame ? Math.Clamp(FrameInterval, 1, 1000) : 1;
        media.ExtractMotionPhoto = ShowExtractMotionPhoto && ExtractMotionPhoto;
        if (ShowSlideshow)
        {
            media.SlideSeconds = double.IsFinite(SlideSeconds) ? Math.Clamp(SlideSeconds, MediaOptions.MinSlideSeconds, MediaOptions.MaxSlideSeconds) : 3;
            media.Crossfade = Crossfade;
        }
        media.FrameSequence = ShowFrameSequence;
        media.SequenceFrameRate = ShowFrameSequence
            ? Math.Clamp(SequenceFrameRate, MediaOptions.MinSequenceFrameRate, MediaOptions.MaxSequenceFrameRate)
            : MediaOptions.DefaultSequenceFrameRate;
        media.PictureAudioVideo = _isPictureAudioVideo && MediaOptions.PictureAudioVideoTargets.Contains(TargetId);
        media.LivePhoto = IsLivePhoto ? _livePhotoValue : LivePhotoKind.None;
        static double Seconds(double value, double fallback, double min, double max) =>
            double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        media.LivePhotoStart = Seconds(LivePhotoStart, 0, 0, 24 * 3600);
        media.LivePhotoLength = Seconds(LivePhotoLength, 3, MediaOptions.MinLivePhotoLength, MediaOptions.MaxLivePhotoLength);
        media.LivePhotoCover = Seconds(LivePhotoCover, 1.5, 0, MediaOptions.MaxLivePhotoLength);
        media.RingtoneStart = Seconds(RingtoneStart, 0, 0, 24 * 3600);
        media.RingtoneLength = Seconds(RingtoneLength, MediaOptions.DefaultRingtoneLength, MediaOptions.MinRingtoneLength, MediaOptions.MaxRingtoneLength);
        media.AskRingtonePart = ShowRingtone && AskRingtonePart;
        _original.Archive.IsoFileSystem = IsoFileSystem.Value;
        _original.Archive.IsoVolumeLabel = IsoVolumeLabel;
        _original.Archive.AskIsoVolumeLabel = AskIsoVolumeLabel;
        _original.Archive.Level = ArchiveLevel.Value;
        _original.Archive.CombineIntoOne = TargetId != "iso" && CombineIntoOne;
        _original.Trace.Mode = TraceMode.Value;
        _original.Trace.Colors = Math.Clamp(TraceColors, TracingOptions.MinColors, TracingOptions.MaxColors);
        _original.Trace.Detail = Math.Clamp(TraceDetail, 0, 100);
        _original.Trace.LimitPathCommands = LimitPathCommands;
        // Only where they are shown: a version chosen for DWG and left behind by a PNG target is not kept, nor
        // black and white chosen for PDF and left behind by a DWG target.
        _original.Cad.Version = ShowCad ? CadVersion.Value : default;
        _original.Cad.Colors = ShowCadColors ? CadColors.Value : default;
        // A view kept while the card is hidden by the field switches: turning them on again shows it unchanged.
        _original.Gcode.View = ShowCadColors ? GcodeView.Value : default;
        _original.Model.FileUnit = ShowFileUnit ? FileUnit.Value : default;
        _original.Model.MeshQuality = CanMeshStep ? ModelMeshQuality.Value : default;
        _original.Translate.TargetLanguage = TargetLanguage.Value;
        _original.Translate.Enabled = ShowTranslate;
        // "Run a program" (issue #966): the program, its command line and how long it may take.
        if (IsRunProgram)
        {
            var program = _original.Program;
            program.Executable = ProgramExecutable.Trim();
            program.Arguments = ProgramArguments;
            program.AllFiles = ProgramAllFiles;
            program.TimeoutSeconds = Math.Clamp(ProgramTimeout, 0, 86_400);
            // "xlsx, .docx, folder" → ["xlsx", "docx", "folder"]; empty takes every file.
            program.Accepts = ProgramAccepts
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(ProgramTool.NormalizeAccept).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (ShowUpscale)
        {
            _original.Upscale.Enabled = true;
            _original.Upscale.Model = SelectedUpscaleModel?.Id;
            _original.Upscale.Scale = UpscaleScale;
            _original.Upscale.TileSize = UpscaleOptions.EffectiveTileSize(UpscaleTileSize.Value);
        }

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

    /// <summary>Fixed choices plus the preset's own value if it isn't one of them (e.g. edited by hand).</summary>
    private static List<Choice<int>> Steps(int[] steps, int current, Func<int, string> label) =>
        [.. steps.Append(current).Distinct().Select(v => new Choice<int>(v, label(v)))];
}
