// Reads embedded cover art straight from FLAC METADATA_BLOCK_PICTURE blocks when FFmpeg's FLAC demuxer drops them
// (libavformat/flac_picture.c rejects pictures whose MIME length is 0 or >= 64).

using System.Buffers.Binary;

namespace Filee.Engines.Media;

/// <summary>Fallback reader for FLAC cover pictures that FFmpeg's demuxer skips.</summary>
internal static class FlacPicture
{
    private const int MaxBlocks = 1024;
    private const int MaxPictureBlockBytes = CoverArt.MaxCoverBytes;
    private const long MaxId3Bytes = 64L * 1024 * 1024;
    private const int PictureBlockType = 6;
    private const int InvalidBlockType = 127;
    private const uint FrontCoverType = 3;
    private const int MinPictureFieldsBytes = 32; // eight big-endian u32 fields

    private readonly record struct Candidate(long Offset, int Length, bool IsFront, ulong Pixels);

    /// <summary>
    /// Returns the front cover (type 3), or else the largest JPEG/PNG picture, from a FLAC file's metadata blocks.
    /// The picture's MIME field is ignored on purpose; the image bytes are sniffed with <see cref="CoverArt.MimeOf"/>.
    /// Returns null when the file is not a FLAC, has no usable JPEG/PNG picture, or fails any I/O or format check.
    /// </summary>
    public static byte[]? ReadCover(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!SkipHeader(stream))
                return null;

            Candidate? best = null;
            Span<byte> header = stackalloc byte[4];
            for (var blocks = 0; blocks < MaxBlocks; blocks++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryReadExact(stream, header))
                    break;
                var isLast = (header[0] & 0x80) != 0;
                var blockType = header[0] & 0x7F;
                var blockLength = (header[1] << 16) | (header[2] << 8) | header[3];
                var blockStart = stream.Position;
                if (blockType == InvalidBlockType || blockLength > stream.Length - blockStart)
                    break;
                var blockEnd = blockStart + blockLength;

                if (blockType == PictureBlockType && blockLength is >= MinPictureFieldsBytes and <= MaxPictureBlockBytes
                    && TryReadPicture(stream, blockLength, out var candidate)
                    && (best is not { } current || IsBetter(candidate, current)))
                {
                    best = candidate;
                }

                if (isLast)
                    break;
                stream.Position = blockEnd;
            }

            if (best is not { } chosen)
                return null;

            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = chosen.Offset;
            var data = new byte[chosen.Length];
            if (!TryReadExact(stream, data))
                return null;
            return CoverArt.MimeOf(data) is not null ? data : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Skips a leading ID3v2 tag if present, then requires the <c>fLaC</c> stream marker.</summary>
    private static bool SkipHeader(Stream stream)
    {
        Span<byte> magic = stackalloc byte[4];
        if (!TryReadExact(stream, magic))
            return false;
        if (magic[0] == (byte)'I' && magic[1] == (byte)'D' && magic[2] == (byte)'3')
        {
            Span<byte> id3 = stackalloc byte[10];
            magic.CopyTo(id3);
            if (!TryReadExact(stream, id3[4..]))
                return false;
            // ID3v2 version bytes cannot be 0xFF and the size uses four 7-bit synchsafe bytes.
            if (id3[3] == 0xFF || id3[4] == 0xFF || ((id3[6] | id3[7] | id3[8] | id3[9]) & 0x80) != 0)
                return false;
            var bodySize = ((long)id3[6] << 21) | ((long)id3[7] << 14) | ((long)id3[8] << 7) | id3[9];
            var footerSize = (id3[5] & 0x10) != 0 ? 10L : 0L;
            var total = 10L + bodySize + footerSize;
            if (total > MaxId3Bytes || total > stream.Length)
                return false;
            stream.Position = total;
            if (!TryReadExact(stream, magic))
                return false;
        }
        return magic.SequenceEqual("fLaC"u8);
    }

    private static bool TryReadPicture(Stream stream, int blockLength, out Candidate candidate)
    {
        candidate = default;
        long remaining = blockLength;

        Span<byte> head = stackalloc byte[8];
        if (remaining < 8 || !TryReadExact(stream, head))
            return false;
        remaining -= 8;
        var pictureType = BinaryPrimitives.ReadUInt32BigEndian(head);
        var mimeLength = BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
        if (mimeLength > remaining)
            return false;
        // Skip the MIME field on purpose: empty or >= 64-byte MIME types are why FFmpeg dropped this block.
        stream.Position += mimeLength;
        remaining -= mimeLength;

        Span<byte> u32 = stackalloc byte[4];
        if (remaining < 4 || !TryReadExact(stream, u32))
            return false;
        remaining -= 4;
        var descriptionLength = BinaryPrimitives.ReadUInt32BigEndian(u32);
        if (descriptionLength > remaining)
            return false;
        stream.Position += descriptionLength;
        remaining -= descriptionLength;

        Span<byte> fields = stackalloc byte[20];
        if (remaining < 20 || !TryReadExact(stream, fields))
            return false;
        remaining -= 20;
        var width = BinaryPrimitives.ReadUInt32BigEndian(fields);
        var height = BinaryPrimitives.ReadUInt32BigEndian(fields[4..]);
        var dataLength = BinaryPrimitives.ReadUInt32BigEndian(fields[16..]);
        if (dataLength == 0 || dataLength > remaining)
            return false;

        var dataOffset = stream.Position;
        var sniffLength = (int)Math.Min(dataLength, 9);
        Span<byte> sniff = stackalloc byte[sniffLength];
        if (!TryReadExact(stream, sniff))
            return false;
        // Sniff before selecting so non-image payloads don't displace a valid cover and never allocate.
        if (CoverArt.MimeOf(sniff) is null)
            return false;

        candidate = new Candidate(dataOffset, (int)dataLength, pictureType == FrontCoverType, (ulong)width * height);
        return true;
    }

    private static bool IsBetter(Candidate candidate, Candidate current) =>
        (candidate.IsFront, candidate.Pixels, candidate.Length).CompareTo((current.IsFront, current.Pixels, current.Length)) > 0;

    private static bool TryReadExact(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read == 0)
                return false;
            total += read;
        }
        return true;
    }
}
