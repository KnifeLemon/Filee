// Album art for audio formats FFmpeg cannot write a picture stream into. Ogg (Vorbis, Opus) keeps the picture as a
// METADATA_BLOCK_PICTURE comment: a FLAC picture block in base64, which FFmpeg writes like any other tag when it comes
// from an ffmetadata file. Matroska audio keeps it as a cover.jpg / cover.png attachment.

using System.Buffers.Binary;
using System.Text;
using ImageMagick;

namespace Filee.Engines.Media;

/// <summary>Extra inputs that carry the source's cover into the output (see <see cref="CoverArt"/>).</summary>
/// <param name="MetadataFile">ffmpeg metadata file with the source's tags and the picture comment (Ogg).</param>
/// <param name="AttachmentFile">The picture to attach (Matroska).</param>
/// <param name="AttachmentMime">MIME type of <paramref name="AttachmentFile"/>.</param>
/// <param name="ExternalCoverFile">Extracted cover image passed as an extra picture input when FFmpeg couldn't read the source's.</param>
internal sealed record CoverExtras(string? MetadataFile, string? AttachmentFile, string? AttachmentMime, string? ExternalCoverFile = null);

internal static class CoverArt
{
    /// <summary>Maximum size of an embedded cover recovered from a source stream or metadata block.</summary>
    internal const int MaxCoverBytes = 16 * 1024 * 1024;

    /// <summary>Targets whose cover is a METADATA_BLOCK_PICTURE comment.</summary>
    public static bool AsComment(string target) => target is "ogg" or "opus";

    /// <summary>Targets whose cover is an attached file.</summary>
    public static bool AsAttachment(string target) => target is "mka";

    /// <summary>Targets that keep a cover picture, either as a picture stream, comment or attachment.</summary>
    public static bool KeepsCover(string target) => MediaEncoding.CoverTargets.Contains(target) || AsComment(target) || AsAttachment(target);

    /// <summary>
    /// Extracts the cover (stream <paramref name="stream"/>) of <paramref name="input"/> and prepares what
    /// <paramref name="target"/> needs to carry it. Non-JPEG/PNG covers (WebP, BMP, GIF, TIFF) are re-encoded to JPEG.
    /// Null when the target doesn't need it or anything fails: the file is then converted without its cover rather than
    /// not at all.
    /// </summary>
    public static async Task<CoverExtras?> PrepareAsync(string ffmpeg, string input, int stream, string target, string workDirectory,
        CancellationToken cancellationToken, string? codec = null)
    {
        if (!AsComment(target) && !AsAttachment(target))
            return null;
        try
        {
            var folder = CreateWorkFolder(workDirectory);
            var raw = Path.Combine(folder, "cover.bin");
            string[] videoCodec = codec is null or "mjpeg" or "png"
                ? ["-c", "copy"]
                : ["-c:v", "mjpeg", "-q:v", "2", "-pix_fmt", "yuvj420p"];
            if (!await RunAsync(ffmpeg, ["-i", input, "-map", $"0:{stream}", .. videoCodec, "-frames:v", "1", "-f", "image2", raw], cancellationToken))
                return null;
            var image = await File.ReadAllBytesAsync(raw, cancellationToken);
            return await PrepareImageAsync(ffmpeg, input, image, target, folder, cancellationToken, raw);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MagickException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Prepares already-extracted JPEG/PNG cover bytes (from <see cref="ExtractRawAsync"/> or
    /// <see cref="FlacPicture.ReadCover"/>) for any target that keeps covers: a side picture input for stream targets,
    /// an attachment for Matroska, or an ffmetadata file with <c>METADATA_BLOCK_PICTURE</c> for Ogg/Opus.
    /// </summary>
    public static async Task<CoverExtras?> PrepareAsync(string ffmpeg, string input, byte[] image, string target, string workDirectory,
        CancellationToken cancellationToken)
    {
        if (!KeepsCover(target) || MimeOf(image) is null)
            return null;
        try
        {
            // A picture without a readable header would stop FFmpeg's whole conversion: go on without it.
            var size = new MagickImageInfo(image);
            if (size.Width == 0 || size.Height == 0)
                return null;
            return await PrepareImageAsync(ffmpeg, input, image, target, CreateWorkFolder(workDirectory), cancellationToken, existingFile: null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MagickException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Copies the raw packet of an undecodable cover stream (<paramref name="stream"/>) out of <paramref name="input"/>
    /// without decoding it, caps it at <see cref="MaxCoverBytes"/>, sniffs JPEG/PNG via <see cref="MimeOf"/>, and
    /// checks that the image header has valid dimensions. Returns null when extraction fails or the payload is not a
    /// valid JPEG or PNG.
    /// </summary>
    public static async Task<byte[]?> ExtractRawAsync(string ffmpeg, string input, int stream, string workDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? folder = null;
        try
        {
            folder = CreateWorkFolder(workDirectory);
            var raw = Path.Combine(folder, "cover.bin");
            // image2pipe writes the single raw packet without requiring probed video dimensions (unlike -f data, which
            // fails with "dimensions not set" on an undecodable attached_pic stream).
            if (!await RunAsync(ffmpeg, ["-i", input, "-map", $"0:{stream}", "-c", "copy", "-frames:v", "1", "-f", "image2pipe", raw], cancellationToken))
                return null;
            var file = new FileInfo(raw);
            if (!file.Exists || file.Length == 0 || file.Length > MaxCoverBytes)
                return null;
            // Sniff the first bytes before allocating the full buffer so large non-image payloads are rejected cheaply.
            var header = new byte[(int)Math.Min(file.Length, 9)];
            await using (var fs = new FileStream(raw, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (await fs.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken) < header.Length
                    || MimeOf(header) is null)
                    return null;
            }
            var image = await File.ReadAllBytesAsync(raw, cancellationToken);
            var imageInfo = new MagickImageInfo(image);
            return imageInfo.Width > 0 && imageInfo.Height > 0 ? image : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MagickException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (folder is not null)
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static string CreateWorkFolder(string workDirectory)
    {
        var folder = Path.Combine(workDirectory, "cover-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static async Task<CoverExtras?> PrepareImageAsync(string ffmpeg, string input, byte[] image, string target, string folder,
        CancellationToken cancellationToken, string? existingFile)
    {
        var mime = MimeOf(image);
        if (mime is null)
            return null;
        var picture = Path.Combine(folder, mime == "image/png" ? "cover.png" : "cover.jpg");
        if (existingFile is not null)
            File.Move(existingFile, picture);
        else if (MediaEncoding.CoverTargets.Contains(target) || AsAttachment(target))
            await File.WriteAllBytesAsync(picture, image, cancellationToken);

        if (MediaEncoding.CoverTargets.Contains(target))
            return new CoverExtras(null, null, null, picture);

        if (AsAttachment(target))
            return new CoverExtras(null, picture, mime);

        // The source's own tags (title, artist, …) go into the same file: the output takes its tags from it.
        var metadata = Path.Combine(folder, "metadata.txt");
        if (!await RunAsync(ffmpeg, ["-i", input, "-f", "ffmetadata", metadata], cancellationToken))
            return null;
        var info = new MagickImageInfo(image);
        var line = "METADATA_BLOCK_PICTURE=" + Escape(PictureBlock(image, mime, (int)info.Width, (int)info.Height));
        var lines = (await File.ReadAllLinesAsync(metadata, cancellationToken)).ToList();
        lines.Insert(Math.Min(1, lines.Count), line); // global tags come right after ";FFMETADATA1"
        await File.WriteAllTextAsync(metadata, string.Join('\n', lines) + "\n", new UTF8Encoding(false), cancellationToken);
        return new CoverExtras(metadata, null, null);
    }

    /// <summary>
    /// A FLAC METADATA_BLOCK_PICTURE (front cover) in base64, as Ogg comments carry it: big-endian picture type,
    /// MIME type, description, width, height, colour depth, palette size and the image itself.
    /// </summary>
    internal static string PictureBlock(byte[] image, string mime, int width, int height)
    {
        var mimeBytes = Encoding.ASCII.GetBytes(mime);
        var block = new byte[4 * 8 + mimeBytes.Length + image.Length];
        var at = 0;
        void Int(int value)
        {
            BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(at), value);
            at += 4;
        }
        Int(3); // front cover
        Int(mimeBytes.Length);
        mimeBytes.CopyTo(block, at);
        at += mimeBytes.Length;
        Int(0); // no description
        Int(width);
        Int(height);
        Int(24); // colour depth
        Int(0); // not indexed
        Int(image.Length);
        image.CopyTo(block, at);
        return Convert.ToBase64String(block);
    }

    /// <summary>ffmetadata escaping: '=', ';', '#', '\' and line breaks get a backslash.</summary>
    internal static string Escape(string value)
    {
        var text = new StringBuilder(value.Length + 16);
        foreach (var c in value)
        {
            if (c is '=' or ';' or '#' or '\\' or '\n')
                text.Append('\\');
            text.Append(c);
        }
        return text.ToString();
    }

    /// <summary>JPEG or PNG by their first bytes; null for anything else.</summary>
    internal static string? MimeOf(ReadOnlySpan<byte> image) =>
        image.Length > 4 && image[0] == 0xFF && image[1] == 0xD8 ? "image/jpeg"
        : image.Length > 8 && image[0] == 0x89 && image[1] == (byte)'P' && image[2] == (byte)'N' && image[3] == (byte)'G' ? "image/png"
        : null;

    private static async Task<bool> RunAsync(string ffmpeg, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await FfmpegRunner.RunAsync(ffmpeg, [.. MediaEncoding.Common, .. arguments], null, cancellationToken);
        return result.ExitCode == 0;
    }
}
