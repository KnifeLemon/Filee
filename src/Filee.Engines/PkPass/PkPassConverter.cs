// Apple Wallet passes (.pkpass, #2418) → PDF, the image formats, HTML, Markdown, TXT, DOCX and HWPX. The pass card
// is drawn by PkPassRenderer (vector PDF, Skia and ImageMagick for pictures); the document formats come from the
// pass card picture and the fields, back, barcodes and NFC through the HWPX/DOCX writers.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Text;
using Filee.Engines.Vector;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Filee.Engines.PkPass;

/// <summary>Apple Wallet passes → PDF, PNG and other images, HTML, DOCX, HWPX, TXT, Markdown.</summary>
public sealed class PkPassConverter(ILogger? logger = null) : IConverter
{
    public string Id => "pkpass";
    public string DisplayName => "Apple Wallet passes (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("pkpass", "pdf"),
        new("pkpass", "html"),
        new("pkpass", "txt"),
        new("pkpass", "md", 12),
        .. ImageEncoder.Writable.Select(target => ImageEncoder.Edge("pkpass", target)),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(
        "Apple Wallet passes (.pkpass) → PDF, images, HTML, DOCX, HWPX, TXT, Markdown",
        $"{EngineVersions.BuiltIn} · {EngineVersions.Library("QRCoder", typeof(QRCoder.QRCodeGenerator))}");

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var pass = PkPassReader.Read(step.InputPath, culture: null, logger);
            progress?.Report(0.3);
            cancellationToken.ThrowIfCancellationRequested();
            var written = step.To switch
            {
                "pdf" => WritePdf(step, pass),
                "html" => WriteHtml(step, pass),
                "md" => WriteMarkdown(step, pass),
                "txt" => WriteText(step, pass),
                _ when ImageEncoder.Writable.Contains(step.To) => WritePicture(step, pass),
                _ => throw new NotSupportedException($"{step.From} → {step.To}"),
            };
            progress?.Report(1);
            return written;
        }, cancellationToken);

    private IReadOnlyList<string> WritePdf(ConversionStep step, PkPassFile pass)
    {
        if (step.Output.Allocate("pdf") is not { } output)
            return [];
        PkPassRenderer.WritePdf(pass, output, FormatRegistry.NameWithoutExtension(step.InputPath), step.Preset.Document.PdfA, logger);
        return [output];
    }

    private IReadOnlyList<string> WritePicture(ConversionStep step, PkPassFile pass)
    {
        using var drawing = PkPassCardDrawing.Load(pass, logger);
        var layout = PkPassCardLayout.Build(pass, drawing);
        layout.LogFallback(logger);
        var bounds = new SKRect(0, 0, layout.Width, layout.Height);
        var scale = SvgRenderer.RasterScale(bounds, step.Preset.Image, step.Preset.Pdf);
        using var image = PkPassRenderer.RenderMagick(layout, scale);
        // Rendered at its final size: the preset's resize must not scale the bitmap again.
        var options = step.Preset.Image.Clone();
        options.Resize = ResizeMode.None;
        options.MinShortEdge = null;
        ImageEncoder.ApplyOptions(image, options, step.To);
        return ImageEncoder.Write([image], step.To, step.Output, options);
    }

    private static HDocument Document(ConversionStep step, PkPassFile pass)
    {
        var folder = Path.Combine(step.WorkDirectory, $"pkpass-{Guid.NewGuid():N}");
        return PkPassDocument.Build(pass, folder);
    }

    private static IReadOnlyList<string> WriteHtml(ConversionStep step, PkPassFile pass)
    {
        var document = Document(step, pass);
        if (step.Output.Allocate("html") is not { } output)
            return [];
        var page = XhtmlWriter.Write(document, new XhtmlOptions { ImageSource = DataUri }).Single();
        var language = pass.Localization ?? (string.IsNullOrEmpty(CultureInfo.CurrentUICulture.Name) ? "en" : CultureInfo.CurrentUICulture.Name);
        File.WriteAllText(output, XhtmlWriter.Page(document.Title ?? "", page.Body, language, null, epub: false), new UTF8Encoding(false));
        return [output];
    }

    private static IReadOnlyList<string> WriteMarkdown(ConversionStep step, PkPassFile pass)
    {
        var document = Document(step, pass);
        if (step.Output.Allocate("md") is not { } output)
            return [];
        var pictures = step.Preset.Document.LeaveOutPictures ? null : new MarkdownPictures(output, step.Output, step.WorkDirectory);
        var markdown = MarkdownWriter.Write(document, pictures is null ? _ => null : pictures.Add);
        File.WriteAllText(output, markdown, new UTF8Encoding(false));
        return [output];
    }

    private static IReadOnlyList<string> WriteText(ConversionStep step, PkPassFile pass)
    {
        var document = Document(step, pass);
        if (step.Output.Allocate("txt") is not { } output)
            return [];
        File.WriteAllText(output, PlainTextWriter.Write(document), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return [output];
    }

    private static string? DataUri(string path) =>
        File.Exists(path)
            ? $"data:image/png;base64,{Convert.ToBase64String(File.ReadAllBytes(path))}"
            : null;
}
