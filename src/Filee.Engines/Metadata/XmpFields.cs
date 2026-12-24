// Reads the properties of an XMP packet (ISO 16684-1) as fields, and changes single ones. The packet is read by the
// limits of XmpPlaces: no DTD, a limit on its size and on how deep it nests. A property is changed where it is, in the
// form it should have (a title a text for each language, keywords a list); one that is there twice, or in a form Filee
// can't tell apart, is shown and refused. Everything else in the packet stays: it is read again and compared.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Filee.Engines.Metadata;

/// <summary>An XMP field ("XMP-dc:Title") given a value (an entry each for a list), or, with none, taken out.</summary>
internal sealed record XmpChange(string Key, IReadOnlyList<string>? Items);

internal static partial class XmpFields
{
    /// <summary>The largest packet read: its tree takes many times its size in memory. The usual one has some KB.</summary>
    internal const int MaxPacket = 4 * 1024 * 1024;

    /// <summary>The most entries of a list shown: one longer is left out, never cut.</summary>
    private const int MaxEntries = 1000;

    /// <summary>White space for a packet that got longer, so that the next change fits in its place.</summary>
    private const int Padding = 2048;

    private const string DefaultLanguage = "x-default";

    private static readonly XNamespace Rdf = XmpPlaces.Rdf;

    private static readonly XName Root = Rdf + "RDF", Description = Rdf + "Description", Item = Rdf + "li", About = Rdf + "about", ParseType = Rdf + "parseType",
        Resource = Rdf + "resource", Language = XNamespace.Xml + "lang";

    /// <summary>One property where it is: an element of a description, or an attribute.</summary>
    private readonly record struct Property(XElement Parent, XElement? Element, XAttribute? Attribute)
    {
        public XName Name => Element?.Name ?? Attribute!.Name;

        /// <summary>
        /// The prefix the property's group has in the window: the namespace's usual one, or the file's for one Filee
        /// doesn't know, unless that means another namespace.
        /// </summary>
        public string? Prefix
        {
            get
            {
                if (XmpNames.PrefixOf(Name.NamespaceName) is { } known)
                    return known;
                var here = (Element ?? Parent).GetPrefixOfNamespace(Name.Namespace);
                return string.IsNullOrEmpty(here) || here is "x" or "rdf" || XmpNames.NamespaceOf(here) is not null ? null : here;
            }
        }
    }

    // ───────── Reading ─────────

    /// <summary>Adds the packet's fields to <paramref name="fields"/>. Refuses one it can't read.</summary>
    public static void Read(byte[] packet, FieldList fields, CleanPlan plan)
    {
        if (Load(packet, plan) is not { } document)
            return;
        fields.Add("XMP", "XMP-x", "XMPToolkit", document.Root?.Attribute(XName.Get("xmptk", XmpPlaces.Meta))?.Value);
        if (Descriptions(document).Select(d => d.Attribute(About)?.Value).FirstOrDefault(about => !string.IsNullOrEmpty(about)) is { } about)
            fields.Add("XMP", "XMP-rdf", "About", about);
        var properties = Properties(document).ToList();
        var twice = properties.GroupBy(p => p.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var property in properties)
        {
            plan.Check();
            if (property.Prefix is { } prefix)
                Add(property, prefix, fields, canWrite: !XmpNames.IsFixed(prefix) && !twice.Contains(property.Name));
        }
    }

    private static XDocument? Load(byte[] packet, CleanPlan plan) =>
        packet.Length <= MaxPacket ? XmpPlaces.Load(packet, plan) : throw new MetadataRefusedException("The file's XMP is longer than Filee reads.");

    private static void Add(Property property, string prefix, FieldList fields, bool canWrite)
    {
        var (group, local) = ("XMP-" + prefix, property.Name.LocalName);
        if (Parts(property) is { } parts)
        {
            foreach (var part in parts.GroupBy(p => p.Name).Where(g => g.Count() <= MaxEntries))
            {
                if (XmpNames.PartOf(prefix, local, part.Key) is { } name)
                    fields.Add("XMP", group, name, [.. part.Select(p => p.Name is "when" or "lastModifyDate" ? MetadataDates.FromIso(p.Value) : p.Value)]);
            }
            return;
        }
        if (XmpNames.Find(prefix, local) is not { } listed)
            return;
        if (Alternatives(property) is { } texts)
        {
            foreach (var (language, text) in texts)
            {
                if (language is null or DefaultLanguage)
                    fields.Add("XMP", group, listed.Name, [text], canWrite && texts.Count(t => t.Language is null or DefaultLanguage) == 1);
                else if (LanguageCode().IsMatch(language))
                    fields.Add("XMP", group, $"{listed.Name}-{language}", [text]);
            }
            return;
        }
        if (Entries(property) is not { Count: > 0 and <= MaxEntries } items)
            return;
        var shown = items.Select(listed.Form.Shown).OfType<string>().ToList();
        if (shown.Count == items.Count)
            fields.Add("XMP", group, listed.Name, shown, canWrite && listed.Form.Raw is not null);
    }

    [GeneratedRegex(@"\A[A-Za-z]{2,8}(-[A-Za-z0-9]{1,8}){0,3}\z")]
    private static partial Regex LanguageCode();

    private static XElement? RdfOf(XDocument document) => document.Root is not { } root ? null : root.Name == Root ? root : root.Element(Root);

    private static IEnumerable<XElement> Descriptions(XDocument document) => RdfOf(document)?.Elements(Description) ?? [];

    private static IEnumerable<Property> Properties(XDocument document)
    {
        foreach (var description in Descriptions(document))
        {
            foreach (var attribute in OwnAttributes(description))
                yield return new Property(description, null, attribute);
            foreach (var element in description.Elements().Where(e => e.Name.Namespace != Rdf && e.Name.NamespaceName.Length > 0))
                yield return new Property(description, element, null);
        }
    }

    /// <summary>The attributes that are properties themselves.</summary>
    private static IEnumerable<XAttribute> OwnAttributes(XElement element) =>
        element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace != Rdf && a.Name.Namespace != XNamespace.Xml && a.Name.NamespaceName.Length > 0);

    /// <summary>The list in the property, of whatever kind; null when it isn't one.</summary>
    private static XElement? ListOf(Property property) =>
        property.Element?.Elements().Take(2).ToList() is [var list] && (list.Name == Rdf + "Bag" || list.Name == Rdf + "Seq" || list.Name == Rdf + "Alt") ? list : null;

    /// <summary>The text of an element that holds nothing else, or the address it points at; null for a structure.</summary>
    private static string? TextOf(XElement element) =>
        element.HasElements || element.Attribute(ParseType) is not null || OwnAttributes(element).Any() ? null : element.Attribute(Resource)?.Value ?? element.Value;

    /// <summary>The property's text or its list's entries; null when it holds something else.</summary>
    private static List<string>? Entries(Property property)
    {
        if (property.Attribute is { } attribute)
            return [attribute.Value];
        if (ListOf(property) is not { } list)
            return TextOf(property.Element!) is { } text ? [text] : null;
        var entries = list.Elements().Take(MaxEntries + 1).ToList();
        var texts = entries.Where(e => e.Name == Item).Select(TextOf).OfType<string>().ToList();
        return texts.Count == entries.Count ? texts : null;
    }

    /// <summary>The texts of a property that has one for each language; null for another.</summary>
    private static List<(string? Language, string Text)>? Alternatives(Property property)
    {
        if (ListOf(property) is not { } list || list.Name != Rdf + "Alt" || Entries(property) is not { Count: <= MaxEntries } texts)
            return null;
        var languages = list.Elements().Select(e => e.Attribute(Language)?.Value).ToList();
        return languages.TrueForAll(l => l is null) ? null : [.. languages.Zip(texts)];
    }

    /// <summary>The simple parts of a structure, or of each in a list of them; null when the property is no structure.</summary>
    private static List<(string Name, string Value)>? Parts(Property property)
    {
        if (property.Element is not { } element)
            return null;
        var structures = ListOf(property) is { } list ? list.Elements(Item).ToList() : [element];
        if (structures.TrueForAll(s => TextOf(s) is not null))
            return null;
        var parts = new List<(string, string)>();
        foreach (var structure in structures)
        {
            // The parts are in the element itself, or in a description of their own.
            var holder = structure.Elements().Take(2).ToList() is [var only] && only.Name == Description ? only : structure;
            parts.AddRange(OwnAttributes(holder).Select(a => (a.Name.LocalName, a.Value)));
            foreach (var part in holder.Elements().Where(e => e.Name.Namespace != Rdf))
            {
                if (TextOf(part) is { } text)
                    parts.Add((part.Name.LocalName, text));
            }
        }
        return parts;
    }

    /// <summary>The listed property a field's key names, or null.</summary>
    public static XmpName? Known(string key) =>
        key.Split(':') is [var group, var name] && group.StartsWith("XMP-", StringComparison.Ordinal) && !XmpNames.IsFixed(group[4..]) ? XmpNames.Named(group[4..], name) : null;

    /// <summary>
    /// What the field shows once <paramref name="items"/> are written, or null when it can't hold them. One that isn't
    /// listed holds any text.
    /// </summary>
    public static IReadOnlyList<string>? Shown(string key, IReadOnlyList<string> items)
    {
        var form = Known(key)?.Form ?? XmpForm.Plain;
        var shown = items.Select(i => Raw(form, i)).OfType<string>().Select(form.Shown).OfType<string>().ToList();
        return shown.Count == items.Count ? shown : null;
    }

    /// <summary>The text for the file, or null when the field or XML can't hold it.</summary>
    private static string? Raw(XmpForm form, string text)
    {
        if (form.Raw?.Invoke(text) is not { } raw)
            return null;
        for (var i = 0; i < raw.Length; i++)
        {
            if (i + 1 < raw.Length && XmlConvert.IsXmlSurrogatePair(raw[i + 1], raw[i]))
                i++;
            else if (!XmlConvert.IsXmlChar(raw[i]))
                return null;
        }
        return raw;
    }

    // ───────── Changing ─────────

    /// <summary>
    /// The packet with <paramref name="changes"/>: as long as it was when they fit, longer otherwise; null when there is
    /// none and none is needed. Refuses what can't be changed alone.
    /// </summary>
    /// <param name="packet">The packet, or null to start one.</param>
    /// <param name="most">The longest there is room for.</param>
    public static byte[]? Change(byte[]? packet, IReadOnlyList<XmpChange> changes, CleanPlan plan, int most)
    {
        var document = packet is null ? null : Load(packet, plan);
        if (document is null)
        {
            if (changes.All(c => c.Items is null))
                return packet;
            document = Started([]);
        }
        var before = new XDocument(document);
        var changed = new HashSet<XName>();
        foreach (var change in changes)
            Apply(document, change, changed);
        if (changed.Count == 0)
            return packet;
        var text = XmpPlaces.Write(document);
        // Read again, as anything else would.
        if (XmpPlaces.Load(text, plan) is not { } again || !Others(before, changed).SequenceEqual(Others(again, changed)))
            throw new MetadataRefusedException("Something else in the file's XMP would change.");
        if (text.Length > most)
            throw new MetadataRefusedException("The XMP gets longer than the file has room for.");
        var padded = new byte[text.Length <= packet?.Length ? packet.Length : Math.Min(most, text.Length + Padding)];
        XmpPlaces.Pad(text, padded);
        return padded;
    }

    /// <summary>A packet of nothing but the properties of <paramref name="address"/> that <paramref name="packet"/> has.</summary>
    public static byte[] KeepOnly(byte[] packet, string address, CleanPlan plan) =>
        XmpPlaces.Write(Started(Load(packet, plan) is { } document ? Properties(document).Where(p => p.Name.NamespaceName == address)
            .Select(p => p.Element is { } element ? new XElement(element) : new XElement(p.Name, p.Attribute!.Value)) : []));

    private static XDocument Started(IEnumerable<XElement> properties) => new(new XProcessingInstruction("xpacket", "begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\""),
        new XElement(XName.Get("xmpmeta", XmpPlaces.Meta), new XAttribute(XNamespace.Xmlns + "x", XmpPlaces.Meta),
            new XElement(Root, new XAttribute(XNamespace.Xmlns + "rdf", XmpPlaces.Rdf), new XElement(Description, new XAttribute(About, ""), properties))),
        new XProcessingInstruction("xpacket", "end=\"w\""));

    private static void Apply(XDocument document, XmpChange change, HashSet<XName> changed)
    {
        var colon = change.Key.IndexOf(':');
        var (prefix, name) = (change.Key[4..colon], change.Key[(colon + 1)..]);
        var there = Properties(document).Where(p => IsCalled(p, prefix, name)).ToList();
        if (there.Count > 1 || there is [var one] && Parts(one) is not null)
            throw new MetadataRefusedException($"{change.Key} can't be changed alone.");
        if (change.Items is null)
        {
            if (there is [var gone])
            {
                changed.Add(gone.Name);
                gone.Element?.Remove();
                gone.Attribute?.Remove();
            }
            return;
        }
        var listed = Known(change.Key);
        var items = change.Items.Select(i => Raw(listed?.Form ?? XmpForm.Plain, i) ?? throw new MetadataRefusedException($"{change.Key} can't be “{i}”.")).ToList();
        if (there is [var property])
        {
            changed.Add(property.Name);
            Set(property, change.Key, listed?.Kind, items);
            return;
        }
        if (listed is null || XmpNames.NamespaceOf(prefix) is not { } address)
            throw new MetadataRefusedException($"Filee doesn't know {change.Key}.");
        var parent = Descriptions(document).FirstOrDefault();
        if (parent is null)
        {
            parent = new XElement(Description, new XAttribute(About, ""));
            (RdfOf(document) ?? throw new MetadataRefusedException("The file's XMP can't be read.")).Add(parent);
        }
        if (string.IsNullOrEmpty(parent.GetPrefixOfNamespace(address)))
        {
            // The usual prefix, unless the file has it for something else.
            var free = prefix;
            for (var i = 1; parent.GetNamespaceOfPrefix(free) is not null; i++)
                free = string.Create(CultureInfo.InvariantCulture, $"{prefix}{i}");
            parent.Add(new XAttribute(XNamespace.Xmlns + free, address));
        }
        var added = new XElement(XName.Get(listed.Local, address));
        parent.Add(added);
        changed.Add(added.Name);
        Set(new Property(parent, added, null), change.Key, listed.Kind, items);
    }

    /// <summary>The property is the field of that name; a structure too, by its own, though its parts are the fields.</summary>
    private static bool IsCalled(Property property, string prefix, string name) =>
        property.Prefix == prefix
        && (XmpNames.Find(prefix, property.Name.LocalName)?.Name ?? XmpNames.Capital(property.Name.LocalName)).Equals(name, StringComparison.OrdinalIgnoreCase);

    private static void Set(Property property, string key, XmpKind? kind, List<string> items)
    {
        var list = ListOf(property);
        // One that isn't listed keeps the form it has.
        kind ??= list is null ? XmpKind.Text : list.Name == Rdf + "Bag" ? XmpKind.Bag : list.Name == Rdf + "Seq" ? XmpKind.Sequence : XmpKind.Alternatives;
        if (kind is XmpKind.Text or XmpKind.Alternatives && items.Count != 1)
            throw new MetadataRefusedException($"{key} holds one value.");
        if (kind == XmpKind.Text && property.Attribute is { } attribute)
        {
            attribute.Value = items[0];
            return;
        }
        if (kind == XmpKind.Alternatives && Alternatives(property) is not null)
        {
            // The other languages stay.
            var ours = list!.Elements().Where(e => e.Attribute(Language)?.Value is null or DefaultLanguage).ToList();
            if (ours.Count > 1)
                throw new MetadataRefusedException($"{key} is there twice.");
            if (ours is [var there])
                there.Value = items[0];
            else
                list.AddFirst(new XElement(Item, new XAttribute(Language, DefaultLanguage), items[0]));
            return;
        }
        var element = property.Element;
        if (element is null)
        {
            element = new XElement(property.Name);
            property.Attribute!.Remove();
            property.Parent.Add(element);
        }
        element.RemoveNodes();
        element.Attribute(Resource)?.Remove();
        element.Add(kind switch
        {
            XmpKind.Text => items[0],
            XmpKind.Alternatives => new XElement(Rdf + "Alt", new XElement(Item, new XAttribute(Language, DefaultLanguage), items[0])),
            var several => new XElement(Rdf + (several == XmpKind.Bag ? "Bag" : "Seq"), items.Select(i => new XElement(Item, i))),
        });
    }

    /// <summary>Every property but <paramref name="changed"/>, with all in it, in the packet's order.</summary>
    private static List<string> Others(XDocument document, HashSet<XName> changed)
    {
        var others = new List<string>();
        foreach (var property in Properties(document).Where(p => !changed.Contains(p.Name)))
        {
            var text = new StringBuilder();
            if (property.Attribute is { } attribute)
                Attribute(attribute, text);
            else
                Element(property.Element!, text);
            others.Add(text.ToString());
        }
        others.AddRange(Descriptions(document).Attributes(About).Select(a => a.Value));
        return others;

        static void Attribute(XAttribute attribute, StringBuilder text) =>
            text.Append(' ').Append(attribute.Name).Append("=\"").Append(attribute.Value).Append('"');

        // Recursive: how deep the packet nests is limited where it is read.
        static void Element(XElement element, StringBuilder text)
        {
            text.Append('<').Append(element.Name);
            foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
                Attribute(attribute, text);
            text.Append('>');
            if (!element.HasElements)
                text.Append(element.Value);
            foreach (var child in element.Elements())
                Element(child, text);
            text.Append("</>");
        }
    }
}
