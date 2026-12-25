// The properties of a form control in HWP 5.0. The record under the control (HwpTag.FormObject) is the kind of the
// control twice ("+cbt" for a check box, packed like a control id), the length of a text and that text: items like
// "TabOrder:int:1 ", each a name, a type and a value with a space after it. A text value and a set of further items
// say their length in characters first ("Caption:wstring:2:동의 ", "ButtonSet:set:38:Caption:… Value:int:1  ").

using System.Globalization;
using System.Text;

namespace Filee.Engines.Hwp.Binary;

/// <summary>The items of a form control's property text, or of a set in it.</summary>
internal sealed class FormProperties
{
    /// <summary>Sets inside sets that are read; a control's own nest one deep.</summary>
    private const int MaxDepth = 4;

    /// <summary>The kinds of form control as the record names them, and their HWPX elements.</summary>
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["+pbt"] = "btn",
        ["+cbt"] = "checkBtn",
        ["+rbt"] = "radioBtn",
        ["+cob"] = "comboBox",
        ["+edt"] = "edit",
    };

    public static readonly string[] Values = ["UNCHECKED", "CHECKED", "INDETERMINATE"];
    public static readonly string[] BackStyles = ["TRANSPARENT", "OPAQUE"];
    public static readonly string[] ScrollBars = ["NONE", "VERTICAL", "HORIZONTAL", "BOTH"];
    public static readonly string[] TabKeyBehaviors = ["NEXT_OBJECT", "INSERT_TAB"];
    public static readonly string[] TextAligns = ["LEFT", "CENTER", "RIGHT"];

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FormProperties> _sets = new(StringComparer.Ordinal);

    public bool IsEmpty => _values.Count == 0 && _sets.Count == 0;

    /// <summary>A set inside this one; an empty one when there is none.</summary>
    public FormProperties Set(string name) => _sets.GetValueOrDefault(name) ?? new FormProperties();

    public string Text(string name) => _values.GetValueOrDefault(name) ?? "";

    public long Number(string name, long fallback = 0) =>
        long.TryParse(_values.GetValueOrDefault(name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public bool Flag(string name, bool fallback = false) => Number(name, fallback ? 1 : 0) != 0;

    /// <summary>
    /// Reads a property text as far as it follows the form above: an item that doesn't ends the set it is in, and a
    /// length past the end of the set stops there. The first of two items with one name counts.
    /// </summary>
    public static FormProperties Parse(string text) => Parse(text, 0, text.Length, 0);

    private static FormProperties Parse(string text, int at, int end, int depth)
    {
        var properties = new FormProperties();
        while (true)
        {
            while (at < end && text[at] is ' ' or '\0')
                at++;
            if (Part(text, ref at, end) is not { Length: > 0 } name || Part(text, ref at, end) is not { } type)
                return properties;
            if (type is "set" or "wstring")
            {
                if (!int.TryParse(Part(text, ref at, end), NumberStyles.None, CultureInfo.InvariantCulture, out var length))
                    return properties;
                length = Math.Min(length, end - at);
                if (type == "wstring")
                    properties._values.TryAdd(name, text.Substring(at, length));
                else if (depth < MaxDepth)
                    properties._sets.TryAdd(name, Parse(text, at, at + length, depth + 1));
                at += length;
                continue;
            }
            var space = text.IndexOf(' ', at, end - at);
            var stop = space < 0 ? end : space;
            properties._values.TryAdd(name, text[at..stop]);
            at = stop;
        }
    }

    /// <summary>The text up to the next colon, and past it; null when none follows.</summary>
    private static string? Part(string text, ref int at, int end)
    {
        var colon = text.IndexOf(':', at, end - at);
        if (colon < 0)
            return null;
        var part = text[at..colon];
        at = colon + 1;
        return part;
    }
}

/// <summary>Builds a form control's property text item by item.</summary>
internal sealed class FormPropertyText
{
    private readonly StringBuilder _text = new();

    public FormPropertyText Int(string name, long value) => Item(name, "int", value.ToString(CultureInfo.InvariantCulture));

    public FormPropertyText Bool(string name, bool value) => Item(name, "bool", value ? "1" : "0");

    /// <summary>A text, cut at <paramref name="most"/> characters: the record gives all of them together a WORD length.</summary>
    public FormPropertyText Text(string name, string value, int most = 8_000)
    {
        if (value.Length > most)
            value = value[..most];
        return Item(name, "wstring", string.Create(CultureInfo.InvariantCulture, $"{value.Length}:{value}"));
    }

    public FormPropertyText Set(string name, FormPropertyText items) =>
        Item(name, "set", string.Create(CultureInfo.InvariantCulture, $"{items._text.Length}:{items._text}"));

    private FormPropertyText Item(string name, string type, string value)
    {
        _text.Append(name).Append(':').Append(type).Append(':').Append(value).Append(' ');
        return this;
    }

    public override string ToString() => _text.ToString();
}
