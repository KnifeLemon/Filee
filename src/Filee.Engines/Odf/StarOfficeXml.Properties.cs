// style:properties of StarOffice / OpenOffice.org 1.x taken apart into OpenDocument's elements: which ones a style has
// follows from its family (or from what holds it: a page master, a header, a list level), and each property goes to the
// one of them its kind belongs to.

using System.Xml.Linq;

namespace Filee.Engines.Odf;

internal sealed partial class StarOfficeXml
{
    /// <summary>The kinds of properties: text, paragraph, and what the style is for (a cell, a frame, ...).</summary>
    private enum Group
    {
        Main,
        Paragraph,
        Text,
    }

    /// <summary>Properties of characters, wherever they stand (their -asian and -complex forms too).</summary>
    private static readonly HashSet<string> TextProperties =
    [
        "fo:font-variant", "fo:text-transform", "fo:color", "fo:font-size", "fo:font-family", "fo:font-style", "fo:font-weight", "fo:letter-spacing",
        "fo:language", "fo:country", "fo:text-shadow", "fo:hyphenate", "fo:hyphenation-push-char-count", "fo:hyphenation-remain-char-count",
        "fo:score-spaces", "style:use-window-font-color", "style:text-outline", "style:text-crossing-out", "style:text-position", "style:font-name",
        "style:font-family", "style:font-family-generic", "style:font-pitch", "style:font-charset", "style:font-style-name", "style:font-size",
        "style:font-size-rel", "style:font-style", "style:font-weight", "style:language", "style:country", "style:font-relief", "style:text-underline",
        "style:text-underline-color", "style:letter-kerning", "style:text-blinking", "style:text-background-color", "style:text-combine",
        "style:text-combine-start-char", "style:text-combine-end-char", "style:text-emphasize", "style:text-scale", "style:text-rotation-angle",
        "style:text-rotation-scale",
    ];

    /// <summary>Properties only a paragraph has, also in the style of a cell or a shape.</summary>
    private static readonly HashSet<string> ParagraphProperties =
    [
        "fo:line-height", "fo:text-align", "fo:text-align-last", "fo:text-indent", "fo:widows", "fo:orphans", "fo:hyphenation-keep",
        "fo:hyphenation-ladder-count", "fo:keep-with-next", "style:keep-with-next", "style:text-align", "style:text-align-last",
        "style:line-height-at-least", "style:line-spacing", "style:font-independent-line-spacing", "style:justify-single-word",
        "style:register-true", "style:auto-text-indent", "style:tab-stop-distance", "style:text-autospace", "style:punctuation-wrap",
        "style:line-break", "text:number-lines", "text:line-number", "style:tab-stops", "style:drop-cap",
    ];

    /// <summary>Margins: a frame's in a text, its paragraphs' in a sheet, presentation or drawing.</summary>
    private static readonly HashSet<string> Margins = ["fo:margin", "fo:margin-left", "fo:margin-right", "fo:margin-top", "fo:margin-bottom"];

    /// <summary>
    /// The property elements of a style:properties in <paramref name="holder"/>: the name of the one for what the style is
    /// for (null for none), and whether there is one for paragraphs and one for text.
    /// </summary>
    private static (string? Main, bool Paragraph, bool Text) GroupsOf(XElement holder) => Key(holder.Name) switch
    {
        "style:page-master" => ("page-layout-properties", false, false),
        "style:header-style" or "style:footer-style" => ("header-footer-properties", false, false),
        "text:list-level-style-number" or "text:list-level-style-bullet" or "text:list-level-style-image" or "text:outline-level-style" =>
            ("list-level-properties", false, true),
        "style:style" or "style:default-style" => Old(holder, "style:family") switch
        {
            "text" => (null, false, true),
            "paragraph" => (null, true, true),
            "section" => ("section-properties", false, false),
            "ruby" => ("ruby-properties", false, false),
            "table" => ("table-properties", false, false),
            "table-column" => ("table-column-properties", false, false),
            "table-row" => ("table-row-properties", false, false),
            "table-cell" => ("table-cell-properties", true, true),
            "drawing-page" => ("drawing-page-properties", false, false),
            "chart" => ("chart-properties", true, true),
            _ => ("graphic-properties", true, true), // graphics, presentation, control
        },
        _ => (null, false, true), // number formats: the colour of negative numbers
    };

    private void Properties(XElement element, XElement target)
    {
        if (element.Parent is not { } holder)
            return;
        var (mainName, hasParagraph, hasText) = GroupsOf(holder);
        var main = mainName is null ? null : new XElement(Style + mainName);
        // A chart's lines and fills are graphic properties beside its chart ones.
        var graphic = mainName == "chart-properties" ? new XElement(Style + "graphic-properties") : null;
        var paragraph = hasParagraph ? new XElement(Style + "paragraph-properties") : null;
        var text = hasText ? new XElement(Style + "text-properties") : null;

        XElement? For(string? key) => GroupOf(key, mainName) switch
        {
            Group.Text => text ?? main ?? paragraph,
            Group.Paragraph => paragraph ?? main,
            _ => graphic is not null && key?.StartsWith("chart:", StringComparison.Ordinal) != true ? graphic : main ?? paragraph ?? text,
        };

        foreach (var attribute in element.Attributes())
        {
            var key = Key(attribute.Name);
            if (!attribute.IsNamespaceDeclaration && For(key) is { } properties)
                Property(key, attribute, properties);
        }
        var children = new List<(XElement Child, XElement Target)>();
        var withChildren = new HashSet<XElement>();
        foreach (var child in element.Elements())
        {
            if (For(Key(child.Name)) is not { } properties)
                continue;
            children.Add((child, properties));
            withChildren.Add(properties);
        }
        foreach (var properties in new[] { main, graphic, paragraph, text })
        {
            if (properties is not null && (properties.HasAttributes || withChildren.Contains(properties)))
                target.Add(properties);
        }
        for (var i = children.Count - 1; i >= 0; i--)
            _work.Push((children[i].Child, children[i].Target, null, false));
    }

    /// <summary>The group of property <paramref name="key"/> in a style whose own element is <paramref name="mainName"/>.</summary>
    private Group GroupOf(string? key, string? mainName)
    {
        if (key is null)
            return Group.Main;
        var script = key.EndsWith("-asian", StringComparison.Ordinal) ? key[..^"-asian".Length]
            : key.EndsWith("-complex", StringComparison.Ordinal) ? key[..^"-complex".Length] : key;
        if (TextProperties.Contains(script))
            return Group.Text;
        if (mainName is null || ParagraphProperties.Contains(key))
            return Group.Paragraph;
        // The text of a shape has the margins in a presentation, a drawing and a sheet; a cell's always has.
        return Margins.Contains(key) && (mainName == "table-cell-properties" || (mainName == "graphic-properties" && _kind != "text"))
            ? Group.Paragraph
            : Group.Main;
    }

    /// <summary>One property under its new name and value.</summary>
    private static void Property(string? key, XAttribute attribute, XElement target)
    {
        var value = attribute.Value;
        void Set(XName name, string text) => target.SetAttributeValue(name, text);
        switch (key)
        {
            case "style:text-underline":
                Line(value, "text-underline", Set);
                return;
            case "style:text-crossing-out":
                Line(value switch { "none" => "none", "double-line" => "double", "thick-line" => "bold", _ => "single" }, "text-line-through", Set);
                if (value is "slash" or "X")
                    Set(Style + "text-line-through-text", value == "slash" ? "/" : "X");
                return;
            case "fo:score-spaces":
                var mode = value == "false" ? "skip-white-space" : "continuous";
                Set(Style + "text-underline-mode", mode);
                Set(Style + "text-line-through-mode", mode);
                return;
            case "style:text-background-color":
                Set(Fo + "background-color", value);
                return;
            case "fo:keep-with-next" or "style:keep-with-next":
                Set(Fo + "keep-with-next", value is "true" or "always" ? "always" : "auto");
                return;
            case "style:break-inside":
                Set(Fo + "keep-together", value == "avoid" ? "always" : "auto");
                return;
            case "style:text-align":
                Set(Fo + "text-align", value);
                return;
            case "style:text-align-last":
                Set(Fo + "text-align-last", value);
                return;
            case "fo:vertical-align":
                Set(Style + "vertical-align", value);
                return;
            case "fo:direction":
                Set(Style + "direction", value);
                return;
            case "draw:transparency":
                Set(Draw + "opacity", Opposite(value));
                return;
            case "draw:transparency-name":
                Set(Draw + "opacity-name", value);
                return;
            case "draw:shadow-transparency":
                Set(Draw + "shadow-opacity", Opposite(value));
                return;
            case "draw:size-protect" or "draw:move-protect":
                if (value == "true")
                {
                    var word = key == "draw:size-protect" ? "size" : "position";
                    Set(Style + "protect", (string?)target.Attribute(Style + "protect") is { Length: > 0 } other ? $"{other} {word}" : word);
                }
                return;
            case "text:enable-numbering":
                return; // the lists say it
            case "chart:splines":
                Set(Chart + "interpolation", value switch { "0" or "false" => "none", "2" => "b-spline", _ => "cubic-spline" });
                return;
        }
        // The specification names the fonts of the other scripts fo:, the programs wrote style:.
        if (key?.StartsWith("fo:", StringComparison.Ordinal) == true
            && (key.EndsWith("-asian", StringComparison.Ordinal) || key.EndsWith("-complex", StringComparison.Ordinal)))
            Set(Style + attribute.Name.LocalName, Units(key, value));
        else
            Attribute(null, attribute, target);
    }

    /// <summary>A line's one word ("bold-dot-dash") as OpenDocument's style, type and width.</summary>
    private static void Line(string value, string property, Action<XName, string> set)
    {
        (string Style, string? Type, string? Width) line = value switch
        {
            "none" => ("none", null, null),
            "double" => ("solid", "double", "auto"),
            "double-wave" => ("wave", "double", "auto"),
            "bold" => ("solid", "single", "bold"),
            "small-wave" => ("wave", "single", "thin"),
            "dotted" or "dash" or "long-dash" or "dot-dash" or "dot-dot-dash" or "wave" => (value, "single", "auto"),
            _ when value.StartsWith("bold-", StringComparison.Ordinal) => (value["bold-".Length..], "single", "bold"),
            _ => ("solid", "single", "auto"),
        };
        set(Style + (property + "-style"), line.Style);
        if (line.Type is not null)
            set(Style + (property + "-type"), line.Type);
        if (line.Width is not null)
            set(Style + (property + "-width"), line.Width);
    }
}
