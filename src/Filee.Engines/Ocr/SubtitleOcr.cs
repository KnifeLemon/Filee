// Picture subtitles → SRT or plain text via OCR (Tesseract or Apple Vision): Blu-ray ones (.sup, PgsReader), the
// tracks of a DVD title (.iso, DvdSubtitles and DvdSubtitleReader), those of a DVD rip (.idx with its .sub,
// VobSubReader) and a video's picture track (VideoSubtitleOcr). Each caption's pictures are read as dark text on white,
// and the text keeps the caption's times.

using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Media;
using Filee.Engines.Pdf;
using Filee.Engines.Subtitles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Filee.Engines.Ocr;

/// <summary>
/// Reads the prepared PNGs (relative names in the scratch folder) and returns their text in the same order, reporting
/// how many are done.
/// </summary>
internal delegate Task<IReadOnlyList<string>> Recognizer(string scratch, IReadOnlyList<string> imageNames, Action<int> onDone,
    CancellationToken cancellationToken);

/// <summary>Converts picture subtitles to text subtitles by preparing each bitmap and running an OCR backend.</summary>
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
        Recognizer recognize,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        using var stream = File.OpenRead(step.InputPath);
        var totalBytes = stream.CanSeek ? stream.Length : 0;
        return await ConvertCaptionsAsync(step, PgsReader.Read(stream, cancellationToken),
                   totalBytes > 0 ? () => (double)stream.Position / totalBytes : null, null, recognize, progress, cancellationToken, logger)
               ?? throw new ConversionRefusedException("error.sup_no_captions");
    }

    /// <summary>
    /// Converts the subtitles of a DVD title (a disc image, <c>.iso</c>, or a DVD folder's <c>.ifo</c>) into <see cref="ConversionStep.To"/>: each track chosen
    /// (DvdSubtitles.Chosen) becomes its own file, read in the track's language when <paramref name="recognizerFor"/>
    /// knows it. A track whose pictures hold no text is left out; refused when none is left.
    /// </summary>
    /// <param name="recognizerFor">The recognizer for a track, from its language as the disc gives it (<c>fre</c>).</param>
    public static async Task<IReadOnlyList<string>> ConvertDvdAsync(
        ConversionStep step,
        Func<string?, CancellationToken, Task<Recognizer>> recognizerFor,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var (ffmpeg, ffprobe) = FfmpegConverter.Locate() ?? throw new InvalidOperationException("FFmpeg was not found.");
        await FfmpegConverter.RequireDemuxerAsync(ffmpeg, step.From);
        var input = MediaInput.For(step.InputPath, step.From, step.WorkDirectory, step.Notice, step.Preset.Media.Dvd?.Title);
        var (tracks, length) = await DvdSubtitles.ProbeAsync(ffprobe, input, cancellationToken);
        var chosen = DvdSubtitles.Chosen(tracks, step.Preset.Media.Dvd, OcrLanguages.Parse(step.Preset.Pdf.OcrLanguage).Select(l => l.Code));
        if (chosen.Count == 0)
            throw new ConversionRefusedException("error.dvd_no_subtitles");

        // Copying the tracks reads the whole title: a fifth of the bar; reading the pictures the rest, track by track.
        const double copied = 0.2;
        var scratch = Path.Combine(step.WorkDirectory, "dvdsub-" + Guid.NewGuid().ToString("N")[..8]);
        var files = await DvdSubtitles.ExtractAsync(ffmpeg, input, chosen, scratch, length, Scaled(progress, 0, copied), cancellationToken);
        return await ConvertTracksAsync(step, chosen, async i =>
        {
            var data = await File.ReadAllBytesAsync(files[i], cancellationToken);
            TryDelete(files[i]);
            return DvdSubtitleReader.Read(data, chosen[i].Palette, cancellationToken);
        }, recognizerFor, Scaled(progress, copied, 1), cancellationToken, logger) ?? throw new ConversionRefusedException("error.dvd_no_subtitles");
    }

    /// <summary>
    /// Converts VobSub subtitles (an <c>.idx</c>, with the pictures in the <c>.sub</c> of its name next to it) into
    /// <see cref="ConversionStep.To"/>: the languages in the preset's OCR languages, or the first one, each into its own
    /// file as for a DVD title.
    /// </summary>
    /// <param name="recognizerFor">The recognizer for a language, as the index gives it (<c>fr</c>).</param>
    public static async Task<IReadOnlyList<string>> ConvertVobSubAsync(
        ConversionStep step,
        Func<string?, CancellationToken, Task<Recognizer>> recognizerFor,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var languages = new FileInfo(step.InputPath).Length > VobSubReader.MaxIndexBytes ? []
            : VobSubReader.ReadIndex(await File.ReadAllTextAsync(step.InputPath, cancellationToken));
        if (languages.Count == 0)
            throw new ConversionRefusedException("error.idx_no_captions");
        if (CompanionFiles.Of(step.InputPath) is not [var sub, ..])
            throw new ConversionRefusedException("error.idx_no_sub");
        if (new FileInfo(sub).Length > VobSubReader.MaxPictureBytes)
            throw new ConversionRefusedException("error.idx_no_captions");

        var pictures = await File.ReadAllBytesAsync(sub, cancellationToken);
        var chosen = DvdSubtitles.Chosen([.. languages.Select(l => l.Track)], null, OcrLanguages.Parse(step.Preset.Pdf.OcrLanguage).Select(l => l.Code));
        return await ConvertTracksAsync(step, chosen,
            i => Task.FromResult(VobSubReader.Read(pictures, languages.Single(l => l.Track == chosen[i]), cancellationToken)),
            recognizerFor, progress, cancellationToken, logger) ?? throw new ConversionRefusedException("error.idx_no_captions");
    }

    /// <summary>
    /// Reads each of <paramref name="tracks"/> in its own language into its own file (DvdSubtitles.Suffixes). Returns the
    /// files written, a track whose pictures hold no text left out; null when that is every track.
    /// </summary>
    /// <param name="captions">The captions of the track at an index of <paramref name="tracks"/>.</param>
    private static async Task<IReadOnlyList<string>?> ConvertTracksAsync(
        ConversionStep step,
        IReadOnlyList<DvdSubtitles.Track> tracks,
        Func<int, Task<IEnumerable<PgsCaption>>> captions,
        Func<string?, CancellationToken, Task<Recognizer>> recognizerFor,
        IProgress<double>? progress,
        CancellationToken cancellationToken,
        ILogger? logger)
    {
        var suffixes = DvdSubtitles.Suffixes(tracks);
        var outputs = new List<string>();
        var read = false;
        for (var i = 0; i < tracks.Count; i++)
        {
            var share = 1.0 / tracks.Count;
            var pictures = await captions(i);
            var recognize = await recognizerFor(tracks[i].Language, cancellationToken);
            var written = await ConvertCaptionsAsync(step, pictures, null,
                suffixes[i], recognize, Scaled(progress, i * share, (i + 1) * share), cancellationToken, logger);
            if (written is null)
            {
                (logger ?? NullLogger.Instance).LogInformation("Track {Track} of {File} holds no subtitle text; left out",
                    tracks[i].Index, Path.GetFileName(step.InputPath));
                continue;
            }
            read = true;
            outputs.AddRange(written);
        }
        if (!read)
            return null;
        progress?.Report(1);
        return outputs;
    }

    /// <summary>
    /// Reads <paramref name="captions"/> with <paramref name="recognize"/> and writes them as
    /// <see cref="ConversionStep.To"/>, its name ending with <paramref name="suffix"/>. Returns the file written, none
    /// when the output rule skips it, or null when no caption held any text.
    /// </summary>
    /// <param name="readFraction">How much of the source is read so far, for the first 5 % of the progress; null when unknown.</param>
    internal static async Task<IReadOnlyList<string>?> ConvertCaptionsAsync(
        ConversionStep step,
        IEnumerable<PgsCaption> captions,
        Func<double>? readFraction,
        string? suffix,
        Recognizer recognize,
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

        // Captions come one at a time, so each caption's RGBA buffers are written to PNG and dropped immediately.
        foreach (var caption in captions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output ??= step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension, suffix);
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
            if (readFraction is not null)
                progress?.Report(0.05 * readFraction());
        }
        progress?.Report(0.05);

        if (output is null || imageNames.Count == 0)
            return null;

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
            log.LogInformation("Dropped {Dropped} empty picture caption(s) after OCR of {File}", dropped, Path.GetFileName(step.InputPath));

        document.Finish();
        if (document.Cues.Count == 0)
            return null;

        var data = SubtitleWriter.Write(document, step.To);
        WriteAtomically(output, data, cancellationToken);
        progress?.Report(1);
        return [output];
    }

    /// <summary><paramref name="progress"/> for a part of the work, from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static IProgress<double>? Scaled(IProgress<double>? progress, double from, double to) =>
        progress is null ? null : new ScaledProgress(progress, from, to);

    private sealed class ScaledProgress(IProgress<double> inner, double from, double to) : IProgress<double>
    {
        public void Report(double value) => inner.Report(from + (to - from) * Math.Clamp(value, 0, 1));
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
