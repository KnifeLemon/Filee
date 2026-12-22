// Reads XMind (.xmind, #1004) ZIP packages: prefers XMind Zen/2020+ content.json when present (many newer files also
// carry a placeholder content.xml) and falls back to XMind 8 content.xml (+ optional styles.xml). Rejects encrypted
// archives, non-XMind / damaged files, XML DTDs/entities, zip bombs and documents exceeding structural caps.

using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Vector.XMind;

/// <summary>Reads an <c>.xmind</c> file into an <see cref="XMindWorkbook"/>.</summary>
internal static class XMindFile
{
    /// <summary>Maximum number of ZIP entries allowed in one archive.</summary>
    public const int MaxZipEntries = 100_000;

    /// <summary>Maximum decompressed size of content.json or content.xml (64 MB).</summary>
    public const long MaxContentBytes = 64L * 1024 * 1024;

    /// <summary>Maximum decompressed size of auxiliary entries (manifest, styles.xml).</summary>
    public const long MaxAuxBytes = 16L * 1024 * 1024;

    /// <summary>Maximum number of sheets in one workbook.</summary>
    public const int MaxSheets = 50;

    /// <summary>Maximum total topics across the entire workbook (attached and detached).</summary>
    public const int MaxTopics = 20_000;

    /// <summary>Maximum topic nesting depth (0 = root topic; > 64 is refused).</summary>
    public const int MaxTopicDepth = 64;

    /// <summary>Maximum total relationships across the entire workbook.</summary>
    public const int MaxRelationships = 5_000;

    /// <summary>Maximum characters kept in a topic or sheet title before cutting with an ellipsis.</summary>
    public const int MaxTitleLength = 500;

    /// <summary>Maximum labels kept per topic.</summary>
    public const int MaxLabelsPerTopic = 12;

    /// <summary>Maximum characters kept per label.</summary>
    public const int MaxLabelLength = 80;

    /// <summary>Maximum characters kept for a hyperlink text display.</summary>
    public const int MaxHrefLength = 120;

    /// <summary>Maximum XML element depth allowed in content.xml / styles.xml / manifest.xml.</summary>
    private const int MaxXmlDepth = 512;

    /// <summary>Reads an <c>.xmind</c> file from disk.</summary>
    public static XMindWorkbook Read(string path, CancellationToken ct = default) =>
        Read(path, ct, MaxContentBytes, MaxTopics, MaxTopicDepth, MaxSheets, MaxRelationships);

    /// <summary>Reads an <c>.xmind</c> file with configurable caps (for tests).</summary>
    internal static XMindWorkbook Read(
        string path,
        CancellationToken ct,
        long maxContentBytes,
        int maxTopics = MaxTopics,
        int maxTopicDepth = MaxTopicDepth,
        int maxSheets = MaxSheets,
        int maxRelationships = MaxRelationships)
    {
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(path);
        }
        catch (InvalidDataException)
        {
            throw NotXMind("not a ZIP archive");
        }

        using (zip)
        {
            if (zip.Entries.Count > MaxZipEntries)
                throw TooLarge($"over {MaxZipEntries:N0} ZIP entries");

            var entries = IndexEntries(zip);
            CheckEncrypted(entries, ct);

            var budget = new ParseBudget(maxTopics, maxTopicDepth, maxSheets, maxRelationships);

            if (entries.TryGetValue("content.json", out var jsonEntry))
                return ReadJson(jsonEntry, maxContentBytes, budget, ct);

            if (entries.TryGetValue("content.xml", out var xmlEntry))
            {
                var styles = entries.TryGetValue("styles.xml", out var stylesEntry)
                    ? ReadStylesXml(stylesEntry, Math.Min(MaxAuxBytes, maxContentBytes), ct)
                    : new Dictionary<string, XMindStyle>(StringComparer.Ordinal);
                return ReadXml(xmlEntry, styles, maxContentBytes, budget, ct);
            }

            throw NotXMind("missing content.json and content.xml");
        }
    }

    private static Dictionary<string, ZipArchiveEntry> IndexEntries(ZipArchive zip)
    {
        var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (normalized.Length > 0)
                map.TryAdd(normalized, entry);
        }
        return map;
    }

    // ───────────────────────── Encryption check ─────────────────────────

    private static void CheckEncrypted(Dictionary<string, ZipArchiveEntry> entries, CancellationToken ct)
    {
        if (entries.TryGetValue("manifest.json", out var manifestJson))
        {
            var bytes = ReadEntryBytes(manifestJson, MaxAuxBytes, ct);
            if (ManifestJsonHasEncryption(bytes))
                throw new ConversionRefusedException("error.xmind_encrypted");
        }

        if (entries.TryGetValue("META-INF/manifest.xml", out var manifestXml))
        {
            var bytes = ReadEntryBytes(manifestXml, MaxAuxBytes, ct);
            if (ManifestXmlHasEncryption(bytes))
                throw new ConversionRefusedException("error.xmind_encrypted");
        }
    }

    private static bool ManifestJsonHasEncryption(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                MaxDepth = 64,
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (HasNonNullProperty(root, "encryptionData") || HasNonNullProperty(root, "encryption-data"))
                return true;

            if (TryGetProperty(root, "file-entries", out var fileEntries) && fileEntries.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in fileEntries.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.Object
                        && (HasNonNullProperty(entry.Value, "encryptionData") || HasNonNullProperty(entry.Value, "encryption-data")))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool ManifestXmlHasEncryption(byte[] bytes)
    {
        try
        {
            var doc = ParseXmlBytes(bytes, "META-INF/manifest.xml");
            return doc.Descendants().Any(e => e.Name.LocalName.Equals("encryption-data", StringComparison.OrdinalIgnoreCase));
        }
        catch (ConversionRefusedException)
        {
            throw;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    // ───────────────────────── content.json (XMind Zen / 2020+) ─────────────────────────

    private static XMindWorkbook ReadJson(ZipArchiveEntry entry, long maxBytes, ParseBudget budget, CancellationToken ct)
    {
        var bytes = ReadEntryBytes(entry, maxBytes, ct);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                // Each topic level nests ~3 JSON containers (children -> attached -> topic), so 512 lets
                // a 65-deep topic tree reach our explicit MaxTopicDepth refusal cleanly.
                MaxDepth = 512,
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            if (ex.Message.Contains("depth", StringComparison.OrdinalIgnoreCase))
                throw TooLarge("JSON nesting depth exceeded");
            throw NotXMind("invalid content.json");
        }

        using (doc)
        {
            var root = doc.RootElement;
            var sheets = new List<XMindSheet>();

            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested();
                    if (item.ValueKind != JsonValueKind.Object)
                        throw NotXMind("sheet entry is not an object");
                    budget.AddSheet();
                    sheets.Add(ParseJsonSheet(item, sheets.Count + 1, budget, ct));
                }
            }
            else if (root.ValueKind == JsonValueKind.Object && TryGetProperty(root, "rootTopic", out _))
            {
                budget.AddSheet();
                sheets.Add(ParseJsonSheet(root, 1, budget, ct));
            }
            else
            {
                throw NotXMind("content.json must be an array of sheets");
            }

            if (sheets.Count == 0)
                throw new ConversionRefusedException("error.xmind_empty");

            return new XMindWorkbook(sheets);
        }
    }

    private static XMindSheet ParseJsonSheet(JsonElement sheetEl, int sheetNumber, ParseBudget budget, CancellationToken ct)
    {
        if (!TryGetProperty(sheetEl, "rootTopic", out var rootTopicEl) || rootTopicEl.ValueKind != JsonValueKind.Object)
            throw NotXMind("sheet has no rootTopic");

        var id = GetString(sheetEl, "id") ?? $"sheet-{sheetNumber}";
        var title = Truncate(GetString(sheetEl, "title") ?? $"Sheet {sheetNumber}", MaxTitleLength);
        var style = ParseJsonSheetStyle(sheetEl);
        var structure = ParseStructure(GetString(rootTopicEl, "structureClass"));

        var detached = new List<XMindTopic>();
        var rootTopic = ParseJsonTopic(rootTopicEl, depth: 0, detached, budget, ct);

        var relationships = new List<XMindRelationship>();
        if (TryGetProperty(sheetEl, "relationships", out var relsEl) && relsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var relEl in relsEl.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if (relEl.ValueKind != JsonValueKind.Object)
                    continue;
                budget.AddRelationship();
                var end1 = GetString(relEl, "end1Id");
                var end2 = GetString(relEl, "end2Id");
                if (string.IsNullOrEmpty(end1) || string.IsNullOrEmpty(end2))
                    continue;
                var relTitle = GetString(relEl, "title");
                var relStyle = ParseJsonStyle(relEl);
                relationships.Add(new XMindRelationship(
                    end1,
                    end2,
                    string.IsNullOrWhiteSpace(relTitle) ? null : Truncate(relTitle.Trim(), MaxTitleLength),
                    relStyle?.LineColor));
            }
        }

        return new XMindSheet(id, title, rootTopic, detached, relationships, style, structure);
    }

    private static XMindTopic ParseJsonTopic(
        JsonElement topicEl,
        int depth,
        List<XMindTopic> detachedOut,
        ParseBudget budget,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        budget.CheckDepth(depth);
        budget.AddTopic();

        var id = GetString(topicEl, "id") ?? $"topic-{budget.Topics}";
        var rawTitle = GetString(topicEl, "title") ?? "";
        var title = Truncate(NormalizeLineEndings(rawTitle), MaxTitleLength);
        var style = ParseJsonStyle(topicEl);
        var labels = ParseJsonLabels(topicEl);
        var hasNotes = ParseJsonHasNotes(topicEl);
        var href = ParseHref(GetString(topicEl, "href"));
        var hasImage = TryGetProperty(topicEl, "image", out var imageEl)
            && imageEl.ValueKind == JsonValueKind.Object
            && (!TryGetProperty(imageEl, "src", out var srcEl) || srcEl.ValueKind != JsonValueKind.Null);

        var children = new List<XMindTopic>();
        if (TryGetProperty(topicEl, "children", out var childrenEl) && childrenEl.ValueKind == JsonValueKind.Object)
        {
            if (TryGetProperty(childrenEl, "attached", out var attachedEl) && attachedEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var childEl in attachedEl.EnumerateArray())
                {
                    if (childEl.ValueKind == JsonValueKind.Object)
                        children.Add(ParseJsonTopic(childEl, depth + 1, detachedOut, budget, ct));
                }
            }

            if (TryGetProperty(childrenEl, "detached", out var detachedEl) && detachedEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var floatEl in detachedEl.EnumerateArray())
                {
                    if (floatEl.ValueKind == JsonValueKind.Object)
                        detachedOut.Add(ParseJsonTopic(floatEl, depth + 1, detachedOut, budget, ct));
                }
            }
        }

        return new XMindTopic(id, title, children, labels, hasNotes, href, hasImage, style);
    }

    private static IReadOnlyList<string> ParseJsonLabels(JsonElement topicEl)
    {
        if (!TryGetProperty(topicEl, "labels", out var labelsEl))
            return [];

        if (labelsEl.ValueKind == JsonValueKind.String)
        {
            var single = GetString(labelsEl)?.Trim();
            return string.IsNullOrEmpty(single) ? [] : [Truncate(single, MaxLabelLength)];
        }

        if (labelsEl.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<string>();
        foreach (var item in labelsEl.EnumerateArray())
        {
            if (list.Count >= MaxLabelsPerTopic)
                break;
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = GetString(item)?.Trim();
                if (!string.IsNullOrEmpty(text))
                    list.Add(Truncate(text, MaxLabelLength));
            }
        }
        return list;
    }

    private static bool ParseJsonHasNotes(JsonElement topicEl)
    {
        if (!TryGetProperty(topicEl, "notes", out var notesEl) || notesEl.ValueKind != JsonValueKind.Object)
            return false;

        if (TryGetProperty(notesEl, "plain", out var plainEl)
            && plainEl.ValueKind == JsonValueKind.Object
            && !string.IsNullOrWhiteSpace(GetString(plainEl, "content")))
        {
            return true;
        }

        if (TryGetProperty(notesEl, "realHTML", out var htmlEl)
            && htmlEl.ValueKind == JsonValueKind.Object
            && !string.IsNullOrWhiteSpace(GetString(htmlEl, "content")))
        {
            return true;
        }

        return false;
    }

    private static XMindStyle? ParseJsonSheetStyle(JsonElement sheetEl)
    {
        var style = ParseJsonStyle(sheetEl);
        if (style?.Fill is not null)
            return style;

        if (TryGetProperty(sheetEl, "theme", out var themeEl)
            && themeEl.ValueKind == JsonValueKind.Object
            && TryGetProperty(themeEl, "map", out var mapEl)
            && mapEl.ValueKind == JsonValueKind.Object)
        {
            return ParseJsonStyleProperties(mapEl);
        }

        return style;
    }

    private static XMindStyle? ParseJsonStyle(JsonElement element)
    {
        if (!TryGetProperty(element, "style", out var styleEl) || styleEl.ValueKind != JsonValueKind.Object)
            return null;
        return ParseJsonStyleProperties(styleEl);
    }

    private static XMindStyle? ParseJsonStyleProperties(JsonElement styleContainer)
    {
        if (!TryGetProperty(styleContainer, "properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return null;

        var fill = ParseHexColor(GetString(props, "svg:fill"));
        var line = ParseHexColor(GetString(props, "border-line-color")) ?? ParseHexColor(GetString(props, "line-color"));
        var text = ParseHexColor(GetString(props, "fo:color"));
        var bold = string.Equals(GetString(props, "fo:font-weight"), "bold", StringComparison.OrdinalIgnoreCase)
            || string.Equals(GetString(props, "fo:font-weight"), "700", StringComparison.OrdinalIgnoreCase);
        var italic = string.Equals(GetString(props, "fo:font-style"), "italic", StringComparison.OrdinalIgnoreCase);

        if (fill is null && line is null && text is null && !bold && !italic)
            return null;

        return new XMindStyle(fill, line, text, bold, italic);
    }

    // ───────────────────────── content.xml (XMind 8) ─────────────────────────

    private static Dictionary<string, XMindStyle> ReadStylesXml(ZipArchiveEntry entry, long maxBytes, CancellationToken ct)
    {
        var map = new Dictionary<string, XMindStyle>(StringComparer.Ordinal);
        var bytes = ReadEntryBytes(entry, maxBytes, ct);
        XDocument doc;
        try
        {
            doc = ParseXmlBytes(bytes, "styles.xml");
        }
        catch (XmlException)
        {
            return map;
        }

        foreach (var styleEl in doc.Descendants().Where(e => e.Name.LocalName == "style"))
        {
            ct.ThrowIfCancellationRequested();
            var id = styleEl.Attribute("id")?.Value;
            if (string.IsNullOrEmpty(id))
                continue;

            var props = styleEl.Elements().FirstOrDefault(e =>
                e.Name.LocalName is "topic-properties" or "map-properties" or "relationship-properties");
            if (props is null)
                continue;

            var fill = ParseHexColor(GetAttrLocal(props, "fill"));
            var line = ParseHexColor(GetAttrLocal(props, "border-line-color")) ?? ParseHexColor(GetAttrLocal(props, "line-color"));
            var text = ParseHexColor(GetAttrLocal(props, "color"));
            var bold = string.Equals(GetAttrLocal(props, "font-weight"), "bold", StringComparison.OrdinalIgnoreCase);
            var italic = string.Equals(GetAttrLocal(props, "font-style"), "italic", StringComparison.OrdinalIgnoreCase);
            if (fill is not null || line is not null || text is not null || bold || italic)
                map[id] = new XMindStyle(fill, line, text, bold, italic);
        }

        return map;
    }

    private static XMindWorkbook ReadXml(
        ZipArchiveEntry entry,
        Dictionary<string, XMindStyle> styles,
        long maxBytes,
        ParseBudget budget,
        CancellationToken ct)
    {
        var bytes = ReadEntryBytes(entry, maxBytes, ct);
        XDocument doc;
        try
        {
            doc = ParseXmlBytes(bytes, "content.xml");
        }
        catch (XmlException)
        {
            throw NotXMind("invalid content.xml");
        }

        var root = doc.Root;
        if (root is null || !root.Name.LocalName.Equals("xmap-content", StringComparison.Ordinal))
            throw NotXMind("content.xml root is not xmap-content");

        var sheets = new List<XMindSheet>();
        foreach (var sheetEl in root.Elements().Where(e => e.Name.LocalName == "sheet"))
        {
            ct.ThrowIfCancellationRequested();
            budget.AddSheet();
            sheets.Add(ParseXmlSheet(sheetEl, sheets.Count + 1, styles, budget, ct));
        }

        if (sheets.Count == 0)
            throw new ConversionRefusedException("error.xmind_empty");

        return new XMindWorkbook(sheets);
    }

    private static XMindSheet ParseXmlSheet(
        XElement sheetEl,
        int sheetNumber,
        Dictionary<string, XMindStyle> styles,
        ParseBudget budget,
        CancellationToken ct)
    {
        var rootTopicEl = sheetEl.Elements().FirstOrDefault(e => e.Name.LocalName == "topic")
            ?? throw NotXMind("sheet has no root topic");

        var id = sheetEl.Attribute("id")?.Value ?? $"sheet-{sheetNumber}";
        var titleEl = sheetEl.Elements().FirstOrDefault(e => e.Name.LocalName == "title");
        var title = Truncate(titleEl?.Value ?? $"Sheet {sheetNumber}", MaxTitleLength);
        var styleId = sheetEl.Attribute("style-id")?.Value;
        var style = styleId is not null && styles.TryGetValue(styleId, out var found) ? found : null;
        var structure = ParseStructure(rootTopicEl.Attribute("structure-class")?.Value);

        var detached = new List<XMindTopic>();
        var rootTopic = ParseXmlTopic(rootTopicEl, depth: 0, styles, detached, budget, ct);

        var relationships = new List<XMindRelationship>();
        var relsEl = sheetEl.Elements().FirstOrDefault(e => e.Name.LocalName == "relationships");
        if (relsEl is not null)
        {
            foreach (var relEl in relsEl.Elements().Where(e => e.Name.LocalName == "relationship"))
            {
                ct.ThrowIfCancellationRequested();
                budget.AddRelationship();
                var end1 = relEl.Attribute("end1")?.Value;
                var end2 = relEl.Attribute("end2")?.Value;
                if (string.IsNullOrEmpty(end1) || string.IsNullOrEmpty(end2))
                    continue;
                var relTitle = relEl.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value;
                var relStyleId = relEl.Attribute("style-id")?.Value;
                var relLine = relStyleId is not null && styles.TryGetValue(relStyleId, out var rs) ? rs.LineColor : null;
                relationships.Add(new XMindRelationship(
                    end1,
                    end2,
                    string.IsNullOrWhiteSpace(relTitle) ? null : Truncate(relTitle.Trim(), MaxTitleLength),
                    relLine));
            }
        }

        return new XMindSheet(id, title, rootTopic, detached, relationships, style, structure);
    }

    private static XMindTopic ParseXmlTopic(
        XElement topicEl,
        int depth,
        Dictionary<string, XMindStyle> styles,
        List<XMindTopic> detachedOut,
        ParseBudget budget,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        budget.CheckDepth(depth);
        budget.AddTopic();

        var id = topicEl.Attribute("id")?.Value ?? $"topic-{budget.Topics}";
        var rawTitle = topicEl.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value ?? "";
        var title = Truncate(NormalizeLineEndings(rawTitle), MaxTitleLength);

        var styleId = topicEl.Attribute("style-id")?.Value;
        var style = styleId is not null && styles.TryGetValue(styleId, out var found) ? found : null;

        var labels = new List<string>();
        var labelsEl = topicEl.Elements().FirstOrDefault(e => e.Name.LocalName == "labels");
        if (labelsEl is not null)
        {
            foreach (var labelEl in labelsEl.Elements().Where(e => e.Name.LocalName == "label"))
            {
                if (labels.Count >= MaxLabelsPerTopic)
                    break;
                var text = labelEl.Value.Trim();
                if (!string.IsNullOrEmpty(text))
                    labels.Add(Truncate(text, MaxLabelLength));
            }
        }

        var notesEl = topicEl.Elements().FirstOrDefault(e => e.Name.LocalName == "notes");
        var hasNotes = notesEl is not null && !string.IsNullOrWhiteSpace(notesEl.Value);
        var href = ParseHref(GetAttrLocal(topicEl, "href"));
        var hasImage = topicEl.Elements().Any(e => e.Name.LocalName == "img");

        var children = new List<XMindTopic>();
        var childrenEl = topicEl.Elements().FirstOrDefault(e => e.Name.LocalName == "children");
        if (childrenEl is not null)
        {
            foreach (var topicsEl in childrenEl.Elements().Where(e => e.Name.LocalName == "topics"))
            {
                var type = topicsEl.Attribute("type")?.Value ?? "attached";
                if (type.Equals("attached", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var childEl in topicsEl.Elements().Where(e => e.Name.LocalName == "topic"))
                        children.Add(ParseXmlTopic(childEl, depth + 1, styles, detachedOut, budget, ct));
                }
                else if (type.Equals("detached", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var floatEl in topicsEl.Elements().Where(e => e.Name.LocalName == "topic"))
                        detachedOut.Add(ParseXmlTopic(floatEl, depth + 1, styles, detachedOut, budget, ct));
                }
            }
        }

        return new XMindTopic(id, title, children, labels, hasNotes, href, hasImage, style);
    }

    // ───────────────────────── Safe ZIP & XML I/O ─────────────────────────

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry, long maxBytes, CancellationToken ct)
    {
        if (entry.Length > maxBytes)
            throw TooLarge($"{entry.FullName}: over {BoundedXml.Size(maxBytes)}");

        try
        {
            using var source = entry.Open();
            var initialCapacity = entry.Length is > 0 and <= 1024 * 1024 ? (int)entry.Length : 4096;
            using var memory = new MemoryStream(initialCapacity);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                total += read;
                if (total > maxBytes)
                    throw TooLarge($"{entry.FullName}: unpacks to over {BoundedXml.Size(maxBytes)}");
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }
        catch (InvalidDataException)
        {
            throw NotXMind($"damaged ZIP entry {entry.FullName}");
        }
    }

    private static XDocument ParseXmlBytes(byte[] bytes, string name)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MaxContentBytes,
        };
        using var stream = new MemoryStream(bytes, writable: false);
        using var baseReader = XmlReader.Create(stream, settings);
        using var limited = new DepthLimitedXmlReader(baseReader, name, MaxXmlDepth);
        return XDocument.Load(limited, LoadOptions.None);
    }

    // ───────────────────────── Helpers ─────────────────────────

    internal static XMindStructure ParseStructure(string? structureClass)
    {
        if (string.IsNullOrWhiteSpace(structureClass))
            return XMindStructure.BalancedMap;
        var s = structureClass.Trim();
        if (s.Contains("org-chart", StringComparison.OrdinalIgnoreCase))
            return XMindStructure.OrgChartDown;
        if (s.Contains("logic.right", StringComparison.OrdinalIgnoreCase)
            || s.Contains("tree.right", StringComparison.OrdinalIgnoreCase))
            return XMindStructure.LogicRight;
        if (s.Contains("logic.left", StringComparison.OrdinalIgnoreCase)
            || s.Contains("tree.left", StringComparison.OrdinalIgnoreCase))
            return XMindStructure.LogicLeft;
        return XMindStructure.BalancedMap;
    }

    internal static string? ParseHexColor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var trimmed = raw.Trim();
        if (trimmed[0] != '#')
            return null;
        var hex = trimmed[1..];
        if (hex.Length == 3)
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        else if (hex.Length == 8)
            hex = hex[..6];
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return null;
        return $"#{(rgb >> 16) & 0xFF:X2}{(rgb >> 8) & 0xFF:X2}{rgb & 0xFF:X2}";
    }

    private static string? ParseHref(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var trimmed = raw.Trim();
        // Internal topic references (xmind:#id) are navigation links within XMind itself, not external URLs.
        if (trimmed.StartsWith("xmind:#", StringComparison.OrdinalIgnoreCase))
            return null;
        return Truncate(trimmed, MaxHrefLength);
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;
        var cut = maxLength;
        // Avoid splitting a UTF-16 surrogate pair.
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return string.Concat(text.AsSpan(0, cut).TrimEnd(), "\u2026");
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value) =>
        obj.TryGetProperty(name, out value);

    private static bool HasNonNullProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    // JsonElement.GetString throws InvalidOperationException when a JSON string contains a lone UTF-16 surrogate
    // (such as "\ud800"); refuse the file as damaged rather than surfacing a raw error.
    private static string? GetString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            throw NotXMind("invalid Unicode escape in content.json");
        }
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) ? GetString(value) : null;

    private static string? GetAttrLocal(XElement element, string localName) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static ConversionRefusedException NotXMind(string detail) => new("error.xmind_not_xmind", detail);

    private static ConversionRefusedException TooLarge(string detail) => new("error.document_too_large", detail);

    private sealed class ParseBudget(int maxTopics, int maxDepth, int maxSheets, int maxRelationships)
    {
        public int Sheets { get; private set; }
        public int Topics { get; private set; }
        public int Relationships { get; private set; }

        public void AddSheet()
        {
            if (++Sheets > maxSheets)
                throw TooLarge($"over {maxSheets:N0} sheets");
        }

        public void AddTopic()
        {
            if (++Topics > maxTopics)
                throw TooLarge($"over {maxTopics:N0} topics");
        }

        public void CheckDepth(int depth)
        {
            if (depth > maxDepth)
                throw TooLarge($"topic depth over {maxDepth}");
        }

        public void AddRelationship()
        {
            if (++Relationships > maxRelationships)
                throw TooLarge($"over {maxRelationships:N0} relationships");
        }
    }

    /// <summary>Stops XML reading if element nesting exceeds <paramref name="maxDepth"/>.</summary>
    private sealed class DepthLimitedXmlReader(XmlReader inner, string name, int maxDepth) : XmlReader
    {
        public override bool Read()
        {
            if (!inner.Read())
                return false;
            if (inner.NodeType == XmlNodeType.Element && inner.Depth >= maxDepth)
                throw TooLarge($"{name}: elements nested over {maxDepth} levels");
            return true;
        }

        public override XmlNodeType NodeType => inner.NodeType;
        public override string LocalName => inner.LocalName;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Prefix => inner.Prefix;
        public override string Name => inner.Name;
        public override string Value => inner.Value;
        public override bool HasValue => inner.HasValue;
        public override int Depth => inner.Depth;
        public override string BaseURI => inner.BaseURI;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override XmlSpace XmlSpace => inner.XmlSpace;
        public override string XmlLang => inner.XmlLang;
        public override int AttributeCount => inner.AttributeCount;
        public override bool EOF => inner.EOF;
        public override ReadState ReadState => inner.ReadState;
        public override XmlNameTable NameTable => inner.NameTable;
        public override XmlReaderSettings? Settings => inner.Settings;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override void ResolveEntity() => inner.ResolveEntity();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
