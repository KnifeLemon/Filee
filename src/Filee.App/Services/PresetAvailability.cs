// Decides whether a preset can run for a set of files and why not — used to grey out donut slices.

using System.Collections.Concurrent;
using System.IO;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Engines.Media;
using Filee.Engines.Metadata;
using Filee.Engines.Pdf;

namespace Filee.App.Services;

public enum PresetUse { Usable, NeedsPackage, Unusable }

/// <summary>Whether the agreed extraction presets convert usable inputs without their named operation.</summary>
public enum OrdinaryConversion { None, All, Some }

/// <summary>Why a preset can or cannot run; usable presets have no reason.</summary>
public readonly record struct PresetJudgement(PresetUse Use, string? Reason);

public sealed class PresetAvailability
{
    private readonly ConverterCatalog _catalog;
    private readonly ILocalizer _loc;
    private readonly IReadOnlyList<EnginePackageState> _packages;
    private readonly Func<RoutePlanner> _installedPlanner;

    public PresetAvailability(ConverterCatalog catalog, ILocalizer loc, EngineDownloadService downloads)
        : this(catalog, loc, downloads.Packages) { }

    internal PresetAvailability(ConverterCatalog catalog, ILocalizer loc, IReadOnlyList<EnginePackageState> packages)
        : this(catalog, loc, packages, catalog.CreatePlanner) { }

    internal PresetAvailability(ConverterCatalog catalog, ILocalizer loc, IReadOnlyList<EnginePackageState> packages,
        Func<RoutePlanner> installedPlanner)
    {
        _catalog = catalog;
        _loc = loc;
        _packages = packages;
        _installedPlanner = installedPlanner;
    }

    private static readonly HashSet<string> WritableSingleFrameRasterFormats =
    [
        "jpg", "png", "webp", "bmp", "avif", "jxl", "jp2", "tga", "qoi", "dds", "pcx",
    ];
    /// <summary>
    /// Returns <c>null</c> when at least one of <paramref name="formats"/> can be converted with the preset,
    /// otherwise a localized reason — naming the optional engine to download when that would help.
    /// </summary>
    public string? Check(Preset preset, IReadOnlyList<FileFormat> formats) =>
        Check(preset, formats, null, null);

    /// <summary>
    /// Returns <c>null</c> when the dropped files can be converted with <paramref name="preset"/>, otherwise a
    /// localized reason. When <paramref name="filePaths"/> is provided, presets that require a specific combination
    /// of files (such as <see cref="Preset.CombinesPictureAndAudio"/>) validate the exact drop count and kinds.
    /// </summary>
    public string? Check(Preset preset, IReadOnlyList<FileFormat> formats, IReadOnlyList<string>? filePaths,
        IReadOnlySet<string>? folders = null) =>
        Evaluate(preset, formats, _installedPlanner,
            possible => PackageEnabling(possible, p => _catalog.CreatePlanner(p.Package.ConverterIds)),
            filePaths, folders).Reason;

    /// <summary>Formats for which this preset is usable, in the input order.</summary>
    public IReadOnlyList<FileFormat> UsableFormats(Preset preset, IReadOnlyList<FileFormat> formats)
    {
        RoutePlanner? installed = null;
        var packagePlanners = new Dictionary<EnginePackageState, RoutePlanner>();
        RoutePlanner Installed() => installed ??= _installedPlanner();
        EnginePackageState? Enabling(Func<RoutePlanner, bool> possible) =>
            PackageEnabling(possible, p => packagePlanners.TryGetValue(p, out var planner)
                ? planner : packagePlanners[p] = _catalog.CreatePlanner(p.Package.ConverterIds));

        var usable = new List<FileFormat>();
        if (preset.CombinesPictureAndAudio)
        {
            var planner = Installed();
            if (!planner.Includes("ffmpeg"))
                return usable;
            foreach (var format in formats)
            {
                if (PictureAudioVideo.IsAudio(format)
                    || (PictureAudioVideo.IsPicture(format) && (format.Id == "png" || planner.CanConvert(format.Id, "png"))))
                    usable.Add(format);
            }
            return usable;
        }
        foreach (var format in formats)
            if (Evaluate(preset, [format], Installed, Enabling).Use == PresetUse.Usable)
                usable.Add(format);
        return usable;
    }

    /// <summary>Counts only runnable inputs; an envelope's operation is unknown until its file is opened.</summary>
    public OrdinaryConversion OrdinaryConversionFor(Preset preset, IReadOnlyList<FileFormat> formats)
    {
        Func<string, bool>? asNamed = preset.Id switch
        {
            "extract-frames-png" or "extract-frames-jpg" => preset.SavesFramesOf,
            "extract-motion" => preset.ExtractsMotionOf,
            _ => null,
        };
        if (asNamed is null)
            return OrdinaryConversion.None;
        var usable = UsableFormats(preset, formats);
        var ordinary = usable.Count(format => !asNamed(format.Id)
            && !_catalog.All.OfType<IEnvelopeOpener>().Any(opener => opener.Opens(format.Id)));
        return ordinary == 0 ? OrdinaryConversion.None
            : ordinary == usable.Count ? OrdinaryConversion.All : OrdinaryConversion.Some;
    }

    private EnginePackageState? PackageEnabling(Func<RoutePlanner, bool> possible, Func<EnginePackageState, RoutePlanner> plannerFor) =>
        _packages.FirstOrDefault(p => !p.IsInstalled && possible(plannerFor(p)));

    public PaletteSession ForPalette(IReadOnlyList<FileFormat> formats) => new(this, formats);

    public sealed class PaletteSession
    {
        private readonly PresetAvailability _owner;
        private readonly IReadOnlyList<FileFormat> _formats;
        private RoutePlanner? _installed;
        private readonly Dictionary<EnginePackageState, RoutePlanner> _packagePlanners = [];

        internal PaletteSession(PresetAvailability owner, IReadOnlyList<FileFormat> formats)
        {
            _owner = owner;
            _formats = formats;
        }

        private RoutePlanner Installed() => _installed ??= _owner._installedPlanner();

        private EnginePackageState? Enabling(Func<RoutePlanner, bool> possible) =>
            _owner.PackageEnabling(possible, p => _packagePlanners.TryGetValue(p, out var r)
                ? r : _packagePlanners[p] = _owner._catalog.CreatePlanner(p.Package.ConverterIds));

        public PresetJudgement Judge(Preset preset)
        {
            if (preset.IsGroup)
                return new(PresetUse.Usable, null);
            if (preset.IsTool && _formats.Count > 0)
            {
                PresetJudgement first = default;
                foreach (var format in _formats)
                {
                    var result = _owner.Evaluate(preset, [format], Installed, Enabling);
                    if (result.Use == PresetUse.Usable)
                        return result;
                    if (first == default)
                        first = result;
                }
                return first;
            }
            return _owner.Evaluate(preset, _formats, Installed, Enabling);
        }
    }

    private PresetJudgement Evaluate(Preset preset, IReadOnlyList<FileFormat> formats,
        Func<RoutePlanner> installedPlanner, Func<Func<RoutePlanner, bool>, EnginePackageState?> packageEnabling,
        IReadOnlyList<string>? filePaths = null, IReadOnlySet<string>? folders = null)
    {
        if (preset.IsCopyToFolder)
            return new(PresetUse.Usable, null);
        // A custom upscaling model (#1869) that isn't added on this computer, or whose files are gone.
        if (preset.Upscale.Enabled && !Filee.Engines.Upscale.UpscaleModels.IsUsable(preset.Upscale.Model))
            return new(PresetUse.Unusable, _loc["error.upscale_model_missing"]);
        // Single-file compressors also implement combining, but cannot hold a directory tree.
        if (formats.Count > 0 && formats.All(f => f.Id == FormatRegistry.Folder) && !BuiltInData.AcceptsFolders(preset))
            return new(PresetUse.Unusable, _loc["error.no_route"]);

        if (preset.IsClipTool)
        {
            // Any video or sound among the files: the others are left out when the clip window opens.
            var videos = formats.Where(f => f.Category == FormatCategory.Video || f.IsSound).ToList();
            if (videos.Count == 0)
                return new(PresetUse.Unusable, _loc["error.unsupported_source"]);
            bool CanCut(RoutePlanner planner) => videos.Any(f => ClipTool.CanCut(f.Id, planner));
            if (CanCut(installedPlanner()))
                return new(PresetUse.Usable, null);
            return packageEnabling(CanCut) is { } needed
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", needed.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        // Any picture among the files: the others are left out when the window opens.
        if (preset.IsImageEditTool)
            return formats.Any(f => ImageEditTool.CanEdit(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.images_only"]);
        if (preset.IsAnnotateTool)
            return formats.Any(f => HideService.CanOpen(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.images_only"]);
        if (preset.IsBackgroundTool)
            return formats.Any(f => HideService.CanOpen(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.images_only"]);
        if (preset.IsMetadataTool)
            return formats.Any(WindowService.MetadataReadable)
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.unsupported_source"]);
        if (preset.IsHideTool)
            return formats.Any(f => HideService.CanOpen(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.images_only"]);
        // Pictures open in the window, a PDF loses its metadata straight away.
        if (preset.IsCleanTool)
            return formats.Any(f => f.Id == "pdf" || HideService.CanOpen(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.unsupported_source"]);
        if (preset.IsUpscaleTool)
            return formats.Any(f => UpscaleTool.CanUpscale(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.images_only"]);
        // Any photo of a kind ExifTool writes among the files: the others are listed in the window with why they are
        // left as they are.
        if (preset.IsShiftDatesTool)
            return formats.Any(f => f.Category == FormatCategory.Image && ExifTool.Writes(f.Id)) ? new(PresetUse.Usable, null)
                : formats.Any(f => f.Category == FormatCategory.Image) ? new(PresetUse.Unusable, _loc["error.unsupported_source"])
                : new(PresetUse.Unusable, _loc["error.images_only"]);
        if (preset.IsCoverArtTool)
            return formats.Any(f => f.Id is "mp3" or "m4a" or "flac")
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.unsupported_source"]);

        // Page operations need something to split or rearrange. Count pages only for real PDF paths, once per file,
        // and stay permissive when a PDF can't be read (locked, damaged, gone): never hide a slice on a guess.
        if (filePaths is not null && formats.Any(f => f.Id == "pdf"))
        {
            var pdfs = filePaths.Where(IsPdfPath).Select(PdfPageCount).ToList();
            if (pdfs.Count > 0 && pdfs.All(c => c.HasValue))
            {
                if (preset.Id == "pdf-split" && pdfs.All(c => c!.Value <= 1))
                    return new(PresetUse.Unusable, _loc["error.pdf_needs_pages"]);
                if (preset.Id == "tool-pdf-pages" && pdfs.Sum(c => c!.Value) <= 1)
                    return new(PresetUse.Unusable, _loc["error.pdf_needs_pages"]);
            }
        }

        if (preset.IsTool)
        {
            if (preset.Id == "tool-sheet-studio")
            {
                if (formats.Count > 0 && formats.All(format => format.Id == "xlsx"))
                {
                    var libreOffice = _catalog.All.FirstOrDefault(converter => converter.Id == "libreoffice");
                    if (libreOffice?.GetStatus().IsAvailable == true)
                        return new(PresetUse.Usable, null);
                    var libreOfficePackage = _packages.FirstOrDefault(item => !item.IsInstalled
                        && item.Package.ConverterIds.Contains("libreoffice"));
                    return libreOfficePackage is not null
                        ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", libreOfficePackage.Name))
                        : new(PresetUse.Unusable, _loc["error.no_route"]);
                }
                return new(PresetUse.Unusable, _loc["error.unsupported_source"]);
            }
            if (preset.Id.StartsWith("tool-pdf-", StringComparison.Ordinal))
                return formats.Count > 0 && formats.All(f => f.Id == "pdf")
                    ? new(PresetUse.Usable, null)
                    : new(PresetUse.Unusable, _loc["error.unsupported_source"]);
            if (preset.IsCropTool && formats.Count > 0 && formats.All(f => WritableSingleFrameRasterFormats.Contains(f.Id)))
                return new(PresetUse.Usable, null);
            return new(PresetUse.Unusable, _loc["error.unsupported_source"]);
        }

        // "Compress into one archive" packs the files as they are, so any file works, even of an unknown type.
        if (preset.PacksIntoOneArchive)
        {
            var archive = FormatRegistry.Get(preset.TargetFormat).Id;
            return _catalog.All.OfType<IFileCombiner>().Any(c => c.CanCombineInto(archive))
                ? new(PresetUse.Usable, null) : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        if (formats.Count == 0)
            return new(PresetUse.Unusable, _loc["error.unsupported_source"]);

        // Resizing, greyscale, trimming or squeezing a file into its own format needs a picture: an MP3 or a ZIP has none.
        if (preset.TargetFormat == BuiltInData.SameAsSource && preset.Image.EditsPicture)
        {
            formats = [.. formats.Where(f => f.Category == FormatCategory.Image)];
            if (formats.Count == 0)
                return new(PresetUse.Unusable, _loc["error.images_only"]);
        }

        // "Crop video" cuts the frame of a video: a picture or a song has none to cut.
        if (preset.CropsVideo)
        {
            formats = [.. formats.Where(f => f.Category == FormatCategory.Video)];
            if (formats.Count == 0)
                return new(PresetUse.Unusable, _loc["error.unsupported_source"]);
        }

        // "Same format as the audio" (#1490) copies a video's sound: a picture or a song has no video to take it from.
        if (preset.TargetFormat == BuiltInData.SameAsAudio)
        {
            formats = [.. formats.Where(f => f.Category == FormatCategory.Video)];
            if (formats.Count == 0)
                return new(PresetUse.Unusable, _loc["error.unsupported_source"]);
        }

        // "Trim transparent borders" on JPG and other formats without transparency would only re-encode them.
        if (preset.Image.TrimTransparent
            && formats.All(f => !Filee.Engines.Magick.ImageEncoder.HoldsAlpha(preset.TargetFormat == BuiltInData.SameAsSource ? f.Id : preset.TargetFormat)))
            return new(PresetUse.Unusable, _loc["error.no_transparency"]);

        // GeoTIFF band split / stack (#155): only GeoTIFF (.tif/.tiff) sources; stack also needs the band stacker.
        if (preset.Image.RasterBands != RasterBands.Off && preset.TargetFormat == "tiff")
        {
            if (preset.StacksBands && _catalog.All.OfType<IRasterBandStacker>().FirstOrDefault() is null)
                return new(PresetUse.Unusable, _loc["error.no_route"]);
            return formats.Any(f => f.Id == "tiff")
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.unsupported_source"]);
        }

        // Colour-mapped raster preview (#155): only GeoTIFF and SRTM .hgt carry raster elevation/index bands.
        if (preset.Image.RasterBands == RasterBands.Off && preset.Image.RasterColours != RasterColours.Off && preset.TargetFormat == "png")
            return formats.Any(f => f.Id is "tiff" or "hgt")
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.unsupported_source"]);
        // "Merge images": ImageMagick reads most pictures as they are; others need a route into PNG first.
        if (preset.JoinsImages)
        {
            if (_catalog.All.OfType<IImageJoiner>().FirstOrDefault() is not { } joiner
                || preset.TargetFormat != BuiltInData.SameAsSource && !joiner.CanWrite(preset.TargetFormat))
                return new(PresetUse.Unusable, _loc["error.no_route"]);
            var pictures = formats.Where(f => f.Category is FormatCategory.Image or FormatCategory.Vector).ToList();
            if (pictures.Count == 0)
                return new(PresetUse.Unusable, _loc["error.images_only"]);
            bool Readable(RoutePlanner planner) => pictures.Any(f => joiner.CanRead(f.Id) || planner.CanConvert(f.Id, "png"));
            if (Readable(installedPlanner()))
                return new(PresetUse.Usable, null);
            return packageEnabling(Readable) is { } reader
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", reader.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        // "Caption": Whisper transcribes speech in video and audio into SRT subtitles.
        if (formats.Any(f => preset.CaptionsVideo(f.Id)))
        {
            // A DVD folder's IFO is a video, but no engine transcribes a disc (its route to SRT is its own subtitles, read
            // with OCR): refused like a disc image, not offered a caption engine to install.
            var mediaFiles = formats.Where(f => (f.Category == FormatCategory.Video || f.IsSound) && !DvdVideoIso.IsFormat(f.Id)).ToList();
            if (mediaFiles.Count == 0)
                return new(PresetUse.Unusable, _loc["error.unsupported_source"]);
            bool CanCaption(RoutePlanner planner) => mediaFiles.Any(f =>
                planner.CanConvert(f.Id, preset.TargetFormat, caption: true)
                || EnvelopeInnerFormats(f.Id).Any(inner =>
                    planner.CanConvert(f.Id, inner) && planner.CanConvert(inner, preset.TargetFormat, caption: true)));
            if (CanCaption(installedPlanner()))
                return new(PresetUse.Usable, null);
            return packageEnabling(CanCaption) is { } needed
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", needed.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        // "Merge videos" / "Merge audio" / "Video from images": FFmpeg joins the files, so a route into the target (or,
        // for pictures, into PNG and from PNG into a video) says whether it is installed.
        // "Translate": Ollama / Translator translates documents and e-books.
        if (preset.Translate.Enabled)
        {
            var docFiles = formats.Where(f => preset.TranslatesDocument(f.Id)
                || EnvelopeInnerFormats(f.Id).Any(preset.TranslatesDocument)).ToList();
            if (docFiles.Count == 0)
                return new(PresetUse.Unusable, _loc["error.unsupported_source"]);
            bool CanTranslate(RoutePlanner planner) => docFiles.Any(f =>
            {
                if (preset.TranslatesDocument(f.Id))
                    return planner.CanConvert(f.Id, TargetForId(f.Id), translate: true);
                return EnvelopeInnerFormats(f.Id).Any(inner =>
                    preset.TranslatesDocument(inner)
                    && planner.CanConvert(f.Id, inner)
                    && planner.CanConvert(inner, TargetForId(inner), translate: true));
            });
            if (CanTranslate(installedPlanner()))
                return new(PresetUse.Usable, null);
            return packageEnabling(CanTranslate) is { } needed
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", needed.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        if (preset.CombinesPictureAndAudio)
        {
            if (filePaths is not null)
            {
                var pair = PictureAudioVideo.Plan(filePaths, folders);
                if (pair is null)
                    return new(PresetUse.Unusable, _loc[PictureAudioVideo.PairErrorKey]);
                bool CanCombinePair(RoutePlanner planner) =>
                    planner.Includes("ffmpeg")
                    && (pair.PictureFormat.Id == "png" || planner.CanConvert(pair.PictureFormat.Id, "png"));
                if (CanCombinePair(installedPlanner()))
                    return new(PresetUse.Usable, null);
                return packageEnabling(CanCombinePair) is { } needed
                    ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", needed.Name))
                    : new(PresetUse.Unusable, _loc["error.no_route"]);
            }
            if (!formats.Any(PictureAudioVideo.IsPicture) || !formats.Any(PictureAudioVideo.IsAudio))
                return new(PresetUse.Unusable, _loc[PictureAudioVideo.PairErrorKey]);
            bool CanCombine(RoutePlanner planner) =>
                planner.Includes("ffmpeg")
                && formats.Any(f => PictureAudioVideo.IsPicture(f) && (f.Id == "png" || planner.CanConvert(f.Id, "png")))
                && formats.Any(PictureAudioVideo.IsAudio);
            if (CanCombine(installedPlanner()))
                return new(PresetUse.Usable, null);
            return packageEnabling(CanCombine) is { } combiner
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", combiner.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        if (preset.EncodesFrameSequence)
        {
            bool CanEncodeSequence(RoutePlanner planner) => planner.Includes("ffmpeg") && formats.Any(f =>
                f.Category is FormatCategory.Image or FormatCategory.Vector
                && (f.Id == "png" || planner.CanConvert(f.Id, "png")));
            if (CanEncodeSequence(installedPlanner()))
                return new(PresetUse.Usable, null);
            return packageEnabling(CanEncodeSequence) is { } encoder
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", encoder.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        if (preset.JoinsIntoOneMedia)
        {
            var target = preset.TargetFormat;
            bool Joinable(RoutePlanner planner) => formats.Any(f => preset.Media.Slideshow
                ? f.Category is FormatCategory.Image or FormatCategory.Vector
                  && (f.Id == "png" || planner.CanConvert(f.Id, "png")) && planner.CanConvert("png", target)
                : (f.Category == FormatCategory.Video && !IsEnvelope(f.Id) || f.IsSound && target == "m4a")
                  && planner.CanConvert(f.Id, target));
            if (Joinable(installedPlanner()))
                return new(PresetUse.Usable, null);
            return packageEnabling(Joinable) is { } joiner
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", joiner.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        // PDF/A of PDFs is Ghostscript's (the job queue's IPdfArchiver): without it they would only be copied. Other files
        // may get it from LibreOffice, or are converted with a notice that the PDF isn't PDF/A.
        static bool Archives(RoutePlanner planner) => planner.Includes("ghostscript");
        if (preset.TargetFormat == "pdf" && preset.Document.PdfA && formats.All(f => f.Id == "pdf") && !Archives(installedPlanner()))
        {
            return packageEnabling(Archives) is { } archiver
                ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", archiver.Name))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
        }

        var merge = preset.Pdf.MergeIntoSingle && preset.TargetFormat == "pdf";
        var turns = preset.Image.TurnsOrMirrors;
        // The sound's own format is known only from the file: FFmpeg's video → MKA stands for every one of them.
        string TargetForId(string formatId) => preset.TargetFormat == BuiltInData.SameAsAudio ? "mka"
            : preset.TargetFormat != BuiltInData.SameAsSource ? preset.TargetFormat
            : preset.CropsVideo ? VideoCrop.TargetFor(formatId) : formatId;
        var copiesUnturned = false;
        bool CanConvertOne(RoutePlanner planner, string fromId)
        {
            var target = TargetForId(fromId);
            // A clean scan into a PDF cleans photos only: a PDF or a document would just be merged or converted (#1512).
            if (preset.TargetFormat == "pdf" && preset.Image.CleanScan != CleanScanMode.Off
                && FormatRegistry.FindById(fromId)?.Category != FormatCategory.Image)
                return false;
            if (merge && fromId == "pdf" && !turns && !preset.RecognizesTextOf(fromId))
                return true; // merged as it is
            var frames = preset.SavesFramesOf(fromId);
            var motion = preset.ExtractsMotionOf(fromId);
            var live = preset.MakesLivePhotoOf(fromId);
            // A clean scan of a picture is made without Tesseract too, only without its text (#1512).
            var ocr = preset.RecognizesTextOf(fromId) && (preset.Image.CleanScan == CleanScanMode.Off || fromId == "pdf");
            var translate = preset.TranslatesDocument(fromId);
            if (!turns)
                return planner.CanConvert(fromId, target, frames, motionPhoto: motion, livePhoto: live, ocr: ocr, translate: translate);
            // Rotate / flip: a route only counts when an engine on it turns images (not a PDF or a video copied).
            if (planner.Plan(fromId, target, frames, motionPhoto: motion, livePhoto: live, ocr: ocr, translate: translate) is not { } route)
                return false;
            if (route.FirstTransformStep() >= 0)
                return true;
            copiesUnturned = true;
            return false;
        }
        bool Possible(RoutePlanner planner) => formats.Any(f =>
            CanConvertOne(planner, f.Id)
            || (!copiesUnturned && EnvelopeInnerFormats(f.Id).Any(inner =>
                planner.CanConvert(f.Id, inner) && CanConvertOne(planner, inner))));

        if (Possible(installedPlanner()))
            return new(PresetUse.Usable, null);
        // It converts these files, just without turning them: say that, not "no engine" or "download one".
        if (copiesUnturned)
            return new(PresetUse.Unusable, _loc["error.cannot_turn"]);
        return packageEnabling(Possible) is { } package
            ? new(PresetUse.NeedsPackage, (package.Package.Id == "mayo" ? package.InstallGuidance : null)
                ?? _loc.Format("engine.reason.needs_package", package.Name))
            // A JSON on "JSON": nothing is missing, there is only nothing to do (#2257). A preset that does more than convert
            // (Clean scan, Half size) has something to do, and no engine for it.
            : formats.All(f => f.Id == preset.TargetFormat && !preset.RecognizesTextOf(f.Id) && !preset.TranslatesDocument(f.Id))
              && !preset.Image.EditsPicture
                ? new(PresetUse.Unusable, _loc.Format("error.already_format", formats[0].DisplayName))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
    }

    // The donut asks about the same files for every slice and face; remember each PDF's page count while its bytes
    // stay the same, so a drag of hundreds of PDFs reads each file once.
    private static readonly ConcurrentDictionary<string, int?> PdfPageCounts = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsPdfPath(string path)
    {
        try { return !Directory.Exists(path) && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    private static int? PdfPageCount(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return null;
            var key = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            if (PdfPageCounts.Count > 512)
                PdfPageCounts.Clear();
            return PdfPageCounts.GetOrAdd(key, _ =>
            {
                try { return PdfPageTools.PageCount(path); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private bool IsEnvelope(string formatId) =>
        _catalog.All.OfType<IEnvelopeOpener>().Any(opener => opener.Opens(formatId));

    // The formats an envelope such as .wbk, .bak or .m3u8 may hold, so a preset counts as usable when the format inside can
    // reach its target. Signed .p7m already declares an edge to every format and is left as it was.
    private IEnumerable<string> EnvelopeInnerFormats(string formatId) =>
        formatId.Equals("p7m", StringComparison.OrdinalIgnoreCase) ? []
        : _catalog.All
            .Where(c => c is IEnvelopeOpener opener && opener.Opens(formatId))
            .SelectMany(c => c.Edges.Where(e => e.From.Equals(formatId, StringComparison.OrdinalIgnoreCase)).Select(e => e.To))
            .Distinct(StringComparer.OrdinalIgnoreCase);
}
