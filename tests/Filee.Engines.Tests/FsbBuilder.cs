// Generated FMOD sound banks (FSB1 to FSB5) for the deterministic FSB tests; no sample binaries are stored in the repo.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Tests;

internal static class FsbBuilder
{
    private static readonly int[] Rates = [4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000];

    public sealed class Fsb5Sample
    {
        public string Name { get; set; } = "";
        public int Rate { get; set; } = 44100;
        public int Channels { get; set; } = 1;
        public int Frames { get; set; }
        public byte[] Data { get; set; } = [];
        public long? LoopStart { get; set; }
        public long? LoopEnd { get; set; }
        public byte[]? Coefs { get; set; }
        public bool RateChunk { get; set; }
        public bool ChannelChunk { get; set; }
        public List<(int Type, byte[] Data)> ExtraChunks { get; } = [];
    }

    public sealed class LegacySample
    {
        public string Name { get; set; } = "";
        public int Rate { get; set; } = 44100;
        public int Channels { get; set; } = 1;
        public int Frames { get; set; }
        public byte[] Data { get; set; } = [];
        public uint Mode { get; set; }
        public uint LoopStart { get; set; }
        public uint LoopEnd { get; set; }
        public byte[] Extra { get; set; } = [];
    }

    public static byte[] Fsb5(uint codec, params Fsb5Sample[] samples) => Fsb5(codec, 1, 0, samples);

    public static byte[] Fsb5(uint codec, uint version, uint flags, params Fsb5Sample[] samples)
    {
        using var data = new MemoryStream();
        using var headers = new MemoryStream();
        var offsets = new List<int>();
        foreach (var sample in samples)
        {
            while (data.Position % 32 != 0)
                data.WriteByte(0);
            offsets.Add((int)data.Position);
            data.Write(sample.Data);
        }
        var dataSize = (int)data.Position;

        for (var i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            var chunks = new List<(int Type, byte[] Data)>();
            if (sample.LoopStart is { } loopStart && sample.LoopEnd is { } loopEnd)
            {
                var loop = new byte[8];
                BinaryPrimitives.WriteUInt32LittleEndian(loop, (uint)loopStart);
                BinaryPrimitives.WriteUInt32LittleEndian(loop.AsSpan(4), (uint)loopEnd);
                chunks.Add((3, loop));
            }
            if (sample.Coefs is not null)
                chunks.Add((7, sample.Coefs));
            var rateIndex = Array.IndexOf(Rates, sample.Rate);
            if (rateIndex < 0 || sample.RateChunk)
            {
                var rate = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(rate, sample.Rate);
                chunks.Add((2, rate));
                if (rateIndex < 0)
                    rateIndex = 0;
            }
            var channelCode = sample.Channels switch { 1 => 0, 2 => 1, 6 => 2, 8 => 3, _ => 0 };
            if (sample.Channels is not (1 or 2 or 6 or 8) || sample.ChannelChunk)
            {
                chunks.Add((1, [(byte)sample.Channels]));
                if (sample.Channels is not (1 or 2 or 6 or 8))
                    channelCode = 0;
            }
            chunks.AddRange(sample.ExtraChunks);

            ulong mode = (ulong)rateIndex << 1;
            mode |= (ulong)channelCode << 5;
            mode |= (ulong)(offsets[i] >> 5) << 7;
            mode |= (ulong)sample.Frames << 34;
            if (chunks.Count > 0)
                mode |= 1;
            var word = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(word, mode);
            headers.Write(word);
            for (var c = 0; c < chunks.Count; c++)
            {
                var (type, body) = chunks[c];
                var header = (uint)type << 25 | (uint)body.Length << 1 | (c + 1 < chunks.Count ? 1u : 0u);
                var chunk = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(chunk, header);
                headers.Write(chunk);
                headers.Write(body);
            }
        }

        var sampleHeaders = headers.ToArray();
        var nameTable = BuildNames(samples.Select(s => s.Name).ToList());
        var baseHeader = version == 0 ? 64 : 60;
        var output = new byte[baseHeader + sampleHeaders.Length + nameTable.Length + dataSize];
        "FSB5"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), version);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)samples.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12), (uint)sampleHeaders.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16), (uint)nameTable.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(20), (uint)dataSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(24), codec);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0x20), flags);
        sampleHeaders.CopyTo(output.AsSpan(baseHeader));
        nameTable.CopyTo(output.AsSpan(baseHeader + sampleHeaders.Length));
        data.ToArray().CopyTo(output.AsSpan(baseHeader + sampleHeaders.Length + nameTable.Length));
        return output;
    }

    public static byte[] Fsb234(int fsbVersion, params LegacySample[] samples) => Fsb234(fsbVersion, 0, 0, samples);

    public static byte[] Fsb234(int fsbVersion, uint flags, uint fsbVersionField, params LegacySample[] samples)
    {
        var baseHeader = fsbVersion switch { 2 => 0x10, 3 => 0x18, _ => 0x30 };
        var versionField = fsbVersion switch { 3 => 0x00030001u, 4 => 0x00040000u, _ => 0u };
        if (fsbVersionField != 0)
            versionField = fsbVersionField;
        var minHeader = fsbVersion == 4 || versionField == 0x00030001u ? 0x50 : 0x40;
        using var headers = new MemoryStream();
        using var data = new MemoryStream();
        foreach (var sample in samples)
        {
            var headerSize = minHeader + sample.Extra.Length;
            var header = new byte[headerSize];
            BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)headerSize);
            var nameBytes = Encoding.UTF8.GetBytes(sample.Name);
            nameBytes.AsSpan(0, Math.Min(30, nameBytes.Length)).CopyTo(header.AsSpan(2));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x20), (uint)sample.Frames);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x24), (uint)sample.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x28), sample.LoopStart);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x2c), sample.LoopEnd);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x30), sample.Mode);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x34), sample.Rate);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x38), 255);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(0x3a), 128);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x3c), 128);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x3e), (ushort)sample.Channels);
            sample.Extra.CopyTo(header.AsSpan(minHeader));
            headers.Write(header);
            data.Write(sample.Data);
        }
        var sampleHeaders = headers.ToArray();
        var sampleData = data.ToArray();
        var output = new byte[baseHeader + sampleHeaders.Length + sampleData.Length];
        Encoding.ASCII.GetBytes("FSB" + fsbVersion).CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), (uint)samples.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)sampleHeaders.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12), (uint)sampleData.Length);
        if (fsbVersion >= 3)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16), versionField);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(20), flags);
        }
        sampleHeaders.CopyTo(output.AsSpan(baseHeader));
        sampleData.CopyTo(output.AsSpan(baseHeader + sampleHeaders.Length));
        return output;
    }

    public static byte[] Fsb1(string name, int rate, int channels, int frames, byte[] data, uint mode, uint loopStart = 0, uint loopEnd = 0)
    {
        var output = new byte[0x50 + data.Length];
        "FSB1"u8.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)data.Length);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        nameBytes.AsSpan(0, Math.Min(32, nameBytes.Length)).CopyTo(output.AsSpan(0x10));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0x30), (uint)frames);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0x34), (uint)data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x38), rate);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0x44), mode);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0x48), loopStart);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0x4c), loopEnd);
        if (channels != ((mode & 0x40) != 0 ? 2 : 1))
            throw new InvalidOperationException("FSB1 channels come from the mode's stereo bit.");
        data.CopyTo(output.AsSpan(0x50));
        return output;
    }

    private static byte[] BuildNames(IReadOnlyList<string> names)
    {
        if (names.All(string.IsNullOrEmpty))
            return [];
        using var table = new MemoryStream();
        var offsetBase = names.Count * 4;
        var offsets = new List<int>();
        using var pool = new MemoryStream();
        foreach (var name in names)
        {
            offsets.Add(offsetBase + (int)pool.Position);
            var bytes = Encoding.UTF8.GetBytes(name);
            pool.Write(bytes);
            pool.WriteByte(0);
        }
        foreach (var offset in offsets)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, offset);
            table.Write(bytes);
        }
        pool.WriteTo(table);
        return table.ToArray();
    }
}
