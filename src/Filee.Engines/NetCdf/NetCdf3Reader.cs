// Reads NetCDF-3 classic (CDF-1) and 64-bit offset (CDF-2) files into dimensions, attributes and typed variables.
// NetCDF-4/HDF5, CDF-5 and streaming files are refused with a clear message; all header and data offsets are bounds-checked.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Filee.Engines.NetCdf;

internal enum NetCdfType
{
    Byte = 1,
    Char = 2,
    Short = 3,
    Int = 4,
    Float = 5,
    Double = 6,
}

internal sealed record NetCdf3Attribute(string Name, NetCdfType Type, object Value)
{
    public string? Text => Value as string;
    public IReadOnlyList<double> Numbers => Value as double[] ?? [];
}

internal sealed record NetCdf3Dimension(string Name, int Length, bool Unlimited);

internal sealed class NetCdf3Variable
{
    public required string Name { get; init; }
    public required List<int> DimensionIds { get; init; }
    public required List<NetCdf3Attribute> Attributes { get; init; }
    public required NetCdfType Type { get; init; }
    public required long Vsize { get; init; }
    public required long Begin { get; init; }
    public int[] Shape { get; set; } = [];
    public bool IsRecord { get; set; }
    public Array Data { get; set; } = Array.Empty<double>();
    public double ScaleFactor { get; set; } = 1;
    public double AddOffset { get; set; }
    public double[] FillValues { get; set; } = [];
    public bool Unsigned { get; set; }

    public long Length => Data.LongLength;

    public NetCdf3Attribute? Attribute(string name) =>
        Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public bool IsMissing(long index)
    {
        double raw = Type switch
        {
            NetCdfType.Byte => ((sbyte[])Data)[index],
            NetCdfType.Char => ((byte[])Data)[index],
            NetCdfType.Short => ((short[])Data)[index],
            NetCdfType.Int => ((int[])Data)[index],
            NetCdfType.Float => ((float[])Data)[index],
            NetCdfType.Double => ((double[])Data)[index],
            _ => double.NaN,
        };
        if ((Type is NetCdfType.Float or NetCdfType.Double) && double.IsNaN(raw))
            return true;
        foreach (var fill in FillValues)
            if (raw == fill)
                return true;
        return false;
    }

    public object? GetValue(long index)
    {
        if (index < 0 || index >= Length || IsMissing(index))
            return null;
        if (Type == NetCdfType.Char)
            return ((byte[])Data)[index] == 0 ? null : ((char)((byte[])Data)[index]).ToString();
        if (Type is NetCdfType.Float or NetCdfType.Double || ScaleFactor != 1 || AddOffset != 0)
        {
            var scaled = RawNumber(index) * ScaleFactor + AddOffset;
            return double.IsFinite(scaled) ? scaled : null;
        }
        return Type switch
        {
            NetCdfType.Byte => (long)(Unsigned ? (byte)(sbyte)((sbyte[])Data)[index] : ((sbyte[])Data)[index]),
            NetCdfType.Short => (long)(Unsigned ? (ushort)((short[])Data)[index] : ((short[])Data)[index]),
            NetCdfType.Int => (long)((int[])Data)[index],
            _ => null,
        };
    }

    public double? GetNumber(long index)
    {
        if (index < 0 || index >= Length || IsMissing(index))
            return null;
        if (Type == NetCdfType.Char)
            return ((byte[])Data)[index];
        var value = RawNumber(index) * ScaleFactor + AddOffset;
        return double.IsFinite(value) ? value : null;
    }

    public string GetText(long index)
    {
        if (index < 0 || index >= Length)
            return "";
        if (Type == NetCdfType.Char)
        {
            var value = ((byte[])Data)[index];
            return value == 0 ? "" : ((char)value).ToString();
        }
        var number = GetNumber(index);
        if (number is null)
            return "";
        var value64 = number.Value;
        return Math.Abs(value64) < 1e15 && Math.Truncate(value64) == value64
            ? ((long)value64).ToString(CultureInfo.InvariantCulture)
            : value64.ToString("R", CultureInfo.InvariantCulture);
    }

    private double RawNumber(long index) => Type switch
    {
        NetCdfType.Byte => Unsigned ? (byte)(sbyte)((sbyte[])Data)[index] : ((sbyte[])Data)[index],
        NetCdfType.Char => ((byte[])Data)[index],
        NetCdfType.Short => Unsigned ? (ushort)((short[])Data)[index] : ((short[])Data)[index],
        NetCdfType.Int => ((int[])Data)[index],
        NetCdfType.Float => ((float[])Data)[index],
        NetCdfType.Double => ((double[])Data)[index],
        _ => 0,
    };
}

internal sealed class NetCdf3File
{
    public required int Version { get; init; }
    public required long NumRecords { get; init; }
    public required List<NetCdf3Dimension> Dimensions { get; init; }
    public required List<NetCdf3Attribute> GlobalAttributes { get; init; }
    public required List<NetCdf3Variable> Variables { get; init; }

    public int DimensionLength(int id) => Dimensions[id].Unlimited ? checked((int)NumRecords) : Dimensions[id].Length;

    public NetCdf3Variable? Variable(string name) =>
        Variables.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public NetCdf3Attribute? GlobalAttribute(string name) =>
        GlobalAttributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

internal static class NetCdf3Reader
{
    private const int MaxElements = 100_000_000;

    public static NetCdf3File Read(string path) => Read(File.ReadAllBytes(path));

    public static NetCdf3File Read(byte[] data)
    {
        if (data.Length >= 4 && data[0] == 0x89 && data[1] == (byte)'H' && data[2] == (byte)'D' && data[3] == (byte)'F')
            throw new InvalidDataException("NetCDF-4/HDF5 files aren't supported; save the file as NetCDF-3 classic (.nc).");
        if (data.Length < 4 || data[0] != (byte)'C' || data[1] != (byte)'D' || data[2] != (byte)'F')
            throw new InvalidDataException("This isn't a NetCDF classic file (its CDF header is missing).");
        var version = data[3];
        if (version is not (1 or 2))
            throw new InvalidDataException(version == 5
                ? "NetCDF CDF-5 files aren't supported; save the file as NetCDF-3 classic or 64-bit offset."
                : $"NetCDF version {version} isn't supported.");
        var reader = new Reader(data, 4);
        var numRecordsRaw = reader.U32();
        if (numRecordsRaw == uint.MaxValue)
            throw new InvalidDataException("NetCDF streaming files with an unknown record count aren't supported.");
        long numRecords = numRecordsRaw;
        var dimensions = ReadDimensions(ref reader);
        var unlimitedId = dimensions.FindIndex(d => d.Unlimited);
        var globalAttributes = ReadAttributes(ref reader);
        var variables = ReadVariables(ref reader, version, dimensions, unlimitedId, numRecords);
        long recordSize = 0;
        foreach (var variable in variables.Where(v => v.IsRecord))
            recordSize = checked(recordSize + PaddedBytes(variable, dimensions, numRecords));
        foreach (var variable in variables)
        {
            ReadVariableData(data, variable, dimensions, numRecords, recordSize);
            ApplyConventions(variable);
        }
        return new NetCdf3File
        {
            Version = version,
            NumRecords = numRecords,
            Dimensions = dimensions,
            GlobalAttributes = globalAttributes,
            Variables = variables,
        };
    }

    private static List<NetCdf3Dimension> ReadDimensions(ref Reader reader)
    {
        var result = new List<NetCdf3Dimension>();
        var tag = reader.I32();
        var count = reader.I32();
        if (tag == 0)
        {
            if (count != 0)
                throw new InvalidDataException("NetCDF: invalid absent dimension list.");
            return result;
        }
        if (tag != 10)
            throw new InvalidDataException("NetCDF: dimension list tag is missing.");
        CheckCount(count, reader.Remaining);
        var unlimited = false;
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name();
            var length = reader.I32();
            if (length < 0)
                throw new InvalidDataException($"NetCDF: dimension \"{name}\" has a negative length.");
            var isUnlimited = length == 0;
            if (isUnlimited)
            {
                if (unlimited)
                    throw new InvalidDataException("NetCDF: more than one unlimited dimension is invalid.");
                unlimited = true;
            }
            result.Add(new NetCdf3Dimension(name, length, isUnlimited));
        }
        return result;
    }

    private static List<NetCdf3Attribute> ReadAttributes(ref Reader reader)
    {
        var result = new List<NetCdf3Attribute>();
        var tag = reader.I32();
        var count = reader.I32();
        if (tag == 0)
        {
            if (count != 0)
                throw new InvalidDataException("NetCDF: invalid absent attribute list.");
            return result;
        }
        if (tag != 12)
            throw new InvalidDataException("NetCDF: attribute list tag is missing.");
        CheckCount(count, reader.Remaining);
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name();
            var type = ReadType(reader.I32());
            var length = reader.I32();
            if (length < 0)
                throw new InvalidDataException($"NetCDF: attribute \"{name}\" has a negative length.");
            if (type == NetCdfType.Char)
            {
                if (length > reader.Remaining)
                    throw new InvalidDataException("NetCDF: attribute text is truncated.");
                var text = Encoding.UTF8.GetString(reader.Bytes(length)).TrimEnd('\0');
                reader.Align();
                result.Add(new NetCdf3Attribute(name, type, text));
            }
            else
            {
                var byteCount = checked((long)length * TypeSize(type));
                if (byteCount > reader.Remaining)
                    throw new InvalidDataException("NetCDF: attribute values are truncated.");
                var values = reader.Numbers(type, length);
                reader.Align();
                result.Add(new NetCdf3Attribute(name, type, values));
            }
        }
        return result;
    }

    private static List<NetCdf3Variable> ReadVariables(ref Reader reader, int version,
        List<NetCdf3Dimension> dimensions, int unlimitedId, long numRecords)
    {
        var result = new List<NetCdf3Variable>();
        var tag = reader.I32();
        var count = reader.I32();
        if (tag == 0)
        {
            if (count != 0)
                throw new InvalidDataException("NetCDF: invalid absent variable list.");
            return result;
        }
        if (tag != 11)
            throw new InvalidDataException("NetCDF: variable list tag is missing.");
        CheckCount(count, reader.Remaining);
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name();
            var rank = reader.I32();
            CheckCount(rank, reader.Remaining);
            var dimIds = new List<int>(rank);
            for (var d = 0; d < rank; d++)
            {
                var id = reader.I32();
                if (id < 0 || id >= dimensions.Count)
                    throw new InvalidDataException($"NetCDF: variable \"{name}\" refers to a missing dimension.");
                dimIds.Add(id);
            }
            var attributes = ReadAttributes(ref reader);
            var type = ReadType(reader.I32());
            var vsize = reader.U32();
            var begin = version == 2 ? reader.I64() : reader.U32();
            if (begin < 0 || begin > reader.Data.Length || vsize > int.MaxValue)
                throw new InvalidDataException($"NetCDF: variable \"{name}\" has an invalid header.");
            var isRecord = unlimitedId >= 0 && dimIds.Count > 0 && dimIds[0] == unlimitedId;
            if (unlimitedId >= 0 && dimIds.Contains(unlimitedId) && !isRecord)
                throw new InvalidDataException("NetCDF: the unlimited dimension must be first in a record variable.");
            var shape = new int[dimIds.Count];
            long total = 1;
            for (var d = 0; d < shape.Length; d++)
            {
                var length = dimIds[d] == unlimitedId ? numRecords : dimensions[dimIds[d]].Length;
                if (length < 0 || length > int.MaxValue)
                    throw new InvalidDataException($"NetCDF: variable \"{name}\" is too large.");
                shape[d] = (int)length;
                if (!(isRecord && d == 0))
                    total = checked(total * shape[d]);
                if (total > MaxElements)
                    throw new InvalidDataException($"NetCDF: variable \"{name}\" is too large ({total} values).");
            }
            if (shape.Length == 0)
                total = 1;
            if (isRecord)
                total = checked(numRecords * shape.Skip(1).Aggregate(1L, (a, b) => checked(a * b)));
            if (total > MaxElements)
                throw new InvalidDataException($"NetCDF: variable \"{name}\" is too large ({total} values).");
            result.Add(new NetCdf3Variable
            {
                Name = name,
                DimensionIds = dimIds,
                Attributes = attributes,
                Type = type,
                Vsize = vsize,
                Begin = begin,
                Shape = shape,
                IsRecord = isRecord,
            });
        }
        return result;
    }

    private static long PaddedBytes(NetCdf3Variable variable, List<NetCdf3Dimension> dimensions, long numRecords)
    {
        long per = variable.Shape.Length <= 1
            ? 1
            : variable.Shape.Skip(1).Aggregate(1L, (a, b) => checked(a * b));
        var bytes = checked(per * TypeSize(variable.Type));
        return (bytes + 3) & ~3L;
    }

    private static int TypeSize(NetCdfType type) => type switch
    {
        NetCdfType.Byte or NetCdfType.Char => 1,
        NetCdfType.Short => 2,
        NetCdfType.Int or NetCdfType.Float => 4,
        NetCdfType.Double => 8,
        _ => throw new InvalidDataException("NetCDF: unknown variable type."),
    };

    private static NetCdfType ReadType(int value) => value switch
    {
        1 => NetCdfType.Byte,
        2 => NetCdfType.Char,
        3 => NetCdfType.Short,
        4 => NetCdfType.Int,
        5 => NetCdfType.Float,
        6 => NetCdfType.Double,
        _ => throw new InvalidDataException($"NetCDF: type {value} isn't a classic NetCDF type."),
    };

    private static void CheckCount(int count, int remaining)
    {
        if (count < 0 || count > remaining)
            throw new InvalidDataException("NetCDF: header count is out of range.");
    }

    private static void ReadVariableData(byte[] data, NetCdf3Variable variable,
        List<NetCdf3Dimension> dimensions, long numRecords, long recordSize)
    {
        var typeSize = TypeSize(variable.Type);
        long total = variable.Shape.Aggregate(1L, (a, b) => checked(a * b));
        if (variable.Shape.Length == 0)
            total = 1;
        if (total > MaxElements)
            throw new InvalidDataException($"NetCDF: variable \"{variable.Name}\" is too large ({total} values).");
        var count = checked((int)total);
        var result = Allocate(variable.Type, count);
        if (variable.IsRecord)
        {
            if (numRecords > 0)
            {
                var perRecord = variable.Shape.Length <= 1 ? 1L : variable.Shape.Skip(1).Aggregate(1L, (a, b) => checked(a * b));
                var perBytes = checked(perRecord * typeSize);
                var lastEnd = checked(variable.Begin + (numRecords - 1) * recordSize + perBytes);
                if (recordSize <= 0 || lastEnd > data.Length)
                    throw new InvalidDataException($"NetCDF: variable \"{variable.Name}\" data is truncated.");
                for (var r = 0; r < numRecords; r++)
                {
                    var offset = checked(variable.Begin + r * recordSize);
                    ReadSlice(data, checked((int)offset), perRecord, variable.Type, result, checked((int)(r * perRecord)));
                }
            }
        }
        else
        {
            var bytes = checked(total * typeSize);
            if (bytes > int.MaxValue || variable.Begin + bytes > data.Length)
                throw new InvalidDataException($"NetCDF: variable \"{variable.Name}\" data is truncated.");
            ReadSlice(data, checked((int)variable.Begin), total, variable.Type, result, 0);
        }
        variable.Data = result;
    }

    private static Array Allocate(NetCdfType type, int count) => type switch
    {
        NetCdfType.Byte => new sbyte[count],
        NetCdfType.Char => new byte[count],
        NetCdfType.Short => new short[count],
        NetCdfType.Int => new int[count],
        NetCdfType.Float => new float[count],
        NetCdfType.Double => new double[count],
        _ => throw new InvalidDataException("NetCDF: unknown variable type."),
    };

    private static void ReadSlice(byte[] data, int offset, long count, NetCdfType type, Array destination, int destinationOffset)
    {
        switch (type)
        {
            case NetCdfType.Byte:
                for (var i = 0; i < count; i++)
                    ((sbyte[])destination)[destinationOffset + i] = (sbyte)data[offset + i];
                break;
            case NetCdfType.Char:
                Array.Copy(data, offset, destination, destinationOffset, (int)count);
                break;
            case NetCdfType.Short:
                for (var i = 0; i < count; i++)
                    ((short[])destination)[destinationOffset + i] = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(offset + i * 2, 2));
                break;
            case NetCdfType.Int:
                for (var i = 0; i < count; i++)
                    ((int[])destination)[destinationOffset + i] = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset + i * 4, 4));
                break;
            case NetCdfType.Float:
                for (var i = 0; i < count; i++)
                    ((float[])destination)[destinationOffset + i] = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + i * 4, 4)));
                break;
            case NetCdfType.Double:
                for (var i = 0; i < count; i++)
                    ((double[])destination)[destinationOffset + i] = BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(offset + i * 8, 8));
                break;
        }
    }

    private static void ApplyConventions(NetCdf3Variable variable)
    {
        variable.ScaleFactor = variable.Attribute("scale_factor") is { Numbers.Count: > 0 } scale ? scale.Numbers[0] : 1;
        variable.AddOffset = variable.Attribute("add_offset") is { Numbers.Count: > 0 } offset ? offset.Numbers[0] : 0;
        variable.Unsigned = variable.Type is NetCdfType.Byte or NetCdfType.Short &&
                            variable.Attribute("_Unsigned") is { Text: { } text } && text.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
        var fills = new List<double>();
        if (variable.Attribute("_FillValue") is { Numbers.Count: > 0 } fill)
            fills.Add(fill.Numbers[0]);
        if (variable.Attribute("missing_value") is { Numbers.Count: > 0 } missing)
            fills.AddRange(missing.Numbers);
        if (fills.Count == 0)
        {
            fills.Add(variable.Type switch
            {
                NetCdfType.Byte => -127,
                NetCdfType.Char => 0,
                NetCdfType.Short => -32767,
                NetCdfType.Int => -2147483647,
                NetCdfType.Float => 9.969209968386869e+36f,
                NetCdfType.Double => 9.969209968386869e+36,
                _ => double.NaN,
            });
        }
        variable.FillValues = [.. fills];
    }

    private sealed class Reader(byte[] data, int position)
    {
        private int _position = position;

        public byte[] Data => data;
        public int Remaining => data.Length - _position;

        public byte[] Bytes(int count)
        {
            if (count < 0 || count > Remaining)
                throw new InvalidDataException("NetCDF: file is truncated.");
            var result = data.AsSpan(_position, count).ToArray();
            _position += count;
            return result;
        }

        public int I32()
        {
            if (4 > Remaining)
                throw new InvalidDataException("NetCDF: header is truncated.");
            var value = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(_position, 4));
            _position += 4;
            return value;
        }

        public uint U32()
        {
            if (4 > Remaining)
                throw new InvalidDataException("NetCDF: header is truncated.");
            var value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(_position, 4));
            _position += 4;
            return value;
        }

        public long I64()
        {
            if (8 > Remaining)
                throw new InvalidDataException("NetCDF: header is truncated.");
            var value = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(_position, 8));
            _position += 8;
            return value;
        }

        public string Name()
        {
            var length = I32();
            if (length <= 0 || length > Remaining)
                throw new InvalidDataException("NetCDF: invalid name in header.");
            var name = Encoding.UTF8.GetString(data, _position, length);
            _position += length;
            Align();
            return name;
        }

        public void Align()
        {
            var padding = (4 - (_position & 3)) & 3;
            if (padding > Remaining)
                throw new InvalidDataException("NetCDF: header padding is truncated.");
            _position += padding;
        }

        public double[] Numbers(NetCdfType type, int count)
        {
            var values = new double[count];
            var size = TypeSize(type);
            for (var i = 0; i < count; i++)
            {
                var span = data.AsSpan(_position + i * size, size);
                values[i] = type switch
                {
                    NetCdfType.Byte => (sbyte)span[0],
                    NetCdfType.Short => BinaryPrimitives.ReadInt16BigEndian(span),
                    NetCdfType.Int => BinaryPrimitives.ReadInt32BigEndian(span),
                    NetCdfType.Float => BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32BigEndian(span)),
                    NetCdfType.Double => BinaryPrimitives.ReadDoubleBigEndian(span),
                    _ => 0,
                };
            }
            _position += count * size;
            return values;
        }
    }
}
