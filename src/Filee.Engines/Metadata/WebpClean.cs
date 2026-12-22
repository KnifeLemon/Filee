// Plans a WebP (RFC 9649) without its location or without its metadata. It is a RIFF file: chunks one after another,
// EXIF and XMP each in one of their own, and a VP8X chunk whose flags say which are there. Remove location writes over
// the two at the same length. Remove everything keeps the picture's chunks and a colour profile, writes the orientation
// in an EXIF chunk of its own, and the flags and the file's size anew.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Metadata;

internal static class WebpClean
{
    internal const int HeaderLength = 12;
    internal const byte ProfileFlag = 0x20, AlphaFlag = 0x10, ExifFlag = 0x08, XmpFlag = 0x04;

    internal static readonly HashSet<string> PictureChunks = ["VP8 ", "VP8L", "ALPH", "ANIM", "ANMF"];

    /// <summary>A chunk; <paramref name="End"/> takes in the byte that pads it to an even size, when it is there.</summary>
    internal readonly record struct Chunk(string Type, long Start, long Length, long End)
    {
        public long Data => Start + 8;
    }

    public static bool Is(ReadOnlySpan<byte> start) => start.Length >= HeaderLength && start.StartsWith("RIFF"u8) && start[8..].StartsWith("WEBP"u8);

    public static void Plan(CleanPlan plan)
    {
        Span<byte> header = stackalloc byte[HeaderLength];
        plan.Fill(0, header);
        long end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (end < HeaderLength || end > plan.File.Length)
            throw Unreadable();
        var chunks = Chunks(plan, HeaderLength, end);
        foreach (var chunk in chunks)
        {
            if (chunk.Type == "VP8X" && chunk.Length >= 10)
                plan.Picture(chunk.Data + 4, 6); // the size; the flags change
            else if (PictureChunks.Contains(chunk.Type))
                plan.Picture(chunk.Start, chunk.End - chunk.Start);
        }
        if (plan.Everything)
        {
            KeepPicture(plan, chunks);
        }
        else
        {
            RemovePlaces(plan, chunks);
            plan.Keep(0, end);
        }
        Trailer.Look(plan, end);
        plan.Keep(end, plan.File.Length - end);
    }

    internal static List<Chunk> Chunks(CleanPlan plan, long start, long end)
    {
        var chunks = new List<Chunk>();
        Span<byte> header = stackalloc byte[8];
        for (var at = start; at < end;)
        {
            plan.Check();
            if (end - at < header.Length || chunks.Count >= CleanPlan.MaxPieces)
                throw Unreadable();
            plan.Fill(at, header);
            long length = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            var next = at + 8 + length;
            if (next > end)
                throw Unreadable();
            if ((length & 1) != 0 && next < end)
                next++;
            chunks.Add(new Chunk(Encoding.Latin1.GetString(header[..4]), at, length, next));
            at = next;
        }
        return chunks;
    }

    internal static bool IsExif(Chunk chunk) => chunk.Type == "EXIF";

    /// <summary>The name is padded with a blank; some programs wrote a nought.</summary>
    internal static bool IsXmp(Chunk chunk) => chunk.Type is "XMP " or "XMP\0";

    private static void RemovePlaces(CleanPlan plan, List<Chunk> chunks)
    {
        foreach (var chunk in chunks)
        {
            if (IsExif(chunk) || IsXmp(chunk))
            {
                var block = plan.Read(chunk.Data, chunk.Length);
                if (IsExif(chunk) ? !ExifPlaces.Remove(block, plan) : !XmpPlaces.Remove(block, plan))
                    continue;
                plan.FoundPlace = true;
                plan.Overwrite(chunk.Data, block);
            }
            else if (chunk.Type is not ("VP8X" or "ICCP") && !PictureChunks.Contains(chunk.Type))
            {
                plan.HoldsUnseen = true;
            }
            else if (chunk.Type == "ANMF" && !HoldsOnlyAPicture(plan, chunk))
            {
                plan.HoldsUnseen = true;
            }
        }
    }

    private static void KeepPicture(CleanPlan plan, List<Chunk> chunks)
    {
        var profile = false;
        foreach (var chunk in chunks)
        {
            if (IsExif(chunk) && chunk.Length <= CleanPlan.MaxBlock)
                plan.Orientation ??= ExifPlaces.OrientationOf(plan.Read(chunk.Data, chunk.Length));
            else if (IsXmp(chunk) && chunk.Length <= CleanPlan.MaxBlock)
                plan.XmpOrientation ??= XmpPlaces.OrientationOf(plan.Read(chunk.Data, chunk.Length), plan);
            else if (chunk.Type == "ANMF" && !HoldsOnlyAPicture(plan, chunk))
                throw new MetadataRefusedException("A frame of the WebP holds more than its picture.");
        }
        // The first colour profile that is one; the format has room for one.
        var kept = new List<Chunk>();
        foreach (var chunk in chunks)
        {
            if (chunk.Type == "VP8X" ? chunk.Length >= 10 : PictureChunks.Contains(chunk.Type))
            {
                kept.Add(chunk);
            }
            else if (chunk.Type == "ICCP" && !profile && ColourProfile.Is(plan, chunk.Data, chunk.Length))
            {
                profile = true;
                kept.Add(chunk);
            }
        }
        var after = new List<byte[]>();
        if (plan.Orientation is { } orientation)
            after.Add(Made("EXIF", ExifPlaces.OnlyOrientation(orientation)));
        if (plan.XmpOrientation is { } turned)
            after.Add(Made("XMP ", XmpPlaces.OnlyOrientation(turned)));

        // Each chunk at an even size, also one whose padding was missing at the file's end.
        var size = 4 + kept.Sum(c => 8 + c.Length + (c.Length & 1)) + after.Sum(c => (long)c.Length);
        if (size > uint.MaxValue)
            throw Unreadable();
        var header = plan.Read(0, HeaderLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)size);
        plan.Put(header);
        foreach (var chunk in kept)
        {
            if (chunk.Type == "VP8X")
            {
                var features = plan.Read(chunk.Start, 9);
                features[8] = (byte)(features[8] & ~(ProfileFlag | ExifFlag | XmpFlag) | (profile ? ProfileFlag : 0)
                    | (plan.Orientation is null ? 0 : ExifFlag) | (plan.XmpOrientation is null ? 0 : XmpFlag));
                plan.Put(features);
                plan.Keep(chunk.Start + 9, chunk.End - chunk.Start - 9);
            }
            else
            {
                plan.Keep(chunk.Start, chunk.End - chunk.Start);
            }
            if (chunk.End - chunk.Start < 8 + chunk.Length + (chunk.Length & 1))
                plan.Put([0]);
        }
        foreach (var chunk in after)
            plan.Put(chunk);
    }

    /// <summary>An animation's frame: 16 bytes of its own, then its picture's chunks and nothing Filee doesn't know.</summary>
    private static bool HoldsOnlyAPicture(CleanPlan plan, Chunk frame)
    {
        const int frameHeader = 16;
        if (frame.Length < frameHeader)
            throw Unreadable();
        return Chunks(plan, frame.Data + frameHeader, frame.Data + frame.Length).All(c => c.Type is "ALPH" or "VP8 " or "VP8L");
    }

    internal static byte[] Made(string type, byte[] data)
    {
        var chunk = new byte[8 + data.Length + (data.Length & 1)];
        Encoding.Latin1.GetBytes(type, chunk);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), data.Length);
        data.CopyTo(chunk.AsSpan(8));
        return chunk;
    }

    private static MetadataRefusedException Unreadable() => new("The WebP's chunks can't be read.");
}
