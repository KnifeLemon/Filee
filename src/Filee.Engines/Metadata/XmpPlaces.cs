// Takes the place out of an XMP packet (ISO 16684-1: RDF in XML) and reads the little else Filee needs of one: the
// picture's orientation, and whether the file says it holds another picture or a video. The packet keeps its length,
// filled up with the white space XMP packets are padded with, so whatever holds it needn't change. A property that names
// a place goes whole, whatever is in it, from any namespace.
//
// The text is the file's: no DTD, so no entities of its own, and a limit on its size and on how deep it nests. A packet
// that isn't well-formed XML is refused, as nobody can say what it holds.

using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Filee.Engines.Metadata;

internal static class XmpPlaces
{
    private const int MaxDepth = 200;

    internal const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private const string Tiff = "http://ns.adobe.com/tiff/1.0/";
    internal const string Meta = "adobe:ns:meta/";
    private const string GainMap = "http://ns.adobe.com/hdr-gain-map/1.0/";
    private const string GoogleCamera = "http://ns.google.com/photos/1.0/camera/";
    private const string GoogleContainer = "http://ns.google.com/photos/1.0/container/";

    /// <summary>W3C's basic geo vocabulary: latitude and longitude under names of their own.</summary>
    private const string Geo = "http://www.w3.org/2003/01/geo/wgs84_pos#";

    /// <summary>
    /// Takes every place out of <paramref name="packet"/>, in it. True when there was one. Refuses a packet it can't
    /// read, or one that wouldn't fit in its place any more.
    /// </summary>
    public static bool Remove(byte[] packet, CleanPlan plan)
    {
        if (Load(packet, plan) is not { } document)
            return false;
        if (SaysMore(document))
            plan.HoldsMore = true;
        if (!TakePlaces(document))
            return false;
        var text = Write(document);
        if (text.Length > packet.Length)
        {
            // Written a little longer than it was: without the white space between the elements, and <a/> not as <a />.
            document = Load(packet, plan, ignoreWhitespace: true)!;
            TakePlaces(document);
            text = Tight(Write(document), document);
        }
        if (text.Length > packet.Length)
            throw new MetadataRefusedException("The XMP doesn't fit in its place any more.");
        Pad(text, packet);
        // Read again, as anything else would.
        if (Load(packet, plan) is { } again && TakePlaces(again))
            throw new MetadataRefusedException("The place doesn't come out of the file's XMP.");
        return true;
    }

    /// <summary>The orientation <paramref name="packet"/> gives, or null; null too when it can't be read.</summary>
    public static int? OrientationOf(byte[] packet, CleanPlan plan)
    {
        try
        {
            if (Load(packet, plan) is not { } document)
                return null;
            if (SaysMore(document))
                plan.HoldsMore = true;
            foreach (var (element, attribute, own) in Properties(document))
            {
                var name = attribute?.Name ?? element.Name;
                if (own && name.NamespaceName == Tiff && name.LocalName == "Orientation")
                    return int.TryParse((attribute?.Value ?? element.Value).Trim(), out var turned) && turned is >= 1 and <= 8 ? turned : null;
            }
        }
        catch (MetadataRefusedException)
        {
            // All of it goes: what it said turned no viewer's picture either.
        }
        return null;
    }

    /// <summary>A packet that holds the orientation and nothing else.</summary>
    public static byte[] OnlyOrientation(int orientation) => Encoding.UTF8.GetBytes(
        $"<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"{Meta}\"><rdf:RDF xmlns:rdf=\"{Rdf}\">"
        + $"<rdf:Description rdf:about=\"\" xmlns:tiff=\"{Tiff}\" tiff:Orientation=\"{orientation}\"/></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>");

    /// <summary>The packet's XML, or null when there is nothing but white space and padding.</summary>
    internal static XDocument? Load(byte[] packet, CleanPlan plan, bool ignoreWhitespace = false)
    {
        var first = packet.AsSpan().IndexOfAnyExcept(" \t\r\n\0"u8);
        if (first < 0)
            return null;
        var end = packet.AsSpan().LastIndexOfAnyExcept(" \t\r\n\0"u8) + 1;
        // UTF-16: the nought after the last letter can be half of it.
        if ((end - first) % 2 != 0 && end < packet.Length && packet.AsSpan(first, Math.Min(end - first, 64)).Contains((byte)0))
            end++;
        var bytes = packet[first..end];
        try
        {
            // How deep it nests first, on the reader alone.
            using (var reader = XmlReader.Create(new MemoryStream(bytes), Settings(ignoreWhitespace)))
            {
                for (var read = 0; reader.Read(); read++)
                {
                    if (reader.Depth > MaxDepth)
                        throw new MetadataRefusedException("The file's XMP is nested too deep.");
                    if (read % 4096 == 0)
                        plan.Check();
                }
            }
            using var again = XmlReader.Create(new MemoryStream(bytes), Settings(ignoreWhitespace));
            return XDocument.Load(again, LoadOptions.PreserveWhitespace);
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException)
        {
            throw new MetadataRefusedException("The file's XMP can't be read.");
        }
    }

    private static XmlReaderSettings Settings(bool ignoreWhitespace) => new()
    {
        IgnoreWhitespace = ignoreWhitespace,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        CheckCharacters = false,
        MaxCharactersInDocument = CleanPlan.MaxBlock,
    };

    internal static byte[] Write(XDocument document)
    {
        using var output = new MemoryStream();
        try
        {
            using var writer = XmlWriter.Create(output, new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                OmitXmlDeclaration = true,
                ConformanceLevel = ConformanceLevel.Fragment,
                NewLineHandling = NewLineHandling.Entitize,
                CheckCharacters = false,
            });
            foreach (var node in document.Nodes())
                node.WriteTo(writer);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or XmlException)
        {
            throw new MetadataRefusedException("The file's XMP can't be written again.");
        }
        return output.ToArray();
    }

    /// <summary>
    /// The blank the writer puts before the end of an empty element taken out. A ">" of the text itself is written as
    /// an entity, but in comments and the like, which a packet of only elements, texts and marks doesn't have.
    /// </summary>
    private static byte[] Tight(byte[] text, XDocument document) =>
        document.DescendantNodes().All(n => n is XElement or XText and not XCData or XProcessingInstruction)
            ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(text).Replace(" />", "/>", StringComparison.Ordinal)) : text;

    /// <summary>
    /// Fills <paramref name="packet"/> with <paramref name="text"/>, the white space before its closing mark.
    /// </summary>
    internal static void Pad(byte[] text, byte[] packet)
    {
        var end = text.AsSpan().LastIndexOf("<?xpacket end"u8);
        if (end < 0)
            end = text.Length;
        text.AsSpan(0, end).CopyTo(packet);
        var room = packet.Length - text.Length;
        for (var i = 0; i < room; i++)
            packet[end + i] = (byte)(i % 100 == 0 ? '\n' : ' ');
        text.AsSpan(end).CopyTo(packet.AsSpan(end + room));
    }

    private static bool TakePlaces(XDocument document)
    {
        // Found first, taken after: the tree isn't changed while it is walked.
        var places = Properties(document).Where(p => IsPlace(p.Attribute?.Name ?? p.Element.Name, p.Own)).ToList();
        foreach (var (element, attribute, _) in places)
        {
            if (attribute is not null)
                attribute.Remove();
            else if (element.Parent is not null)
                element.Remove();
            else
                throw new MetadataRefusedException("The file's XMP can't be read."); // no XMP: a place is all of it
        }
        return places.Count > 0;
    }

    private static bool IsPlace(XName name, bool own)
    {
        if (name.NamespaceName == Geo)
            return true;
        // As ExifTool names a field after its property: "shotLocation" is ShotLocation.
        var field = char.ToUpperInvariant(name.LocalName[0]) + name.LocalName[1..];
        return PlaceNames.IsPlaceAnywhere(field) || own && PlaceNames.IsAddress(field)
            || field.Contains("geolocation", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The packet says the file holds a gain map, a second picture or a video.</summary>
    private static bool SaysMore(XDocument document) => Properties(document).Any(p =>
    {
        var name = p.Attribute?.Name ?? p.Element.Name;
        return name.NamespaceName == GainMap || name.NamespaceName.StartsWith(GoogleContainer, StringComparison.Ordinal)
            || name.NamespaceName == GoogleCamera && name.LocalName is "MicroVideo" or "MotionPhoto"
                && (p.Attribute?.Value ?? p.Element.Value).Trim() != "0";
    });

    /// <summary>
    /// Every property, as an element or an attribute; <c>Own</c>: one of the picture's, not a part of a structure.
    /// </summary>
    private static IEnumerable<(XElement Element, XAttribute? Attribute, bool Own)> Properties(XDocument document)
    {
        if (document.Root is null)
            yield break;
        var waiting = new Stack<(XElement Element, bool Inside)>();
        waiting.Push((document.Root, false));
        while (waiting.TryPop(out var next))
        {
            var (element, inside) = next;
            var frame = element.Name.NamespaceName is Rdf or Meta;
            if (!frame)
                yield return (element, null, !inside);
            foreach (var attribute in element.Attributes())
            {
                if (!attribute.IsNamespaceDeclaration && attribute.Name.NamespaceName is not (Rdf or Meta or "http://www.w3.org/XML/1998/namespace"))
                    yield return (element, attribute, frame && !inside);
            }
            foreach (var child in element.Elements())
                waiting.Push((child, inside || !frame));
        }
    }
}
