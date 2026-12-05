// A preset's Camera RAW settings (#1551): how a camera RAW file is turned into a picture. LibRaw (through ImageMagick)
// takes only the white balance and the demosaicing; Filee applies every other setting to the decoded picture.

using System.Text.Json.Serialization;

namespace Filee.Core.Presets;

/// <summary>Which picture a camera RAW file gives (<see cref="RawDevelopOptions.Picture"/>).</summary>
public enum RawPicture
{
    /// <summary>The RAW data, decoded and developed with the preset's settings.</summary>
    Develop,

    /// <summary>
    /// The JPEG the camera saved inside the file, when it is about the RAW picture's size; otherwise the RAW data is
    /// developed.
    /// </summary>
    CameraJpeg,
}

/// <summary>The white balance LibRaw decodes with (<see cref="RawDevelopOptions.WhiteBalance"/>).</summary>
public enum RawWhiteBalance
{
    /// <summary>The camera's, as the picture was taken.</summary>
    AsShot,

    /// <summary>LibRaw's own, worked out from the picture.</summary>
    Auto,
}

/// <summary>How LibRaw rebuilds full colour from the sensor (<see cref="RawDevelopOptions.Demosaic"/>).</summary>
public enum RawDemosaic
{
    /// <summary>Adaptive homogeneity-directed: LibRaw's default and Filee's until now.</summary>
    Ahd,
    Linear,
    Vng,
    Ppg,
    Dcb,
    Dht,
    ModifiedAhd,
}

/// <summary>
/// The Camera RAW card's settings. The defaults change nothing (<see cref="IsNeutral"/>): a picture comes out as it did
/// before the settings existed.
/// </summary>
public sealed class RawDevelopOptions
{
    /// <summary>Largest exposure change, in stops either way.</summary>
    public const double MaxExposure = 3;

    /// <summary>Largest value of the sliders that go both ways (temperature, tint, tone, saturation).</summary>
    public const int MaxAdjust = 100;

    /// <summary>Largest sharpening and noise reduction.</summary>
    public const int MaxDetail = 100;

    [JsonConverter(typeof(LenientEnumJsonConverter<RawPicture>))]
    public RawPicture Picture { get; set; }

    [JsonConverter(typeof(LenientEnumJsonConverter<RawWhiteBalance>))]
    public RawWhiteBalance WhiteBalance { get; set; }

    /// <summary>
    /// Warmer (above 0) or cooler, after decoding, −<see cref="MaxAdjust"/> to <see cref="MaxAdjust"/>.
    /// </summary>
    public int Temperature { get; set; }

    /// <summary>More magenta (above 0) or green, after decoding.</summary>
    public int Tint { get; set; }

    /// <summary>Brighter or darker, in stops (EV), −<see cref="MaxExposure"/> to <see cref="MaxExposure"/>.</summary>
    public double Exposure { get; set; }

    public int Contrast { get; set; }

    public int Highlights { get; set; }

    public int Shadows { get; set; }

    public int Whites { get; set; }

    public int Blacks { get; set; }

    public int Saturation { get; set; }

    /// <summary>0 (none) to <see cref="MaxDetail"/>.</summary>
    public int Sharpening { get; set; }

    /// <summary>0 (none) to <see cref="MaxDetail"/>.</summary>
    public int NoiseReduction { get; set; }

    [JsonConverter(typeof(LenientEnumJsonConverter<RawDemosaic>))]
    public RawDemosaic Demosaic { get; set; }

    /// <summary>True when the settings change nothing: the picture is decoded as before they existed.</summary>
    [JsonIgnore]
    public bool IsNeutral =>
        Picture == RawPicture.Develop && WhiteBalance == RawWhiteBalance.AsShot && Demosaic == RawDemosaic.Ahd
        && Exposure == 0 && Temperature == 0 && Tint == 0 && Contrast == 0 && Highlights == 0 && Shadows == 0
        && Whites == 0 && Blacks == 0 && Saturation == 0 && Sharpening == 0 && NoiseReduction == 0;

    public RawDevelopOptions Clone() => (RawDevelopOptions)MemberwiseClone();

    /// <summary>
    /// Every number within its range (exposure in hundredths of a stop, none when it isn't a number) and every choice
    /// one this Filee knows (a hand-edited file can hold anything).
    /// </summary>
    public RawDevelopOptions Clamped()
    {
        var copy = Clone();
        copy.Picture = Enum.IsDefined(Picture) ? Picture : RawPicture.Develop;
        copy.WhiteBalance = Enum.IsDefined(WhiteBalance) ? WhiteBalance : RawWhiteBalance.AsShot;
        copy.Demosaic = Enum.IsDefined(Demosaic) ? Demosaic : RawDemosaic.Ahd;
        copy.Exposure = double.IsFinite(Exposure) ? Math.Round(Math.Clamp(Exposure, -MaxExposure, MaxExposure), 2) : 0;
        copy.Temperature = Adjust(Temperature);
        copy.Tint = Adjust(Tint);
        copy.Contrast = Adjust(Contrast);
        copy.Highlights = Adjust(Highlights);
        copy.Shadows = Adjust(Shadows);
        copy.Whites = Adjust(Whites);
        copy.Blacks = Adjust(Blacks);
        copy.Saturation = Adjust(Saturation);
        copy.Sharpening = Math.Clamp(Sharpening, 0, MaxDetail);
        copy.NoiseReduction = Math.Clamp(NoiseReduction, 0, MaxDetail);
        return copy;
    }

    private static int Adjust(int value) => Math.Clamp(value, -MaxAdjust, MaxAdjust);
}
