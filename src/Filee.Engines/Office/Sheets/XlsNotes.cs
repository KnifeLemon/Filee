// The notes on cells in an Excel 97–2003 file ([MS-XLS] 2.4.179): each note is a hidden or shown text box in the
// sheet's drawing (XlsObjects), after the pictures and shapes, and a NOTE record with its cell, author and the id of the
// box's OBJ.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Office.OfficeArt;
using SkiaSharp;
using static Filee.Engines.Office.OfficeArt.OfficeArtWriter;

namespace Filee.Engines.Office.Sheets;

internal static class XlsNotes
{
    /// <summary>A note as it is written: its cell, text, runs (first character and FONT index) and box.</summary>
    public sealed record Note(int Row, int Column, string Text, IReadOnlyList<(int Start, int Font)> Runs, string? Author, bool Shown, XlsAnchor Anchor, SKColor Fill, SKColor Line);

    /// <summary>The note's box: a text box filled and outlined, its text from the top left, locked.</summary>
    public static XlsObject Box(Note note)
    {
        static uint Bgr(SKColor color) => (uint)(color.Blue << 16 | color.Green << 8 | color.Red);
        var properties = new OfficeArtPropertyTable();
        properties.Set(0x0080, 0);                                                                  // text id
        properties.Set(0x00BF, 0x00080008);                                                         // the text's margins are the program's own
        properties.Set(0x0158, 0);                                                                  // no places to connect to
        properties.Set(OfficeArtProperties.FillColor, Bgr(note.Fill));
        properties.Set(OfficeArtProperties.FillBackColor, Bgr(note.Fill));
        properties.Set(OfficeArtProperties.FillBooleans, 0x00100010);                               // filled
        properties.Set(OfficeArtProperties.LineColor, Bgr(note.Line));
        properties.Set(OfficeArtProperties.GroupBooleans, note.Shown ? 0x00020000 : 0x00020002);    // hidden or not
        return new XlsObject(202, 0x0A00, properties.ToRecord(), note.Anchor, Object, new XlsObjectText(note.Text, note.Runs, 0x0212));
    }

    /// <summary>The NOTE records of a sheet, whose boxes are its last objects.</summary>
    /// <param name="before">Objects before them in the sheet's drawing.</param>
    public static IEnumerable<(int Id, byte[] Data)> Records(IReadOnlyList<Note> notes, int before)
    {
        for (var i = 0; i < notes.Count; i++)
        {
            var (note, author) = (notes[i], notes[i].Author is { Length: > 0 } name ? name.Length > 54 ? name[..54] : name : " ");
            yield return (0x001C, [.. U16(note.Row), .. U16(note.Column), .. U16(note.Shown ? 0x02 : 0), .. U16(before + i + 1), .. U16(author.Length), 1, .. Encoding.Unicode.GetBytes(author), 0]);
        }
    }

    /// <summary>OBJ: ftCmo (a note, locked, printed, its line automatic), ftNts with an id of its own, the end.</summary>
    private static byte[] Object(int id, int drawing) =>
    [
        .. U16(0x15), .. U16(0x12), .. U16(0x19), .. U16(id), .. U16(0x4011), .. new byte[12],
        .. U16(0x0D), .. U16(0x16), .. new Guid(id, (short)drawing, 0x4653, 0x80, 0, 0, 0, 0, 0, 0, 1).ToByteArray(), .. U16(0), .. new byte[4],
        .. new byte[4],
    ];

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
