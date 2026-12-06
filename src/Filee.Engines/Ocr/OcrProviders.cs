// "Clean": which text recognizer reads a picture for the detectors. Windows' own (WindowsOcr) on Windows, Apple Vision on
// a Mac, and Tesseract (when the user installed it, with language data already on disk) everywhere else or when the
// first isn't there. None of them downloads anything: a missing Tesseract language is not fetched here, the recognizer
// is just not available, and the Clean window falls back to drawing boxes by hand.

using System.Globalization;
using System.Runtime.Versioning;
using Filee.Core.Platform;
using Filee.Core.Redaction;
using ImageMagick;

namespace Filee.Engines.Ocr;

public static class OcrProviders
{
    /// <summary>Every recognizer that can run here, the preferred one first.</summary>
    public static IReadOnlyList<IOcrProvider> Available() => [.. Candidates().Where(p => p.IsAvailable)];

    /// <summary>The preferred recognizer that can run here, or null.</summary>
    public static IOcrProvider? Best() => Available().FirstOrDefault();

    private static IEnumerable<IOcrProvider> Candidates()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
            yield return new WindowsOcr();
        if (OperatingSystem.IsMacOS())
            yield return new VisionOcrProvider();
        yield return new TesseractOcrProvider();
    }
}

/// <summary>Apple Vision (AppleVision) behind <see cref="IOcrProvider"/>.</summary>
[SupportedOSPlatform("macos")]
internal sealed class VisionOcrProvider : IOcrProvider
{
    private readonly AppleVision _vision = new();

    public string Id => "vision";

    public bool IsAvailable => _vision.IsAvailable;

    public Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct) => Task.Run(() =>
    {
        var info = new MagickImageInfo(imagePath);
        double width = info.Width, height = info.Height;
        var lines = _vision.Recognize(imagePath, [], ct);
        return OcrLineConversion.ToPage(lines, width, height);
    }, ct);
}

/// <summary>Turns the recognizers' own lines (parts of the picture from its bottom-left) into pixel boxes.</summary>
internal static class OcrLineConversion
{
    public static RecognizedPage ToPage(IReadOnlyList<OcrLine> lines, double width, double height) =>
        new(width, height, [.. lines.Select(line => new TextLine([.. line.Words.Select(word => new TextWord(word.Text,
            new TextBox(word.Left * width, (1 - line.Bottom - line.Height) * height, word.Width * width, line.Height * height)))]))]);
}

/// <summary>
/// Tesseract's word boxes (its <c>tsv</c> output), in the languages already installed for it: English when it is,
/// else the first one there is. Never downloads one.
/// </summary>
internal sealed class TesseractOcrProvider : IOcrProvider
{
    public string Id => "tesseract";

    public bool IsAvailable => TesseractConverter.Locate() is not null && Language() is not null;

    private static string? Language() =>
        DataFile("eng") is not null ? "eng" : OcrLanguages.All.Select(l => l.Code).FirstOrDefault(c => DataFile(c) is not null);

    /// <summary>
    /// A language's data file when it is on disk. Looked for directly, not through OcrLanguages.FileOf, whose check of
    /// the download goes through the engine installer and its HTTP client: nothing on this path may touch one.
    /// </summary>
    private static string? DataFile(string code) =>
        Path.Combine(OcrLanguages.Root, code, code + ".traineddata") is var path && File.Exists(path) ? path : null;

    public async Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct)
    {
        var tesseract = TesseractConverter.Locate() ?? throw new InvalidOperationException("Tesseract is not installed.");
        var code = Language() ?? throw new InvalidOperationException("No Tesseract language is installed.");
        var scratch = Path.Combine(WorkFolders.Root, "clean-ocr-" + Guid.NewGuid().ToString("N")[..8]);
        var tessdata = Path.Combine(scratch, "tessdata");
        Directory.CreateDirectory(tessdata);
        try
        {
            File.Copy(DataFile(code)!, Path.Combine(tessdata, code + ".traineddata"));
            var info = new MagickImageInfo(imagePath);
            // A plain name in the scratch folder: Tesseract on Windows may not open a path in the user's language.
            var picture = "picture" + Path.GetExtension(imagePath).ToLowerInvariant();
            File.Copy(imagePath, Path.Combine(scratch, picture));
            var result = await TesseractConverter.RunTesseractAsync(tesseract, scratch,
                [picture, "page", "--tessdata-dir", "tessdata", "-l", code, "tsv"], ct);
            var tsv = Path.Combine(scratch, "page.tsv");
            if (result.ExitCode != 0 || !File.Exists(tsv))
                throw new InvalidOperationException($"Tesseract failed (exit {result.ExitCode}). {result.StandardError.Trim()}");
            return ParseTsv(await File.ReadAllTextAsync(tsv, ct), info.Width, info.Height);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Tesseract's TSV: level, page, block, paragraph, line, word, left, top, width, height, confidence, text; level 5
    /// rows are words, grouped into lines by block, paragraph and line.
    /// </summary>
    internal static RecognizedPage ParseTsv(string tsv, double width, double height)
    {
        var lines = new List<TextLine>();
        List<TextWord>? current = null;
        (int, int, int) key = (-1, -1, -1);
        foreach (var row in tsv.Split('\n').Skip(1))
        {
            var f = row.TrimEnd('\r').Split('\t');
            if (f.Length < 12 || f[0] != "5" || string.IsNullOrWhiteSpace(f[11]))
                continue;
            int N(int i) => int.Parse(f[i], CultureInfo.InvariantCulture);
            var lineKey = (N(2), N(3), N(4));
            if (current is null || lineKey != key)
            {
                if (current is { Count: > 0 })
                    lines.Add(new TextLine(current));
                current = [];
                key = lineKey;
            }
            current.Add(new TextWord(f[11], new TextBox(N(6), N(7), N(8), N(9))));
        }
        if (current is { Count: > 0 })
            lines.Add(new TextLine(current));
        return new RecognizedPage(width, height, lines);
    }
}
