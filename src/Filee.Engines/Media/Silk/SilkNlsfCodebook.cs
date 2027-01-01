// One SILK v3 line spectral frequency codebook: stage sizes, cumulative distributions and fixed-point vectors.

namespace Filee.Engines.Media.Silk;

internal sealed class SilkNlsfCodebook
{
    public required int Order { get; init; }

    public required int[] StageVectors { get; init; }

    public required int[] StageOffsets { get; init; }

    public required int[] CdfOffsets { get; init; }

    public required int[] Cdf { get; init; }

    public required int[] Middle { get; init; }

    public required int[] NDeltaMin { get; init; }

    public required int[] Q15 { get; init; }
}
