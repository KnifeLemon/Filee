// Adds, replaces or removes the cover picture of MP3, M4A and FLAC files (#2260). Only the picture's own bytes in the
// tag change: every other tag, the lyrics, the chapters and the sound are copied as they are. FFmpeg isn't used, because
// even with stream copy it writes the tags anew and leaves out what it doesn't know (an M4A's iTunSMPB, for example).

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using ImageMagick;

namespace Filee.Engines.Media;

/// <summary>A cover picture made ready once and used for every song of an album.</summary>
/// <param name="Bytes">The JPEG or PNG file to embed.</param>
/// <param name="MimeType"><c>image/jpeg</c> or <c>image/png</c>.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
public sealed record PreparedCover(byte[] Bytes, string MimeType, int Width, int Height)
{
    /// <summary>Source picture width in pixels, after orientation and before shrinking.</summary>
    public int SourceWidth { get; init; } = Width;

    /// <summary>Source picture height in pixels, after orientation and before shrinking.</summary>
    public int SourceHeight { get; init; } = Height;

    /// <summary>Whether the picture was larger than <see cref="CoverEditor.MaxSide"/> and shrunk to fit.</summary>
    public bool Shrunk => Math.Max(SourceWidth, SourceHeight) > CoverEditor.MaxSide;
}

/// <summary>A cover picture read from an audio file's tag.</summary>
/// <param name="Bytes">The JPEG or PNG image bytes, or empty when the picture could not be read as JPEG or PNG.</param>
/// <param name="Format"><c>JPG</c>, <c>PNG</c>, or empty.</param>
/// <param name="Width">Width in pixels, or 0 when unreadable.</param>
/// <param name="Height">Height in pixels, or 0 when unreadable.</param>
public sealed record EmbeddedCover(byte[] Bytes, string Format, int Width, int Height);

/// <summary>Writes copies of MP3, M4A and FLAC files with another cover, or without one.</summary>
public static class CoverEditor
{
    /// <summary>The longest side of an embedded cover: a larger picture would add several MB to every song.</summary>
    public const int MaxSide = 1500;

    /// <summary>A FLAC block's size has 24 bits; the rest is for the block's own fields.</summary>
    private const int MaxBytes = CoverArt.MaxCoverBytes - 1024;

    private const int FrontCover = 3;
    private const int OtherPicture = 0;

    /// <summary>File extensions (without dot) whose cover can be changed.</summary>
    public static IReadOnlyList<string> Extensions { get; } = ["mp3", "m4a", "flac"];

    /// <summary>
    /// Reads the picture at <paramref name="picturePath"/>. A JPEG or PNG of up to <see cref="MaxSide"/> pixels stays as it
    /// is, unless it is turned by its orientation tag or CMYK; anything else becomes a JPEG (the first frame, on white
    /// where it was transparent), shrunk when it is larger.
    /// </summary>
    /// <exception cref="ConversionRefusedException">It isn't a picture of a supported type.</exception>
    /// <exception cref="InvalidDataException">The picture is damaged.</exception>
    public static async Task<PreparedCover> PrepareAsync(string picturePath, CancellationToken cancellationToken = default)
    {
        var source = await File.ReadAllBytesAsync(picturePath, cancellationToken);
        try
        {
            // Magick reads far more than pictures (SVG, PDF, scripts of its own).
            if (new MagickImageInfo(source).Format is not (MagickFormat.Jpeg or MagickFormat.Jpg or MagickFormat.Png or MagickFormat.Png8
                or MagickFormat.Png24 or MagickFormat.Png32 or MagickFormat.Png48 or MagickFormat.Png64 or MagickFormat.Png00
                or MagickFormat.WebP or MagickFormat.Bmp or MagickFormat.Bmp2 or MagickFormat.Bmp3 or MagickFormat.Gif
                or MagickFormat.Gif87 or MagickFormat.Tif or MagickFormat.Tiff or MagickFormat.Tiff64))
                throw new ConversionRefusedException("error.unsupported_source", Path.GetFileName(picturePath));
            return await Task.Run(() => Prepare(source), cancellationToken);
        }
        catch (MagickException ex)
        {
            throw new InvalidDataException("The picture can't be read.", ex);
        }
    }

    private static PreparedCover Prepare(byte[] source)
    {
        using var image = new MagickImage(source, new MagickReadSettings { FrameIndex = 0, FrameCount = 1 });
        // Players often ignore a photo's orientation and can't show CMYK, so such a picture is written anew.
        if (CoverArt.MimeOf(source) is { } mime && Math.Max(image.Width, image.Height) <= MaxSide && source.Length <= MaxBytes
            && image.Orientation is (Orientation.Undefined or Orientation.TopLeft) && image.ColorSpace != ColorSpace.CMYK)
            return new PreparedCover(source, mime, (int)image.Width, (int)image.Height);
        image.AutoOrient();
        image.ResetPage();
        var (sourceWidth, sourceHeight) = ((int)image.Width, (int)image.Height);
        image.BackgroundColor = MagickColors.White;
        image.Alpha(AlphaAction.Remove);
        if (image.ColorSpace == ColorSpace.CMYK)
            image.ColorSpace = ColorSpace.sRGB;
        image.Resize(new MagickGeometry(MaxSide, MaxSide) { Greater = true });
        image.Quality = 90;
        return new PreparedCover(image.ToByteArray(MagickFormat.Jpeg), "image/jpeg", (int)image.Width, (int)image.Height)
        {
            SourceWidth = sourceWidth,
            SourceHeight = sourceHeight,
        };
    }

    /// <summary>
    /// Reads the cover picture of an MP3, M4A or FLAC file without reading its sound: the front cover first, else the
    /// first picture. Returns null when the file holds no picture at all.
    /// </summary>
    /// <inheritdoc cref="SetAsync" path="/exception"/>
    public static async Task<EmbeddedCover?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var input = Path.GetFullPath(path);
        Func<Stream, CancellationToken, Task<EmbeddedCover?>> read = Path.GetExtension(input).ToLowerInvariant() switch
        {
            ".mp3" => ReadMp3Async,
            ".m4a" => ReadM4aAsync,
            ".flac" => ReadFlacAsync,
            _ => throw new ConversionRefusedException("error.unsupported_source", Path.GetFileName(input)),
        };
        try
        {
            await using var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            return await read(source, cancellationToken);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The audio file is cut short.", ex);
        }
    }

    private static EmbeddedCover DescribeEmbedded(byte[] bytes)
    {
        if (CoverArt.MimeOf(bytes) is not { } mime)
            return new([], "", 0, 0);
        var format = mime == "image/png" ? "PNG" : "JPG";
        try
        {
            var info = new MagickImageInfo(bytes);
            return new(bytes, format, (int)info.Width, (int)info.Height);
        }
        catch (MagickException)
        {
            return new(bytes, format, 0, 0);
        }
    }

    /// <summary>
    /// Writes a copy of <paramref name="inputPath"/> with <paramref name="cover"/> as its front cover. Other pictures in the
    /// file (back cover, artist) stay.
    /// </summary>
    /// <exception cref="ConversionRefusedException">The file isn't an MP3, M4A or FLAC.</exception>
    /// <exception cref="InvalidDataException">The file is damaged or its tag is of an unknown kind.</exception>
    public static Task SetAsync(string inputPath, string outputPath, PreparedCover cover, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cover);
        return EditAsync(inputPath, outputPath, cover, cancellationToken);
    }

    /// <summary>Writes a copy of <paramref name="inputPath"/> without any picture.</summary>
    /// <inheritdoc cref="SetAsync" path="/exception"/>
    public static Task RemoveAsync(string inputPath, string outputPath, CancellationToken cancellationToken = default) =>
        EditAsync(inputPath, outputPath, null, cancellationToken);

    private static async Task EditAsync(string inputPath, string outputPath, PreparedCover? cover, CancellationToken cancellationToken)
    {
        var input = Path.GetFullPath(inputPath);
        var output = Path.GetFullPath(outputPath);
        if (string.Equals(input, output, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The original is never changed.", nameof(outputPath));
        Func<Stream, Stream, PreparedCover?, CancellationToken, Task> edit = Path.GetExtension(input).ToLowerInvariant() switch
        {
            ".mp3" => EditMp3Async,
            ".m4a" => EditM4aAsync,
            ".flac" => EditFlacAsync,
            _ => throw new ConversionRefusedException("error.unsupported_source", Path.GetFileName(input)),
        };

        // A name of its own: the output folder is the user's.
        var temp = Path.Combine(Path.GetDirectoryName(output)!, $".{Path.GetFileName(output)}.{Guid.NewGuid().ToString("N")[..8]}.filee-tmp");
        try
        {
            await using (var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await edit(source, target, cover, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: true);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The audio file is cut short.", ex);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// The parts of a tag with the cover changed. Without <paramref name="added"/> every picture goes. With it, the front
    /// cover is replaced (or, when none is marked as such, a picture of the type "other", which many programs write for
    /// it); a new one goes before the other pictures, since players show the first.
    /// </summary>
    /// <param name="parts">The tag's parts with their picture type: null for anything else, -1 for an unknown one.</param>
    /// <param name="added">The new cover's part, or null.</param>
    private static List<T> WithCover<T>(List<(T Part, int? Picture)> parts, T? added) where T : class
    {
        if (added is null)
            return [.. parts.Where(p => p.Picture is null).Select(p => p.Part)];
        var replaced = parts.Any(p => p.Picture == FrontCover) ? FrontCover : OtherPicture;
        var first = parts.FindIndex(p => p.Picture is not null);
        var old = parts.FindIndex(p => p.Picture == replaced);
        // Only one "other" picture stands for the cover; the file may hold more of them.
        var result = parts.Where((p, i) => replaced == FrontCover ? p.Picture != FrontCover : i != old).Select(p => p.Part).ToList();
        result.Insert(first < 0 ? result.Count : first, added);
        return result;
    }

    // ───────── MP3: ID3v2 ─────────

    private static async Task<(bool HasTag, byte MinorVersion, byte Version, byte Flags, byte[] Tag, long Sound)> ReadMp3TagAsync(
        Stream source, CancellationToken cancellationToken)
    {
        var header = new byte[10];
        var hasTag = await source.ReadAtLeastAsync(header, 10, throwOnEndOfStream: false, cancellationToken) == 10
            && header.AsSpan(0, 3).SequenceEqual("ID3"u8);
        byte version = 3, flags = 0;
        long sound = 0;
        byte[] tag = [];
        if (hasTag)
        {
            (version, flags) = (header[3], header[5]);
            if (version is < 2 or > 4 || header.AsSpan(6).ContainsAnyInRange((byte)0x80, (byte)0xFF))
                throw new InvalidDataException("Unknown ID3 tag.");
            var tagSize = SyncSafe(header.AsSpan(6));
            if (tagSize > source.Length - 10)
                throw new InvalidDataException("The audio file is cut short.");
            tag = new byte[tagSize];
            await source.ReadExactlyAsync(tag, cancellationToken);
            sound = 10 + tag.Length + (version == 4 && (flags & 0x10) != 0 ? 10 : 0); // a footer repeats the header
        }
        await RequireMpegAsync(source, sound, cancellationToken);
        return (hasTag, hasTag ? header[4] : (byte)0, version, flags, tag, sound);
    }

    private static async Task<EmbeddedCover?> ReadMp3Async(Stream source, CancellationToken cancellationToken)
    {
        var (hasTag, _, version, flags, tag, _) = await ReadMp3TagAsync(source, cancellationToken);
        if (!hasTag)
            return null;
        var (frames, _) = ParseId3(tag, version, ref flags);
        var chosen = frames.FirstOrDefault(f => f.Picture == FrontCover);
        if (chosen.Frame is null)
            chosen = frames.FirstOrDefault(f => f.Picture is not null);
        if (chosen.Frame is null)
            return null;
        return DescribeEmbedded(ExtractId3Picture(chosen.Frame, version, tagUnsync: version == 4 && (flags & 0x80) != 0));
    }

    private static async Task EditMp3Async(Stream source, Stream target, PreparedCover? cover, CancellationToken cancellationToken)
    {
        var (_, minor, version, flags, tag, sound) = await ReadMp3TagAsync(source, cancellationToken);
        var edited = EditId3(tag, version, ref flags, cover);
        if (edited.Length > 0)
        {
            if (edited.Length >= 1 << 28)
                throw new InvalidDataException("The ID3 tag is too large.");
            await target.WriteAsync((byte[])[.. "ID3"u8, version, minor, flags, .. SyncSafe(edited.Length)], cancellationToken);
            await target.WriteAsync(edited, cancellationToken);
        }
        source.Position = sound;
        await source.CopyToAsync(target, cancellationToken);
    }

    /// <summary>Refuses a file that only has the name of an MP3: no MPEG frame starts near its beginning.</summary>
    private static async Task RequireMpegAsync(Stream source, long at, CancellationToken cancellationToken)
    {
        source.Position = Math.Min(at, source.Length);
        var start = new byte[64 * 1024];
        var read = await source.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken);
        for (var i = 0; i + 2 < read && !start.AsSpan(0, 4).SequenceEqual("RIFF"u8); i++)
        {
            // Sync bits, Layer III, and neither a reserved version, bit rate nor sample rate.
            if (start[i] == 0xFF && (start[i + 1] & 0xE6) == 0xE2 && (start[i + 1] & 0x18) != 0x08
                && (start[i + 2] & 0xF0) != 0xF0 && (start[i + 2] & 0x0C) != 0x0C)
                return;
        }
        throw new InvalidDataException("This isn't an MP3 file.");
    }

    /// <summary>Parses an ID3v2 tag's body into its frames, updating <paramref name="flags"/> as the writer needs.</summary>
    private static (List<(byte[] Frame, int? Picture)> Frames, bool PlainSizes) ParseId3(byte[] tag, byte version, ref byte flags)
    {
        // Before 2.4, unsynchronisation (a zero after every FF) runs over the whole tag; from 2.4 on, over each frame.
        if (version < 4 && (flags & 0x80) != 0)
        {
            tag = Synchronise(tag);
            flags &= 0x7F;
        }
        var start = 0;
        if ((flags & 0x40) != 0)
        {
            if (version == 2 || tag.Length < 4)
                throw new InvalidDataException("Unknown ID3 tag.");
            // The extended header holds a checksum and the padding's size, both out of date after a change.
            start = version == 4 ? SyncSafe(tag) : checked(4 + (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(tag), int.MaxValue - 4));
            if (start > tag.Length)
                throw new InvalidDataException("The ID3 tag is damaged.");
        }
        flags &= 0xAF; // no extended header, no footer

        // iTunes once wrote the sizes of a 2.4 tag the 2.3 way.
        var plainSizes = version == 3;
        var frames = ReadFrames(tag.AsSpan(start), version, plainSizes);
        if (frames is null && version == 4)
            frames = ReadFrames(tag.AsSpan(start), version, plainSizes = true);
        if (frames is null)
            throw new InvalidDataException("The ID3 tag is damaged.");
        return (frames, plainSizes);
    }

    /// <summary>The frames of an ID3v2 tag (without its header) with the cover changed, and the header flags they need.</summary>
    internal static byte[] EditId3(byte[] tag, byte version, ref byte flags, PreparedCover? cover)
    {
        var (frames, plainSizes) = ParseId3(tag, version, ref flags);
        var added = cover is null ? null : PictureFrame(cover, version, plainSizes, unsynchronised: version == 4 && (flags & 0x80) != 0);
        return [.. WithCover(frames, added).SelectMany(f => f)];
    }

    /// <summary>Extracts the raw image bytes from an APIC or PIC frame, or empty when compressed, encrypted or malformed.</summary>
    private static byte[] ExtractId3Picture(ReadOnlySpan<byte> frame, byte version, bool tagUnsync)
    {
        if (version == 2)
        {
            // Header (6), encoding (1), 3-letter format (3), picture type (1), description, image bytes.
            if (frame.Length <= 11)
                return [];
            var afterDesc = SkipId3String(frame[11..], frame[6]);
            return afterDesc < 0 ? [] : frame[(11 + afterDesc)..].ToArray();
        }
        if (frame.Length < 10)
            return [];
        var flags = frame[9];
        if ((flags & (version == 3 ? 0xC0 : 0x0C)) != 0)
            return [];
        var skip = version == 3 ? ((flags & 0x20) != 0 ? 1 : 0) : ((flags & 0x40) != 0 ? 1 : 0) + ((flags & 0x01) != 0 ? 4 : 0);
        var body = frame[10..];
        if (body.Length <= skip)
            return [];
        var payload = body[skip..];
        if (version == 4 && ((flags & 0x02) != 0 || tagUnsync))
            payload = Synchronise(payload);
        if (payload.Length < 2)
            return [];
        var mimeEnd = payload[1..].IndexOf((byte)0);
        if (mimeEnd < 0)
            return [];
        var descStart = 1 + mimeEnd + 1 + 1; // encoding, MIME, null, picture type
        if (descStart >= payload.Length)
            return [];
        var after = SkipId3String(payload[descStart..], payload[0]);
        return after < 0 ? [] : payload[(descStart + after)..].ToArray();
    }

    /// <summary>Bytes consumed by a null-terminated ID3 string (including its terminator), or -1 if missing/unknown encoding.</summary>
    private static int SkipId3String(ReadOnlySpan<byte> data, byte encoding)
    {
        if (encoding is 0 or 3)
        {
            var end = data.IndexOf((byte)0);
            return end < 0 ? -1 : end + 1;
        }
        if (encoding is 1 or 2)
        {
            for (var i = 0; i + 1 < data.Length; i += 2)
                if (data[i] == 0 && data[i + 1] == 0)
                    return i + 2;
        }
        return -1;
    }

    /// <summary>The frames with their headers, or null when the tag can't be read with these sizes.</summary>
    private static List<(byte[] Frame, int? Picture)>? ReadFrames(ReadOnlySpan<byte> tag, byte version, bool plainSizes)
    {
        var (idLength, headerLength) = version == 2 ? (3, 6) : (4, 10);
        var frames = new List<(byte[], int?)>();
        var at = 0;
        while (at + headerLength <= tag.Length && tag[at] != 0)
        {
            var id = tag.Slice(at, idLength);
            foreach (var c in id)
            {
                // A 2.3 tag may hold a 2.2 name, padded with a space or zero.
                if (!char.IsAsciiLetterUpper((char)c) && !char.IsAsciiDigit((char)c) && c is not ((byte)' ' or 0))
                    return null;
            }
            var bytes = tag.Slice(at + idLength, idLength);
            if (version == 4 && !plainSizes && bytes.ContainsAnyInRange((byte)0x80, (byte)0xFF))
                return null;
            long size = version == 2 ? bytes[0] << 16 | bytes[1] << 8 | bytes[2]
                : plainSizes ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : SyncSafe(bytes);
            if (at + headerLength + size > tag.Length)
                return null;
            var frame = tag.Slice(at, headerLength + (int)size);
            frames.Add((frame.ToArray(), id.SequenceEqual("APIC"u8) || id.SequenceEqual("PIC"u8) ? PictureType(frame, version) : null));
            at += frame.Length;
        }
        // What follows the last frame is padding.
        return tag[at..].ContainsAnyExcept((byte)0) && at + headerLength <= tag.Length ? null : frames;
    }

    /// <summary>The picture type of an APIC or PIC frame; -1 when it is compressed, encrypted or damaged.</summary>
    private static int PictureType(ReadOnlySpan<byte> frame, byte version)
    {
        if (version == 2)
            return frame.Length > 10 ? frame[10] : -1; // encoding, then three letters for the format
        var flags = frame[9];
        if ((flags & (version == 3 ? 0xC0 : 0x0C)) != 0)
            return -1;
        var skip = version == 3 ? ((flags & 0x20) != 0 ? 1 : 0) : ((flags & 0x40) != 0 ? 1 : 0) + ((flags & 0x01) != 0 ? 4 : 0);
        var body = frame[10..];
        if (body.Length <= skip + 1)
            return -1;
        var mime = body[(skip + 1)..];
        var end = mime.IndexOf((byte)0);
        return end >= 0 && end + 1 < mime.Length ? mime[end + 1] : -1;
    }

    private static byte[] PictureFrame(PreparedCover cover, byte version, bool plainSizes, bool unsynchronised)
    {
        // Latin-1, the type, no description.
        if (version == 2)
        {
            byte[] old = [0, .. cover.MimeType == "image/png" ? "PNG"u8 : "JPG"u8, FrontCover, 0, .. cover.Bytes];
            return [.. "PIC"u8, (byte)(old.Length >> 16), (byte)(old.Length >> 8), (byte)old.Length, .. old];
        }
        byte[] body = [0, .. Encoding.ASCII.GetBytes(cover.MimeType), 0, FrontCover, 0, .. cover.Bytes];
        byte format = 0;
        if (unsynchronised)
        {
            body = [.. SyncSafe(body.Length), .. Unsynchronise(body)];
            format = 0x03; // unsynchronised, with the length it had before
        }
        return [.. "APIC"u8, .. plainSizes ? MovieBoxes.U32((uint)body.Length) : SyncSafe(body.Length), 0, format, .. body];
    }

    private static byte[] Synchronise(ReadOnlySpan<byte> data)
    {
        var result = new List<byte>(data.Length);
        for (var i = 0; i < data.Length; i++)
        {
            result.Add(data[i]);
            if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0)
                i++;
        }
        return [.. result];
    }

    private static byte[] Unsynchronise(ReadOnlySpan<byte> data)
    {
        var result = new List<byte>(data.Length + data.Length / 64);
        for (var i = 0; i < data.Length; i++)
        {
            result.Add(data[i]);
            if (data[i] == 0xFF && (i + 1 == data.Length || data[i + 1] is 0 or >= 0xE0))
                result.Add(0);
        }
        return [.. result];
    }

    /// <summary>A size of four bytes with seven bits each.</summary>
    private static int SyncSafe(ReadOnlySpan<byte> bytes) =>
        (bytes[0] & 0x7F) << 21 | (bytes[1] & 0x7F) << 14 | (bytes[2] & 0x7F) << 7 | bytes[3] & 0x7F;

    private static byte[] SyncSafe(int size) => [(byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F)];

    // ───────── FLAC: metadata blocks ─────────

    private sealed record FlacBlock(int Type, byte[] Data);

    private static async Task<List<(FlacBlock Block, int? Picture)>> ReadFlacBlocksAsync(Stream source, CancellationToken cancellationToken)
    {
        const int pictureBlock = 6;
        var header = new byte[4];
        await source.ReadExactlyAsync(header, cancellationToken);
        if (!header.AsSpan().SequenceEqual("fLaC"u8))
            throw new InvalidDataException("This isn't a FLAC file.");
        var blocks = new List<(FlacBlock, int?)>();
        do
        {
            await source.ReadExactlyAsync(header, cancellationToken);
            var length = header[1] << 16 | header[2] << 8 | header[3];
            if (length > source.Length - source.Position)
                throw new InvalidDataException("The audio file is cut short.");
            var data = new byte[length];
            await source.ReadExactlyAsync(data, cancellationToken);
            var type = header[0] & 0x7F;
            blocks.Add((new(type, data), type != pictureBlock ? null : data.Length < 4 ? -1 : BinaryPrimitives.ReadInt32BigEndian(data)));
        }
        while ((header[0] & 0x80) == 0);
        return blocks;
    }

    private static async Task<EmbeddedCover?> ReadFlacAsync(Stream source, CancellationToken cancellationToken)
    {
        var blocks = await ReadFlacBlocksAsync(source, cancellationToken);
        var chosen = blocks.FirstOrDefault(b => b.Picture == FrontCover);
        if (chosen.Block is null)
            chosen = blocks.FirstOrDefault(b => b.Picture is not null);
        if (chosen.Block is null)
            return null;
        return DescribeEmbedded(ExtractFlacPicture(chosen.Block.Data));
    }

    private static byte[] ExtractFlacPicture(ReadOnlySpan<byte> data)
    {
        // Picture type (4), MIME length + MIME, description length + description, dimensions/depth/colours (16), data length + bytes.
        if (data.Length < 8)
            return [];
        long at = 8 + (long)BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (at + 4 > data.Length)
            return [];
        at += 4 + (long)BinaryPrimitives.ReadUInt32BigEndian(data[(int)at..]);
        if (at + 20 > data.Length)
            return [];
        var dataLength = (long)BinaryPrimitives.ReadUInt32BigEndian(data[(int)(at + 16)..]);
        at += 20;
        if (dataLength == 0 || at + dataLength > data.Length)
            return [];
        return data.Slice((int)at, (int)dataLength).ToArray();
    }

    private static async Task EditFlacAsync(Stream source, Stream target, PreparedCover? cover, CancellationToken cancellationToken)
    {
        const int pictureBlock = 6;
        var blocks = await ReadFlacBlocksAsync(source, cancellationToken);
        var added = cover is null ? null
            : new FlacBlock(pictureBlock, Convert.FromBase64String(CoverArt.PictureBlock(cover.Bytes, cover.MimeType, cover.Width, cover.Height)));
        var edited = WithCover(blocks, added);
        await target.WriteAsync("fLaC"u8.ToArray(), cancellationToken);
        for (var i = 0; i < edited.Count; i++)
        {
            var (type, data) = edited[i];
            var last = i == edited.Count - 1 ? 0x80 : 0;
            await target.WriteAsync((byte[])[(byte)(type | last), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length], cancellationToken);
            await target.WriteAsync(data, cancellationToken);
        }
        await source.CopyToAsync(target, cancellationToken);
    }

    // ───────── M4A: moov/udta/meta/ilst/covr ─────────

    private static (MovieBox Moov, byte[] Payload) ReadM4aMovie(Stream source)
    {
        while (source.Position < source.Length)
        {
            var box = MovieBoxes.ReadHeader(source);
            // Fragments hold positions of their own, in boxes this doesn't correct.
            if (box.Type == "moof")
                throw new InvalidDataException("A fragmented M4A file can't be changed.");
            source.Position = box.End;
        }
        // Covers count towards its size.
        return MovieBoxes.ReadMovieHeader(source, 256 * 1024 * 1024);
    }

    private static Task<EmbeddedCover?> ReadM4aAsync(Stream source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (_, payload) = ReadM4aMovie(source);
        var udta = FindChild(payload, 0, "udta");
        var meta = udta is null ? null : FindChild(udta, 0, "meta");
        var ilst = meta is null ? null : FindChild(meta, MetaChildOffset(meta), "ilst");
        var covr = ilst is null ? null : FindChild(ilst, 0, "covr");
        var data = covr is null ? null : FindChild(covr, 0, "data");
        if (data is null)
            return Task.FromResult<EmbeddedCover?>(null);
        return Task.FromResult<EmbeddedCover?>(data.Length <= 8 ? new([], "", 0, 0) : DescribeEmbedded(data[8..]));
    }

    private static async Task EditM4aAsync(Stream source, Stream target, PreparedCover? cover, CancellationToken cancellationToken)
    {
        var (moov, payload) = ReadM4aMovie(source);
        var edited = EditMovie(payload, cover);
        ShiftChunks(edited, moov.End, 8L + edited.Length - moov.Length);

        source.Position = 0;
        await MovieBoxes.CopyRangeAsync(source, target, moov.Start, cancellationToken);
        await target.WriteAsync(MovieBoxes.Box("moov", edited), cancellationToken);
        source.Position = moov.End;
        await source.CopyToAsync(target, cancellationToken);
    }

    private static int MetaChildOffset(ReadOnlySpan<byte> meta) =>
        // A QuickTime file's "meta" has no version and flags in front of its boxes.
        meta.Length >= 8 && meta.Slice(4, 4).SequenceEqual("hdlr"u8) ? 0 : 4;

    private static byte[]? FindChild(byte[] parent, int skip, string type)
    {
        using var stream = new MemoryStream(parent);
        stream.Position = Math.Min(skip, parent.Length);
        while (stream.Length - stream.Position >= 8)
        {
            var box = MovieBoxes.ReadHeader(stream);
            if (box.Type == type)
                return parent[(int)(box.Start + box.HeaderLength)..(int)box.End];
            stream.Position = box.End;
        }
        return null;
    }

    private static byte[] EditMovie(byte[] moov, PreparedCover? cover) =>
        ReplaceChild(moov, 0, "udta", udta =>
        {
            var edited = ReplaceChild(udta ?? [], 0, "meta", meta => EditMeta(meta, cover));
            return udta is null && edited.Length == 0 ? null : edited;
        });

    private static byte[]? EditMeta(byte[]? meta, PreparedCover? cover)
    {
        if (meta is null && cover is null)
            return null;
        meta ??= [0, 0, 0, 0, .. MovieBoxes.FullBox("hdlr", 0, 0, new byte[4], "mdirappl"u8.ToArray(), new byte[9])];
        return ReplaceChild(meta, MetaChildOffset(meta), "ilst", ilst => cover is not null
            ? ReplaceChild(ilst ?? [], 0, "covr", covr => ReplaceFirstPicture(covr ?? [], cover))
            : ilst is null ? null : WithoutPictures(ilst));
    }

    /// <summary>A list usually has one "covr", but some programs write one per picture.</summary>
    private static byte[] WithoutPictures(byte[] ilst)
    {
        while (FindChild(ilst, 0, "covr") is not null)
            ilst = ReplaceChild(ilst, 0, "covr", _ => null);
        return ilst;
    }

    /// <summary>"covr" holds one "data" box per picture, without a type: the first one is the cover.</summary>
    private static byte[] ReplaceFirstPicture(byte[] covr, PreparedCover cover) =>
        ReplaceChild(covr, 0, "data", _ => [0, 0, 0, (byte)(cover.MimeType == "image/png" ? 14 : 13), 0, 0, 0, 0, .. cover.Bytes]);

    /// <summary>
    /// <paramref name="parent"/> (a box's payload) with its first <paramref name="type"/> child changed: the function gets
    /// that child's payload, or null when there is none (its result then goes to the end), and null removes it. Every
    /// other byte stays, a QuickTime list's closing zeros included.
    /// </summary>
    private static byte[] ReplaceChild(byte[] parent, int skip, string type, Func<byte[]?, byte[]?> change)
    {
        using var stream = new MemoryStream(parent);
        stream.Position = Math.Min(skip, parent.Length);
        while (stream.Length - stream.Position >= 8)
        {
            var box = MovieBoxes.ReadHeader(stream);
            if (box.Type == type)
            {
                var changed = change(parent[(int)(box.Start + box.HeaderLength)..(int)box.End]);
                return [.. parent.AsSpan(0, (int)box.Start), .. changed is null ? [] : MovieBoxes.Box(type, changed), .. parent.AsSpan((int)box.End)];
            }
            stream.Position = box.End;
        }
        var end = (int)stream.Position;
        return change(null) is { } added ? [.. parent.AsSpan(0, end), .. MovieBoxes.Box(type, added), .. parent.AsSpan(end)] : parent;
    }

    /// <summary>Moves the positions of the sound that lies behind the movie header, in place.</summary>
    private static void ShiftChunks(Span<byte> boxes, long from, long by)
    {
        for (var at = 0; boxes.Length - at >= 8;)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(boxes[at..]);
            var header = 8;
            if (size == 1 && boxes.Length - at >= 16)
                (size, header) = (BinaryPrimitives.ReadInt64BigEndian(boxes[(at + 8)..]), 16);
            else if (size == 0)
                size = boxes.Length - at;
            if (size < header || size > boxes.Length - at)
                throw new InvalidDataException("The M4A file is damaged.");
            var payload = boxes.Slice(at + header, (int)size - header);
            var type = boxes.Slice(at + 4, 4);
            if (type.SequenceEqual("trak"u8) || type.SequenceEqual("mdia"u8) || type.SequenceEqual("minf"u8) || type.SequenceEqual("stbl"u8))
                ShiftChunks(payload, from, by);
            else if (type.SequenceEqual("stco"u8) || type.SequenceEqual("co64"u8))
            {
                var width = type[0] == (byte)'s' ? 4 : 8;
                if (payload.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(payload[4..]) > (payload.Length - 8) / width)
                    throw new InvalidDataException("The M4A file is damaged.");
                for (var rest = payload.Slice(8, (int)BinaryPrimitives.ReadUInt32BigEndian(payload[4..]) * width); rest.Length > 0; rest = rest[width..])
                {
                    var position = width == 4 ? BinaryPrimitives.ReadUInt32BigEndian(rest) : BinaryPrimitives.ReadInt64BigEndian(rest);
                    if (position < from)
                        continue;
                    if (width == 8)
                        BinaryPrimitives.WriteInt64BigEndian(rest, position + by);
                    else if (position + by <= uint.MaxValue)
                        BinaryPrimitives.WriteUInt32BigEndian(rest, (uint)(position + by));
                    else
                        throw new InvalidDataException("The M4A file is too large.");
                }
            }
            at += (int)size;
        }
    }
}
