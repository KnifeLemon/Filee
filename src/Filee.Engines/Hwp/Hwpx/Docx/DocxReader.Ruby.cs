// Word's phonetic guide (w:ruby): a base text with a small text over it.

using System.Text;
using System.Xml.Linq;

namespace Filee.Engines.Hwp.Hwpx.Docx;

internal sealed partial class DocxReader
{
    /// <summary>
    /// A ruby as text with its small text (<see cref="HRuby"/>), which the writers write as its base text; one whose base
    /// isn't text only, or without a small text, is its base's runs.
    /// </summary>
    private void Ruby(XElement ruby, ParagraphBuilder builder, RunProps styleRun)
    {
        // Word has none in another's base.
        if (ruby.Ancestors(W + "ruby").Any())
            return;
        var content = ruby.Element(W + "rubyBase")?.Elements().ToList() ?? [];
        var bases = content.Where(e => e.Name == W + "r").ToList();
        // With a tracked insertion or a link in it, the base is read as any part of a paragraph.
        if (bases.Count == content.Count && _deletion is null && ShowsText() && PlainText(bases) is { Length: > 0 and <= HTextObject.MaxLength } text
            && ruby.Element(W + "rt")?.Elements(W + "r").ToList() is { Count: > 0 } smalls && PlainText(smalls) is { Length: <= HTextObject.MaxLength } small
            && !string.IsNullOrWhiteSpace(small))
        {
            var (first, look) = (bases[0].Element(W + "rPr"), smalls[0].Element(W + "rPr"));
            var (props, smallProps) = (RunProperties(first, styleRun), RunProperties(look, styleRun));
            if (props.Hidden != true && smallProps.Hidden != true)
            {
                var settings = ruby.Element(W + "rubyPr");
                var format = WithRunStyle(CharFormat(props), first);
                var smallFormat = CharFormat(smallProps);
                // Half points: the small text's size, and its baseline above the base's.
                int? Measure(string name) => int.TryParse(Attr(settings?.Element(W + name), "val"), out var value) && value is > 0 and < 10_000 ? value * 50 : null;
                builder.Add(new HRuby(text, format, small, smallFormat with { Size = Measure("hps") ?? smallFormat.Size ?? (format.Size ?? 1000) / 2 })
                {
                    Raise = Measure("hpsRaise"),
                    Align = Attr(settings?.Element(W + "rubyAlign"), "val") switch
                    {
                        "left" => HRubyAlign.Left,
                        "right" => HRubyAlign.Right,
                        "distributeLetter" => HRubyAlign.Spread,
                        "distributeSpace" => HRubyAlign.SpreadAround,
                        _ => HRubyAlign.Center,
                    },
                });
                return;
            }
        }
        ParagraphContent(content, builder, styleRun);
    }

    /// <summary>The runs' text when they hold nothing else; null otherwise.</summary>
    private static string? PlainText(List<XElement> runs)
    {
        var text = new StringBuilder();
        foreach (var child in runs.SelectMany(r => r.Elements()))
        {
            if (child.Name == W + "t")
                text.Append(child.Value);
            else if (child.Name != W + "rPr")
                return null;
        }
        return text.ToString();
    }
}
