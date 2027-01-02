// The data read from an Apple Wallet pass: its style and fields, colours, images, barcodes, NFC payload and the
// locale that was applied. Values are already localized and formatted (dates, numbers, currency) for the reader's
// culture, so the renderers and document writers only place text.

using System.Globalization;

namespace Filee.Engines.PkPass;

/// <summary>The five pass styles of the Wallet pass format.</summary>
internal enum PkPassStyle
{
    BoardingPass,
    Coupon,
    EventTicket,
    StoreCard,
    Generic,
}

/// <summary>Alignment of a field on the pass.</summary>
internal enum PkPassTextAlignment
{
    Natural,
    Left,
    Center,
    Right,
}

/// <summary>Date part formatting of a field.</summary>
internal enum PkPassDateStyle
{
    None,
    Short,
    Medium,
    Long,
    Full,
}

/// <summary>Number formatting of a field.</summary>
internal enum PkPassNumberStyle
{
    None,
    Decimal,
    Percent,
    Scientific,
    SpellOut,
}

/// <summary>An RGB colour of the pass.</summary>
internal readonly record struct PkPassColor(byte R, byte G, byte B)
{
    public static readonly PkPassColor White = new(255, 255, 255);
    public static readonly PkPassColor Black = new(0, 0, 0);

    /// <summary>Parses <c>rgb(r,g,b)</c>, <c>#rrggbb</c> or <c>#rgb</c>; other text keeps <paramref name="fallback"/>.</summary>
    public static PkPassColor Parse(string? text, PkPassColor fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
            return fallback;
        var value = text.Trim();
        if (value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
        {
            var parts = value[4..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var g)
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
                return new((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255));
            return fallback;
        }
        if (value.StartsWith('#'))
        {
            var hex = value[1..];
            if (hex.Length == 3 && ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var shortHex))
            {
                var r = (shortHex >> 8 & 0xF) * 17;
                var g = (shortHex >> 4 & 0xF) * 17;
                var b = (shortHex & 0xF) * 17;
                return new((byte)r, (byte)g, (byte)b);
            }
            if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexValue))
                return new((byte)(hexValue >> 16), (byte)(hexValue >> 8), (byte)hexValue);
        }
        return fallback;
    }

    /// <summary>The colour as <c>#RRGGBB</c>.</summary>
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>Relative luminance (sRGB, 0 dark to 1 light) for picking a readable text colour.</summary>
    public double Luminance
    {
        get
        {
            static double Linear(byte c)
            {
                var v = c / 255.0;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
        }
    }
}

/// <summary>One field on the front or the back of the pass.</summary>
/// <param name="Key">Stable field key from pass.json.</param>
/// <param name="Label">Localized label (empty when the field has none).</param>
/// <param name="Value">Displayed, localized and formatted value; an attributedValue is reduced to its text.</param>
/// <param name="Link">URL of the first link in an attributedValue, if any.</param>
/// <param name="Alignment">The field's alignment; Natural is resolved by the layout.</param>
internal sealed record PkPassField(string Key, string Label, string Value, string? Link, PkPassTextAlignment Alignment);

/// <summary>Barcode formats a Wallet pass can ask for.</summary>
internal enum PkPassBarcodeKind
{
    Qr,
    Pdf417,
    Aztec,
    Code128,
    Code39,
    Codabar,
    Ean13,
    I2of5,
    Unknown,
}

/// <summary>A barcode of the pass: its format, bytes, text and optional human-readable line.</summary>
/// <param name="Format">The original PKBarcodeFormat value.</param>
/// <param name="Kind">The barcode family.</param>
/// <param name="Message">The message string (for display and as text fallback).</param>
/// <param name="Bytes">The message bytes after applying messageEncoding.</param>
/// <param name="AltText">Optional human-readable text shown with the barcode.</param>
internal sealed record PkPassBarcode(string Format, PkPassBarcodeKind Kind, string Message, byte[] Bytes, string? AltText)
{
    /// <summary>A short human label for the format ("QR", "PDF417", "Aztec", "Code 128", ...).</summary>
    public string KindName => Kind switch
    {
        PkPassBarcodeKind.Qr => "QR",
        PkPassBarcodeKind.Pdf417 => "PDF417",
        PkPassBarcodeKind.Aztec => "Aztec",
        PkPassBarcodeKind.Code128 => "Code 128",
        PkPassBarcodeKind.Code39 => "Code 39",
        PkPassBarcodeKind.Codabar => "Codabar",
        PkPassBarcodeKind.Ean13 => "EAN-13",
        PkPassBarcodeKind.I2of5 => "Interleaved 2 of 5",
        _ => Format.StartsWith("PKBarcodeFormat", StringComparison.OrdinalIgnoreCase) ? Format["PKBarcodeFormat".Length..] : Format,
    };
}

/// <summary>An optional NFC payload.</summary>
internal sealed record PkPassNfc(string Message, bool RequiresAuthentication);

/// <summary>Everything read from a pass package, ready to draw or write into a document.</summary>
internal sealed class PkPassFile
{
    public required string Description { get; init; }
    public string OrganizationName { get; init; } = "";
    public string? LogoText { get; init; }
    public string? SerialNumber { get; init; }
    public string? PassTypeIdentifier { get; init; }
    public string? TeamIdentifier { get; init; }
    public PkPassStyle Style { get; init; }
    public string? TransitType { get; init; }
    public PkPassColor BackgroundColor { get; init; } = PkPassColor.White;
    public PkPassColor ForegroundColor { get; init; } = PkPassColor.Black;
    public PkPassColor LabelColor { get; init; } = PkPassColor.Black;
    public IReadOnlyList<PkPassField> HeaderFields { get; init; } = [];
    public IReadOnlyList<PkPassField> PrimaryFields { get; init; } = [];
    public IReadOnlyList<PkPassField> SecondaryFields { get; init; } = [];
    public IReadOnlyList<PkPassField> AuxiliaryFields { get; init; } = [];
    public IReadOnlyList<PkPassField> BackFields { get; init; } = [];
    public IReadOnlyList<PkPassBarcode> Barcodes { get; init; } = [];
    public PkPassNfc? Nfc { get; init; }
    public DateTimeOffset? RelevantDate { get; init; }
    public DateTimeOffset? ExpirationDate { get; init; }
    public bool Voided { get; init; }

    /// <summary>Decoded images by base name ("logo", "strip", "background", "thumbnail", "footer", "icon").</summary>
    public IReadOnlyDictionary<string, byte[]> Images { get; init; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The localization folder that was applied ("fr", "zh-Hans"), or null for the pass's own text.</summary>
    public string? Localization { get; init; }

    /// <summary>The user-facing fields on the front of the pass, in display order.</summary>
    public IEnumerable<PkPassField> FrontFields => HeaderFields.Concat(PrimaryFields).Concat(SecondaryFields).Concat(AuxiliaryFields);

    /// <summary>A readable label for the pass style.</summary>
    public string StyleName => Style switch
    {
        PkPassStyle.BoardingPass => TransitType switch
        {
            "PKTransitTypeAir" => "Boarding pass (air)",
            "PKTransitTypeBoat" => "Boarding pass (boat)",
            "PKTransitTypeBus" => "Boarding pass (bus)",
            "PKTransitTypeTrain" => "Boarding pass (train)",
            _ => "Boarding pass",
        },
        PkPassStyle.Coupon => "Coupon",
        PkPassStyle.EventTicket => "Event ticket",
        PkPassStyle.StoreCard => "Store card",
        _ => "Generic pass",
    };
}
