// Built-in vector graphics: SVG/SVGZ → PDF (vector) and → raster images with Svg.Skia and SkiaSharp, SVG ↔ SVGZ,
// SVG → DXF (ACadSharp), raster images → SVG (tracing), Illustrator files → PDF, Obsidian's boards (JSON Canvas)
// → SVG and Markdown, XMind mind maps → SVG and multi-page PDF, and draw.io diagrams → SVG and multi-page PDF; embroidery (52 machine formats),
// plot (HP-GL) and Gerber PCB files are drawn as SVG first. Other vector formats reach PNG, JPG, … through PDF and PDFium.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Embroidery;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Text;
using Filee.Engines.Vector.Canvas;
using Filee.Engines.Vector.Chemistry;
using Filee.Engines.Vector.DrawIo;
using Filee.Engines.Vector.Excalidraw;
using Filee.Engines.Vector.Mermaid;
using Filee.Engines.Vector.Tracing;
using Filee.Engines.Vector.XMind;

namespace Filee.Engines.Vector;

/// <summary>SVG, SVGZ and AI conversions and raster image tracing that need no external program.</summary>
public sealed class VectorConverter : IConverter, IImageTransformer
{
    /// <summary>
    /// Cost of tracing a raster image into SVG. Tracing redraws the picture, so it must never be a step on the way to
    /// another format (PNG → SVG → PDF instead of PNG → PDF): its cost is higher than any route from an image to a
    /// format SVG leads to, and the planner only takes it when SVG (or DXF, DWG through SVG) is the target. Its edges
    /// are for raster sources only: a PDF, EPS or other vector file that can be rendered to PNG is never traced.
    /// </summary>
    public const int TraceCost = 40;

    public string Id => "vector";
    public string DisplayName => "Vector graphics (built-in)";
    public int MaxParallelism => 0;

    /// <summary>Only when rendering SVG/SVGZ to an image (not to PDF, between SVG and SVGZ, or MOL).</summary>
    public bool Transforms(string from, string to) => from is "svg" or "svgz" && ImageEncoder.Writable.Contains(to);

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("svg", "pdf"),
        new("svgz", "pdf"),
        new("svg", "svgz"),
        new("svgz", "svg"),
        .. ImageEncoder.Writable.SelectMany(target => new[] { ImageEncoder.Edge("svg", target), ImageEncoder.Edge("svgz", target) }),
        new("svg", "dxf"),
        new("svgz", "dxf"),
        // Illustrator files are PDF inside (or PostScript, see ConvertIllustratorAsync).
        new("ai", "pdf"),
        // Embroidery designs: their stitches as lines (EmbroiderySvg), PNG / JPG / PDF / ... from there.
        .. EmbroideryCatalog.AllIds.Select(id => new ConversionEdge(id, "svg")),
        // HP-GL plot files: their pen moves as lines (HpglPlot), PDF / PNG / ... from there.
        new("plt", "svg"),
        // Gerber PCB layers: drawn in the layer's colour (GerberSvg), PDF / PNG / DXF / ... from there.
        new("gerber", "svg"),
        // Obsidian's boards (JSON Canvas): drawn as SVG (PDF, PNG, … from there), or their text as Markdown (DOCX, HTML,
        // TXT, … from there). Markdown costs more, so PDF and pictures are the board's drawing, not its text.
        new("canvas", "svg"),
        new("canvas", "md", 15),
        // Excalidraw drawings (.excalidraw, #2480): read by Filee itself and drawn as SVG (PDF, PNG and … from there).
        new("excalidraw", "svg"),
        // MDL MOL V2000 chemical structures (#954): rendered directly to PNG or SVG with SkiaSharp (PDF / other images from there).
        new("mol", "png"),
        new("mol", "svg"),
        // XMind mind maps (.xmind, #1004): laid out by Filee itself as SVG (all sheets stacked; PNG, JPG, DXF, … from
        // there), and directly to vector PDF so multi-sheet workbooks put one sheet on each page (cost 19 keeps direct
        // xmind → pdf cheaper than xmind → svg → pdf while keeping xmind → svg → png cheaper than xmind → pdf → png
        // via PDFium).
        new("xmind", "svg"),
        new("xmind", "pdf", 19),
        // draw.io diagrams (.drawio, .dio, #1220): drawn as SVG (first page; PNG, JPG, DXF, … from there), and
        // directly to vector PDF so multi-page diagrams keep every page (cost 19 keeps direct drawio → pdf cheaper
        // than drawio → svg → pdf while keeping drawio → svg → png cheaper than drawio → pdf → png via PDFium).
        new("drawio", "svg"),
        new("drawio", "pdf", 19),
        // Mermaid text diagrams (#1309, #2206): laid out by Filee itself as SVG (then PNG, JPG, DXF, … from there),
        // and directly to vector PDF so the diagram stays sharp at any zoom.
        new("mermaid", "svg"),
        new("mermaid", "pdf", 19),
        // Raster images are traced (other raster formats through PNG, e.g. ICNS; never vector files or documents).
        .. ImageEncoder.Readable.Select(source => new ConversionEdge(source, "svg", TraceCost, ImageSourcesOnly: true)),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: $"{EngineVersions.BuiltIn} · {EngineVersions.Library("Svg.Skia", typeof(Svg.Skia.SKSvg))}");

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var written = (step.From, step.To) switch
        {
            ("ai", "pdf") => await ConvertIllustratorAsync(step, progress, cancellationToken),
            ("svg", "svgz") => await Task.Run(() => Compress(step), cancellationToken),
            ("svgz", "svg") => await Task.Run(() => Decompress(step), cancellationToken),
            _ when step.To == "svg" && EmbroideryCatalog.AllIds.Contains(step.From, StringComparer.OrdinalIgnoreCase)
                => await Task.Run(() => Embroidery(step), cancellationToken),
            ("plt", "svg") => await Task.Run(() => Plot(step), cancellationToken),
            ("gerber", "svg") => await Task.Run(() => PcbLayer(step, cancellationToken), cancellationToken),
            ("canvas", "svg") => await Task.Run(() => CanvasDrawing(step, cancellationToken), cancellationToken),
            ("canvas", "md") => await Task.Run(() => CanvasText(step, cancellationToken), cancellationToken),
            ("excalidraw", "svg") => await Task.Run(() => ExcalidrawDrawing(step, cancellationToken), cancellationToken),
            ("mol", "png") => await Task.Run(() => Molecule(step, asSvg: false, cancellationToken), cancellationToken),
            ("mol", "svg") => await Task.Run(() => Molecule(step, asSvg: true, cancellationToken), cancellationToken),
            ("xmind", "svg") => await Task.Run(() => XMindDrawing(step, cancellationToken), cancellationToken),
            ("xmind", "pdf") => await Task.Run(() => XMindToPdf(step, cancellationToken), cancellationToken),
            ("drawio", "svg") => await Task.Run(() => DrawIoToSvg(step, cancellationToken), cancellationToken),
            ("drawio", "pdf") => await Task.Run(() => DrawIoToPdf(step, cancellationToken), cancellationToken),
            ("mermaid", "svg") => await Task.Run(() => MermaidToSvg(step, cancellationToken), cancellationToken),
            ("mermaid", "pdf") => await Task.Run(() => MermaidToPdf(step, cancellationToken), cancellationToken),
            (_, "svg") => await Task.Run(() => RasterTracing.Run(step, progress, cancellationToken), cancellationToken),
            (_, "dxf") => await Task.Run(() => ToDxf(step, cancellationToken), cancellationToken),
            (_, "pdf") => await Task.Run(() => ToPdf(step, cancellationToken), cancellationToken),
            _ => await Task.Run(() => ToRaster(step, progress, cancellationToken), cancellationToken),
        };
        progress?.Report(1);
        return written;
    }

    private static IReadOnlyList<string> Embroidery(ConversionStep step)
    {
        // CAD gets each run as one line; shaded, every stitch would become a box of its own.
        var svg = EmbroideryBridge.ToSvg(step.From, File.ReadAllBytes(step.InputPath),
            step.Preset.TargetFormat is "dxf" or "dwg");
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        File.WriteAllText(output, svg, new UTF8Encoding(false));
        return [output];
    }

    private static IReadOnlyList<string> Plot(ConversionStep step)
    {
        var svg = HpglPlot.ToSvg(File.ReadAllBytes(step.InputPath));
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        File.WriteAllText(output, svg, new UTF8Encoding(false));
        return [output];
    }

    private static IReadOnlyList<string> PcbLayer(ConversionStep step, CancellationToken ct)
    {
        if (new FileInfo(step.InputPath).Length > Gerber.GerberReader.MaxFileBytes)
            throw new InvalidDataException($"The Gerber file is larger than {Gerber.GerberReader.MaxFileBytes / (1024 * 1024)} MB.");
        // The board background is for the pictures; on the way to DXF / DWG it would become an outline around the board.
        var background = step.Preset.TargetFormat is not ("dxf" or "dwg");
        var svg = Gerber.GerberSvg.ToSvg(File.ReadAllBytes(step.InputPath), step.InputPath, background, ct);
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        File.WriteAllText(output, svg, new UTF8Encoding(false));
        return [output];
    }

    private static IReadOnlyList<string> CanvasDrawing(ConversionStep step, CancellationToken ct)
    {
        var svg = CanvasRenderer.Render(step.InputPath, ct);
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        File.WriteAllText(output, svg, new UTF8Encoding(false));
        return [output];
    }

    private static IReadOnlyList<string> CanvasText(ConversionStep step, CancellationToken ct)
    {
        var canvas = JsonCanvas.Read(step.InputPath, ct);
        var output = step.Output.Allocate("md");
        if (output is null)
            return [];
        var files = new CanvasFiles(Path.GetDirectoryName(Path.GetFullPath(step.InputPath))!);
        var markdown = CanvasMarkdown.Write(canvas, FormatRegistry.NameWithoutExtension(step.InputPath), files,
            new MarkdownPictures(output, step.Output, step.WorkDirectory), ct);
        File.WriteAllText(output, markdown, new UTF8Encoding(false));
        return [output];
    }

    private static IReadOnlyList<string> ExcalidrawDrawing(ConversionStep step, CancellationToken ct)
    {
        var scene = ExcalidrawScene.Read(step.InputPath, ct);
        var result = ExcalidrawRenderer.Render(scene, ct);
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        ExcalidrawRenderer.WriteAtomically(output, result.Svg, ct);
        if (result.LeftOut)
            step.Notice?.Invoke("notice.excalidraw_elements_left_out");
        return [output];
    }

    private static IReadOnlyList<string> Molecule(ConversionStep step, bool asSvg, CancellationToken ct)
    {
        var mol = MolFile.Read(step.InputPath, ct);
        var output = step.Output.Allocate(asSvg ? "svg" : "png");
        if (output is null)
            return [];
        if (asSvg)
            MolDepiction.WriteSvg(mol, output, ct);
        else
            MolDepiction.WritePng(mol, output, ct);
        return [output];
    }

    private static IReadOnlyList<string> XMindDrawing(ConversionStep step, CancellationToken ct)
    {
        var workbook = XMindFile.Read(step.InputPath, ct);
        var svg = XMindSvg.Render(workbook, ct);
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        XMindSvg.WriteTextAtomically(output, svg, ct);
        return [output];
    }

    private static IReadOnlyList<string> XMindToPdf(ConversionStep step, CancellationToken ct)
    {
        var workbook = XMindFile.Read(step.InputPath, ct);
        var drawings = new List<SvgRenderer.Drawing>(workbook.Sheets.Count);
        try
        {
            var utf8 = new UTF8Encoding(false);
            foreach (var sheet in workbook.Sheets)
            {
                ct.ThrowIfCancellationRequested();
                var svg = XMindSvg.Render(sheet, ct);
                drawings.Add(SvgRenderer.LoadBytes(utf8.GetBytes(svg), step.InputPath));
            }
            if (drawings.Count == 0)
                throw new ConversionRefusedException("error.xmind_empty");

            var output = step.Output.Allocate("pdf");
            if (output is null)
                return [];
            SvgRenderer.WritePdf(drawings, output, FormatRegistry.NameWithoutExtension(step.InputPath), step.Preset.Document.PdfA);
            return [output];
        }
        finally
        {
            foreach (var drawing in drawings)
                drawing.Dispose();
        }
    }

    private static IReadOnlyList<string> DrawIoToSvg(ConversionStep step, CancellationToken ct)
    {
        var diagram = DrawIoFile.Read(step.InputPath, ct);
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        DrawIoSvg.WriteSvg(diagram, output, ct);
        if (diagram.Pages.Count > 1)
            step.Notice?.Invoke("notice.drawio_first_page_only");
        return [output];
    }

    private static IReadOnlyList<string> DrawIoToPdf(ConversionStep step, CancellationToken ct)
    {
        var diagram = DrawIoFile.Read(step.InputPath, ct);
        var drawings = new List<SvgRenderer.Drawing>(diagram.Pages.Count);
        try
        {
            foreach (var page in diagram.Pages)
            {
                ct.ThrowIfCancellationRequested();
                string svg;
                try
                {
                    svg = DrawIoSvg.Render(page, ct);
                }
                catch (ConversionRefusedException ex) when (ex.ErrorKey == "error.drawio_empty" && diagram.Pages.Count > 1)
                {
                    continue;
                }
                var bytes = new UTF8Encoding(false).GetBytes(svg);
                drawings.Add(SvgRenderer.LoadBytes(bytes, step.InputPath));
            }
            if (drawings.Count == 0)
                throw new ConversionRefusedException("error.drawio_empty");

            var output = step.Output.Allocate("pdf");
            if (output is null)
                return [];
            SvgRenderer.WritePdf(drawings, output, FormatRegistry.NameWithoutExtension(step.InputPath), step.Preset.Document.PdfA);
            return [output];
        }
        finally
        {
            foreach (var drawing in drawings)
                drawing.Dispose();
        }
    }

    private static IReadOnlyList<string> MermaidToSvg(ConversionStep step, CancellationToken ct)
    {
        var svg = MermaidEngine.RenderSvg(MermaidParser.ReadText(step.InputPath), ct);
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        WriteAtomically(output, svg, ct);
        return [output];
    }

    private static IReadOnlyList<string> MermaidToPdf(ConversionStep step, CancellationToken ct)
    {
        var svg = MermaidEngine.RenderSvg(MermaidParser.ReadText(step.InputPath), ct);
        using var drawing = SvgRenderer.LoadBytes(new UTF8Encoding(false).GetBytes(svg), step.InputPath + ".svg");
        ct.ThrowIfCancellationRequested();
        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];
        SvgRenderer.WritePdf(drawing, output, FormatRegistry.NameWithoutExtension(step.InputPath), step.Preset.Document.PdfA);
        return [output];
    }

    private static void WriteAtomically(string path, string svg, CancellationToken ct)
    {
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, svg, new UTF8Encoding(false));
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static IReadOnlyList<string> ToPdf(ConversionStep step, CancellationToken ct)
    {
        using var drawing = SvgRenderer.Load(step.InputPath);
        ct.ThrowIfCancellationRequested();
        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];
        SvgRenderer.WritePdf(drawing, output, FormatRegistry.NameWithoutExtension(step.InputPath), step.Preset.Document.PdfA);
        return [output];
    }

    private static IReadOnlyList<string> ToDxf(ConversionStep step, CancellationToken ct)
    {
        using var drawing = SvgRenderer.Load(step.InputPath);
        ct.ThrowIfCancellationRequested();
        var output = step.Output.Allocate("dxf");
        if (output is null)
            return [];
        SvgDxfWriter.Write(drawing, output, ct, step.Preset.Cad.Version);
        return [output];
    }

    private static IReadOnlyList<string> ToRaster(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        using var drawing = SvgRenderer.Load(step.InputPath);
        progress?.Report(0.2);
        var scale = SvgRenderer.RasterScale(drawing.Bounds, step.Preset.Image, step.Preset.Pdf);
        using var image = SvgRenderer.Rasterize(drawing, scale);
        ct.ThrowIfCancellationRequested();
        progress?.Report(0.6);

        // The drawing was rendered at its final size, so the preset's resize must not scale the bitmap again. Custom
        // sizing rides on CustomSize, not on Resize: with the lock the raster already fits the box, without it this is
        // the exact stretch of what the render produced. A minimum short edge was met by the render (or stopped at its
        // memory limit, which enlarging the bitmap afterwards must not get round), so it is dropped like Resize.
        var options = step.Preset.Image.Clone();
        options.Resize = Core.Presets.ResizeMode.None;
        options.MinShortEdge = null;
        ImageEncoder.ApplyOptions(image, options, step.To);
        return ImageEncoder.Write([image], step.To, step.Output, options);
    }

    private static IReadOnlyList<string> Compress(ConversionStep step)
    {
        var bytes = File.ReadAllBytes(step.InputPath);
        if (!SvgRenderer.IsGzip(bytes))
            RequireSvgText(bytes);
        var output = step.Output.Allocate("svgz");
        if (output is null)
            return [];
        if (SvgRenderer.IsGzip(bytes))
        {
            File.WriteAllBytes(output, bytes); // a gzipped file named .svg: already SVGZ
            return [output];
        }
        using (var file = File.Create(output))
        using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
            gzip.Write(bytes);
        return [output];
    }

    private static IReadOnlyList<string> Decompress(ConversionStep step)
    {
        var bytes = SvgRenderer.ReadSvgBytes(step.InputPath);
        RequireSvgText(bytes);
        var output = step.Output.Allocate("svg");
        if (output is null)
            return [];
        File.WriteAllBytes(output, bytes);
        return [output];
    }

    /// <summary>Guards SVG ↔ SVGZ, which never parse the drawing, against renamed non-SVG files.</summary>
    private static void RequireSvgText(byte[] bytes)
    {
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        if (!head.Contains("<svg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The file is not an SVG drawing (no <svg> element).");
    }

    // ───────────────────────── Illustrator ─────────────────────────

    /// <summary>
    /// Illustrator 9 and later save a complete PDF inside the .ai file ("Create PDF compatible file", on by
    /// default), so the file is copied as a PDF after checking its header. Files saved without it (and Illustrator 8
    /// and older) are PostScript, which needs Ghostscript.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ConvertIllustratorAsync(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        var kind = IllustratorKind(step.InputPath);
        if (kind == AiKind.Unknown)
            throw new InvalidDataException("The file is not an Adobe Illustrator document (neither PDF nor PostScript inside).");

        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];
        if (kind == AiKind.Pdf)
        {
            File.Copy(step.InputPath, output, overwrite: true);
            return [output];
        }

        var gs = GhostscriptConverter.Locate()
                 ?? throw new InvalidOperationException(
                     "This Illustrator file was saved without PDF compatibility, so it is PostScript. " +
                     "Install Ghostscript in Settings → Engines to convert it, or save it in Illustrator with \"Create PDF compatible file\".");
        await GhostscriptConverter.ConvertToPdfAsync(gs, step.InputPath, output, crop: true, step.WorkDirectory, ct, progress);
        return [output];
    }

    internal enum AiKind
    {
        Unknown,
        Pdf,
        PostScript,
    }

    /// <summary>
    /// Looks at the header: PDF-compatible files start with "%PDF-" (a PDF reader accepts it within the first 1 KB);
    /// PostScript-based ones with "%!PS-Adobe" or the binary header of a DOS EPS file (C5 D0 D3 C6).
    /// </summary>
    internal static AiKind IllustratorKind(string path)
    {
        var buffer = new byte[1024];
        int read;
        using (var file = File.OpenRead(path))
            read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var head = buffer.AsSpan(0, read);
        if (head.IndexOf("%PDF-"u8) >= 0)
            return AiKind.Pdf;
        if (head.StartsWith("%!PS"u8) || head.StartsWith((ReadOnlySpan<byte>)[0xC5, 0xD0, 0xD3, 0xC6]))
            return AiKind.PostScript;
        return AiKind.Unknown;
    }
}
