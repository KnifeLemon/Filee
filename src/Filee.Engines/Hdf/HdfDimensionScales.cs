// Decodes NetCDF-4 DIMENSION_LIST attributes (variable-length arrays of HDF5 object references) into object
// header addresses, so HDF5 datasets map to their named dimension scales in the NetCDF-3 output.

using System.Buffers.Binary;

namespace Filee.Engines.Hdf;

internal static class HdfDimensionScales
{
    public static List<long[]>? ReadDimensionList(HdfAttribute attribute, HdfFile file)
    {
        if (attribute.Type.Class != 9 || attribute.Type.BaseType?.Class != 7)
            return null;
        var count = attribute.ElementCount;
        if (count is <= 0 or > HdfFile.MaxRank)
            return null;
        var stride = attribute.Type.ElementSize;
        if (stride < 4 + file.OffsetSize || stride > 64 || attribute.Data.Length < count * stride)
            return null;
        var result = new List<long[]>();
        for (var i = 0; i < count; i++)
        {
            var offset = i * stride;
            var length = BinaryPrimitives.ReadUInt32LittleEndian(attribute.Data.AsSpan(offset));
            if (length == 0)
            {
                result.Add([]);
                continue;
            }
            if (length > 1024)
                return null;
            var heapAddress = file.ReadAddress(attribute.Data, offset + 4);
            var bytes = HdfGlobalHeap.ReadObject(file, heapAddress, checked((int)(length * file.OffsetSize)));
            var refs = new long[length];
            for (var j = 0; j < length; j++)
                refs[j] = file.ReadAddress(bytes, j * file.OffsetSize);
            result.Add(refs);
        }
        return result;
    }
}
