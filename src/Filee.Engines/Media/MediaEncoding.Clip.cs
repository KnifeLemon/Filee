// "Cut a clip" with parts: one FFmpeg filter graph plays the parts of the video one after the other, each at its
// speed and volume, with black and silence for the pauses and the fades at the ends. The same graph writes the clip
// (encoded with the preset's options) and plays it in the clip window (small pictures and the sound).

using System.Globalization;
using System.Text;
using Filee.Core.Presets;

namespace Filee.Engines.Media;

/// <summary>The inputs and the filter graph of a clip: its picture comes out of <c>[v]</c>, its sound of <c>[a]</c>.</summary>
/// <param name="Inputs">
/// The input options: the video from the first part's start to the last one's end, the music's file when there is one,
/// and the video again for its own sound alone when the graph has pictures and that sound, read with the file's own
/// times.
/// </param>
/// <param name="Filter">The <c>-filter_complex</c> graph (<see cref="MediaEncoding.GraphArguments"/>).</param>
/// <param name="HasAudio">True when the graph has <c>[a]</c> (the video's sound, the music, or both).</param>
/// <param name="HasVideo">True when the graph has <c>[v]</c> (false for the preview's sound alone).</param>
/// <param name="Length">How long the clip plays, in seconds.</param>
internal sealed record ClipGraph(IReadOnlyList<string> Inputs, string Filter, bool HasAudio, double Length, bool HasVideo = true);

internal static partial class MediaEncoding
{
    /// <summary>Sample rate and layout every part's sound is brought to, so the parts join.</summary>
    private const string ClipAudioFormat = "aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo";

    /// <summary>
    /// Plans how <paramref name="edit"/>'s music plays (#1432): returns the music sources for <see cref="ClipGraphOf"/>
    /// and, when several songs repeat past the end of the list (<see cref="ClipMusic.Repeats"/>), the FFmpeg arguments
    /// (<see cref="MediaJoining.PrepareMusic(IReadOnlyList{ValueTuple{string, int}}, string, double?, string)"/>) that
    /// join them into one FLAC at <paramref name="prepared"/> first so <c>-stream_loop -1</c> can repeat the whole list.
    /// </summary>
    internal static (IReadOnlyList<(string Path, int Track)> Sources, List<string>? Prepare) PlanClipMusic(
        ClipEdit edit, IReadOnlyList<(string Path, int Track)> songs, string prepared, string workDirectory = "")
    {
        if (edit.Music is { Repeats: true } music && songs.Count > 1
            && music.From + music.PlayLength(edit.Length) > music.TotalLength - 0.04)
            return ([(prepared, 0)], MediaJoining.PrepareMusic(songs, prepared, workDirectory: workDirectory));
        return (songs, null);
    }

    /// <summary>
    /// The graph that plays <paramref name="edit"/> of <paramref name="input"/>: its picture <paramref name="width"/> ×
    /// <paramref name="height"/> at <paramref name="fps"/> frames per second, its sound 48 kHz stereo: the video's own
    /// (when <paramref name="audio"/>; muted parts silent) with the clip's music mixed under it. The video is read from
    /// the first part on: <c>-ss</c> before <c>-i</c> (see <paramref name="seek"/>), the parts cut out of it with
    /// <c>trim</c>, so a clip late in a long video starts at once. The music is the next input(s): one file (or a
    /// prepared FLAC of several songs when repeating) read from where it starts playing or repeated with
    /// <c>-stream_loop -1</c>, or several files joined one after another. With pictures, the video's sound is read on
    /// its own from the same point, as the last input, when the file is read with its own times.
    /// </summary>
    /// <param name="edit">The clip, already <see cref="ClipEdit.Clamped"/> to the video.</param>
    /// <param name="seek">
    /// Where reading the video starts, the key frame <see cref="KeyFrames.FindAsync"/> found for the first part's
    /// start, and how the parts' times are named; null seeks to the first part's start itself (enough for sound alone).
    /// </param>
    /// <param name="pixelFormat">The pictures' format, the same for every part (pauses included) so they join.</param>
    /// <param name="toSdr">
    /// The filters that turn an HDR video's pictures into SDR in <paramref name="pixelFormat"/>
    /// (<see cref="BeforeToSdr"/>, <see cref="ToSdrFilter"/>), or null.
    /// </param>
    /// <param name="video">
    /// False for the sound alone (the preview's): FFmpeg refuses a graph with a picture output nothing takes.
    /// </param>
    /// <param name="audio">The video's own sound is used (it has sound, and the preset keeps it).</param>
    /// <param name="music">The clip's music is mixed in (the preset keeps sound).</param>
    /// <param name="audioTrack">The selected audio track's ordinal in the input file.</param>
    /// <param name="musicTrack">The music file's audio track ordinal (used when <paramref name="musicSources"/> is null).</param>
    /// <param name="frameRate">The video's frames per second (0 when unknown: taken as <paramref name="fps"/>).</param>
    /// <param name="musicSources">
    /// The music files and their probed audio track ordinals (or the prepared FLAC for a looping playlist); null derives
    /// them from <see cref="ClipMusic.Playlist"/> with <paramref name="musicTrack"/>.
    /// </param>
    /// <param name="fillGaps">
    /// Gaps in the video's sound become silence, before the music is mixed in: for the preview, whose WAV has no times,
    /// so what follows a gap would play early (#2096). Only without <paramref name="video"/>.
    /// </param>
    internal static ClipGraph ClipGraphOf(string input, ClipEdit edit, bool audio, int width, int height, string fps, string pixelFormat = "yuv420p",
        bool video = true, bool music = true, int audioTrack = 0, int musicTrack = 0, SeekPoint? seek = null, double frameRate = 0,
        IReadOnlyList<(string Path, int Track)>? musicSources = null, bool fillGaps = false, (string Before, string Filter)? toSdr = null)
    {
        var song = music ? edit.Music : null;
        var sources = song is null
            ? null
            : musicSources ?? [.. song.Playlist.Select(s => (s.Path, musicTrack))];
        if (sources is { Count: 0 })
        {
            song = null;
            sources = null;
        }
        var sound = audio || song is not null;
        if (!video && !sound)
            throw new ArgumentException("A clip's graph needs pictures or sound.", nameof(audio));
        var sourceParts = edit.Parts.Where(p => !p.Blank).ToList();
        if (sourceParts.Count == 0)
            throw new InvalidOperationException("The clip has no part of the video.");
        // Each part's trims end its streams, and FFmpeg stops reading once every output has ended.
        var at = seek ?? SeekPoint.Plain(sourceParts[0].Start);
        List<string> inputs = [.. at.EncodeInput, "-i", input];
        if (song is not null && sources is { Count: 1 })
        {
            // Music that repeats is read over and over from the file's start (-stream_loop starts each pass there, not at
            // -ss), and its first pass is cut to start where it plays from (atrim below).
            if (song.Repeats)
                inputs.AddRange(["-stream_loop", "-1", "-i", sources[0].Path]);
            else
                inputs.AddRange(["-ss", ClipRange.Ffmpeg(song.From), "-i", sources[0].Path]);
        }
        else if (song is not null && sources is { Count: > 1 })
        {
            foreach (var (path, _) in sources)
                inputs.AddRange(["-i", path]);
        }

        // With pictures, the video's sound is read on its own (#2096): FFmpeg learns a stream has ended only at the end
        // of the file it reads, so where the sound ended before a part did, it decoded and held every picture to the
        // end of the file while it waited for the sound, seconds and gigabytes for a long video. Read without its
        // pictures, none is decoded to find where the sound ends (an MKV or MPEG-TS is still read to its end for it,
        // without decoding). Only with the file's own times (its start time read, -copyts): without them FFmpeg counts
        // an MPEG-TS's times from the first stream each input reads, and the sound came up to 1.5 s off the picture.
        // It comes after the music, which stays input 1.
        var soundInput = 0;
        if (video && audio && at.Origin is not null)
        {
            soundInput = inputs.Count(a => a == "-i");
            inputs.AddRange([.. at.EncodeInput, "-vn", "-i", input]);
        }

        var graph = new StringBuilder();
        var n = sourceParts.Count;
        if (video)
        {
            graph.Append("[0:V:0]").Append(n > 1 ? $"split={n}" : "null");
            for (var k = 0; k < n; k++)
                graph.Append($"[vs{k}]");
            graph.Append(';');
        }
        if (audio)
        {
            graph.Append($"[{soundInput}:a:{audioTrack}]").Append(n > 1 ? $"asplit={n}" : "anull");
            for (var k = 0; k < n; k++)
                graph.Append($"[as{k}]");
            graph.Append(';');
        }

        // From the part's start: where its first frame is a picture or more in (a part from between frames played
        // slower), the pictures before show it, as the window does for the start; fps left them out.
        var picture = $"{toSdr?.Before}fps={fps}:start_time=0,scale={width}:{height},setsar=1,{toSdr?.Filter ?? $"format={pixelFormat}"}";
        var source = 0;
        for (var i = 0; i < edit.Parts.Count; i++)
        {
            var part = edit.Parts[i];
            var length = Seconds(part.Length);
            if (part.Blank)
            {
                if (video)
                    graph.Append($"color=c=black:s={width}x{height}:r={fps}:d={length},setsar=1,format={pixelFormat}[v{i}];");
                if (audio)
                    graph.Append($"anullsrc=r=48000:cl=stereo,atrim=duration={length}[a{i}];");
                continue;
            }
            var start = at.Clip(part.Start);
            var end = at.Clip(part.End);
            var speed = part.PlaySpeed;
            // The part's first frame goes in the picture nearest its time from the part's start, as the sound starts
            // there. fps keeps the last frame it rounds to each picture: where frames come closer than a picture (a
            // part played faster, a preview of fewer pictures a second than the video's), the first is put far enough
            // into its picture that the next rounds to the one after (FirstFrameInto). In microseconds: setpts cuts a
            // time short to its tick, a whole frame in an AVI, and put two frames on one. The part's pictures end at
            // its length: fps held its last frame for all of that frame's time, so a part played slower ran past its
            // sound.
            var into = FirstFrameInto(frameRate, speed, Rate(fps)) is var shift and > 0 ? $"+{Seconds(shift)}" : "";
            var from = $"(STARTPTS-(round((STARTPTS*TB-{start})*{fps}/{Seconds(speed)}){into})*{Seconds(speed)}/({fps}*TB))";
            var setpts = speed == 1 ? $"settb=AVTB,setpts=PTS-{from}" : $"settb=AVTB,setpts=(PTS-{from})/{Seconds(speed)}";
            if (video)
                graph.Append($"[vs{source}]{at.VideoTrim(part.Start, part.End)},{setpts},{picture},trim=duration={length}[v{i}];");
            if (audio)
            {
                graph.Append($"[as{source}]atrim=start={start}:end={end},asetpts=PTS-{start}/TB");
                // atempo starts its sound at the time of the first sample, not that time played faster or slower:
                // sound that starts after the part does is led in by silence first, which is.
                if (speed != 1)
                    graph.Append(",aresample=first_pts=0");
                foreach (var tempo in Tempo(speed))
                    graph.Append($",atempo={Seconds(tempo)}");
                if (part.PlayVolume != 1)
                    graph.Append($",volume={Seconds(part.PlayVolume)}");
                // Silence to the part's end where the video's sound ends first (#2029): concat pads a part's sound
                // only when another part follows, so the clip's sound stopped early, and FFmpeg wrote nothing at all
                // when no part had any. The silence is cut at the part's end by time: counted in samples, it ran a part
                // whose sound starts late past its end. It has no times when the part has no sound at all: it is timed
                // from the part's start, or concat refuses or misplaces it.
                graph.Append($",{ClipAudioFormat},apad,asetpts='if(isnan(PTS),N/SR/TB,PTS)',atrim=end={length}[a{i}];");
            }
            source++;
        }

        for (var i = 0; i < edit.Parts.Count; i++)
            graph.Append(video ? $"[v{i}]" : "").Append(audio ? $"[a{i}]" : "");
        graph.Append($"concat=n={edit.Parts.Count}:v={(video ? 1 : 0)}:a={(audio ? 1 : 0)}{(fillGaps && audio ? ",aresample=first_pts=0" : "")}"
            + $"{(video ? "[vc]" : "")}{(audio ? "[ac]" : "")};");

        var total = edit.Length;
        var fadeIn = Math.Min(ClipEdit.Fade(edit.FadeIn), total / 2);
        var fadeOut = Math.Min(ClipEdit.Fade(edit.FadeOut), total / 2);
        var outputs = new List<string>();
        if (video)
            outputs.Add("[vc]" + Fades("fade", fadeIn, fadeOut, total) + "[v]");
        if (song is not null && sources is { Count: > 0 })
        {
            // The music: as long as it plays, at its volume, faded at its ends, delayed to its place, under the sound.
            if (!audio)
                outputs.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={Seconds(total)}[ac]");
            var length = song.PlayLength(total);
            var fade = song.Fade ? Math.Min(ClipMusic.FadeSeconds, length / 2) : 0;
            var delay = (long)Math.Round(song.Offset * 1000);
            string chain;
            if (sources.Count == 1)
            {
                var skip = song.Repeats ? $"start={Seconds(song.From)}:" : "";
                chain = $"[1:a:{sources[0].Track}]atrim={skip}duration={Seconds(length)},asetpts=PTS-STARTPTS";
            }
            else
            {
                var (nodes, prefix) = MediaJoining.ConcatMusicNodes(sources, 1);
                outputs.AddRange(nodes);
                var skip = song.From > 0 ? $"start={Seconds(song.From)}:" : "";
                chain = $"{prefix}atrim={skip}duration={Seconds(length)},asetpts=PTS-STARTPTS";
            }
            if (song.PlayVolume != 1)
                chain += $",volume={Seconds(song.PlayVolume)}";
            if (fade > 0)
                chain += "," + Fades("afade", fade, fade, length);
            if (delay > 0)
                chain += $",adelay={delay}:all=1";
            outputs.Add($"{chain},{ClipAudioFormat}[m]");
            outputs.Add("[ac][m]amix=inputs=2:duration=first:dropout_transition=0:normalize=0[am]");
            outputs.Add("[am]" + Fades("afade", fadeIn, fadeOut, total) + "[a]");
        }
        else if (audio)
            outputs.Add("[ac]" + Fades("afade", fadeIn, fadeOut, total) + "[a]");
        graph.Append(string.Join(';', outputs));
        return new ClipGraph(inputs, graph.ToString(), sound, total, video);
    }

    /// <summary>
    /// The arguments that write <paramref name="edit"/> of <paramref name="input"/> as <paramref name="target"/>,
    /// encoded with the preset's quality, largest height and codec, at the video's size and frame rate.
    /// </summary>
    /// <param name="seek">Where reading the video starts (<see cref="ClipGraphOf"/>).</param>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MaxInlineGraph"/>).</param>
    /// <exception cref="InvalidOperationException">The file has no video stream.</exception>
    /// <exception cref="NotSupportedException">FFmpeg cannot write <paramref name="target"/>.</exception>
    internal static List<string> ClipEditArguments(string input, string output, string target, ClipEdit edit, MediaOptions options,
        MediaInfo info, IReadOnlySet<string>? encoders = null, int musicTrack = 0, SeekPoint? seek = null, string workDirectory = "",
        IReadOnlyList<(string Path, int Track)>? musicSources = null)
    {
        var video = info.Video ?? throw new InvalidOperationException("The file has no video stream.");
        if (!VideoTargets.TryGetValue(target, out var spec))
            throw new NotSupportedException($"FFmpeg cannot write '{target}'.");
        var effectiveCodec = MediaCodecs.Effective(target, options.VideoCodec);
        var hap = MediaCodecs.IsHap(effectiveCodec);
        var (width, height) = ClipSize(video, options.MaxHeight, hap ? 4 : 2);
        var fps = NearestRate(video.FrameRate) ?? "30";
        var encoder = VideoEncoder(target, spec.VideoCodec!, options.VideoCodec, encoders);
        var toSdr = ToSdr(target, options, video);
        var encoded = toSdr ? AsSdr(video) : video;
        var tenBit = encoded.IsHighBitDepth && encoder is "libx265" or "libsvtav1" or "libaom-av1";
        var pixelFormat = hap ? "rgba" : tenBit ? "yuv420p10le" : "yuv420p";
        (string, string)? sdrFilter = !toSdr ? null : (BeforeToSdr(video), hap ? ToSdrFilter(video, rgb: true) + ",format=rgba" : ToSdrFilter(video));
        // "Remove audio" or a video-only container leaves the clip silent, music and all.
        var keepAudio = !options.RemoveAudio && spec.AudioCodec is not null;
        var graph = ClipGraphOf(input, edit, keepAudio && info.Audio is not null, width, height, fps, pixelFormat,
            music: keepAudio, audioTrack: info.Audio?.Ordinal ?? 0, musicTrack: musicTrack, seek: seek, frameRate: video.FrameRate,
            musicSources: musicSources, toSdr: sdrFilter);
        var audio = graph.HasAudio;
        var pal = IsPal(video.FrameRate);
        var filter = target is "vob" or "dv"
            ? graph.Filter.Replace("[v]", "[vd]", StringComparison.Ordinal) + $";[vd]{DvdOrDvFilter(video, pal)}[v]"
            : graph.Filter;

        List<string> args = [.. Common, .. graph.Inputs, .. GraphArguments(filter, workDirectory), "-map", "[v]"];
        args.AddRange(VideoCodecArguments(target, encoder, options.Quality, encoded, pal, videoCodec: effectiveCodec));
        if (audio)
        {
            args.AddRange(["-map", "[a]"]);
            args.AddRange(AudioCodecArguments(target, hap ? "pcm_s16le" : spec.AudioCodec!, options, new AudioStreamInfo(2, 48000), inVideo: true));
        }
        else
            args.Add("-an");
        args.AddRange(MetadataArguments());
        args.AddRange(ContainerArguments(target));
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", spec.Muxer, .. seek is null ? ["-progress", "pipe:1"] : FrameProgress, output]);
        return args;
    }

    /// <summary>
    /// The arguments that write <paramref name="edit"/> of the sound <paramref name="input"/> (no picture) as
    /// <paramref name="target"/>: the parts through one filter graph, the picture of the file's cover kept where the
    /// format holds one, encoded with the preset's quality and bitrate. The sound is mixed to 48 kHz stereo by the graph.
    /// </summary>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MaxInlineGraph"/>).</param>
    /// <exception cref="InvalidOperationException">The file has no sound.</exception>
    /// <exception cref="NotSupportedException">FFmpeg cannot write <paramref name="target"/>.</exception>
    internal static List<string> ClipSoundArguments(string input, string output, string target, ClipEdit edit, MediaOptions options,
        MediaInfo info, int musicTrack = 0, string workDirectory = "", IReadOnlyList<(string Path, int Track)>? musicSources = null, CoverExtras? cover = null)
    {
        var audio = info.Audio ?? throw new InvalidOperationException("The file has no audio track.");
        if (!AudioTargets.TryGetValue(target, out var spec))
            throw new NotSupportedException($"FFmpeg cannot write '{target}'.");
        var graph = ClipGraphOf(input, edit, audio: true, width: 0, height: 0, fps: "1", video: false, music: true,
            audioTrack: audio.Ordinal, musicTrack: musicTrack, musicSources: musicSources);
        List<string> args = [.. Common, .. graph.Inputs];
        var nextInput = graph.Inputs.Count(a => a == "-i"); // the clip, and each song of the music track
        int? metadataInput = null;
        if (cover?.MetadataFile is { } metadata)
        {
            metadataInput = nextInput++;
            args.AddRange(["-i", metadata]);
        }
        int? externalCoverInput = null;
        if (info.CoverStreamIndex is null && cover?.ExternalCoverFile is { } externalCover && CoverTargets.Contains(target))
        {
            externalCoverInput = nextInput++;
            args.AddRange(["-i", externalCover]);
        }
        args.AddRange([.. GraphArguments(graph.Filter, workDirectory), "-map", "[a]"]);
        args.AddRange(CoverArguments(info, target, externalCoverInput));
        if (cover is { AttachmentFile: { } picture, AttachmentMime: { } mime })
            args.AddRange(["-attach", picture, "-metadata:s:t", "mimetype=" + mime, "-metadata:s:t", "filename=" + Path.GetFileName(picture)]);
        var codec = AudioEncoder(target, spec.AudioCodec!, options);
        args.AddRange(AudioCodecArguments(target, codec, options, audio, inVideo: false));
        args.AddRange(ChannelAndRateArguments(target, codec, options, audio.SampleRate));
        args.AddRange(MetadataArguments(metadataInput ?? 0));
        // The graph's sound has no tags of its own, so this goes for every target, Ogg too.
        args.AddRange(OggTagArguments(info, target, audio));
        args.AddRange(ContainerArguments(target));
        args.AddRange(["-f", spec.Muxer, "-progress", "pipe:1", output]);
        return args;
    }

    /// <summary>
    /// The arguments that play <paramref name="edit"/> in the clip window: its pictures <paramref name="height"/>
    /// pixels high as raw BGRA frames at <paramref name="fps"/> on stdout.
    /// </summary>
    /// <param name="seek">Where reading the video starts (<see cref="ClipGraphOf"/>).</param>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MaxInlineGraph"/>).</param>
    internal static List<string> ClipPreviewVideo(string input, ClipEdit edit, VideoStreamInfo video, int height, int fps,
        out int width, out int frameHeight, SeekPoint? seek = null, string workDirectory = "")
    {
        (width, frameHeight) = ClipSize(video, height);
        // Pictures only: FFmpeg refuses a graph with a sound output nothing takes, the music's included.
        var graph = ClipGraphOf(input, edit, false, width, frameHeight, fps.ToString(CultureInfo.InvariantCulture), "bgra", music: false,
            seek: seek, frameRate: video.FrameRate);
        return [.. Common, .. graph.Inputs, .. GraphArguments(graph.Filter, workDirectory), "-map", "[v]", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"];
    }

    /// <summary>The arguments that play the sound of <paramref name="edit"/>: a WAV stream on stdout (for ffplay).</summary>
    /// <param name="video">The video's picture stream; null for a sound.</param>
    /// <param name="hasAudio">The video has sound of its own (else only the music plays).</param>
    /// <param name="audioTrack">The selected audio track's ordinal in the input file.</param>
    /// <param name="musicTrack">The music file's audio track ordinal.</param>
    /// <param name="seek">Where reading the video starts (<see cref="ClipGraphOf"/>), as for its pictures.</param>
    /// <param name="workDirectory">Where a long filter graph is written (<see cref="MaxInlineGraph"/>).</param>
    internal static List<string> ClipPreviewAudio(string input, ClipEdit edit, VideoStreamInfo? video, bool hasAudio = true, int audioTrack = 0,
        int musicTrack = 0, SeekPoint? seek = null, string workDirectory = "", IReadOnlyList<(string Path, int Track)>? musicSources = null)
    {
        // A sound has no picture: the graph has none either, so any size will do.
        var (width, height) = video is null ? (2, 2) : ClipSize(video, 90);
        var graph = ClipGraphOf(input, edit, hasAudio, width, height, "10", video: false, audioTrack: audioTrack, musicTrack: musicTrack,
            seek: seek, musicSources: musicSources, fillGaps: true);
        return [.. Common, .. graph.Inputs, .. GraphArguments(graph.Filter, workDirectory), "-map", "[a]", "-c:a", "pcm_s16le", "-f", "wav", "pipe:1"];
    }

    /// <summary>
    /// The size of a clip's pictures: as the video is shown (pixel aspect and rotation applied), scaled down to
    /// <paramref name="maxHeight"/> (0: kept), sides rounded to a multiple of <paramref name="multiple"/> (2 or 4).
    /// </summary>
    internal static (int Width, int Height) ClipSize(VideoStreamInfo video, int maxHeight, int multiple = 2)
    {
        var width = video.Width * (video.SampleAspect > 0 ? video.SampleAspect : 1);
        double height = video.Height;
        if (video.IsRotated)
            (width, height) = (height, width);
        var scale = maxHeight > 0 && height > maxHeight ? maxHeight / height : 1;
        return (MultipleOf(Math.Max(16, width * scale), multiple), MultipleOf(Math.Max(16, height * scale), multiple));
    }

    /// <summary>
    /// The <c>atempo</c> steps for <paramref name="speed"/>: each between 0.5 and 2, which every FFmpeg takes (0.25 is
    /// 0.5 twice); none for 1.
    /// </summary>
    internal static IReadOnlyList<double> Tempo(double speed)
    {
        var steps = new List<double>();
        var rest = speed;
        while (rest > 2 + 1e-9)
        {
            steps.Add(2);
            rest /= 2;
        }
        while (rest < 0.5 - 1e-9)
        {
            steps.Add(0.5);
            rest /= 0.5;
        }
        if (Math.Abs(rest - 1) > 1e-9)
            steps.Add(rest);
        return steps;
    }

    /// <summary>The fade in and out of <paramref name="filter"/> (fade or afade), or a pass-through when there is none.</summary>
    private static string Fades(string filter, double fadeIn, double fadeOut, double total)
    {
        var steps = new List<string>();
        if (fadeIn > 0)
            steps.Add($"{filter}=t=in:st=0:d={Seconds(fadeIn)}");
        if (fadeOut > 0)
            steps.Add($"{filter}=t=out:st={Seconds(Math.Max(0, total - fadeOut))}:d={Seconds(fadeOut)}");
        return steps.Count > 0 ? string.Join(',', steps) : filter == "fade" ? "null" : "anull";
    }

    /// <summary>A number as FFmpeg's filters read it: up to three decimals, a point, no thousands separator.</summary>
    /// <summary>
    /// How far into its picture a part's first frame is put, as a part of a picture, so fps keeps it: 0 where frames
    /// come a picture or more apart (half a picture's room each side for frames shown a little early or late); where
    /// they come closer (<paramref name="frameRate"/> played at <paramref name="speed"/> in
    /// <paramref name="pictureRate"/> pictures a second), far enough in that the next frame rounds to the picture
    /// after, half a frame's room each side.
    /// </summary>
    /// <param name="frameRate">The video's frames per second; 0 when unknown, taken as
    /// <paramref name="pictureRate"/>.</param>
    internal static double FirstFrameInto(double frameRate, double speed, double pictureRate)
    {
        var dense = (frameRate > 0 ? frameRate : pictureRate) * speed / pictureRate;
        return dense > 1 ? 0.5 - 0.5 / dense : 0;
    }

    /// <summary>Frames per second of an fps filter's rate (<c>30</c>, <c>30000/1001</c>).</summary>
    private static double Rate(string fps) => fps.Split('/') is [var num, var den]
        ? double.Parse(num, CultureInfo.InvariantCulture) / double.Parse(den, CultureInfo.InvariantCulture)
        : double.Parse(fps, CultureInfo.InvariantCulture);

    private static string Seconds(double value) => Math.Round(Math.Max(0, value), 3).ToString("0.###", CultureInfo.InvariantCulture);
}
