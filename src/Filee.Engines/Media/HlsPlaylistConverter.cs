// Local HLS playlists (.m3u8, #689): joins unencrypted MPEG-TS or fragmented MP4 segments that sit in the playlist's
// folder into one TS or MP4 file without FFmpeg, then hands it on through the existing video/audio routes. Online URLs,
// master playlists, encrypted playlists, byte ranges and paths outside the playlist's folder are refused.

using System.Diagnostics;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media;

/// <summary>Parsed media playlist: the container format inside and its normalized, folder-relative segment paths.</summary>
/// <param name="InnerFormat"><c>"ts"</c> for MPEG-TS segments, or <c>"mp4"</c> for fragmented MP4 with <c>#EXT-X-MAP</c>.</param>
/// <param name="Segments">
/// Ordered, percent-decoded relative segment paths (with <c>/</c> separators) guaranteed to stay inside the playlist's
/// folder. For <c>"mp4"</c>, the <c>#EXT-X-MAP</c> initialization segment comes first, followed by the media fragments.
/// </param>
internal sealed record ParsedHlsPlaylist(string InnerFormat, IReadOnlyList<string> Segments);

/// <summary>
/// Local HLS playlists (.m3u8) → one MPEG-TS (<c>ts</c>) or fragmented MP4 (<c>mp4</c>) file, joined by concatenating
/// the segments in playlist order.
/// </summary>
/// <remarks>
/// Byte-concatenation is valid for both HLS media formats without invoking FFmpeg (RFC 8216):
/// <list type="bullet">
/// <item>
/// MPEG-TS segments are sequences of 188-byte transport packets starting with sync byte <c>0x47</c>, so concatenating
/// the segments in playlist order produces a valid continuous MPEG-TS stream.
/// </item>
/// <item>
/// Fragmented MP4 (fMP4) playlists provide an initialization segment (<c>#EXT-X-MAP:URI=...</c> holding <c>ftyp</c>
/// and <c>moov</c>) followed by media fragments (<c>moof</c>/<c>mdat</c>, optionally preceded by <c>styp</c>/<c>sidx</c>),
/// so concatenating the initialization segment followed by every fragment produces a valid fragmented MP4 file.
/// </item>
/// </list>
/// <see cref="JobQueue"/> asks <see cref="InnerFormat"/> before planning and plans the rest of the route (to MP4, MKV,
/// MP3, …) through FFmpeg's existing <c>ts</c> and <c>mp4</c> edges.
/// </remarks>
public sealed class HlsPlaylistConverter : IConverter, IEnvelopeOpener
{
    /// <summary>Default maximum playlist file size (8 MB).</summary>
    internal const long DefaultMaxPlaylistBytes = 8L * 1024 * 1024;

    /// <summary>Default maximum number of media segments allowed in one playlist.</summary>
    internal const int DefaultMaxSegments = 100_000;

    private const int CopyBufferSize = 1 << 16;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly HashSet<string> KnownTopLevelBoxes = new(StringComparer.Ordinal)
    {
        "ftyp", "styp", "moov", "moof", "sidx", "ssix", "prft", "emsg", "mdat", "free", "skip", "wide", "meta", "pdin", "uuid",
    };

    /// <summary>Maximum playlist file size in bytes (lowerable in tests).</summary>
    internal long MaxPlaylistBytes { get; init; } = DefaultMaxPlaylistBytes;

    /// <summary>Maximum number of media segments allowed (lowerable in tests).</summary>
    internal int MaxSegments { get; init; } = DefaultMaxSegments;

    /// <summary>Free bytes on the drive of a path, or null when unknown (replaced in tests).</summary>
    internal Func<string, long?> FreeSpace { get; init; } = FrameSequenceWriter.FreeSpace;

    public string Id => "hls";
    public string DisplayName => "HLS playlists (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("m3u8", "ts"),
        new("m3u8", "mp4"),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available("M3U8 → TS, MP4", EngineVersions.BuiltIn);

    public bool Opens(string format) => string.Equals(format, "m3u8", StringComparison.OrdinalIgnoreCase);

    public string InnerFormat(string path, string format) => ValidateAndResolve(path).InnerFormat;

    /// <summary>
    /// The first file of the playlist at <paramref name="path"/> (the initialization segment of a fragmented MP4) and its
    /// format, after the same checks as a conversion: enough to read which streams it has.
    /// </summary>
    internal (string Path, string Format) FirstSegment(string path)
    {
        var resolved = ValidateAndResolve(path);
        return (resolved.SegmentPaths[0], resolved.InnerFormat);
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Re-validate before writing: the playlist or its segments may have changed since planning.
        var resolved = ValidateAndResolve(step.InputPath);
        if (!string.Equals(resolved.InnerFormat, step.To, StringComparison.OrdinalIgnoreCase))
            throw new ConversionRefusedException("error.m3u8_bad_segment");

        var output = step.Output.Allocate(step.To);
        if (output is null)
            return [];

        // A few KB of playlist can name the same segment 100,000 times: looked at before the drive is filled.
        if (FreeSpace(output) is { } free && resolved.TotalBytes > free)
            throw new ConversionRefusedException("error.m3u8_not_enough_space",
                $"{FrameSequenceWriter.Gigabytes(resolved.TotalBytes)} > {FrameSequenceWriter.Gigabytes(free)}");

        var outputDir = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var temp = Path.Combine(outputDir, $".{Path.GetFileName(output)}.{Guid.NewGuid().ToString("N")[..8]}.filee-tmp");
        var succeeded = false;
        try
        {
            await using (var destination = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
            {
                var buffer = new byte[CopyBufferSize];
                long copied = 0;
                var lastReport = 0L;

                foreach (var segmentPath in resolved.SegmentPaths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileStream source;
                    try
                    {
                        source = new FileStream(segmentPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true);
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        throw new ConversionRefusedException("error.m3u8_missing_segment", Path.GetFileName(segmentPath));
                    }

                    await using (source)
                    {
                        int read;
                        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            copied += read;

                            if (resolved.TotalBytes > 0)
                            {
                                var now = Stopwatch.GetTimestamp();
                                if (Stopwatch.GetElapsedTime(lastReport, now).TotalMilliseconds >= 100)
                                {
                                    lastReport = now;
                                    progress?.Report(Math.Min(0.99, (double)copied / resolved.TotalBytes));
                                }
                            }
                        }
                    }
                }
            }

            // Written beside the output and moved over it only when complete, so a refusal or cancellation never
            // destroys an existing output file (e.g. under ConflictPolicy.Overwrite).
            File.Move(temp, output, overwrite: true);
            succeeded = true;
        }
        finally
        {
            if (!succeeded)
            {
                try
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }
                catch (IOException)
                {
                }
            }
        }

        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// Parses a UTF-8 HLS playlist from text without touching the file system. Enforces the <c>#EXTM3U</c> header,
    /// rejects master playlists, online URIs, encryption, byte ranges, path traversal / rooted paths, empty playlists
    /// and playlists exceeding <paramref name="maxSegments"/>.
    /// </summary>
    internal static ParsedHlsPlaylist Parse(string text, int maxSegments = DefaultMaxSegments)
    {
        using var reader = new StringReader(text);
        var firstLine = reader.ReadLine();
        if (firstLine is null)
            throw new ConversionRefusedException("error.m3u8_invalid");
        if (firstLine.Length > 0 && firstLine[0] == '\uFEFF')
            firstLine = firstLine[1..];
        if (!firstLine.TrimEnd().Equals("#EXTM3U", StringComparison.Ordinal))
            throw new ConversionRefusedException("error.m3u8_invalid");

        string? initSegment = null;
        var mediaSegments = new List<string>();

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;

            if (trimmed[0] == '#')
            {
                HandleTag(trimmed, ref initSegment, mediaSegments.Count);
                continue;
            }

            var normalized = ValidateAndNormalizeUri(trimmed);
            if (mediaSegments.Count >= maxSegments)
                throw new ConversionRefusedException("error.m3u8_too_large", $"{mediaSegments.Count + 1} > {maxSegments}");
            mediaSegments.Add(normalized);
        }

        if (mediaSegments.Count == 0)
            throw new ConversionRefusedException("error.m3u8_empty");

        return initSegment is not null
            ? new ParsedHlsPlaylist("mp4", [initSegment, .. mediaSegments])
            : new ParsedHlsPlaylist("ts", mediaSegments);
    }

    private static void HandleTag(string line, ref string? initSegment, int mediaSegmentCount)
    {
        if (!line.StartsWith("#EXT", StringComparison.OrdinalIgnoreCase))
            return;

        var colon = line.IndexOf(':');
        var tag = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? ReadOnlySpan<char>.Empty : line.AsSpan(colon + 1);

        if (tag.Equals("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)
            || tag.Equals("#EXT-X-I-FRAME-STREAM-INF", StringComparison.OrdinalIgnoreCase))
            throw new ConversionRefusedException("error.m3u8_master_playlist");

        if (tag.Equals("#EXT-X-BYTERANGE", StringComparison.OrdinalIgnoreCase))
            throw new ConversionRefusedException("error.m3u8_unsupported", "BYTERANGE");

        if (tag.Equals("#EXT-X-KEY", StringComparison.OrdinalIgnoreCase)
            || tag.Equals("#EXT-X-SESSION-KEY", StringComparison.OrdinalIgnoreCase))
        {
            var attrs = ParseAttributes(value);
            attrs.TryGetValue("METHOD", out var method);
            if (!string.Equals(method, "NONE", StringComparison.OrdinalIgnoreCase))
                throw new ConversionRefusedException("error.m3u8_encrypted", string.IsNullOrEmpty(method) ? null : method);
            return;
        }

        if (tag.Equals("#EXT-X-MAP", StringComparison.OrdinalIgnoreCase))
        {
            var attrs = ParseAttributes(value);
            if (attrs.ContainsKey("BYTERANGE"))
                throw new ConversionRefusedException("error.m3u8_unsupported", "BYTERANGE");
            if (!attrs.TryGetValue("URI", out var uri) || string.IsNullOrWhiteSpace(uri))
                throw new ConversionRefusedException("error.m3u8_invalid");

            var normalized = ValidateAndNormalizeUri(uri.Trim());
            if ((mediaSegmentCount > 0 && !string.Equals(initSegment, normalized, StringComparison.Ordinal))
                || (initSegment is not null && !string.Equals(initSegment, normalized, StringComparison.Ordinal)))
                throw new ConversionRefusedException("error.m3u8_unsupported", "EXT-X-MAP");
            initSegment = normalized;
        }
    }

    private static Dictionary<string, string> ParseAttributes(ReadOnlySpan<char> span)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        while (i < span.Length)
        {
            while (i < span.Length && span[i] is ' ' or '\t' or ',')
                i++;
            if (i >= span.Length)
                break;

            var keyStart = i;
            while (i < span.Length && span[i] is not ('=' or ','))
                i++;
            var key = span[keyStart..i].Trim().ToString();
            if (i >= span.Length || span[i] != '=')
                continue;
            i++; // skip '='

            string value;
            if (i < span.Length && span[i] == '"')
            {
                i++; // skip opening '"'
                var valStart = i;
                while (i < span.Length && span[i] != '"')
                    i++;
                if (i >= span.Length)
                    throw new ConversionRefusedException("error.m3u8_invalid");
                value = span[valStart..i].ToString();
                i++; // skip closing '"'
                while (i < span.Length && span[i] is ' ' or '\t')
                    i++;
                if (i < span.Length)
                {
                    if (span[i] != ',')
                        throw new ConversionRefusedException("error.m3u8_invalid");
                    i++;
                }
            }
            else
            {
                var valStart = i;
                while (i < span.Length && span[i] != ',')
                    i++;
                value = span[valStart..i].Trim().ToString();
                if (i < span.Length && span[i] == ',')
                    i++;
            }

            if (key.Length > 0)
                attrs[key] = value;
        }
        return attrs;
    }

    /// <summary>
    /// Validates that <paramref name="raw"/> is a relative local path staying inside the playlist's folder, not a URL
    /// scheme, rooted path, Windows drive or UNC path. Returns the percent-decoded, <c>/</c>-normalized relative path,
    /// without the query (<c>?token=…</c>) a playlist saved from a web page still has: the files beside it don't.
    /// </summary>
    internal static string ValidateAndNormalizeUri(string raw)
    {
        if (HasUriScheme(raw))
            throw new ConversionRefusedException("error.m3u8_online");

        if (LooksRooted(raw))
            throw new ConversionRefusedException("error.m3u8_path_outside", raw);

        // Before decoding, so that a "%3F" stays part of the name.
        var query = raw.IndexOf('?');
        var decoded = Uri.UnescapeDataString(query < 0 ? raw : raw[..query]);
        if (string.IsNullOrWhiteSpace(decoded) || decoded.Contains('\0') || LooksRooted(decoded)
            || decoded.EndsWith('/') || decoded.EndsWith('\\'))
            throw new ConversionRefusedException("error.m3u8_path_outside", raw);

        var parts = decoded.Split(['/', '\\']);
        var normalized = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part.Length == 0 || part == ".")
                continue;
            if (part == "..")
            {
                if (normalized.Count == 0)
                    throw new ConversionRefusedException("error.m3u8_path_outside", raw);
                normalized.RemoveAt(normalized.Count - 1);
                continue;
            }
            if (part.Length >= 2 && part[1] == ':')
                throw new ConversionRefusedException("error.m3u8_path_outside", raw);
            normalized.Add(part);
        }

        if (normalized.Count == 0)
            throw new ConversionRefusedException("error.m3u8_path_outside", raw);

        return string.Join('/', normalized);
    }

    /// <summary>
    /// True when <paramref name="uri"/> begins with a URI scheme (<c>http:</c>, <c>https:</c>, <c>ftp:</c>,
    /// <c>data:</c>, any <c>xxx://</c> or RFC 3986 scheme before any path separator) that isn't a Windows drive
    /// letter such as <c>C:\x.ts</c> or <c>C:x.ts</c>.
    /// </summary>
    private static bool HasUriScheme(string uri)
    {
        var colon = -1;
        for (var i = 0; i < uri.Length; i++)
        {
            var c = uri[i];
            if (c is '/' or '\\')
                return false;
            if (c == ':')
            {
                colon = i;
                break;
            }
        }
        if (colon <= 0)
            return false;
        // Single ASCII letter followed by ':' is a Windows drive unless followed by "://".
        if (colon == 1 && char.IsAsciiLetter(uri[0]) && !uri.AsSpan(colon).StartsWith("://", StringComparison.Ordinal))
            return false;
        if (!char.IsAsciiLetter(uri[0]))
            return false;
        for (var i = 1; i < colon; i++)
        {
            var c = uri[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
                return false;
        }
        return true;
    }

    /// <summary>Rooted on any system: <c>/x</c>, <c>\x</c>, <c>\\host\share</c>, or a drive (<c>C:\x</c>, <c>C:x</c>).</summary>
    private static bool LooksRooted(string path) =>
        path.StartsWith('/') || path.StartsWith('\\') || (path.Length >= 2 && path[1] == ':') || Path.IsPathRooted(path);

    /// <summary>The full path of <paramref name="relative"/> under <paramref name="folder"/>, or null when it leaves it.</summary>
    private static string? InFolder(string folder, string relative)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(folder, relative));
            var back = Path.GetRelativePath(folder, full);
            return back == "." || back == ".." || Path.IsPathRooted(back)
                   || back.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                   || back.StartsWith("../", StringComparison.Ordinal)
                ? null
                : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private ResolvedPlaylist ValidateAndResolve(string playlistPath)
    {
        var fullPlaylist = Path.GetFullPath(playlistPath);
        var info = new FileInfo(fullPlaylist);
        if (!info.Exists)
            throw new ConversionRefusedException("error.m3u8_invalid");
        if (info.Length > MaxPlaylistBytes)
            throw new ConversionRefusedException("error.m3u8_too_large", $"{Math.Max(1, MaxPlaylistBytes / (1024 * 1024))} MB");

        string text;
        try
        {
            var bytes = File.ReadAllBytes(fullPlaylist);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                text = StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
            else
                text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new ConversionRefusedException("error.m3u8_invalid");
        }

        var parsed = Parse(text, MaxSegments);
        var folder = Path.GetFullPath(Path.GetDirectoryName(fullPlaylist) ?? ".");
        var resolvedPaths = new List<string>(parsed.Segments.Count);
        long totalBytes = 0;

        foreach (var segment in parsed.Segments)
        {
            var relative = segment.Replace('/', Path.DirectorySeparatorChar);
            var full = InFolder(folder, relative)
                ?? throw new ConversionRefusedException("error.m3u8_path_outside", segment);
            var segInfo = new FileInfo(full);
            if (!segInfo.Exists)
                throw new ConversionRefusedException("error.m3u8_missing_segment", Path.GetFileName(full));
            resolvedPaths.Add(full);
            totalBytes += segInfo.Length;
        }

        if (parsed.InnerFormat == "ts")
        {
            if (!LooksLikeTransportStream(resolvedPaths[0]))
                throw new ConversionRefusedException("error.m3u8_bad_segment", Path.GetFileName(resolvedPaths[0]));
        }
        else
        {
            if (!LooksLikeIsoBmff(resolvedPaths[0]))
                throw new ConversionRefusedException("error.m3u8_bad_segment", Path.GetFileName(resolvedPaths[0]));
            if (resolvedPaths.Count > 1 && !LooksLikeIsoBmff(resolvedPaths[1]))
                throw new ConversionRefusedException("error.m3u8_bad_segment", Path.GetFileName(resolvedPaths[1]));
        }

        return new ResolvedPlaylist(parsed.InnerFormat, resolvedPaths, totalBytes);
    }

    private static bool LooksLikeTransportStream(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[10];
            var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (read == 0)
                return false;
            if (head[0] == 0x47)
                return true;
            // HLS allows an ID3v2 tag before the first MPEG-TS packet (RFC 8216 §3).
            if (read == 10 && head[0] == (byte)'I' && head[1] == (byte)'D' && head[2] == (byte)'3'
                && (head[6] & 0x80) == 0 && (head[7] & 0x80) == 0 && (head[8] & 0x80) == 0 && (head[9] & 0x80) == 0)
            {
                var tagSize = ((head[6] & 0x7F) << 21) | ((head[7] & 0x7F) << 14) | ((head[8] & 0x7F) << 7) | (head[9] & 0x7F);
                var hasFooter = (head[5] & 0x10) != 0;
                var nextPos = 10L + tagSize + (hasFooter ? 10L : 0L);
                if (nextPos < stream.Length)
                {
                    stream.Position = nextPos;
                    return stream.ReadByte() == 0x47;
                }
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool LooksLikeIsoBmff(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < 8)
                return false;
            var box = MovieBoxes.ReadHeader(stream);
            return KnownTopLevelBoxes.Contains(box.Type);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or OverflowException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed record ResolvedPlaylist(string InnerFormat, IReadOnlyList<string> SegmentPaths, long TotalBytes);
}
