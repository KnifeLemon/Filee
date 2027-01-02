// Reads the pass.json of an Apple Wallet pass, applies the pass.strings table of the best matching localization
// folder, chooses the localized images and formats field values for display. Unknown JSON keys are ignored; a file
// that is missing pass.json, is not JSON or names no pass style is refused with a clear message.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.PkPass;

/// <summary>Turns a .pkpass package into a <see cref="PkPassFile"/>.</summary>
internal static class PkPassReader
{
    private static readonly string[] ImageBases = ["logo", "strip", "background", "thumbnail", "footer", "icon"];
    private static readonly string[] ImageScales = ["@3x", "@2x", ""];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    static PkPassReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// Reads <paramref name="path"/>, localizing for <paramref name="culture"/> (or the app's UI culture by default) and
    /// formatting dates and numbers for it too (or the computer's regional culture by default).
    /// </summary>
    public static PkPassFile Read(string path, CultureInfo? culture = null, ILogger? logger = null)
    {
        var formatCulture = culture ?? CultureInfo.CurrentCulture;
        var localizationCulture = culture ?? (CultureInfo.CurrentUICulture.Name.Length > 0 ? CultureInfo.CurrentUICulture : formatCulture);
        using var package = new PkPassPackage(path);
        var json = package.Read("pass.json", PkPassPackage.MaxPassJsonBytes)
                   ?? throw new InvalidDataException("The file is not an Apple Wallet pass: pass.json is missing.");
        JsonDocument document;
        try
        {
            var jsonBytes = json.AsMemory();
            if (jsonBytes.Length >= 3 && jsonBytes.Span[0] == 0xEF && jsonBytes.Span[1] == 0xBB && jsonBytes.Span[2] == 0xBF)
                jsonBytes = jsonBytes[3..];
            document = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The pass.json is not valid JSON. The pass may be damaged. {ex.Message}", ex);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("The pass.json is not an Apple Wallet pass: its root is not a JSON object.");
            var (style, styleName, styleObject) = FindStyle(root)
                ?? throw new InvalidDataException("The pass.json has no pass style (boardingPass, coupon, eventTicket, storeCard or generic).");
            var (localization, strings) = LoadStrings(package, localizationCulture);
            string L(string? text) => text is null ? "" : strings.TryGetValue(text, out var translated) ? translated : text;
            string? LN(string? text) => text is null ? null : strings.TryGetValue(text, out var translated) ? translated : text;
            var background = PkPassColor.Parse(String(root, "backgroundColor"), PkPassColor.White);
            var foreground = PkPassColor.Parse(String(root, "foregroundColor"), background.Luminance < 0.45 ? PkPassColor.White : PkPassColor.Black);
            var label = PkPassColor.Parse(String(root, "labelColor"), foreground);
            var organization = L(String(root, "organizationName"));
            var description = L(String(root, "description"));
            if (string.IsNullOrWhiteSpace(description))
                description = string.IsNullOrWhiteSpace(organization) ? "Apple Wallet pass" : organization;
            var barcodes = ParseBarcodes(root, LN);
            return new PkPassFile
            {
                Description = description,
                OrganizationName = organization,
                LogoText = NullIfEmpty(LN(String(root, "logoText"))),
                SerialNumber = NullIfEmpty(String(root, "serialNumber")),
                PassTypeIdentifier = NullIfEmpty(String(root, "passTypeIdentifier")),
                TeamIdentifier = NullIfEmpty(String(root, "teamIdentifier")),
                Style = style,
                TransitType = style == PkPassStyle.BoardingPass ? String(styleObject, "transitType") : null,
                BackgroundColor = background,
                ForegroundColor = foreground,
                LabelColor = label,
                HeaderFields = ParseFields(styleObject, "headerFields", L, formatCulture),
                PrimaryFields = ParseFields(styleObject, "primaryFields", L, formatCulture),
                SecondaryFields = ParseFields(styleObject, "secondaryFields", L, formatCulture),
                AuxiliaryFields = [.. ParseFields(styleObject, "auxiliaryFields", L, formatCulture), .. ParseFields(styleObject, "additionalInfoFields", L, formatCulture)],
                BackFields = ParseFields(styleObject, "backFields", L, formatCulture),
                Barcodes = barcodes,
                Nfc = ParseNfc(root, L),
                RelevantDate = ParseDate(String(root, "relevantDate")),
                ExpirationDate = ParseDate(String(root, "expirationDate")),
                Voided = Bool(root, "voided") ?? false,
                Images = ReadImages(package, localization, logger),
                Localization = localization,
            };
        }
    }

    private static (PkPassStyle Style, string Name, JsonElement Element)? FindStyle(JsonElement root)
    {
        (string Key, PkPassStyle Style)[] candidates =
        [
            ("boardingPass", PkPassStyle.BoardingPass),
            ("coupon", PkPassStyle.Coupon),
            ("eventTicket", PkPassStyle.EventTicket),
            ("storeCard", PkPassStyle.StoreCard),
            ("generic", PkPassStyle.Generic),
            ("posterEventTicket", PkPassStyle.EventTicket),
            ("posterGeneric", PkPassStyle.Generic),
        ];
        foreach (var (key, style) in candidates)
        {
            if (root.TryGetProperty(key, out var element) && element.ValueKind == JsonValueKind.Object)
                return (style, key, element);
        }
        return null;
    }

    private static (string? Localization, IReadOnlyDictionary<string, string> Strings) LoadStrings(PkPassPackage package, CultureInfo culture)
    {
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in package.Names)
        {
            var slash = name.IndexOf('/');
            if (slash <= 0)
                continue;
            var folder = name[..slash];
            if (folder.EndsWith(".lproj", StringComparison.OrdinalIgnoreCase))
                folders.TryAdd(folder[..^6], folder);
        }
        if (folders.Count == 0)
            return (null, new Dictionary<string, string>(StringComparer.Ordinal));
        for (var current = culture; current is not null && current.Name.Length > 0; current = current.Parent)
            if (folders.TryGetValue(current.Name, out var folder))
                return (current.Name, ReadTable(package, folder));
        // Chinese locales often name their folder by script (zh-Hans / zh-Hant) while the system culture says zh-CN or
        // zh-TW; match the script when no exact or parent tag found.
        if (culture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            var traditional = culture.Name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
                || culture.Name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
                || culture.Name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase);
            string[] tags = traditional ? ["zh-Hant", "zh-TW", "zh-HK"] : ["zh-Hans", "zh-CN", "zh-SG"];
            foreach (var tag in tags)
                if (folders.TryGetValue(tag, out var folder))
                    return (tag, ReadTable(package, folder));
        }
        return (null, new Dictionary<string, string>(StringComparer.Ordinal));

        static IReadOnlyDictionary<string, string> ReadTable(PkPassPackage package, string folder)
        {
            var bytes = package.Read($"{folder}/pass.strings", PkPassPackage.MaxStringsBytes);
            return bytes is null ? new Dictionary<string, string>(StringComparer.Ordinal) : PkPassStrings.Parse(bytes);
        }
    }

    private static IReadOnlyDictionary<string, byte[]> ReadImages(PkPassPackage package, string? localization, ILogger? logger)
    {
        var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var prefix = localization is null ? null : $"{localization}.lproj/";
        foreach (var basis in ImageBases)
        {
            byte[]? bytes = null;
            if (prefix is not null)
                bytes = FindImage(package, prefix, basis);
            bytes ??= FindImage(package, "", basis);
            if (bytes is null)
                continue;
            if (bytes.Length == 0)
            {
                logger?.LogWarning("The pass image {Image} is empty and is left out.", basis);
                continue;
            }
            images[basis] = bytes;
        }
        return images;
    }

    private static byte[]? FindImage(PkPassPackage package, string prefix, string basis)
    {
        foreach (var scale in ImageScales)
            foreach (var extension in ImageExtensions)
            {
                var name = $"{prefix}{basis}{scale}{extension}";
                if (package.Has(name))
                    return package.Read(name, PkPassPackage.MaxImageBytes);
            }
        return null;
    }

    private static IReadOnlyList<PkPassField> ParseFields(JsonElement style, string property, Func<string?, string> localize, CultureInfo culture)
    {
        if (!style.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
            return [];
        var fields = new List<PkPassField>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var key = String(item, "key") ?? "";
            var label = localize(String(item, "label"));
            var dateStyle = DateStyle(item, "dateStyle");
            var timeStyle = DateStyle(item, "timeStyle");
            var numberStyle = NumberStyle(item, "numberStyle");
            var currency = String(item, "currencyCode");
            var relative = Bool(item, "isRelative") ?? false;
            var ignoreTimeZone = (Bool(item, "ignoresTimeZone") ?? Bool(item, "ignoreTimeZone")) ?? false;
            string value;
            string? link = null;
            if (String(item, "attributedValue") is { } attributed)
            {
                var text = PkPassValueFormat.Attributed(localize(attributed));
                value = text.Text;
                link = text.Link;
            }
            else if (item.TryGetProperty("value", out var raw))
            {
                if (raw.ValueKind == JsonValueKind.String && PkPassValueFormat.LooksLikeMarkup(raw.GetString()!))
                {
                    var text = PkPassValueFormat.Attributed(localize(raw.GetString()!));
                    value = text.Text;
                    link = text.Link;
                }
                else
                {
                    value = raw.ValueKind switch
                    {
                        JsonValueKind.String => FormatStringValue(raw.GetString()!, localize, dateStyle, timeStyle, relative, ignoreTimeZone, culture),
                        JsonValueKind.Number when raw.TryGetDecimal(out var number) => PkPassValueFormat.Number(number, numberStyle, currency, culture),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => "",
                    };
                }
            }
            else
                value = "";
            if (label.Length == 0 && value.Length == 0 && link is null)
                continue;
            var alignment = String(item, "textAlignment") switch
            {
                "PKTextAlignmentLeft" => PkPassTextAlignment.Left,
                "PKTextAlignmentCenter" => PkPassTextAlignment.Center,
                "PKTextAlignmentRight" => PkPassTextAlignment.Right,
                _ => PkPassTextAlignment.Natural,
            };
            fields.Add(new PkPassField(key, label, value, link, alignment));
        }
        return fields;
    }

    private static string FormatStringValue(string raw, Func<string?, string> localize, PkPassDateStyle dateStyle, PkPassDateStyle timeStyle,
        bool relative, bool ignoreTimeZone, CultureInfo culture) =>
        PkPassValueFormat.Date(raw, dateStyle, timeStyle, relative, ignoreTimeZone, culture) ?? localize(raw);

    private static IReadOnlyList<PkPassBarcode> ParseBarcodes(JsonElement root, Func<string?, string?> localizeAlt)
    {
        var list = new List<PkPassBarcode>();
        if (root.TryGetProperty("barcodes", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
                if (ParseBarcode(item, localizeAlt) is { } barcode)
                    list.Add(barcode);
        }
        if (list.Count == 0 && root.TryGetProperty("barcode", out var legacy) && legacy.ValueKind == JsonValueKind.Object
            && ParseBarcode(legacy, localizeAlt) is { } old)
            list.Add(old);
        return list;
    }

    private static PkPassBarcode? ParseBarcode(JsonElement item, Func<string?, string?> localize)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        if (String(item, "format") is not { Length: > 0 } format || String(item, "message") is not { } message)
            return null;
        var encoding = String(item, "messageEncoding") ?? "iso-8859-1";
        var kind = format switch
        {
            "PKBarcodeFormatQR" => PkPassBarcodeKind.Qr,
            "PKBarcodeFormatPDF417" => PkPassBarcodeKind.Pdf417,
            "PKBarcodeFormatAztec" => PkPassBarcodeKind.Aztec,
            "PKBarcodeFormatCode128" => PkPassBarcodeKind.Code128,
            "PKBarcodeFormatCode39" => PkPassBarcodeKind.Code39,
            "PKBarcodeFormatCodabar" => PkPassBarcodeKind.Codabar,
            "PKBarcodeFormatEAN13" => PkPassBarcodeKind.Ean13,
            "PKBarcodeFormatI2of5" => PkPassBarcodeKind.I2of5,
            _ => PkPassBarcodeKind.Unknown,
        };
        return new PkPassBarcode(format, kind, message, EncodeMessage(message, encoding), NullIfEmpty(localize(String(item, "altText"))));
    }

    private static byte[] EncodeMessage(string message, string encoding)
    {
        var name = encoding.Trim().ToLowerInvariant();
        if (name is "iso-8859-1" or "iso8859-1" or "latin1" or "latin-1" or "iso_8859-1")
            return Encoding.Latin1.GetBytes(message);
        if (name is "utf-8" or "utf8")
            return Encoding.UTF8.GetBytes(message);
        if (name is "us-ascii" or "ascii")
            return Encoding.ASCII.GetBytes(message);
        if (name is "utf-16" or "utf16" or "utf-16le" or "unicode")
            return Encoding.Unicode.GetBytes(message);
        if (name is "utf-16be")
            return Encoding.BigEndianUnicode.GetBytes(message);
        try
        {
            return Encoding.GetEncoding(encoding).GetBytes(message);
        }
        catch (ArgumentException)
        {
            return Encoding.Latin1.GetBytes(message);
        }
    }

    private static PkPassNfc? ParseNfc(JsonElement root, Func<string?, string> localize)
    {
        if (!root.TryGetProperty("nfc", out var nfc) || nfc.ValueKind != JsonValueKind.Object)
            return null;
        var message = localize(String(nfc, "message"));
        return message.Length == 0 ? null : new PkPassNfc(message, Bool(nfc, "requiresAuthentication") ?? false);
    }

    private static PkPassDateStyle DateStyle(JsonElement item, string property) => String(item, property) switch
    {
        "PKDateStyleShort" => PkPassDateStyle.Short,
        "PKDateStyleMedium" => PkPassDateStyle.Medium,
        "PKDateStyleLong" => PkPassDateStyle.Long,
        "PKDateStyleFull" => PkPassDateStyle.Full,
        _ => PkPassDateStyle.None,
    };

    private static PkPassNumberStyle NumberStyle(JsonElement item, string property) => String(item, property) switch
    {
        "PKNumberStyleDecimal" => PkPassNumberStyle.Decimal,
        "PKNumberStylePercent" => PkPassNumberStyle.Percent,
        "PKNumberStyleScientific" => PkPassNumberStyle.Scientific,
        "PKNumberStyleSpellOut" => PkPassNumberStyle.SpellOut,
        _ => PkPassNumberStyle.None,
    };

    private static DateTimeOffset? ParseDate(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var value) ? value : null;

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Bool(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;
}
