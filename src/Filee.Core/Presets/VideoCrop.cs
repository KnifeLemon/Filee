// "Crop video" (#830): the frame of a video cut to an aspect ratio, centred, or to the picture inside its black bars
// (MediaOptions.CropFrame). FFmpeg does the cutting (MediaEncoding.CropFilter) and the video is encoded again, or its
// edges are only hidden and it is copied (MediaOptions.CropWithoutEncoding).

namespace Filee.Core.Presets;

/// <summary>The frames "Crop video" can cut a video to (<see cref="MediaOptions.CropFrame"/>).</summary>
public static class VideoCrop
{
    /// <summary>The picture inside the black bars, found by FFmpeg's <c>cropdetect</c>.</summary>
    public const string Auto = "auto";

    /// <summary>
    /// The ratios offered, landscape and portrait, as "width:height". 4:5 is the portrait post of Instagram and Facebook
    /// feeds and carousels (#1602).
    /// </summary>
    public static IReadOnlyList<string> Ratios { get; } = ["16:9", "9:16", "4:3", "3:4", "5:4", "4:5", "1:1", "21:9", "9:21"];

    /// <summary>
    /// Where a ratio crop keeps its box in the frame (<see cref="MediaOptions.CropPosition"/>): empty is the centre. Only
    /// the axis with room to spare moves, so cutting 16:9 to 4:5 has horizontal room only and "top" there is the centre.
    /// </summary>
    public static IReadOnlyList<string> Positions { get; } =
        ["", "top", "bottom", "left", "right", "top-left", "top-right", "bottom-left", "bottom-right"];

    /// <summary>
    /// Reads a position of <see cref="Positions"/> as the share of the spare room the box moves by, 0 (left or top), 0.5
    /// or 1 (right or bottom), across and down. False for anything else, which the converter treats as the centre.
    /// </summary>
    public static bool TryParsePosition(string? position, out double fx, out double fy)
    {
        (fx, fy) = (0.5, 0.5);
        switch (position)
        {
            case "": return true;
            case "top": fy = 0; return true;
            case "bottom": fy = 1; return true;
            case "left": fx = 0; return true;
            case "right": fx = 1; return true;
            case "top-left": (fx, fy) = (0, 0); return true;
            case "top-right": (fx, fy) = (1, 0); return true;
            case "bottom-left": (fx, fy) = (0, 1); return true;
            case "bottom-right": (fx, fy) = (1, 1); return true;
            default: return false;
        }
    }

    /// <summary>
    /// Where a box starts on one axis: <paramref name="fraction"/> of the <paramref name="room"/> left over, rounded down
    /// to an even number (the video's chroma is halved), so the box never leaves the frame.
    /// </summary>
    public static int Offset(int room, double fraction) => (int)(Math.Max(room, 0) * fraction) & ~1;

    /// <summary>
    /// Reads a "width:height" ratio such as "16:9"; false for <see cref="Auto"/>, an empty value and anything that isn't
    /// two whole numbers from 1 to 100.
    /// </summary>
    public static bool TryParseRatio(string? frame, out int width, out int height)
    {
        width = height = 0;
        var parts = frame?.Split(':');
        return parts is [var w, var h]
            && int.TryParse(w, out width) && int.TryParse(h, out height)
            && width is >= 1 and <= 100 && height is >= 1 and <= 100;
    }

    /// <summary>
    /// The format a crop of <paramref name="source"/> (a format id) is saved in for "same as source": MP4 for VOB and DV,
    /// whose fixed frame sizes would stretch the cropped picture back to the whole frame.
    /// </summary>
    public static string TargetFor(string source) => source is "vob" or "dv" ? "mp4" : source;

    /// <summary>True when <paramref name="frame"/> crops anything: <see cref="Auto"/> or a ratio.</summary>
    public static bool Crops(string? frame) => frame == Auto || TryParseRatio(frame, out _, out _);
}
