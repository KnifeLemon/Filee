// Blu-ray picture subtitles (.sup) → SRT or plain text via OCR (Tesseract or Apple Vision).

using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Pdf;
using Filee.Engines.Subtitles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Filee.Engines.Ocr;

/// <summary>Converts PGS picture subtitles to text subtitles by preparing each bitmap and running an OCR backend.</summary>
internal static partial class SubtitleOcr
{
    /// <summary>White border added around each subtitle bitmap before OCR so edge glyphs are not clipped.</summary>
    internal const int Padding = 16;

    /// <summary>Bitmaps shorter than this (in pixels) are doubled before OCR so small subtitle glyphs read accurately.</summary>
    internal const int SmallHeightThreshold = 100;

    /// <summary>Images grouped per Tesseract invocation to avoid process startup overhead per caption.</summary>
    private const int BatchSize = 20;

    /// <summary>
    /// Converts a <c>.sup</c> file into <see cref="ConversionStep.To"/> (<c>srt</c> or <c>txt</c>) using
    /// <paramref name="recognize"/> to read the prepared PNGs (relative names in the scratch folder).
    /// </summary>
    public static async Task<IReadOnlyList<string>> ConvertSupAsync(
        ConversionStep step,
        Func<string, IReadOnlyList<string>, Action<int>, CancellationToken, Task<IReadOnlyList<string>>> recognize,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;
        var scratch = Path.Combine(step.WorkDirectory, "sup-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);

        string? output = null;
        var imageNames = new List<string>();
        var captionSlices = new List<(TimeSpan Start, TimeSpan End, int StartIndex, int Count)>();

        // Stream captions one at a time so each caption's RGBA buffers are written to PNG and dropped immediately.
        using (var stream = File.OpenRead(step.InputPath))
        {
            var totalBytes = stream.CanSeek ? stream.Length : 0;
            foreach (var caption in PgsReader.Read(stream, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                output ??= step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension);
                if (output is null)
                    return [];

                var ordered = caption.Objects.OrderBy(o => o.Y).ThenBy(o => o.X).ToList();
                var startIndex = imageNames.Count;
                foreach (var obj in ordered)
                {
                    var name = $"c{imageNames.Count:D6}.png";
                    WritePreparedPng(obj, Path.Combine(scratch, name));
                    imageNames.Add(name);
                }
                captionSlices.Add((caption.Start, caption.End, startIndex, ordered.Count));
                if (totalBytes > 0)
                    progress?.Report(0.05 * stream.Position / totalBytes);
            }
        }
        progress?.Report(0.05);

        if (output is null || imageNames.Count == 0)
            throw new ConversionRefusedException("error.sup_no_captions");

        var recognized = await recognize(scratch, imageNames, done =>
            progress?.Report(0.05 + 0.9 * done / imageNames.Count), cancellationToken);

        var document = new SubtitleDocument();
        var dropped = 0;
        foreach (var (start, end, startIndex, count) in captionSlices)
        {
            var parts = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                var cleaned = CleanText(recognized[startIndex + i]);
                if (cleaned.Length > 0)
                    parts.Add(cleaned);
            }
            if (parts.Count == 0)
            {
                dropped++;
                continue;
            }
            document.Add(start, end, string.Join('\n', parts));
        }

        if (dropped > 0)
            log.LogInformation("Dropped {Dropped} empty PGS caption(s) after OCR of {File}", dropped, Path.GetFileName(step.InputPath));

        document.Finish();
        if (document.Cues.Count == 0)
            throw new ConversionRefusedException("error.sup_no_captions");

        var data = SubtitleWriter.Write(document, step.To);
        WriteAtomically(output, data, cancellationToken);
        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// Converts a PGS bitmap into dark text on a white canvas, padded by <see cref="Padding"/> px on every side and
    /// doubled in size when shorter than <see cref="SmallHeightThreshold"/> px.
    /// </summary>
    internal static SKBitmap PrepareBitmap(PgsBitmap bitmap)
    {
        var paddedWidth = bitmap.Width + Padding * 2;
        var paddedHeight = bitmap.Height + Padding * 2;
        var rgba = new byte[paddedWidth * paddedHeight * 4];
        rgba.AsSpan().Fill(255); // opaque white background and padding

        var src = bitmap.Rgba;
        for (var y = 0; y < bitmap.Height; y++)
        {
            var srcRow = y * bitmap.Width * 4;
            var dstRow = (y + Padding) * paddedWidth * 4 + Padding * 4;
            for (var x = 0; x < bitmap.Width; x++)
            {
                var s = srcRow + x * 4;
                var r = src[s];
                var g = src[s + 1];
                var b = src[s + 2];
                var a = src[s + 3];
                var luma = (299 * r + 587 * g + 114 * b + 500) / 1000;
                var v = (byte)Math.Clamp(255 - luma * a / 255, 0, 255);
                var d = dstRow + x * 4;
                rgba[d] = v;
                rgba[d + 1] = v;
                rgba[d + 2] = v;
                rgba[d + 3] = 255;
            }
        }

        var padded = new SKBitmap(new SKImageInfo(paddedWidth, paddedHeight, SKColorType.Rgba8888, SKAlphaType.Opaque));
        Marshal.Copy(rgba, 0, padded.GetPixels(), rgba.Length);

        if (bitmap.Height >= SmallHeightThreshold)
            return padded;

        using (padded)
        {
            var target = new SKImageInfo(paddedWidth * 2, paddedHeight * 2, SKColorType.Rgba8888, SKAlphaType.Opaque);
            return padded.Resize(target, new SKSamplingOptions(SKCubicResampler.CatmullRom))
                   ?? throw new InvalidOperationException("Failed to upscale subtitle bitmap for OCR.");
        }
    }

    /// <summary>Prepares <paramref name="bitmap"/> for OCR and encodes it as PNG at <paramref name="path"/>.</summary>
    internal static void WritePreparedPng(PgsBitmap bitmap, string path)
    {
        using var prepared = PrepareBitmap(bitmap);
        using var file = File.Create(path);
        prepared.Encode(file, SKEncodedImageFormat.Png, 100);
    }

    /// <summary>
    /// Runs Tesseract in parallel batches via list files (<c>tesseract batch.txt stdout … --psm 6</c>), falling back to
    /// one image per call when a batch's form-feed page count does not match.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> RecognizeWithTesseractAsync(
        string executable,
        string scratch,
        string languages,
        IReadOnlyList<string> imageNames,
        Action<int> onDone,
        CancellationToken cancellationToken)
    {
        var results = new string[imageNames.Count];
        var batches = new List<(int Offset, List<string> Names)>();
        for (var i = 0; i < imageNames.Count; i += BatchSize)
        {
            var count = Math.Min(BatchSize, imageNames.Count - i);
            batches.Add((i, [.. imageNames.Skip(i).Take(count)]));
        }

        using var gate = new SemaphoreSlim(TesseractConverter.Runs);
        var tasks = new List<Task>(batches.Count);
        var done = 0;
        try
        {
            for (var b = 0; b < batches.Count; b++)
            {
                await gate.WaitAsync(cancellationToken);
                if (tasks.Any(t => t.IsFaulted))
                {
                    gate.Release();
                    break;
                }
                var batchIndex = b;
                var (offset, names) = batches[b];
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var texts = await RunBatchAsync(executable, scratch, languages, batchIndex, names, cancellationToken);
                        for (var i = 0; i < names.Count; i++)
                        {
                            results[offset + i] = texts[i];
                            TryDelete(Path.Combine(scratch, names[i]));
                        }
                        onDone(Interlocked.Add(ref done, names.Count));
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, cancellationToken));
            }
        }
        finally
        {
            await Task.WhenAll(tasks).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        await Task.WhenAll(tasks);
        return results;
    }

    private static async Task<string[]> RunBatchAsync(
        string executable,
        string scratch,
        string languages,
        int batchIndex,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken)
    {
        if (names.Count == 1)
            return [await RunSingleAsync(executable, scratch, languages, names[0], cancellationToken)];

        var listName = $"batch_{batchIndex}.txt";
        var listPath = Path.Combine(scratch, listName);
        await File.WriteAllTextAsync(listPath, string.Join('\n', names) + "\n", new UTF8Encoding(false), cancellationToken);
        try
        {
            var result = await TesseractConverter.RunTesseractAsync(executable, scratch,
                [listName, "stdout", "--tessdata-dir", "tessdata", "-l", languages, "--psm", "6"], cancellationToken);
            if (result.ExitCode == 0 && TrySplitPages(result.StandardOutput, names.Count) is { } pages)
                return pages;
        }
        finally
        {
            TryDelete(listPath);
        }

        // Batch output didn't split cleanly into the expected page count: fall back to one image per call.
        var fallback = new string[names.Count];
        for (var i = 0; i < names.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fallback[i] = await RunSingleAsync(executable, scratch, languages, names[i], cancellationToken);
        }
        return fallback;
    }

    private static async Task<string> RunSingleAsync(
        string executable,
        string scratch,
        string languages,
        string imageName,
        CancellationToken cancellationToken)
    {
        var result = await TesseractConverter.RunTesseractAsync(executable, scratch,
            [imageName, "stdout", "--tessdata-dir", "tessdata", "-l", languages, "--psm", "6"], cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Tesseract failed (exit {result.ExitCode}). {result.StandardError.Trim()}");
        return result.StandardOutput;
    }

    /// <summary>Splits form-feed separated Tesseract batch output into exactly <paramref name="expected"/> pages, or null.</summary>
    internal static string[]? TrySplitPages(string output, int expected)
    {
        var parts = output.Split('\f');
        // Tesseract appends a trailing form feed after the final page in list-file mode.
        if (parts.Length == expected + 1 && string.IsNullOrWhiteSpace(parts[^1]))
            return parts[..expected];
        return parts.Length == expected ? parts : null;
    }

    /// <summary>Normalizes OCR output: trims lines, drops empty ones, collapses spaces and removes CJK inter-character spaces.</summary>
    internal static string CleanText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\f', '\n').Split('\n');
        var cleaned = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var collapsed = MultipleSpaces().Replace(line.Trim(), " ");
            if (collapsed.Length == 0)
                continue;
            cleaned.Add(RemoveCjkSpaces(collapsed));
        }
        return string.Join('\n', cleaned);
    }

    /// <summary>Removes single spaces between adjacent Chinese / Japanese characters (issue #691); Korean keeps spaces.</summary>
    internal static string RemoveCjkSpaces(string line)
    {
        if (!line.Contains(' ', StringComparison.Ordinal))
            return line;
        var sb = new StringBuilder(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == ' ' && sb.Length > 0 && i + 1 < line.Length
                && PdfDocumentReader.IsCjk(sb[^1]) && PdfDocumentReader.IsCjk(line[i + 1]))
                continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void WriteAtomically(string output, byte[] data, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, data);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        if (!File.Exists(path))
            return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex MultipleSpaces();
}
