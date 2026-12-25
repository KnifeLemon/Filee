// What lies over the cells of an Excel 97–2003 sheet, as records ([MS-XLS] 2.1.7.20.5, 2.4.170, 2.4.171, 2.4.181,
// 2.4.329, [MS-ODRAW]): the globals hold MSODRAWINGGROUP with the shape ids handed out to each sheet's drawing and the
// workbook's pictures (the BLIP store); a sheet holds, for each object, MSODRAWING (an OfficeArt shape with its
// anchor), OBJ (what it is and its id) and, for one with text, MSODRAWING again (the shape's empty text element) and TXO
// with the text and its fonts in CONTINUE records. Pictures, shapes and the boxes of notes share the sheet's one drawing.

using System.Text;
using Filee.Engines.Office.OfficeArt;
using static Filee.Engines.Office.OfficeArt.OfficeArtWriter;

namespace Filee.Engines.Office.Sheets;

/// <summary>The text of an object: characters, runs (first character and FONT index), and TXO's alignment and direction.</summary>
/// <param name="Flags">TXO's first word: how the text is aligned, and whether it is locked.</param>
/// <param name="Rotation">TXO's rot: 0 across, 1 stacked, 2 upwards, 3 downwards.</param>
internal sealed record XlsObjectText(string Text, IReadOnlyList<(int Start, int Font)> Runs, int Flags, int Rotation = 0);

/// <summary>An object of a sheet's drawing, before it has its ids.</summary>
/// <param name="Type">MSOSPT, the kind of shape.</param>
/// <param name="Flags">FSP's flags.</param>
/// <param name="Properties">Its property table, a whole record.</param>
/// <param name="Object">OBJ's data for the object's id and the number of the drawing.</param>
internal sealed record XlsObject(int Type, int Flags, byte[] Properties, XlsAnchor Anchor, Func<int, int, byte[]> Object, XlsObjectText? Text = null);

/// <summary>The columns and rows under an object's corners, with the offsets in 1/1024 of the column and 1/256 of the row.</summary>
/// <param name="Moves">0 when the object moves and sizes with its cells, 2 when it only moves with them.</param>
internal readonly record struct XlsAnchor(int Left, int Dx1, int Top, int Dy1, int Right, int Dx2, int Bottom, int Dy2, int Moves = 0);

internal static class XlsObjects
{
    /// <summary>Drawings of a workbook at most (the id is 12 bits, of which the last two aren't used).</summary>
    public const int MaxDrawings = 0xFFE;

    /// <summary>Objects of a sheet at most: their ids are 16 bits.</summary>
    public const int MaxObjects = 0xFFFF;

    private const int MaxRecord = 8_224;
    private const int Continue = 0x003C;

    /// <summary>Shape ids are handed out by the thousand: a cluster belongs to one drawing.</summary>
    private const int Cluster = 1024;

    /// <summary>MSODRAWINGGROUP's data for sheets with this many objects each (none with 0).</summary>
    /// <param name="pictures">The workbook's pictures, or null for none.</param>
    public static byte[] Group(IReadOnlyList<int> objects, OfficeArtBlipStore? pictures = null)
    {
        var clusters = new List<byte>();
        var (drawing, cluster, last) = (0, 0, 0);
        foreach (var count in objects.Where(n => n > 0))
        {
            drawing++;
            for (var left = count + 1; left > 0; left -= Cluster)
            {
                cluster++;
                clusters.AddRange(U32(drawing));
                clusters.AddRange(U32(Math.Min(left, Cluster)));
                last = cluster * Cluster + Math.Min(left, Cluster);
            }
        }
        var ids = Record(0, 0, OfficeArtRecords.Fdgg, [.. U32(last), .. U32(cluster + 1), .. U32(objects.Where(n => n > 0).Sum(n => n + 1)), .. U32(drawing), .. clusters]);
        return Container(OfficeArtRecords.DggContainer, pictures is { Count: > 0 } ? [.. ids, .. pictures.ToRecord()] : ids);
    }

    /// <summary>The records of a sheet's objects, whose ids are 1, 2, ... in their order. MSODRAWING's data may be longer than a record holds.</summary>
    /// <param name="drawing">The number of the sheet's drawing, from 1.</param>
    /// <param name="cluster">The first cluster of its ids, from 1; <see cref="Next"/> gives the next drawing's.</param>
    public static IEnumerable<(int Id, byte[] Data)> Records(IReadOnlyList<XlsObject> objects, int drawing, int cluster)
    {
        var first = cluster * Cluster;
        // The group all shapes are in, then the shapes: only their lengths go into the containers' headers.
        byte[] patriarch = Container(OfficeArtRecords.SpContainer, [.. Record(1, 0, OfficeArtRecords.Fspgr, new byte[16]), .. Record(2, 0, OfficeArtRecords.Fsp, [.. U32(first), .. U32(0x05)])]);
        var shapes = objects.Select((o, i) => Shape(o, first + 1 + i)).ToList();
        var all = patriarch.Length + shapes.Sum(shape => shape.Length) + objects.Count(o => o.Text is not null) * TextElement.Length;
        byte[] start =
        [
            .. Header(0x0F, 0, OfficeArtRecords.DgContainer, 16 + 8 + all), .. Record(0, drawing, OfficeArtRecords.Fdg, [.. U32(objects.Count + 1), .. U32(first + objects.Count)]),
            .. Header(0x0F, 0, OfficeArtRecords.SpgrContainer, all), .. patriarch,
        ];
        for (var i = 0; i < objects.Count; i++)
        {
            yield return (0x00EC, i == 0 ? [.. start, .. shapes[0]] : shapes[i]);
            yield return (0x005D, objects[i].Object(i + 1, drawing));
            if (objects[i].Text is not { } text)
                continue;
            yield return (0x00EC, TextElement);
            foreach (var record in Text(text))
                yield return record;
        }
    }

    /// <summary>The first cluster after those of a drawing with this many objects that starts at <paramref name="cluster"/>: one id more for the group they are in.</summary>
    public static int Next(int cluster, int objects) => cluster + objects / Cluster + 1;

    /// <summary>The shape's text element, which is empty: the text is in the TXO record after it.</summary>
    private static readonly byte[] TextElement = Header(0, 0, OfficeArtRecords.ClientTextbox, 0);

    /// <summary>A shape without its text element, whose length its container counts.</summary>
    private static byte[] Shape(XlsObject o, int id)
    {
        var (left, dx1, top, dy1, right, dx2, bottom, dy2, moves) = o.Anchor;
        byte[] shape =
        [
            .. Record(2, o.Type, OfficeArtRecords.Fsp, [.. U32(id), .. U32(o.Flags)]), .. o.Properties,
            .. Record(0, 0, OfficeArtRecords.ClientAnchor, [.. U16(moves), .. U16(left), .. U16(dx1), .. U16(top), .. U16(dy1), .. U16(right), .. U16(dx2), .. U16(bottom), .. U16(dy2)]),
            .. Header(0, 0, OfficeArtRecords.ClientData, 0), // the OBJ record after it
        ];
        return [.. Header(0x0F, 0, OfficeArtRecords.SpContainer, shape.Length + (o.Text is null ? 0 : TextElement.Length)), .. shape];
    }

    /// <summary>TXO, its characters and its runs, each kind in CONTINUE records of its own.</summary>
    private static IEnumerable<(int Id, byte[] Data)> Text(XlsObjectText own)
    {
        var text = own.Text;
        var runs = new List<byte>();
        if (text.Length > 0)
        {
            foreach (var (start, font) in own.Runs)
                runs.AddRange([.. U16(start), .. U16(font), 0, 0, 0, 0]);
            runs.AddRange([.. U16(text.Length), 0, 0, 0, 0, 0, 0]);
        }
        yield return (0x01B6, [.. U16(own.Flags), .. U16(own.Rotation), .. new byte[6], .. U16(text.Length), .. U16(runs.Count), .. U16(0), .. U16(0)]);
        const int Characters = (MaxRecord - 1) / 2;
        for (var at = 0; at < text.Length; at += Characters)
            yield return (Continue, [1, .. Encoding.Unicode.GetBytes(text, at, Math.Min(Characters, text.Length - at))]);
        for (var at = 0; at < runs.Count; at += MaxRecord)
            yield return (Continue, [.. runs.Skip(at).Take(MaxRecord)]);
    }
}
