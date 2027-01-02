// Apple Wallet pass reader tests: pass.json parsing and styles, localization (.strings in UTF-16 and UTF-8, localized
// images), field value formatting, barcodes and NFC, package limits, malformed files and path traversal entries.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Engines.PkPass;

namespace Filee.Engines.Tests;

public class PkPassReaderTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Fact]
    public void Reads_fields_colours_barcodes_nfc_and_dates_of_a_boarding_pass()
    {
        var path = new PkPassBuilder().WithJson("""
            {
              "formatVersion": 1, "passTypeIdentifier": "pass.test.air", "serialNumber": "SN-1", "teamIdentifier": "TEAM123456",
              "organizationName": "Example Air", "description": "Flight pass", "logoText": "Example Air",
              "backgroundColor": "rgb(10, 20, 30)", "foregroundColor": "#ffffff", "labelColor": "rgb(200, 210, 255)",
              "relevantDate": "2027-05-10T10:30:00+02:00", "expirationDate": "2027-05-11T10:30:00+02:00", "voided": true,
              "barcodes": [
                {"format": "PKBarcodeFormatQR", "message": "Café-1", "messageEncoding": "iso-8859-1", "altText": "Cafe 1"},
                {"format": "PKBarcodeFormatPDF417", "message": "M1/DOE", "messageEncoding": "utf-8"}
              ],
              "nfc": {"message": "NFC-PAYLOAD", "requiresAuthentication": true, "encryptionPublicKey": "ignored"},
              "boardingPass": {
                "transitType": "PKTransitTypeAir",
                "headerFields": [{"key": "gate", "label": "Gate", "value": "A12"}],
                "primaryFields": [{"key": "from", "label": "From", "value": "CDG"}, {"key": "to", "label": "To", "value": "JFK"}],
                "secondaryFields": [{"key": "seat", "label": "Seat", "value": "12A", "textAlignment": "PKTextAlignmentRight"}],
                "auxiliaryFields": [{"key": "boarding", "label": "Boards", "value": "2027-05-10T09:50:00+02:00"}],
                "backFields": [{"key": "terms", "label": "Terms", "value": "No refunds"}]
              }
            }
            """).Save(fx.NewFolder(), "air.pkpass");

        var pass = PkPassReader.Read(path, CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal("Flight pass", pass.Description);
        Assert.Equal("Example Air", pass.OrganizationName);
        Assert.Equal("Example Air", pass.LogoText);
        Assert.Equal(PkPassStyle.BoardingPass, pass.Style);
        Assert.Equal("PKTransitTypeAir", pass.TransitType);
        Assert.Equal(new PkPassColor(10, 20, 30), pass.BackgroundColor);
        Assert.Equal(new PkPassColor(255, 255, 255), pass.ForegroundColor);
        Assert.Equal(new PkPassColor(200, 210, 255), pass.LabelColor);
        Assert.Equal("SN-1", pass.SerialNumber);
        Assert.Equal(("pass.test.air", "TEAM123456"), (pass.PassTypeIdentifier, pass.TeamIdentifier));
        Assert.Equal(["Gate", "From", "To", "Seat", "Boards", "Terms"], pass.FrontFields.Concat(pass.BackFields).Select(f => f.Label));
        Assert.Equal(["A12", "CDG", "JFK", "12A", "2027-05-10T09:50:00+02:00", "No refunds"], pass.FrontFields.Concat(pass.BackFields).Select(f => f.Value));
        Assert.Equal(PkPassTextAlignment.Right, pass.SecondaryFields[0].Alignment);
        Assert.Equal(PkPassTextAlignment.Natural, pass.HeaderFields[0].Alignment);
        Assert.Equal(2, pass.Barcodes.Count);
        Assert.Equal(PkPassBarcodeKind.Qr, pass.Barcodes[0].Kind);
        Assert.Equal("Cafe 1", pass.Barcodes[0].AltText);
        Assert.Equal([0x43, 0x61, 0x66, 0xE9, 0x2D, 0x31], pass.Barcodes[0].Bytes);
        Assert.Equal(PkPassBarcodeKind.Pdf417, pass.Barcodes[1].Kind);
        Assert.Equal("M1/DOE", Encoding.UTF8.GetString(pass.Barcodes[1].Bytes));
        Assert.Equal(new PkPassNfc("NFC-PAYLOAD", true), pass.Nfc);
        Assert.Equal(DateTimeOffset.Parse("2027-05-10T10:30:00+02:00", CultureInfo.InvariantCulture), pass.RelevantDate);
        Assert.Equal(DateTimeOffset.Parse("2027-05-11T10:30:00+02:00", CultureInfo.InvariantCulture), pass.ExpirationDate);
        Assert.True(pass.Voided);
    }

    [Fact]
    public void Legacy_barcode_key_is_used_when_barcodes_array_is_absent()
    {
        var path = new PkPassBuilder().WithJson("""
            {
              "formatVersion": 1, "organizationName": "Org", "description": "Old pass",
              "barcode": {"format": "PKBarcodeFormatCode128", "message": "12345", "messageEncoding": "iso-8859-1"},
              "coupon": {"primaryFields": [{"key": "offer", "label": "Offer", "value": "10% off"}]}
            }
            """).Save(fx.NewFolder(), "old.pkpass");

        var pass = PkPassReader.Read(path, CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal(PkPassStyle.Coupon, pass.Style);
        var barcode = Assert.Single(pass.Barcodes);
        Assert.Equal(PkPassBarcodeKind.Code128, barcode.Kind);
        Assert.Equal("12345", barcode.Message);
    }

    [Theory]
    [InlineData("boardingPass", "PKTransitTypeTrain", "BoardingPass")]
    [InlineData("coupon", null, "Coupon")]
    [InlineData("eventTicket", null, "EventTicket")]
    [InlineData("storeCard", null, "StoreCard")]
    [InlineData("generic", null, "Generic")]
    [InlineData("posterEventTicket", null, "EventTicket")]
    [InlineData("posterGeneric", null, "Generic")]
    public void Every_pass_style_is_read(string styleKey, string? transit, string expected)
    {
        var transitJson = transit is null ? "" : $",\"transitType\":\"{transit}\"";
        var path = new PkPassBuilder().WithJson($$$"""
            {"formatVersion":1,"organizationName":"Org","description":"Pass","{{{styleKey}}}":{"primaryFields":[{"key":"k","label":"L","value":"V"}]{{{transitJson}}}}}
            """).Save(fx.NewFolder(), "style.pkpass");

        var pass = PkPassReader.Read(path, CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal(Enum.Parse<PkPassStyle>(expected), pass.Style);
        Assert.Equal(transit, pass.TransitType);
        Assert.Equal("V", pass.PrimaryFields.Single().Value);
    }

    [Fact]
    public void Localization_applies_strings_and_localized_images_and_falls_back_to_pass_json()
    {
        var folder = fx.NewFolder();
        var builder = new PkPassBuilder().WithJson("""
            {
              "formatVersion": 1, "organizationName": "org_key", "description": "desc_key", "logoText": "logo_key",
              "backgroundColor": "rgb(255, 0, 0)",
              "barcodes": [{"format": "PKBarcodeFormatQR", "message": "PAY", "messageEncoding": "iso-8859-1", "altText": "alt_key"}],
              "eventTicket": {
                "headerFields": [{"key": "date", "label": "date_label", "value": "Event"}],
                "primaryFields": [{"key": "event", "label": "event_label", "value": "event_value"}],
                "backFields": [{"key": "terms", "label": "terms_label", "value": "terms_value"}]
              }
            }
            """)
            .AddStrings("en", "\"desc_key\" = \"English description\";\n\"org_key\" = \"English Org\";\n\"logo_key\" = \"English Logo\";\n\"date_label\" = \"Date\";\n\"event_label\" = \"Event\";\n\"event_value\" = \"English event\";\n\"terms_label\" = \"Terms\";\n\"terms_value\" = \"English terms\";\n\"alt_key\" = \"English alt\";", Encoding.Unicode)
            .AddStrings("fr", "/* French */ \"desc_key\" = \"Description fran\\U00E7aise\";\n\"org_key\" = \"Org fran\\U00E7aise\";\n\"logo_key\" = \"Logo fran\\U00E7ais\";\n\"date_label\" = \"Date\";\n\"event_label\" = \"\\u00C9v\\u00E9nement\";\n\"event_value\" = \"Soir\\u00E9e\";\n\"terms_label\" = \"Conditions\";\n\"terms_value\" = \"Aucun remboursement\";\n\"alt_key\" = \"Autre texte\";", new UTF8Encoding(false))
            .AddPng("logo.png", 100, 30, "#111111")
            .AddPng("logo@2x.png", 200, 60, "#222222")
            .AddPng("fr.lproj/logo.png", 100, 30, "#ff0000");
        var path = builder.Save(folder);

        var french = PkPassReader.Read(path, CultureInfo.GetCultureInfo("fr-FR"));
        Assert.Equal("fr", french.Localization);
        Assert.Equal("Description française", french.Description);
        Assert.Equal("Org française", french.OrganizationName);
        Assert.Equal("Logo français", french.LogoText);
        Assert.Equal("Événement", french.PrimaryFields[0].Label);
        Assert.Equal("Soirée", french.PrimaryFields[0].Value);
        Assert.Equal("Aucun remboursement", french.BackFields[0].Value);
        Assert.Equal("Autre texte", french.Barcodes[0].AltText);
        Assert.Equal("FF0000", PngPixel(french.Images["logo"]));

        var english = PkPassReader.Read(path, CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal("en", english.Localization);
        Assert.Equal("English description", english.Description);
        Assert.Equal("English event", english.PrimaryFields[0].Value);
        Assert.Equal("English alt", english.Barcodes[0].AltText);
        Assert.Equal(200u, PngSize(english.Images["logo"]).Width);

        var german = PkPassReader.Read(path, CultureInfo.GetCultureInfo("de-DE"));
        Assert.Null(german.Localization);
        Assert.Equal("desc_key", german.Description);
        Assert.Equal("event_label", german.PrimaryFields[0].Label);
        Assert.Equal("event_value", german.PrimaryFields[0].Value);
        Assert.Equal("alt_key", german.Barcodes[0].AltText);
    }

    [Fact]
    public void Strings_files_parse_comments_escapes_and_both_utf16_byte_orders()
    {
        const string content = "// line comment\n/* block\ncomment */ \"greeting\" = \"Hello \\\"World\\\"\\nNext\";\nplain = 42;\n\"unicode\" = \"\\U00E9\\u00e8\";\n\"empty\" = \"\";";
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode, new UTF8Encoding(false) })
        {
            var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(content)).ToArray();
            var table = PkPassStrings.Parse(bytes);
            Assert.Equal("Hello \"World\"\nNext", table["greeting"]);
            Assert.Equal("42", table["plain"]);
            Assert.Equal("éè", table["unicode"]);
            Assert.Equal("", table["empty"]);
        }
        var noBom = Encoding.Unicode.GetBytes(content);
        Assert.Equal("Hello \"World\"\nNext", PkPassStrings.Parse(noBom)["greeting"]);
        var bigEndianNoBom = Encoding.BigEndianUnicode.GetBytes(content);
        Assert.Equal("Hello \"World\"\nNext", PkPassStrings.Parse(bigEndianNoBom)["greeting"]);
    }

    [Fact]
    public void Numbers_dates_currencies_relative_dates_and_attributed_values_are_formatted()
    {
        var path = new PkPassBuilder().WithJson("""
            {
              "formatVersion": 1, "organizationName": "Org", "description": "Formatting",
              "storeCard": {
                "primaryFields": [
                  {"key": "price", "label": "Price", "value": 1234.5, "currencyCode": "USD"},
                  {"key": "decimal", "label": "Decimal", "value": 1234.5, "numberStyle": "PKNumberStyleDecimal"}
                ],
                "secondaryFields": [
                  {"key": "percent", "label": "Percent", "value": 0.25, "numberStyle": "PKNumberStylePercent"},
                  {"key": "spell", "label": "Words", "value": 42, "numberStyle": "PKNumberStyleSpellOut"},
                  {"key": "sci", "label": "Sci", "value": 12345, "numberStyle": "PKNumberStyleScientific"}
                ],
                "auxiliaryFields": [
                  {"key": "date", "label": "When", "value": "2027-01-02T09:30:00+00:00", "dateStyle": "PKDateStyleMedium", "timeStyle": "PKDateStyleShort", "ignoresTimeZone": true},
                  {"key": "future", "label": "Future", "value": "2999-01-01T00:00:00+00:00", "dateStyle": "PKDateStyleShort", "isRelative": true},
                  {"key": "past", "label": "Past", "value": "2000-01-01T00:00:00+00:00", "dateStyle": "PKDateStyleShort", "isRelative": true}
                ],
                "backFields": [
                  {"key": "html", "label": "Link", "attributedValue": "<b>Hello</b> <a href=\"https://example.com/x?a=1&amp;b=2\">link</a>"},
                  {"key": "oldhtml", "label": "Old link", "value": "<a href='https://old.example/'>old.example</a>"},
                  {"key": "nolabel", "value": "Only value"},
                  {"key": "labelonly", "label": "Only label"},
                  {"key": "missing", "label": "", "value": ""}
                ]
              }
            }
            """).Save(fx.NewFolder(), "format.pkpass");

        var pass = PkPassReader.Read(path, CultureInfo.GetCultureInfo("en-US"));
        var front = pass.FrontFields.ToList();
        Assert.Equal("$1,234.50", front[0].Value);
        Assert.Equal("1,234.5", front[1].Value);
        Assert.Equal("25.00%", front[2].Value);
        Assert.Equal("forty-two", front[3].Value);
        Assert.Contains("E+", front[4].Value);
        Assert.Equal("Jan 2, 2027, 9:30 AM", front[5].Value);
        Assert.StartsWith("in ", front[6].Value);
        Assert.EndsWith("ago", front[7].Value);
        Assert.Equal("Hello link", pass.BackFields[0].Value);
        Assert.Equal("https://example.com/x?a=1&b=2", pass.BackFields[0].Link);
        Assert.Equal("old.example", pass.BackFields[1].Value);
        Assert.Equal("https://old.example/", pass.BackFields[1].Link);
        Assert.Equal("Only value", pass.BackFields[2].Value);
        Assert.Equal("", pass.BackFields[2].Label);
        Assert.Equal("Only label", pass.BackFields[3].Label);
        Assert.Equal(4, pass.BackFields.Count); // the fully empty field is left out
    }

    [Fact]
    public void Missing_style_or_invalid_packages_are_refused_with_clear_messages()
    {
        var folder = fx.NewFolder();
        var missingJson = Path.Combine(folder, "empty.pkpass");
        using (var stream = File.Create(missingJson))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            zip.CreateEntry("icon.png");
        Assert.Contains("pass.json is missing", Assert.Throws<InvalidDataException>(() => PkPassReader.Read(missingJson)).Message);

        var notZip = Path.Combine(folder, "plain.pkpass");
        File.WriteAllText(notZip, "not a zip");
        Assert.Contains("not a ZIP archive", Assert.Throws<InvalidDataException>(() => PkPassReader.Read(notZip)).Message);

        var badJson = new PkPassBuilder().WithJson("{ not json").Save(folder, "badjson.pkpass");
        Assert.Contains("not valid JSON", Assert.Throws<InvalidDataException>(() => PkPassReader.Read(badJson)).Message);

        var arrayJson = new PkPassBuilder().WithJson("[]").Save(folder, "array.pkpass");
        Assert.Contains("root is not a JSON object", Assert.Throws<InvalidDataException>(() => PkPassReader.Read(arrayJson)).Message);

        var noStyle = new PkPassBuilder().WithJson("""{"formatVersion":1,"organizationName":"Org","description":"No style"}""").Save(folder, "nostyle.pkpass");
        Assert.Contains("no pass style", Assert.Throws<InvalidDataException>(() => PkPassReader.Read(noStyle)).Message);
    }

    [Fact]
    public void Package_limits_refuse_bombs_and_too_many_entries()
    {
        var folder = fx.NewFolder();
        var hugeJson = Path.Combine(folder, "huge.pkpass");
        using (var stream = File.Create(hugeJson))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("pass.json");
            using var target = entry.Open();
            target.Write(new byte[PkPassPackage.MaxPassJsonBytes + 1]);
        }
        Assert.Contains("larger than", Assert.Throws<InvalidDataException>(() => PkPassReader.Read(hugeJson)).Message);

        var many = Path.Combine(folder, "many.pkpass");
        using (var stream = File.Create(many))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            for (var i = 0; i <= PkPassPackage.MaxEntries; i++)
                zip.CreateEntry($"file{i}.txt");
        Assert.Contains("more than", Assert.Throws<InvalidDataException>(() => PkPassReader.Read(many)).Message);
    }

    [Fact]
    public void Unsafe_entry_names_are_unreachable_and_first_duplicate_wins()
    {
        Assert.Null(PkPassPackage.Normalize("../evil.png"));
        Assert.Null(PkPassPackage.Normalize("/absolute.png"));
        Assert.Null(PkPassPackage.Normalize("a/../../evil.png"));
        Assert.Null(PkPassPackage.Normalize("C:/evil.png"));
        Assert.Null(PkPassPackage.Normalize("C:\\evil.png"));
        Assert.Equal("folder/pass.strings", PkPassPackage.Normalize("folder\\pass.strings"));
        Assert.Equal("pass.json", PkPassPackage.Normalize("./pass.json"));

        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "unsafe.pkpass");
        using (var stream = File.Create(path))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            Write(zip, "pass.json", """{"formatVersion":1,"organizationName":"First","description":"First","generic":{}}""");
            Write(zip, "pass.json", """{"formatVersion":1,"organizationName":"Second","description":"Second","generic":{}}""");
            Write(zip, "../evil.png", "evil");
            Write(zip, "/absolute.png", "evil");
            Write(zip, "fr.lproj/../../evil.png", "evil");
        }
        var pass = PkPassReader.Read(path, CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal("First", pass.Description);
        Assert.Empty(pass.Images);

        static void Write(ZipArchive zip, string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }
    }

    private static string PngPixel(byte[] bytes)
    {
        using var image = new ImageMagick.MagickImage(bytes);
        var color = image.GetPixels().GetPixel(5, 5)!.ToColor()!;
        return $"{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static (uint Width, uint Height) PngSize(byte[] bytes)
    {
        using var image = new ImageMagick.MagickImage(bytes);
        return (image.Width, image.Height);
    }
}
