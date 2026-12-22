// LZNT1, the compression of NTFS files, decoded in-process. Written from Microsoft's "Xpress Compression Algorithm"
// specification ([MS-XCA], section 2.5).
//
// The data is a run of chunks, each holding up to 4096 bytes: a header u16 (bits 0-11: the size of what follows less
// one; bits 12-14: 3; bit 15: compressed), 0 ending the run. An uncompressed chunk is the bytes themselves. A
// compressed one is groups of a flag byte (lowest bit first) and eight items: 0 a literal byte, 1 a match u16 whose
// upper bits are the distance less one and whose lower bits are the length less three. How the 16 bits are shared
// depends on how far into the chunk the match is: the distance takes 4 bits up to position 16 and one more for every
// doubling after it (12 at most), so it always reaches back to the chunk's start.
//
// Every size, distance and length is checked against the chunk and the room left; a chunk that unpacks to less than
// 4096 bytes leaves zeros behind it.

using System.Buffers.Binary;
using System.Numerics;

namespace Filee.Engines.Archives;

/// <summary>Decodes LZNT1 data into a buffer whose size the caller knows.</summary>
internal static class Lznt1
{
    private const int ChunkSize = 4096;

    /// <summary>
    /// Decodes <paramref name="source"/> into <paramref name="destination"/>, what the chunks don't fill being zeros.
    /// Throws <see cref="InvalidDataException"/> when the data is damaged or holds more than fits.
    /// </summary>
    public static void Decode(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        destination.Clear();
        var start = 0;
        for (var at = 0; at + 2 <= source.Length;)
        {
            var header = BinaryPrimitives.ReadUInt16LittleEndian(source[at..]);
            if (header == 0)
                return;
            at += 2;
            var size = (header & 0xFFF) + 1;
            if ((header & 0x7000) != 0x3000 || size > source.Length - at)
                throw Damaged("a chunk's header is invalid");
            if (start >= destination.Length)
                throw Damaged("it holds more than its size");
            var chunk = destination.Slice(start, Math.Min(ChunkSize, destination.Length - start));
            var data = source.Slice(at, size);
            if ((header & 0x8000) != 0)
                Chunk(data, chunk);
            else if (size <= chunk.Length)
                data.CopyTo(chunk);
            else
                throw Damaged("it holds more than its size");
            at += size;
            start += ChunkSize;
        }
    }

    private static void Chunk(ReadOnlySpan<byte> source, Span<byte> chunk)
    {
        var written = 0;
        for (var at = 0; at < source.Length;)
        {
            int flags = source[at++];
            for (var item = 0; item < 8 && at < source.Length; item++, flags >>= 1)
            {
                if ((flags & 1) == 0)
                {
                    if (written >= chunk.Length)
                        throw Damaged("it holds more than its size");
                    chunk[written++] = source[at++];
                    continue;
                }
                if (source.Length - at < 2 || written == 0)
                    throw Damaged("a match is invalid");
                int match = BinaryPrimitives.ReadUInt16LittleEndian(source[at..]);
                at += 2;
                var lengthBits = 16 - Math.Max(4, BitOperations.Log2((uint)(written - 1)) + 1);
                var distance = (match >> lengthBits) + 1;
                var length = (match & ((1 << lengthBits) - 1)) + 3;
                if (distance > written)
                    throw Damaged("a match reaches back before its chunk");
                if (length > chunk.Length - written)
                    throw Damaged("it holds more than its size");
                for (var end = written + length; written < end; written++)
                    chunk[written] = chunk[written - distance]; // byte by byte: the two may overlap
            }
        }
    }

    private static InvalidDataException Damaged(string detail) => new("damaged compressed data: " + detail);
}
