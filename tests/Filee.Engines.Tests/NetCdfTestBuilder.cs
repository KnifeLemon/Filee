// Builds tiny deterministic NetCDF-3 CDF-1/CDF-2 files in code for the reader tests; no sample files are shipped.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Tests;

internal sealed record NcAttr(string Name, int Type, string? Text = null, double[]? Numbers = null);

internal sealed record NcVar(string Name, int Type, int[] Dims, NcAttr[] Attrs, Array Values);

internal static class NetCdfTestBuilder
{
    public const int Byte = 1;
    public const int Char = 2;
    public const int Short = 3;
    public const int Int = 4;
    public const int Float = 5;
    public const int Double = 6;

    public static NcAttr Text(string name, string value) => new(name, Char, Text: value);
    public static NcAttr FloatAttr(string name, params double[] values) => new(name, Float, Numbers: values);
    public static NcAttr DoubleAttr(string name, params double[] values) => new(name, Double, Numbers: values);
    public static NcAttr IntAttr(string name, params double[] values) => new(name, Int, Numbers: values);
    public static NcAttr ShortAttr(string name, params double[] values) => new(name, Short, Numbers: values);

    public static byte[] Build(int version, (string Name, int Length)[] dims, uint numRecords,
        NcAttr[] globals, NcVar[] variables)
    {
        var header = new MemoryStream();
        void I(int value) => WriteInt(header, value);
        void U(uint value) => WriteUInt(header, value);
        header.Write(Encoding.ASCII.GetBytes("CDF"));
        header.WriteByte((byte)version);
        U(numRecords);
        I(10);
        I(dims.Length);
        foreach (var dim in dims)
        {
            Name(header, dim.Name);
            I(dim.Length);
        }
        Attributes(header, globals);
        I(11);
        I(variables.Length);
        var beginOffsets = new long[variables.Length];
        for (var i = 0; i < variables.Length; i++)
        {
            var variable = variables[i];
            Name(header, variable.Name);
            I(variable.Dims.Length);
            foreach (var dim in variable.Dims)
                I(dim);
            Attributes(header, variable.Attrs);
            I(variable.Type);
            var vsize = VariablePaddedSize(variable, dims, numRecords);
            U((uint)vsize);
            beginOffsets[i] = header.Position;
            if (version == 2)
                WriteLong(header, 0);
            else
                U(0);
        }
        while (header.Length % 4 != 0)
            header.WriteByte(0);
        var headerBytes = header.ToArray();
        var unlimited = Array.FindIndex(dims, d => d.Length == 0);
        var isRecord = variables.Select(v => unlimited >= 0 && v.Dims.Length > 0 && v.Dims[0] == unlimited).ToArray();
        var paddedSizes = variables.Select(v => VariablePaddedSize(v, dims, numRecords)).ToArray();
        var begins = new long[variables.Length];
        long offset = headerBytes.Length;
        for (var i = 0; i < variables.Length; i++)
        {
            if (isRecord[i])
                continue;
            begins[i] = offset;
            offset += paddedSizes[i];
        }
        var recordSize = 0L;
        var recordSlots = new long[variables.Length];
        for (var i = 0; i < variables.Length; i++)
        {
            if (!isRecord[i])
                continue;
            recordSlots[i] = recordSize;
            recordSize += paddedSizes[i];
        }
        for (var i = 0; i < variables.Length; i++)
            if (isRecord[i])
                begins[i] = offset + recordSlots[i];
        var dataStart = offset;
        var totalLength = dataStart + recordSize * numRecords;
        if (totalLength > int.MaxValue)
            throw new InvalidOperationException("test fixture too large");
        var result = new byte[totalLength];
        Buffer.BlockCopy(headerBytes, 0, result, 0, headerBytes.Length);
        for (var i = 0; i < variables.Length; i++)
        {
            var span = result.AsSpan((int)beginOffsets[i], version == 2 ? 8 : 4);
            if (version == 2)
                BinaryPrimitives.WriteInt64BigEndian(span, begins[i]);
            else
                BinaryPrimitives.WriteUInt32BigEndian(span, (uint)begins[i]);
        }
        for (var i = 0; i < variables.Length; i++)
        {
            var variable = variables[i];
            if (isRecord[i])
            {
                var perRecord = PerRecordElements(variable, dims, numRecords);
                for (var r = 0; r < numRecords; r++)
                {
                    var bytes = Serialize(variable.Type, variable.Values, checked((int)(r * perRecord)), (int)perRecord);
                    var position = checked((int)(dataStart + r * recordSize + recordSlots[i]));
                    Buffer.BlockCopy(bytes, 0, result, position, bytes.Length);
                }
            }
            else
            {
                var bytes = Serialize(variable.Type, variable.Values, 0, variable.Values.Length);
                Buffer.BlockCopy(bytes, 0, result, (int)begins[i], bytes.Length);
            }
        }
        return result;
    }

    private static long PerRecordElements(NcVar variable, (string Name, int Length)[] dims, uint numRecords)
    {
        long count = 1;
        for (var d = 1; d < variable.Dims.Length; d++)
            count *= dims[variable.Dims[d]].Length;
        return count;
    }

    private static long VariablePaddedSize(NcVar variable, (string Name, int Length)[] dims, uint numRecords)
    {
        var unlimited = Array.FindIndex(dims, d => d.Length == 0);
        var record = unlimited >= 0 && variable.Dims.Length > 0 && variable.Dims[0] == unlimited;
        long count = 1;
        for (var d = record ? 1 : 0; d < variable.Dims.Length; d++)
            count *= dims[variable.Dims[d]].Length;
        var bytes = count * TypeSize(variable.Type);
        return (bytes + 3) & ~3L;
    }

    private static byte[] Serialize(int type, Array values, int offset, int count)
    {
        var size = TypeSize(type);
        var padded = (count * size + 3) & ~3;
        var bytes = new byte[padded];
        for (var i = 0; i < count; i++)
        {
            var target = bytes.AsSpan(i * size, size);
            var index = offset + i;
            switch (type)
            {
                case Byte:
                    target[0] = unchecked((byte)Convert.ToSByte(values.GetValue(index)!));
                    break;
                case Char:
                    target[0] = Convert.ToByte(values.GetValue(index)!);
                    break;
                case Short:
                    BinaryPrimitives.WriteInt16BigEndian(target, Convert.ToInt16(values.GetValue(index)!));
                    break;
                case Int:
                    BinaryPrimitives.WriteInt32BigEndian(target, Convert.ToInt32(values.GetValue(index)!));
                    break;
                case Float:
                    BinaryPrimitives.WriteUInt32BigEndian(target, BitConverter.SingleToUInt32Bits(Convert.ToSingle(values.GetValue(index)!)));
                    break;
                case Double:
                    BinaryPrimitives.WriteUInt64BigEndian(target, BitConverter.DoubleToUInt64Bits(Convert.ToDouble(values.GetValue(index)!)));
                    break;
            }
        }
        return bytes;
    }

    private static int TypeSize(int type) => type switch
    {
        Byte or Char => 1,
        Short => 2,
        Int or Float => 4,
        Double => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static void Name(Stream stream, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        WriteInt(stream, bytes.Length);
        stream.Write(bytes);
        while (stream.Length % 4 != 0)
            stream.WriteByte(0);
    }

    private static void Attributes(Stream stream, NcAttr[] attributes)
    {
        WriteInt(stream, 12);
        WriteInt(stream, attributes.Length);
        foreach (var attribute in attributes)
        {
            Name(stream, attribute.Name);
            WriteInt(stream, attribute.Type);
            if (attribute.Type == Char)
            {
                var bytes = Encoding.UTF8.GetBytes(attribute.Text ?? "");
                WriteInt(stream, bytes.Length);
                stream.Write(bytes);
                while (stream.Length % 4 != 0)
                    stream.WriteByte(0);
            }
            else
            {
                var numbers = attribute.Numbers ?? [];
                WriteInt(stream, numbers.Length);
                var bytes = new byte[numbers.Length * TypeSize(attribute.Type)];
                for (var i = 0; i < numbers.Length; i++)
                {
                    var value = numbers[i];
                    var span = bytes.AsSpan(i * TypeSize(attribute.Type), TypeSize(attribute.Type));
                    if (attribute.Type == Byte)
                        span[0] = unchecked((byte)(sbyte)value);
                    else if (attribute.Type == Short)
                        BinaryPrimitives.WriteInt16BigEndian(span, (short)value);
                    else if (attribute.Type == Int)
                        BinaryPrimitives.WriteInt32BigEndian(span, (int)value);
                    else if (attribute.Type == Float)
                        BinaryPrimitives.WriteUInt32BigEndian(span, BitConverter.SingleToUInt32Bits((float)value));
                    else if (attribute.Type == Double)
                        BinaryPrimitives.WriteUInt64BigEndian(span, BitConverter.DoubleToUInt64Bits(value));
                }
                stream.Write(bytes);
                while (stream.Length % 4 != 0)
                    stream.WriteByte(0);
            }
        }
    }

    private static void WriteInt(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteUInt(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteLong(Stream stream, long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        stream.Write(bytes);
    }
}
