// Synthetic SPSS Viewer output fixtures for tests: light table binaries, structure XML, legacy chart data and
// complete .spv ZIP archives. No real sample files are stored in the repository.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Filee.Engines.Tests;

internal sealed class SpvOut
{
    private readonly MemoryStream _stream = new();
    private readonly BinaryWriter _writer;

    public SpvOut()
    {
        _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
    }

    public byte[] ToArray()
    {
        _writer.Flush();
        return _stream.ToArray();
    }

    public void Byte(byte value) => _writer.Write(value);

    public void I16(short value) => _writer.Write(value);

    public void I32(int value) => _writer.Write(value);

    public void I64(long value) => _writer.Write(value);

    public void F32(float value) => _writer.Write(value);

    public void F64(double value) => _writer.Write(value);

    public void U32Be(uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        _writer.Write(bytes);
    }

    public void Bytes(byte[] bytes) => _writer.Write(bytes);

    public void Text(string value) => TextBytes(Encoding.UTF8.GetBytes(value));

    public void TextBytes(byte[] bytes)
    {
        I32(bytes.Length);
        _writer.Write(bytes);
    }

    public void ValueString(string value) => ValueStringBytes(Encoding.UTF8.GetBytes(value));

    public void ValueStringBytes(byte[] bytes)
    {
        Byte(3);
        TextBytes(bytes);
        Byte(0x58);
        Text("");
        TextBytes(bytes);
        Byte(1);
    }

    public void ValueNumber(double value, int format)
    {
        Byte(1);
        Byte(0x58);
        I32(format);
        F64(value);
    }

    public void ValueNumberWithRefs(double value, int format, int[] references, string[] subscripts)
    {
        Byte(1);
        Byte(0x31);
        I32(references.Length);
        foreach (var reference in references)
            I16((short)reference);
        I32(subscripts.Length);
        foreach (var subscript in subscripts)
            Text(subscript);
        I32(0); // no per-value styles
        I32(format);
        F64(value);
    }

    public void ValueVariable(string name, string label, int show)
    {
        Byte(5);
        Byte(0x58);
        Text(name);
        Text(label);
        Byte((byte)show);
    }

    public void ValueTemplate(string template, params string[][] arguments)
    {
        Byte(0x58);
        Text(template);
        I32(arguments.Length);
        foreach (var argument in arguments)
        {
            I32(argument.Length == 0 ? 0 : argument.Length);
            if (argument.Length > 0)
                I32(0);
            foreach (var value in argument)
                ValueString(value);
        }
    }
}

internal sealed class SpvCatSpec
{
    public required string Name { get; init; }
    public bool IsLeaf { get; init; }
    public int LeafIndex { get; init; }
    public bool Merge { get; init; }
    public List<SpvCatSpec> Children { get; init; } = [];
    public Action<SpvOut>? CustomName { get; init; }

    public static SpvCatSpec Leaf(string name, int leafIndex) => new() { Name = name, IsLeaf = true, LeafIndex = leafIndex };

    public static SpvCatSpec Group(string name, bool merge, params SpvCatSpec[] children) =>
        new() { Name = name, Merge = merge, Children = [.. children] };
}

internal sealed class SpvDimSpec
{
    public required string Name { get; init; }
    public int Kind { get; init; }
    public bool HideDimLabel { get; init; } = true;
    public List<SpvCatSpec> Roots { get; init; } = [];
}

internal sealed class SpvTableSpec
{
    public string Title { get; set; } = "Case Processing Summary";
    public string Subtype { get; set; } = "Case Processing Summary";
    public string? Corner { get; set; }
    public string? Caption { get; set; }
    public string Locale { get; set; } = "en_US.windows-1252";
    public string Charset { get; set; } = "windows-1252";
    public double Small { get; set; } = 0.0001;
    public char Decimal { get; set; } = '.';
    public char Grouping { get; set; } = ',';
    public int CurrentLayer { get; set; }
    public bool ShowAlphabeticMarkers { get; set; } = true;
    public List<(string Text, string? Marker, int Show)> Footnotes { get; } = [];
    public List<(Action<SpvOut> Text, string? Marker, int Show)> CustomFootnotes { get; } = [];
    public List<SpvDimSpec> Dimensions { get; } = [];
    public List<int> Layers { get; } = [];
    public List<int> Rows { get; } = [];
    public List<int> Columns { get; } = [];
    public List<(long Index, Action<SpvOut> Value)> Cells { get; } = [];

    public byte[] Build() => SpvFixture.LightTable(this);
}

internal static class SpvFixture
{
    public const int FormatFix0 = 0x052800;
    public const int FormatFix1 = 0x052801;
    public const int FormatPct1 = 0x1F2801;
    public const int FormatDateTime = 0x161400;

    public static byte[] LightTable(SpvTableSpec spec)
    {
        var o = new SpvOut();
        // Header
        o.Byte(1);
        o.Byte(0);
        o.I32(3);
        o.Byte(1);
        o.Byte(0);
        o.Byte(0);
        o.Byte(0);
        o.Byte(1);
        o.I32(21);
        o.I32(66);
        o.I32(96);
        o.I32(48);
        o.I32(160);
        o.I64(1234567890123);

        // Titles
        o.ValueString(spec.Title);
        o.ValueString(spec.Subtype);
        o.Byte(0x31);
        o.ValueString(spec.Title);
        if (!string.IsNullOrEmpty(spec.Corner))
        {
            o.Byte(0x31);
            o.ValueString(spec.Corner!);
        }
        else
        {
            o.Byte(0x58);
        }
        if (!string.IsNullOrEmpty(spec.Caption))
        {
            o.Byte(0x31);
            o.ValueString(spec.Caption!);
        }
        else
        {
            o.Byte(0x58);
        }

        // Footnotes
        var footnotes = spec.CustomFootnotes.ToList();
        footnotes.AddRange(spec.Footnotes.Select(f => ((Action<SpvOut>)(v => v.ValueString(f.Text)), f.Marker, f.Show)));
        o.I32(footnotes.Count);
        foreach (var footnote in footnotes)
        {
            footnote.Text(o);
            if (footnote.Marker is not null)
            {
                o.Byte(0x31);
                o.ValueString(footnote.Marker);
            }
            else
            {
                o.Byte(0x58);
            }
            o.I32(footnote.Show);
        }

        // Areas
        for (var i = 1; i <= 8; i++)
        {
            o.Byte((byte)i);
            o.Byte(0x31);
            o.Text("SansSerif");
            o.F32(12f);
            o.I32(0);
            o.Byte(0);
            o.I32(i is 5 or 6 or 7 ? 64173 : 2);
            o.I32(0);
            o.Text("#000000");
            o.Text("#ffffff");
            o.Byte(0);
            o.Text("");
            o.Text("");
            o.I32(8);
            o.I32(10);
            o.I32(1);
            o.I32(4);
        }

        // Borders
        var borders = new SpvOut();
        borders.U32Be(1);
        borders.U32Be(1);
        borders.Bytes(new byte[12]);
        borders.Byte(0);
        borders.Bytes([0, 0, 0]);
        Block(o, borders);

        // Print settings
        var print = new SpvOut();
        print.U32Be(1);
        print.Bytes(new byte[6]);
        print.U32Be(0);
        print.U32Be(0);
        Block(o, print);

        // Table settings
        var settings = new SpvOut();
        settings.U32Be(1);
        settings.U32Be(4);
        settings.U32Be((uint)spec.CurrentLayer);
        settings.Byte(0);
        settings.Byte(0);
        settings.Byte((byte)(spec.ShowAlphabeticMarkers ? 1 : 0));
        settings.Byte(1);
        settings.Byte(0);
        settings.U32Be(0);
        settings.U32Be(0);
        settings.U32Be(0);
        Block(o, settings);

        // Formats
        o.I32(0);
        o.Text(spec.Locale);
        o.I32(spec.CurrentLayer);
        o.Byte(0);
        o.Byte(0);
        o.Byte(0);
        o.I32(1948);
        o.Byte((byte)spec.Decimal);
        o.Byte((byte)spec.Grouping);
        o.I32(0);

        var x1 = new SpvOut();
        x1.Byte(0);
        x1.Byte(1);
        x1.Byte(0);
        x1.Byte(0);
        x1.Byte(0);
        x1.Byte(0);
        x1.I32(-1);
        x1.I32(-1);
        x1.Bytes(new byte[17]);
        x1.Byte(0);
        x1.Byte(1);
        var x1Bytes = x1.ToArray();

        var x2 = new byte[16];
        var x3 = new SpvOut();
        x3.Byte(1);
        x3.Byte(0);
        x3.Byte(4);
        x3.Bytes([0, 0, 0]);
        x3.Text("");
        x3.Text("");
        x3.Text("");
        x3.Text(spec.Charset);
        x3.Text(spec.Locale);
        x3.Bytes(new byte[4]);
        x3.I32(1948);
        x3.Byte((byte)spec.Decimal);
        x3.Byte((byte)spec.Grouping);
        x3.F64(spec.Small);
        x3.Byte(1);
        x3.I32(0); // no dataset/datafile
        x3.Byte((byte)'.');
        x3.Byte(0);
        var x3Bytes = x3.ToArray();

        var formats = new SpvOut();
        formats.I32(x1Bytes.Length + 4 + x2.Length);
        formats.Bytes(x1Bytes);
        formats.I32(x2.Length);
        formats.Bytes(x2);
        formats.I32(x3Bytes.Length);
        formats.Bytes(x3Bytes);
        Block(o, formats);

        // Dimensions
        o.I32(spec.Dimensions.Count);
        for (var i = 0; i < spec.Dimensions.Count; i++)
        {
            var dim = spec.Dimensions[i];
            o.ValueString(dim.Name);
            o.Byte(0);
            o.Byte((byte)dim.Kind);
            o.I32(2);
            o.Byte((byte)(dim.HideDimLabel ? 1 : 0));
            o.Byte(0);
            o.Byte(1);
            o.I32(i);
            o.I32(dim.Roots.Count);
            foreach (var root in dim.Roots)
                WriteCategory(o, root);
        }

        // Axes
        o.I32(spec.Layers.Count);
        o.I32(spec.Rows.Count);
        o.I32(spec.Columns.Count);
        foreach (var index in spec.Layers.Concat(spec.Rows).Concat(spec.Columns))
            o.I32(index);

        // Cells
        o.I32(spec.Cells.Count);
        foreach (var (index, value) in spec.Cells)
        {
            o.I64(index);
            value(o);
        }
        return o.ToArray();
    }

    private static void WriteCategory(SpvOut o, SpvCatSpec category)
    {
        if (category.CustomName is not null)
            category.CustomName(o);
        else
            o.ValueString(category.Name);
        if (category.IsLeaf)
        {
            o.Bytes([0, 0, 0]);
            o.I32(2);
            o.I32(category.LeafIndex);
            o.I32(0);
            return;
        }
        o.Byte((byte)(category.Merge ? 1 : 0));
        o.Bytes([0, 1]);
        o.I32(0);
        o.I32(-1);
        o.I32(category.Children.Count);
        foreach (var child in category.Children)
            WriteCategory(o, child);
    }

    private static void Block(SpvOut o, SpvOut content)
    {
        var bytes = content.ToArray();
        o.I32(bytes.Length);
        o.Bytes(bytes);
    }

    public static byte[] Structure(string inner)
    {
        var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<heading xmlns=\"http://xml.spss.com/spss/viewer/viewer-tree\" xmlns:vtx=\"http://xml.spss.com/spss/viewer/viewer-text\" " +
            "xmlns:vtb=\"http://xml.spss.com/spss/viewer/viewer-table\" xmlns:vgr=\"http://xml.spss.com/spss/viewer/viewer-graph\">" +
            "<label>Output</label>" + inner + "</heading>";
        return Encoding.UTF8.GetBytes(xml);
    }

    public static string Heading(string label, string inner) =>
        $"<heading commandName=\"{label}\" locale=\"en-US\"><label>{label}</label>{inner}</heading>";

    public static string Container(string label, string inner, bool hidden = false) =>
        $"<container visibility=\"{(hidden ? "hidden" : "visible")}\"><label>{label}</label>{inner}</container>";

    public static string Text(string html, string type = "text", bool hidden = false) =>
        $"<container visibility=\"{(hidden ? "hidden" : "visible")}\"><label>Title</label><vtx:text commandName=\"Test\" type=\"{type}\"><html lang=\"en\"><![CDATA[{html}]]></html></vtx:text></container>";

    public static string Table(string dataPath, string type = "table", string subtype = "Test", string? path = null)
    {
        var paths = $"<dataPath>{dataPath}</dataPath>" + (path is null ? "" : $"<path>{path}</path>");
        return $"<container visibility=\"visible\"><label>{subtype}</label><vtb:table commandName=\"Test\" subType=\"{subtype}\" tableId=\"1\" type=\"{type}\"><vtb:tableStructure>{paths}</vtb:tableStructure></vtb:table></container>";
    }

    public static string Graph(string path, string? dataPath = null)
    {
        var data = dataPath is null ? "" : $"<dataPath>{dataPath}</dataPath>";
        return $"<container visibility=\"visible\"><label>Chart</label><vgr:graph VDPId=\"1\"><vtb:path>{path}</vtb:path>{data}</vgr:graph></container>";
    }

    public static byte[] Zip(params (string Name, byte[] Bytes)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var output = entry.Open();
                output.Write(bytes);
            }
        }
        return stream.ToArray();
    }

    public static byte[] LegacyChartData(string[] variableNames, params double[][] values)
    {
        const int sourceNameLength = 64;
        const int variableNameLength = 288;
        var nValues = values[0].Length;
        var offset = 8 + 12 + sourceNameLength + 4;
        var o = new SpvOut();
        o.Byte(0);
        o.Byte(0xB0);
        o.I16(1);
        var total = offset + variableNames.Length * (variableNameLength + nValues * 8);
        o.I32(total);
        o.I32(nValues);
        o.I32(variableNames.Length);
        o.I32(offset);
        o.Bytes(FixedAscii("source0", sourceNameLength));
        o.I32(0);
        for (var v = 0; v < variableNames.Length; v++)
        {
            o.Bytes(FixedAscii(variableNames[v], variableNameLength));
            foreach (var value in values[v])
                o.F64(value);
        }
        return o.ToArray();
    }

    private static byte[] FixedAscii(string text, int length)
    {
        var bytes = new byte[length];
        Encoding.ASCII.GetBytes(text, bytes);
        return bytes;
    }
}
