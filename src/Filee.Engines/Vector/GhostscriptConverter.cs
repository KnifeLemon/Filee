// PostScript and EPS with Ghostscript (AGPL-3.0, a separate program downloaded on demand into engines/ghostscript).
// EPS/PS → PDF with pdfwrite; PDF → EPS/PS with eps2write/ps2write; EPS/PS → PNG with pngalpha, which keeps a
// transparent background (through PDF the page would be drawn on white paper). Everything else (EPS → JPG,
// SVG → EPS, …) is planned through PDF or PNG by the route planner. "Compress PDF" may also run a PDF through pdfwrite
// (PdfSharpConverter calls CompressPdfAsync, and GrayPdfAsync for a Grayscale preset; there is no PDF → PDF edge here,
// so routes don't change), and PdfiumConverter has CMYK pages rendered here for a CMYK JPG or TIFF (RenderCmykAsync).
// The job queue has every PDF a PDF/A preset writes made PDF/A-2b here (ArchiveAsync), so PDF → PDF/A is the PDFsharp
// step followed by this one;
// links and markup that don't say they print get a copy where they do first (PdfPrintableAnnotations), or PDF/A drops them.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using ImageMagick;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Vector;

/// <summary>EPS, PS and PostScript-based AI ↔ PDF through Ghostscript.</summary>
public sealed class GhostscriptConverter : IConverter, IImageTransformer, IPdfArchiver
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Environment variables Ghostscript would otherwise read from the user's system (extra options, resource and
    /// font search paths). Filee's copy has its resources compiled in and must behave the same on every PC.
    /// </summary>
    private static readonly Dictionary<string, string> CleanEnvironment = new()
    {
        ["GS_OPTIONS"] = "",
        ["GS_LIB"] = "",
        ["GS_FONTPATH"] = "",
    };

    private string? _executable;

    public string Id => "ghostscript";
    public string DisplayName => "Ghostscript";
    public int MaxParallelism => 0;

    /// <summary>Only when rendering EPS / PostScript to PNG.</summary>
    public bool Transforms(string from, string to) => to == "png";

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("eps", "pdf"),
        new("ps", "pdf"),
        new("pdf", "eps"),
        new("pdf", "ps"),
        new("eps", "png"),
        new("ps", "png"),
    ];

    public EngineStatus GetStatus()
    {
        _executable = Locate();
        return _executable is null ? EngineStatus.Unavailable("engine.reason.not_installed") : EngineStatus.Available(_executable, EngineEnvironment.UsesFileesCopy("ghostscript") ? EngineVersions.Component("ghostscript") : null);
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var gs = _executable ?? Locate() ?? throw new InvalidOperationException("Ghostscript is not installed.");
        progress?.Report(0.05);
        IReadOnlyList<string> written = step.To switch
        {
            "pdf" => await ToPdfAsync(gs, step, cancellationToken, progress),
            "ps" => await ToPostScriptAsync(gs, step, cancellationToken, progress),
            "eps" => await ToEpsAsync(gs, step, cancellationToken, progress),
            "png" => await ToPngAsync(gs, step, cancellationToken, progress),
            _ => throw new NotSupportedException($"Ghostscript cannot write '{step.To}'."),
        };
        progress?.Report(1);
        return written;
    }

    /// <summary>Filee's own Ghostscript (engines/ghostscript, downloaded on demand), never one installed on the system.</summary>
    internal static string? Locate() =>
        EngineEnvironment.OwnProgram("ghostscript", "gswin64c.exe") ?? LocateBundled()
        ?? EngineEnvironment.SystemProgram("ghostscript", "gswin64c.exe");

    private static string? LocateBundled() =>
        EngineEnvironment.BundledProgram("ghostscript", "gswin64c.exe");

    /// <summary>
    /// Converts PostScript (PS, EPS, PostScript-based Illustrator files) to PDF. EPS pages are cropped to the
    /// bounding box. Used by <see cref="VectorConverter"/> for AI files saved without PDF compatibility.
    /// </summary>
    internal static async Task ConvertToPdfAsync(string gs, string input, string output, bool crop, string workDirectory,
        CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        var scratch = NewScratch(workDirectory);
        var target = Path.Combine(scratch, "out.pdf");
        List<string> args = ["-sDEVICE=pdfwrite", "-dAutoRotatePages=/None"];
        if (crop)
            args.Add("-dEPSCrop");
        await RunAsync(gs, args, target, input, cancellationToken, progress);
        File.Move(target, output, overwrite: true);
    }

    /// <summary>
    /// Rewrites a PDF smaller with pdfwrite's settings for the level (/screen, /ebook, /printer: pictures at 72, 150 and
    /// 300 dpi, Filee's levels too). Used by <see cref="Pdf.PdfSharpConverter"/> for "Compress PDF" when the preset asks
    /// for Ghostscript; the caller keeps the result only when it is smaller.
    /// </summary>
    internal static async Task CompressPdfAsync(string gs, string input, string output, PdfCompression level, string workDirectory,
        CancellationToken cancellationToken)
    {
        var settings = level switch
        {
            PdfCompression.Screen => "/screen",
            PdfCompression.Print => "/printer",
            _ => "/ebook",
        };
        var target = Path.Combine(NewScratch(workDirectory), "out.pdf");
        List<string> args = ["-sDEVICE=pdfwrite", "-dPDFSETTINGS=" + settings, "-dCompatibilityLevel=1.6", "-dAutoRotatePages=/None"];
        await RunAsync(gs, args, target, input, cancellationToken, progress: null);
        File.Move(target, output, overwrite: true);
    }

    /// <summary>
    /// Rewrites a PDF in gray (#1930) with pdfwrite: text stays text, vectors stay vectors, pictures become
    /// /DeviceGray and annotations stay annotations. Pages are never turned into pictures.
    /// </summary>
    internal static async Task GrayPdfAsync(string gs, string input, string output, string workDirectory, CancellationToken cancellationToken,
        IProgress<double>? progress = null)
    {
        var target = Path.Combine(NewScratch(workDirectory), "out.pdf");
        List<string> args = ["-sDEVICE=pdfwrite", "-sColorConversionStrategy=Gray", "-dProcessColorModel=/DeviceGray", "-dAutoRotatePages=/None"];
        await RunAsync(gs, args, target, input, cancellationToken, progress);
        File.Move(target, output, overwrite: true);
    }

    /// <summary>
    /// PDF/A-2b for the job queue (<see cref="IPdfArchiver"/>): a PDF that already says it is PDF/A and wasn't changed
    /// since stays as it is, any other is rewritten by Ghostscript.
    /// </summary>
    public async Task<PdfArchiveOutcome> ArchiveAsync(string path, bool changed, string workDirectory, CancellationToken cancellationToken)
    {
        if (!changed && DeclaresPdfA(path))
            return PdfArchiveOutcome.Archived;
        if (Locate() is not { } gs)
            return PdfArchiveOutcome.NotArchived;
        var hadFormFields = await ConvertToPdfAAsync(gs, path, path, workDirectory, cancellationToken);
        return hadFormFields == true ? PdfArchiveOutcome.ArchivedWithoutFormFields : PdfArchiveOutcome.Archived;
    }

    /// <summary>
    /// Rewrites a PDF as PDF/A-2b. Colours become RGB to match the sRGB output intent the standard asks for, fonts are
    /// embedded, and what PDF/A doesn't allow is left out rather than the file refused (policy 1). A tagged PDF loses its
    /// tags (pdfwrite doesn't carry them), which part B doesn't need. Ghostscript reads a copy whose visible annotations
    /// print (<see cref="PdfAInput"/>): PDF/A leaves out every annotation that doesn't. Printing annotations of a type
    /// that some of them have no appearance for are drawn into the page (<see cref="PreservedAnnotationTypes"/>).
    /// </summary>
    /// <returns>Whether <paramref name="input"/> had form fields, which the PDF/A no longer has; null when that
    /// couldn't be read.</returns>
    internal static async Task<bool?> ConvertToPdfAAsync(string gs, string input, string output, string workDirectory, CancellationToken cancellationToken)
    {
        var scratch = NewScratch(workDirectory);
        var prepared = PdfAInput(input, scratch, cancellationToken);
        var intent = Path.Combine(scratch, "pdfa.ps");
        var script = OutputIntent(ColorProfiles.SRGB.ToByteArray()) + PreserveAnnotations(PreservedAnnotationTypes(prepared.WithoutAppearance));
        await File.WriteAllTextAsync(intent, script, Encoding.ASCII, cancellationToken);
        var target = Path.Combine(scratch, "out.pdf");
        await RunAsync(gs, PdfAArguments(), target, prepared.Copy ?? input, cancellationToken, progress: null, prelude: intent);
        File.Move(target, output, overwrite: true);
        return prepared.HasFormFields;
    }

    /// <summary>
    /// What Ghostscript reads for PDF/A: the copy in <paramref name="folder"/> with annotations made to print, or
    /// <paramref name="input"/> itself (no copy) when none needed it or the copy couldn't be made.
    /// </summary>
    internal static Pdf.PdfAPreparation PdfAInput(string input, string folder, CancellationToken cancellationToken) =>
        Pdf.PdfPrintableAnnotations.Prepare(input, folder, cancellationToken);

    /// <summary>
    /// The annotation types Ghostscript 10 keeps as annotations when it writes a PDF (its default; every other type is
    /// drawn into the page or left out), measured with pdfwrite in PDF/A mode.
    /// </summary>
    internal static readonly IReadOnlyList<string> DefaultPreservedAnnotationTypes =
    [
        "/Text", "/Link", "/FreeText", "/Line", "/Square", "/Circle", "/PolyLine", "/Highlight", "/Underline", "/Squiggly",
        "/StrikeOut", "/Stamp", "/Ink", "/FileAttachment", "/Sound", "/Movie", "/TrapNet",
    ];

    /// <summary>
    /// The annotation types Ghostscript should keep for PDF/A: its default ones but those that some printing annotation
    /// has no appearance stream for (#1566), so annotations of those types are drawn into the page with their look
    /// instead of copied without the appearance PDF/A wants. Null when Ghostscript's default can stay. Flattening goes by
    /// type, so an annotation with an appearance is drawn too when another of its type has none: it keeps its look and
    /// loses only what it does as an annotation.
    /// </summary>
    internal static IReadOnlyList<string>? PreservedAnnotationTypes(IReadOnlySet<string> withoutAppearance) =>
        DefaultPreservedAnnotationTypes.Any(withoutAppearance.Contains)
            ? [.. DefaultPreservedAnnotationTypes.Where(type => !withoutAppearance.Contains(type))]
            : null;

    /// <summary>
    /// PostScript that sets the annotation types Ghostscript keeps (pdfwrite's <c>PreserveAnnotTypes</c>), for the end of
    /// the PDF/A prelude; "" for its default. Only names from <see cref="DefaultPreservedAnnotationTypes"/> come here,
    /// never one read from the PDF.
    /// </summary>
    internal static string PreserveAnnotations(IReadOnlyList<string>? types) =>
        types is null ? "" : $"/PreserveAnnotTypes [{string.Join(' ', types)}] def\n";

    internal static List<string> PdfAArguments() =>
        ["-sDEVICE=pdfwrite", "-dPDFA=2", "-dPDFACompatibilityPolicy=1", "-sColorConversionStrategy=RGB", "-dAutoRotatePages=/None"];

    /// <summary>
    /// The PostScript that gives the PDF its output intent, as Ghostscript's PDFA_def.ps does: without it pdfwrite marks
    /// the file PDF/A but leaves the intent out. The profile goes in as a hex string, not as a file the script reads, so
    /// safe mode needn't open a path and a folder name with brackets or non-ASCII letters can't break the script.
    /// </summary>
    internal static string OutputIntent(byte[] profile)
    {
        var hex = string.Join('\n', Convert.ToHexString(profile).Chunk(128).Select(line => new string(line)));
        return $$"""
            %!PS
            [/_objdef {icc_PDFA} /type /stream /OBJ pdfmark
            [{icc_PDFA} <</N 3>> /PUT pdfmark
            [{icc_PDFA} <
            {{hex}}
            > /PUT pdfmark
            [/_objdef {OutputIntent_PDFA} /type /dict /OBJ pdfmark
            [{OutputIntent_PDFA} <</Type /OutputIntent /S /GTS_PDFA1 /DestOutputProfile {icc_PDFA} /OutputConditionIdentifier (sRGB)>> /PUT pdfmark
            [{Catalog} <</OutputIntents [{OutputIntent_PDFA}]>> /PUT pdfmark

            """;
    }

    /// <summary>
    /// The PDF's XMP says it is PDF/A (pdfaid:part, which a PDF/A keeps unfiltered in its catalog). False for a PDF that
    /// can't be read: Ghostscript gets to try it.
    /// </summary>
    internal static bool DeclaresPdfA(string path)
    {
        try
        {
            Pdf.PdfPreflight.Check(path);
            using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            if (document.Internals.Catalog.Elements.GetDictionary("/Metadata")?.Stream?.UnfilteredValue is not { } xmp)
                return false;
            return Encoding.UTF8.GetString(xmp).Contains("pdfaid:part", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Renders PDF pages to 8-bit CMYK TIFFs (tiff32nc), one per page in page order, for
    /// <see cref="Pdf.PdfiumConverter"/>, which renders RGB only. DeviceCMYK colours keep the numbers the document
    /// gives them: Ghostscript's default CMYK profile is both their source and the output, so nothing is converted.
    /// With <paramref name="profile"/> (the document's CMYK output intent or the one CMYK ICC profile its ICCBased
    /// colours embed) that profile takes both places instead, and RGB or other ICC-based content is converted into
    /// it. Pages are cut to the crop box, as PDFium does.
    /// </summary>
    /// <param name="pages">Zero-based pages, or null for every page.</param>
    internal static async Task<IReadOnlyList<string>> RenderCmykAsync(string gs, string input, IReadOnlyList<int>? pages, int dpi,
        byte[]? profile, string workDirectory, CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        List<string> args = ["-sDEVICE=tiff32nc", $"-r{dpi}", "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4", "-dUseCropBox"];
        if (pages is not null)
            args.Add("-sPageList=" + string.Join(',', pages.Select(p => p + 1)));
        if (profile is not null)
        {
            // Its own folder: RunAsync takes any file in the output folder for a rendered page.
            var icc = Path.Combine(NewScratch(workDirectory), "output.icc");
            await File.WriteAllBytesAsync(icc, profile, cancellationToken);
            args.Add("-sOutputICCProfile=" + icc);
            args.Add("-sDefaultCMYKProfile=" + icc);
        }
        var scratch = NewScratch(workDirectory);
        await RunAsync(gs, args, Path.Combine(scratch, "page-%d.tif"), input, cancellationToken, progress);

        return Directory.GetFiles(scratch, "page-*.tif")
            .OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f)["page-".Length..], System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
    }

    private static async Task<IReadOnlyList<string>> ToPdfAsync(string gs, ConversionStep step, CancellationToken ct, IProgress<double>? progress)
    {
        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];
        await ConvertToPdfAsync(gs, step.InputPath, output, crop: step.From == "eps", step.WorkDirectory, ct, progress);
        return [output];
    }

    private static async Task<IReadOnlyList<string>> ToPostScriptAsync(string gs, ConversionStep step, CancellationToken ct, IProgress<double>? progress)
    {
        var output = step.Output.Allocate("ps");
        if (output is null)
            return [];
        var target = Path.Combine(NewScratch(step.WorkDirectory), "out.ps");
        List<string> args = ["-sDEVICE=ps2write"];
        if (SelectedPages(step) is { } pages)
            args.Add("-sPageList=" + string.Join(',', pages.Select(p => p + 1)));
        await RunAsync(gs, args, target, step.InputPath, ct, progress);
        File.Move(target, output, overwrite: true);
        return [output];
    }

    /// <summary>EPS holds one page: a multi-page PDF becomes one EPS per page (<c>_p{n}</c> like PDF → PNG).</summary>
    private static async Task<IReadOnlyList<string>> ToEpsAsync(string gs, ConversionStep step, CancellationToken ct, IProgress<double>? progress)
    {
        var scratch = NewScratch(step.WorkDirectory);
        var pages = SelectedPages(step);
        List<string> args = ["-sDEVICE=eps2write"];
        if (pages is not null)
            args.Add("-sPageList=" + string.Join(',', pages.Select(p => p + 1)));
        // %d makes Ghostscript write one numbered file per page (1, 2, 3 … in output order).
        await RunAsync(gs, args, Path.Combine(scratch, "page-%d.eps"), step.InputPath, ct, progress);

        var files = Directory.GetFiles(scratch, "page-*.eps")
            .Select(f => (Path: f, Index: int.Parse(Path.GetFileNameWithoutExtension(f)["page-".Length..], System.Globalization.CultureInfo.InvariantCulture)))
            .OrderBy(f => f.Index)
            .ToList();
        if (files.Count == 0)
            throw new InvalidOperationException("Ghostscript wrote no EPS file.");

        var written = new List<string>();
        foreach (var (file, index) in files)
        {
            var pageNumber = pages is not null && index - 1 < pages.Count ? pages[index - 1] + 1 : index;
            var path = step.Output.Allocate("eps", files.Count > 1 ? $"_p{pageNumber}" : null);
            if (path is null)
                continue;
            File.Move(file, path, overwrite: true);
            written.Add(path);
        }
        return written;
    }

    /// <summary>
    /// EPS/PS → PNG with a transparent background where the drawing leaves the page empty, at the preset's render
    /// DPI, EPS cropped to its bounding box. A multi-page PS gives one PNG per page (<c>_p{n}</c>). The preset's image
    /// options (resize, grayscale, DPI, metadata) apply as for any other PNG.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ToPngAsync(string gs, ConversionStep step, CancellationToken ct, IProgress<double>? progress)
    {
        var scratch = NewScratch(step.WorkDirectory);
        var dpi = Math.Clamp(step.Preset.Pdf.RenderDpi, 36, 1200);
        List<string> args = ["-sDEVICE=pngalpha", $"-r{dpi}", "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4"];
        if (step.From == "eps")
            args.Add("-dEPSCrop");
        await RunAsync(gs, args, Path.Combine(scratch, "page-%d.png"), step.InputPath, ct, progress);

        var files = Directory.GetFiles(scratch, "page-*.png")
            .OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f)["page-".Length..], System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        if (files.Count == 0)
            throw new InvalidOperationException("Ghostscript wrote no PNG file.");

        var (format, extension) = ImageEncoder.OutputFormat("png", step.Preset.Image);
        var written = new List<string>();
        // The watermark's logo (#2093), read once for all pages.
        using var logo = step.Preset.Image.Watermark is { } watermark ? Watermarker.Logo.Open(watermark) : null;
        for (var i = 0; i < files.Count; i++)
        {
            var path = step.Output.Allocate(extension, files.Count > 1 ? $"_p{i + 1}" : null);
            if (path is null)
                continue;
            using var image = new MagickImage(files[i]);
            ImageEncoder.ApplyOptions(image, step.Preset.Image, "png", logo);
            image.Write(path, format);
            written.Add(path);
        }
        return written;
    }

    /// <summary>The preset's page range as zero-based pages, or null for every page (also when the PDF can't be read).</summary>
    private static IReadOnlyList<int>? SelectedPages(ConversionStep step)
    {
        if (string.IsNullOrWhiteSpace(step.Preset.Pdf.PageRange))
            return null;
        try
        {
            Pdf.PdfPreflight.Check(step.InputPath);
            using var document = PdfReader.Open(step.InputPath, PdfDocumentOpenMode.Import);
            return PageRange.Parse(step.Preset.Pdf.PageRange, document.PageCount);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // PDFsharp can't open every PDF Ghostscript can: convert all pages rather than fail
        }
    }

    /// <summary>
    /// Runs Ghostscript in safe mode. Outputs go to an ASCII-named scratch folder first: in -sOutputFile a '%' is a
    /// page-number placeholder, so arbitrary user paths can't be passed there.
    /// </summary>
    /// <param name="prelude">PostScript run before the input, once the output is set (the PDF/A output intent).</param>
    private static async Task RunAsync(string gs, List<string> deviceArgs, string outputFile, string input, CancellationToken ct, IProgress<double>? progress,
        string? prelude = null)
    {
        List<string> args =
        [
            "-dSAFER", "-dBATCH", "-dNOPAUSE", "-dQUIET",
            .. deviceArgs,
            "-sOutputFile=" + outputFile,
            .. prelude is null ? (string[])[] : ["-f", prelude],
            "-f", Path.GetFullPath(input),
        ];
        ProcessResult result;
        using (ProgressEstimate.Start(progress, TimeSpan.FromSeconds(2)))
            result = await ProcessRunner.RunAsync(gs, args, Timeout, ct, environment: CleanEnvironment);

        var produced = outputFile.Contains('%', StringComparison.Ordinal)
            ? Directory.EnumerateFiles(Path.GetDirectoryName(outputFile)!).Any()
            : File.Exists(outputFile) && new FileInfo(outputFile).Length > 0;
        if (result.ExitCode != 0 || !produced)
        {
            var detail = LastLines(result.StandardError + "\n" + result.StandardOutput);
            throw new InvalidOperationException($"Ghostscript failed (exit {result.ExitCode}). {detail}".Trim());
        }
    }

    private static string NewScratch(string workDirectory)
    {
        var folder = Path.Combine(workDirectory, "gs-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>The end of Ghostscript's messages: the actual error is at the bottom.</summary>
    private static string LastLines(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" ", lines.TakeLast(6));
    }
}
