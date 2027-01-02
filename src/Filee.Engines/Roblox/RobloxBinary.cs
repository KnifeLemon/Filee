// Roblox binary model format version 0 (.rbxl places, .rbxm models): 32-byte header, framed chunks (some compressed
// with raw LZ4 blocks or Zstandard frames), INST/PROP/PRNT chunks and the END marker. Only the Name and Script Source
// properties are read; other properties are skipped without decoding their values.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using SharpCompress.Compressors.ZStandard;

namespace Filee.Engines.Roblox;

/// <summary>Reads a binary Roblox place or model into its instance tree.</summary>
internal static class RobloxBinary
{
    private static ReadOnlySpan<byte> Magic => "<roblox!"u8;
    private static ReadOnlySpan<byte> Signature => [0x89, 0xFF, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> EndMagic => "</roblox>"u8;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private sealed record ClassInfo(string Name, int[] Instances);

    /// <summary>True when <paramref name="head"/> starts with the binary header magic.</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> head) => head.StartsWith(Magic);

    /// <summary>Decodes a raw LZ4 block (used by the chunk reader and tests).</summary>
    internal static byte[] DecompressLz4(byte[] source, int expected) => Reader.DecompressLz4(source, expected);

    public static RobloxDocument Read(string path, RobloxLimits limits, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > limits.MaxFileSizeBytes)
            throw RobloxErrors.TooLarge($"{length / (1024 * 1024)} MB");
        if (length < 32)
            throw RobloxErrors.Invalid("header");
        var header = new byte[32];
        ReadExactly(stream, header);
        if (!header.AsSpan(0, 8).SequenceEqual(Magic) || !header.AsSpan(8, 6).SequenceEqual(Signature))
            throw RobloxErrors.Invalid("header");
        if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(14, 2)) != 0)
            throw RobloxErrors.Invalid("version");
        var classCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16, 4));
        var instanceCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20, 4));
        if (classCount < 0 || instanceCount < 0)
            throw RobloxErrors.Invalid("header counts");
        if (classCount > limits.MaxClasses || instanceCount > limits.MaxInstances)
            throw RobloxErrors.TooLarge("header counts");

        var reader = new Reader(limits, classCount, instanceCount, cancellationToken);
        return reader.Read(stream, length);
    }

    private sealed class Reader(RobloxLimits limits, int headerClasses, int headerInstances, CancellationToken cancellationToken)
    {
        private readonly RobloxDocument _document = new();
        private readonly Dictionary<uint, ClassInfo> _classes = [];
        private readonly Dictionary<int, int> _byReferent = [];
        private readonly UTF8Encoding _utf8 = StrictUtf8;
        private long _decompressedBytes;
        private long _sourceBytes;
        private int _classChunks;
        private int _scriptCount;
        private bool _sawParents;
        private bool _sawEnd;

        public RobloxDocument Read(Stream stream, long length)
        {
            while (!_sawEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = length - stream.Position;
                if (remaining < 16)
                    throw RobloxErrors.Invalid("chunk header");
                var header = new byte[16];
                ReadExactly(stream, header);
                remaining -= 16;
                var name = Encoding.ASCII.GetString(header, 0, 4).TrimEnd('\0');
                var compressed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
                var uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
                if (compressed > limits.MaxChunkBytes || uncompressed > limits.MaxChunkBytes)
                    throw RobloxErrors.TooLarge($"chunk {name}");
                if (name == "END")
                {
                    if (compressed != 0 || uncompressed != EndMagic.Length)
                        throw RobloxErrors.Invalid("end chunk");
                    var body = new byte[uncompressed];
                    ReadExactly(stream, body);
                    if (!body.AsSpan().SequenceEqual(EndMagic))
                        throw RobloxErrors.Invalid("end marker");
                    _sawEnd = true;
                    break;
                }

                var dataLength = compressed == 0 ? uncompressed : compressed;
                if (dataLength > remaining)
                    throw RobloxErrors.Invalid($"truncated chunk {name}");
                var known = name is "INST" or "PROP" or "PRNT";
                if (!known)
                {
                    stream.Position += dataLength;
                    continue;
                }
                var raw = new byte[dataLength];
                ReadExactly(stream, raw);
                var chunk = LoadChunk(raw, compressed, uncompressed, name);
                switch (name)
                {
                    case "INST":
                        ReadInstance(chunk);
                        break;
                    case "PROP":
                        ReadProperty(chunk);
                        break;
                    case "PRNT":
                        ReadParents(chunk);
                        break;
                }
            }

            if (!_sawParents)
                throw RobloxErrors.Invalid("missing parents");
            if (_classChunks != headerClasses || _document.Instances.Count != headerInstances)
                throw RobloxErrors.Invalid("header counts");
            _document.Validate(limits, cancellationToken);
            return _document;
        }

        private byte[] LoadChunk(byte[] raw, uint compressed, uint uncompressed, string name)
        {
            if (compressed == 0)
                return raw;
            if (uncompressed > limits.MaxChunkBytes)
                throw RobloxErrors.TooLarge($"{name} chunk");
            if (_decompressedBytes > limits.MaxTotalDecompressedBytes - uncompressed)
                throw RobloxErrors.TooLarge("decompressed data");
            _decompressedBytes += uncompressed;
            try
            {
                return Decompress(raw, (int)uncompressed, name);
            }
            catch (ConversionRefusedException)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or InvalidOperationException
                                           or IndexOutOfRangeException or OverflowException or ZstdException)
            {
                throw RobloxErrors.Invalid($"{name} compression");
            }
        }

        private static byte[] Decompress(byte[] raw, int expected, string name)
        {
            if (raw.Length >= 4 && raw[0] == 0x28 && raw[1] == 0xB5 && raw[2] == 0x2F && raw[3] == 0xFD)
            {
                using var source = new MemoryStream(raw, writable: false);
                using var zstd = new DecompressionStream(source, 1 << 16, checkEndOfStream: true, leaveOpen: false);
                var output = new byte[expected];
                var read = 0;
                while (read < expected)
                {
                    var count = zstd.Read(output, read, expected - read);
                    if (count == 0)
                        throw RobloxErrors.Invalid($"{name} zstd");
                    read += count;
                }
                if (zstd.ReadByte() != -1)
                    throw RobloxErrors.Invalid($"{name} zstd");
                return output;
            }
            return DecompressLz4(raw, expected);
        }

        internal static byte[] DecompressLz4(byte[] source, int expected)
        {
            var output = new byte[expected];
            var input = 0;
            var written = 0;
            while (input < source.Length)
            {
                var token = source[input++];
                long literals = token >> 4;
                if (literals == 15)
                {
                    int extra;
                    do
                    {
                        if (input >= source.Length)
                            throw RobloxErrors.Invalid("lz4 literals");
                        extra = source[input++];
                        literals += extra;
                        if (literals > expected - written)
                            throw RobloxErrors.Invalid("lz4 literals");
                    }
                    while (extra == 255);
                }
                if (literals > source.Length - input || literals > expected - written)
                    throw RobloxErrors.Invalid("lz4 literals");
                if (literals > 0)
                {
                    Buffer.BlockCopy(source, input, output, written, (int)literals);
                    input += (int)literals;
                    written += (int)literals;
                }
                if (input == source.Length)
                    break;
                if (source.Length - input < 2)
                    throw RobloxErrors.Invalid("lz4 offset");
                var offset = source[input] | (source[input + 1] << 8);
                input += 2;
                if (offset == 0 || offset > written)
                    throw RobloxErrors.Invalid("lz4 offset");
                long match = (token & 15) + 4L;
                if ((token & 15) == 15)
                {
                    int extra;
                    do
                    {
                        if (input >= source.Length)
                            throw RobloxErrors.Invalid("lz4 match");
                        extra = source[input++];
                        match += extra;
                        if (match > expected - written)
                            throw RobloxErrors.Invalid("lz4 match");
                    }
                    while (extra == 255);
                }
                if (match > expected - written)
                    throw RobloxErrors.Invalid("lz4 match");
                for (var i = 0; i < match; i++)
                {
                    output[written] = output[written - offset];
                    written++;
                }
            }
            if (written != expected)
                throw RobloxErrors.Invalid("lz4 length");
            return output;
        }

        private string ReadString(byte[] data, ref int offset, int maxBytes, out int byteCount)
        {
            if (data.Length - offset < 4)
                throw RobloxErrors.Invalid("string length");
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
            offset += 4;
            if (length > (ulong)(data.Length - offset))
                throw RobloxErrors.Invalid("string data");
            if (length > (ulong)maxBytes)
                throw RobloxErrors.TooLarge("string");
            byteCount = (int)length;
            try
            {
                var value = _utf8.GetString(data, offset, byteCount);
                offset += byteCount;
                return value;
            }
            catch (DecoderFallbackException)
            {
                throw RobloxErrors.Invalid("utf8");
            }
        }

        private string ReadString(byte[] data, ref int offset, int maxBytes) =>
            ReadString(data, ref offset, maxBytes, out _);

        private static int[] ReadReferents(byte[] data, ref int offset, int count)
        {
            var bytes = (long)count * 4;
            if (bytes > data.Length - offset)
                throw RobloxErrors.Invalid("referents");
            var result = new int[count];
            var previous = 0;
            var baseOffset = offset;
            for (var i = 0; i < count; i++)
            {
                var raw = ((uint)data[baseOffset + i] << 24)
                          | ((uint)data[baseOffset + count + i] << 16)
                          | ((uint)data[baseOffset + 2 * count + i] << 8)
                          | data[baseOffset + 3 * count + i];
                var value = unchecked((int)raw);
                var delta = (value >> 1) ^ -(value & 1);
                previous = unchecked(previous + delta);
                result[i] = previous;
            }
            offset += (int)bytes;
            return result;
        }

        private void ReadInstance(byte[] data)
        {
            var offset = 0;
            if (data.Length < 9)
                throw RobloxErrors.Invalid("instance chunk");
            var classId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
            offset += 4;
            if (_classes.ContainsKey(classId))
                throw RobloxErrors.Invalid("class id");
            if (_classChunks >= limits.MaxClasses)
                throw RobloxErrors.TooLarge("classes");
            var className = ReadString(data, ref offset, limits.MaxNameChars);
            if (className.Length == 0)
                throw RobloxErrors.Invalid("class name");
            if (offset >= data.Length)
                throw RobloxErrors.Invalid("class format");
            var format = data[offset++];
            if (format > 1)
                throw RobloxErrors.Invalid("class format");
            if (data.Length - offset < 4)
                throw RobloxErrors.Invalid("class count");
            var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
            offset += 4;
            if ((long)_document.Instances.Count + count > limits.MaxInstances)
                throw RobloxErrors.TooLarge($"instances > {limits.MaxInstances}");
            if (count > int.MaxValue)
                throw RobloxErrors.Invalid("class count");
            var instances = new int[(int)count];
            var referents = ReadReferents(data, ref offset, instances.Length);
            if (format == 1)
            {
                if (instances.Length > data.Length - offset)
                    throw RobloxErrors.Invalid("service markers");
                offset += instances.Length;
            }
            if (offset != data.Length)
                throw RobloxErrors.Invalid("class length");
            if (RobloxScripts.IsScript(className))
            {
                if (_scriptCount > limits.MaxScripts - instances.Length)
                    throw RobloxErrors.TooLarge($"scripts > {limits.MaxScripts}");
                _scriptCount += instances.Length;
            }
            for (var i = 0; i < instances.Length; i++)
            {
                var node = _document.Instances.Count;
                _document.Instances.Add(new RobloxInstance { ClassName = className });
                if (referents[i] < 0 || !_byReferent.TryAdd(referents[i], node))
                    throw RobloxErrors.Invalid("referent");
                instances[i] = node;
            }
            _classes.Add(classId, new ClassInfo(className, instances));
            _classChunks++;
        }

        private void ReadProperty(byte[] data)
        {
            var offset = 0;
            if (data.Length < 5)
                throw RobloxErrors.Invalid("property");
            var classId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
            offset += 4;
            if (!_classes.TryGetValue(classId, out var info))
                throw RobloxErrors.Invalid("property class");
            var propertyName = ReadString(data, ref offset, limits.MaxNameChars);
            if (offset >= data.Length)
                throw RobloxErrors.Invalid("property type");
            var type = data[offset++];
            if (propertyName == "Name")
            {
                if (type != 0x01)
                    throw RobloxErrors.Invalid("name type");
                foreach (var index in info.Instances)
                    _document.Instances[index].Name = ReadString(data, ref offset, limits.MaxNameChars);
                if (offset != data.Length)
                    throw RobloxErrors.Invalid("property length");
                return;
            }
            if (propertyName != "Source" || !RobloxScripts.IsScript(info.Name) || type != 0x01)
                return;
            foreach (var index in info.Instances)
            {
                var source = ReadString(data, ref offset, limits.MaxScriptBytes, out var bytes);
                if (_sourceBytes > limits.MaxTotalSourceBytes - bytes)
                    throw RobloxErrors.TooLarge("scripts");
                _sourceBytes += bytes;
                _document.Instances[index].Source = source;
            }
            if (offset != data.Length)
                throw RobloxErrors.Invalid("property length");
        }

        private void ReadParents(byte[] data)
        {
            if (_sawParents)
                throw RobloxErrors.Invalid("parents duplicate");
            _sawParents = true;
            if (data.Length < 5 || data[0] != 0)
                throw RobloxErrors.Invalid("parents header");
            var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(1, 4));
            if (count != (uint)_document.Instances.Count || count > int.MaxValue)
                throw RobloxErrors.Invalid("parents count");
            if (data.Length != 5 + (long)count * 8)
                throw RobloxErrors.Invalid("parents length");
            var offset = 5;
            var children = ReadReferents(data, ref offset, (int)count);
            var parents = ReadReferents(data, ref offset, (int)count);
            var assigned = new bool[count];
            for (var i = 0; i < count; i++)
            {
                if (!_byReferent.TryGetValue(children[i], out var child))
                    throw RobloxErrors.Invalid("parent child");
                if (assigned[child])
                    throw RobloxErrors.Invalid("parent duplicate");
                assigned[child] = true;
                var parent = -1;
                if (parents[i] != -1)
                {
                    if (!_byReferent.TryGetValue(parents[i], out parent))
                        throw RobloxErrors.Invalid("parent missing");
                }
                if (parent == child)
                    throw RobloxErrors.Invalid("parent self");
                _document.Instances[child].Parent = parent;
                _document.AddChild(parent, child);
            }
            if (Array.IndexOf(assigned, false) >= 0)
                throw RobloxErrors.Invalid("parent missing instance");
        }
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = stream.Read(buffer, read, buffer.Length - read);
            if (count == 0)
                throw RobloxErrors.Invalid("truncated");
            read += count;
        }
    }
}
