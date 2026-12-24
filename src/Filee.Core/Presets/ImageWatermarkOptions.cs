namespace Filee.Core.Presets;

/// <summary>
/// Options for the independent "Watermark" tool (text watermark with live preview).
/// </summary>
public sealed class ImageWatermarkOptions
{
    public const int MinOpacity = 0;
    public const int MaxOpacity = 100;
    public const int MinRotation = 0;
    public const int MaxRotation = 360;
    public const int MinFontSize = 1;
    public const int MaxFontSize = 1000;
    public const int MinDensity = 1;
    public const int MaxDensity = 1000;

    /// <summary>Watermark text drawn on the image.</summary>
    public string Text { get; set; } = "irtech-tw";

    /// <summary>Font family name. Empty or null falls back to system default.</summary>
    public string FontFamily { get; set; } = "";

    /// <summary>Font size in pixels (1..1000).</summary>
    public int FontSize { get; set; } = 36;

    /// <summary>Bold font style.</summary>
    public bool Bold { get; set; }

    /// <summary>Italic font style.</summary>
    public bool Italic { get; set; }

    /// <summary>Hex colour string, e.g. #FFFFFF.</summary>
    public string Color { get; set; } = "#FFFFFF";

    /// <summary>Opacity in percent (0..100).</summary>
    public int Opacity { get; set; } = 10;

    /// <summary>Rotation angle in degrees (0..360).</summary>
    public int Rotation { get; set; } = 330;

    /// <summary>Horizontal margin in pixels.</summary>
    public int MarginX { get; set; } = 30;

    /// <summary>Vertical margin in pixels.</summary>
    public int MarginY { get; set; } = 30;

    /// <summary>Whether to tile/repeat the watermark across the image.</summary>
    public bool Repeat { get; set; } = true;

    /// <summary>Columns when Repeat is true (1..1000).</summary>
    public int DensityX { get; set; } = 5;

    /// <summary>Rows when Repeat is true (1..1000).</summary>
    public int DensityY { get; set; } = 5;

    public ImageWatermarkOptions Clone() => (ImageWatermarkOptions)MemberwiseClone();

    public ImageWatermarkOptions Clamped() => new()
    {
        Text = Text ?? "",
        FontFamily = FontFamily ?? "",
        FontSize = Math.Clamp(FontSize, MinFontSize, MaxFontSize),
        Bold = Bold,
        Italic = Italic,
        Color = string.IsNullOrWhiteSpace(Color) ? "#FFFFFF" : Color.Trim(),
        Opacity = Math.Clamp(Opacity, MinOpacity, MaxOpacity),
        Rotation = ((Rotation % 360) + 360) % 360,
        MarginX = Math.Max(0, MarginX),
        MarginY = Math.Max(0, MarginY),
        Repeat = Repeat,
        DensityX = Math.Clamp(DensityX, MinDensity, MaxDensity),
        DensityY = Math.Clamp(DensityY, MinDensity, MaxDensity),
    };
}
