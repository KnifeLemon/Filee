// Writes a NetCDF-3 classic (CDF-1, big-endian) file. The format is the documented Unidata NetCDF classic layout:
// magic CDF\x01, numrecs, dimension list, global attributes, variable list, then each variable's contiguous data.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Grib;

internal sealed record NetCdfDimension(string Name, int Length);

internal sealed record NetCdfAttribute(string Name, int Type, string? Text = null, float Number = 0,
    double Number64 = 0);

internal sealed class NetCdfVariable
{
    public NetCdfVariable(string name, int[] dimensionIds, int type, float[]? floats = null, double[]? doubles = null,
        string? text = null)
    {
        Name = name;
        DimensionIds = dimensionIds;
        Type = type;
        Floats = floats;
        Doubles = doubles;
        Text = text;
    }

    public string Name { get; }
    public int[] DimensionIds { get; }
    public int Type { get; }
    public float[]? Floats { get; }
    public double[]? Doubles { get; }
    public string? Text { get; }
    public List<NetCdfAttribute> Attributes { get; } = [];
}

internal static class NetCdf3Writer
{
    public const int NcChar = 2;
    public const int NcInt = 4;
    public const int NcFloat = 5;
    public const int NcDouble = 6;

    private const float FillFloat = 9.969209968386869e+36f;
    private const double FillDouble = 9.969209968386869e+36;

    public static void Write(string path, IReadOnlyList<NetCdfDimension> dimensions,
        IReadOnlyList<NetCdfAttribute> globalAttributes, IReadOnlyList<NetCdfVariable> variables)
    {
        var sizes = variables.Select(v => ElementCount(v, dimensions) * ElementSize(v.Type)).ToList();
        var vsizes = sizes.Select(s => (s + 3) & ~3).ToList();
        // CDF-1 requires each variable's data to start on a 4-byte boundary.
        var headerLength = (HeaderLength(dimensions, globalAttributes, variables) + 3) & ~3;
        var begins = new int[variables.Count];
        var offset = headerLength;
        for (var i = 0; i < variables.Count; i++)
        {
            begins[i] = offset;
            offset += vsizes[i];
            if (offset > int.MaxValue - 64)
                throw new InvalidDataException("NetCDF: file too large for classic format.");
        }

        using var stream = new MemoryStream(offset);
        WriteHeader(stream, dimensions, globalAttributes, variables, begins);
        if (stream.Length != headerLength)
            throw new InvalidOperationException("NetCDF: header length mismatch.");
        foreach (var (variable, size) in variables.Zip(sizes))
        {
            if (variable.Type == NcFloat)
                foreach (var value in variable.Floats ?? [])
                    WriteFloat(stream, float.IsNaN(value) ? FillFloat : value);
            else if (variable.Type == NcDouble)
                foreach (var value in variable.Doubles ?? [])
                    WriteDouble(stream, double.IsNaN(value) ? FillDouble : value);
            else if (variable.Type == NcChar)
            {
                var bytes = Encoding.UTF8.GetBytes(variable.Text ?? "");
                var padded = (size + 3) & ~3;
                stream.Write(bytes, 0, Math.Min(bytes.Length, padded));
                for (var p = bytes.Length; p < padded; p++)
                    stream.WriteByte(0);
            }
            else
                throw new InvalidDataException($"NetCDF: unsupported variable type {variable.Type}.");
            var padding = variable.Type == NcChar ? 0 : ((size + 3) & ~3) - size;
            for (var p = 0; p < padding; p++)
                stream.WriteByte((byte)(variable.Type == NcDouble ? 0x47 : 0x7c));
        }
        File.WriteAllBytes(path, stream.ToArray());
    }

    private static int ElementCount(NetCdfVariable variable, IReadOnlyList<NetCdfDimension> dimensions) =>
        variable.DimensionIds.Length == 0 ? 1 : variable.DimensionIds.Aggregate(1, (count, id) => checked(count * dimensions[id].Length));

    private static int ElementSize(int type) => type switch
    {
        NcChar or 1 => 1,
        3 => 2,
        NcInt or NcFloat => 4,
        NcDouble => 8,
        _ => throw new InvalidDataException($"NetCDF: unknown type {type}."),
    };

    private static int NameLength(string name) => 4 + ((Encoding.UTF8.GetByteCount(name) + 3) & ~3);

    private static int AttributeLength(NetCdfAttribute attribute)
    {
        var valueBytes = attribute.Type == NcChar
            ? (Encoding.UTF8.GetByteCount(attribute.Text ?? "") + 3) & ~3
            : ElementSize(attribute.Type);
        return NameLength(attribute.Name) + 4 + 4 + valueBytes;
    }

    private static int AttributesLength(IReadOnlyList<NetCdfAttribute> attributes) =>
        8 + attributes.Sum(AttributeLength);

    private static int HeaderLength(IReadOnlyList<NetCdfDimension> dimensions,
        IReadOnlyList<NetCdfAttribute> globals, IReadOnlyList<NetCdfVariable> variables)
    {
        var size = 8; // magic + numrecs
        size += 8 + dimensions.Sum(d => NameLength(d.Name) + 4);
        size += AttributesLength(globals);
        size += 8 + variables.Sum(v => NameLength(v.Name) + 4 + 4 * v.DimensionIds.Length +
                                       AttributesLength(v.Attributes) + 4 + 4 + 4);
        return size;
    }

    private static void WriteHeader(Stream stream, IReadOnlyList<NetCdfDimension> dimensions,
        IReadOnlyList<NetCdfAttribute> globals, IReadOnlyList<NetCdfVariable> variables, int[] begins)
    {
        stream.Write([(byte)'C', (byte)'D', (byte)'F', 0x01]);
        Int(stream, 0); // numrecs (no unlimited dimension)
        Int(stream, 10); // NC_DIMENSION
        Int(stream, dimensions.Count);
        foreach (var d in dimensions)
        {
            Name(stream, d.Name);
            Int(stream, d.Length);
        }
        WriteAttributes(stream, globals);
        Int(stream, 11); // NC_VARIABLE
        Int(stream, variables.Count);
        for (var i = 0; i < variables.Count; i++)
        {
            var v = variables[i];
            Name(stream, v.Name);
            Int(stream, v.DimensionIds.Length);
            foreach (var id in v.DimensionIds)
                Int(stream, id);
            WriteAttributes(stream, v.Attributes);
            Int(stream, v.Type);
            Int(stream, ((ElementCount(v, dimensions) * ElementSize(v.Type)) + 3) & ~3);
            Int(stream, begins[i]);
        }
        while (stream.Length % 4 != 0)
            stream.WriteByte(0);
    }

    private static void WriteAttributes(Stream stream, IReadOnlyList<NetCdfAttribute> attributes)
    {
        Int(stream, 12); // NC_ATTRIBUTE
        Int(stream, attributes.Count);
        foreach (var a in attributes)
        {
            Name(stream, a.Name);
            Int(stream, a.Type);
            if (a.Type == NcChar)
            {
                var bytes = Encoding.UTF8.GetBytes(a.Text ?? "");
                Int(stream, bytes.Length);
                stream.Write(bytes);
                for (var p = bytes.Length; p < ((bytes.Length + 3) & ~3); p++)
                    stream.WriteByte(0);
            }
            else
            {
                Int(stream, 1);
                if (a.Type == NcFloat)
                    WriteFloat(stream, a.Number);
                else if (a.Type == NcDouble)
                    WriteDouble(stream, a.Number64);
                else
                    Int(stream, (int)a.Number);
            }
        }
    }

    private static void Name(Stream stream, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        Int(stream, bytes.Length);
        stream.Write(bytes);
        for (var p = bytes.Length; p < ((bytes.Length + 3) & ~3); p++)
            stream.WriteByte(0);
    }

    private static void Int(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteFloat(Stream stream, float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, BitConverter.SingleToUInt32Bits(value));
        stream.Write(bytes);
    }

    private static void WriteDouble(Stream stream, double value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, BitConverter.DoubleToUInt64Bits(value));
        stream.Write(bytes);
    }
}
