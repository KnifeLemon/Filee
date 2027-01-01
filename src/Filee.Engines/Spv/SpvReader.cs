// SPSS Statistics Viewer (.spv) output files (SPSS 16 and later) → HDocument: the ZIP package's structure
// members (outputViewer*.xml) give the outline, text, tables, notes, charts and pictures; detail members hold
// the table data (light or legacy binary), chart data and PNG pictures.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Spv;

/// <summary>Reads an SPSS Viewer output archive into the document model used by every document writer.</summary>
internal sealed class SpvReader
{
    private static readonly Regex StructureMember = new(@"^outputViewer(\d+)(_heading)?\.xml$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private const int MaxStructureMembers = 100_000;

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries;
    private readonly BoundedXml _xml = new(BoundedXml.MaxPartBytes, BoundedXml.MaxPackageBytes, 2_000_000);
    private readonly UnpackLimit _unpack;
    private readonly string _mediaFolder;
    private readonly HDocument _document = new();
    private readonly HSection _section = new();
    private int _mediaIndex;
    private int _pictureCount;
    private int _tableCount;
    private int _chartCount;

    private SpvReader(ZipArchive zip, Dictionary<string, ZipArchiveEntry> entries, string path, string mediaFolder)
    {
        _zip = zip;
        _entries = entries;
        _mediaFolder = mediaFolder;
        _unpack = UnpackLimit.For(path);
        _document.Sections.Add(_section);
    }

    /// <summary>Reads <paramref name="path"/>; extracted pictures and rendered charts go into <paramref name="mediaFolder"/>.</summary>
    public static HDocument Read(string path, string mediaFolder) => Nesting.OnLargeStack(() =>
    {
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(path);
        }
        catch (InvalidDataException)
        {
            throw new ConversionRefusedException("error.unsupported_source", "The file is not a valid SPSS Viewer (.spv) archive.");
        }
        using (zip)
        {
            var entries = NormalizeEntries(zip);
            if (!entries.Keys.Any(k => StructureMember.IsMatch(k)) && !entries.ContainsKey("META-INF/MANIFEST.MF"))
                throw new ConversionRefusedException("error.unsupported_source", "The file is not an SPSS Viewer (.spv) output archive.");
            var reader = new SpvReader(zip, entries, path, mediaFolder);
            reader.ReadPackage();
            return reader._document;
        }
    });

    private static Dictionary<string, ZipArchiveEntry> NormalizeEntries(ZipArchive zip)
    {
        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name) && !e.FullName.EndsWith('/'))
            .Select(e => (Entry: e, Name: e.FullName.Replace('\\', '/').TrimStart('/')))
            .ToList();
        var prefix = CommonDirectoryPrefix(files.Select(f => f.Name).ToList());
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, name) in files)
        {
            var normalized = prefix.Length > 0 && name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
            entries.TryAdd(normalized, entry);
        }
        return entries;
    }

    private static string CommonDirectoryPrefix(List<string> names)
    {
        if (names.Count == 0)
            return "";
        var split = names.Select(n => n.Split('/')).ToList();
        var shared = split.Min(s => s.Length - 1);
        var common = 0;
        while (common < shared && split.All(s => string.Equals(s[common], split[0][common], StringComparison.Ordinal)))
            common++;
        return common == 0 ? "" : string.Join('/', split[0].Take(common)) + "/";
    }

    private void ReadPackage()
    {
        var members = _entries
            .Where(e => StructureMember.IsMatch(e.Key))
            .Select(e =>
            {
                var match = StructureMember.Match(e.Key);
                var number = long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : long.MaxValue;
                return (Number: number, Heading: match.Groups[2].Success, Name: e.Key, Entry: e.Value);
            })
            .OrderBy(m => m.Number).ThenBy(m => m.Heading).ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToList();
        if (members.Count == 0)
            throw new ConversionRefusedException("error.unsupported_source", "The SPSS Viewer archive has no outputViewer structure members.");
        if (members.Count > MaxStructureMembers)
            throw new ConversionRefusedException("error.document_too_large", "The SPSS Viewer archive has too many output items.");
        foreach (var member in members)
        {
            var xml = _xml.Load(member.Entry);
            if (xml.Root is null || !xml.Root.Name.LocalName.Equals("heading", StringComparison.OrdinalIgnoreCase))
                throw new ConversionRefusedException("error.unsupported_source", $"The SPSS output item {member.Name} has no heading root.");
            foreach (var child in xml.Root.Elements())
            {
                var name = child.Name.LocalName.ToLowerInvariant();
                if (name is "label" or "pagesetup")
                    continue;
                ReadNode(child, _section.Blocks, 0);
            }
        }
        if (_section.Blocks.Count == 0)
            _section.Blocks.Add(new HParagraph());
    }

    private void ReadNode(XElement element, List<HBlock> blocks, int depth)
    {
        if (depth > 64)
            return;
        switch (element.Name.LocalName.ToLowerInvariant())
        {
            case "heading":
                foreach (var child in element.Elements())
                    ReadNode(child, blocks, depth + 1);
                break;
            case "container":
                foreach (var child in element.Elements())
                {
                    var name = child.Name.LocalName.ToLowerInvariant();
                    if (name == "label")
                        continue;
                    ReadNode(child, blocks, depth + 1);
                }
                break;
            case "text":
                ReadTextBlock(element, blocks);
                break;
            case "table":
                ReadTable(element, blocks);
                break;
            case "graph":
                ReadGraph(element, blocks);
                break;
            case "object":
                ReadObject(element, blocks);
                break;
            case "image":
                ReadImage(element, blocks);
                break;
            case "model":
            case "tree":
                break;
            default:
                break;
        }
    }

    private void ReadTextBlock(XElement textElement, List<HBlock> blocks)
    {
        var htmlElement = textElement.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("html", StringComparison.OrdinalIgnoreCase));
        var raw = htmlElement?.Value;
        if (string.IsNullOrWhiteSpace(raw))
            return;
        var html = NormalizeHtml(raw);
        var options = new HtmlReadOptions
        {
            BaseFolder = _mediaFolder,
            MediaFolder = _mediaFolder,
            ResourceRoot = _mediaFolder,
        };
        var content = HtmlReader.Parse(html, options);
        if (content.Blocks.Count > 0)
            blocks.AddRange(content.Blocks);
    }

    private static string NormalizeHtml(string raw)
    {
        var trimmed = raw.TrimStart();
        var lower = trimmed.ToLowerInvariant();
        if (lower.StartsWith("<html", StringComparison.Ordinal) || lower.StartsWith("<!doctype", StringComparison.Ordinal))
            return trimmed;
        var headEnd = lower.LastIndexOf("</head>", StringComparison.Ordinal);
        string head;
        string body;
        if (headEnd >= 0)
        {
            head = trimmed[..(headEnd + "</head>".Length)];
            body = trimmed[(headEnd + "</head>".Length)..];
        }
        else
        {
            head = "<head></head>";
            body = trimmed;
        }
        if (body.Contains("<body", StringComparison.OrdinalIgnoreCase))
            return "<!DOCTYPE html><html>" + head + body + "</html>";
        return "<!DOCTYPE html><html>" + head + "<body><p>" + body + "</p></body></html>";
    }

    private void ReadTable(XElement tableElement, List<HBlock> blocks)
    {
        if (++_tableCount > 20_000)
            throw new ConversionRefusedException("error.document_too_large", "The SPSS Viewer archive has too many tables.");
        var structure = Descendant(tableElement, "tableStructure") ?? tableElement;
        var dataPath = ChildText(structure, "dataPath");
        var xmlPath = ChildText(structure, "path");
        var subtype = tableElement.Attribute("subType")?.Value ?? "";
        var type = tableElement.Attribute("type")?.Value ?? "table";
        if (string.IsNullOrWhiteSpace(dataPath))
        {
            if (!string.IsNullOrWhiteSpace(xmlPath))
                AddLegacyTable(blocks, xmlPath, null, subtype, type);
            return;
        }
        if (!_entries.TryGetValue(dataPath.Trim(), out var entry))
            return;
        var bytes = _unpack.Read(entry, BoundedXml.MaxPartBytes);
        if (!string.IsNullOrWhiteSpace(xmlPath) && !dataPath.Contains("light", StringComparison.OrdinalIgnoreCase))
        {
            AddLegacyTable(blocks, xmlPath, bytes, subtype, type);
            return;
        }
        var table = SpvLightTable.Parse(bytes);
        blocks.AddRange(table.BuildBlocks());
    }

    private void AddLegacyTable(List<HBlock> blocks, string xmlPath, byte[]? dataBytes, string subtype, string type)
    {
        if (!_entries.TryGetValue(xmlPath.Trim(), out var xmlEntry))
            return;
        var xml = _xml.Load(xmlEntry);
        blocks.AddRange(SpvLegacyTable.Build(xml, dataBytes, subtype, type));
    }

    private void ReadGraph(XElement graphElement, List<HBlock> blocks)
    {
        if (++_chartCount > 5_000)
            throw new ConversionRefusedException("error.document_too_large", "The SPSS Viewer archive has too many charts.");
        var path = ChildText(graphElement, "path");
        var dataPath = ChildText(graphElement, "dataPath");
        if (string.IsNullOrWhiteSpace(path) || !_entries.TryGetValue(path.Trim(), out var xmlEntry))
            return;
        var xml = _xml.Load(xmlEntry);
        byte[]? data = null;
        if (!string.IsNullOrWhiteSpace(dataPath) && _entries.TryGetValue(dataPath.Trim(), out var dataEntry))
            data = _unpack.Read(dataEntry, BoundedXml.MaxPartBytes);
        EnsureMediaFolder();
        var chartBlocks = SpvChart.Build(xml, data, _mediaFolder, ref _mediaIndex);
        blocks.AddRange(chartBlocks);
    }

    private void ReadObject(XElement objectElement, List<HBlock> blocks)
    {
        var uri = objectElement.Attribute("uri")?.Value;
        if (string.IsNullOrWhiteSpace(uri))
            return;
        AddPicture(uri.Trim(), blocks);
    }

    private void ReadImage(XElement imageElement, List<HBlock> blocks)
    {
        var dataPath = ChildText(imageElement, "dataPath");
        if (string.IsNullOrWhiteSpace(dataPath))
            return;
        AddPicture(dataPath.Trim(), blocks);
    }

    private void AddPicture(string memberName, List<HBlock> blocks)
    {
        if (!_entries.TryGetValue(memberName, out var entry))
            return;
        var bytes = _unpack.Read(entry, BoundedXml.MaxPartBytes);
        if (bytes.Length == 0)
            return;
        EnsureMediaFolder();
        var extension = bytes.AsSpan() switch
        {
            [0x89, 0x50, 0x4E, 0x47, ..] => ".png",
            [0xFF, 0xD8, ..] => ".jpg",
            [0x47, 0x49, 0x46, 0x38, ..] => ".gif",
            [0x42, 0x4D, ..] => ".bmp",
            _ => ".bin",
        };
        var file = Path.Combine(_mediaFolder, $"spv-picture-{++_pictureCount}{extension}");
        File.WriteAllBytes(file, bytes);
        var paragraph = new HParagraph { Format = new HParaFormat(Align: HAlign.Center, After: 120) };
        paragraph.Inlines.Add(new HImage(file));
        blocks.Add(paragraph);
    }

    private void EnsureMediaFolder() => Directory.CreateDirectory(_mediaFolder);

    private static XElement? Descendant(XElement element, string localName) =>
        element.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    private static string? ChildText(XElement element, string localName) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
}
