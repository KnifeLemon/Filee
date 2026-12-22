// StarOffice 6 / 7 and OpenOffice.org 1.x files (.sxw, .sxc, .sxi, .sxd, and their templates .stw, .stc, .sti, .std;
// #2057) as the OpenDocument package they became: a ZIP like an ODT, with content.xml, styles.xml, meta.xml, Pictures/ and
// a folder per embedded object, whose XML StarOfficeXml translates. The OpenDocument readers read the result
// (OdfVariants.AsPackage), and .sxw → .odt is the result itself.
//
// Everything is read through DocumentPackage's limits. The XML parts name a DTD ("office.dtd"), which is passed over
// unread. Pictures and embedded files are copied as they are; macros, dialogs, settings, printer setups and the old
// thumbnails are left out. A file that is already OpenDocument inside, whatever its name says, is taken as it is.

using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using OdfNames = Filee.Engines.Hwp.Hwpx.Odt.Odf;

namespace Filee.Engines.Odf;

internal static class StarOfficePackage
{
    private const string SunTypes = "application/vnd.sun.xml.";
    private const string OdfTypes = "application/vnd.oasis.opendocument.";

    /// <summary>The media types of the old files: what office:body holds in them, and the media type they became.</summary>
    private static readonly Dictionary<string, (string Kind, string MimeType)> Types = new(StringComparer.Ordinal)
    {
        [SunTypes + "writer"] = ("text", OdfNames.MimeType),
        [SunTypes + "writer.template"] = ("text", OdfNames.TemplateMimeType),
        [SunTypes + "writer.global"] = ("text", OdfNames.MimeType),
        [SunTypes + "calc"] = ("spreadsheet", OdfVariants.SpreadsheetMimeType),
        [SunTypes + "calc.template"] = ("spreadsheet", OdfVariants.SpreadsheetTemplateMimeType),
        [SunTypes + "impress"] = ("presentation", OdfNames.PresentationMimeType),
        [SunTypes + "impress.template"] = ("presentation", OdfNames.PresentationTemplateMimeType),
        [SunTypes + "draw"] = ("drawing", OdfNames.GraphicsMimeType),
        [SunTypes + "draw.template"] = ("drawing", OdfNames.GraphicsTemplateMimeType),
        [SunTypes + "math"] = ("formula", OdfNames.FormulaMimeType),
        [SunTypes + "chart"] = ("chart", OdfTypes + "chart"),
    };

    /// <summary>What the body of a document of each OpenDocument family holds.</summary>
    private static readonly Dictionary<string, string> KindOfFamily = new(StringComparer.Ordinal)
    {
        ["odt"] = "text",
        ["ods"] = "spreadsheet",
        ["odp"] = "presentation",
        ["odg"] = "drawing",
    };

    /// <summary>Parts left out, by the folder or name they start with.</summary>
    private static readonly string[] LeftOut = ["META-INF/", "Basic/", "Dialogs/", "Configurations", "Thumbnails/", "layout-cache", "mimetype"];

    /// <summary>
    /// What the StarOffice / OpenOffice.org 1.x package at <paramref name="path"/> holds ("text", "presentation", ...),
    /// told by its media type or without one by content.xml; null for a package of another format.
    /// </summary>
    public static string? KindOf(string path, DocumentLimits limits)
    {
        using var package = DocumentPackage.Open(path, limits);
        if (MimeType(package) is { Length: > 0 } type)
            return Types.TryGetValue(type, out var known) ? known.Kind : null;
        return Load(package, "content.xml") is { } content && StarOfficeXml.IsOld(content) ? StarOfficeXml.KindOf(content) : null;
    }

    /// <summary>
    /// Writes the OpenDocument package of <paramref name="input"/> (a file of <paramref name="variant"/>) to
    /// <paramref name="output"/>, with <paramref name="mimeType"/> or, without one, the type the file's own became.
    /// </summary>
    /// <returns>False, and no file, when the input is an OpenDocument file already.</returns>
    /// <exception cref="InvalidDataException">The file is another type, damaged or encrypted.</exception>
    /// <exception cref="Core.Conversion.ConversionRefusedException">The file is past the document limits.</exception>
    public static bool ToOpenDocument(string input, string output, OdfVariant variant, string? mimeType, DocumentLimits limits, CancellationToken cancellationToken)
    {
        using var package = DocumentPackage.Open(input, limits,
            () => new InvalidDataException($"The file is not {variant.Kind} (it is not a ZIP package). It may be damaged."));
        var kind = KindOfFamily[variant.Family];
        var type = MimeType(package) is { Length: > 0 } named ? named : null;
        if (type is not null && !Types.ContainsKey(type))
        {
            if (type.StartsWith(OdfTypes, StringComparison.Ordinal))
                return false;
            throw new InvalidDataException($"The file is not {variant.Kind} ({type}).");
        }
        var manifest = Load(package, OdfVariants.ManifestPath);
        if (manifest?.Descendants().Any(e => e.Name.LocalName == "encryption-data") == true)
            throw new InvalidDataException("The file is protected with a password (encrypted). Open it in LibreOffice, remove the password (File → Properties → Security), save it and convert it again.");
        var content = Load(package, "content.xml") ?? throw new InvalidDataException($"The file is not {variant.Kind} (no content.xml).");
        if (!StarOfficeXml.IsOld(content))
        {
            if (content.Name.Namespace == OdfNames.Office)
                return false;
            throw new InvalidDataException($"The file is not {variant.Kind} (no office:document-content).");
        }
        var found = StarOfficeXml.KindOf(content) ?? (type is null ? kind : Types[type].Kind);
        if (found != kind)
            throw new InvalidDataException($"The file is not {variant.Kind} (it holds a {found}).");

        mimeType ??= type is null ? variant.MimeType : Types[type].MimeType;
        var types = MediaTypes(manifest);
        WriterTempFile.Write(output, file =>
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
            Text(zip, "mimetype", mimeType, CompressionLevel.NoCompression);
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new Dictionary<string, string>(StringComparer.Ordinal) { [""] = kind };
            var parts = new StringBuilder();
            foreach (var entry in package.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = entry.FullName;
                var leaf = name[(name.LastIndexOf('/') + 1)..];
                if (leaf is "" or "settings.xml" || !IsInside(name) || LeftOut.Any(part => name.StartsWith(part, StringComparison.Ordinal)) || !written.Add(name))
                    continue;
                if (leaf is "content.xml" or "styles.xml" or "meta.xml")
                {
                    var folder = name[..^leaf.Length];
                    if (!folders.TryGetValue(folder, out var holds))
                        folders[folder] = holds = KindOfObject(package, folder);
                    Translate(package, entry, name == "content.xml" ? content : null, holds, zip, cancellationToken);
                    FileEntry(parts, name, "text/xml");
                    continue;
                }
                // Pictures stored as they are (PNG, JPEG) stay stored: deflating them again gains nothing.
                var level = entry.CompressedLength >= entry.Length ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                using (var source = package.Open(entry))
                using (var copy = zip.CreateEntry(name, level).Open())
                    source.CopyTo(copy);
                FileEntry(parts, name, types.GetValueOrDefault(name, ""));
            }
            foreach (var folder in folders.Keys.Where(f => f.Length > 0))
            {
                var old = types.GetValueOrDefault(folder, "");
                FileEntry(parts, folder, Types.TryGetValue(old, out var known) ? known.MimeType : old);
            }
            Text(zip, OdfVariants.ManifestPath,
                $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><manifest:manifest xmlns:manifest=\"{OdfNames.Manifest.NamespaceName}\" manifest:version=\"{OdfNames.Version}\">"
                + $"<manifest:file-entry manifest:full-path=\"/\" manifest:version=\"{OdfNames.Version}\" manifest:media-type=\"{mimeType}\"/>{parts}</manifest:manifest>",
                CompressionLevel.Optimal);
        });
        return true;
    }

    /// <summary>Whether a part's name stays inside the package's own folder.</summary>
    private static bool IsInside(string name) => name[0] is not ('/' or '\\') && !name.Split('/', '\\').Contains("..");

    /// <summary>One XML part in its new words; an object that isn't the old XML (a formula's MathML) only loses its DTD.</summary>
    private static void Translate(DocumentPackage package, ZipArchiveEntry entry, XElement? loaded, string kind, ZipArchive zip, CancellationToken cancellationToken)
    {
        var root = loaded ?? Load(package, entry);
        var part = StarOfficeXml.IsOld(root) ? StarOfficeXml.Translate(root, kind, cancellationToken) : root;
        using var target = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal).Open();
        using var writer = XmlWriter.Create(target, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CheckCharacters = false });
        part.WriteTo(writer);
    }

    /// <summary>What an embedded object holds, from its content.xml.</summary>
    private static string KindOfObject(DocumentPackage package, string folder) =>
        Load(package, folder + "content.xml") is { } root && StarOfficeXml.IsOld(root) && StarOfficeXml.KindOf(root) is { } kind ? kind : "text";

    /// <summary>The manifest's media types by path.</summary>
    private static Dictionary<string, string> MediaTypes(XElement? manifest)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in manifest?.Elements().Where(e => e.Name.LocalName == "file-entry") ?? [])
        {
            string? Value(string name) => entry.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
            if (Value("full-path") is { } path && Value("media-type") is { } type)
                types.TryAdd(path, type);
        }
        return types;
    }

    private static void FileEntry(StringBuilder manifest, string path, string type) =>
        manifest.Append($"<manifest:file-entry manifest:full-path=\"{OdfXml.Escape(path)}\" manifest:media-type=\"{OdfXml.Escape(type)}\"/>");

    private static string? MimeType(DocumentPackage package) =>
        package.GetEntry("mimetype") is { } entry && package.ReadBytes(entry, 256) is { } bytes ? Encoding.ASCII.GetString(bytes).Trim() : null;

    private static XElement? Load(DocumentPackage package, string name) => package.GetEntry(name) is { } entry ? Load(package, entry) : null;

    /// <summary>The root of an XML part, its DTD passed over; a damaged one is invalid data.</summary>
    private static XElement Load(DocumentPackage package, ZipArchiveEntry entry)
    {
        try
        {
            return package.LoadXml(entry, preserveWhitespace: true, ignoreDtd: true).Root!;
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"The file cannot be read ({entry.FullName} is not valid XML). It may be damaged or encrypted. {ex.Message}", ex);
        }
    }

    private static void Text(ZipArchive zip, string name, string text, CompressionLevel level)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, level).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
