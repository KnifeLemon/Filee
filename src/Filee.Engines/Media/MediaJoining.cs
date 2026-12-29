// Several files into one with FFmpeg: video clips or audio files back to back ("Merge videos", "Merge audio"), songs
// played one after another under the videos (#1402), and pictures shown one after the other, with crossfades if the
// preset asks ("Video from images"). Pure apart from the filter graph file of a long graph, like MediaEncoding: the
// command lines are unit tested without FFmpeg. FfmpegConverter runs them.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Engines.Media;

/// <summary>
/// Music under joined videos (<see cref="MediaJoining.PlanMusic"/>): the files in the order they play, each with its
/// audio track number, and how long the videos are. <paramref name="Repeat"/>: the one file (the songs prepared as one,
/// <see cref="MediaJoining.PrepareMusic(IReadOnlyList{ValueTuple{string, MediaInfo}}, string, double)"/>) plays again
/// and again. <paramref name="Cut"/>: the music is still playing when the videos end, so it fades out there.
/// </summary>
internal sealed record JoinMusic(IReadOnlyList<(string Path, int Track)> Files, double Seconds, bool Repeat, bool Cut);

/// <summary>Command lines that join files.</summary>
internal static class MediaJoining
{
    /// <summary>Frames per second of a slideshow: smooth fades, and what every player plays.</summary>
    public const int SlideshowFps = 30;

    /// <summary>
    /// Low constant frame rate for a still picture paired with audio (#2562): tiny P-frames under x264 stillimage,
    /// universal player compatibility, and 0.1 s frame granularity so video length matches any audio duration closely.
    /// </summary>
    public const int PictureAudioFps = 10;

    /// <summary>The rate every clip's sound is brought to before the clips are joined (what video uses most).</summary>
    private const int JoinSampleRate = 48000;

    // ───────────────────────── Videos ─────────────────────────

    /// <summary>A self-contained video-only and audio-only M4S pair, in either selection order.</summary>
    public static ((string Path, MediaInfo Info) Video, (string Path, MediaInfo Info) Audio)? M4sPair(
        IReadOnlyList<(string Path, MediaInfo Info)> clips)
    {
        if (clips.Count != 2 || clips.Any(c => !Path.GetExtension(c.Path).Equals(".m4s", StringComparison.OrdinalIgnoreCase)))
            return null;
        var video = clips.Where(c => c.Info.Video is not null && c.Info.Audio is null).ToList();
        var audio = clips.Where(c => c.Info.Video is null && c.Info.Audio is not null).ToList();
        return video.Count == 1 && audio.Count == 1 ? (video[0], audio[0]) : null;
    }

    /// <summary>Copy the selected streams into MP4 without re-encoding.</summary>
    public static List<string> MuxM4sPair((string Path, MediaInfo Info) video, (string Path, MediaInfo Info) audio, string output)
    {
        List<string> args = [.. MediaEncoding.Common, "-i", video.Path, "-i", audio.Path,
            "-map", "0:V:0", "-map", $"1:a:{audio.Info.Audio!.Ordinal}", "-c", "copy"];
        if (video.Info.Video?.Codec == "hevc")
            args.AddRange(["-tag:v", "hvc1"]);
        args.AddRange(MediaEncoding.MetadataArguments());
        args.AddRange(MediaEncoding.ContainerArguments("mp4"));
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", "mp4", "-progress", "pipe:1", output]);
        return args;
    }

    /// <summary>
    /// True when the clips can be joined without an encode: every one is a video MP4 takes as it is, all with the same
    /// codec setup (parameter sets: the MP4 keeps only the first clip's), picture size, pixel format, frame rate, turn
    /// and pixel shape, and the same kind of sound at the same audio track number (or none at all). The concat
    /// demuxer maps one track number across every clip. Videos from one phone usually are.
    /// </summary>
    public static bool CanCopyVideos(IReadOnlyList<MediaInfo> clips, MediaOptions options)
    {
        if (clips.Count == 0 || clips[0].Video is not { } first)
            return false;
        var sameVideo = clips.All(c => c.Video is { } v && MediaEncoding.CanCopyVideo("mp4", v, options)
            && v.Codec == first.Codec && v.Width == first.Width && v.Height == first.Height && v.PixelFormat == first.PixelFormat
            && v.Rotation == first.Rotation && Math.Abs(v.SampleAspect - first.SampleAspect) < 0.01
            && Math.Abs(v.FrameRate - first.FrameRate) < 0.01 && v.HeaderHash is not null && v.HeaderHash == first.HeaderHash);
        if (!sameVideo)
            return false;
        if (clips[0].Audio is not { } sound)
            return clips.All(c => c.Audio is null);
        return clips.All(c => c.Audio is { } a && MediaEncoding.CanCopyAudio("mp4", a, options)
            && a.Codec == sound.Codec && a.SampleRate == sound.SampleRate && a.Channels == sound.Channels && a.Ordinal == sound.Ordinal);
    }

    private static readonly char[] ForbiddenConcatCharacters = ['\n', '\r', '\0'];

    /// <summary>
    /// True when every path can be written as a single line of an FFmpeg concat manifest. A DVD title can't: the manifest
    /// has no place for its demuxer, so DVD clips are joined as separate inputs.
    /// </summary>
    public static bool CanUseConcatList(IEnumerable<string> paths) =>
        paths.All(IsSafeConcatPath);

    private static bool IsSafeConcatPath(string path)
    {
        if (path.IndexOfAny(ForbiddenConcatCharacters) >= 0 || MediaInput.IsDvdVideo(path))
            return false;
        var resolved = MediaInput.IsUrl(path) ? path : Path.GetFullPath(path);
        return resolved.IndexOfAny(ForbiddenConcatCharacters) < 0;
    }

    /// <summary>The list of the concat demuxer: one <c>file '...'</c> line per clip, quotes escaped.</summary>
    /// <exception cref="ArgumentException">A path contains a line break or null character.</exception>
    public static string ConcatList(IEnumerable<string> paths)
    {
        var lines = new List<string>();
        foreach (var path in paths)
        {
            if (path.IndexOfAny(ForbiddenConcatCharacters) >= 0)
                throw new ArgumentException("Concat manifest paths cannot contain line breaks or null characters.", nameof(paths));
            var resolved = MediaInput.IsUrl(path) ? path : Path.GetFullPath(path);
            if (resolved.IndexOfAny(ForbiddenConcatCharacters) >= 0)
                throw new ArgumentException("Concat manifest paths cannot contain line breaks or null characters.", nameof(paths));
            lines.Add("file '" + resolved.Replace("'", @"'\''", StringComparison.Ordinal) + "'\n");
        }
        return string.Concat(lines);
    }

    /// <summary>
    /// Clips that share codecs and size, copied one after the other into one MP4 (<see cref="CanCopyVideos"/>). With
    /// <paramref name="music"/>, the pictures are still copied; the sound is mixed with the music and encoded.
    /// </summary>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MediaEncoding.MaxInlineGraph"/>).</param>
    public static List<string> CopyVideos(string listFile, string output, MediaInfo first, JoinMusic? music = null,
        MediaOptions? options = null, string workDirectory = "")
    {
        // The clips may be read through the subfile or concat protocols (MediaInput).
        List<string> args = [.. MediaEncoding.Common, "-protocol_whitelist", MediaInput.ListProtocols, "-f", "concat", "-safe", "0",
            "-i", listFile];
        if (music is not null)
        {
            var graph = new List<string>();
            if (first.Audio is { } own)
                graph.Add($"[0:a:{own.Ordinal}]{Resample("stereo")}[va]");
            graph.AddRange(MusicGraph(music, 1, first.Audio is null ? null : "va"));
            args.AddRange(MusicInputs(music));
            args.AddRange(MediaEncoding.GraphArguments(string.Join(';', graph), workDirectory));
            args.AddRange(["-map", "0:V:0", "-map", "[a]", "-c:v", "copy", "-c:a", "aac", "-b:a", Text(AacKbps(options ?? new(), 2)) + "k"]);
        }
        else
        {
            args.AddRange(["-map", "0:V:0"]);
            if (first.Audio is { } sound)
                args.AddRange(["-map", $"0:a:{sound.Ordinal}"]);
            args.AddRange(["-c", "copy"]);
        }
        if (first.Video?.Codec == "hevc")
            args.AddRange(["-tag:v", "hvc1"]);
        args.AddRange(MediaEncoding.MetadataArguments());
        args.AddRange(MediaEncoding.ContainerArguments("mp4"));
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", "mp4", "-progress", "pipe:1", output]);
        return args;
    }

    /// <summary>
    /// The frame every clip is fitted into: the first clip's picture as it is shown (turned, square pixels), even, and
    /// no taller than <see cref="MediaOptions.MaxHeight"/>.
    /// </summary>
    internal static (int Width, int Height) JoinFrame(VideoStreamInfo first, int maxHeight)
    {
        var height = (double)Math.Max(2, first.DisplayHeight);
        if (maxHeight > 0)
            height = Math.Min(height, Math.Max(16, maxHeight));
        return (MediaEncoding.Even(height * first.DisplayAspect), MediaEncoding.Even(height));
    }

    /// <summary>
    /// Clips of any codec and size encoded into one MP4 (H.264, or the preset's codec, and AAC): each is fitted into the
    /// first clip's frame with black bars, at its frame rate. A clip without sound is silent for its length when
    /// others have sound. HDR clips become SDR where <see cref="MediaEncoding.JoinWantsSdr"/> says so.
    /// </summary>
    /// <param name="encoder">The video encoder (<see cref="MediaEncoding.VideoEncoder"/>).</param>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MediaEncoding.MaxInlineGraph"/>).</param>
    /// <param name="music">Songs played under the clips, or null.</param>
    /// <exception cref="InvalidOperationException">A clip has no video, or FFmpeg can't tell how long a silent one is.</exception>
    public static List<string> EncodeVideos(IReadOnlyList<(string Path, MediaInfo Info)> clips, string output, MediaOptions options,
        string encoder, string workDirectory, JoinMusic? music = null)
    {
        var first = clips[0].Info.Video ?? throw new InvalidOperationException($"{Path.GetFileName(clips[0].Path)} has no video stream.");
        var (width, height) = JoinFrame(first, options.MaxHeight);
        var fps = MediaEncoding.NearestRate(first.FrameRate) ?? "30";
        var withSound = clips.Any(c => c.Info.Audio is not null);
        var toSdr = MediaEncoding.JoinWantsSdr(options, clips.Select(c => c.Info.Video)) && clips.Any(c => c.Info.Video is { CanToneMap: true });

        var graph = new List<string>();
        var segments = "";
        for (var i = 0; i < clips.Count; i++)
        {
            var (path, info) = clips[i];
            var video = info.Video ?? throw new InvalidOperationException($"{Path.GetFileName(path)} has no video stream.");
            var convert = toSdr && video.CanToneMap;
            graph.Add($"[{i}:V:0]{(convert ? MediaEncoding.BeforeToSdr(video) : "")}{MediaEncoding.SquarePixels(video)}{Fit(width, height)},fps={fps}," +
                      (convert ? MediaEncoding.ToSdrFilter(video) : "format=yuv420p" + (toSdr && (video.IsHdr || video.DolbyVisionOnly) ? "," + MediaEncoding.CallSdr : "")) + $"[v{i}]");
            segments += $"[v{i}]";
            if (!withSound)
                continue;
            graph.Add(info.Audio is { } sound ? $"[{i}:a:{sound.Ordinal}]{Resample("stereo")}[a{i}]" : $"{Silence(path, info, "stereo")}[a{i}]");
            segments += $"[a{i}]";
        }
        // With music, the clips' own sound is mixed with it into [a].
        var ownSound = music is null ? "[a]" : "[va]";
        graph.Add($"{segments}concat=n={clips.Count}:v=1:a={(withSound ? 1 : 0)}[v]{(withSound ? ownSound : "")}");
        if (music is not null)
            graph.AddRange(MusicGraph(music, clips.Count, withSound ? "va" : null));

        List<string> args = [.. MediaEncoding.Common];
        foreach (var (path, _) in clips)
            args.AddRange(["-i", path]);
        if (music is not null)
            args.AddRange(MusicInputs(music));
        args.AddRange(MediaEncoding.GraphArguments(string.Join(';', graph), workDirectory));
        args.AddRange(["-map", "[v]"]);
        args.AddRange(MediaEncoding.VideoCodecArguments("mp4", encoder, options.Quality,
            toSdr ? MediaEncoding.AsSdr(first) : first, pal: false));
        if (withSound || music is not null)
            args.AddRange(["-map", "[a]", "-c:a", "aac", "-b:a", Text(AacKbps(options, 2)) + "k"]);
        else
            args.Add("-an");
        args.AddRange(MediaEncoding.MetadataArguments());
        args.AddRange(MediaEncoding.ContainerArguments("mp4"));
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", "mp4", "-progress", "pipe:1", output]);
        return args;
    }

    // ───────────────────────── Music under videos ─────────────────────────

    /// <summary>
    /// How the <paramref name="songs"/> play under videos of <paramref name="videoSeconds"/>: one after another, cut
    /// where the videos end. With <paramref name="loop"/>, songs shorter together than the videos (or of a length FFmpeg
    /// can't tell) are first prepared as one file at <paramref name="prepared"/>, which then repeats: the second element
    /// is the command line that prepares it, null when nothing needs preparing.
    /// </summary>
    /// <exception cref="InvalidOperationException">A song has no sound.</exception>
    public static (JoinMusic Music, List<string>? Prepare) PlanMusic(IReadOnlyList<(string Path, MediaInfo Info)> songs,
        double videoSeconds, bool loop, string prepared)
    {
        if (songs.FirstOrDefault(s => s.Info.Audio is null) is { Path: { } silent })
            throw new InvalidOperationException($"{Path.GetFileName(silent)} has no sound.");
        var known = songs.All(s => s.Info.Duration is { TotalSeconds: > 0 });
        var length = songs.Sum(s => s.Info.Duration?.TotalSeconds ?? 0);
        // Songs as long as the videos (to within a frame) play once and are cut at the end, loop or not.
        if (loop && (!known || length < videoSeconds - 0.04))
            return (new JoinMusic([(prepared, 0)], videoSeconds, Repeat: true, Cut: true), PrepareMusic(songs, prepared, videoSeconds));
        return (new JoinMusic([.. songs.Select(s => (s.Path, s.Info.Audio!.Ordinal))], videoSeconds, Repeat: false,
            Cut: !known || length > videoSeconds), null);
    }

    /// <summary>
    /// The songs one after another as one FLAC in the work folder (lossless, and half the size of WAV), no longer than
    /// <paramref name="maxSeconds"/>, for music that repeats: FFmpeg can read one file over and over
    /// (<c>-stream_loop</c>), not a list of them.
    /// </summary>
    public static List<string> PrepareMusic(IReadOnlyList<(string Path, MediaInfo Info)> songs, string output, double maxSeconds) =>
        PrepareMusic([.. songs.Select(s => (s.Path, s.Info.Audio!.Ordinal))], output, (double?)maxSeconds);

    /// <summary>
    /// Joins <paramref name="songs"/> (each with its audio track ordinal) one after another into one 48 kHz stereo FLAC
    /// at <paramref name="output"/>, optionally capped at <paramref name="maxSeconds"/>, so <c>-stream_loop</c> can
    /// repeat the whole list. Shared by Merge videos (#1402) and Cut a clip (#1432).
    /// </summary>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MediaEncoding.MaxInlineGraph"/>).</param>
    public static List<string> PrepareMusic(IReadOnlyList<(string Path, int Track)> songs, string output, double? maxSeconds = null,
        string workDirectory = "")
    {
        var (graph, prefix) = ConcatMusicNodes(songs, 0);
        if (maxSeconds is { } max)
            graph.Add(prefix + $"atrim=duration={Seconds(max)},asetpts=PTS-STARTPTS[a]");
        else
            graph.Add(songs.Count == 1 ? "[m0]anull[a]" : prefix.TrimEnd(',') + "[a]");
        List<string> args = [.. MediaEncoding.Common];
        foreach (var (path, _) in songs)
            args.AddRange(["-i", path]);
        args.AddRange(MediaEncoding.GraphArguments(string.Join(';', graph), workDirectory));
        args.AddRange(["-map", "[a]", "-vn", "-c:a", "flac", "-f", "flac", output]);
        return args;
    }

    /// <summary>
    /// Filter graph nodes that resample each song in <paramref name="files"/> (inputs starting at
    /// <paramref name="firstInput"/>) to 48 kHz stereo, and the chain prefix that concatenates them in order
    /// (<c>[m0]</c> for one song, or <c>[m0][m1]…concat=n=k:v=0:a=1,</c> for several). Shared by Merge videos (#1402)
    /// and Cut a clip (#1432).
    /// </summary>
    internal static (List<string> Nodes, string Prefix) ConcatMusicNodes(IReadOnlyList<(string Path, int Track)> files, int firstInput)
    {
        var nodes = new List<string>(files.Count);
        for (var j = 0; j < files.Count; j++)
            nodes.Add($"[{firstInput + j}:a:{files[j].Track}]{Resample("stereo")}[m{j}]");
        var prefix = files.Count == 1
            ? "[m0]"
            : string.Concat(Enumerable.Range(0, files.Count).Select(j => $"[m{j}]")) + $"concat=n={files.Count}:v=0:a=1,";
        return (nodes, prefix);
    }

    /// <summary>The music's inputs; the prepared file is read again and again when it repeats.</summary>
    private static List<string> MusicInputs(JoinMusic music)
    {
        var inputs = new List<string>();
        foreach (var (path, _) in music.Files)
        {
            if (music.Repeat)
                inputs.AddRange(["-stream_loop", "-1"]);
            inputs.AddRange(["-i", path]);
        }
        return inputs;
    }

    /// <summary>
    /// The music's chains, its files being the inputs from <paramref name="firstInput"/> on: the songs one after
    /// another, no longer than the videos, faded out when the videos end first, and mixed under
    /// <paramref name="sound"/> (the label of the videos' own sound, which keeps its level) into <c>[a]</c>. Under a
    /// sound the music is quieter (<see cref="ClipMusic.DefaultVolume"/>, as "Cut a clip" starts it); with no sound to
    /// go under, it plays as recorded.
    /// </summary>
    private static List<string> MusicGraph(JoinMusic music, int firstInput, string? sound)
    {
        var (graph, prefix) = ConcatMusicNodes(music.Files, firstInput);
        var chain = prefix + $"atrim=duration={Seconds(music.Seconds)},asetpts=PTS-STARTPTS";
        if (sound is not null)
            chain += $",volume={Seconds(ClipMusic.DefaultVolume)}";
        if (music.Cut)
        {
            var fade = Math.Min(ClipMusic.FadeSeconds, music.Seconds / 2);
            chain += $",afade=t=out:st={Seconds(music.Seconds - fade)}:d={Seconds(fade)}";
        }
        if (sound is null)
        {
            graph.Add(chain + "[a]");
            return graph;
        }
        graph.Add(chain + "[m]");
        // longest, not first: a video whose own sound ends before its picture must not cut the
        // music at that point (issue #2095). The music chain is already trimmed to the videos.
        graph.Add($"[{sound}][m]amix=inputs=2:duration=longest:dropout_transition=0:normalize=0[a]");
        return graph;
    }

    // ───────────────────────── Audio ─────────────────────────

    /// <summary>
    /// Audio files (or the sound of videos) decoded and joined into one M4A, sample after sample: no gap and no
    /// encoder padding between them, which copying the clips' AAC would leave. Mono when every clip is mono, else
    /// stereo; AAC at the preset's quality or bitrate, or Apple Lossless when the preset asks for it.
    /// </summary>
    /// <exception cref="InvalidOperationException">A file has no sound and FFmpeg can't tell how long it is.</exception>
    public static List<string> EncodeAudio(IReadOnlyList<(string Path, MediaInfo Info)> clips, string output, MediaOptions options,
        string workDirectory)
    {
        var mono = clips.All(c => c.Info.Audio is { Channels: 1 });
        var layout = mono ? "mono" : "stereo";
        var graph = new List<string>();
        var segments = "";
        for (var i = 0; i < clips.Count; i++)
        {
            var (path, info) = clips[i];
            graph.Add(info.Audio is { } sound ? $"[{i}:a:{sound.Ordinal}]{Resample(layout)}[a{i}]" : $"{Silence(path, info, layout)}[a{i}]");
            segments += $"[a{i}]";
        }
        graph.Add($"{segments}concat=n={clips.Count}:v=0:a=1[a]");

        List<string> args = [.. MediaEncoding.Common];
        foreach (var (path, _) in clips)
            args.AddRange(["-i", path]);
        args.AddRange(MediaEncoding.GraphArguments(string.Join(';', graph), workDirectory));
        args.AddRange(["-map", "[a]", "-vn"]);
        if (MediaCodecs.Effective("m4a", options.AudioCodec) == AudioCodec.Alac)
            args.AddRange(["-c:a", "alac"]);
        else
            args.AddRange(["-c:a", "aac", "-b:a", Text(AacKbps(options, mono ? 1 : 2)) + "k"]);
        args.AddRange(MediaEncoding.MetadataArguments());
        args.AddRange(MediaEncoding.ContainerArguments("m4a"));
        args.AddRange(["-f", "ipod", "-progress", "pipe:1", output]);
        return args;
    }

    /// <summary>The preset's AAC bitrate, else 256 / 192 / 128 kbit/s per stereo pair by quality (half for mono).</summary>
    private static int AacKbps(MediaOptions options, int channels) =>
        options.AudioBitrateKbps > 0
            ? Math.Clamp(options.AudioBitrateKbps, 16, 512)
            : MediaEncoding.Choose(options.Quality, 256, 192, 128) * channels / 2;

    private static string Resample(string layout) =>
        $"aresample={JoinSampleRate},aformat=sample_fmts=fltp:sample_rates={JoinSampleRate}:channel_layouts={layout}";

    /// <summary>Silence as long as a clip without sound, so the sound of the clips after it stays in step.</summary>
    private static string Silence(string path, MediaInfo info, string layout)
    {
        var seconds = info.Duration?.TotalSeconds ?? 0;
        if (seconds <= 0)
            throw new InvalidOperationException($"{Path.GetFileName(path)} has no sound, and FFmpeg can't tell how long it is.");
        return $"aevalsrc=0:c={layout}:s={JoinSampleRate}:d={Seconds(seconds)},{Resample(layout)}";
    }

    // ───────────────────────── Pictures ─────────────────────────

    /// <summary>The frame every slideshow picture is fitted into: 1080p.</summary>
    public const int SlideshowWidth = 1920, SlideshowHeight = 1080;

    /// <summary>How long a slideshow of <paramref name="count"/> pictures plays: the fades overlap the pictures.</summary>
    public static TimeSpan SlideshowDuration(int count, MediaOptions options) => count <= 0
        ? TimeSpan.Zero
        : TimeSpan.FromSeconds(count * options.SlideDuration - (count - 1) * options.FadeDuration);

    /// <summary>
    /// One picture fitted into the slideshow frame (black bars, transparency on black) as a JPEG at FFmpeg's best
    /// quality: the slideshow then holds a small 1080p picture per slide instead of a full-size photo.
    /// </summary>
    public static List<string> PrepareSlide(string picture, string output, int width, int height) =>
    [
        .. MediaEncoding.Common, "-i", picture, "-map", "0:V:0",
        "-vf", $"premultiply=inplace=1,{Fit(width, height, ":flags=lanczos")}",
        "-frames:v", "1", "-update", "1", "-c:v", "mjpeg", "-q:v", "2", "-f", "image2", output,
    ];

    /// <summary>
    /// The prepared slides (<see cref="PrepareSlide"/>) as one MP4: each shown for <see cref="MediaOptions.SlideDuration"/>,
    /// fading into the next over <see cref="MediaOptions.FadeDuration"/> (a cut without crossfades). BT.709 in TV range,
    /// 30 frames per second, no sound.
    /// </summary>
    /// <param name="encoder">The video encoder (<see cref="MediaEncoding.VideoEncoder"/>).</param>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MediaEncoding.MaxInlineGraph"/>).</param>
    public static List<string> Slideshow(IReadOnlyList<string> slides, string output, MediaOptions options, string encoder, string workDirectory)
    {
        var (width, height) = (SlideshowWidth, SlideshowHeight);
        var show = Seconds(options.SlideDuration);
        var fade = options.FadeDuration;
        var graph = new List<string>();
        for (var i = 0; i < slides.Count; i++)
        {
            // One decoded frame per picture, repeated for its time: no picture is read more than once.
            graph.Add($"[{i}:v]scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,setsar=1,fps={SlideshowFps}," +
                      $"tpad=stop_mode=clone:stop_duration={show},trim=duration={show},setpts=PTS-STARTPTS[s{i}]");
        }
        if (slides.Count == 1)
        {
            graph.Add("[s0]null[out]");
        }
        else if (fade > 0)
        {
            // Each fade starts where the previous output ends minus the fade: k × (show − fade).
            var previous = "s0";
            for (var k = 1; k < slides.Count; k++)
            {
                var label = k == slides.Count - 1 ? "out" : $"x{k}";
                graph.Add($"[{previous}][s{k}]xfade=transition=fade:duration={Seconds(fade)}:offset={Seconds(k * (options.SlideDuration - fade))}[{label}]");
                previous = label;
            }
        }
        else
        {
            graph.Add($"{string.Concat(Enumerable.Range(0, slides.Count).Select(i => $"[s{i}]"))}concat=n={slides.Count}:v=1:a=0[out]");
        }

        List<string> args = [.. MediaEncoding.Common];
        foreach (var slide in slides)
            args.AddRange(["-i", slide]);
        args.AddRange(MediaEncoding.GraphArguments(string.Join(';', graph), workDirectory));
        args.AddRange(["-map", "[out]"]);
        // Pictures cost an encoder little: one step above the preset's quality, as a single picture's video does.
        var quality = options.Quality == MediaQuality.Small ? MediaQuality.Balanced : MediaQuality.High;
        var frame = new VideoStreamInfo(width, height, 1, 0, SlideshowFps, PixelFormat: "yuv420p");
        args.AddRange(MediaEncoding.VideoCodecArguments("mp4", encoder, quality, frame, pal: false));
        args.AddRange(["-r", Text(SlideshowFps), "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-an"]);
        args.AddRange(MediaEncoding.ContainerArguments("mp4"));
        args.AddRange(["-f", "mp4", "-progress", "pipe:1", output]);
        return args;
    }

    // ───────────────────────── Frame sequences ─────────────────────────

    /// <summary>How long a frame sequence of <paramref name="count"/> frames plays at its frame rate.</summary>
    public static TimeSpan FrameSequenceDuration(int count, MediaOptions options) => count <= 0
        ? TimeSpan.Zero
        : TimeSpan.FromSeconds((double)count / options.EffectiveSequenceFrameRate);

    /// <summary>
    /// Builds an FFmpeg <c>ffconcat</c> manifest listing every frame with <c>duration 1/fps</c>, repeating the last
    /// frame without duration per ffconcat rules so its display duration is honoured.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="frames"/> is empty or a path contains a line break or null character.</exception>
    public static string FrameSequenceConcatList(IReadOnlyList<string> frames, int fps)
    {
        if (frames.Count == 0)
            throw new ArgumentException("Frame sequence cannot be empty.", nameof(frames));
        var rate = Math.Clamp(fps, MediaOptions.MinSequenceFrameRate, MediaOptions.MaxSequenceFrameRate);
        var duration = (1.0 / rate).ToString("0.######", CultureInfo.InvariantCulture);
        var sb = new System.Text.StringBuilder("ffconcat version 1.0\n");
        string? lastEscaped = null;
        foreach (var path in frames)
        {
            if (path.IndexOfAny(ForbiddenConcatCharacters) >= 0)
                throw new ArgumentException("Concat manifest paths cannot contain line breaks or null characters.", nameof(frames));
            var resolved = MediaInput.IsUrl(path) ? path : Path.GetFullPath(path);
            if (resolved.IndexOfAny(ForbiddenConcatCharacters) >= 0)
                throw new ArgumentException("Concat manifest paths cannot contain line breaks or null characters.", nameof(frames));
            var escaped = resolved.Replace("'", @"'\''", StringComparison.Ordinal);
            sb.Append("file '").Append(escaped).Append("'\nduration ").Append(duration).Append('\n');
            lastEscaped = escaped;
        }
        sb.Append("file '").Append(lastEscaped).Append("'\n");
        return sb.ToString();
    }

    /// <summary>
    /// Encodes a numbered image sequence (<paramref name="listFile"/> from <see cref="FrameSequenceConcatList"/>) into
    /// one video at <see cref="MediaOptions.EffectiveSequenceFrameRate"/>. Keeps the first frame's own size rounded to
    /// even dimensions for 4:2:0 encoding, scaling and padding any differently sized frame to match, with no sound.
    /// </summary>
    public static List<string> FrameSequence(string listFile, int frameCount, int width, int height, string output,
        string format, MediaOptions options, string encoder)
    {
        var target = MediaEncoding.VideoTargets[format];
        var fps = options.EffectiveSequenceFrameRate;
        var effectiveCodec = MediaCodecs.Effective(format, options.VideoCodec);
        var hap = MediaCodecs.IsHap(effectiveCodec);
        var multiple = hap ? 4 : 2;
        var evenWidth = MediaEncoding.MultipleOf(Math.Max(multiple, width), multiple);
        var evenHeight = MediaEncoding.MultipleOf(Math.Max(multiple, height), multiple);
        var filter = hap
            ? (effectiveCodec == VideoCodec.HapAlpha ? "" : "premultiply=inplace=1,")
              + $"{Fit(evenWidth, evenHeight, ":flags=lanczos", effectiveCodec == VideoCodec.HapAlpha ? "black@0" : "black")},format=rgba,setsar=1"
            : $"premultiply=inplace=1,{Fit(evenWidth, evenHeight, ":flags=lanczos")}," +
              "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,setsar=1";

        List<string> args =
        [
            .. MediaEncoding.Common,
            "-f", "concat", "-safe", "0", "-i", listFile,
            "-vf", filter,
            "-frames:v", Text(frameCount),
        ];
        var frame = new VideoStreamInfo(evenWidth, evenHeight, 1, 0, fps, PixelFormat: hap ? "rgba" : "yuv420p");
        args.AddRange(MediaEncoding.VideoCodecArguments(format, encoder, options.Quality, frame, pal: false, videoCodec: effectiveCodec));
        if (hap)
            args.AddRange(["-r", Text(fps), "-an"]);
        else
            args.AddRange(["-r", Text(fps), "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-an"]);
        args.AddRange(MediaEncoding.ContainerArguments(format));
        args.AddRange(["-f", target.Muxer, "-progress", "pipe:1", output]);
        return args;
    }

    // ───────────────────────── Picture + audio ─────────────────────────

    /// <summary>
    /// Combines one still picture (<paramref name="picture"/>) and one audio file (<paramref name="audioPath"/>) into
    /// one video matching the audio's length (#2562). Maps the picture and the audio's chosen audio track explicitly so
    /// embedded cover art in the audio file is never used as video; keeps proportions without cropping, rounds to even
    /// dimensions (and caps oversized photos) via <see cref="MediaEncoding.StillScale"/>, composites transparency on
    /// black, copies compatible audio when options allow, and passes both the probed duration and <c>-shortest</c> so
    /// the looped still never overruns and the end of the audio is never truncated.
    /// </summary>
    /// <exception cref="ConversionRefusedException">The audio file has no audio track.</exception>
    public static List<string> PictureAudioVideo(string picture, VideoStreamInfo pictureInfo, string audioPath,
        MediaInfo audioInfo, string output, string format, MediaOptions options, string encoder)
    {
        var audio = audioInfo.Audio ?? throw new ConversionRefusedException("error.no_audio");
        var target = MediaEncoding.VideoTargets[format];
        var effectiveCodec = MediaCodecs.Effective(format, options.VideoCodec);
        var hap = MediaCodecs.IsHap(effectiveCodec);
        var displayPicture = pictureInfo.IsRotated
            ? pictureInfo with { Width = pictureInfo.Height, Height = pictureInfo.Width, Rotation = 0 }
            : pictureInfo;
        var filter = hap
            ? (effectiveCodec == VideoCodec.HapAlpha ? "" : "premultiply=inplace=1,")
              + $"{MediaEncoding.ScaleFilter(options.MaxHeight, 4)}:flags=lanczos,format=rgba,setsar=1"
            : $"premultiply=inplace=1,{MediaEncoding.StillScale(displayPicture, options.MaxHeight)}:out_color_matrix=bt709:out_range=tv,format=yuv420p,setsar=1";
        // Repeated after the filters: "-loop 1" would decode and scale the picture again for every frame, which for a big
        // photo takes minutes.
        filter += $",loop=loop=-1:size=1:start=0,setpts=N/{Text(PictureAudioFps)}/TB";

        List<string> args =
        [
            .. MediaEncoding.Common,
            "-flags2", "+icc_profiles",
            "-framerate", Text(PictureAudioFps), "-i", picture,
            "-i", audioPath,
            "-map", "0:V:0",
            "-map", $"1:a:{audio.Ordinal}",
            "-vf", filter,
        ];
        // Still pictures cost an encoder little: one step above the preset's quality, as PlanStill and Slideshow do.
        var videoQuality = options.Quality == MediaQuality.Small ? MediaQuality.Balanced : MediaQuality.High;
        var frame = new VideoStreamInfo(displayPicture.Width, displayPicture.Height, 1, 0, PictureAudioFps, PixelFormat: hap ? "rgba" : "yuv420p");
        args.AddRange(MediaEncoding.VideoCodecArguments(format, encoder, videoQuality, frame, pal: false, videoCodec: effectiveCodec));
        if (encoder == "libx264")
            args.AddRange(["-tune", "stillimage"]);
        if (hap)
            args.AddRange(["-r", Text(PictureAudioFps)]);
        else
            args.AddRange(["-r", Text(PictureAudioFps), "-colorspace", "bt709"]);

        if (!hap && MediaEncoding.CanCopyAudio(format, audio, options))
        {
            args.AddRange(["-c:a", "copy"]);
        }
        else
        {
            var audioEncoder = hap ? "pcm_s16le" : target.AudioCodec!;
            args.AddRange(MediaEncoding.AudioCodecArguments(format, audioEncoder, options, audio, inVideo: true));
            args.AddRange(MediaEncoding.ChannelAndRateArguments(format, audioEncoder, options, audio.SampleRate));
        }

        if (audioInfo.Duration is { TotalSeconds: > 0 } duration)
            args.AddRange(["-t", duration.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture)]);
        args.Add("-shortest");
        args.AddRange(MediaEncoding.MetadataArguments(1));
        args.AddRange(MediaEncoding.ContainerArguments(format));
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", target.Muxer, "-progress", "pipe:1", output]);
        return args;
    }

    // ───────────────────────── Helpers ─────────────────────────

    /// <summary>Fits a picture into <paramref name="width"/> × <paramref name="height"/>, centred, with bars of <paramref name="padColor"/>.</summary>
    /// <param name="scaleOptions">More options of the scale filter, e.g. <c>":flags=lanczos"</c>.</param>
    private static string Fit(int width, int height, string scaleOptions = "", string padColor = "black") =>
        $"scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2{scaleOptions}," +
        $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:{padColor},setsar=1";

    private static string Seconds(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
