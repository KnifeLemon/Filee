// Decodes raw HDF5 element bytes into typed arrays (integers, IEEE floats, fixed and variable-length strings).

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Hdf;

internal sealed class HdfValues
{
    public HdfValues(HdfElementKind kind, long[] shape, long count)
    {
        Kind = kind;
        Shape = shape;
        Count = count;
    }

    public HdfElementKind Kind { get; }
    public long[] Shape { get; }
    public long Count { get; }
    public double[]? Doubles { get; init; }
    public long[]? Signed { get; init; }
    public ulong[]? Unsigned { get; init; }
    public string[]? Strings { get; init; }

    public double[] AsDoubles()
    {
        if (Doubles is not null)
            return Doubles;
        if (Signed is not null)
            return Array.ConvertAll(Signed, v => (double)v);
        if (Unsigned is not null)
            return Array.ConvertAll(Unsigned, v => (double)v);
        return [];
    }
}

internal static class HdfValueDecoder
{
    public static HdfValues Decode(ReadOnlySpan<byte> raw, int elementOffset, int count, long[] shape,
        HdfDataType type, HdfFile file)
    {
        if (count < 0 || count > HdfFile.MaxElementBytes / Math.Max(1, type.ElementSize))
            throw new InvalidDataException("HDF5: element count exceeds safe limit.");
        var stride = type.ElementSize;
        if (elementOffset < 0 || (long)elementOffset + (long)count * stride > raw.Length)
            throw new InvalidDataException("HDF5: element data out of bounds.");
        var slice = raw.Slice(elementOffset, count * stride);
        if (type.IsString)
        {
            var strings = new string[count];
            for (var i = 0; i < count; i++)
            {
                var element = slice.Slice(i * stride, stride);
                strings[i] = type.Kind == HdfElementKind.FixedString
                    ? CleanString(element)
                    : ReadVlenString(element, file);
            }
            return new HdfValues(type.Kind, shape, count) { Strings = strings };
        }
        if (!type.IsNumeric)
            return new HdfValues(HdfElementKind.Unsupported, shape, count);
        if (type.IsFloat)
        {
            var doubles = new double[count];
            for (var i = 0; i < count; i++)
                doubles[i] = ElementToDouble(slice, i * stride, type);
            return new HdfValues(type.Kind, shape, count) { Doubles = doubles };
        }
        if (type.Kind == HdfElementKind.UInt64)
        {
            var unsigned = new ulong[count];
            for (var i = 0; i < count; i++)
                unsigned[i] = ElementToUInt64(slice, i * stride, type);
            return new HdfValues(type.Kind, shape, count) { Unsigned = unsigned };
        }
        var signed = new long[count];
        for (var i = 0; i < count; i++)
            signed[i] = ElementToInt64(slice, i * stride, type);
        return new HdfValues(type.Kind, shape, count) { Signed = signed };
    }

    public static double ElementToDouble(ReadOnlySpan<byte> raw, int offset, HdfDataType type)
    {
        var span = ReversedIfNeeded(raw.Slice(offset, type.ElementSize), type.BigEndian);
        return type.Kind switch
        {
            HdfElementKind.Float32 => BinaryPrimitives.ReadSingleLittleEndian(span),
            HdfElementKind.Float64 => BinaryPrimitives.ReadDoubleLittleEndian(span),
            HdfElementKind.Int8 => (sbyte)span[0],
            HdfElementKind.UInt8 => span[0],
            HdfElementKind.Int16 => BinaryPrimitives.ReadInt16LittleEndian(span),
            HdfElementKind.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(span),
            HdfElementKind.Int32 => BinaryPrimitives.ReadInt32LittleEndian(span),
            HdfElementKind.UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(span),
            HdfElementKind.Int64 => BinaryPrimitives.ReadInt64LittleEndian(span),
            HdfElementKind.UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(span),
            _ => double.NaN,
        };
    }

    public static long ElementToInt64(ReadOnlySpan<byte> raw, int offset, HdfDataType type)
    {
        var span = ReversedIfNeeded(raw.Slice(offset, type.ElementSize), type.BigEndian);
        return type.Kind switch
        {
            HdfElementKind.Int8 => (sbyte)span[0],
            HdfElementKind.UInt8 => span[0],
            HdfElementKind.Int16 => BinaryPrimitives.ReadInt16LittleEndian(span),
            HdfElementKind.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(span),
            HdfElementKind.Int32 => BinaryPrimitives.ReadInt32LittleEndian(span),
            HdfElementKind.UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(span),
            HdfElementKind.Int64 => BinaryPrimitives.ReadInt64LittleEndian(span),
            _ => 0,
        };
    }

    public static ulong ElementToUInt64(ReadOnlySpan<byte> raw, int offset, HdfDataType type) =>
        BinaryPrimitives.ReadUInt64LittleEndian(ReversedIfNeeded(raw.Slice(offset, type.ElementSize), type.BigEndian));

    public static string DecodeAttributeString(HdfAttribute attribute, HdfFile file)
    {
        if (attribute.Type.IsString)
        {
            var values = Decode(attribute.Data, 0, checked((int)attribute.ElementCount), attribute.Dimensions,
                attribute.Type, file);
            return values.Strings is { Length: > 0 } s ? string.Join(", ", s).Trim() : "";
        }
        if (attribute.Type.IsNumeric && attribute.ElementCount <= 64)
        {
            var values = Decode(attribute.Data, 0, checked((int)attribute.ElementCount), attribute.Dimensions,
                attribute.Type, file);
            return string.Join(", ", values.AsDoubles().Select(v => v.ToString("G", System.Globalization.CultureInfo.InvariantCulture)));
        }
        return "";
    }

    private static string CleanString(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]).TrimEnd(' ');
    }

    private static string ReadVlenString(ReadOnlySpan<byte> element, HdfFile file)
    {
        if (element.Length < 4 + file.OffsetSize)
            return "";
        var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(element[..4]));
        var address = file.ReadAddress(element, 4);
        return length == 0 ? "" : HdfGlobalHeap.ReadString(file, address, length);
    }

    private static ReadOnlySpan<byte> ReversedIfNeeded(ReadOnlySpan<byte> span, bool bigEndian)
    {
        if (!bigEndian || span.Length <= 1)
            return span;
        var copy = span.ToArray();
        Array.Reverse(copy);
        return copy;
    }
}
