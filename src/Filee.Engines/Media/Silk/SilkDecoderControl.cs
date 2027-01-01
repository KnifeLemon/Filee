// Per-frame decoded parameters for SILK v3: filter coefficients, gains, pitch lags, pulse signs and entropy indices.

namespace Filee.Engines.Media.Silk;

internal sealed class SilkDecoderControl
{
    public const int SubframeCount = 4;
    public const int LtpOrder = 5;
    public const int MaxLpcOrder = 16;

    public int[] PitchL { get; } = new int[SubframeCount];

    public int[] GainsQ16 { get; } = new int[SubframeCount];

    public int Seed { get; set; }

    public int[][] PredCoefQ12 { get; } = [new int[MaxLpcOrder], new int[MaxLpcOrder]];

    public int[] LtpCoefQ14 { get; } = new int[LtpOrder * SubframeCount];

    public int LtpScaleQ14 { get; set; }

    public int PerIndex { get; set; }

    public int RateLevelIndex { get; set; }

    public int QuantOffsetType { get; set; }

    public int Sigtype { get; set; }

    public int NlsfInterpCoefQ2 { get; set; }
}
