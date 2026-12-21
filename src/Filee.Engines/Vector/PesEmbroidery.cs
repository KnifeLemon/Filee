// Brother PES embroidery designs (issue #2116) as SVG, drawn like Tajima DST and Janome JEF (EmbroiderySvg). A PES file
// starts with "#PES" and a version, then the offset of its PEC block as a little-endian int32 (a bare "#PEC0001" file
// has the block right after those 8 bytes). In the PEC block: "LA:" and the name, at 48 the number of colours less one,
// then one number per colour in Brother's PEC chart, and the stitches from 528. Each stitch is a dx and a dy in 0.1 mm
// (Y down): one byte, 7-bit signed, or, with the top bit set, two bytes holding 12 bits signed, where 0x10 in the first
// byte marks a move without thread and 0x20 a trim. 0xFE 0xB0 and one byte change the thread; 0xFF 0x00 ends.
// The PES header's own thread colours (version 5 on) are not read: the PEC numbers are what the machine shows.

namespace Filee.Engines.Vector;

internal static class PesEmbroidery
{
    /// <summary>Where the colour count sits in the PEC block, and where the stitches start.</summary>
    private const int ColorCount = 48, Stitches = 528;

    /// <summary>
    /// Brother's PEC thread chart by number (1–64), as pyembroidery lists it (EmbThreadPec.py, MIT); 0 has no colour.
    /// </summary>
    private static readonly string[] Chart =
    [
        "#000000", // 0 (no colour)
        "#0E1F7C", // 1 Prussian Blue
        "#0A55A3", // 2 Blue
        "#008777", // 3 Teal Green
        "#4B6BAF", // 4 Cornflower Blue
        "#ED171F", // 5 Red
        "#D15C00", // 6 Reddish Brown
        "#913697", // 7 Magenta
        "#E49ACB", // 8 Light Lilac
        "#915FAC", // 9 Lilac
        "#9ED67D", // 10 Mint Green
        "#E8A900", // 11 Deep Gold
        "#FEBA35", // 12 Orange
        "#FFFF00", // 13 Yellow
        "#70BC1F", // 14 Lime Green
        "#BA9800", // 15 Brass
        "#A8A8A8", // 16 Silver
        "#7D6F00", // 17 Russet Brown
        "#FFFFB3", // 18 Cream Brown
        "#4F5556", // 19 Pewter
        "#000000", // 20 Black
        "#0B3D91", // 21 Ultramarine
        "#770176", // 22 Royal Purple
        "#293133", // 23 Dark Gray
        "#2A1301", // 24 Dark Brown
        "#F64A8A", // 25 Deep Rose
        "#B27624", // 26 Light Brown
        "#FCBBC5", // 27 Salmon Pink
        "#FE370F", // 28 Vermilion
        "#F0F0F0", // 29 White
        "#6A1C8A", // 30 Violet
        "#A8DDC4", // 31 Seacrest
        "#2584BB", // 32 Sky Blue
        "#FEB343", // 33 Pumpkin
        "#FFF36B", // 34 Cream Yellow
        "#D0A660", // 35 Khaki
        "#D15400", // 36 Clay Brown
        "#66BA49", // 37 Leaf Green
        "#134A46", // 38 Peacock Blue
        "#878787", // 39 Gray
        "#D8CCC6", // 40 Warm Gray
        "#435607", // 41 Dark Olive
        "#FDD9DE", // 42 Flesh Pink
        "#F993BC", // 43 Pink
        "#003822", // 44 Deep Green
        "#B2AFD4", // 45 Lavender
        "#686AB0", // 46 Wisteria Violet
        "#EFE3B9", // 47 Beige
        "#F73866", // 48 Carmine
        "#B54B64", // 49 Amber Red
        "#132B1A", // 50 Olive Green
        "#C70156", // 51 Dark Fuchsia
        "#FE9E32", // 52 Tangerine
        "#A8DEEB", // 53 Light Blue
        "#00673E", // 54 Emerald Green
        "#4E2990", // 55 Purple
        "#2F7E20", // 56 Moss Green
        "#FFCCCC", // 57 Flesh Pink
        "#FFD911", // 58 Harvest Gold
        "#095BA6", // 59 Electric Blue
        "#F0F970", // 60 Lemon Yellow
        "#E3F35B", // 61 Fresh Green
        "#FF9900", // 62 Orange
        "#FFF08D", // 63 Cream Yellow
        "#FFC8C8", // 64 Applique
    ];

    /// <summary>Brother's PEC thread chart by number, for the writer to find the nearest one.</summary>
    internal static IReadOnlyList<string> ThreadChart => Chart;

    /// <summary>A thread's colour: its chart colour, or a colour of DST's palette for a number the chart doesn't have.</summary>
    internal static string ColorOf(int number, int thread) =>
        number is > 0 and < 65 ? Chart[number] : EmbroiderySvg.Fallback(thread);

    /// <summary>The stitched runs of each thread as (x, y) in 0.1 mm with Y up, and each thread's chart number.</summary>
    /// <exception cref="InvalidDataException">The file isn't a PES embroidery design.</exception>
    public static (List<List<List<(int X, int Y)>>> Threads, List<int> Numbers) Read(byte[] data)
    {
        var pec = PecStart(data);
        if (pec + Stitches > data.Length || data[pec] != 'L' || data[pec + 1] != 'A' || data[pec + 2] != ':')
            throw new InvalidDataException("The file isn't a Brother PES embroidery design (its PEC block is missing).");
        // The count is stored less one, so 0xFF is no colour at all.
        var colors = (data[pec + ColorCount] + 1) & 0xFF;
        var numbers = new List<int>();
        for (var c = 0; c < colors; c++)
            numbers.Add(data[pec + ColorCount + 1 + c] % 65);

        var blocks = new List<List<List<(int X, int Y)>>> { new() };
        List<(int X, int Y)>? run = null;
        int x = 0, y = 0;
        var i = pec + Stitches;
        while (i + 2 <= data.Length)
        {
            if (data[i] == 0xFF && data[i + 1] == 0x00)
                break;
            if (data[i] == 0xFE && data[i + 1] == 0xB0)
            {
                blocks.Add([]);
                run = null;
                i += 3;
                continue;
            }
            var moved = false;
            if (!Coordinate(data, ref i, ref moved, out var dx) || !Coordinate(data, ref i, ref moved, out var dy))
                break;
            if (moved)
            {
                run = null;
            }
            else if (run is null)
            {
                // A stitch starts at the needle's last position.
                run = [(x, -y)];
                blocks[^1].Add(run);
            }
            x += dx;
            y += dy;
            run?.Add((x, -y));
        }
        // Threads without stitches are left out, each colour staying with the thread sewn in it.
        var threads = new List<List<List<(int X, int Y)>>>();
        var kept = new List<int>();
        for (var b = 0; b < blocks.Count; b++)
        {
            if (blocks[b].Count == 0)
                continue;
            threads.Add(blocks[b]);
            kept.Add(b < numbers.Count ? numbers[b] : 0);
        }
        return (threads, kept);
    }

    /// <summary>Where the PEC block starts.</summary>
    private static int PecStart(byte[] data)
    {
        if (data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual("#PEC0001"u8))
            return 8;
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("#PES"u8))
            throw new InvalidDataException("The file isn't a Brother PES embroidery design (it has no \"#PES\" header).");
        var pec = BitConverter.ToInt32(data, 8);
        if (pec < 12 || pec > data.Length)
            throw new InvalidDataException("The file isn't a Brother PES embroidery design (its PEC offset is out of range).");
        return pec;
    }

    /// <summary>One coordinate at <paramref name="i"/>: 7 bits in one byte, or 12 bits and the move flags in two.</summary>
    private static bool Coordinate(byte[] data, ref int i, ref bool moved, out int value)
    {
        value = 0;
        if (i >= data.Length)
            return false;
        int first = data[i];
        if ((first & 0x80) == 0)
        {
            value = first > 63 ? first - 128 : first;
            i++;
            return true;
        }
        if (i + 1 >= data.Length)
            return false;
        moved |= (first & 0x30) != 0;
        var code = (first << 8 | data[i + 1]) & 0xFFF;
        value = code > 0x7FF ? code - 0x1000 : code;
        i += 2;
        return true;
    }

    /// <summary>The design as SVG at its real size (millimetres), each thread in its PEC chart colour.</summary>
    public static string ToSvg(byte[] data, bool plain = false)
    {
        var (threads, numbers) = Read(data);
        return EmbroiderySvg.Write(threads, t => ColorOf(t < numbers.Count ? numbers[t] : 0, t), "PES", plain: plain);
    }
}
