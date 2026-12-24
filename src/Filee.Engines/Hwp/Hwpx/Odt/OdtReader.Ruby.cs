// ODF's ruby (text:ruby): a base text with a small text over or under it.

using System.Xml.Linq;

namespace Filee.Engines.Hwp.Hwpx.Odt;

internal sealed partial class OdtReader
{
    /// <summary>
    /// A ruby as text with its small text (<see cref="HRuby"/>); one whose base isn't text only, is long, or without a
    /// small text, is its base.
    /// </summary>
    private void Ruby(XElement ruby, TextProps text, List<HInline> output, TextState state)
    {
        if (ruby.Element(Text + "ruby-base") is not { } main)
            return;
        var before = output.Count;
        Inlines(main, text, output, state);
        var bases = output.Skip(before).Take(HTextObject.MaxFlowingLength + 1).ToList();
        if (bases.Count is 0 or > HTextObject.MaxFlowingLength || bases.Any(b => b is not HText { Whole: false })
            || ruby.Element(Text + "ruby-text") is not { } over)
            return;
        var word = string.Concat(bases.Cast<HText>().Select(b => b.Text));
        var small = string.Join(' ', over.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(word) || word.Length > HTextObject.MaxFlowingLength || small.Length is 0 or > HTextObject.MaxLength)
            return;

        var style = Find("ruby", Attr(ruby, Text + "style-name"));
        var settings = style?.Element(Style + "ruby-properties");
        var name = Attr(over, Text + "style-name");
        var props = SpanProps(text, name);
        // Without a size of its own it is half as high as the base.
        var sized = Chain("text", name, withDefault: false).Any(s => Attr(s.Element(Style + "text-properties"), Fo + "font-size") is not null);
        var look = CharFormat(props with { StyleName = null });
        Characters(small.Length);
        output.RemoveRange(before, output.Count - before);
        output.Add(new HRuby(word, ((HText)bases[0]).Format, small, look with { Size = sized ? look.Size : null })
        {
            Below = Attr(settings, Style + "ruby-position") == "below",
            Align = Attr(settings, Style + "ruby-align") switch
            {
                "left" => HRubyAlign.Left,
                "right" => HRubyAlign.Right,
                "distribute-letter" => HRubyAlign.Spread,
                "distribute-space" => HRubyAlign.SpreadAround,
                _ => HRubyAlign.Center,
            },
        });
        state.Space = false;
    }
}
