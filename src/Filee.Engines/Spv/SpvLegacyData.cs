// The legacy SPSS binary detail member (chartData.bin, legacy tableData.bin/warningData.bin/notesData.bin):
// named sources with named numeric variables, plus an optional overlay of string values.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Spv;

/// <summary>One parsed legacy detail member.</summary>
internal sealed class SpvLegacyData
{
    private static readonly Encoding LegacyFallback = SpvEncoding.Resolve("windows-1252", null);

    public List<SpvLegacySource> Sources { get; } = [];

    public SpvLegacySource? Source(string name) =>
        Sources.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Parses a legacy member; returns null when the member isn't a legacy binary member.</summary>
    public static SpvLegacyData? TryParse(byte[]? data)
    {
        if (data is null || data.Length < 8)
            return null;
        try
        {
            return Parse(data);
        }
        catch (Filee.Core.Conversion.ConversionRefusedException)
        {
            return null;
        }
    }

    public static SpvLegacyData Parse(byte[] data)
    {
        var r = new SpvBinary(data);
        r.Expect(0, "legacy header");
        var version = r.Byte();
        if (version is not (0xaf or 0xb0))
            throw SpvBinary.Refused($"unknown legacy member version 0x{version:x2}");
        var sourceCount = r.Int16();
        if (sourceCount < 0 || sourceCount > 1000)
            throw SpvBinary.Refused($"invalid legacy source count {sourceCount}");
        r.Int32(); // member size

        var metadata = new List<(string Name, int Values, int Variables, int Offset)>(sourceCount);
        for (var s = 0; s < sourceCount; s++)
        {
            var values = r.Int32();
            var variables = r.Int32();
            var offset = r.Int32();
            if (values < 0 || variables < 0 || offset < 0 || offset > data.Length)
                throw SpvBinary.Refused("invalid legacy source metadata");
            if ((long)values * variables > 50_000_000)
                throw SpvBinary.TooLarge("the SPSS chart or table data has too many values");
            var nameLength = version == 0xaf ? 28 : 64;
            var name = ReadFixedName(r.Bytes(nameLength));
            if (version == 0xb0)
                r.Int32();
            metadata.Add((name, values, variables, offset));
        }

        var result = new SpvLegacyData();
        var dataEnd = r.Position;
        foreach (var meta in metadata)
        {
            var source = new SpvLegacySource(meta.Name);
            r.Position = meta.Offset;
            for (var v = 0; v < meta.Variables; v++)
            {
                var variableName = ReadFixedName(r.Bytes(288));
                var numbers = new double[meta.Values];
                for (var i = 0; i < meta.Values; i++)
                    numbers[i] = r.Double();
                source.Variables.Add(new SpvLegacyVariable(variableName, numbers));
            }
            dataEnd = Math.Max(dataEnd, r.Position);
            result.Sources.Add(source);
        }
        if (dataEnd < data.Length)
            ReadStrings(data, dataEnd, result);
        return result;
    }

    private static void ReadStrings(byte[] data, int start, SpvLegacyData result)
    {
        var r = new SpvBinary(data, start);
        var mapCount = r.Count("string map", 1000);
        var maps = new List<(string Source, List<(string Variable, List<(int Value, int Label)> Pairs)>)>();
        for (var i = 0; i < mapCount; i++)
        {
            var sourceName = ReadString(r);
            var variableCount = r.Count("string variable", 100_000);
            var variables = new List<(string, List<(int, int)>)>();
            for (var v = 0; v < variableCount; v++)
            {
                var variableName = ReadString(r);
                var datumCount = r.Count("string datum", 10_000_000);
                var pairs = new List<(int, int)>(datumCount);
                for (var d = 0; d < datumCount; d++)
                    pairs.Add((r.Int32(), r.Int32()));
                variables.Add((variableName, pairs));
            }
            maps.Add((sourceName, variables));
        }
        var labelCount = r.Count("string label", 10_000_000);
        var labels = new string[labelCount];
        for (var i = 0; i < labelCount; i++)
        {
            r.Int32(); // frequency
            labels[i] = ReadString(r);
        }
        foreach (var (sourceName, variables) in maps)
        {
            var source = result.Source(sourceName);
            if (source is null)
                continue;
            for (var v = 0; v < variables.Count; v++)
            {
                var (variableName, pairs) = variables[v];
                var variable = source.Variables.FirstOrDefault(x => x.Name.Equals(variableName, StringComparison.OrdinalIgnoreCase))
                    ?? (v < source.Variables.Count ? source.Variables[v] : null);
                if (variable is null)
                    continue;
                foreach (var (valueIndex, labelIndex) in pairs)
                {
                    if ((uint)valueIndex < (uint)variable.Numbers.Length && (uint)labelIndex < (uint)labels.Length)
                        variable.SetText(valueIndex, labels[labelIndex]);
                }
            }
        }
    }

    private static string ReadFixedName(byte[] bytes)
    {
        var end = Array.IndexOf(bytes, (byte)0);
        var length = end >= 0 ? end : bytes.Length;
        return LegacyFallback.GetString(bytes, 0, length).Trim();
    }

    private static string ReadString(SpvBinary r)
    {
        var length = r.Int32();
        if (length < 0 || length > 64 * 1024 * 1024 || length > r.Remaining)
            throw SpvBinary.Refused("invalid legacy string");
        var bytes = r.Bytes(length);
        return SpvEncoding.Decode(bytes, LegacyFallback);
    }

    public override string ToString() => string.Join(", ", Sources.Select(s => s.Name));
}

internal sealed class SpvLegacySource(string name)
{
    public string Name { get; } = name;
    public List<SpvLegacyVariable> Variables { get; } = [];

    public SpvLegacyVariable? Variable(string name) =>
        Variables.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

internal sealed class SpvLegacyVariable(string name, double[] numbers)
{
    private string?[]? _text;

    public string Name { get; } = name;
    public double[] Numbers { get; } = numbers;
    public int Count => Numbers.Length;

    public void SetText(int index, string value)
    {
        _text ??= new string?[Numbers.Length];
        _text[index] = value;
    }

    public string? TextAt(int index) => _text is not null && (uint)index < (uint)_text.Length ? _text[index] : null;

    public double? NumberAt(int index)
    {
        if ((uint)index >= (uint)Numbers.Length)
            return null;
        var value = Numbers[index];
        return double.IsNaN(value) || value == -double.MaxValue ? null : value;
    }

    public string DisplayAt(int index)
    {
        if ((uint)index >= (uint)Numbers.Length)
            return "";
        if (TextAt(index) is { } text)
            return text;
        var number = NumberAt(index);
        return number is null ? "" : number.Value.ToString("G15", CultureInfo.InvariantCulture);
    }
}
