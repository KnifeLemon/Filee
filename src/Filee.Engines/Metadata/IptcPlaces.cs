// Takes the place out of IPTC (IIM 4.2: datasets of a marker, a record, a number and a length) and of the Photoshop
// resources it is kept in ("8BIM" blocks, one of them IPTC, others XMP and EXIF). The block keeps its length: what comes
// after a dataset taken out moves up, and zeros fill the end, as in IPTC padded to a size. The digest Photoshop keeps of
// the IPTC is made again where it was right, so nothing takes the IPTC for changed by another program.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Filee.Engines.Metadata;

internal static class IptcPlaces
{
    private const byte Marker = 0x1C, ApplicationRecord = 2;

    private const ushort Iptc = 0x0404, Exif = 0x0422, Exif3 = 0x0423, Xmp = 0x0424, Digest = 0x0425;

    /// <summary>
    /// The application record's place datasets: content location code and name, city, sub-location, province or state,
    /// country code and name.
    /// </summary>
    private static bool IsPlace(byte dataset) => dataset is 26 or 27 or 90 or 92 or 95 or 100 or 101;

    /// <summary>
    /// Takes the place datasets out of <paramref name="block"/>, in it. True when there were any. Refuses a block it
    /// can't read to its end.
    /// </summary>
    public static bool Remove(Span<byte> block)
    {
        int at = 0, to = 0;
        while (at < block.Length && block[at] == Marker)
        {
            if (block.Length - at < 5)
                throw Unreadable();
            long length = BinaryPrimitives.ReadUInt16BigEndian(block[(at + 3)..]);
            var header = 5;
            if ((length & 0x8000) != 0)
            {
                // An extended dataset: the length of the length, then the length.
                var digits = (int)(length & 0x7FFF);
                if (digits is 0 or > 4 || block.Length - at < 5 + digits)
                    throw Unreadable();
                length = 0;
                foreach (var digit in block.Slice(at + 5, digits))
                    length = length << 8 | digit;
                header += digits;
            }
            if (length > block.Length - at - header)
                throw Unreadable();
            var size = header + (int)length;
            if (block[at + 1] != ApplicationRecord || !IsPlace(block[at + 2]))
            {
                block.Slice(at, size).CopyTo(block[to..]);
                to += size;
            }
            at += size;
        }
        // Only padding may follow.
        if (block[at..].ContainsAnyExcept((byte)0))
            throw Unreadable();
        block[to..].Clear();
        return to < at;
    }

    /// <summary>
    /// Takes the place out of the IPTC, XMP and EXIF among the Photoshop resources in <paramref name="block"/>, in it.
    /// </summary>
    public static bool RemoveFromResources(Span<byte> block, CleanPlan plan, int depth = 0)
    {
        var found = false;
        byte[]? before = null, after = null;
        var digest = -1;
        for (var at = 0; at < block.Length;)
        {
            plan.Check();
            var rest = block[at..];
            if (rest.Length < 12 || !IsResource(rest))
            {
                // Padding at the end, or nothing Filee knows.
                if (rest.ContainsAnyExcept((byte)0))
                    throw Unreadable();
                break;
            }
            var id = BinaryPrimitives.ReadUInt16BigEndian(rest[4..]);
            // A name with its length in front, the two together padded to an even size.
            var name = (1 + rest[6] + 1) & ~1;
            var start = 6 + name + 4;
            if (start > rest.Length)
                throw Unreadable();
            long size = BinaryPrimitives.ReadUInt32BigEndian(rest[(start - 4)..]);
            if (size > rest.Length - start)
                throw Unreadable();
            var data = rest.Slice(start, (int)size);
            switch (id)
            {
                case Iptc:
                    var old = MD5.HashData(data);
                    if (Remove(data))
                    {
                        found = true;
                        (before, after) = (old, MD5.HashData(data));
                    }
                    break;
                case Digest when size == MD5.HashSizeInBytes:
                    digest = at + start;
                    break;
                case Xmp or Exif or Exif3 when depth == 0 && size > 0:
                    var inner = data.ToArray();
                    if (id == Xmp ? XmpPlaces.Remove(inner, plan) : ExifPlaces.Remove(inner, plan, depth + 1))
                    {
                        found = true;
                        inner.CopyTo(data);
                    }
                    break;
                case Xmp or Exif or Exif3 when size > 0:
                    plan.HoldsUnseen = true;
                    break;
            }
            // Padded to an even size; the last one's padding can be missing.
            at += (int)Math.Min(rest.Length, start + size + (size & 1));
        }
        if (before is not null && digest >= 0 && block.Slice(digest, before.Length).SequenceEqual(before))
            after.CopyTo(block[digest..]);
        return found;
    }

    /// <summary>Photoshop's own mark, and those other programs of its family used.</summary>
    internal static bool IsResource(ReadOnlySpan<byte> at) =>
        at.StartsWith("8BIM"u8) || at.StartsWith("PHUT"u8) || at.StartsWith("AgHg"u8) || at.StartsWith("DCSR"u8) || at.StartsWith("MeSa"u8);

    private static MetadataRefusedException Unreadable() => new("The file's IPTC can't be read.");
}
