// The parts of an FMOD sound bank Filee reads: each subsound's codec, format, data range and loop.

using Filee.Core.Conversion;

namespace Filee.Engines.Media.Fsb;

/// <summary>Audio codecs a bank can hold, as numbered by FMOD (FSB5) and its mode flags (FSB1 to FSB4).</summary>
internal enum FsbCodec
{
    Pcm8,
    Pcm16,
    Pcm24,
    Pcm32,
    PcmFloat,
    GcAdpcm,
    ImaAdpcm,
    Vag,
    Mpeg,
    FadPcm,
    Hevag,
    Xma,
    Celt,
    At9,
    Xwma,
    Vorbis,
    Opus,
    Unknown,
}

/// <summary>One subsound of a bank and where its bytes lie in the file.</summary>
internal sealed class FsbSample
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public int Rate { get; init; }
    public int Channels { get; init; }
    public int SampleCount { get; init; }
    public FsbCodec Codec { get; init; }
    public long DataOffset { get; init; }
    public long DataLength { get; init; }
    public long LoopStart { get; init; } = -1;
    public long LoopEnd { get; init; } = -1;
    public int LoopType { get; init; }
    public bool Pcm8Unsigned { get; init; }
    public bool BigEndian { get; init; }
    public bool Planar { get; init; }
    public bool FsbIma { get; init; }
    public byte[]? Coefs { get; init; }
    public int CoefStride { get; init; } = 0x2e;
    public int MpegPadding { get; init; }
}

/// <summary>A refusal reason that is Filee's own, not a generic conversion failure.</summary>
internal static class FsbErrors
{
    public static ConversionRefusedException Invalid() => new("error.fsb_invalid");

    public static ConversionRefusedException TooLarge() => new("error.fsb_too_large");

    public static ConversionRefusedException NoSounds() => new("error.fsb_no_sounds");

    public static ConversionRefusedException Unsupported(FsbCodec codec) =>
        new("error.fsb_unsupported_codec", CodecName(codec));

    public static ConversionRefusedException NeedsFfmpeg() => new("error.fsb_needs_ffmpeg");

    public static string CodecName(FsbCodec codec) => codec switch
    {
        FsbCodec.Pcm8 => "PCM8",
        FsbCodec.Pcm16 => "PCM16",
        FsbCodec.Pcm24 => "PCM24",
        FsbCodec.Pcm32 => "PCM32",
        FsbCodec.PcmFloat => "PCM float",
        FsbCodec.GcAdpcm => "GC ADPCM",
        FsbCodec.ImaAdpcm => "IMA ADPCM",
        FsbCodec.Vag => "VAG ADPCM",
        FsbCodec.Mpeg => "MPEG",
        FsbCodec.FadPcm => "FADPCM",
        FsbCodec.Hevag => "HEVAG",
        FsbCodec.Xma => "XMA",
        FsbCodec.Celt => "CELT",
        FsbCodec.At9 => "ATRAC9",
        FsbCodec.Xwma => "XWMA",
        FsbCodec.Vorbis => "Vorbis",
        FsbCodec.Opus => "Opus",
        _ => "unknown",
    };
}
