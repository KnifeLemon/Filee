// Plans a GIF (GIF89a) without its location or without its metadata. The one place for a location is an application
// extension with XMP in it, which Remove location writes over at the same length: the packet lies in it as it is, and
// 258 bytes after it lead any reader that takes its letters for lengths of blocks to its end. Remove everything keeps
// the pictures, how they are shown and repeated, and a colour profile; comments and other programs' extensions go.

using System.Text;

namespace Filee.Engines.Metadata;

internal static class GifClean
{
    private const byte Extension = 0x21, Image = 0x2C, Ends = 0x3B;
    private const byte Control = 0xF9, Comment = 0xFE, Application = 0xFF, PlainText = 0x01;

    /// <summary>The application's name and code, and the length byte before them.</summary>
    private const int NameLength = 12;

    private enum Kind
    {
        /// <summary>Pictures, the text drawn over them, and how they are shown: joined when one follows another.</summary>
        Picture,
        Profile,
        Xmp,
        Comment,
        Other,
    }

    private readonly record struct Block(Kind Kind, long Start, long End);

    /// <summary>1, 255 down to 0, and the 0 that ends the extension's blocks.</summary>
    private static readonly byte[] Magic = [1, .. Enumerable.Range(0, 256).Select(i => (byte)(255 - i)), 0];

    public static bool Is(ReadOnlySpan<byte> start) => start.StartsWith("GIF87a"u8) || start.StartsWith("GIF89a"u8);

    public static void Plan(CleanPlan plan)
    {
        const int headerLength = 13;
        var header = plan.Read(0, headerLength);
        var pictures = headerLength + ColourTable(header[10]);
        var blocks = Blocks(plan, pictures, out var end);
        foreach (var block in blocks)
        {
            if (block.Kind == Kind.Xmp && plan.Everything)
                plan.XmpOrientation ??= Packet(plan, block) is { } packet ? XmpPlaces.OrientationOf(packet, plan) : null;
        }
        plan.Keep(0, pictures, picture: true);
        if (plan.XmpOrientation is { } turned)
            plan.Put([Extension, Application, 11, .. "XMP DataXMP"u8, .. XmpPlaces.OnlyOrientation(turned), .. Magic]);
        foreach (var block in blocks)
        {
            if (!plan.Everything)
                RemovePlaces(plan, block);
            if (!plan.Everything || block.Kind is Kind.Picture or Kind.Profile)
                plan.Keep(block.Start, block.End - block.Start, picture: block.Kind == Kind.Picture);
        }
        Trailer.Look(plan, end);
        plan.Keep(end, plan.File.Length - end);
    }

    private static void RemovePlaces(CleanPlan plan, Block block)
    {
        if (block.Kind == Kind.Other)
            plan.HoldsUnseen = true;
        if (block.Kind != Kind.Xmp)
            return;
        var packet = Packet(plan, block) ?? throw new MetadataRefusedException("The GIF's XMP can't be read.");
        if (!XmpPlaces.Remove(packet, plan))
            return;
        plan.FoundPlace = true;
        plan.Overwrite(block.Start + 2 + NameLength, packet);
    }

    /// <summary>The packet in an XMP extension, or null when it isn't written as XMP says.</summary>
    private static byte[]? Packet(CleanPlan plan, Block block)
    {
        var start = block.Start + 2 + NameLength;
        var length = block.End - start - Magic.Length;
        if (length < 0)
            return null;
        var magic = new byte[Magic.Length];
        plan.Fill(block.End - Magic.Length, magic);
        return magic.AsSpan().SequenceEqual(Magic) ? plan.Read(start, length) : null;
    }

    private static int ColourTable(byte packed) => (packed & 0x80) == 0 ? 0 : 3 << (packed & 7) + 1;

    /// <param name="end">After the file's end mark, or where a file without one ends.</param>
    private static List<Block> Blocks(CleanPlan plan, long at, out long end)
    {
        var blocks = new List<Block>();
        Span<byte> bytes = stackalloc byte[10];
        while (at < plan.File.Length)
        {
            plan.Check();
            if (blocks.Count >= CleanPlan.MaxPieces)
                throw Unreadable();
            plan.Fill(at, bytes[..1]);
            var (start, kind) = (at, Kind.Picture);
            switch (bytes[0])
            {
                case Ends:
                    at++;
                    break;
                case Image:
                    plan.Fill(at, bytes);
                    // The picture's colours, the size of its codes, and its codes.
                    at = Skip(plan, at + 10 + ColourTable(bytes[9]) + 1);
                    break;
                case Extension:
                    plan.Fill(at, bytes[..2]);
                    kind = bytes[1] switch
                    {
                        Control or PlainText => Kind.Picture,
                        Comment => Kind.Comment,
                        Application => ApplicationKind(plan, at),
                        _ => Kind.Other,
                    };
                    at = Skip(plan, at + 2);
                    break;
                default:
                    throw Unreadable();
            }
            if (kind == Kind.Picture && blocks.Count > 0 && blocks[^1].Kind == kind)
                blocks[^1] = blocks[^1] with { End = at };
            else
                blocks.Add(new Block(kind, start, at));
            if (bytes[0] == Ends)
                break;
        }
        end = at;
        return blocks;
    }

    private static Kind ApplicationKind(CleanPlan plan, long at)
    {
        Span<byte> name = stackalloc byte[NameLength];
        plan.Fill(at + 2, name);
        if (name[0] != NameLength - 1)
            return Kind.Other;
        return Encoding.Latin1.GetString(name[1..]) switch
        {
            // How often it repeats.
            "NETSCAPE2.0" or "ANIMEXTS1.0" => Kind.Picture,
            "XMP DataXMP" => Kind.Xmp,
            "ICCRGBG1012" when ColourProfile.Is(plan, at + 2 + NameLength + 1, plan.File.Length - at - 2 - NameLength - 1) => Kind.Profile,
            _ => Kind.Other,
        };
    }

    /// <summary>After the blocks at <paramref name="at"/>: each a length and as many bytes, a length of 0 the last.</summary>
    private static long Skip(CleanPlan plan, long at)
    {
        Span<byte> length = stackalloc byte[1];
        for (var blocks = 0; ; blocks++)
        {
            if (blocks % 1024 == 0)
                plan.Check();
            plan.Fill(at, length);
            at += 1 + length[0];
            if (length[0] == 0)
                return at;
        }
    }

    private static MetadataRefusedException Unreadable() => new("The GIF's blocks can't be read.");
}
