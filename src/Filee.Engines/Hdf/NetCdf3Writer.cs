// Writes NetCDF-3 classic (CDF-1, big-endian) files: magic CDF\x01, dimensions, global attributes,
// variables with attributes, then 4-byte aligned variable data. Compatible with netCDF-C, netCDF4-python and xarray.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Hdf;

internal sealed record NcDimension(string Name, int Length);

internal sealed record NcAttribute(string Name, int Type, string? Text = null, double[]? Numbers = null)
{
    public static NcAttribute String(string name, string text) => new(name, NetCdf3Writer.NcChar, Text: text);
    public static NcAttribute Double(string name, double value) => new(name, NetCdf3Writer.NcDouble, Numbers: [value]);
    public static NcAttribute Float(string name, float value) => new(name, NetCdf3Writer.NcFloat, Numbers: [value]);
    public static NcAttribute Int(string name, int value) => new(name, NetCdf3Writer.NcInt, Numbers: [value]);
}

internal sealed class NcVariable
{
    public NcVariable(string name, int[] dimensionIds, int type, Array? data = null)
    {
        Name = name;
        DimensionIds = dimensionIds;
        Type = type;
        Data = data;
    }

    public string Name { get; }
    public int[] DimensionIds { get; }
    public int Type { get; }
    public Array? Data { get; }
    public List<NcAttribute> Attributes { get; } = [];
}

internal static class NetCdf3Writer
{
    public const int NcByte = 1;
    public const int NcChar = 2;
    public const int NcShort = 3;
    public const int NcInt = 4;
    public const int NcFloat = 5;
    public const int NcDouble = 6;
    private const int MaxClassicFile = int.MaxValue;

    public static void Write(string path, IReadOnlyList<NcDimension> dimensions,
        IReadOnlyList<NcAttribute> globals, IReadOnlyList<NcVariable> variables)
    {
        var elementCounts = variables.Select(v => ElementCount(v, dimensions)).ToArray();
        var byteCounts = variables.Select((v, i) => checked(elementCounts[i] * TypeSize(v.Type))).ToArray();
        var begins = new int[variables.Count];
        var padding = new int[variables.Count];
        var headerLength = Align4(HeaderLength(dimensions, globals, variables));
        var offset = (long)headerLength;
        for (var i = 0; i < variables.Count; i++)
        {
            begins[i] = checked((int)offset);
            var aligned = Align4(byteCounts[i]);
            padding[i] = aligned - byteCounts[i];
            offset += aligned;
            if (offset > MaxClassicFile)
                throw new InvalidDataException("NetCDF: output exceeds the 2 GB NetCDF-3 classic limit.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteHeader(stream, dimensions, globals, variables, begins, elementCounts, byteCounts);
        if (stream.Position != headerLength)
            throw new InvalidOperationException("NetCDF: header length mismatch.");
        for (var i = 0; i < variables.Count; i++)
            WriteVariable(stream, variables[i], elementCounts[i], begins[i], padding[i]);
    }

    private static int ElementCount(NcVariable variable, IReadOnlyList<NcDimension> dimensions) =>
        variable.DimensionIds.Length == 0
            ? 1
            : variable.DimensionIds.Aggregate(1, (count, id) => checked(count * dimensions[id].Length));

    private static int TypeSize(int type) => type switch
    {
        NcByte or NcChar => 1,
        NcShort => 2,
        NcInt or NcFloat => 4,
        NcDouble => 8,
        _ => throw new InvalidDataException($"NetCDF: unsupported type {type}."),
    };

    private static int Align4(int value) => (value + 3) & ~3;

    private static int NameLength(string name) => Align4(4 + Encoding.UTF8.GetByteCount(name));

    private static int AttributeLength(NcAttribute attribute)
    {
        if (attribute.Type == NcChar)
            return NameLength(attribute.Name) + 8 + Align4(Encoding.UTF8.GetByteCount(attribute.Text ?? ""));
        return NameLength(attribute.Name) + 8 + TypeSize(attribute.Type) * (attribute.Numbers?.Length ?? 1);
    }

    private static int AttributesLength(IReadOnlyList<NcAttribute> attributes) =>
        8 + attributes.Sum(AttributeLength);

    private static int HeaderLength(IReadOnlyList<NcDimension> dimensions,
        IReadOnlyList<NcAttribute> globals, IReadOnlyList<NcVariable> variables) =>
        8 + (8 + dimensions.Sum(d => NameLength(d.Name) + 4))
          + AttributesLength(globals)
          + (8 + variables.Sum(v => NameLength(v.Name) + 4 + 4 * v.DimensionIds.Length
                                    + AttributesLength(v.Attributes) + 12));

    private static void WriteHeader(Stream stream, IReadOnlyList<NcDimension> dimensions,
        IReadOnlyList<NcAttribute> globals, IReadOnlyList<NcVariable> variables, int[] begins,
        int[] elementCounts, int[] byteCounts)
    {
        stream.Write([(byte)'C', (byte)'D', (byte)'F', 0x01]);
        Int(stream, 0); // numrecs
        Int(stream, 10); // NC_DIMENSION
        Int(stream, dimensions.Count);
        foreach (var dimension in dimensions)
        {
            Name(stream, dimension.Name);
            Int(stream, dimension.Length);
        }
        WriteAttributes(stream, globals);
        Int(stream, 11); // NC_VARIABLE
        Int(stream, variables.Count);
        for (var i = 0; i < variables.Count; i++)
        {
            var variable = variables[i];
            Name(stream, variable.Name);
            Int(stream, variable.DimensionIds.Length);
            foreach (var id in variable.DimensionIds)
                Int(stream, id);
            WriteAttributes(stream, variable.Attributes);
            Int(stream, variable.Type);
            Int(stream, Align4(byteCounts[i]));
            Int(stream, begins[i]);
        }
        while (stream.Position % 4 != 0)
            stream.WriteByte(0);
    }

    private static void WriteAttributes(Stream stream, IReadOnlyList<NcAttribute> attributes)
    {
        Int(stream, 12); // NC_ATTRIBUTE
        Int(stream, attributes.Count);
        foreach (var attribute in attributes)
        {
            Name(stream, attribute.Name);
            Int(stream, attribute.Type);
            if (attribute.Type == NcChar)
            {
                var bytes = Encoding.UTF8.GetBytes(attribute.Text ?? "");
                Int(stream, bytes.Length);
                stream.Write(bytes);
                for (var p = bytes.Length; p < Align4(bytes.Length); p++)
                    stream.WriteByte(0);
                continue;
            }
            var values = attribute.Numbers ?? [0];
            Int(stream, values.Length);
            foreach (var value in values)
                WriteNumber(stream, attribute.Type, value);
        }
    }

    private static void Name(Stream stream, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        Int(stream, bytes.Length);
        stream.Write(bytes);
        for (var p = bytes.Length; p < Align4(bytes.Length); p++)
            stream.WriteByte(0);
    }

    private static void WriteVariable(Stream stream, NcVariable variable, int count, int begin, int padding)
    {
        if (stream.Position != begin)
            throw new InvalidOperationException("NetCDF: variable offset mismatch.");
        var data = variable.Data;
        if (data is not null && data.Length < count)
            throw new InvalidDataException($"NetCDF: variable '{variable.Name}' has too few values.");
        for (var i = 0; i < count; i++)
        {
            switch (variable.Type)
            {
                case NcByte:
                    stream.WriteByte(data is sbyte[] sb ? unchecked((byte)sb[i])
                        : data is byte[] b ? b[i] : (byte)ClampInt(data, i));
                    break;
                case NcChar:
                    stream.WriteByte(data is byte[] chars ? chars[i] : (byte)ClampInt(data, i));
                    break;
                case NcShort:
                    Short(stream, data is short[] s ? s[i] : (short)ClampInt(data, i));
                    break;
                case NcInt:
                    Int(stream, data is int[] n ? n[i] : ClampInt(data, i));
                    break;
                case NcFloat:
                    Float(stream, (float)ValueAt(data, i));
                    break;
                case NcDouble:
                    Double(stream, ValueAt(data, i));
                    break;
                default:
                    throw new InvalidDataException($"NetCDF: unsupported variable type {variable.Type}.");
            }
        }
        var fillByte = variable.Type == NcDouble ? (byte)0x47 : (byte)0x7c;
        for (var p = 0; p < padding; p++)
            stream.WriteByte(fillByte);
    }

    private static double ValueAt(Array? data, int index) => data switch
    {
        double[] d => d[index],
        float[] f => f[index],
        long[] l => l[index],
        int[] n => n[index],
        short[] s => s[index],
        byte[] b => b[index],
        sbyte[] sb => sb[index],
        _ => 0,
    };

    private static int ClampInt(Array? data, int index)
    {
        var value = ValueAt(data, index);
        if (double.IsNaN(value))
            return 0;
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : 0;
    }

    private static void WriteNumber(Stream stream, int type, double value)
    {
        switch (type)
        {
            case NcByte:
            case NcShort:
            case NcInt:
                Int(stream, ClampToInt(value));
                break;
            case NcFloat:
                Float(stream, (float)value);
                break;
            case NcDouble:
                Double(stream, value);
                break;
            default:
                throw new InvalidDataException($"NetCDF: unsupported attribute type {type}.");
        }
    }

    private static int ClampToInt(double value) =>
        double.IsNaN(value) || value is < int.MinValue or > int.MaxValue ? 0 : (int)value;

    private static void Int(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void Short(Stream stream, short value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void Float(Stream stream, float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, BitConverter.SingleToUInt32Bits(value));
        stream.Write(bytes);
    }

    private static void Double(Stream stream, double value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, BitConverter.DoubleToUInt64Bits(value));
        stream.Write(bytes);
    }
}
