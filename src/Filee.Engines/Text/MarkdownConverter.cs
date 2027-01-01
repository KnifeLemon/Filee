// Markdown → HTML/TXT and plain-text aliases → TXT, in-process without executing source scripts.
// Markdown rendering uses Markdig (BSD-2-Clause) and works without any optional engine.
// The HTML also serves as an intermediate step (Markdown → HTML → PDF / DOCX through LibreOffice), so local images
// get absolute file URIs whenever the page is written away from the Markdown file.

using System.Globalization;
using System.Net;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Infrastructure;
using Filee.Engines.Vector.Mermaid;
using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.DefinitionLists;
using Markdig.Extensions.Figures;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Tables;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Filee.Engines.Text;

/// <summary>Markdown to HTML/TXT and plain text to UTF-8 TXT without external programs.</summary>
public sealed class MarkdownConverter : IConverter
{
    public string Id => "markdown";
    public string DisplayName => "Text & Markdown (built-in)";
    public int MaxParallelism => 0;

    // Cheaper than Pandoc's Markdown edges, so the built-in path wins for HTML and TXT. Mermaid source is kept as
    // text for TXT targets when a plain-text copy is wanted; picture targets go through the rendering engine.
    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("md", "html", 4), new("md", "txt", 5), new("txt", "txt", 4),
        new("mermaid", "txt", 4),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available(version: EngineVersions.Library("Markdig", typeof(Markdown)));

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var markdown = HwpxConverter.DecodeText(await File.ReadAllBytesAsync(step.InputPath, cancellationToken));
        progress?.Report(0.3);
        var output = step.Output.Allocate(step.To);
        if (output is null)
            return [];

        var content = step.To switch
        {
            "html" => ToHtml(markdown, Path.GetFullPath(step.InputPath), output),
            "txt" => step.From is "txt" or "mermaid" ? markdown : ToPlainText(markdown),
            _ => throw new NotSupportedException(step.To),
        };
        await File.WriteAllTextAsync(output, content,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: step.To == "txt"), cancellationToken);
        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// The text of the Markdown, as Markdig's plain-text rendering gives it. That rendering turns HTML off for the core
    /// blocks, but the renderers of definition lists, figures and GitHub alerts write their tags regardless, so a TXT
    /// held <c>&lt;dl&gt;&lt;dt&gt;…</c>, <c>&lt;figure&gt;&lt;figcaption&gt;…</c> and an alert's title with its SVG
    /// icon. Those three are written here as lines of text: each term and definition, the figure's content and caption,
    /// and the alert's title ("Note") before its text. Tables are written a row per line, the items of an ordered list
    /// keep their numbers and nested lists are indented. Footnotes keep their numbers too: a reference is written as
    /// "[1]" and each footnote starts with the same "[1] ", where the HTML-off rendering dropped the reference and left
    /// the footnote text unnumbered at the end.
    /// </summary>
    internal static string ToPlainText(string markdown)
    {
        var document = Markdown.Parse(markdown, MarkdownReader.Pipeline);
        using var writer = new StringWriter();
        PlainRenderer(writer).Render(document);
        writer.Flush();
        return writer.ToString();
    }

    private static HtmlRenderer PlainRenderer(TextWriter writer)
    {
        var renderer = new HtmlRenderer(writer) { EnableHtmlForBlock = false, EnableHtmlForInline = false, EnableHtmlEscape = false };
        MarkdownReader.Pipeline.Setup(renderer);
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlDefinitionListRenderer>(new PlainDefinitionListRenderer());
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlFigureRenderer>(new PlainFigureRenderer());
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlFigureCaptionRenderer>(new PlainFigureCaptionRenderer());
        renderer.ObjectRenderers.ReplaceOrAdd<AlertBlockRenderer>(new PlainAlertRenderer());
        renderer.ObjectRenderers.ReplaceOrAdd<ListRenderer>(new PlainListRenderer());
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlTableRenderer>(new PlainTableRenderer());
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlFootnoteLinkRenderer>(new PlainFootnoteLinkRenderer());
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlFootnoteGroupRenderer>(new PlainFootnoteGroupRenderer());
        return renderer;
    }

    /// <summary>
    /// A table as one line per row with the cells separated by tabs, as e-books → TXT write tables
    /// (<see cref="PlainTextWriter"/>); Markdig's plain rendering ran every cell of the table into a single line.
    /// </summary>
    private sealed class PlainTableRenderer : HtmlObjectRenderer<Table>
    {
        protected override void Write(HtmlRenderer renderer, Table table)
        {
            renderer.EnsureLine();
            foreach (var row in table.OfType<TableRow>())
            {
                renderer.Write(string.Join('\t', row.OfType<TableCell>().Select(CellText)));
                renderer.WriteLine();
            }
        }

        private static string CellText(TableCell cell)
        {
            using var writer = new StringWriter();
            PlainRenderer(writer).WriteChildren(cell);
            return string.Join(' ', writer.ToString().Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }

    private sealed class PlainDefinitionListRenderer : HtmlObjectRenderer<DefinitionList>
    {
        protected override void Write(HtmlRenderer renderer, DefinitionList list)
        {
            foreach (var item in list.OfType<DefinitionItem>())
            {
                foreach (var block in item)
                {
                    if (block is DefinitionTerm term)
                    {
                        renderer.WriteLeafInline(term);
                        renderer.EnsureLine();
                    }
                    else
                    {
                        renderer.Write(block);
                    }
                }
            }
        }
    }

    /// <summary>
    /// A list as Markdig's HTML list renderer writes it with HTML off, except that each item of an ordered list starts
    /// with its number ("3. "), counted from the list's start number. Without HTML the number is otherwise lost, and a
    /// numbered procedure in the TXT can no longer be followed or referred to ("see step 3"). The number is written in
    /// the list's own style and with its own delimiter, as in the source: "b) ", "C. ", "ii. ". A list inside an item of
    /// another list is indented by two spaces per level, so its numbers don't look like steps of the outer list.
    /// </summary>
    private sealed class PlainListRenderer : HtmlObjectRenderer<ListBlock>
    {
        protected override void Write(HtmlRenderer renderer, ListBlock list)
        {
            renderer.EnsureLine();
            var nested = IsNested(list);
            if (nested)
                renderer.PushIndent("  ");
            var number = list.IsOrdered && int.TryParse(list.OrderedStart, out var start) ? start : 1;
            var delimiter = list.OrderedDelimiter == ')' ? ")" : ".";
            foreach (var item in list.OfType<ListItemBlock>())
            {
                var implicitParagraph = renderer.ImplicitParagraph;
                renderer.ImplicitParagraph = !list.IsLoose;
                renderer.EnsureLine();
                if (list.IsOrdered)
                    renderer.Write(ListMarker(number++, list.BulletType)).Write(delimiter).Write(" ");
                renderer.WriteChildren(item);
                renderer.EnsureLine();
                renderer.ImplicitParagraph = implicitParagraph;
            }
            renderer.EnsureLine();
            if (nested)
                renderer.PopIndent();
        }

        /// <summary>Whether the list is in an item of another list, directly or inside a quote or other block there.</summary>
        private static bool IsNested(ListBlock list)
        {
            for (var parent = list.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is ListItemBlock)
                    return true;
            }
            return false;
        }

        /// <summary>The item number in the list's style: 1, a, A, i or I (Markdig's list extras).</summary>
        private static string ListMarker(int number, char style)
        {
            if (number < 1)
                return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return style switch
            {
                'a' => Letters(number),
                'A' => Letters(number).ToUpperInvariant(),
                'i' => Roman(number).ToLowerInvariant(),
                'I' => Roman(number),
                _ => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
        }

        /// <summary>1 → a, 26 → z, 27 → aa, as browsers count lower-alpha lists.</summary>
        private static string Letters(int number)
        {
            var letters = "";
            for (; number > 0; number = (number - 1) / 26)
                letters = (char)('a' + (number - 1) % 26) + letters;
            return letters;
        }

        private static string Roman(int number)
        {
            if (number >= 4000)
                return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ReadOnlySpan<(int Value, string Symbol)> numerals =
                [(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"),
                 (9, "IX"), (5, "V"), (4, "IV"), (1, "I")];
            var roman = new System.Text.StringBuilder();
            foreach (var (value, symbol) in numerals)
            {
                for (; number >= value; number -= value)
                    roman.Append(symbol);
            }
            return roman.ToString();
        }
    }

    private sealed class PlainFigureRenderer : HtmlObjectRenderer<Figure>
    {
        protected override void Write(HtmlRenderer renderer, Figure figure) => renderer.WriteChildren(figure);
    }

    private sealed class PlainFigureCaptionRenderer : HtmlObjectRenderer<FigureCaption>
    {
        protected override void Write(HtmlRenderer renderer, FigureCaption caption)
        {
            renderer.WriteLeafInline(caption);
            renderer.EnsureLine();
        }
    }

    private sealed class PlainAlertRenderer : HtmlObjectRenderer<AlertBlock>
    {
        protected override void Write(HtmlRenderer renderer, AlertBlock alert)
        {
            var kind = alert.Kind.ToString();
            if (kind.Length > 0)
            {
                renderer.Write(char.ToUpperInvariant(kind[0]) + kind[1..].ToLowerInvariant());
                renderer.EnsureLine();
            }
            renderer.WriteChildren(alert);
        }
    }

    private sealed class PlainFootnoteLinkRenderer : HtmlObjectRenderer<FootnoteLink>
    {
        protected override void Write(HtmlRenderer renderer, FootnoteLink link)
        {
            // The back link at the end of a footnote only points back to the text; it has nothing to say in a TXT.
            if (!link.IsBackLink)
                renderer.Write("[").Write(link.Footnote.Order.ToString(CultureInfo.InvariantCulture)).Write("]");
        }
    }

    private sealed class PlainFootnoteGroupRenderer : HtmlObjectRenderer<FootnoteGroup>
    {
        protected override void Write(HtmlRenderer renderer, FootnoteGroup group)
        {
            foreach (var footnote in group.OfType<Footnote>())
            {
                renderer.EnsureLine();
                renderer.Write("[").Write(footnote.Order.ToString(CultureInfo.InvariantCulture)).Write("] ");
                renderer.WriteChildren(footnote);
                renderer.EnsureLine();
            }
        }
    }

    /// <summary>A complete HTML page for the Markdown file at <paramref name="inputPath"/>, written to <paramref name="outputPath"/>.</summary>
    internal static string ToHtml(string markdown, string inputPath, string outputPath)
    {
        var document = Markdown.Parse(markdown, MarkdownReader.Pipeline);
        ReplaceMermaidBlocks(document);
        var inputFolder = Path.GetDirectoryName(inputPath)!;
        if (!string.Equals(inputFolder, Path.GetDirectoryName(Path.GetFullPath(outputPath)), StringComparison.OrdinalIgnoreCase))
        {
            // Relative image paths would break away from the Markdown file: point them at the original files. Local
            // pictures from outside its folder are left out, as the document readers leave them out (the page may be a
            // step towards LibreOffice, which would embed them).
            foreach (var image in document.Descendants<LinkInline>().Where(l => l.IsImage))
            {
                if (MarkdownReader.ResolveImage(image.Url, inputFolder) is { } path)
                    image.Url = new Uri(path).AbsoluteUri;
                else if (!Uri.TryCreate(image.Url, UriKind.Absolute, out var uri) || uri.IsFile)
                    image.Url = "";
            }
        }

        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        MarkdownReader.Pipeline.Setup(renderer);
        renderer.Render(document);
        var title = document.Descendants<HeadingBlock>().FirstOrDefault() is { Inline: { } heading }
            ? string.Concat(heading.Descendants<LiteralInline>().Select(l => l.Content.ToString()))
            : Path.GetFileNameWithoutExtension(inputPath);
        return HtmlPage(title, writer.ToString());
    }

    /// <summary>
    /// Replaces fenced <c>mermaid</c> code blocks with self-contained data-URI SVG pictures (#2206). Unsupported or
    /// malformed diagrams stay as code so no source is lost.
    /// </summary>
    private static void ReplaceMermaidBlocks(MarkdownDocument document)
    {
        var count = 0;
        foreach (var fenced in document.Descendants<FencedCodeBlock>().ToList())
        {
            if (!MarkdownReader.IsMermaid(fenced.Info))
                continue;
            if (++count > 200)
                break;
            string svg;
            try
            {
                svg = MermaidEngine.RenderSvg(fenced.Lines.ToString());
            }
            catch (ConversionRefusedException)
            {
                continue; // text fallback: keep the original source in the code block
            }
            var encoded = Convert.ToBase64String(new UTF8Encoding(false).GetBytes(svg));
            var html = new HtmlBlock(null)
            {
                Lines = new Markdig.Helpers.StringLineGroup($"""<div class="mermaid"><img src="data:image/svg+xml;base64,{encoded}" alt="Mermaid diagram"/></div>"""),
            };
            if (fenced.Parent is ContainerBlock parent)
            {
                var index = parent.IndexOf(fenced);
                if (index >= 0)
                    parent[index] = html;
            }
        }
    }

    /// <summary>Wraps an HTML fragment into a readable, self-contained page (UTF-8, Korean / Chinese fonts).</summary>
    internal static string HtmlPage(string title, string body) =>
        $$"""
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8">
        <title>{{WebUtility.HtmlEncode(title)}}</title>
        <style>body{font-family:'Noto Sans KR','Malgun Gothic','Microsoft YaHei',sans-serif;max-width:860px;margin:2rem auto;line-height:1.7;padding:0 1rem}table{border-collapse:collapse}td,th{border:1px solid #ccc;padding:4px 8px}pre,code{background:#f4f3f8;border-radius:4px}pre{padding:.6rem .8rem;overflow:auto}img{max-width:100%}blockquote{margin-left:0;padding-left:1rem;border-left:3px solid #ccc;color:#555}
        .markdown-alert{margin:1em 0;padding:.75em 1em}
        .markdown-alert-note{border-left:4px solid #095bb5;background:#eef6ff}.markdown-alert-note .markdown-alert-title{color:#095bb5}
        .markdown-alert-tip{border-left:4px solid #16703e;background:#edf9f0}.markdown-alert-tip .markdown-alert-title{color:#16703e}
        .markdown-alert-important{border-left:4px solid #6b3bb5;background:#f5f0ff}.markdown-alert-important .markdown-alert-title{color:#6b3bb5}
        .markdown-alert-warning{border-left:4px solid #855600;background:#fff8df}.markdown-alert-warning .markdown-alert-title{color:#855600}
        .markdown-alert-caution{border-left:4px solid #b52536;background:#fff0f1}.markdown-alert-caution .markdown-alert-title{color:#b52536}
        .markdown-alert-title{margin:0;font-weight:600}
        .markdown-alert-title svg{fill:currentColor;margin-right:.4em;vertical-align:-.125em}
        .markdown-alert-title+*{margin-top:.35em}
        .markdown-alert>:last-child{margin-bottom:0}
        </style>
        </head>
        <body>
        {{body}}
        </body>
        </html>
        """;
}
