// High-level HDF5 reader: walks groups, resolves NetCDF-4 dimension scales and decodes dataset values.

namespace Filee.Engines.Hdf;

internal sealed record HdfDecodedAttribute(
    string Name,
    HdfDataType Type,
    long[] Dimensions,
    string Text,
    HdfValues? Values,
    List<long[]>? References = null);

internal sealed class HdfDataset
{
    public HdfDataset(string path, HdfDataType type, long[] dimensions, List<HdfDecodedAttribute> attributes)
    {
        Path = path;
        Type = type;
        Dimensions = dimensions;
        Attributes = attributes;
    }

    public string Path { get; }
    public HdfDataType Type { get; }
    public long[] Dimensions { get; }
    public List<HdfDecodedAttribute> Attributes { get; }
    public HdfValues? Values { get; set; }
    public byte[]? FillValue { get; set; }
    public bool FillDefined { get; set; }
    public string? SkipReason { get; set; }
    public long ElementCount => Dimensions.Length == 0 ? 1 : Dimensions.Aggregate(1L, (a, b) => checked(a * b));

    public string AttributeText(string name) =>
        Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Text ?? "";

    public List<long[]>? DimensionScaleAddresses =>
        Attributes.FirstOrDefault(a => a.Name == "DIMENSION_LIST")?.References;
}

internal sealed class HdfDocument
{
    public List<HdfDecodedAttribute> RootAttributes { get; } = [];
    public List<HdfDataset> Datasets { get; } = [];
    public List<string> Groups { get; } = [];
    public List<string> Skipped { get; } = [];
    public Dictionary<long, string> AddressToPath { get; } = [];
}

internal static class HdfReader
{
    public static HdfDocument Read(string path, CancellationToken cancellationToken)
    {
        using var file = new HdfFile(path);
        var document = new HdfDocument();
        var visited = new HashSet<long>();
        Visit(file, file.RootAddress, "/", 0, document, visited, cancellationToken);
        return document;
    }

    private static void Visit(HdfFile file, long address, string prefix, int depth, HdfDocument document,
        HashSet<long> visited, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (depth > 32 || !visited.Add(address) || visited.Count > HdfFile.MaxObjects)
            throw new InvalidDataException("HDF5: object graph too deep or too large.");
        document.AddressToPath[address] = prefix;
        var header = HdfObjectHeader.Read(file, address);
        var attributes = CollectAttributes(file, header);
        if (prefix == "/")
            document.RootAttributes.AddRange(attributes);
        if (header.SymbolTableBTree is not null || header.LinkInfo is not null || header.Links.Count > 0)
        {
            if (prefix != "/")
                document.Groups.Add(prefix.TrimEnd('/'));
            foreach (var link in HdfGroups.Read(file, header))
            {
                if (link.Type != 0 || file.IsUndefined(link.Address))
                    continue;
                var name = link.Name.Replace('/', '_');
                if (name.Length == 0 || name is "." or "..")
                    continue;
                Visit(file, link.Address, prefix == "/" ? "/" + name : prefix + "/" + name,
                    depth + 1, document, visited, cancellationToken);
            }
            return;
        }
        if (header.Dataspace is not { } dimensions || header.DataType is not { } type || header.Layout is not { } layout)
            return;
        var dataset = new HdfDataset(prefix, type, dimensions, attributes)
        {
            FillValue = header.FillValue,
            FillDefined = header.FillValue is not null,
        };
        try
        {
            dataset.Values = ReadValues(file, dataset, layout, header.Filters, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            dataset.SkipReason = ex.Message;
            document.Skipped.Add($"{prefix}: {ex.Message}");
        }
        document.Datasets.Add(dataset);
    }

    private static List<HdfDecodedAttribute> CollectAttributes(HdfFile file, HdfObjectHeader header)
    {
        var raw = new List<HdfAttribute>(header.Attributes);
        if (header.AttributeInfo is { } dense && !file.IsUndefined(dense.NameBTreeAddress))
            raw.AddRange(HdfDense.ReadAttributes(file, dense));
        var decoded = new List<HdfDecodedAttribute>(raw.Count);
        foreach (var attribute in raw)
        {
            var text = HdfValueDecoder.DecodeAttributeString(attribute, file);
            HdfValues? values = null;
            if (attribute.Type.IsNumeric && attribute.ElementCount > 0 && attribute.ElementCount <= HdfFile.MaxElementBytes)
                values = HdfValueDecoder.Decode(attribute.Data, 0, checked((int)attribute.ElementCount),
                    attribute.Dimensions, attribute.Type, file);
            var references = attribute.Name == "DIMENSION_LIST"
                ? HdfDimensionScales.ReadDimensionList(attribute, file) : null;
            decoded.Add(new HdfDecodedAttribute(attribute.Name, attribute.Type, attribute.Dimensions,
                text, values, references));
        }
        return decoded;
    }

    private static HdfValues? ReadValues(HdfFile file, HdfDataset dataset, HdfLayout layout,
        List<HdfFilter> filters, CancellationToken cancellationToken)
    {
        if (!dataset.Type.IsNumeric && !dataset.Type.IsString)
            return null;
        var count = dataset.ElementCount;
        var size = checked(count * dataset.Type.ElementSize);
        if (count > HdfFile.MaxElementBytes || size > HdfFile.MaxElementBytes)
            throw new InvalidDataException("HDF5: dataset too large.");
        byte[] raw;
        switch (layout.Kind)
        {
            case HdfLayoutKind.Compact:
                raw = layout.CompactData ?? [];
                break;
            case HdfLayoutKind.Contiguous:
                var contiguousSize = layout.ContiguousSize > 0 ? layout.ContiguousSize : size;
                if (contiguousSize > HdfFile.MaxElementBytes)
                    throw new InvalidDataException("HDF5: contiguous dataset too large.");
                // An undefined data address means all elements hold the fill value (usually zero).
                raw = file.IsUndefined(layout.ContiguousAddress)
                    ? FillBuffer(checked((int)contiguousSize), dataset.Type.ElementSize, dataset.FillValue)
                    : file.Read(layout.ContiguousAddress, checked((int)contiguousSize));
                break;
            case HdfLayoutKind.Chunked:
                raw = ReadChunked(file, dataset, layout, filters, size, cancellationToken);
                break;
            default:
                throw new InvalidDataException("HDF5: unsupported or external data layout.");
        }
        return HdfValueDecoder.Decode(raw, 0, checked((int)count), dataset.Dimensions, dataset.Type, file);
    }

    private static byte[] FillBuffer(int size, int elementSize, byte[]? fill)
    {
        var buffer = new byte[size];
        if (fill is { Length: > 0 } && fill.Length == elementSize)
            for (var i = 0; i < size; i += elementSize)
                Array.Copy(fill, 0, buffer, i, elementSize);
        return buffer;
    }

    private static byte[] ReadChunked(HdfFile file, HdfDataset dataset, HdfLayout layout,
        List<HdfFilter> filters, long totalSize, CancellationToken cancellationToken)
    {
        var elementSize = dataset.Type.ElementSize;
        var fill = dataset.FillValue;
        var output = new byte[checked((int)totalSize)];
        if (fill is { Length: > 0 } && fill.Length == elementSize)
            for (var i = 0; i < output.Length; i += elementSize)
                Array.Copy(fill, 0, output, i, elementSize);
        var chunks = HdfChunks.Read(file, layout, dataset.Dimensions, elementSize, cancellationToken);
        foreach (var chunk in chunks)
            Console.Error.WriteLine($"  CHUNK {dataset.Path} addr=0x{chunk.Address:x} stored={chunk.StoredSize} unfiltered={chunk.UnfilteredSize} mask={chunk.FilterMask} scaled=[{string.Join(',', chunk.ScaledOffsets)}]");
        var chunkDims = layout.ChunkDimensions ?? throw new InvalidDataException("HDF5: missing chunk dimensions.");
        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (chunk.ScaledOffsets.Length != dataset.Dimensions.Length)
                throw new InvalidDataException("HDF5: chunk coordinates do not match dataset rank.");
            var origin = new long[dataset.Dimensions.Length];
            var copyDims = new long[dataset.Dimensions.Length];
            for (var d = 0; d < origin.Length; d++)
            {
                origin[d] = chunk.ScaledOffsets[d] * chunkDims[d];
                copyDims[d] = Math.Min(chunkDims[d], dataset.Dimensions[d] - origin[d]);
                if (copyDims[d] <= 0)
                    goto nextChunk;
            }
            var bytes = HdfChunks.DecodeChunk(file, chunk, filters, elementSize);
            if (bytes.Length < chunk.UnfilteredSize)
                throw new InvalidDataException("HDF5: decoded chunk shorter than expected.");
            CopyChunkRegion(bytes, output, dataset.Dimensions, chunkDims, origin, copyDims, elementSize);
        nextChunk:;
        }
        return output;
    }

    private static void CopyChunkRegion(byte[] chunk, byte[] output, long[] dims, int[] chunkDims,
        long[] origin, long[] copyDims, int elementSize)
    {
        var count = copyDims.Aggregate(1L, (a, b) => a * b);
        var position = new long[dims.Length];
        for (var i = 0; i < count; i++)
        {
            long outputOffset = 0;
            long chunkOffset = 0;
            for (var d = 0; d < dims.Length; d++)
            {
                outputOffset = outputOffset * dims[d] + origin[d] + position[d];
                chunkOffset = chunkOffset * chunkDims[d] + position[d];
            }
            Array.Copy(chunk, chunkOffset * elementSize, output, outputOffset * elementSize, elementSize);
            for (var d = dims.Length - 1; d >= 0; d--)
            {
                position[d]++;
                if (position[d] < copyDims[d])
                    break;
                position[d] = 0;
            }
        }
    }
}
