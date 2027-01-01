// Model of an SVGA animation (1.x movie.spec JSON or 2.x MovieEntity binary). Coordinates are viewBox units unless noted.

namespace Filee.Engines.Magick;

/// <summary>One SVGA animation: canvas, timing, bitmap assets, sprites and embedded audio cues.</summary>
internal sealed class SvgaMovie
{
    /// <summary>Exporter's version string, for diagnostics only.</summary>
    public string Version { get; init; } = "";

    public float ViewWidth { get; init; }
    public float ViewHeight { get; init; }
    public int Fps { get; init; }
    public int FrameCount { get; init; }

    /// <summary>Bitmap or audio bytes keyed by the asset key with a trailing <c>.matte</c> removed.</summary>
    public Dictionary<string, byte[]> Images { get; } = new(StringComparer.Ordinal);

    public List<SvgaSprite> Sprites { get; } = [];
    public List<SvgaAudio> Audios { get; } = [];

    /// <summary>Asset lookup key: SVGA players strip <c>.matte</c> from bitmap keys before looking them up.</summary>
    public static string AssetKey(string key) =>
        key.EndsWith(".matte", StringComparison.OrdinalIgnoreCase) ? key[..^6] : key;

    /// <summary>True for a matte mask sprite, whose picture is used as a mask instead of drawn normally.</summary>
    public static bool IsMatte(string imageKey) => imageKey.EndsWith(".matte", StringComparison.OrdinalIgnoreCase);
}

internal sealed class SvgaSprite
{
    public string ImageKey { get; init; } = "";
    public string MatteKey { get; init; } = "";
    public List<SvgaFrame> Frames { get; } = [];
}

internal sealed class SvgaFrame
{
    public float Alpha { get; init; }
    public SvgaLayout Layout { get; init; }
    public SvgaTransform Transform { get; init; } = SvgaTransform.Identity;
    public string ClipPath { get; init; } = "";
    public List<SvgaShape> Shapes { get; } = [];
}

internal readonly record struct SvgaLayout(float X, float Y, float Width, float Height);

/// <summary>Affine matrix with players' convention: x' = a*x + c*y + tx, y' = b*x + d*y + ty.</summary>
internal readonly record struct SvgaTransform(float A, float B, float C, float D, float Tx, float Ty)
{
    public static SvgaTransform Identity => new(1, 0, 0, 1, 0, 0);
}

internal enum SvgaShapeType
{
    Shape = 0,
    Rect = 1,
    Ellipse = 2,
    Keep = 3,
}

internal sealed class SvgaShape
{
    public SvgaShapeType Type { get; init; }
    public string PathData { get; init; } = "";
    public float X { get; init; }
    public float Y { get; init; }
    public float Width { get; init; }
    public float Height { get; init; }
    public float CornerRadius { get; init; }
    public float RadiusX { get; init; }
    public float RadiusY { get; init; }
    public SvgaStyle? Style { get; init; }
    public SvgaTransform Transform { get; init; } = SvgaTransform.Identity;
}

internal sealed class SvgaStyle
{
    public SvgaColor? Fill { get; init; }
    public SvgaColor? Stroke { get; init; }
    public float StrokeWidth { get; init; }
    public int LineCap { get; init; }
    public int LineJoin { get; init; }
    public float MiterLimit { get; init; }
    public float LineDashI { get; init; }
    public float LineDashII { get; init; }
    public float LineDashIII { get; init; }
}

/// <summary>A colour as stored in the file: players accept 0..1 and 0..255 components.</summary>
internal readonly record struct SvgaColor(float R, float G, float B, float A);

internal sealed class SvgaAudio
{
    public string AudioKey { get; init; } = "";
    public int StartFrame { get; init; }
    public int EndFrame { get; init; }
    public int StartTime { get; init; }
    public int TotalTime { get; init; }
}
