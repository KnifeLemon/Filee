// The XML of StarOffice 6 / 7 and OpenOffice.org 1.x files (.sxw, .sxc, .sxi, .sxd; "OpenOffice.org XML File Format 1.0")
// turned into the OpenDocument XML that grew out of it, so Filee's OpenDocument readers read both. The two share most
// element and attribute names; what differs:
//
// - Namespaces: http://openoffice.org/2000/... (and XSL-FO's and SVG's own) are OpenDocument's urn:oasis:... ones.
// - Styles: one style:properties holds every formatting property; OpenDocument has an element per kind
//   (style:text-properties, style:paragraph-properties, style:graphic-properties, ...). Which kinds a style has follows
//   from its family. Some properties have other names or values: underlines and strikethrough are one word ("bold-wave"),
//   transparency is opacity, page masters are page layouts, tab leaders a character.
// - The body: office:body holds the text, sheets or pages directly, the root's office:class says which.
// - Text: text:h has text:level; ordered and unordered lists are elements of their own; footnotes and endnotes too; a
//   tab is text:tab-stop; the author and date of a comment or a change are attributes.
// - Tables: a cell's value is in table: attributes; a table inside a cell is table:sub-table.
// - Frames: a text box, picture or object is the frame itself, with its place and size; OpenDocument puts it into a
//   draw:frame. A link to a part of the package starts with "#".
// - Charts (embedded objects): plain class names ("bar"), axes named by what they show.
// - Lengths may be in "inch".
//
// Left out: macros and events, form controls. The tree is built anew by a walk with a stack of its own, so a deep file
// costs no stack and a wide one no quadratic time.

using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OdfNames = Filee.Engines.Hwp.Hwpx.Odt.Odf;

namespace Filee.Engines.Odf;

/// <summary>Translates one part of a StarOffice / OpenOffice.org 1.x file into OpenDocument XML.</summary>
internal sealed partial class StarOfficeXml
{
    private static readonly XNamespace Office = OdfNames.Office;
    private static readonly XNamespace Style = OdfNames.Style;
    private static readonly XNamespace Text = OdfNames.Text;
    private static readonly XNamespace Table = OdfNames.Table;
    private static readonly XNamespace Draw = OdfNames.Draw;
    private static readonly XNamespace Fo = OdfNames.Fo;
    private static readonly XNamespace Svg = OdfNames.Svg;
    private static readonly XNamespace XLink = OdfNames.XLink;
    private static readonly XNamespace Dc = OdfNames.Dc;
    private static readonly XNamespace Chart = OdfNames.Chart;

    /// <summary>The old namespaces by the prefix they are known under (the keys of this file), and what they became.</summary>
    private static readonly Dictionary<string, (string Prefix, XNamespace New)> Namespaces = new(StringComparer.Ordinal)
    {
        ["http://openoffice.org/2000/office"] = ("office", OdfNames.Office),
        ["http://openoffice.org/2000/style"] = ("style", OdfNames.Style),
        ["http://openoffice.org/2000/text"] = ("text", OdfNames.Text),
        ["http://openoffice.org/2000/table"] = ("table", OdfNames.Table),
        ["http://openoffice.org/2000/drawing"] = ("draw", OdfNames.Draw),
        ["http://openoffice.org/2000/presentation"] = ("presentation", OdfNames.Presentation),
        ["http://openoffice.org/2000/meta"] = ("meta", OdfNames.Meta),
        ["http://openoffice.org/2000/datastyle"] = ("number", "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0"),
        ["http://openoffice.org/2000/chart"] = ("chart", OdfNames.Chart),
        ["http://openoffice.org/2000/dr3d"] = ("dr3d", OdfNames.Dr3d),
        ["http://openoffice.org/2000/form"] = ("form", "urn:oasis:names:tc:opendocument:xmlns:form:1.0"),
        ["http://openoffice.org/2000/script"] = ("script", "urn:oasis:names:tc:opendocument:xmlns:script:1.0"),
        ["http://openoffice.org/2001/config"] = ("config", "urn:oasis:names:tc:opendocument:xmlns:config:1.0"),
        ["http://www.w3.org/1999/XSL/Format"] = ("fo", OdfNames.Fo),
        ["http://www.w3.org/2000/svg"] = ("svg", OdfNames.Svg),
        ["http://www.w3.org/1999/xlink"] = ("xlink", OdfNames.XLink),
        ["http://purl.org/dc/elements/1.1/"] = ("dc", OdfNames.Dc),
    };

    /// <summary>What the values of office:class are called in office:body.</summary>
    public static readonly IReadOnlyDictionary<string, string> Bodies = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["text"] = "text",
        ["online-text"] = "text",
        ["text-global"] = "text",
        ["spreadsheet"] = "spreadsheet",
        ["presentation"] = "presentation",
        ["drawing"] = "drawing",
        ["chart"] = "chart",
    };

    /// <summary>Elements left out with everything in them: macros, events and form controls.</summary>
    private static readonly HashSet<string> Dropped = ["office:script", "office:events", "office:forms", "draw:control"];

    /// <summary>What was a frame itself and now stands in a draw:frame.</summary>
    private static readonly HashSet<string> Framed =
        ["draw:text-box", "draw:image", "draw:object", "draw:object-ole", "draw:applet", "draw:plugin", "draw:floating-frame"];

    /// <summary>Children of a framed element that belong to the draw:frame around it.</summary>
    private static readonly HashSet<string> FrameChildren =
        ["svg:desc", "svg:title", "draw:image-map", "draw:contour-polygon", "draw:contour-path", "draw:glue-point", "draw:thumbnail"];

    /// <summary>Attributes of a framed element that stay on it (and every xlink: one); the others go to the draw:frame.</summary>
    private static readonly HashSet<string> InnerAttributes =
    [
        "draw:chain-next-name", "draw:corner-radius", "draw:class-id", "draw:notify-on-change-of-table", "draw:filter-name", "draw:code", "draw:object",
        "draw:may-script", "draw:archive", "draw:mime-type", "draw:frame-name", "fo:min-height", "fo:min-width", "fo:max-height", "fo:max-width",
    ];

    /// <summary>Elements whose xlink:href names a part of the package as "#Pictures/a.png" or "#./Object 1".</summary>
    private static readonly HashSet<string> PartLinks =
        [.. Framed, "draw:thumbnail", "draw:fill-image", "style:background-image", "text:list-level-style-image"];

    private static readonly HashSet<string> CellValues =
        ["table:value-type", "table:value", "table:date-value", "table:time-value", "table:boolean-value", "table:string-value", "table:currency"];

    /// <summary>Text fields that keep a value; their value attributes are office: ones now.</summary>
    private static readonly HashSet<string> ValueFields =
    [
        "text:variable-set", "text:variable-decl", "text:variable-get", "text:variable-input", "text:user-field-decl", "text:user-field-get",
        "text:user-field-input", "text:expression", "text:table-formula", "text:user-defined",
    ];

    private static readonly HashSet<string> FieldValues =
        ["text:value-type", "text:value", "text:date-value", "text:time-value", "text:boolean-value", "text:string-value", "text:currency"];

    /// <summary>office:class of the document the part belongs to ("text", "spreadsheet", "presentation", "drawing", "chart").</summary>
    private readonly string _kind;
    private readonly CancellationToken _cancellationToken;

    /// <summary>What is still to be translated: a node and (with Chain) its later siblings, and where they go.</summary>
    private readonly Stack<(XNode Node, XElement Target, XElement? Frame, bool Chain)> _work = new();

    private StarOfficeXml(string kind, CancellationToken cancellationToken)
    {
        _kind = kind;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Whether <paramref name="root"/> is the root of a StarOffice / OpenOffice.org 1.x part.</summary>
    public static bool IsOld(XElement? root) => root?.Name.NamespaceName == "http://openoffice.org/2000/office";

    /// <summary>The office:class of content.xml's root, in office:body's words; null for none Filee knows.</summary>
    public static string? KindOf(XElement root) =>
        Bodies.GetValueOrDefault((string?)root.Attribute(root.Name.Namespace + "class") ?? "");

    /// <summary>
    /// <paramref name="root"/> (office:document-content, -styles or -meta) of a document of <paramref name="kind"/> as
    /// OpenDocument XML.
    /// </summary>
    public static XElement Translate(XElement root, string kind, CancellationToken cancellationToken) =>
        new StarOfficeXml(kind, cancellationToken).Run(root);

    private XElement Run(XElement root)
    {
        var result = new XElement(Name(root.Name),
            Namespaces.Values.Select(n => new XAttribute(XNamespace.Xmlns + n.Prefix, n.New.NamespaceName)),
            new XAttribute(XNamespace.Xmlns + "oooc", "http://openoffice.org/2004/calc"),
            new XAttribute(Office + "version", OdfNames.Version));
        Children(root, result);
        var steps = 0;
        while (_work.TryPop(out var item))
        {
            if ((++steps & 0xFFF) == 0)
                _cancellationToken.ThrowIfCancellationRequested();
            if (item.Chain && item.Node.NextNode is { } next)
                _work.Push(item with { Node = next });
            switch (item.Node)
            {
                case XText text:
                    item.Target.Add(new XText(text.Value));
                    break;
                case XElement element:
                    Element(element, item.Target, item.Frame);
                    break;
            }
        }
        return result;
    }

    // ───────────────────────── Names ─────────────────────────

    /// <summary>"text:h" for a name in one of the old namespaces; null for any other.</summary>
    private static string? Key(XName name) =>
        Namespaces.TryGetValue(name.NamespaceName, out var ns) ? $"{ns.Prefix}:{name.LocalName}" : null;

    private static XName Name(XName name) =>
        Namespaces.TryGetValue(name.NamespaceName, out var ns) ? ns.New + name.LocalName : name;

    private static string? Old(XElement element, string key)
    {
        foreach (var attribute in element.Attributes())
            if (Key(attribute.Name) == key)
                return attribute.Value;
        return null;
    }

    /// <summary>Queues the children of <paramref name="element"/> for <paramref name="target"/> (and its frame's for <paramref name="frame"/>).</summary>
    private void Children(XElement element, XElement target, XElement? frame = null)
    {
        if (element.FirstNode is { } first)
            _work.Push((first, target, frame, true));
    }

    // ───────────────────────── Elements ─────────────────────────

    private void Element(XElement element, XElement target, XElement? frame)
    {
        var key = Key(element.Name);
        if (key is not null && Dropped.Contains(key))
            return;
        if (key is not null && frame is not null && FrameChildren.Contains(key))
            target = frame;
        else if (key == "draw:thumbnail")
            return; // only a frame has a picture standing in for its object
        if (key is not null && Framed.Contains(key))
        {
            Frame(element, key, target);
            return;
        }
        switch (key)
        {
            case "office:body":
                {
                    var body = new XElement(Office + "body");
                    target.Add(body);
                    var inner = new XElement(Office + _kind);
                    body.Add(inner);
                    Children(element, inner);
                    return;
                }
            case "style:properties":
                Properties(element, target);
                return;
            case "meta:keywords":
                Children(element, target); // meta:keyword stands in office:meta itself
                return;
            case "office:annotation":
                Signed(element, target, key, "office:author", "office:create-date", "office:create-date-string");
                return;
            case "office:change-info":
                Signed(element, target, key, "office:chg-author", "office:chg-date-time", null);
                return;
            case "text:footnote" or "text:endnote":
                Add(element, target, Text + "note", key).SetAttributeValue(Text + "note-class", element.Name.LocalName);
                return;
            case "text:footnote-ref" or "text:endnote-ref":
                Add(element, target, Text + "note-ref", key).SetAttributeValue(Text + "note-class", element.Name.LocalName[..^"-ref".Length]);
                return;
            case "text:footnotes-configuration" or "text:endnotes-configuration":
                Add(element, target, Text + "notes-configuration", key).SetAttributeValue(Text + "note-class", element.Name.LocalName[..^"s-configuration".Length]);
                return;
            case "table:sub-table":
                Add(element, target, Table + "table", key).SetAttributeValue(Table + "is-sub-table", "true");
                return;
            case "draw:transparency":
                Add(element, target, Draw + "opacity", key);
                return;
        }
        Add(element, target, key switch
        {
            null => element.Name,
            "office:font-decls" => Office + "font-face-decls",
            "style:font-decl" => Style + "font-face",
            "style:page-master" => Style + "page-layout",
            "text:ordered-list" or "text:unordered-list" => Text + "list",
            "text:tab-stop" => Text + "tab",
            "text:footnote-citation" or "text:endnote-citation" => Text + "note-citation",
            "text:footnote-body" or "text:endnote-body" => Text + "note-body",
            "draw:thumbnail" => Draw + "image",
            _ => Name(element.Name),
        }, key);
    }

    /// <summary>Adds <paramref name="element"/> as <paramref name="name"/> with its attributes and queues its children.</summary>
    private XElement Add(XElement element, XElement target, XName name, string? key)
    {
        var added = new XElement(name);
        foreach (var attribute in element.Attributes())
            Attribute(key, attribute, added);
        target.Add(added);
        Children(element, added);
        return added;
    }

    /// <summary>A text box, picture or object: a draw:frame with its name, style, place and size, and the content in it.</summary>
    private void Frame(XElement element, string key, XElement target)
    {
        var frame = new XElement(Draw + "frame");
        var inner = new XElement(Name(element.Name));
        foreach (var attribute in element.Attributes())
        {
            var name = Key(attribute.Name);
            Attribute(key, attribute, name is null || InnerAttributes.Contains(name) || attribute.Name.Namespace == XLink ? inner : frame);
        }
        target.Add(frame);
        frame.Add(inner);
        Children(element, inner, frame);
    }

    /// <summary>A comment or a change: who made it and when are its first children, not attributes.</summary>
    private void Signed(XElement element, XElement target, string key, string author, string date, string? shownDate)
    {
        var added = new XElement(Name(element.Name));
        foreach (var attribute in element.Attributes())
            if (Key(attribute.Name) is not { } name || (name != author && name != date && name != shownDate))
                Attribute(key, attribute, added);
        if (Old(element, author) is { Length: > 0 } who)
            added.Add(new XElement(Dc + "creator", who));
        if (Old(element, date) is { Length: > 0 } when)
            added.Add(new XElement(Dc + "date", when));
        target.Add(added);
        Children(element, added);
    }

    // ───────────────────────── Attributes ─────────────────────────

    /// <summary>Puts <paramref name="attribute"/> of an element of <paramref name="element"/> on <paramref name="target"/> under its new name.</summary>
    private static void Attribute(string? element, XAttribute attribute, XElement target)
    {
        if (attribute.IsNamespaceDeclaration)
            return;
        var key = Key(attribute.Name);
        var value = attribute.Value;
        if (key is null)
        {
            target.SetAttributeValue(attribute.Name, value);
            return;
        }
        var name = Name(attribute.Name);
        switch (key)
        {
            case "office:class" or "office:version":
                return;
            case "xlink:href" when element is not null && PartLinks.Contains(element) && value.StartsWith('#'):
                value = value[1..];
                break;
            case "text:level" when element == "text:h":
                name = Text + "outline-level";
                break;
            case "text:citation-style" when element is "text:footnotes-configuration" or "text:endnotes-configuration":
                name = Text + "citation-style-name";
                break;
            case "style:page-master-name":
                name = Style + "page-layout-name";
                break;
            case "style:family" when value == "graphics":
                value = "graphic";
                break;
            case "style:leader-char":
                target.SetAttributeValue(Style + "leader-style", value switch { "_" => "solid", "-" => "dash", " " or "" => "none", _ => "dotted" });
                name = Style + "leader-text";
                break;
            case "fo:font-family" when element == "style:font-decl":
                name = Svg + "font-family";
                break;
            case "fo:margin-left" when element == "style:column":
                name = Fo + "start-indent";
                break;
            case "fo:margin-right" when element == "style:column":
                name = Fo + "end-indent";
                break;
            case "draw:notify-on-change-of-table":
                name = Draw + "notify-on-update-of-ranges";
                break;
            case "draw:start" or "draw:end" when element == "draw:transparency":
                value = Opposite(value);
                break;
            case "table:formula" when value.StartsWith('='):
                value = "oooc:" + value;
                break;
            case "chart:class" or "chart:axis-class" when element == "chart:axis":
                name = Chart + "dimension";
                value = value switch { "value" => "y", "series" => "z", _ => "x" };
                break;
            case "chart:name" or "chart:axis-name" when element == "chart:axis":
                name = Chart + "name";
                value = value.Replace("category", "x", StringComparison.Ordinal).Replace("domain", "x", StringComparison.Ordinal)
                    .Replace("value", "y", StringComparison.Ordinal).Replace("series", "z", StringComparison.Ordinal);
                break;
            case "chart:class" when element is "chart:chart" or "chart:series" && !value.Contains(':'):
                value = "chart:" + value;
                break;
            case "chart:legend-position":
                value = value switch { "left" => "start", "right" => "end", _ => value };
                break;
            default:
                if ((element is "table:table-cell" or "table:covered-table-cell" && CellValues.Contains(key))
                    || (element is not null && ValueFields.Contains(element) && FieldValues.Contains(key)))
                    name = Office + attribute.Name.LocalName;
                break;
        }
        target.SetAttributeValue(name, Units(key, value));
    }

    /// <summary>Lengths in "inch" as OpenDocument writes them, "in".</summary>
    private static string Units(string key, string value)
    {
        if (!value.Contains("inch", StringComparison.Ordinal))
            return value;
        // Formatting and sizes may hold several lengths ("0.0008inch solid #000000"); elsewhere a value that is one length.
        return key.StartsWith("fo:", StringComparison.Ordinal) || key.StartsWith("svg:", StringComparison.Ordinal)
            || key is "draw:transform" || key.StartsWith("style:border-line-width", StringComparison.Ordinal)
            || key == "style:shadow" || OneLength().IsMatch(value)
            ? Inches().Replace(value, "in")
            : value;
    }

    [GeneratedRegex(@"(?<=\d)inch\b", RegexOptions.CultureInvariant)]
    private static partial Regex Inches();

    [GeneratedRegex(@"^\s*-?[\d.]+inch\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex OneLength();

    /// <summary>A transparency ("30%" or "30") as the opacity it leaves ("70%").</summary>
    private static string Opposite(string value) =>
        double.TryParse(value.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? (100 - Math.Clamp(number, 0, 100)).ToString("0.##", CultureInfo.InvariantCulture) + "%"
            : "100%";
}
