// HTML's ruby: <ruby>漢<rp>(</rp><rt>かん</rt><rp>)</rp>字<rt>じ</rt></ruby>, a small text for each part of the base.

using System.Text;
using AngleSharp.Dom;

namespace Filee.Engines.Hwp.Hwpx;

internal sealed partial class HtmlReader
{
    /// <summary>The text of a part of a ruby and its look, that of its first letter.</summary>
    private readonly record struct RubyPart(string Text, HCharFormat Format);

    /// <summary>
    /// A ruby as text with its small texts (<see cref="HRuby"/>). One with more than text in it (pictures, links, a ruby
    /// in a ruby, a second level of small texts) is read as any other text, each small text in parentheses after its base.
    /// </summary>
    private void Ruby(IElement ruby, CssDeclarations style, Sink sink, Context context)
    {
        if (context.Pre || Rubies(ruby, style, context) is not { } inlines)
        {
            Inline(ruby, sink, context);
            return;
        }
        Bookmark(ruby, sink);
        foreach (var inline in inlines)
        {
            AddInline(inline, sink, context);
            sink.LineStart = false;
            sink.EndsWithSpace = false;
        }
    }

    private List<HInline>? Rubies(IElement ruby, CssDeclarations rubyStyle, Context context)
    {
        var inlines = new List<HInline>();
        var (bases, smalls) = (new List<RubyPart>(), new List<RubyPart>());
        var open = false; // the last base takes the text that follows
        foreach (var node in ruby.ChildNodes)
        {
            if (node is IElement { LocalName: "rt" } rt)
            {
                var style = StyleOf(rt);
                if (style.Get("display") is "none")
                    continue;
                if (Part(rt, context with { Format = CharFormat("rt", rt, style, context.Format, context.Backdrop) }) is not { } small)
                    return null;
                smalls.Add(small);
                continue;
            }
            if (node is not (IText or IElement) || node is IElement skipped && Skipped.Contains(skipped.LocalName)
                || node is IText { Data: var data } && string.IsNullOrWhiteSpace(data))
                continue;
            if (node is IElement { LocalName: "rtc" } || Part(node, context) is not { } part)
                return null;
            if (smalls.Count > 0)
            {
                Close();
                open = false;
            }
            var own = node is IElement { LocalName: "rb" };
            if (open && !own)
                bases[^1] = bases[^1] with { Text = bases[^1].Text + part.Text };
            else
                bases.Add(part);
            open = !own;
        }
        Close();
        return inlines.Count > 0 ? inlines : null;

        void Close()
        {
            // A small text for each base, or one for all of them.
            if (smalls.Count != bases.Count)
                (bases, smalls) = (Joined(bases), Joined(smalls));
            for (var i = 0; i < bases.Count; i++)
            {
                var (main, small) = (bases[i], i < smalls.Count ? smalls[i] : default);
                var (text, over) = (main.Text.Trim(' '), (small.Text ?? "").Trim(' '));
                if (text.Length is 0 or > HTextObject.MaxFlowingLength || over.Length is 0 or > HTextObject.MaxLength)
                {
                    // Too long to stand on one line, or with nothing over it.
                    if (main.Text.Length > 0)
                        inlines.Add(new HText(main.Text, main.Format));
                    if (over.Length > 0)
                        inlines.Add(new HText($"({over})", main.Format));
                    continue;
                }
                var look = small.Format with { Underline = null, Strike = null, Shade = null, Superscript = null, Subscript = null };
                // Half the size of a base whose size its paragraph's style gives.
                if (main.Format.Size is null && look.Size is { } size && Math.Abs(size - BaseSize / 2) <= BaseSize / 20)
                    look = look with { Size = null };
                inlines.Add(new HRuby(text, main.Format, over, look)
                {
                    Below = (rubyStyle.Get("ruby-position") ?? "").Contains("under", StringComparison.OrdinalIgnoreCase),
                    Align = rubyStyle.Get("ruby-align")?.Trim().ToLowerInvariant() switch
                    {
                        "start" or "left" => HRubyAlign.Left,
                        "center" => HRubyAlign.Center,
                        "space-between" => HRubyAlign.Spread,
                        // Browsers spread East Asian letters only.
                        _ => over[0] >= 0x1100 ? HRubyAlign.SpreadAround : HRubyAlign.Center,
                    },
                });
            }
            bases = [];
            smalls = [];
        }

        static List<RubyPart> Joined(List<RubyPart> parts) =>
            parts.Count == 0 ? [] : [new RubyPart(string.Concat(parts.Select(p => p.Text)), parts[0].Format)];
    }

    /// <summary>The text of a part of a ruby, its white space collapsed; null when it holds more than text.</summary>
    private RubyPart? Part(INode node, Context context)
    {
        var text = new StringBuilder();
        HCharFormat? first = null;
        return Read(node, context) ? new RubyPart(Whitespace().Replace(text.ToString(), " "), first ?? context.Format) : null;

        bool Read(INode from, Context c)
        {
            if (from is IText { Data: var data })
            {
                if (!string.IsNullOrWhiteSpace(data))
                    first ??= c.Format;
                text.Append(data);
                return text.Length <= MaxRubyPart;
            }
            if (from is not IElement element)
                return true;
            var name = element.LocalName.ToLowerInvariant();
            if (Skipped.Contains(name) || element.HasAttribute("hidden"))
                return true;
            if (c.Depth > MaxDepth || name is "ruby" or "a" or "img" or "image" or "svg" or "math" or "br" or "q")
                return false;
            var style = StyleOf(element);
            if (style.Get("display") is "none")
                return true;
            if (IsBlock(name, style))
                return false;
            // The small text's own look is its context's (CharFormat above).
            var inner = c with { Format = name == "rt" ? c.Format : CharFormat(name, element, style, c.Format, c.Backdrop), Depth = c.Depth + 1 };
            foreach (var child in element.ChildNodes)
            {
                if (!Read(child, inner))
                    return false;
            }
            return true;
        }
    }

    /// <summary>The longest part of a ruby read as one, white space included.</summary>
    private const int MaxRubyPart = 2_000;
}
