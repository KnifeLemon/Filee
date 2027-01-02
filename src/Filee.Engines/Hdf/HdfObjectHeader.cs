// Parses HDF5 object headers (versions 1 and 2), including continuation chunks and the messages needed for
// datasets, groups, attributes, links, chunk indexes and filter pipelines.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Hdf;

internal sealed record HdfLink(string Name, long Address, int Type);

internal sealed record HdfLinkInfo(long FractalHeapAddress, long NameBTreeAddress, long? CreationOrderBTreeAddress);

internal sealed record HdfAttributeInfo(long FractalHeapAddress, long NameBTreeAddress, long? CreationOrderBTreeAddress);

internal sealed class HdfObjectHeader
{
    public List<HdfAttribute> Attributes { get; } = [];
    public List<HdfLink> Links { get; } = [];
    public long[]? Dataspace { get; private set; }
    public HdfDataType? DataType { get; private set; }
    public HdfLayout? Layout { get; private set; }
    public List<HdfFilter> Filters { get; } = [];
    public byte[]? FillValue { get; private set; }
    public int FillVersion { get; private set; } = 3;
    public long? SymbolTableBTree { get; private set; }
    public long? SymbolTableHeap { get; private set; }
    public HdfLinkInfo? LinkInfo { get; private set; }
    public HdfAttributeInfo? AttributeInfo { get; private set; }

    public static HdfObjectHeader Read(HdfFile file, long address)
    {
        var result = new HdfObjectHeader().Parse(file, address);
        return result;
    }

    private HdfObjectHeader Parse(HdfFile file, long address)
    {
        var prefix = file.Read(address, 16);
        var isV2 = Encoding.ASCII.GetString(prefix, 0, 4) == "OHDR";
        var orderWidth = 0;
        var chunks = new Queue<(long Address, byte[] Data)>();
        var seen = new HashSet<long>();
        if (isV2)
        {
            var version = prefix[4];
            if (version != 2)
                throw new InvalidDataException("HDF5: unsupported object header version.");
            var flags = prefix[5];
            var p = 6;
            if ((flags & 0x20) != 0)
                p += 16; // timestamps
            if ((flags & 0x10) != 0)
                p += 4; // attribute phase-change thresholds
            var width = 1 << (flags & 3);
            if (p + width > prefix.Length)
                throw new InvalidDataException("HDF5: truncated v2 object header.");
            var chunkSize = (int)file.ReadUInt(prefix, p, width);
            p += width;
            var head = file.Read(address, p + chunkSize);
            var messages = head.AsSpan(p, chunkSize);
            // HDF5 1.8 stores a 2-byte creation-order field in v2 message prefixes; 1.10+ and the
            // current format specification store 4 bytes. Pick the width that decodes the first chunk.
            var parse4 = MessagesParse(messages, true, 4, file);
            orderWidth = (flags & 0x04) != 0 && !parse4 ? 2 : 4;
            chunks.Enqueue((address, messages.ToArray()));
            seen.Add(address);
            ParseMessages(messages, true, orderWidth, file, chunks, seen);
        }
        else
        {
            if (prefix[0] != 1)
                throw new InvalidDataException("HDF5: unsupported object header version.");
            var chunkSize = checked((int)file.ReadUInt(prefix, 8, 4));
            if (chunkSize > HdfFile.MaxReadBytes)
                throw new InvalidDataException("HDF5: object header chunk too large.");
            var head = file.Read(address, 16 + chunkSize);
            chunks.Enqueue((address, head.AsSpan(16, chunkSize).ToArray()));
            seen.Add(address);
            ParseMessages(head.AsSpan(16, chunkSize), false, 0, file, chunks, seen);
        }
        var visited = 0;
        while (chunks.Count > 0)
        {
            if (++visited > 4096)
                throw new InvalidDataException("HDF5: too many object header continuation chunks.");
            var (contAddress, data) = chunks.Dequeue();
            ParseMessages(data, isV2, orderWidth, file, chunks, seen, contAddress);
        }
        return this;
    }

    private static bool MessagesParse(ReadOnlySpan<byte> data, bool v2, int orderWidth, HdfFile file)
    {
        var p = 0;
        while (p < data.Length)
        {
            if (p + (v2 ? 4 + orderWidth : 8) > data.Length)
                return false;
            int size;
            int prefix;
            if (v2)
            {
                size = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 1)..]);
                prefix = 4 + orderWidth;
            }
            else
            {
                size = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]);
                prefix = 8;
            }
            if (p + prefix + size > data.Length)
                return false;
            p += prefix + (v2 ? size : (size + 7) & ~7);
        }
        return p == data.Length;
    }

    private void ParseMessages(ReadOnlySpan<byte> data, bool v2, int orderWidth, HdfFile file,
        Queue<(long, byte[])> continuations, HashSet<long> seen, long continuationAddress = -1)
    {
        var p = 0;
        while (p < data.Length)
        {
            if (v2)
            {
                if (p + 4 + orderWidth > data.Length)
                    break;
                var type = data[p];
                var size = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 1)..]);
                var flags = data[p + 3];
                p += 4 + orderWidth;
                if (type == 0 && size == 0)
                    break;
                if ((flags & 2) != 0)
                    throw new InvalidDataException("HDF5: shared header messages are not supported.");
                if (p + size > data.Length)
                    throw new InvalidDataException("HDF5: truncated object header message.");
                HandleMessage(type, data.Slice(p, size), file, continuations, seen, continuationAddress, v2);
                p += size;
            }
            else
            {
                if (p + 8 > data.Length)
                    break;
                var type = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
                var size = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]);
                var flags = data[p + 4];
                p += 8;
                if (type == 0 && size == 0)
                    break;
                if ((flags & 2) != 0)
                    throw new InvalidDataException("HDF5: shared header messages are not supported.");
                if (p + size > data.Length)
                    throw new InvalidDataException("HDF5: truncated object header message.");
                HandleMessage(type, data.Slice(p, size), file, continuations, seen, continuationAddress, v2);
                p += (size + 7) & ~7;
            }
        }
    }

    private void HandleMessage(int type, ReadOnlySpan<byte> payload, HdfFile file,
        Queue<(long, byte[])> continuations, HashSet<long> seen, long continuationAddress, bool v2)
    {
        switch (type)
        {
            case HdfMessages.Nil:
                break;
            case HdfMessages.Dataspace:
                Dataspace = HdfMessages.ReadDataspace(payload, file);
                break;
            case HdfMessages.Datatype:
                DataType = HdfMessages.ReadDataType(payload, file);
                break;
            case HdfMessages.FillValueOld:
                FillValue = HdfMessages.ReadFillValue(payload, 0);
                FillVersion = 0;
                break;
            case HdfMessages.FillValue:
                FillVersion = payload.Length > 0 ? payload[0] : 3;
                FillValue = HdfMessages.ReadFillValue(payload, FillVersion);
                break;
            case HdfMessages.DataLayout:
                Layout = HdfMessages.ReadLayout(payload, file);
                break;
            case HdfMessages.FilterPipeline:
                var parsedFilters = HdfMessages.ReadFilters(payload);
                if (Filters.Count == 0)
                    Filters.AddRange(parsedFilters);
                break;
            case HdfMessages.Attribute:
                if (Attributes.Count >= HdfFile.MaxAttributes)
                    throw new InvalidDataException("HDF5: too many attributes.");
                Attributes.Add(HdfMessages.ReadAttribute(payload, file));
                break;
            case HdfMessages.Link:
                AddLink(payload, file);
                break;
            case HdfMessages.SymbolTable:
                if (payload.Length >= 2 * file.OffsetSize)
                {
                    SymbolTableBTree = file.ReadAddress(payload, 0);
                    SymbolTableHeap = file.ReadAddress(payload, file.OffsetSize);
                }
                break;
            case HdfMessages.LinkInfo:
                if (payload.Length >= 2 + 2 * file.OffsetSize)
                {
                    var flags = payload[1];
                    var p = 2 + ((flags & 1) != 0 ? 8 : 0);
                    var fheap = file.ReadAddress(payload, p);
                    p += file.OffsetSize;
                    var nameBt = file.ReadAddress(payload, p);
                    p += file.OffsetSize;
                    long? corderBt = (flags & 2) != 0 && p + file.OffsetSize <= payload.Length
                        ? file.ReadAddress(payload, p) : null;
                    LinkInfo = new HdfLinkInfo(fheap, nameBt, corderBt);
                }
                break;
            case HdfMessages.AttributeInfo:
                if (payload.Length >= 2 + 2 * file.OffsetSize)
                {
                    var flags = payload[1];
                    var addressBytes = (2 + ((flags & 2) != 0 ? 1 : 0)) * file.OffsetSize;
                    // HDF5 1.8 encodes max_corder as 2 bytes; later versions use 8 bytes.
                    var corderBytes = payload.Length == 2 + 2 + addressBytes ? 2 : 8;
                    var p = 2 + ((flags & 1) != 0 ? corderBytes : 0);
                    var fheap = file.ReadAddress(payload, p);
                    p += file.OffsetSize;
                    var nameBt = file.ReadAddress(payload, p);
                    p += file.OffsetSize;
                    long? corderBt = (flags & 2) != 0 && p + file.OffsetSize <= payload.Length
                        ? file.ReadAddress(payload, p) : null;
                    AttributeInfo = new HdfAttributeInfo(fheap, nameBt, corderBt);
                }
                break;
            case HdfMessages.Continuation:
                {
                    var address = file.ReadAddress(payload, 0);
                    if (file.IsUndefined(address) || !seen.Add(address))
                        break;
                    if (v2)
                    {
                        if (continuationAddress >= 0 || payload.Length < file.OffsetSize + file.LengthSize)
                            throw new InvalidDataException("HDF5: invalid continuation message.");
                        var size = file.ReadLength(payload, file.OffsetSize);
                        if (size < 6 || size > HdfFile.MaxReadBytes)
                            throw new InvalidDataException("HDF5: continuation chunk size out of range.");
                        var chunk = file.Read(address, (int)size);
                        if (Encoding.ASCII.GetString(chunk, 0, 4) != "OCHK")
                            throw new InvalidDataException("HDF5: invalid continuation chunk signature.");
                        // HDF5 1.8 writes messages straight after the 'OCHK' magic; format 4.0 adds flags and
                        // a chunk-size field before the messages. Both end with a 4-byte checksum.
                        // HDF5 1.8: messages start immediately after the 'OCHK' magic. Format 4.0: flags + chunk size.
                        var firstSize = chunk.Length >= 7 ? BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(5)) : 0;
                        var prefix = chunk[4] <= 0x18 && firstSize > 0 && firstSize <= chunk.Length - 8
                            ? 4 : 5 + (1 << (chunk[4] & 3));
                        if (prefix + 4 > chunk.Length)
                            throw new InvalidDataException("HDF5: truncated continuation chunk.");
                        continuations.Enqueue((address, chunk.AsSpan(prefix, chunk.Length - prefix - 4).ToArray()));
                    }
                    else
                    {
                        var size = file.ReadLength(payload, file.OffsetSize);
                        if (size < 0 || size > HdfFile.MaxReadBytes)
                            throw new InvalidDataException("HDF5: continuation chunk size out of range.");
                        continuations.Enqueue((address, file.Read(address, (int)size)));
                    }
                    break;
                }
        }
    }

    private void AddLink(ReadOnlySpan<byte> payload, HdfFile file)
    {
        if (payload.Length < 4)
            throw new InvalidDataException("HDF5: truncated link message.");
        var version = payload[0];
        if (version != 1)
            throw new InvalidDataException("HDF5: unsupported link message version.");
        var flags = payload[1];
        var width = 1 << (flags & 3);
        var p = 2;
        var linkType = (flags & 8) != 0 ? payload[p++] : 0; // 0 = hard, 1 = soft, 64 = external
        if ((flags & 4) != 0)
            p += 8; // creation order
        if ((flags & 16) != 0)
            p += 1; // character set
        if (p + width > payload.Length)
            throw new InvalidDataException("HDF5: truncated link name length.");
        var nameLength = (int)file.ReadUInt(payload, p, width);
        p += width;
        if (p + nameLength > payload.Length)
            throw new InvalidDataException("HDF5: truncated link name.");
        var name = Encoding.UTF8.GetString(payload.Slice(p, nameLength));
        p += nameLength;
        if (linkType == 0 && p + file.OffsetSize <= payload.Length)
            Links.Add(new HdfLink(name, file.ReadAddress(payload, p), linkType));
    }
}
