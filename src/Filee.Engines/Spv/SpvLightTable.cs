// Reads SPSS viewer "light" detail members (*_lightTableData.bin, *_lightNotesData.bin, *_lightWarningData.bin),
// which hold a complete pivot table, notes table or warning table in one binary member.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Spv;

/// <summary>One pivot, notes or warning table from an SPV light binary member.</summary>
internal sealed class SpvLightTable
{
    private const int MaxTableCells = 1_000_000;
    private const int MaxCategoryNodes = 1_000_000;

    public SpvValue? Title { get; private set; }
    public SpvValue? UserTitle { get; private set; }
    public SpvValue? Subtype { get; private set; }
    public SpvValue? Corner { get; private set; }
    public SpvValue? Caption { get; private set; }
    public List<SpvFootnote> Footnotes { get; } = [];
    public List<SpvArea> Areas { get; } = [];
    public List<SpvDimension> Dimensions { get; } = [];
    public List<int> LayerDimensions { get; } = [];
    public List<int> RowDimensions { get; } = [];
    public List<int> ColumnDimensions { get; } = [];
    public Dictionary<long, SpvValue> Cells { get; } = [];
    public SpvFormatting Formatting { get; private set; } = new();
    public int CurrentLayer { get; private set; }
    public bool ShowAlphabeticMarkers { get; private set; } = true;
    public int Version { get; private set; }

    public SpvArea? Area(int index) => Areas.FirstOrDefault(a => a.Index == index);

    /// <summary>Parses one light detail member.</summary>
    public static SpvLightTable Parse(byte[] data)
    {
        var r = new SpvBinary(data);
        var table = new SpvLightTable();
        table.ReadHeader(r);
        table.ReadTitles(r);
        table.ReadFootnotes(r);
        table.ReadAreas(r);
        table.ReadBorders(r);
        table.ReadPrintSettings(r);
        table.ReadTableSettings(r);
        table.ReadFormats(r);
        table.ReadDimensions(r);
        table.ReadAxes(r);
        table.ReadCells(r);
        if (!r.AtEnd)
            throw SpvBinary.Refused($"{r.Remaining} trailing bytes after table data");
        return table;
    }

    private void ReadHeader(SpvBinary r)
    {
        r.Expect(1, "header");
        r.Expect(0, "header");
        Version = r.Int32();
        if (Version is not (1 or 3))
            throw SpvBinary.Refused($"unsupported light table version {Version}");
        r.Skip(5); // x0, x1, rotate-inner, rotate-outer, x2
        r.Int32(); // x3
        r.Skip(16); // minimum and maximum column and row widths
        r.Int64(); // table id
    }

    private void ReadTitles(SpvBinary r)
    {
        Title = SpvValue.Read(r, Version);
        ConsumeOptionalOne(r);
        Subtype = SpvValue.Read(r, Version);
        ConsumeOptionalOne(r);
        r.Expect(0x31, "title separator");
        UserTitle = SpvValue.Read(r, Version);
        ConsumeOptionalOne(r);
        Corner = ReadOptionalValue(r);
        Caption = ReadOptionalValue(r);
    }

    private SpvValue? ReadOptionalValue(SpvBinary r)
    {
        if (r.PeekByte() == 0x31)
        {
            r.Byte();
            return SpvValue.Read(r, Version);
        }
        r.Expect(0x58, "empty value");
        return null;
    }

    private static void ConsumeOptionalOne(SpvBinary r)
    {
        if (!r.AtEnd && r.PeekByte() == 1)
            r.Byte();
    }

    private void ReadFootnotes(SpvBinary r)
    {
        var count = r.Count("footnote", 100_000);
        for (var i = 0; i < count; i++)
        {
            var text = SpvValue.Read(r, Version);
            SpvValue? marker = null;
            if (r.PeekByte() == 0x31)
            {
                r.Byte();
                marker = SpvValue.Read(r, Version);
            }
            else
            {
                r.Expect(0x58, "empty footnote marker");
            }
            var show = r.Int32();
            Footnotes.Add(new SpvFootnote(text, marker, show));
        }
    }

    private void ReadAreas(SpvBinary r)
    {
        if (r.PeekByte() == 0)
            r.Byte();
        for (var i = 0; i < 8; i++)
        {
            var index = r.Byte();
            r.Expect(0x31, "area separator");
            var typeface = r.Text();
            var size = r.Float();
            var style = r.Int32();
            var underline = r.Byte() != 0;
            var hAlign = r.Int32();
            var vAlign = r.Int32();
            var foreground = r.Text();
            var background = r.Text();
            r.Byte(); // alternate rows
            r.Text(); // alternate foreground
            r.Text(); // alternate background
            if (Version == 3)
                r.Skip(16); // margins in pixels
            Areas.Add(new SpvArea(index, typeface, size, style, underline, hAlign, vAlign, foreground, background));
        }
    }

    private void ReadBorders(SpvBinary r)
    {
        var end = r.EndOfBlock("border settings");
        r.ExpectLittleEndianOne("border");
        var count = r.UInt32Big();
        if (count > 1000)
            throw SpvBinary.Refused($"invalid border count {count}");
        var bytes = checked((int)count * 12);
        if (r.Position + bytes + 4 > end)
            throw SpvBinary.Truncated();
        r.Skip(bytes);
        r.Byte(); // show grid lines
        r.Skip(3);
        r.SkipTo(end);
    }

    private void ReadPrintSettings(SpvBinary r)
    {
        var end = r.EndOfBlock("print settings");
        r.ExpectLittleEndianOne("print settings");
        r.Skip(6);
        r.UInt32Big();
        var continuation = r.UInt32Big();
        if (continuation > r.Remaining)
            throw SpvBinary.Truncated();
        r.Skip((int)continuation);
        r.SkipTo(end);
    }

    private void ReadTableSettings(SpvBinary r)
    {
        var end = r.EndOfBlock("table settings");
        if (Version == 3 && end > r.Position)
        {
            r.ExpectLittleEndianOne("table settings");
            r.UInt32Big(); // x5
            r.UInt32Big(); // current layer
            // omit-empty, show row labels in corner, show alphabetic markers, footnote superscripts, x6
            r.Byte();
            r.Byte();
            ShowAlphabeticMarkers = r.Byte() != 0;
            r.Byte();
            r.Byte();
            var breaks = r.UInt32Big();
            if (breaks > r.Remaining)
                throw SpvBinary.Truncated();
            r.Skip((int)breaks);
            for (var i = 0; i < 2; i++)
            {
                var length = r.UInt32Big();
                if (length > r.Remaining)
                    throw SpvBinary.Truncated();
                r.Skip((int)length);
            }
        }
        r.SkipTo(end);
    }

    private void ReadFormats(SpvBinary r)
    {
        var widthCount = r.Count("column width", 16_384);
        r.Skip(checked(widthCount * 4));
        var locale = r.AsciiString();
        CurrentLayer = r.Int32();
        r.Skip(3); // x7, x8, x9
        r.Int32(); // epoch
        var decimalChar = r.Byte();
        var groupingChar = r.Byte();
        var currencyCount = r.Count("custom currency", 100);
        for (var i = 0; i < currencyCount; i++)
            r.Text();

        var end = r.EndOfBlock("format settings");
        var showVariables = 0;
        var showValues = 0;
        var small = 0.0001;
        var missing = '.';
        var charset = (string?)null;
        if (Version == 3)
        {
            var blockLength = r.Int32();
            if (blockLength < 0 || r.Position + blockLength > end)
                throw SpvBinary.Truncated();
            var innerEnd = r.Position + blockLength;
            // X1
            r.Byte(); // x14
            r.Byte(); // show-title
            r.Byte(); // x16
            r.Byte(); // language
            showVariables = r.Byte();
            showValues = r.Byte();
            r.Skip(8); // x18, x19
            r.Skip(17);
            r.Byte(); // x20
            r.Byte(); // show-caption
            var x2Length = r.Int32();
            if (x2Length < 0 || r.Position + x2Length > innerEnd)
                throw SpvBinary.Truncated();
            r.Skip(x2Length);
            if (r.Position != innerEnd)
                throw SpvBinary.Refused("format settings misaligned");

            var x3Length = r.Int32();
            if (x3Length < 0 || r.Position + x3Length > end)
                throw SpvBinary.Truncated();
            var x3End = r.Position + x3Length;
            r.Expect(1, "format block");
            r.Expect(0, "format block");
            r.Byte(); // x21
            r.Skip(3);
            r.Text(); // command
            r.Text(); // command local
            r.Text(); // language
            var charsetText = r.Text();
            r.Text(); // duplicate locale
            r.Skip(4);
            r.Int32(); // epoch
            r.Byte(); // decimal
            r.Byte(); // grouping
            var smallValue = r.Double();
            if (double.IsFinite(smallValue) && smallValue >= 0)
                small = smallValue;
            r.Byte(); // 01
            charset = Encoding.Latin1.GetString(charsetText.Buffer, charsetText.Offset, charsetText.Length);
            if (HasOptionalDataset(r, x3End))
            {
                r.Text(); // datafile
                r.Skip(4);
                r.Int32(); // date
                r.Skip(4);
            }
            var currencyCount2 = r.Count("custom currency", 100);
            for (var i = 0; i < currencyCount2; i++)
                r.Text();
            missing = (char)r.Byte();
            r.Byte(); // x17
            r.SkipTo(x3End);
        }
        r.SkipTo(end);

        var encoding = SpvEncoding.Resolve(charset, locale);
        var decimalPoint = decimalChar is 0 or (byte)'.' ? '.' : (char)decimalChar;
        var grouping = groupingChar == 0 ? '\0' : (char)groupingChar;
        Formatting = new SpvFormatting
        {
            Encoding = encoding,
            Decimal = decimalPoint,
            Grouping = grouping,
            Small = small,
            Missing = missing == 0 ? "." : missing.ToString(),
            ShowVariables = showVariables,
            ShowValues = showValues,
        };
    }

    private static bool HasOptionalDataset(SpvBinary r, int end)
    {
        if (r.Position + 4 > end)
            return false;
        var length = BinaryPrimitives.ReadInt32LittleEndian(r.Buffer.AsSpan(r.Position, 4));
        if (length <= 0 || r.Position + 4 + length > end)
            return false;
        var span = r.Buffer.AsSpan(r.Position + 4, length);
        if (span.IndexOf((byte)0) >= 0)
            return false;
        r.Position += 4 + length;
        return true;
    }

    private void ReadDimensions(SpvBinary r)
    {
        var dimensionCount = r.Count("dimension", 256);
        var nodes = 0;
        for (var i = 0; i < dimensionCount; i++)
        {
            var name = SpvValue.Read(r, Version);
            r.Byte(); // x1
            var kind = r.Byte();
            r.Int32(); // x3
            var hideDimLabel = r.Byte() != 0;
            var hideAllLabels = r.Byte() != 0;
            r.Expect(1, "dimension properties");
            var dimIndex = r.Int32();
            var rootCount = r.Count("category", MaxCategoryNodes);
            var roots = new List<SpvCategory>(rootCount);
            for (var j = 0; j < rootCount; j++)
                roots.Add(ReadCategory(r, ref nodes, 0));
            Dimensions.Add(new SpvDimension(name, kind, hideDimLabel, hideAllLabels, dimIndex, roots));
        }
    }

    private SpvCategory ReadCategory(SpvBinary r, ref int nodes, int depth)
    {
        if (depth > 64)
            throw SpvBinary.Refused("categories nested too deeply");
        if (++nodes > MaxCategoryNodes)
            throw SpvBinary.TooLarge("too many table categories");
        var name = SpvValue.Read(r, Version);
        if (r.PeekByte() == 0 && r.PeekByte(1) == 0 && r.PeekByte(2) == 0)
        {
            r.Skip(3);
            var magic = r.Int32();
            if (magic != 2)
                throw SpvBinary.Refused($"invalid leaf category marker {magic}");
            var leafIndex = r.Int32();
            r.Int32(); // i0 terminator
            if (leafIndex < 0 || leafIndex > MaxCategoryNodes)
                throw SpvBinary.Refused($"invalid leaf category index {leafIndex}");
            return new SpvCategory(name, leafIndex);
        }
        var merge = r.Byte() != 0;
        if (r.Byte() != 0 || r.Byte() != 1)
            throw SpvBinary.Refused("invalid group category marker");
        var x23 = r.Int32();
        var minusOne = r.Int32();
        if (minusOne != -1)
            throw SpvBinary.Refused("invalid group category end");
        var childCount = r.Count("subcategory", MaxCategoryNodes);
        var children = new List<SpvCategory>(childCount);
        for (var i = 0; i < childCount; i++)
            children.Add(ReadCategory(r, ref nodes, depth + 1));
        return new SpvCategory(name, merge, x23, children);
    }

    private void ReadAxes(SpvBinary r)
    {
        var layers = r.Count("layer dimension", 256);
        var rows = r.Count("row dimension", 256);
        var columns = r.Count("column dimension", 256);
        if (layers + rows + columns != Dimensions.Count)
            throw SpvBinary.Refused("axis dimensions do not match the table's dimensions");
        for (var i = 0; i < layers; i++)
            LayerDimensions.Add(ReadDimensionIndex(r));
        for (var i = 0; i < rows; i++)
            RowDimensions.Add(ReadDimensionIndex(r));
        for (var i = 0; i < columns; i++)
            ColumnDimensions.Add(ReadDimensionIndex(r));
    }

    private int ReadDimensionIndex(SpvBinary r)
    {
        var index = r.Int32();
        if (index < 0 || index >= Dimensions.Count)
            throw SpvBinary.Refused($"invalid dimension index {index}");
        return index;
    }

    private void ReadCells(SpvBinary r)
    {
        var count = r.Count("cell", MaxTableCells);
        for (var i = 0; i < count; i++)
        {
            var index = r.Int64();
            if (Version == 1 && r.PeekByte() == 0)
                r.Position++;
            var value = SpvValue.Read(r, Version);
            if (index < 0)
                throw SpvBinary.Refused($"invalid cell index {index}");
            Cells[index] = value;
        }
        if (!r.AtEnd && r.PeekByte() == 1)
            r.Position++;
    }

    /// <summary>Builds the document blocks for this table: title, table grid and footnotes.</summary>
    public List<HBlock> BuildBlocks()
    {
        var blocks = new List<HBlock>();
        var formatting = Formatting;
        var title = RenderTitle();
        var subtypeText = Subtype?.Render(formatting) ?? "";
        var isNote = subtypeText.Equals("Notes", StringComparison.OrdinalIgnoreCase);
        var isWarning = subtypeText.Equals("Warnings", StringComparison.OrdinalIgnoreCase);
        if (title.Length > 0)
            blocks.Add(Paragraph(title, bold: true, size: 1100, after: 120));
        if (LayerDimensions.Count > 0 || RowDimensions.Count > 0 || ColumnDimensions.Count > 0)
        {
            var table = isNote || isWarning
                ? SpvPivotLayout.BuildKeyValue(this, includeHeader: isWarning)
                : SpvPivotLayout.Build(this);
            if (table is not null)
                blocks.Add(table);
        }
        var caption = Caption?.Render(formatting) ?? "";
        if (caption.Length > 0)
            blocks.Add(Paragraph(caption, italic: true, size: 900, after: 80));
        AppendFootnotes(blocks);
        return blocks;
    }

    private string RenderTitle()
    {
        var title = UserTitle?.Render(Formatting) ?? "";
        if (title.Length == 0)
            title = Title?.Render(Formatting) ?? "";
        if (title.Length == 0)
            title = Subtype?.Render(Formatting) ?? "";
        return title.Trim();
    }

    private void AppendFootnotes(List<HBlock> blocks)
    {
        foreach (var footnote in Footnotes)
        {
            if (footnote.Show < 0)
                continue;
            var text = footnote.Text.Render(Formatting);
            if (text.Length == 0)
                continue;
            var index = Footnotes.IndexOf(footnote);
            var marker = FootnoteMarker(index);
            blocks.Add(Paragraph($"{marker}. {text}", size: 850, after: 40));
        }
    }

    public string FootnoteMarker(int index)
    {
        if (index >= 0 && index < Footnotes.Count)
        {
            var custom = Footnotes[index].Marker?.Render(Formatting) ?? "";
            if (custom.Length > 0)
                return custom;
        }
        if (!ShowAlphabeticMarkers)
            return (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (index < 26)
            return ((char)('a' + index)).ToString();
        return ((char)('a' + index / 26 - 1)).ToString() + (char)('a' + index % 26);
    }

    /// <summary>A simple paragraph block (no inline runs beyond text).</summary>
    internal static HParagraph Paragraph(string text, bool bold = false, bool italic = false, int size = 1000, int after = 80)
    {
        var format = new HCharFormat(Bold: bold ? true : null, Italic: italic ? true : null, Size: size > 0 ? size : null);
        var paragraph = new HParagraph { Format = new HParaFormat(After: after) };
        if (text.Length > 0)
        {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                    paragraph.Inlines.Add(new HLineBreak(format));
                if (lines[i].Length > 0)
                    paragraph.Inlines.Add(new HText(lines[i], format));
            }
        }
        return paragraph;
    }
}

internal sealed class SpvFootnote(SpvValue text, SpvValue? marker, int show)
{
    public SpvValue Text { get; } = text;
    public SpvValue? Marker { get; } = marker;
    public int Show { get; } = show;
}

internal sealed class SpvArea(int index, SpvText typeface, float size, int style, bool underline, int hAlign, int vAlign, SpvText foreground, SpvText background)
{
    public int Index { get; } = index;
    public SpvText Typeface { get; } = typeface;
    public float Size { get; } = size;
    public int Style { get; } = style;
    public bool Underline { get; } = underline;
    public int HAlign { get; } = hAlign;
    public int VAlign { get; } = vAlign;
    public SpvText Foreground { get; } = foreground;
    public SpvText Background { get; } = background;

    public HCharFormat Format(Encoding encoding)
    {
        var color = NormalizeColor(Foreground.Decode(encoding));
        var bold = (Style & 1) != 0;
        var italic = (Style & 2) != 0;
        var size = (int)Math.Round(Math.Clamp(Size, 6, 72) * 75);
        return new HCharFormat(Bold: bold ? true : null, Italic: italic ? true : null,
            Underline: Underline ? true : null, Size: size, Color: color);
    }

    internal static string? NormalizeColor(string value)
    {
        var text = value.Trim();
        if (text.Length == 6 && text.All(char.IsAsciiHexDigit))
            return "#" + text;
        if (text.StartsWith('#') && text.Length == 7 && text[1..].All(char.IsAsciiHexDigit))
            return text;
        return null;
    }
}

internal sealed class SpvDimension(SpvValue name, int kind, bool hideDimLabel, bool hideAllLabels, int index, List<SpvCategory> roots)
{
    public SpvValue Name { get; } = name;
    public int Kind { get; } = kind;
    public bool HideDimLabel { get; } = hideDimLabel;
    public bool HideAllLabels { get; } = hideAllLabels;
    public int Index { get; } = index;
    public List<SpvCategory> Roots { get; } = roots;

    public int LeafCount => Flatten().Count;

    /// <summary>Leaf categories in display order.</summary>
    public List<SpvCategory> Flatten()
    {
        var list = new List<SpvCategory>();
        void Walk(IEnumerable<SpvCategory> categories)
        {
            foreach (var category in categories)
            {
                if (category.IsLeaf)
                    list.Add(category);
                else
                    Walk(category.Children);
            }
        }
        Walk(Roots);
        return list;
    }
}

internal sealed class SpvCategory
{
    public SpvCategory(SpvValue name, int leafIndex)
    {
        Name = name;
        IsLeaf = true;
        LeafIndex = leafIndex;
    }

    public SpvCategory(SpvValue name, bool merge, int x23, List<SpvCategory> children)
    {
        Name = name;
        Merge = merge;
        X23 = x23;
        Children = children;
    }

    public SpvValue Name { get; }
    public bool IsLeaf { get; }
    public int LeafIndex { get; } = -1;
    public bool Merge { get; }
    public int X23 { get; }
    public List<SpvCategory> Children { get; } = [];
}

