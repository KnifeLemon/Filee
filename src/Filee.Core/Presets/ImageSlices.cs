// Options of "Slice into pictures" (#1701): cutting a tall picture into PNG tiles of one aspect ratio, padding the
// last one with a background colour so every tile has the exact ratio. Stored per preset in ImageOptions.Slices so an
// older Filee skips the field and keeps converting as it always did.

using System.Globalization;
using System.Text.Json.Serialization;

namespace Filee.Core.Presets;

/// <summary>Per-preset options for slicing a rendered page or tall picture into tiles.</summary>
public sealed class ImageSlicesOptions
{
    /// <summary>The six ratios offered by the built-in "Web page slices" presets (#1701).</summary>
    public static readonly IReadOnlyList<string> Ratios = ["2.35:1", "16:9", "9:16", "4:3", "3:4", "1:1"];

    /// <summary>Fewest tiles a preset may ask for.</summary>
    public const int MinMaxTiles = 1;

    /// <summary>Default and highest tile limit (the proposed behaviour of #1701).</summary>
    public const int DefaultMaxTiles = 40;
    public const int MaxMaxTiles = 40;

    /// <summary>Range of the optional pre-scale of the source picture, in percent.</summary>
    public const int MinScalePercent = 25;
    public const int MaxScalePercent = 400;

    /// <summary>Highest overlap between consecutive tiles, in percent of a tile's height.</summary>
    public const int MaxOverlapPercent = 25;

    /// <summary>Tile width-to-height ratio, e.g. <c>"16:9"</c>, <c>"9:16"</c> or <c>"2.35:1"</c>.</summary>
    public string Ratio { get; set; } = "16:9";

    /// <summary>Colour of the padding below the last tile, <c>#RGB</c> or <c>#RRGGBB</c>.</summary>
    public string Background { get; set; } = "#FFFFFF";

    /// <summary>Refuse a picture that would need more than this many tiles (<see cref="MaxMaxTiles"/> at most).</summary>
    public int MaxTiles { get; set; } = DefaultMaxTiles;

    /// <summary>Overlap of consecutive tiles in percent of a tile's height, 0 to <see cref="MaxOverlapPercent"/>.</summary>
    public int OverlapPercent { get; set; }

    /// <summary>Optional scale of the picture before slicing, in percent (100 = as it is).</summary>
    public int ScalePercent { get; set; } = 100;

    /// <summary>
    /// When a browser renders the page, its viewport width in CSS pixels (the proposed default for #1701:
    /// 1138, matching a 2560 × 1440 display at 150 % scaling). Ignored when slicing an ordinary picture.
    /// </summary>
    public int ViewportWidth { get; set; } = 1138;

    /// <summary>Browser device pixel ratio, 1 to 3 (1.5 by default).</summary>
    public double DeviceScale { get; set; } = 1.5;

    /// <summary>Browser page zoom in percent (150 by default).</summary>
    public int PageZoom { get; set; } = 150;

    /// <summary><see cref="MaxTiles"/> within its limits, also safe in a hand-edited preset file.</summary>
    [JsonIgnore]
    public int EffectiveMaxTiles => Math.Clamp(MaxTiles, MinMaxTiles, MaxMaxTiles);

    [JsonIgnore]
    public int EffectiveOverlapPercent => Math.Clamp(OverlapPercent, 0, MaxOverlapPercent);

    [JsonIgnore]
    public int EffectiveScalePercent => Math.Clamp(ScalePercent, MinScalePercent, MaxScalePercent);

    [JsonIgnore]
    public int EffectiveViewportWidth => Math.Clamp(ViewportWidth, 320, 4096);

    [JsonIgnore]
    public double EffectiveDeviceScale => Math.Clamp(DeviceScale, 1, 3);

    [JsonIgnore]
    public int EffectivePageZoom => Math.Clamp(PageZoom, 50, 300);

    /// <summary><see cref="Background"/> or white when the field is blank or invalid.</summary>
    [JsonIgnore]
    public string EffectiveBackground => IsHexColour(Background) ? Background!.Trim() : "#FFFFFF";

    /// <summary>Whether <paramref name="value"/> is an HTML hex colour of three, six or eight digits.</summary>
    public static bool IsHexColour(string? value)
    {
        if (value is null)
            return false;
        var hex = value.Trim();
        if (hex.Length is not (4 or 7 or 9) || hex[0] != '#')
            return false;
        for (var i = 1; i < hex.Length; i++)
            if (!Uri.IsHexDigit(hex[i]))
                return false;
        return true;
    }

    /// <summary>Parses a width:height ratio (both parts positive, a decimal part allowed: <c>2.35:1</c>).</summary>
    public static bool TryParseRatio(string? ratio, out double widthOverHeight)
    {
        widthOverHeight = 0;
        if (ratio is null)
            return false;
        var parts = ratio.Trim().Split(':');
        if (parts.Length != 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var width)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
            || !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return false;
        widthOverHeight = width / height;
        return double.IsFinite(widthOverHeight) && widthOverHeight > 0;
    }

    public ImageSlicesOptions Clone() => (ImageSlicesOptions)MemberwiseClone();
}
