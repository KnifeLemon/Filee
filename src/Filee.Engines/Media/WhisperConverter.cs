// Transcribes speech in video and audio using OpenAI Whisper (whisper.cpp) into SRT subtitles, or into plain text
// (the spoken lines of that SRT, without times, #1274).

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Engines.Media;

/// <summary>
/// Speech transcription engine powered by OpenAI Whisper.
/// Transcribes speech in video and audio files into SRT subtitles.
/// </summary>
public sealed partial class WhisperConverter : IConverter
{
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(5);

    private readonly ILogger _logger;

    public WhisperConverter(ILogger<WhisperConverter>? logger = null)
    {
        _logger = logger ?? NullLogger<WhisperConverter>.Instance;
    }

    public string Id => "whisper";
    public string DisplayName => "Whisper";
    public int MaxParallelism => 1;

    public IReadOnlyList<ConversionEdge> Edges { get; } = BuildEdges();

    private static IReadOnlyList<ConversionEdge> BuildEdges()
    {
        // Local HLS playlists (.m3u8) open to ts or mp4 through HlsPlaylistConverter first.
        var videos = FormatRegistry.Known.Where(f => f.Category == FormatCategory.Video && f.Id is not (DvdVideoIso.IfoFormat or "m3u8")).Select(f => f.Id).ToList();
        var audios = FormatRegistry.Known.Where(f => f.IsSound).Select(f => f.Id).ToList();
        return
        [
            // Video -> SRT transcription directly
            .. videos.Select(v => new ConversionEdge(v, "srt", Cost: 10, Caption: true)),
            // Audio -> SRT transcription directly
            .. audios.Select(a => new ConversionEdge(a, "srt", Cost: 10, Caption: true)),
            // The same as plain text, without times
            .. videos.Concat(audios).Select(m => new ConversionEdge(m, "txt", Cost: 10, Caption: true)),
        ];
    }

    public EngineStatus GetStatus()
    {
        var (cli, model) = LocateTools();
        if (cli is null || model is null)
            return EngineStatus.Unavailable("engine.reason.not_installed");

        var modelName = Path.GetFileNameWithoutExtension(model);
        return EngineStatus.Available(cli, $"Whisper ({modelName})");
    }

    public static (string? Cli, string? Model) LocateTools()
    {
        var cli = LocateCli();
        var model = LocateModel(cli);
        return (cli, model);
    }

    internal static string? LocateCli()
    {
        // 1. User's own copy from Settings -> Engines
        if (EngineEnvironment.OwnProgram("whisper", "whisper-cli.exe") is { } own && File.Exists(own))
            return own;

        // 2. Filee bundled or downloaded engine folder
        if (EngineEnvironment.BundledProgram("whisper", "whisper-cli.exe") is { } bundled && File.Exists(bundled))
            return bundled;

        // 3. System / PATH
        if (EngineEnvironment.SystemProgram("whisper", "whisper-cli.exe") is { } system && File.Exists(system))
            return system;

        return null;
    }

    internal static string? LocateModel(string? cliPath = null)
    {
        var searchDirs = new List<string>();

        // 1. Downloaded / bundled whisper-model folder
        if (EngineEnvironment.FindBundled("whisper-model") is { } wmDir && Directory.Exists(wmDir))
            searchDirs.Add(wmDir);

        // 2. Downloaded / bundled whisper folder
        if (EngineEnvironment.FindBundled("whisper") is { } wDir && Directory.Exists(wDir))
            searchDirs.Add(wDir);

        // 3. User's own copy folder
        if (EngineEnvironment.OwnCopyFolder("whisper") is { } own && Directory.Exists(own))
            searchDirs.Add(own);

        // 4. Folder containing the cli executable if located
        if (!string.IsNullOrEmpty(cliPath) && Path.GetDirectoryName(cliPath) is { } cliDir && Directory.Exists(cliDir))
            searchDirs.Add(cliDir);

        return PickModel(searchDirs);
    }

    /// <summary>
    /// The model to transcribe with among the <c>*.bin</c> files in <paramref name="dirs"/>: the largest one, since a
    /// bigger Whisper model hears more (tiny &lt; base &lt; small &lt; medium &lt; large) and Filee itself only downloads
    /// <c>ggml-base.bin</c>. A user who adds <c>ggml-small.bin</c> or <c>ggml-medium.bin</c> next to it, or keeps one in
    /// their own copy's folder, gets that model. English-only models (<c>*.en.bin</c>) come after multilingual ones, so
    /// speech in other languages isn't forced through them.
    /// </summary>
    internal static string? PickModel(IEnumerable<string> dirs) =>
        dirs.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .SelectMany(dir => new DirectoryInfo(dir).GetFiles("*.bin"))
            .OrderBy(file => file.Name.EndsWith(".en.bin", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(file => file.Length)
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.FullName)
            .FirstOrDefault();

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (step.To is not ("srt" or "txt"))
            throw new InvalidOperationException($"Whisper converter only produces SRT subtitles or plain text (requested '{step.To}').");

        var (whisperCli, modelPath) = LocateTools();
        if (whisperCli is null || modelPath is null)
            throw new InvalidOperationException("Whisper engine or model was not found. Please download Whisper in Settings \u2192 Engines.");

        var ffmpegTools = FfmpegConverter.Locate();
        if (ffmpegTools is null || !File.Exists(ffmpegTools.Value.Ffmpeg))
            throw new InvalidOperationException("FFmpeg was not found. Please install FFmpeg from Settings \u2192 Engines.");

        var ffmpeg = ffmpegTools.Value.Ffmpeg;

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(0.02);

        // 1. Extract 16kHz mono WAV for Whisper inference (works for both video and audio files)
        var audioWav = Path.Combine(step.WorkDirectory, $"whisper_audio_{Guid.NewGuid():N}.wav");
        var extractArgs = new[]
        {
            "-hide_banner", "-nostdin", "-nostats", "-v", "error", "-y",
            "-i", MediaInput.For(step.InputPath, step.From, step.WorkDirectory, step.Notice),
            "-vn", "-ar", "16000", "-ac", "1",
            "-progress", "pipe:1",
            audioWav
        };

        var extractResult = await FfmpegRunner.RunAsync(ffmpeg, extractArgs, null, cancellationToken, StallTimeout);
        if (extractResult.ExitCode != 0 || !File.Exists(audioWav))
            throw new InvalidOperationException($"FFmpeg failed to extract audio: {extractResult.StandardError}");

        progress?.Report(0.10);
        cancellationToken.ThrowIfCancellationRequested();

        // 2. Run Whisper CLI transcription (auto-detect language or preset's SpokenLanguage, srt output)
        var outPrefix = Path.Combine(step.WorkDirectory, $"whisper_out_{Guid.NewGuid():N}");
        var lang = string.IsNullOrWhiteSpace(step.Preset?.Media?.SpokenLanguage)
            ? "auto"
            : step.Preset.Media.SpokenLanguage.Trim();

        var threads = Math.Clamp(Environment.ProcessorCount, 1, 8).ToString(CultureInfo.InvariantCulture);
        var whisperArgs = BuildArguments(modelPath, audioWav, outPrefix, lang, threads, EngineEnvironment.WhisperExtraArguments, _logger);

        var whisperResult = await ProcessRunner.RunAsync(
            whisperCli,
            whisperArgs,
            Timeout.InfiniteTimeSpan,
            cancellationToken,
            onOutput: line => ReportWhisperProgress(line, progress),
            stallTimeout: StallTimeout);

        var srtPath = outPrefix + ".srt";

        if (!File.Exists(srtPath) || whisperResult.ExitCode != 0)
            throw new InvalidOperationException($"Whisper failed to transcribe audio (exit code {whisperResult.ExitCode}): {whisperResult.StandardError}");

        cancellationToken.ThrowIfCancellationRequested();

        // 3. Produce SRT or TXT output
        var output = step.Output.Allocate(step.To);
        if (output is null)
            return [];

        if (step.To == "txt")
        {
            await File.WriteAllBytesAsync(output, Transcript(await File.ReadAllBytesAsync(srtPath, cancellationToken)), cancellationToken);
        }
        else
        {
            var srtContent = await File.ReadAllTextAsync(srtPath, cancellationToken);
            await File.WriteAllTextAsync(output, srtContent, Encoding.UTF8, cancellationToken);
        }
        progress?.Report(1.0);
        return [output];
    }

    // Flags the user's extra arguments can't change: Filee reads the SRT it names, from the model and audio it chose.
    private static readonly HashSet<string> ValueFlags = new(StringComparer.Ordinal) { "-m", "--model", "-f", "--file", "-of", "--output-file" };

    private static readonly HashSet<string> OutputFlags = new(StringComparer.Ordinal)
    {
        "-otxt", "--output-txt", "-ovtt", "--output-vtt", "-osrt", "--output-srt", "-olrc", "--output-lrc",
        "-owts", "--output-words", "-ocsv", "--output-csv", "-oj", "--output-json", "-ojf", "--output-json-full",
    };

    /// <summary>Filee's own whisper-cli arguments, then the user's (Settings → Engines) without the ones Filee depends on.</summary>
    internal static List<string> BuildArguments(string modelPath, string audioWav, string outPrefix, string lang, string threads,
        string? extraArguments, ILogger? logger = null)
    {
        List<string> args =
        [
            "-m", modelPath,
            "-f", audioWav,
            "-osrt",
            "-of", outPrefix,
            "-l", lang,
            "-t", threads,
            "-sow",
            "-pp"
        ];
        args.AddRange(KeepUserArguments(SplitArguments(extraArguments), logger));
        return args;
    }

    /// <summary>
    /// Drops the flags Filee sets itself (and the value after <c>-m</c>, <c>-f</c>, <c>-of</c>) and words that belong to no
    /// flag, with a warning.
    /// </summary>
    internal static List<string> KeepUserArguments(IReadOnlyList<string> arguments, ILogger? logger = null)
    {
        var kept = new List<string>();
        var valueMayFollow = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var isFlag = argument.StartsWith('-');
            // Neither a flag nor a flag's value: whisper-cli would take it as one more sound file ("-" as its standard input)
            // and write that file's subtitles next to it.
            if (argument == "-" || !isFlag && !valueMayFollow)
            {
                logger?.LogWarning("Ignoring the extra Whisper argument {Argument}: it belongs to no flag. A path with spaces needs quotes.", argument);
                valueMayFollow = false;
                continue;
            }
            valueMayFollow = isFlag;
            var takesValue = ValueFlags.Contains(argument);
            if (!takesValue && !OutputFlags.Contains(argument))
            {
                kept.Add(argument);
                continue;
            }
            logger?.LogWarning("Ignoring the extra Whisper argument {Flag}: Filee sets it itself.", argument);
            valueMayFollow = false;
            if (takesValue)
                i++;
        }
        return kept;
    }

    /// <summary>
    /// Splits a command line like a shell: spaces separate, double quotes group (and are removed), a backslash is
    /// literal so Windows paths survive. A quote that is never closed takes the rest as one argument.
    /// </summary>
    internal static List<string> SplitArguments(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;
        var current = new StringBuilder();
        var started = false;
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (started)
                    result.Add(current.ToString());
                current.Clear();
                started = false;
            }
            else
            {
                current.Append(c);
                started = true;
            }
        }
        if (started)
            result.Add(current.ToString());
        return result;
    }

    /// <summary>
    /// The spoken text of Whisper's SRT: one line per cue, without its number and times, a line repeated from the
    /// cue before left out (Whisper repeats a line over several segments on long pauses). Silence gives an SRT
    /// without cues, and an empty text like it. Read here, not by the subtitle engine Juanvert no longer has
    /// (Kelompok 6b); whisper-cli writes UTF-8, and its cues carry no markup worth keeping.
    /// </summary>
    internal static byte[] Transcript(byte[] srt)
    {
        var text = new StringBuilder();
        string? previous = null;
        var cue = new List<string>();
        void Flush()
        {
            var line = string.Join(" ", cue);
            cue.Clear();
            if (line.Length == 0 || line == previous)
                return;
            text.Append(line).Append("\r\n");
            previous = line;
        }

        var inCue = false;
        foreach (var raw in Encoding.UTF8.GetString(srt).TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                Flush();
                inCue = false;
            }
            else if (line.Contains(" --> ", StringComparison.Ordinal))
            {
                Flush();
                inCue = true;
            }
            else if (inCue)
                cue.Add(Regex.Replace(line, "<[^>]+>", "").Trim());
            // Outside a cue only its number stands, and that is not spoken text.
        }
        Flush();
        // UTF-8 with BOM, as Filee's other TXT writers do; no cues, no file content at all.
        return text.Length == 0 ? [] : [.. Encoding.UTF8.GetPreamble(), .. new UTF8Encoding(false).GetBytes(text.ToString())];
    }

    private static void ReportWhisperProgress(string line, IProgress<double>? progress)
    {
        if (progress is not null && ProgressPercent().Match(line) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var percent))
        {
            progress.Report(0.10 + (Math.Clamp(percent, 0, 100) / 100.0 * 0.88));
        }
    }

    [GeneratedRegex(@"progress\s*=\s*(\d{1,3})%")]
    private static partial Regex ProgressPercent();
}
