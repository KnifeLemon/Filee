// Font preflight for ZIP-based office documents and RTF. Renderers otherwise substitute absent families silently, which
// can change wrapping, pagination and table geometry. The scan is deliberately read-only and bounded; a malformed or
// unusually large XML part (or RTF file) never prevents conversion.

using System.IO.Compression;
using System.Xml;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Office;

internal static class DocumentFonts
{
    private const long MaxPartBytes = 16 * 1024 * 1024;
    private const long MaxTotalBytes = 64 * 1024 * 1024;

    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "serif", "sans-serif", "sans serif", "monospace", "cursive", "fantasy", "system-ui", "emoji", "math",
    };

    private static readonly HashSet<string> PackageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".docm", ".dotx", ".dotm", ".xlsx", ".xlsm", ".xltx", ".xltm",
        ".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm", ".hwpx", ".zip",
    };

    // These names designate symbol glyph sets for bullets, not missing document typefaces.
    private static readonly HashSet<string> SymbolFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        "Symbol", "Wingdings", "Wingdings 2", "Wingdings 3", "Webdings", "OpenSymbol",
    };

    /// <summary>Substitutes designed to preserve the original family's metrics closely enough not to warn.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> MetricAliases =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Arial"] = ["Liberation Sans"],
            ["Calibri"] = ["Carlito"],
            ["Calibri Light"] = ["Carlito"],
            ["Cambria"] = ["Caladea"],
            ["Courier New"] = ["Liberation Mono"],
            ["Times New Roman"] = ["Liberation Serif"],
            // Old names that Windows and LibreOffice draw with these fonts themselves. There's nothing to get for them:
            // Windows' own "Courier" is a bitmap font, and a search finds only fonts of other names (#2247).
            ["Courier"] = ["Courier New", "Liberation Mono"],
            ["Helvetica"] = ["Arial", "Liberation Sans"],
            ["Times"] = ["Times New Roman", "Liberation Serif"],
        };

    public static IReadOnlyList<string> Missing(string path) => Missing(path, Installed, () => InstalledFonts.Refresh());

    /// <param name="refresh">
    /// Reads the installed fonts again; called once when a font is missing, since the user may have installed it after
    /// Filee started (the warning sends them to get it), and the font list Filee read then doesn't have it (#2041).
    /// </param>
    internal static IReadOnlyList<string> Missing(string path, Func<string, bool> installed, Action? refresh = null)
    {
        try
        {
            var missing = MissingNow(path, installed);
            if (missing.Count > 0 && refresh is not null)
            {
                refresh();
                missing = MissingNow(path, installed);
            }
            return missing;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> MissingNow(string path, Func<string, bool> installed)
    {
        if (Path.GetExtension(path).Equals(".rtf", StringComparison.OrdinalIgnoreCase))
            return MissingInRtf(path, installed);
        if (!PackageExtensions.Contains(Path.GetExtension(path)))
            return [];
        using var zip = ZipFile.OpenRead(path);
        var table = FontTable(zip);
        bool Usable(string face) => installed(face) || MetricAliases.TryGetValue(face, out var aliases) && aliases.Any(installed);
        // Word draws a font that is not installed with the font table's other name for it (w:altName).
        return Referenced(zip, table.Embedded)
            .Where(face => !Usable(face) && !(table.Alternates.TryGetValue(face, out var alternate) && Usable(alternate)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The fonts the text of an RTF file is set in that are neither installed nor stood in for by a font of the same
    /// widths or by their other name in the font table (\falt, which Word uses as it uses w:altName).
    /// </summary>
    private static IReadOnlyList<string> MissingInRtf(string path, Func<string, bool> installed)
    {
        var limits = Documents.DocumentLimits.Default;
        if (new FileInfo(path).Length > limits.MaxPackageBytes)
            return [];
        var (fonts, alternates) = Hwp.Hwpx.RtfReader.Fonts(File.ReadAllBytes(path), limits);
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var font in fonts)
            Add(font, referenced);
        bool Usable(string face) => installed(face) || MetricAliases.TryGetValue(face, out var aliases) && aliases.Any(installed);
        return referenced
            .Where(face => !Usable(face) && !(alternates.TryGetValue(face, out var alternate) && Usable(alternate)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool Installed(string face)
    {
        // The user may have installed a font since an earlier conversion in this Filee session.
        InstalledFonts.Forget(face);
        return InstalledFonts.Find(face) is { Usable: true };
    }

    internal static IReadOnlyList<string> Referenced(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return Referenced(zip, FontTable(zip).Embedded);
    }

    private static IReadOnlyList<string> Referenced(ZipArchive zip, HashSet<string> embedded)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries.Where(IsDocumentXml))
        {
            if (entry.Length > MaxPartBytes || (total += entry.Length) > MaxTotalBytes)
                continue;
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, SafeXml());
            var ancestors = new List<string>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;
                while (ancestors.Count > reader.Depth)
                    ancestors.RemoveAt(ancestors.Count - 1);
                var parent = ancestors.Count == reader.Depth && ancestors.Count > 0 ? ancestors[^1] : null;
                switch (reader.LocalName)
                {
                    // WordprocessingML run fonts.
                    case "rFonts":
                        AddAttributes(reader, result, "ascii", "hAnsi", "eastAsia", "cs");
                        break;
                    // DrawingML fonts used by PowerPoint and by drawing/chart parts in every OOXML format.
                    case "latin" or "ea" or "cs":
                        Add(Attribute(reader, "typeface"), result);
                        break;
                    // SpreadsheetML: <font><name val="Aptos"/></font>.
                    case "name" when parent == "font":
                        Add(Attribute(reader, "val"), result);
                        break;
                    // HWPX header fonts: <hh:font face="맑은 고딕" .../>.
                    case "font":
                        Add(Attribute(reader, "face"), result);
                        break;
                }
                ancestors.Add(reader.LocalName);
            }
        }
        result.ExceptWith(embedded);
        return result.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The Word font table: the fonts embedded in the package, and each font's other name (w:altName).</summary>
    private static (HashSet<string> Embedded, Dictionary<string, string> Alternates) FontTable(ZipArchive zip)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var alternates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entry = zip.GetEntry("word/fontTable.xml");
        if (entry is null || entry.Length > MaxPartBytes)
            return (result, alternates);
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, SafeXml());
        string? face = null;
        var fontDepth = -1;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "font")
            {
                face = reader.IsEmptyElement ? null : Attribute(reader, "name");
                fontDepth = reader.IsEmptyElement ? -1 : reader.Depth;
            }
            else if (reader.NodeType == XmlNodeType.Element && fontDepth >= 0 && reader.Depth > fontDepth
                     && reader.LocalName.StartsWith("embed", StringComparison.OrdinalIgnoreCase))
                Add(face, result);
            else if (reader.NodeType == XmlNodeType.Element && fontDepth >= 0 && reader.Depth == fontDepth + 1 && reader.LocalName == "altName"
                     && face?.Trim() is { Length: > 0 } named && Attribute(reader, "val")?.Trim() is { Length: > 0 } alternate)
                alternates.TryAdd(named, alternate);
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "font" && reader.Depth == fontDepth)
            {
                face = null;
                fontDepth = -1;
            }
        }
        return (result, alternates);
    }

    private static bool IsDocumentXml(ZipArchiveEntry entry)
    {
        if (entry.Length == 0 || !entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            return false;
        var path = entry.FullName;
        if (path.StartsWith("word/", StringComparison.OrdinalIgnoreCase))
        {
            var name = path["word/".Length..];
            return name.Equals("document.xml", StringComparison.OrdinalIgnoreCase)
                || name.Equals("styles.xml", StringComparison.OrdinalIgnoreCase)
                || name.Equals("numbering.xml", StringComparison.OrdinalIgnoreCase)
                || name.Equals("footnotes.xml", StringComparison.OrdinalIgnoreCase)
                || name.Equals("endnotes.xml", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("header", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("footer", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("theme/", StringComparison.OrdinalIgnoreCase);
        }
        return path.Equals("xl/styles.xml", StringComparison.OrdinalIgnoreCase)
            || path.Equals("Contents/header.xml", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("ppt/slideLayouts/slideLayout", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("ppt/slideMasters/slideMaster", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("ppt/theme/", StringComparison.OrdinalIgnoreCase);
    }

    private static XmlReaderSettings SafeXml() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxPartBytes,
    };

    private static void AddAttributes(XmlReader reader, HashSet<string> result, params string[] names)
    {
        foreach (var name in names)
            Add(Attribute(reader, name), result);
    }

    private static string? Attribute(XmlReader reader, string name)
    {
        if (!reader.MoveToFirstAttribute())
            return null;
        do
        {
            if (reader.LocalName == name)
            {
                var value = reader.Value;
                reader.MoveToElement();
                return value;
            }
        } while (reader.MoveToNextAttribute());
        reader.MoveToElement();
        return null;
    }

    private static void Add(string? face, HashSet<string> result)
    {
        face = face?.Trim().Trim('\'', '"');
        if (string.IsNullOrWhiteSpace(face) || face.StartsWith('+') || Generic.Contains(face) || SymbolFonts.Contains(face))
            return;
        result.Add(face);
    }
}
