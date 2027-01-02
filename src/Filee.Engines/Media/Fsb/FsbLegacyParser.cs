// Parses FSB1 to FSB4 tables: fixed-size sample headers, per-sample mode flags and the data that follows them.

namespace Filee.Engines.Media.Fsb;

internal static class FsbLegacyParser
{
    private const uint ModeLoopOff = 0x00000001;
    private const uint ModeLoopBidi = 0x00000004;
    private const uint Mode8Bits = 0x00000008;
    private const uint ModeStereo = 0x00000040;
    private const uint ModeUnsigned = 0x00000080;
    private const uint ModeMpeg = 0x00000200;
    private const uint Mode32Bits = 0x00200000;
    private const uint ModeIma = 0x00400000;
    private const uint ModeVag = 0x00800000;
    private const uint ModeXma = 0x01000000;
    private const uint ModeGcAdpcm = 0x02000000;
    private const uint ModeMultiChannel = 0x04000000;
    private const uint ModeCelt = 0x08000000;
    private const uint ModeDuplicate = 0x00008000;

    private const uint FlagBasicHeaders = 0x00000002;
    private const uint FlagBigEndian = 0x00000008;
    private const uint FlagNotInterleaved = 0x00000010;
    private const uint FlagMpegPadded4 = 0x00000040;

    public static void Parse(FsbFile file, int version)
    {
        if (version == 1)
            ParseFsb1(file);
        else
            ParseFsb234(file, version);
    }

    private static void ParseFsb1(FsbFile file)
    {
        if (file.Length < 0x50)
            throw FsbErrors.Invalid();
        Span<byte> data = stackalloc byte[0x50];
        file.ReadAt(0, data);
        var count = FsbFile.I32(data, 4);
        if (count != 1)
        {
            if (count > 1)
                throw FsbErrors.TooLarge();
            throw FsbErrors.Invalid();
        }
        var dataSize = FsbFile.U32(data, 8);
        if (dataSize == 0 || 0x50L + dataSize > file.Length)
            throw FsbErrors.Invalid();
        var loopStart = FsbFile.U32(data, 0x48);
        var loopEnd = FsbFile.U32(data, 0x4c);
        var mode = FsbFile.U32(data, 0x44);
        var rate = FsbFile.I32(data, 0x38);
        var frames = FsbFile.U32(data, 0x30);
        var compressed = FsbFile.U32(data, 0x34);
        if (frames is 0 or > int.MaxValue || compressed == 0 || compressed > dataSize || rate is < 1 or > 768000)
            throw FsbErrors.Invalid();
        var channels = (mode & ModeStereo) != 0 ? 2 : 1;
        var codec = MapCodec(mode, channels, out var fsbIma);
        var hasLoop = (mode & ModeLoopOff) == 0 && loopEnd > 0 && loopStart < frames;
        file.Samples.Add(new FsbSample
        {
            Index = 0,
            Name = FsbFile.Utf8Name(data.Slice(0x10, 32)),
            Rate = rate,
            Channels = channels,
            SampleCount = (int)frames,
            Codec = codec,
            DataOffset = 0x50,
            DataLength = compressed,
            LoopStart = hasLoop ? loopStart : -1,
            LoopEnd = hasLoop ? Math.Min(loopEnd, frames - 1) : -1,
            LoopType = (mode & ModeLoopBidi) != 0 ? 1 : 0,
            Pcm8Unsigned = (mode & ModeUnsigned) != 0,
            BigEndian = false,
            Planar = false,
            FsbIma = fsbIma,
            Coefs = null,
            MpegPadding = channels > 2 ? 16 : 0,
        });
    }

    private static void ParseFsb234(FsbFile file, int version)
    {
        long baseHeader = version switch { 2 => 0x10, 3 => 0x18, _ => 0x30 };
        if (file.Length < baseHeader)
            throw FsbErrors.Invalid();
        Span<byte> head = stackalloc byte[0x30];
        file.ReadAt(0, head);
        var count = FsbFile.U32(head, 4);
        var sampleHeadersSize = FsbFile.U32(head, 8);
        var dataSize = FsbFile.U32(head, 12);
        uint fsbVersion = 0, flags = 0;
        if (version >= 3)
        {
            fsbVersion = FsbFile.U32(head, 16);
            flags = FsbFile.U32(head, 20);
            if (version == 3 && fsbVersion is not (0x00030000 or 0x00030001))
                throw FsbErrors.Invalid();
            if (version == 4 && fsbVersion != 0x00040000)
                throw FsbErrors.Invalid();
        }
        file.Version = fsbVersion;
        file.GlobalFlags = flags;
        if ((flags & 0x04) != 0)
            throw FsbErrors.Invalid();
        if (count > FsbFile.MaxSamples || sampleHeadersSize > FsbFile.MaxTableBytes)
            throw FsbErrors.TooLarge();
        if (count == 0)
            return;
        var minHeader = version == 4 || fsbVersion == 0x00030001 ? 0x50 : 0x40;
        if (sampleHeadersSize < minHeader || baseHeader + sampleHeadersSize > file.Length
            || baseHeader + (long)sampleHeadersSize + dataSize > file.Length)
            throw FsbErrors.Invalid();

        var table = new byte[(int)sampleHeadersSize];
        file.ReadAt(baseHeader, table);
        var basic = version >= 3 && (flags & FlagBasicHeaders) != 0;
        var padded4 = version >= 3 && (flags & FlagMpegPadded4) != 0;
        var bigEndian = version >= 3 && (flags & FlagBigEndian) != 0;
        var notInterleaved = version >= 3 && (flags & FlagNotInterleaved) != 0;
        var dataStart = baseHeader + sampleHeadersSize;
        long headerOffset = 0;
        long dataRelative = 0;
        long previousData = -1;
        var first = (Mode: 0u, Rate: 0, Channels: 0, Codec: FsbCodec.Unknown, FsbIma: false);
        for (var i = 0; i < count; i++)
        {
            var mini = basic && i > 0;
            long frames, compressed;
            var rate = 0;
            var channels = 0;
            var mode = 0u;
            var codec = FsbCodec.Unknown;
            var fsbIma = false;
            var name = "";
            byte[]? coefs = null;
            var loopStart = 0L;
            var loopEnd = 0L;
            if (mini)
            {
                if (headerOffset + 8 > table.Length || first.Codec == FsbCodec.Unknown)
                    throw FsbErrors.Invalid();
                frames = FsbFile.U32(table, (int)headerOffset);
                compressed = FsbFile.U32(table, (int)headerOffset + 4);
                headerOffset += 8;
                rate = first.Rate;
                channels = first.Channels;
                mode = first.Mode;
                codec = first.Codec;
                fsbIma = first.FsbIma;
                if (codec == FsbCodec.GcAdpcm)
                {
                    var extra = 0x2e * channels;
                    if (headerOffset + extra > table.Length)
                        throw FsbErrors.Invalid();
                    coefs = table.AsSpan((int)headerOffset, extra).ToArray();
                    headerOffset += extra;
                }
            }
            else
            {
                if (headerOffset + 2 > table.Length)
                    throw FsbErrors.Invalid();
                var headerSize = FsbFile.U16(table, (int)headerOffset);
                if (headerSize < minHeader || headerOffset + headerSize > table.Length)
                    throw FsbErrors.Invalid();
                var slice = table.AsSpan((int)headerOffset, headerSize);
                name = FsbFile.Utf8Name(slice.Slice(2, 30));
                frames = FsbFile.U32(slice, 0x20);
                compressed = FsbFile.U32(slice, 0x24);
                loopStart = FsbFile.U32(slice, 0x28);
                loopEnd = FsbFile.U32(slice, 0x2c);
                mode = FsbFile.U32(slice, 0x30);
                rate = FsbFile.I32(slice, 0x34);
                channels = FsbFile.U16(slice, 0x3e);
                if (channels == 0)
                    channels = (mode & ModeStereo) != 0 ? 2 : 1;
                if (channels > 32 || rate is < 1 or > 768000)
                    throw FsbErrors.Invalid();
                codec = MapCodec(mode, channels, out fsbIma);
                if (codec == FsbCodec.GcAdpcm)
                {
                    var extraLength = headerSize - minHeader;
                    if (extraLength < (channels - 1) * 0x2e + 32)
                        throw FsbErrors.Invalid();
                    coefs = slice.Slice(minHeader, extraLength).ToArray();
                }
                headerOffset += headerSize;
                if (i == 0)
                    first = (mode, rate, channels, codec, fsbIma);
            }

            if (frames is <= 0 or > int.MaxValue || compressed is <= 0 or > int.MaxValue)
                throw FsbErrors.Invalid();
            long sampleRelative;
            if ((mode & ModeDuplicate) != 0 && previousData >= 0)
            {
                sampleRelative = previousData;
            }
            else
            {
                sampleRelative = dataRelative;
                previousData = dataRelative;
                dataRelative += compressed;
                if (padded4 && dataRelative % 0x20 != 0)
                    dataRelative += 0x20 - dataRelative % 0x20;
            }
            if (sampleRelative + compressed > dataSize)
                throw FsbErrors.Invalid();
            var hasLoop = (mode & ModeLoopOff) == 0 && loopEnd > 0 && loopStart < frames;
            file.Samples.Add(new FsbSample
            {
                Index = i,
                Name = name,
                Rate = rate,
                Channels = channels,
                SampleCount = (int)frames,
                Codec = codec,
                DataOffset = dataStart + sampleRelative,
                DataLength = compressed,
                LoopStart = hasLoop ? loopStart : -1,
                LoopEnd = hasLoop ? Math.Min(loopEnd, frames - 1) : -1,
                LoopType = (mode & ModeLoopBidi) != 0 ? 1 : 0,
                Pcm8Unsigned = (mode & ModeUnsigned) != 0,
                BigEndian = bigEndian,
                Planar = notInterleaved && codec is FsbCodec.GcAdpcm or FsbCodec.Vag,
                FsbIma = fsbIma,
                Coefs = coefs,
                CoefStride = 0x2e,
                MpegPadding = channels > 2 ? 16 : (flags & FlagMpegPadded4) != 0 ? 4 : (flags & 0x20) != 0 ? 2 : 0,
            });
        }
    }

    private static FsbCodec MapCodec(uint mode, int channels, out bool fsbIma)
    {
        fsbIma = false;
        if ((mode & ModeMpeg) != 0)
            return FsbCodec.Mpeg;
        if ((mode & ModeIma) != 0)
        {
            fsbIma = channels > 2 || (mode & ModeMultiChannel) != 0;
            return FsbCodec.ImaAdpcm;
        }
        if ((mode & ModeVag) != 0)
            return FsbCodec.Vag;
        if ((mode & ModeXma) != 0)
            return FsbCodec.Xma;
        if ((mode & ModeGcAdpcm) != 0)
            return FsbCodec.GcAdpcm;
        if ((mode & ModeCelt) != 0)
            return FsbCodec.Celt;
        if ((mode & Mode8Bits) != 0)
            return FsbCodec.Pcm8;
        if ((mode & Mode32Bits) != 0)
            return FsbCodec.PcmFloat;
        return FsbCodec.Pcm16;
    }
}
