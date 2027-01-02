// Parses the FSB5 header: a fixed header, bit-packed subsound records with optional chunks, a name table and data.

namespace Filee.Engines.Media.Fsb;

internal static class Fsb5Parser
{
    private static readonly int[] Rates = [4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000];
    private static readonly int[] ChannelCounts = [1, 2, 6, 8];

    private sealed class Pending(FsbSample sample, long dataRelative)
    {
        public FsbSample Sample { get; } = sample;
        public long DataRelative { get; } = dataRelative;
    }

    public static void Parse(FsbFile file)
    {
        if (file.Length < 60)
            throw FsbErrors.Invalid();
        Span<byte> header = stackalloc byte[60];
        file.ReadAt(0, header);
        var version = FsbFile.U32(header, 4);
        if (version is not (0 or 1))
            throw FsbErrors.Invalid();
        file.Version = version;
        var count = FsbFile.U32(header, 8);
        var sampleHeadersSize = FsbFile.U32(header, 12);
        var nameTableSize = FsbFile.U32(header, 16);
        var dataSize = FsbFile.U32(header, 20);
        var codecValue = FsbFile.U32(header, 24);
        var flags = version == 1 ? FsbFile.U32(header, 0x20) : 0;
        file.GlobalFlags = flags;

        if (count > FsbFile.MaxSamples || sampleHeadersSize > FsbFile.MaxTableBytes || nameTableSize > FsbFile.MaxTableBytes)
            throw FsbErrors.TooLarge();
        long baseHeader = version == 1 ? 0x3c : 0x40;
        if (version == 0 && file.Length < 64)
            throw FsbErrors.Invalid();
        var expected = baseHeader + sampleHeadersSize + nameTableSize + dataSize;
        if (expected > file.Length)
            throw FsbErrors.Invalid();
        if (count == 0)
            return;

        var codec = MapCodec(codecValue);
        var shs = (int)sampleHeadersSize;
        var table = new byte[shs];
        file.ReadAt(baseHeader, table);
        var pending = new List<Pending>((int)count);
        long offset = 0;
        for (var i = 0; i < count; i++)
        {
            if (offset + 8 > shs)
                throw FsbErrors.Invalid();
            var mode = FsbFile.U64(table, (int)offset);
            offset += 8;
            var rateIndex = (int)((mode >> 1) & 0x0f);
            if (rateIndex >= Rates.Length)
                throw FsbErrors.Invalid();
            var rate = Rates[rateIndex];
            var channels = ChannelCounts[(int)((mode >> 5) & 0x03)];
            var frames = (long)((mode >> 34) & 0x3fffffff);
            var dataRelative = (long)(((mode >> 7) & 0x07ffffff) << 5);

            long loopStart = -1, loopEnd = -1;
            var loopType = 0;
            byte[]? coefs = null;
            if ((mode & 1) != 0)
            {
                while (true)
                {
                    if (offset + 4 > shs)
                        throw FsbErrors.Invalid();
                    var word = FsbFile.U32(table, (int)offset);
                    offset += 4;
                    var more = (word & 1) != 0;
                    var size = (int)((word >> 1) & 0xffffff);
                    var type = (int)((word >> 25) & 0x7f);
                    if (offset + size > shs)
                        throw FsbErrors.Invalid();
                    var data = table.AsSpan((int)offset, size);
                    offset += size;
                    switch (type)
                    {
                        case 1:
                            if (size < 1 || data[0] == 0)
                                throw FsbErrors.Invalid();
                            channels = data[0];
                            break;
                        case 2:
                            if (size < 4)
                                throw FsbErrors.Invalid();
                            rate = FsbFile.I32(data, 0);
                            if (rate <= 0)
                                throw FsbErrors.Invalid();
                            break;
                        case 3:
                            if (size < 4)
                                throw FsbErrors.Invalid();
                            loopStart = FsbFile.U32(data, 0);
                            loopEnd = size >= 8 ? FsbFile.U32(data, 4) : loopStart;
                            if (loopEnd < loopStart)
                                throw FsbErrors.Invalid();
                            break;
                        case 7:
                            if (size < 32)
                                throw FsbErrors.Invalid();
                            coefs = data.ToArray();
                            break;
                        case 14:
                            if (size >= 4)
                            {
                                var layers = FsbFile.I32(data, 0);
                                if (layers is < 1 or > 32 || channels > 32 / layers)
                                    throw FsbErrors.Invalid();
                                channels *= layers;
                            }
                            break;
                    }
                    if (!more)
                        break;
                }
            }

            if (channels is < 1 or > 32 || rate is < 1 or > 768000 || frames <= 0)
                throw FsbErrors.Invalid();
            if (dataSize == 0 || dataRelative >= dataSize)
                throw FsbErrors.Invalid();
            if (loopStart >= 0)
            {
                if (loopStart >= frames)
                    loopStart = -1;
                else
                    loopEnd = Math.Min(loopEnd, frames - 1);
            }
            var sample = new FsbSample
            {
                Index = i,
                Name = "",
                Rate = rate,
                Channels = channels,
                SampleCount = (int)frames,
                Codec = codec,
                LoopStart = loopStart,
                LoopEnd = loopStart >= 0 ? loopEnd : -1,
                LoopType = loopType,
                Pcm8Unsigned = codec == FsbCodec.Pcm8,
                BigEndian = (flags & 1) != 0,
                Planar = (flags & 2) != 0 && codec is FsbCodec.GcAdpcm or FsbCodec.Vag,
                FsbIma = codec == FsbCodec.ImaAdpcm && channels > 2,
                Coefs = coefs,
                CoefStride = 0x2e,
                MpegPadding = channels > 2 ? 16 : 4,
            };
            pending.Add(new Pending(sample, dataRelative));
        }

        // Names are offsets (from the table start) into a pool of NUL-terminated UTF-8 names.
        var names = Array.Empty<byte>();
        if (nameTableSize > 0)
        {
            if (nameTableSize < count * 4)
                throw FsbErrors.Invalid();
            names = new byte[(int)nameTableSize];
            file.ReadAt(baseHeader + sampleHeadersSize, names);
        }
        var dataStart = baseHeader + sampleHeadersSize + nameTableSize;
        var offsets = pending.Select(p => p.DataRelative).Distinct().Order().ToList();
        var lengths = new Dictionary<long, long>(offsets.Count);
        for (var i = 0; i < offsets.Count; i++)
        {
            var end = i + 1 < offsets.Count ? offsets[i + 1] : (long)dataSize;
            if (end <= offsets[i])
                throw FsbErrors.Invalid();
            lengths[offsets[i]] = end - offsets[i];
        }
        for (var i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            var name = "";
            if (nameTableSize > 0)
            {
                var nameOffset = FsbFile.U32(names, i * 4);
                if (nameOffset >= nameTableSize)
                    throw FsbErrors.Invalid();
                name = FsbFile.Utf8Name(names.AsSpan((int)nameOffset));
            }
            var original = p.Sample;
            file.Samples.Add(new FsbSample
            {
                Index = original.Index,
                Name = name,
                Rate = original.Rate,
                Channels = original.Channels,
                SampleCount = original.SampleCount,
                Codec = original.Codec,
                DataOffset = dataStart + p.DataRelative,
                DataLength = lengths[p.DataRelative],
                LoopStart = original.LoopStart,
                LoopEnd = original.LoopEnd,
                LoopType = original.LoopType,
                Pcm8Unsigned = original.Pcm8Unsigned,
                BigEndian = original.BigEndian,
                Planar = original.Planar,
                FsbIma = original.FsbIma,
                Coefs = original.Coefs,
                CoefStride = original.CoefStride,
                MpegPadding = original.MpegPadding,
            });
        }
    }

    private static FsbCodec MapCodec(uint codec) => codec switch
    {
        1 => FsbCodec.Pcm8,
        2 => FsbCodec.Pcm16,
        3 => FsbCodec.Pcm24,
        4 => FsbCodec.Pcm32,
        5 => FsbCodec.PcmFloat,
        6 => FsbCodec.GcAdpcm,
        7 => FsbCodec.ImaAdpcm,
        8 => FsbCodec.Vag,
        9 => FsbCodec.Hevag,
        10 => FsbCodec.Xma,
        11 => FsbCodec.Mpeg,
        12 => FsbCodec.Celt,
        13 => FsbCodec.At9,
        14 => FsbCodec.Xwma,
        15 => FsbCodec.Vorbis,
        16 => FsbCodec.FadPcm,
        17 => FsbCodec.Opus,
        _ => FsbCodec.Unknown,
    };
}
