// XPS text: a Glyphs element names an embedded font part (obfuscated as .odttf, de-obfuscated with the GUID in its
// name), a size, an origin and the glyphs, by index from Indices or by character from UnicodeString. They are drawn
// by glyph id from the font itself, so the PDF keeps the text as text with the font embedded.

using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace Filee.Engines.Xps;

internal sealed partial class XpsRenderer
{
    /// <summary>More glyphs than this in one Glyphs element are cut off.</summary>
    private const int MaxGlyphs = 100_000;

    private void DrawGlyphs(SKCanvas canvas, XElement glyphs, Scope scope)
    {
        var size = Number(glyphs.Attribute("FontRenderingEmSize"), 0);
        if (size <= 0 || !double.IsFinite(size))
            return;
        var fontUri = (string?)glyphs.Attribute("FontUri");
        if (Typeface(scope, fontUri) is not { } typeface)
        {
            LeftOut.Add("text in font " + Path.GetFileName(fontUri ?? ""));
            return;
        }
        using var font = new SKFont(typeface, (float)size) { Subpixel = true, Edging = SKFontEdging.Antialias };
        var simulations = (string?)glyphs.Attribute("StyleSimulations") ?? "";
        if (simulations.Contains("Bold", StringComparison.Ordinal))
            font.Embolden = true;
        if (simulations.Contains("Italic", StringComparison.Ordinal))
            font.SkewX = -0.2f;

        var (ids, positions) = Layout(glyphs, font, (float)size);
        if (ids.Length == 0)
            return;
        using var builder = new SKTextBlobBuilder();
        var run = builder.AllocatePositionedRun(font, ids.Length);
        run.SetGlyphs(ids);
        run.SetPositions(positions);
        using var blob = builder.Build();
        if (blob is null)
            return;
        var bounds = blob.Bounds;
        if (Property(glyphs, "Glyphs.Fill", "Fill", scope) is not { } fill)
            return;
        using var paint = Brush(fill, bounds, scope);
        if (paint is null)
        {
            using var gray = new SKPaint { Color = new SKColor(0x80, 0x80, 0x80), IsAntialias = true };
            canvas.DrawText(blob, 0, 0, gray);
            return;
        }
        canvas.DrawText(blob, 0, 0, paint);
    }

    /// <summary>
    /// The glyph ids and their origins. Each Indices entry is "[(chars:glyphs)]index,advance,uOffset,vOffset" with
    /// advances and offsets in hundredths of the em; a missing index comes from the next character of UnicodeString,
    /// a missing advance from the font. Right-to-left text (an odd BidiLevel) advances to the left.
    /// </summary>
    private static (ushort[] Ids, SKPoint[] Positions) Layout(XElement glyphs, SKFont font, float size)
    {
        var text = (string?)glyphs.Attribute("UnicodeString") ?? "";
        if (text.StartsWith("{}", StringComparison.Ordinal))
            text = text[2..];
        var codepoints = text.EnumerateRunes().Select(r => r.Value).ToList();
        var entries = ((string?)glyphs.Attribute("Indices") ?? "").Split(';');
        var rtl = ((int)Number(glyphs.Attribute("BidiLevel"), 0) & 1) == 1;
        var x = (float)Number(glyphs.Attribute("OriginX"), 0);
        var y = (float)Number(glyphs.Attribute("OriginY"), 0);
        var ids = new List<ushort>();
        var positions = new List<SKPoint>();
        var character = 0;
        var glyphsLeftInCluster = 0;
        var count = Math.Max(entries.Length == 1 && entries[0].Length == 0 ? 0 : entries.Length, codepoints.Count);
        for (var i = 0; i < count && ids.Count < MaxGlyphs; i++)
        {
            var entry = i < entries.Length ? entries[i] : "";
            // A cluster map "(chars:glyphs)" says how many characters the next glyphs stand for together: the first
            // glyph takes them all, the rest of the cluster none.
            var charsInCluster = glyphsLeftInCluster > 0 ? 0 : 1;
            if (glyphsLeftInCluster > 0)
                glyphsLeftInCluster--;
            if (entry.StartsWith('(') && entry.IndexOf(')') is var close and > 0)
            {
                var map = entry[1..close].Split(':');
                charsInCluster = int.TryParse(map[0], out var c) && c >= 0 ? c : 1;
                glyphsLeftInCluster = map.Length > 1 && int.TryParse(map[1], out var g) && g > 1 ? g - 1 : 0;
                entry = entry[(close + 1)..];
            }
            var fields = entry.Split(',');
            ushort id;
            if (fields[0].Trim().Length > 0 && ushort.TryParse(fields[0].Trim(), out var index))
                id = index;
            else if (character < codepoints.Count)
                id = font.GetGlyph(codepoints[character]);
            else
                continue;
            character += charsInCluster;

            var advance = fields.Length > 1 && double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                ? (float)(a * size / 100)
                : font.GetGlyphWidths([id])[0];
            var u = fields.Length > 2 && double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var uo) ? (float)(uo * size / 100) : 0;
            var v = fields.Length > 3 && double.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var vo) ? (float)(vo * size / 100) : 0;
            if (rtl)
                x -= advance;
            ids.Add(id);
            positions.Add(new SKPoint(rtl ? x - u : x + u, y - v));
            if (!rtl)
                x += advance;
        }
        return ([.. ids], [.. positions]);
    }

    /// <summary>The font a Glyphs element names, loaded once; null when it is missing or doesn't read.</summary>
    private SKTypeface? Typeface(Scope scope, string? fontUri)
    {
        if (XpsPackage.Resolve(scope.BaseDir, fontUri) is not { } part)
            return null;
        // "font.ttc#1" picks a face of a collection.
        var face = fontUri!.IndexOf('#') is var hash and >= 0 && int.TryParse(fontUri[(hash + 1)..], out var f) && f >= 0 ? f : 0;
        var key = part + "#" + face;
        if (_typefaces.TryGetValue(key, out var cached))
            return cached;
        SKTypeface? typeface = null;
        if (_package.Read(part, XpsPackage.MaxResourceBytes) is { } bytes)
        {
            if (part.EndsWith(".odttf", StringComparison.OrdinalIgnoreCase) && !Deobfuscate(bytes, part))
                bytes = [];
            if (bytes.Length > 0)
            {
                using var data = SKData.CreateCopy(bytes);
                typeface = SKTypeface.FromData(data, face);
            }
        }
        _typefaces[key] = typeface;
        return typeface;
    }

    /// <summary>
    /// Undoes the obfuscation of an embedded font (ECMA-388 §9.1.7.3): its first 32 bytes are XORed with the 16-byte
    /// key read from the GUID in the part's name, in reverse order. False when the name holds no GUID.
    /// </summary>
    internal static bool Deobfuscate(byte[] font, string partName)
    {
        var hex = new string([.. Path.GetFileNameWithoutExtension(partName).Where(Uri.IsHexDigit)]);
        if (hex.Length != 32 || font.Length < 32)
            return false;
        var key = Convert.FromHexString(hex);
        for (var i = 0; i < 16; i++)
        {
            font[i] ^= key[15 - i];
            font[i + 16] ^= key[15 - i];
        }
        return true;
    }
}
