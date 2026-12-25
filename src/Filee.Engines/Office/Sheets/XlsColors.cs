// The colours of an Excel 97–2003 (BIFF8) workbook: its palette of 56, and what Excel 2007 and later write beside it for
// themselves. The Theme record (2.4.326 in [MS-XLS]; CONTINUEFRT12 where it is longer than a record) holds the
// workbook's theme as a package of its own, or names Excel 2007's default one. An XF record can only hold the nearest
// palette entry of a colour; XFEXT (2.4.355) after the XFs has the colour itself, by theme and tint, RGB or index.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office.Ooxml;

namespace Filee.Engines.Office.Sheets;

/// <param name="palette">A colour of the workbook's palette by its index (icv); null for automatic ones.</param>
/// <param name="themeVersion">The Theme record's dwThemeVersion; null without the record.</param>
/// <param name="theme">The package the Theme record holds; empty when it holds none.</param>
internal sealed class XlsColors(Func<int, string?> palette, uint? themeVersion, byte[] theme)
{
    /// <summary>dwThemeVersion of Excel 2007's default theme.</summary>
    private const uint Office2007 = 124226;

    /// <summary>Bytes of the theme part read at most (Office's own have about 10 KB).</summary>
    private const long MaxTheme = 4L * 1024 * 1024;

    private readonly OoxmlColors _theme = Theme(theme) is { } own ? OoxmlColors.FromTheme(own)
        : themeVersion == Office2007 ? OoxmlColors.Office2007 : OoxmlColors.FromTheme(null);

    public string? Palette(int index) => palette(index);

    /// <summary>The theme part of the package a Theme record holds; null when there is none that can be read.</summary>
    private static XDocument? Theme(byte[] package)
    {
        if (package.Length == 0)
            return null;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
            var xml = new BoundedXml(MaxTheme, MaxTheme);
            // theme/theme/theme1.xml, beside a themeManager.xml that only points to it.
            foreach (var entry in zip.Entries.Where(e => e.Name.StartsWith("theme", StringComparison.OrdinalIgnoreCase)
                         && e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Take(8))
            {
                if (xml.Load(entry) is { Root: { } root } part && root.Name == OoxmlColors.A + "theme")
                    return part;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException or ConversionRefusedException)
        {
            // A damaged theme: the default one's colours.
        }
        return null;
    }

    /// <summary>A cell format with the colours of its XFEXT record's properties (rgExt) in place of the palette's.</summary>
    /// <param name="count">How many properties the record says it has.</param>
    public CellStyle Extended(CellStyle style, ReadOnlySpan<byte> properties, int count)
    {
        var fields = new BiffFields(properties);
        for (; count > 0 && fields.Left >= 4; count--)
        {
            var (type, length) = (fields.U16(), fields.U16());
            var data = new BiffFields(fields.Bytes(Math.Max(length - 4, 0)));
            if (type == 6 && style.Fill is not null)
            {
                var fill = Gradient(new DifferentialStyle(), ref data);
                if (fill.Fill is not null)
                    style = style with { Fill = fill.Fill, Gradient = fill.Gradient, FillPattern = null, PatternBackground = null };
                continue;
            }
            if (type is not (4 or 5 or (>= 7 and <= 11) or 13) || data.Left < 8 || FullColor(ref data) is not { } color)
                continue;
            CellBorder In(CellBorder border) => border.IsVisible ? border with { Color = color } : border;
            style = type switch
            {
                4 when style.Fill is not null => style with { Fill = color },
                5 when style.FillPattern is not null => style with { PatternBackground = color },
                7 => style with { Top = In(style.Top) },
                8 => style with { Bottom = In(style.Bottom) },
                9 => style with { Left = In(style.Left) },
                10 => style with { Right = In(style.Right) },
                11 => style with { DiagonalUp = In(style.DiagonalUp), DiagonalDown = In(style.DiagonalDown) },
                13 => style with { Color = color },
                _ => style,
            };
        }
        return style;
    }

    /// <summary>A border that shows, in the colour that follows; the border as it is when that is automatic.</summary>
    public CellBorder? Colored(CellBorder? border, ref BiffFields fields) =>
        border is { } line && FullColor(ref fields) is { } hex ? new CellBorder(line.Style, hex) : border;

    /// <summary>An XFPropGradient and its stops, as in an XFExtGradient.</summary>
    public DifferentialStyle Gradient(DifferentialStyle style, ref BiffFields fields)
    {
        var linear = fields.I32() == 0;
        var degree = fields.F64();
        var inner = (fields.F64(), fields.F64(), fields.F64(), fields.F64());
        var stops = new List<(double Position, string Color)>();
        for (var count = fields.U32(); count > 0 && stops.Count < 16 && fields.Left >= 22; count--)
        {
            var (type, value) = (fields.U16(), fields.U32());
            var (position, tint) = (fields.F64(), fields.F64());
            if (Color(type, value, tint) is { } hex)
                stops.Add((double.IsFinite(position) ? Math.Clamp(position, 0, 1) : 0, hex));
        }
        return stops.Count == 0 ? style : style with
        {
            Fill = stops[0].Color,
            Gradient = stops.Count > 1 ? new CellGradient(linear && double.IsFinite(degree) ? degree : 0, stops) { Inner = linear ? null : inner } : null,
        };
    }

    /// <summary>A FullColorExt; null for the automatic colour.</summary>
    public string? FullColor(ref BiffFields fields)
    {
        var (type, tint) = (fields.U16(), fields.I16());
        return Color(type, fields.U32(), tint / 32767.0);
    }

    /// <summary>A colour by its XColorType: 1 = palette index, 2 = RGB, 3 = theme colour; null for the automatic one.</summary>
    /// <param name="tint">-1 (black) to 1 (white).</param>
    public string? Color(uint type, uint value, double tint)
    {
        var element = new XElement("color", new XAttribute("tint", (double.IsFinite(tint) ? Math.Clamp(tint, -1, 1) : 0).ToString("R", CultureInfo.InvariantCulture)));
        switch (type)
        {
            case 1 when value < 64 && Palette((int)value) is { } indexed:
                element.SetAttributeValue("rgb", "FF" + indexed[1..]);
                break;
            case 2:
                element.SetAttributeValue("rgb", $"FF{value & 0xFF:X2}{value >> 8 & 0xFF:X2}{value >> 16 & 0xFF:X2}");
                break;
            case 3 when value < 12:
                element.SetAttributeValue("theme", value);
                break;
            default:
                return null;
        }
        return _theme.Spreadsheet(element);
    }
}

/// <summary>The bytes of a record, read in order; past the end everything is 0 and <see cref="Short"/> says so.</summary>
internal ref struct BiffFields(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at;

    public bool Short { get; private set; }
    public readonly int Left => _data.Length - _at;

    public byte U8() => Bytes(1) is [var value] ? value : (byte)0;
    public ushort U16() => Bytes(2) is { Length: 2 } bytes ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : (ushort)0;
    public short I16() => (short)U16();
    public uint U32() => Bytes(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : 0;
    public int I32() => (int)U32();
    public double F64() => Bytes(8) is { Length: 8 } bytes ? BinaryPrimitives.ReadDoubleLittleEndian(bytes) : 0;
    public void Skip(int count) => Bytes(count);

    public ReadOnlySpan<byte> Bytes(int count)
    {
        if (count > Left)
        {
            Short = true;
            _at = _data.Length;
            return [];
        }
        var bytes = _data.Slice(_at, count);
        _at += count;
        return bytes;
    }
}
