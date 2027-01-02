// Reads an HDF5 global heap collection (signature 'GCOL') to resolve variable-length strings and references.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Hdf;

internal static class HdfGlobalHeap
{
    public static string ReadString(HdfFile file, long address, int length) =>
        Encoding.UTF8.GetString(ReadObject(file, address, length)).TrimEnd('\0');

    public static byte[] ReadObject(HdfFile file, long address, int length)
    {
        if (length <= 0)
            return [];
        if (length > 1024 * 1024 || file.IsUndefined(address))
            throw new InvalidDataException("HDF5: invalid variable-length object.");
        var prefix = file.Read(address, 7 + file.LengthSize);
        if (Encoding.ASCII.GetString(prefix, 0, 4) != "GCOL")
            throw new InvalidDataException("HDF5: invalid global heap collection.");
        var collectionSize = file.ReadLength(prefix, 7);
        if (collectionSize < prefix.Length || collectionSize > HdfFile.MaxReadBytes)
            throw new InvalidDataException("HDF5: global heap size out of range.");
        var heap = file.Read(address, (int)collectionSize);
        var p = 7 + file.LengthSize;
        while (p + 8 + file.LengthSize <= heap.Length)
        {
            var index = BinaryPrimitives.ReadUInt16LittleEndian(heap.AsSpan(p));
            p += 8; // index + reference count + reserved
            var objectSize = file.ReadLength(heap, p);
            p += file.LengthSize;
            if (objectSize > heap.Length - p)
                break;
            if (index != 0 && objectSize >= length)
                return heap.AsSpan(p, length).ToArray();
            p += (int)Math.Max(8, (objectSize + 7) & ~7L);
        }
        throw new InvalidDataException("HDF5: global heap object not found.");
    }
}
