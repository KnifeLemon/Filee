// Font programs as fixed-layout files embed them: subsets without the tables a PDF or OFD writer thought needless
// (cmap, name, OS/2, post), and bare CFF programs without an OpenType file around them. Skia, HarfBuzz and the PDF
// writer want whole fonts, so what is missing is written here from what the program says of itself. A program that
// lacks its outlines or metrics can't be completed.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Fonts.Cff;
using Filee.Engines.Pdf.PostScript;

namespace Filee.Engines.Fonts;

internal static class PartialFont
{
    /// <summary>
    /// <paramref name="data"/> as a whole font file: itself when nothing is missing. Throws InvalidDataException or
    /// NotSupportedException for data that is no font, or a damaged one.
    /// </summary>
    public static byte[] Complete(byte[] data)
    {
        if (SfntFont.IsSfnt(data))
        {
            if (SfntFont.IsCollection(data))
                return data;
            var font = SfntFont.Read(data);
            var before = font.Tables.Count;
            Fill(font);
            return font.Tables.Count == before ? data : font.Write();
        }
        if (data is [1, _, >= 4 and < 64, >= 1 and <= 4, ..])
            return FromCff(data);
        throw new InvalidDataException("This is not a TrueType, OpenType or CFF font.");
    }

    /// <summary>Adds the tables <paramref name="font"/> lacks and can be drawn without.</summary>
    private static void Fill(SfntFont font)
    {
        if (font["glyf"] is null && font["CFF "] is null)
            throw new InvalidDataException("The font has no glyph outlines.");
        var hhea = font.Require("hhea");
        var unitsPerEm = FontTables.UnitsPerEm(font.Require("head"));
        font.Require("hmtx");
        font.Require("maxp");
        if (hhea.Length < 36 || unitsPerEm == 0)
            throw new InvalidDataException("The font's metrics are damaged.");
        if (font["cmap"] is null)
            font.Tables["cmap"] = CmapTable.Build(new Dictionary<int, int>());
        if (font["post"] is null)
            font.Tables["post"] = Post();
        if (font["name"] is null)
            font.Tables["name"] = Name();
        if (font["OS/2"] is null)
        {
            font.Tables["OS/2"] = Os2(BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(4)), BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(6)), unitsPerEm);
        }
    }

    /// <summary>A bare CFF program in an OpenType file; its glyph names (when it isn't CID-keyed) give the cmap.</summary>
    private static byte[] FromCff(byte[] cff)
    {
        var parsed = CffFont.Parse(cff);
        var count = parsed.GlyphCount;
        if (count is 0 or > 65_535)
            throw new InvalidDataException("The CFF font has no glyphs.");
        var scale = Math.Abs(parsed.FontMatrices[0][0]);
        var unitsPerEm = scale > 0 && double.IsFinite(scale) ? (int)Math.Clamp(Math.Round(1 / scale), 16, 16_384) : 1000;
        var advances = CffSubsetter.Advances(cff);
        var hmtx = new byte[count * 4];
        var widest = 0;
        for (var glyph = 0; glyph < count; glyph++)
        {
            var advance = (int)Math.Clamp(Math.Round(advances[glyph] ?? unitsPerEm), 0, ushort.MaxValue);
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(glyph * 4), (ushort)advance);
            widest = Math.Max(widest, advance);
        }
        var map = new Dictionary<int, int>();
        for (var glyph = 1; glyph < count && !parsed.IsCid; glyph++)
        {
            if (parsed.GlyphName(glyph) is { Length: > 0 } name && SimpleEncodings.Unicode(name) is > 0 and var character)
                map.TryAdd(character, glyph);
        }

        var ascent = (short)(unitsPerEm * 0.88);
        var descent = (short)(-unitsPerEm * 0.12);
        var head = new byte[54];
        U32(head, 0, 0x00010000);
        U32(head, 4, 0x00010000);
        U32(head, 12, 0x5F0F3CF5);
        U16(head, 16, 3);
        U16(head, 18, unitsPerEm);
        U16(head, 38, descent);
        U16(head, 40, unitsPerEm);
        U16(head, 42, ascent);
        U16(head, 46, 8);
        U16(head, 48, 2);
        var hhea = new byte[36];
        U32(hhea, 0, 0x00010000);
        U16(hhea, 4, ascent);
        U16(hhea, 6, descent);
        U16(hhea, 10, widest);
        U16(hhea, 18, 1);
        U16(hhea, 34, count);
        var maxp = new byte[6];
        U32(maxp, 0, 0x00005000);
        U16(maxp, 4, count);

        var font = new SfntFont(SfntFont.CffFlavor);
        font.Tables["CFF "] = cff;
        font.Tables["cmap"] = CmapTable.Build(map);
        font.Tables["head"] = head;
        font.Tables["hhea"] = hhea;
        font.Tables["hmtx"] = hmtx;
        font.Tables["maxp"] = maxp;
        Fill(font);
        return font.Write();
    }

    /// <summary>A post table without glyph names (version 3).</summary>
    private static byte[] Post()
    {
        var post = new byte[32];
        U32(post, 0, 0x00030000);
        return post;
    }

    /// <summary>A name table with a neutral family, full and PostScript name.</summary>
    private static byte[] Name()
    {
        (int Id, string Value)[] names = [(1, "Embedded"), (2, "Regular"), (4, "Embedded"), (6, "Embedded")];
        var table = new BigEndianWriter(6 + names.Length * 30);
        table.U16(0);
        table.U16(names.Length);
        table.U16(6 + names.Length * 12);
        var offset = 0;
        foreach (var (id, value) in names)
        {
            table.U16(3);
            table.U16(1);
            table.U16(0x409);
            table.U16(id);
            table.U16(value.Length * 2);
            table.U16(offset);
            offset += value.Length * 2;
        }
        foreach (var (_, value) in names)
            table.Bytes(Encoding.BigEndianUnicode.GetBytes(value));
        return table.ToArray();
    }

    private static byte[] Os2(int ascent, int descent, int unitsPerEm)
    {
        var os2 = new byte[96];
        U16(os2, 0, 4);
        U16(os2, 2, unitsPerEm / 2);
        U16(os2, 4, 400);
        U16(os2, 6, 5);
        U16(os2, 62, 0x40);
        U16(os2, 64, 0x20);
        U16(os2, 66, 0xFFFF);
        U16(os2, 68, ascent);
        U16(os2, 70, descent);
        U16(os2, 74, Math.Max(0, ascent));
        U16(os2, 76, Math.Max(0, -descent));
        return os2;
    }

    private static void U16(byte[] table, int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(at), (ushort)value);

    private static void U32(byte[] table, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(at), value);
}
