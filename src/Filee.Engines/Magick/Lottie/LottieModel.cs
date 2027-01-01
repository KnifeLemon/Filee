// Data model of the Lottie / Bodymovin JSON inside a Telegram .tgs (gzip-compressed Lottie), #2224.
// Properties are parsed once into plain numbers and paths so a frame can be evaluated without touching JSON again.

namespace Filee.Engines.Magick.Lottie;

/// <summary>A 2-D point or vector in Lottie's local coordinate space.</summary>
internal readonly record struct LottiePoint(double X, double Y)
{
    public static LottiePoint operator +(LottiePoint a, LottiePoint b) => new(a.X + b.X, a.Y + b.Y);
    public static LottiePoint operator -(LottiePoint a, LottiePoint b) => new(a.X - b.X, a.Y - b.Y);
    public static LottiePoint operator *(LottiePoint a, double k) => new(a.X * k, a.Y * k);
}

/// <summary>A cubic polybezier: vertices with relative in/out tangents, as Lottie stores paths.</summary>
internal sealed class LottiePath
{
    public LottiePoint[] Vertices { get; set; } = [];
    public LottiePoint[] InTangents { get; set; } = [];
    public LottiePoint[] OutTangents { get; set; } = [];
    public bool Closed { get; set; }
}

/// <summary>One keyframe of a numeric/vector property. Values are flat arrays (1 to 4 numbers).</summary>
internal sealed class LottieKeyframe
{
    public double Time { get; set; }
    public double[] Value { get; set; } = [];
    public double[]? EndValue { get; set; }
    public bool Hold { get; set; }
    public double[]? OutX { get; set; }
    public double[]? OutY { get; set; }
    public double[]? InX { get; set; }
    public double[]? InY { get; set; }
    public LottiePoint? SpatialOut { get; set; }
    public LottiePoint? SpatialIn { get; set; }
}

/// <summary>Either a constant flat numeric array or an animated sequence of keyframes.</summary>
internal sealed class LottieValue
{
    public double[] Constant { get; set; } = [];
    public List<LottieKeyframe>? Keyframes { get; set; }
    public bool IsAnimated => Keyframes is { Count: > 0 };
    public string? Expression { get; set; }
    /// <summary>Amplitude, frequency and decay of a Bodymovin "Elastic" controller expression, when present.</summary>
    public double[]? Elastic { get; set; }
}

/// <summary>One keyframe of a shape path property.</summary>
internal sealed class LottiePathKeyframe
{
    public double Time { get; set; }
    public LottiePath Shape { get; set; } = new();
    public LottiePath? EndShape { get; set; }
    public bool Hold { get; set; }
    public double[]? OutX { get; set; }
    public double[]? OutY { get; set; }
    public double[]? InX { get; set; }
    public double[]? InY { get; set; }
}

/// <summary>Either a constant path or an animated sequence of path keyframes.</summary>
internal sealed class LottiePathValue
{
    public LottiePath Constant { get; set; } = new();
    public List<LottiePathKeyframe>? Keyframes { get; set; }
    public bool IsAnimated => Keyframes is { Count: > 0 };
    public string? Expression { get; set; }
}

/// <summary>A layer transform or a shape group transform.</summary>
internal sealed class LottieTransform
{
    public LottieValue Anchor { get; set; } = new() { Constant = [0, 0] };
    public LottieValue Position { get; set; } = new() { Constant = [0, 0] };
    public LottieValue Scale { get; set; } = new() { Constant = [100, 100] };
    public LottieValue Rotation { get; set; } = new() { Constant = [0] };
    public LottieValue? Opacity { get; set; }
}

/// <summary>A layer clipping mask.</summary>
internal sealed class LottieMask
{
    public bool Inverted { get; set; }
    public char Mode { get; set; } = 'a';
    public double Opacity { get; set; } = 100;
    public LottiePathValue Path { get; set; } = new();
}

/// <summary>A shape tree node: group, path, primitive, fill, stroke, trim or image.</summary>
internal sealed class LottieShape
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Hidden { get; set; }
    public int BlendMode { get; set; }
    public List<LottieShape> Items { get; set; } = [];
    public LottieTransform? Transform { get; set; }
    public LottiePathValue? Path { get; set; }
    public LottieValue? Size { get; set; }
    public LottieValue? Center { get; set; }
    public LottieValue? Roundness { get; set; }
    public LottieValue? Points { get; set; }
    public LottieValue? InnerRadius { get; set; }
    public LottieValue? OuterRadius { get; set; }
    public LottieValue? InnerRoundness { get; set; }
    public LottieValue? OuterRoundness { get; set; }
    public int StarType { get; set; }
    public LottieValue? Color { get; set; }
    public LottieValue? Opacity { get; set; }
    public LottieValue? Width { get; set; }
    public LottieValue? LineCap { get; set; }
    public LottieValue? LineJoin { get; set; }
    public LottieValue? MiterLimit { get; set; }
    public List<LottieValue>? Dashes { get; set; }
    public int FillRule { get; set; }
    public int GradientType { get; set; }
    public LottieValue? GradientStart { get; set; }
    public LottieValue? GradientEnd { get; set; }
    public LottieValue? GradientStops { get; set; }
    public int GradientStopCount { get; set; }
    public double? GradientHighlightLength { get; set; }
    public double? GradientHighlightAngle { get; set; }
    public LottieValue? TrimStart { get; set; }
    public LottieValue? TrimEnd { get; set; }
    public LottieValue? TrimOffset { get; set; }
    public int TrimMultiple { get; set; }
    public string? RefId { get; set; }
}

/// <summary>One layer of a Lottie composition or precomp.</summary>
internal sealed class LottieLayer
{
    public int Type { get; set; }
    public int Index { get; set; }
    public int Parent { get; set; }
    public string Name { get; set; } = "";
    public bool Hidden { get; set; }
    public double InPoint { get; set; }
    public double OutPoint { get; set; }
    public double StartTime { get; set; }
    public double TimeStretch { get; set; } = 1;
    public LottieTransform Transform { get; set; } = new();
    public List<LottieShape> Shapes { get; set; } = [];
    public List<LottieMask> Masks { get; set; } = [];
    public int MatteMode { get; set; }
    public int MatteParent { get; set; }
    public int BlendMode { get; set; }
    public string? RefId { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? EffectName { get; set; }
    /// <summary>Non-rendering "Pseudo/MDS Elastic Controller" effects: name to [amplitude, frequency, decay].</summary>
    public Dictionary<string, double[]> ElasticEffects { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Expressions { get; set; } = [];
    public LottieValue? TimeRemapFrame { get; set; }
}

/// <summary>An asset of a composition: either a precomp's layers or an embedded / relative image.</summary>
internal sealed class LottieAsset
{
    public string Id { get; set; } = "";
    public List<LottieLayer>? Layers { get; set; }
    public string? ImageData { get; set; }
    public string? ImagePath { get; set; }
    public string? ImageFileName { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>A parsed Lottie animation inside a .tgs file.</summary>
internal sealed class LottieComposition
{
    public int Width { get; set; }
    public int Height { get; set; }
    public double FrameRate { get; set; }
    public double InPoint { get; set; }
    public double OutPoint { get; set; }
    public List<LottieLayer> Layers { get; set; } = [];
    public Dictionary<string, LottieAsset> Assets { get; set; } = new(StringComparer.Ordinal);
    public int FrameCount => (int)Math.Ceiling(OutPoint - InPoint);
}
