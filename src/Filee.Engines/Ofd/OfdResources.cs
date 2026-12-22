// The resources an OFD page draws with: fonts, pictures, colour spaces, drawing parameters and vector graphics by ID,
// the page's own before the document's. Files are looked up where the resource file says (BaseLoc) and, since writers
// differ, next to it, in its Res folder, in the document's folder and at the package's root.

using System.Xml.Linq;
using Filee.Engines.Fonts;
using Filee.Engines.Rendering;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

/// <summary>A font resource: the name it gives and its embedded program, if the file has a usable one.</summary>
internal sealed class OfdFont(string? name, string? part, PageFont? font, bool bold, bool italic)
{
    private Dictionary<int, int>? _characters;
    private bool _symbol;

    public string? Name { get; } = name;

    /// <summary>The embedded font's part; null when the font isn't embedded.</summary>
    public string? Part { get; } = part;

    /// <summary>The embedded font; null when there is none, or none that can be read.</summary>
    public PageFont? Font { get; } = font;

    public bool Bold { get; } = bold;

    public bool Italic { get; } = italic;

    /// <summary>The program turned out damaged while drawing: an installed font takes its place.</summary>
    public bool Damaged { get; set; }

    /// <summary>Whether the program's own face is bold or italic (OS/2 weight, head style), so nothing is simulated.</summary>
    public (bool Bold, bool Italic) Face
    {
        get
        {
            var style = Font!.Sfnt["head"] is { Length: >= 46 } head ? head[45] : 0;
            var weight = Font.Sfnt["OS/2"] is { Length: >= 6 } os2 ? os2[4] << 8 | os2[5] : 400;
            return ((style & 1) != 0 || weight >= 600, (style & 2) != 0);
        }
    }

    /// <summary>The embedded font's glyph for a character by its cmap; 0 when it has none.</summary>
    public ushort Glyph(int character)
    {
        _characters ??= Font!.Sfnt["cmap"] is { } cmap ? CmapTable.Read(cmap, out _symbol) : [];
        if (_characters.TryGetValue(character, out var glyph) || (_symbol && character < 0x100 && _characters.TryGetValue(0xF000 + character, out glyph)))
            return glyph > 0 && glyph < Font!.Sfnt.GlyphCount ? (ushort)glyph : (ushort)0;
        return 0;
    }
}

/// <summary>A colour space resource.</summary>
/// <param name="Channels">1 (grey), 3 (RGB) or 4 (CMYK).</param>
/// <param name="Maximum">The largest channel value (255 for 8 bits).</param>
/// <param name="Palette">Colours an Index picks from, as their channel values.</param>
internal sealed record OfdColorSpace(int Channels, double Maximum, string[] Palette, XpsColorProfile? Profile);

internal sealed class OfdResources(OfdResources? parent)
{
    private readonly Dictionary<string, OfdFont> _fonts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Part, string? Format)> _media = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> _parameters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OfdColorSpace> _colorSpaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> _graphics = new(StringComparer.Ordinal);
    private string? _defaultColorSpace;

    /// <summary>The colour space (ID) of colours that name none.</summary>
    public string? DefaultColorSpace
    {
        get => _defaultColorSpace ?? parent?.DefaultColorSpace;
        set => _defaultColorSpace = string.IsNullOrEmpty(value) ? null : value;
    }

    public OfdFont? Font(string id) => _fonts.GetValueOrDefault(id) ?? parent?.Font(id);

    public (string Part, string? Format)? Media(string id) => _media.TryGetValue(id, out var media) ? media : parent?.Media(id);

    public OfdColorSpace? ColorSpace(string id) => _colorSpaces.GetValueOrDefault(id) ?? parent?.ColorSpace(id);

    /// <summary>A vector graphic (CompositeGraphicUnit) and the resources its objects draw with.</summary>
    public (XElement Element, OfdResources Resources)? Graphic(string id) =>
        _graphics.TryGetValue(id, out var graphic) ? (graphic, this) : parent?.Graphic(id);

    /// <summary>A drawing parameter and the ones it is relative to, nearest first, each with the resources it is written in.</summary>
    public IEnumerable<(XElement Element, OfdResources Resources)> Parameters(string? id)
    {
        for (var hops = 0; id is not null && hops < 16 && Parameter(id) is { } found; hops++)
        {
            yield return found;
            id = OfdReader.Attr(found.Element, "Relative");
        }
    }

    private (XElement Element, OfdResources Resources)? Parameter(string id) =>
        _parameters.TryGetValue(id, out var parameter) ? (parameter, this) : parent?.Parameter(id);

    public void Add(string id, OfdFont font) => _fonts.TryAdd(id, font);

    public void Add(string id, string part, string? format) => _media.TryAdd(id, (part, format));

    public void Add(string id, OfdColorSpace space) => _colorSpaces.TryAdd(id, space);

    public void AddParameter(string id, XElement element) => _parameters.TryAdd(id, element);

    public void AddGraphic(string id, XElement element) => _graphics.TryAdd(id, element);
}

internal sealed partial class OfdDocument
{
    private readonly Dictionary<string, OfdResources> _pageResources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OfdFont> _fonts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKImage?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, XpsColorProfile?> _profiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The resource files a page or template names (PageRes), and a Res.xml next to it; the document's behind them.</summary>
    private OfdResources PageResources(XElement page, string part, Body body)
    {
        var folder = OfdPackage.DirName(part);
        List<string> files = [];
        foreach (var file in OfdReader.Children(page, "PageRes"))
        {
            var near = OfdPackage.Resolve(folder, file.Value);
            if ((_package.Has(near) ? near : OfdPackage.Resolve(body.Folder, file.Value)) is { } name)
                files.Add(name);
        }
        if (OfdPackage.Resolve(folder, "Res.xml") is { } beside && _package.Has(beside))
            files.Add(beside);
        if (files.Count == 0)
            return body.Resources;
        // Pages often name one file between them: it is read once.
        var key = $"{body.Folder}|{string.Join('|', files)}";
        if (!_pageResources.TryGetValue(key, out var resources))
        {
            _pageResources[key] = resources = new OfdResources(body.Resources);
            foreach (var file in files)
                LoadResources(resources, file, body.Folder);
        }
        return resources;
    }

    /// <summary>Reads a resource file into <paramref name="into"/> (IDs already there are kept).</summary>
    private void LoadResources(OfdResources into, string? name, string docFolder)
    {
        if (Part(name) is not { } root)
            return;
        var folder = OfdPackage.DirName(name!);
        var baseFolder = OfdPackage.Resolve(folder, OfdReader.Attr(root, "BaseLoc")) ?? folder;
        string? File(string? file) => new[] { baseFolder, folder, folder.Length == 0 ? "Res" : folder + "/Res", docFolder, "" }
            .Select(f => OfdPackage.Resolve(f, file)).FirstOrDefault(_package.Has);

        foreach (var element in root.Elements().SelectMany(group => group.Elements()))
        {
            if (OfdReader.Attr(element, "ID") is not { } id)
                continue;
            switch (element.Name.LocalName)
            {
                case "Font":
                    into.Add(id, Font(element, File(OfdReader.Child(element, "FontFile")?.Value ?? OfdReader.Attr(element, "FontFile"))));
                    break;
                case "MultiMedia":
                    var type = OfdReader.Attr(element, "Type");
                    if ((type is null || type.Equals("Image", StringComparison.OrdinalIgnoreCase))
                        && File(OfdReader.Attr(element, "MediaFile") ?? OfdReader.Child(element, "MediaFile")?.Value) is { } media)
                        into.Add(id, media, OfdReader.Attr(element, "Format"));
                    break;
                case "ColorSpace":
                    into.Add(id, ColorSpace(element, File(OfdReader.Attr(element, "Profile") ?? OfdReader.Child(element, "Profile")?.Value)));
                    break;
                case "DrawParam":
                    into.AddParameter(id, element);
                    break;
                case "CompositeGraphicUnit":
                    into.AddGraphic(id, element);
                    break;
            }
        }
    }

    /// <summary>A font resource. Resources that share a file share its program (and its style).</summary>
    private OfdFont Font(XElement element, string? part)
    {
        if (part is not null && _fonts.TryGetValue(part, out var known))
            return known;
        PageFont? font = null;
        try
        {
            // Filee's own parser reads the program before Skia does.
            if (part is not null && _package.Read(part, _package.Limits.MaxPartBytes) is { } data)
            {
                font = PageFont.FromData(PartialFont.Complete(data));
                _ = font.Typeface;
                Track(font);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            font?.Dispose();
            font = null;
        }
        var read = new OfdFont(OfdReader.Attr(element, "FontName") ?? OfdReader.Attr(element, "FamilyName"), part, font,
            OfdPageReader.Bool(OfdReader.Attr(element, "Bold"), false), OfdPageReader.Bool(OfdReader.Attr(element, "Italic"), false));
        if (part is not null)
            _fonts[part] = read;
        return read;
    }

    private OfdColorSpace ColorSpace(XElement element, string? profilePart)
    {
        var channels = OfdReader.Attr(element, "Type")?.Trim().ToUpperInvariant() switch
        {
            "GRAY" or "GREY" => 1,
            "CMYK" => 4,
            _ => 3,
        };
        var bits = OfdReader.Number(OfdReader.Attr(element, "BitsPerComponent")) is { } b and >= 1 and <= 16 ? (int)b : 8;
        string[] palette = [.. OfdReader.Children(OfdReader.Child(element, "Palette"), "CV").Take(65_536).Select(cv => cv.Value)];
        XpsColorProfile? profile = null;
        if (profilePart is not null && !_profiles.TryGetValue(profilePart, out profile))
        {
            profile = _profiles.Count < Budget.Limits.MaxProfiles && _package.Read(profilePart, Budget.Limits.MaxProfileBytes) is { } icc
                ? XpsColorProfile.Create(icc)
                : null;
            _profiles[profilePart] = profile;
        }
        return new OfdColorSpace(channels, (1 << bits) - 1, palette, profile?.Channels == channels ? profile : null);
    }

    /// <summary>
    /// The picture resource <paramref name="id"/>, its alpha taken from the picture <paramref name="mask"/> (white shows,
    /// black hides); null (and counted as left out) when it can't be drawn.
    /// </summary>
    internal SKImage? Picture(OfdResources resources, string? id, string? mask)
    {
        if (id is null)
            return null;
        var media = resources.Media(id);
        var maskMedia = mask is null ? null : resources.Media(mask);
        var key = $"{media?.Part}|{maskMedia?.Part}|{(media is null ? id : "")}";
        if (_pictures.TryGetValue(key, out var picture))
            return picture;
        if (media is { } found && Read(found) is { } image)
        {
            picture = image;
            if (maskMedia is { } alpha && Read(alpha) is { } maskImage)
            {
                picture = OfdPictures.Masked(image, maskImage) ?? image;
                maskImage.Dispose();
                if (!ReferenceEquals(picture, image))
                    image.Dispose();
            }
            Track(picture);
        }
        else
        {
            Session.PicturesLeftOut++;
        }
        _pictures[key] = picture;
        return picture;
    }

    private SKImage? Read((string Part, string? Format) media) =>
        OfdPictures.Decode(_package.Read(media.Part, _package.Limits.MaxPartBytes), media.Format ?? Path.GetExtension(media.Part), Budget.Limits.Document.MaxPicturePixels);
}
