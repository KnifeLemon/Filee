// Core data model shared by the ported embroidery readers and writers.

namespace Filee.Engines.Embroidery;

/// <summary>What one record of a stitched design does.</summary>
internal enum EmbroideryCommand
{
    Stitch,
    Jump,
    Trim,
    Stop,
    End,
    ColorChange,
    SequinMode,
    SequinEject,
}

/// <summary>Thread colour and its optional catalogue details.</summary>
internal sealed record EmbroideryThread(
    string Color,
    string? Name = null,
    string? Catalog = null,
    string? Brand = null);

/// <summary>Bounding box of a design in tenths of a millimetre.</summary>
internal readonly record struct EmbroideryBounds(
    double MinX,
    double MinY,
    double MaxX,
    double MaxY);

/// <summary>A parsed embroidery design shared by all ported formats.</summary>
internal sealed class EmbroideryPattern
{
    public EmbroideryPattern(
        float[] stitches,
        int stitchCount,
        List<EmbroideryThread>? threads = null,
        Dictionary<string, string?>? metadata = null,
        EmbroideryBounds? bounds = null)
    {
        Stitches = stitches;
        StitchCount = stitchCount;
        Threads = threads ?? [];
        Metadata = metadata ?? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Bounds = bounds ?? EmbroideryHelpers.CalcBounds(stitches, stitchCount);
    }

    public float[] Stitches { get; }
    public int StitchCount { get; }
    public List<EmbroideryThread> Threads { get; }
    public Dictionary<string, string?> Metadata { get; }
    public EmbroideryBounds Bounds { get; }

    // The design name is stored alongside the other header metadata.

    // The design name is stored alongside the other header metadata.
    public string Name
    {
        get => Metadata.TryGetValue("name", out var name) ? name ?? "" : "";
        set => Metadata["name"] = value;
    }
}
