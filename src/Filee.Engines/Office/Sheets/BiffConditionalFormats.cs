// The conditional formats of an Excel 97–2003 (BIFF8) worksheet: CONDFMT with its CF records, and the CONDFMT12 / CF12
// and CFEX records Excel 2007 adds for what the older ones can't say. For now they are only found: each rule is kept as
// ConditionalFormat.Unread, so the printer names it as left out.

using System.Buffers.Binary;

namespace Filee.Engines.Office.Sheets;

internal static class BiffConditionalFormats
{
    private const int CondFmt = 0x01B0;
    private const int Cf = 0x01B1;
    private const int CondFmt12 = 0x0879;
    private const int Cf12 = 0x087A;

    /// <summary>The conditional formats among the records of a worksheet's substream.</summary>
    public static List<ConditionalFormat> Read(IEnumerable<(int Id, byte[] Data)> records)
    {
        var rules = new List<ConditionalFormat>();
        List<CellRange> ranges = [];
        foreach (var (id, data) in records)
        {
            switch (id)
            {
                case CondFmt:
                    ranges = Ranges(data);
                    break;
                case CondFmt12:
                    ranges = data.Length > 12 ? Ranges(data.AsSpan(12)) : []; // after an FrtRefHeaderU
                    break;
                case Cf or Cf12 when ranges.Count > 0:
                    rules.Add(new ConditionalFormat(ranges, ConditionalFormat.Unread, rules.Count + 1));
                    break;
            }
        }
        return rules;
    }

    /// <summary>A CondFmtStructure's ranges: ccf, flags and id, the bounds, then an SqRefU.</summary>
    private static List<CellRange> Ranges(ReadOnlySpan<byte> data)
    {
        var ranges = new List<CellRange>();
        if (data.Length < 14)
            return ranges;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        for (var at = 14; ranges.Count < count && at + 8 <= data.Length; at += 8)
        {
            var (top, bottom) = (BinaryPrimitives.ReadUInt16LittleEndian(data[at..]), BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]));
            var (left, right) = (BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 4)..]), BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 6)..]));
            ranges.Add(new CellRange(Math.Min(top, bottom), Math.Min(left, right), Math.Max(top, bottom), Math.Max(left, right)));
        }
        return ranges;
    }
}
