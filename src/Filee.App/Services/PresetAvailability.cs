// Decides whether a preset can run for a set of files and why not — used to grey out donut slices.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;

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
        Evaluate(preset, formats, _installedPlanner,
            possible => PackageEnabling(possible, p => _catalog.CreatePlanner(p.Package.ConverterIds))).Reason;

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
        foreach (var format in formats)
            if (Evaluate(preset, [format], Installed, Enabling).Use == PresetUse.Usable)
                usable.Add(format);
        return usable;
    }

    /// <summary>
    /// The extraction presets this counted for are gone (Fase 1), so no preset converts inputs without its named
    /// operation any more; kept so the donut and toolbar notices keep their shape.
    /// </summary>
    public OrdinaryConversion OrdinaryConversionFor(Preset preset, IReadOnlyList<FileFormat> formats) =>
        OrdinaryConversion.None;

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
        Func<RoutePlanner> installedPlanner, Func<Func<RoutePlanner, bool>, EnginePackageState?> packageEnabling)
    {
        if (preset.IsCopyToFolder)
            return new(PresetUse.Usable, null);
        // A folder itself converts with no preset but "Copy to folder" (returned above).
        if (formats.Count > 0 && formats.All(f => f.Id == FormatRegistry.Folder))
            return new(PresetUse.Unusable, _loc["error.no_route"]);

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
        if (preset.IsHideTool)
            return formats.Any(f => HideService.CanOpen(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.images_only"]);
        // Pictures open in the window, a PDF loses its metadata straight away.
        if (preset.IsCleanTool)
            return formats.Any(f => f.Id == "pdf" || HideService.CanOpen(f.Id))
                ? new(PresetUse.Usable, null)
                : new(PresetUse.Unusable, _loc["error.unsupported_source"]);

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

        if (formats.Count == 0)
            return new(PresetUse.Unusable, _loc["error.unsupported_source"]);

        // Resizing, greyscale, trimming or squeezing a file into its own format needs a picture: an MP3 or a ZIP has none.
        if (preset.TargetFormat == BuiltInData.SameAsSource && preset.Image.EditsPicture)
        {
            formats = [.. formats.Where(f => f.Category == FormatCategory.Image)];
            if (formats.Count == 0)
                return new(PresetUse.Unusable, _loc["error.images_only"]);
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
        string TargetForId(string formatId) => preset.TargetFormat != BuiltInData.SameAsSource
            ? preset.TargetFormat : formatId;
        var copiesUnturned = false;
        bool CanConvertOne(RoutePlanner planner, string fromId)
        {
            var target = TargetForId(fromId);
            // A clean scan into a PDF cleans photos only: a PDF or a document would just be merged or converted (#1512).
            if (preset.TargetFormat == "pdf" && preset.Image.CleanScan != CleanScanMode.Off
                && FormatRegistry.FindById(fromId)?.Category != FormatCategory.Image)
                return false;
            if (merge && fromId == "pdf" && !turns)
                return true; // merged as it is
            // OCR is out of scope (Fase 1): a route never counts on text recognition, a clean scan is made without its text.
            var ocr = false;
            var translate = preset.TranslatesDocument(fromId);
            if (!turns)
                return planner.CanConvert(fromId, target, ocr: ocr, translate: translate);
            // Rotate / flip: a route only counts when an engine on it turns images (not a PDF copied as it is).
            if (planner.Plan(fromId, target, ocr: ocr, translate: translate) is not { } route)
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
            ? new(PresetUse.NeedsPackage, _loc.Format("engine.reason.needs_package", package.Name))
            // A JSON on "JSON": nothing is missing, there is only nothing to do (#2257). A preset that does more than convert
            // (Clean scan, Half size) has something to do, and no engine for it.
            : formats.All(f => f.Id == preset.TargetFormat && !preset.TranslatesDocument(f.Id))
              && !preset.Image.EditsPicture
                ? new(PresetUse.Unusable, _loc.Format("error.already_format", formats[0].DisplayName))
                : new(PresetUse.Unusable, _loc["error.no_route"]);
    }

    // The formats an envelope such as .wbk, .bak or .m3u8 may hold, so a preset counts as usable when the format inside can
    // reach its target. Signed .p7m already declares an edge to every format and is left as it was.
    private IEnumerable<string> EnvelopeInnerFormats(string formatId) =>
        formatId.Equals("p7m", StringComparison.OrdinalIgnoreCase) ? []
        : _catalog.All
            .Where(c => c is IEnvelopeOpener opener && opener.Opens(formatId))
            .SelectMany(c => c.Edges.Where(e => e.From.Equals(formatId, StringComparison.OrdinalIgnoreCase)).Select(e => e.To))
            .Distinct(StringComparer.OrdinalIgnoreCase);
}
