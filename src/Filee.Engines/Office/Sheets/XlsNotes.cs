// The notes on cells in an Excel 97–2003 file ([MS-XLS] 2.4.179, [MS-ODRAW]): each note is a hidden or shown text box
// in the sheet's drawing. The globals hold MSODRAWINGGROUP with the ids handed out to each sheet's drawing; a sheet
// holds, for each note, MSODRAWING (the box: an OfficeArt shape with its anchor), OBJ (what it is and its id),
// MSODRAWING again (the shape's empty text element) and TXO with the text and its fonts in CONTINUE records, then a
// NOTE record per note with its cell, author and the id of its OBJ.

using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

internal static class XlsNotes
{
    /// <summary>A note as it is written: its cell, text, runs (first character and FONT index) and box.</summary>
    /// <param name="Anchor">The columns and rows under the box's corners, with the offsets in 1/1024 of the column and 1/256 of the row.</param>
    public sealed record Note(int Row, int Column, string Text, IReadOnlyList<(int Start, int Font)> Runs, string? Author, bool Shown,
        (int Left, int Dx1, int Top, int Dy1, int Right, int Dx2, int Bottom, int Dy2) Anchor, SKColor Fill, SKColor Line);

    /// <summary>Drawings of a workbook at most (the id is 12 bits, of which the last two aren't used).</summary>
    public const int MaxDrawings = 0xFFE;

    private const int MaxRecord = 8_224;
    private const int Continue = 0x003C;

    /// <summary>Shape ids are handed out by the thousand: a cluster belongs to one drawing.</summary>
    private const int Cluster = 1024;

    /// <summary>The clusters a drawing with this many notes takes: one id more for the group they are in.</summary>
    private static int Clusters(int notes) => notes / Cluster + 1;

    /// <summary>MSODRAWINGGROUP's data for sheets with this many notes each (none with 0).</summary>
    public static byte[] Group(IReadOnlyList<int> notes)
    {
        var clusters = new List<byte>();
        var (drawing, cluster, last) = (0, 0, 0);
        foreach (var count in notes.Where(n => n > 0))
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
        return Container(0xF000, Record(0, 0, 0xF006, [.. U32(last), .. U32(cluster + 1), .. U32(notes.Where(n => n > 0).Sum(n => n + 1)), .. U32(drawing), .. clusters]));
    }

    /// <summary>The records of a sheet's notes.</summary>
    /// <param name="drawing">The number of the sheet's drawing, from 1.</param>
    /// <param name="cluster">The first cluster of its ids, from 1; becomes the next drawing's.</param>
    public static IEnumerable<(int Id, byte[] Data)> Records(IReadOnlyList<Note> notes, int drawing, int cluster)
    {
        var first = cluster * Cluster;
        // The group all shapes are in, then the shapes: only their lengths go into the containers' headers.
        byte[] patriarch = Container(0xF004, [.. Record(1, 0, 0xF009, new byte[16]), .. Record(2, 0, 0xF00A, [.. U32(first), .. U32(0x05)])]);
        var shapes = notes.Select((note, i) => Shape(note, first + 1 + i)).ToList();
        var all = patriarch.Length + shapes.Sum(shape => shape.Length + TextElement.Length);
        byte[] start =
        [
            .. Header(0x0F, 0, 0xF002, 16 + 8 + all), .. Record(0, drawing, 0xF008, [.. U32(notes.Count + 1), .. U32(first + notes.Count)]),
            .. Header(0x0F, 0, 0xF003, all), .. patriarch,
        ];
        for (var i = 0; i < notes.Count; i++)
        {
            yield return (0x00EC, i == 0 ? [.. start, .. shapes[0]] : shapes[i]);
            yield return (0x005D, Object(i + 1, drawing));
            yield return (0x00EC, TextElement);
            foreach (var record in Text(notes[i]))
                yield return record;
        }
        for (var i = 0; i < notes.Count; i++)
        {
            var (note, author) = (notes[i], notes[i].Author is { Length: > 0 } name ? name.Length > 54 ? name[..54] : name : " ");
            yield return (0x001C, [.. U16(note.Row), .. U16(note.Column), .. U16(note.Shown ? 0x02 : 0), .. U16(i + 1), .. U16(author.Length), 1, .. Encoding.Unicode.GetBytes(author), 0]);
        }
    }

    /// <summary>The first cluster after those of a drawing that starts at <paramref name="cluster"/>.</summary>
    public static int Next(int cluster, int notes) => cluster + Clusters(notes);

    /// <summary>The shape's text element, which is empty: the text is in the TXO record after it.</summary>
    private static readonly byte[] TextElement = Header(0, 0, 0xF00D, 0);

    /// <summary>A text box without its text element, whose length its container counts.</summary>
    private static byte[] Shape(Note note, int id)
    {
        static uint Bgr(SKColor color) => (uint)(color.Blue << 16 | color.Green << 8 | color.Red);
        (int Id, uint Value)[] properties =
        [
            (0x0080, 0),                                        // text id
            (0x00BF, 0x00080008),                               // the text's margins are the program's own
            (0x0158, 0),                                        // no places to connect to
            (0x0181, Bgr(note.Fill)), (0x0183, Bgr(note.Fill)), // filled
            (0x01BF, 0x00100010),
            (0x01C0, Bgr(note.Line)),                           // outline
            (0x03BF, note.Shown ? 0x00020000u : 0x00020002u),   // hidden or not
        ];
        var (left, dx1, top, dy1, right, dx2, bottom, dy2) = note.Anchor;
        byte[] shape =
        [
            .. Record(2, 202, 0xF00A, [.. U32(id), .. U32(0x0A00)]), // a text box, with an anchor and a type
            .. Record(3, properties.Length, 0xF00B, [.. properties.SelectMany(p => (byte[])[.. U16(p.Id), .. U32((int)p.Value)])]),
            .. Record(0, 0, 0xF010, [.. U16(0), .. U16(left), .. U16(dx1), .. U16(top), .. U16(dy1), .. U16(right), .. U16(dx2), .. U16(bottom), .. U16(dy2)]),
            .. Header(0, 0, 0xF011, 0), // the OBJ record after it
        ];
        return [.. Header(0x0F, 0, 0xF004, shape.Length + TextElement.Length), .. shape];
    }

    /// <summary>OBJ: ftCmo (a note, locked, printed, its line automatic), ftNts with an id of its own, the end.</summary>
    private static byte[] Object(int id, int drawing) =>
    [
        .. U16(0x15), .. U16(0x12), .. U16(0x19), .. U16(id), .. U16(0x4011), .. new byte[12],
        .. U16(0x0D), .. U16(0x16), .. new Guid(id, (short)drawing, 0x4653, 0x80, 0, 0, 0, 0, 0, 0, 1).ToByteArray(), .. U16(0), .. new byte[4],
        .. new byte[4],
    ];

    /// <summary>TXO (left, top, locked), its characters and its runs, each kind in CONTINUE records of its own.</summary>
    private static IEnumerable<(int Id, byte[] Data)> Text(Note note)
    {
        var text = note.Text;
        var runs = new List<byte>();
        if (text.Length > 0)
        {
            foreach (var (start, font) in note.Runs)
                runs.AddRange([.. U16(start), .. U16(font), 0, 0, 0, 0]);
            runs.AddRange([.. U16(text.Length), 0, 0, 0, 0, 0, 0]);
        }
        yield return (0x01B6, [.. U16(0x0212), .. U16(0), .. new byte[6], .. U16(text.Length), .. U16(runs.Count), .. U16(0), .. U16(0)]);
        const int Characters = (MaxRecord - 1) / 2;
        for (var at = 0; at < text.Length; at += Characters)
            yield return (Continue, [1, .. Encoding.Unicode.GetBytes(text, at, Math.Min(Characters, text.Length - at))]);
        for (var at = 0; at < runs.Count; at += MaxRecord)
            yield return (Continue, [.. runs.Skip(at).Take(MaxRecord)]);
    }

    private static byte[] Container(int type, byte[] data) => [.. Header(0x0F, 0, type, data.Length), .. data];

    private static byte[] Record(int version, int instance, int type, byte[] data) => [.. Header(version, instance, type, data.Length), .. data];

    private static byte[] Header(int version, int instance, int type, int length) => [.. U16(version | instance << 4), .. U16(type), .. U32(length)];

    private static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];

    private static byte[] U32(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];

    // ───────────────────────── Reading ─────────────────────────

    /// <summary>The id of the object an OBJ record describes, for the NOTE record that names it.</summary>
    public static int ObjectId(ReadOnlySpan<byte> data) => data.Length >= 8 ? BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) : 0;

    /// <summary>The cell, object, author and whether it is shown of a NOTE record (BIFF8), or null for one cut short.</summary>
    public static (int Row, int Column, int Object, string? Author, bool Shown)? Read(XlsRecord record)
    {
        var data = record.Data;
        if (data.Length < 8)
            return null;
        int U(int at) => BinaryPrimitives.ReadUInt16LittleEndian(record.Data[at..]);
        var author = data.Length > 10 ? new XlsText(record).Unicode(longLength: true, at: 8).Trim() : "";
        return (U(0), U(2), U(6), author.Length > 0 ? author : null, (data[4] & 0x02) != 0);
    }
}
