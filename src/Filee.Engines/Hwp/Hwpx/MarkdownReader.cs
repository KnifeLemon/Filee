// Markdown → HDocument with Markdig (BSD-2-Clause), so Markdown → HWPX needs no external engine.
//
// Mirrors PandocAstReader: headings (with their ids as bookmarks), paragraphs, bold / italic / strike / sub- and
// superscript / inserted / marked text, code, lists (1. / a. / i. / A. / I. with the start number, nested levels),
// task lists, block quotes, pipe and grid tables with spans, definition lists, links, images, footnotes and math.
// The YAML front matter's "title" becomes the document title. Raw HTML is skipped, except <br>. A code block is one
// shaded box in a monospace font: a borderless one-column table with a row per line, so it can break across pages.

using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;
using Filee.Engines.Vector.Mermaid;
using Markdig;
using Markdig.Extensions.DefinitionLists;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Filee.Engines.Hwp.Hwpx;

internal sealed class MarkdownReader
{
    /// <summary>Indent per block quote level (same as PandocAstReader).</summary>
    private const int QuoteIndent = 2000;

    /// <summary>A block quote's bar and background (#1098): the indent alone doesn't read as a quote on a page.</summary>
    private static readonly HBorder QuoteBar = new(HBorderStyle.Solid, 1, "#B8B8C0");
    private const string QuoteFill = "#F7F7F9";

    /// <summary>GitHub-style Markdown plus the common extensions (tables, footnotes, task lists, math, …).</summary>
    public static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseYamlFrontMatter()
        .Build();

    private static readonly HCharFormat Plain = default;
    private static readonly HCharFormat CodeFormat = new(Shade: "#F1F0F5");

    /// <summary>Monospace fonts for code blocks, the first installed one wins (Windows, macOS, Linux).</summary>
    private static readonly string[] MonospaceFonts = ["Consolas", "Menlo", "DejaVu Sans Mono", "Liberation Mono", "Courier New"];

    private static readonly Lazy<HCharFormat> CodeBlockFormat = new(() =>
    {
        var font = MonospaceFonts.FirstOrDefault(f => RhwpFonts.Find(f) is { Usable: true }) ?? "Courier New";
        return new HCharFormat(Font: font);
    });

    /// <summary>Padding inside a code box: 2 mm at the sides, 1.5 mm above the first line and below the last.</summary>
    private const int CodeSidePadding = 567;
    private const int CodeEndPadding = 425;
    private readonly string _baseFolder;
    private readonly string? _resourceRoot;
    private readonly string? _media;
    private const int MaxDiagrams = 200;
    private int _diagrams;

    private MarkdownReader(string baseFolder, string? resourceRoot, string? media)
    {
        _baseFolder = baseFolder;
        _resourceRoot = resourceRoot;
        _media = media;
    }

    /// <summary>Parses Markdown text.</summary>
    /// <param name="markdown">The document text.</param>
    /// <param name="baseFolder">Folder of the Markdown file: relative image paths are resolved against it.</param>
    /// <param name="resourceRoot">Folder images must be inside (e.g. an unpacked TXTZ book); default: <paramref name="baseFolder"/>.</param>
    /// <param name="media">Scratch folder for pictures generated from fenced mermaid code blocks.</param>
    public static HDocument Read(string markdown, string baseFolder, string? resourceRoot = null, string? media = null)
    {
        var parsed = Markdown.Parse(markdown, Pipeline);
        var reader = new MarkdownReader(baseFolder, resourceRoot, media);
        var section = new HSection();
        reader.Blocks(parsed, section.Blocks, new Context());
        var document = new HDocument { Title = Title(parsed) };
        document.Sections.Add(section);
        return document;
    }

    /// <summary>List nesting and indentation of the blocks being read, and whether they are inside a block quote.</summary>
    private readonly record struct Context(int ListLevel = 0, int Indent = 0, bool Quote = false);

    // ───────────────────────── Blocks ─────────────────────────

    private void Blocks(ContainerBlock container, List<HBlock> output, Context context)
    {
        foreach (var block in container)
            Block(block, output, context);
    }

    private void Block(Block block, List<HBlock> output, Context context)
    {
        switch (block)
        {
            // First: YAML front matter is a code block and HTML blocks are leaf blocks in Markdig's model.
            case HtmlBlock or YamlFrontMatterBlock or LinkReferenceDefinitionGroup or FootnoteGroup:
                break; // raw HTML, metadata and definitions carry no document text (footnotes are read at their links)
            case HeadingBlock heading:
                output.Add(Heading(heading, context));
                break;
            case ParagraphBlock paragraph:
                output.Add(Paragraph(paragraph.Inline, context));
                break;
            case ListBlock list:
                List(list, output, context);
                break;
            case QuoteBlock quote:
                Blocks(quote, output, context with { Indent = context.Indent + QuoteIndent, Quote = true });
                break;
            case MathBlock math:
                CodeLines(math, output, context, Plain with { Italic = true });
                break;
            case CodeBlock code:
                output.Add(Mermaid(code, context) is { } diagram ? diagram : CodeBox(code, context));
                break;
            case ThematicBreakBlock:
                output.Add(NewParagraph(context));
                break;
            case Table table:
                output.Add(TableBlock(table, context));
                break;
            case DefinitionList definitions:
                DefinitionListBlock(definitions, output, context);
                break;
            case ContainerBlock container:
                Blocks(container, output, context); // figures, custom containers, …
                break;
            case LeafBlock { Inline: { } inline }:
                output.Add(Paragraph(inline, context));
                break;
        }
    }

    private static HParagraph NewParagraph(Context context) =>
        new()
        {
            Format = context.Quote ? new HParaFormat(Left: context.Indent, LeftBar: QuoteBar, Fill: QuoteFill)
                : context.Indent > 0 ? new HParaFormat(Left: context.Indent)
                : default,
        };

    private HParagraph Paragraph(ContainerInline? inlines, Context context)
    {
        var paragraph = NewParagraph(context);
        Inlines(inlines, paragraph.Inlines, Plain);
        return paragraph;
    }

    private HParagraph Heading(HeadingBlock heading, Context context)
    {
        var paragraph = Paragraph(heading.Inline, context);
        paragraph.HeadingLevel = Math.Clamp(heading.Level, 1, 9);
        // Heading ids are link targets ("#id" links, e.g. a table of contents).
        if (heading.GetAttributes().Id is { Length: > 0 } id)
            paragraph.Inlines.Insert(0, new HBookmark(id));
        return paragraph;
    }

    private static void CodeLines(LeafBlock code, List<HBlock> output, Context context, HCharFormat format)
    {
        foreach (var line in code.Lines.ToString().Replace("\r\n", "\n").Split('\n'))
        {
            var paragraph = NewParagraph(context);
            if (line.Length > 0)
                paragraph.Inlines.Add(new HText(line, format));
            output.Add(paragraph);
        }
    }

    /// <summary>
    /// A fenced <c>mermaid</c> code block becomes a rendered diagram picture (#2206). An unsupported or malformed
    /// diagram stays as the code box, so the source text is never silently lost.
    /// </summary>
    private HParagraph? Mermaid(CodeBlock code, Context context)
    {
        if (code is not FencedCodeBlock fenced || !IsMermaid(fenced.Info) || _media is null || _diagrams >= MaxDiagrams)
            return null;
        try
        {
            Directory.CreateDirectory(_media);
            var png = Path.Combine(_media, $"mermaid-{++_diagrams}.png");
            MermaidEngine.WritePng(fenced.Lines.ToString(), png);
            var paragraph = NewParagraph(context);
            paragraph.Inlines.Add(new HImage(png));
            return paragraph;
        }
        catch (ConversionRefusedException)
        {
            return null; // text fallback: the original source in a code box
        }
    }

    internal static bool IsMermaid(string? info)
    {
        if (string.IsNullOrWhiteSpace(info))
            return false;
        var word = info.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return word is not null && word.Equals("mermaid", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A code block as one shaded box (#406): before, each line was a paragraph with shaded text, which left a strip per
    /// line, gaps between them and none on empty lines.
    /// </summary>
    private static HTable CodeBox(LeafBlock code, Context context)
    {
        var lines = code.Lines.ToString().Replace("\r\n", "\n").Split('\n');
        // The sides are padded by the table; the first line's cell is padded above and the last one's below.
        var single = lines.Length == 1;
        var table = new HTable
        {
            ColumnCount = 1,
            Indent = context.Indent,
            Borders = HBorders.Empty,
            CellMargin = new HInsets(CodeSidePadding, CodeSidePadding, single ? CodeEndPadding : 0, single ? CodeEndPadding : 0),
        };
        for (var i = 0; i < lines.Length; i++)
        {
            var cell = new HCell { Fill = CodeFormat.Shade, Borders = HBorders.Empty };
            if (!single && (i == 0 || i == lines.Length - 1))
                cell.CellMargin = new HInsets(CodeSidePadding, CodeSidePadding, i == 0 ? CodeEndPadding : 0, i == 0 ? 0 : CodeEndPadding);
            var paragraph = new HParagraph();
            if (lines[i].Length > 0)
                paragraph.Inlines.Add(new HText(lines[i], CodeBlockFormat.Value));
            cell.Blocks.Add(paragraph);
            var row = new HRow();
            row.Cells.Add(cell);
            table.Rows.Add(row);
        }
        return table;
    }

    private static HNumbering Numbering(ListBlock list)
    {
        string[] bullets = ["●", "○", "■"];
        string[] defaultFormats = ["DIGIT", "LATIN_CAPITAL", "ROMAN_SMALL"];
        var numbering = new HNumbering();
        var start = int.TryParse(list.OrderedStart, out var value) ? Math.Max(1, value) : 1;
        for (var level = 1; level <= 7; level++)
        {
            if (!list.IsOrdered)
            {
                numbering.Levels.Add(new HNumberingLevel("DIGIT", bullets[(level - 1) % 3], 1, Bullet: true));
                continue;
            }
            // The first level follows the Markdown list; deeper levels use the usual 1. → A. → i. sequence.
            var format = level > 1 ? defaultFormats[(level - 1) % 3] : list.BulletType switch
            {
                'a' => "LATIN_SMALL",
                'A' => "LATIN_CAPITAL",
                'i' => "ROMAN_SMALL",
                'I' => "ROMAN_CAPITAL",
                _ => "DIGIT",
            };
            var text = list.OrderedDelimiter == ')' ? $"^{level})" : $"^{level}.";
            numbering.Levels.Add(new HNumberingLevel(format, text, level == 1 ? start : 1, Bullet: false));
        }
        return numbering;
    }

    private void List(ListBlock list, List<HBlock> output, Context context)
    {
        var numbering = Numbering(list);
        foreach (var item in list.OfType<ListItemBlock>())
        {
            // Only the first paragraph of an item carries the bullet or number.
            var first = true;
            foreach (var block in item)
            {
                switch (block)
                {
                    case ParagraphBlock paragraphBlock:
                        {
                            // A task list item already starts with its checkbox ("☑" / "☐"): don't add a bullet too.
                            // A numbered one keeps its number, which says something the checkbox doesn't.
                            var isTask = first && !list.IsOrdered && paragraphBlock.Inline?.FirstChild is TaskList;
                            var paragraph = Paragraph(paragraphBlock.Inline, context);
                            paragraph.List = new HListRef(numbering, context.ListLevel, Numbered: first && !isTask);
                            output.Add(paragraph);
                            first = false;
                            break;
                        }
                    case ListBlock nested:
                        List(nested, output, context with { ListLevel = context.ListLevel + 1 });
                        break;
                    default:
                        Block(block, output, context);
                        first = false;
                        break;
                }
            }
        }
    }

    private HTable TableBlock(Table table, Context context)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = Math.Max(table.ColumnDefinitions.Count, rows.Count == 0 ? 1 : rows.Max(r => r.OfType<TableCell>().Sum(c => Math.Max(1, c.ColumnSpan))));
        var widths = table.ColumnDefinitions.Select(d => (double)d.Width / 100).ToList();
        while (widths.Count < columns)
            widths.Add(0);
        var hTable = new HTable
        {
            ColumnCount = columns,
            RelativeWidths = widths.Take(columns).All(w => w <= 0) ? null : [.. widths.Take(columns)],
            Indent = context.Indent,
        };
        foreach (var row in rows)
        {
            var hRow = new HRow { Header = row.IsHeader };
            var column = 0;
            foreach (var cell in row.OfType<TableCell>())
            {
                var hCell = new HCell
                {
                    RowSpan = Math.Max(1, cell.RowSpan),
                    ColSpan = Math.Max(1, cell.ColumnSpan),
                };
                Blocks(cell, hCell.Blocks, new Context());
                if (row.IsHeader)
                    BoldHeader(hCell.Blocks);
                // A row below a cell that spans rows has fewer cells: Markdig says which column each one is in (-1 in pipe tables).
                if (ColumnAlign(table, cell.ColumnIndex >= 0 ? cell.ColumnIndex : column) is { } align)
                    AlignCell(hCell.Blocks, align);
                column += hCell.ColSpan;
                hRow.Cells.Add(hCell);
            }
            hTable.Rows.Add(hRow);
        }
        return hTable;
    }

    /// <summary>
    /// The alignment a column's delimiter row gives it (":---:" centred, "---:" right), which Markdown renderers apply to
    /// every cell of the column; null for a column without one.
    /// </summary>
    private static HAlign? ColumnAlign(Table table, int column) =>
        column >= 0 && column < table.ColumnDefinitions.Count
            ? table.ColumnDefinitions[column].Alignment switch
            {
                TableColumnAlign.Left => HAlign.Left,
                TableColumnAlign.Center => HAlign.Center,
                TableColumnAlign.Right => HAlign.Right,
                _ => null,
            }
            : null;

    private static void AlignCell(List<HBlock> blocks, HAlign align)
    {
        foreach (var paragraph in blocks.OfType<HParagraph>())
            if (paragraph.Format.Align is null)
                paragraph.Format = paragraph.Format with { Align = align };
    }

    /// <summary>Header cells are bold, as Markdown renderers show them.</summary>
    private static void BoldHeader(List<HBlock> blocks)
    {
        foreach (var paragraph in blocks.OfType<HParagraph>())
            for (var i = 0; i < paragraph.Inlines.Count; i++)
                if (paragraph.Inlines[i] is HText text && text.Format.Bold is null)
                    paragraph.Inlines[i] = new HText(text.Text, text.Format with { Bold = true });
    }

    private void DefinitionListBlock(DefinitionList definitions, List<HBlock> output, Context context)
    {
        foreach (var item in definitions.OfType<DefinitionItem>())
        {
            foreach (var block in item)
            {
                if (block is DefinitionTerm term)
                {
                    var paragraph = NewParagraph(context);
                    Inlines(term.Inline, paragraph.Inlines, new HCharFormat(Bold: true));
                    output.Add(paragraph);
                }
                else
                {
                    Block(block, output, context with { Indent = context.Indent + QuoteIndent });
                }
            }
        }
    }

    // ───────────────────────── Inlines ─────────────────────────

    private void Inlines(ContainerInline? container, List<HInline> output, HCharFormat format)
    {
        if (container is null)
            return;
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    output.Add(new HText(literal.Content.ToString(), format));
                    break;
                case CodeInline code:
                    output.Add(new HText(code.Content, format with { Shade = CodeFormat.Shade }));
                    break;
                case LineBreakInline lineBreak:
                    output.Add(lineBreak.IsHard ? new HLineBreak(format) : new HText(" ", format));
                    break;
                case EmphasisInline emphasis:
                    Inlines(emphasis, output, Emphasis(emphasis, format));
                    break;
                case LinkInline { IsImage: true } image:
                    if (Image(image) is { } picture)
                        output.Add(picture);
                    break;
                case LinkInline link:
                    Link(link.Url, link, output, format);
                    break;
                case AutolinkInline autolink:
                    {
                        var target = autolink.IsEmail && !autolink.Url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                            ? "mailto:" + autolink.Url
                            : autolink.Url;
                        var hLink = new HLink(target);
                        hLink.Content.Add(new HText(autolink.Url, format));
                        output.Add(hLink);
                        break;
                    }
                case HtmlEntityInline entity:
                    output.Add(new HText(entity.Transcoded.ToString(), format));
                    break;
                case HtmlInline html:
                    if (html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase))
                        output.Add(new HLineBreak(format));
                    break; // other raw HTML carries no text of its own
                case TaskList task:
                    output.Add(new HText(task.Checked ? "☑" : "☐", format)); // the following text starts with a space
                    break;
                case MathInline math:
                    output.Add(new HText(math.Content.ToString(), format with { Italic = true }));
                    break;
                case FootnoteLink { IsBackLink: false } footnote:
                    {
                        var note = new HNote(endnote: false);
                        Blocks(footnote.Footnote, note.Blocks, new Context());
                        output.Add(note);
                        break;
                    }
                case FootnoteLink:
                    break; // the "↩" back link inside a footnote
                case ContainerInline other:
                    Inlines(other, output, format);
                    break;
            }
        }
    }

    private static HCharFormat Emphasis(EmphasisInline emphasis, HCharFormat format) => emphasis.DelimiterChar switch
    {
        '*' or '_' when emphasis.DelimiterCount >= 3 => format with { Bold = true, Italic = true },
        '*' or '_' when emphasis.DelimiterCount == 2 => format with { Bold = true },
        '*' or '_' => format with { Italic = true },
        '~' when emphasis.DelimiterCount >= 2 => format with { Strike = true },
        '~' => format with { Subscript = true, Superscript = null },
        '^' => format with { Superscript = true, Subscript = null },
        '+' => format with { Underline = true },
        '=' => format with { Shade = "#FFF3A3" },
        _ => format,
    };

    private void Link(string? url, ContainerInline content, List<HInline> output, HCharFormat format)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            Inlines(content, output, format);
            return;
        }
        var link = new HLink(url);
        Inlines(content, link.Content, format);
        output.Add(link);
    }

    private HImage? Image(LinkInline image)
    {
        var path = ResolveImage(image.Url, _baseFolder, _resourceRoot);
        if (path is null)
            return null; // remote or missing image: skip rather than produce a broken reference

        // Sizes from the generic attributes extension: ![](a.png){width=50% height=3cm}
        var properties = image.GetAttributes().Properties ?? [];
        string? Attribute(string name) => properties.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        return new HImage(path)
        {
            Width = HwpxUnits.ParseLength(Attribute("width")),
            Height = HwpxUnits.ParseLength(Attribute("height")),
        };
    }

    /// <summary>
    /// Local image path of a Markdown image target, or null for remote / missing images and images outside
    /// <paramref name="resourceRoot"/> (default: <paramref name="baseFolder"/>, see <see cref="DocumentFiles"/>).
    /// </summary>
    internal static string? ResolveImage(string? target, string baseFolder, string? resourceRoot = null) =>
        DocumentFiles.Find(target, baseFolder, resourceRoot ?? baseFolder);

    // ───────────────────────── Helpers ─────────────────────────

    /// <summary>"title:" from the YAML front matter, if any.</summary>
    private static string? Title(MarkdownDocument document)
    {
        if (document.Descendants<YamlFrontMatterBlock>().FirstOrDefault() is not { } yaml)
            return null;
        foreach (var line in yaml.Lines.ToString().Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
                return trimmed["title:".Length..].Trim().Trim('"', '\'') is { Length: > 0 } title ? title : null;
        }
        return null;
    }
}
