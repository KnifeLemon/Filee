// Markdown → HDocument with Markdig (BSD-2-Clause), so Markdown → HWPX needs no external engine.
//
// Mirrors PandocAstReader: headings (with their ids as bookmarks), paragraphs, bold / italic / strike / sub- and
// superscript / inserted / marked text, code, lists (1. / a. / i. / A. / I. with the start number, nested levels),
// task lists, block quotes, pipe and grid tables with spans and column alignment (as the cells' paragraph alignment),
// definition lists, links, images, footnotes and TeX math (#1652: $ … $, $$ … $$, \( … \), \[ … \], see MarkdownMath),
// read by LatexMath into equations: a display equation alone in its paragraph is centred, and math LatexMath doesn't
// read stays its source as text. Equations count against DocumentLimits.MaxObjects. The YAML front matter's "title", "subtitle", "author" and "date"
// become the document's metadata. Raw HTML is skipped, except <br>. For the PPTX writer, blocks keep what they were
// (HBlockRole): code lines, thematic breaks and the content of Pandoc-style "::: notes" containers (speaker notes). A
// code block is one shaded box in a monospace font: a borderless one-column table with a row per line, so it can break
// across pages. A block marked "mermaid" that holds a flowchart becomes a drawing where the caller gives a folder for its
// picture (Diagrams/MarkdownDiagrams).

using Filee.Engines.Diagrams;
using Filee.Engines.Documents;
using Filee.Engines.Infrastructure;
using Filee.Engines.Typesetting;
using Markdig;
using Markdig.Extensions.CustomContainers;
using Markdig.Extensions.DefinitionLists;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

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
        .Use<TexMathExtension>()
        .Build();

    private static readonly HCharFormat Plain = default;
    private static readonly HCharFormat CodeFormat = new(Shade: "#F1F0F5");

    /// <summary>Monospace fonts for code blocks, the first installed one wins (Windows, macOS, Linux).</summary>
    private static readonly string[] MonospaceFonts = ["Consolas", "Menlo", "DejaVu Sans Mono", "Liberation Mono", "Courier New"];

    private static readonly Lazy<HCharFormat> CodeBlockFormat = new(() =>
    {
        var font = MonospaceFonts.FirstOrDefault(f => InstalledFonts.Find(f) is { Usable: true }) ?? "Courier New";
        return new HCharFormat(Font: font);
    });

    /// <summary>Padding inside a code box: 2 mm at the sides, 1.5 mm above the first line and below the last.</summary>
    private const int CodeSidePadding = 567;
    private const int CodeEndPadding = 425;
    private readonly string _baseFolder;
    private readonly string? _resourceRoot;

    /// <summary>A folder of pictures Filee wrote itself (a notebook's attachments), allowed besides the resource root.</summary>
    private readonly string? _mediaFolder;

    /// <summary>Counts the equations (a file of a million "$x$" would lay out a million of them).</summary>
    private readonly DocumentBudget _budget;

    /// <summary>Where the pictures of drawn diagrams go; null keeps their code.</summary>
    private readonly string? _diagramFolder;
    private readonly MarkdownDiagrams _diagrams = new();

    private MarkdownReader(string baseFolder, string? resourceRoot, string? mediaFolder, DocumentLimits? limits, string? diagramFolder)
    {
        _diagramFolder = diagramFolder;
        _baseFolder = baseFolder;
        _resourceRoot = resourceRoot;
        _mediaFolder = mediaFolder;
        _budget = new DocumentBudget(limits ?? DocumentLimits.Default);
    }

    /// <summary>Parses Markdown text.</summary>
    /// <param name="markdown">The document text.</param>
    /// <param name="baseFolder">Folder of the Markdown file: relative image paths are resolved against it.</param>
    /// <param name="resourceRoot">Folder images must be inside (e.g. an unpacked TXTZ book); default: <paramref name="baseFolder"/>.</param>
    public static HDocument Read(string markdown, string baseFolder, string? resourceRoot = null) =>
        Read(markdown, baseFolder, resourceRoot, mediaFolder: null);

    /// <param name="mediaFolder">A folder of pictures Filee wrote itself, which images may name too (file: URLs).</param>
    /// <param name="limits">Limits of what is read; default <see cref="DocumentLimits.Default"/>.</param>
    /// <param name="diagramFolder">Draw Mermaid flowcharts, their pictures in this folder; null keeps their code.</param>
    internal static HDocument Read(string markdown, string baseFolder, string? resourceRoot, string? mediaFolder, DocumentLimits? limits = null,
        string? diagramFolder = null)
    {
        var parsed = Markdown.Parse(markdown, Pipeline);
        var reader = new MarkdownReader(baseFolder, resourceRoot, mediaFolder, limits, diagramFolder);
        var section = new HSection();
        reader.Blocks(parsed, section.Blocks, new Context());
        var document = new HDocument();
        Metadata(parsed, document);
        document.Sections.Add(section);
        return document;
    }

    /// <summary>
    /// List nesting and indentation of the blocks being read, their role (speaker notes), and whether they are inside a
    /// block quote.
    /// </summary>
    private readonly record struct Context(int ListLevel = 0, int Indent = 0, HBlockRole Role = HBlockRole.Body, bool Quote = false);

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
                {
                    // $$ on lines of their own: a centred display equation; its source as before when it isn't read.
                    var tex = math.Lines.ToString();
                    if (Equation(tex, display: true, '$', Plain) is HEquation equation)
                    {
                        var paragraph = NewParagraph(context);
                        paragraph.Format = paragraph.Format with { Align = HAlign.Center };
                        paragraph.Inlines.Add(equation);
                        output.Add(paragraph);
                    }
                    else
                    {
                        CodeLines(math, output, context, Plain with { Italic = true }, HBlockRole.Body);
                    }
                    break;
                }
            case CodeBlock code when _diagramFolder is not null && context.Role == HBlockRole.Body && _diagrams.Picture(code, _diagramFolder, context.Indent) is { } diagram:
                {
                    var paragraph = NewParagraph(context);
                    paragraph.Format = paragraph.Format with { Align = HAlign.Center };
                    paragraph.Inlines.Add(diagram);
                    output.Add(paragraph);
                    break;
                }
            case CodeBlock code:
                // Speaker notes keep their lines as notes; elsewhere one shaded box of code lines.
                if (context.Role == HBlockRole.Body)
                    output.Add(CodeBox(code, context));
                else
                    CodeLines(code, output, context, CodeFormat, HBlockRole.Code);
                break;
            case ThematicBreakBlock:
                {
                    var rule = NewParagraph(context);
                    if (context.Role == HBlockRole.Body)
                        rule.Role = HBlockRole.Rule;
                    output.Add(rule);
                    break;
                }
            case Table table:
                {
                    var hTable = TableBlock(table, context);
                    hTable.Role = context.Role;
                    output.Add(hTable);
                    break;
                }
            case CustomContainer container when IsNotes(container):
                Blocks(container, output, context with { Role = HBlockRole.Notes });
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
            Role = context.Role,
        };

    /// <summary>Pandoc's speaker notes: <c>::: notes</c> or <c>::: {.notes}</c>.</summary>
    private static bool IsNotes(CustomContainer container) =>
        string.Equals(container.Info, "notes", StringComparison.OrdinalIgnoreCase)
        || (container.Info ?? "").Trim('{', '}', ' ').Split(' ').Contains(".notes", StringComparer.OrdinalIgnoreCase)
        || container.GetAttributes().Classes?.Contains("notes", StringComparer.OrdinalIgnoreCase) == true;

    private HParagraph Paragraph(ContainerInline? inlines, Context context)
    {
        var paragraph = NewParagraph(context);
        Inlines(inlines, paragraph.Inlines, Plain);
        DisplayMath(paragraph);
        return paragraph;
    }

    /// <summary>
    /// A paragraph of display math only ($$x$$, \[x\], one or more on their lines): centred, one equation per line.
    /// Display math among text stays in its line, as an inline equation.
    /// </summary>
    private static void DisplayMath(HParagraph paragraph)
    {
        if (!paragraph.Inlines.Any(i => i is HEquation { Display: true }))
            return;
        var alone = paragraph.Inlines.All(i => i is HEquation { Display: true } or HLineBreak or HBookmark
                                               || (i is HText { Text: var text } and not HEquation && string.IsNullOrWhiteSpace(text)));
        if (alone)
        {
            var kept = paragraph.Inlines.Where(i => i is HEquation or HBookmark).ToList();
            paragraph.Inlines.Clear();
            foreach (var inline in kept)
            {
                if (inline is HEquation && paragraph.Inlines.Any(i => i is HEquation))
                    paragraph.Inlines.Add(new HLineBreak(Plain));
                paragraph.Inlines.Add(inline);
            }
            paragraph.Format = paragraph.Format with { Align = HAlign.Center };
            return;
        }
        for (var i = 0; i < paragraph.Inlines.Count; i++)
        {
            if (paragraph.Inlines[i] is HEquation { Display: true } display)
                paragraph.Inlines[i] = new HEquation(display.Math, display.Format, display.Text) { Tex = display.Tex };
        }
    }

    /// <summary>
    /// TeX math as an equation; its source as text when LatexMath doesn't read it (too long or nested too deep).
    /// </summary>
    private HText Equation(string tex, bool display, char delimiter, HCharFormat format)
    {
        var source = MarkdownMath.Source(tex, display, delimiter);
        var trimmed = tex.Trim();
        if (LatexMath.Parse(trimmed) is not { } tree)
            return new HText(source, format);
        _budget.Object();
        return new HEquation(tree, format, source) { Tex = trimmed, Display = display };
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

    private static void CodeLines(LeafBlock code, List<HBlock> output, Context context, HCharFormat format, HBlockRole role)
    {
        foreach (var line in code.Lines.ToString().Replace("\r\n", "\n").Split('\n'))
        {
            var paragraph = NewParagraph(context);
            if (context.Role == HBlockRole.Body)
                paragraph.Role = role;
            if (line.Length > 0)
                paragraph.Inlines.Add(new HText(line, format));
            output.Add(paragraph);
        }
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
            // Code lines for the PPTX writer and the renderer, inside the box the other writers write.
            var paragraph = new HParagraph { Role = HBlockRole.Code };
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
                            var paragraph = Paragraph(paragraphBlock.Inline, context);
                            paragraph.List = new HListRef(numbering, context.ListLevel, Numbered: first);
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
                // The cell's column as Markdig names it (grid tables), else counted along the row. A spanning cell takes
                // its first column's alignment.
                if (cell.ColumnIndex >= 0)
                    column = cell.ColumnIndex;
                if (column < table.ColumnDefinitions.Count && Align(table.ColumnDefinitions[column].Alignment) is { } align)
                    foreach (var paragraph in hCell.Blocks.OfType<HParagraph>())
                        paragraph.Format = paragraph.Format with { Align = align };
                column += hCell.ColSpan;
                hRow.Cells.Add(hCell);
            }
            hTable.Rows.Add(hRow);
        }
        return hTable;
    }

    /// <summary>A column's ":---", ":---:" or "---:"; null (plain "---") leaves the paragraphs as they are.</summary>
    private static HAlign? Align(TableColumnAlign? alignment) => alignment switch
    {
        TableColumnAlign.Left => HAlign.Left,
        TableColumnAlign.Center => HAlign.Center,
        TableColumnAlign.Right => HAlign.Right,
        _ => null,
    };

    /// <summary>Header cells are bold, as Markdown renderers show them; their math stays math ($x^2$ as in body cells).</summary>
    private static void BoldHeader(List<HBlock> blocks)
    {
        foreach (var paragraph in blocks.OfType<HParagraph>())
            for (var i = 0; i < paragraph.Inlines.Count; i++)
                if (paragraph.Inlines[i] is HText text and not HEquation && text.Format.Bold is null)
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
                    output.Add(Equation(math.Content.ToString(), math.DelimiterCount == 2, math.Delimiter, format));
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
        var path = ResolveImage(image.Url, _baseFolder, _resourceRoot)
                   ?? (_mediaFolder is null ? null : DocumentFiles.Find(image.Url, _baseFolder, _mediaFolder));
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

    /// <summary>
    /// "title", "subtitle", "author" (one, or a list) and "date" from the YAML front matter, if any. Read as parser
    /// events, not as a tree, so nesting or aliases in a hostile file cost nothing: only top-level scalars and lists
    /// of scalars count. YAML that doesn't parse still gives its "title:" line.
    /// </summary>
    private static void Metadata(MarkdownDocument document, HDocument output)
    {
        if (document.Descendants<YamlFrontMatterBlock>().FirstOrDefault() is not { } yaml)
            return;
        var text = yaml.Lines.ToString();
        try
        {
            var parser = new Parser(new StringReader(text));
            var depth = 0;
            string? key = null;
            var values = new List<string>();
            while (parser.MoveNext())
            {
                switch (parser.Current)
                {
                    case DocumentEnd:
                        return; // the first document only
                    case MappingStart or SequenceStart:
                        depth++;
                        if (depth == 2 && key is not null && parser.Current is SequenceStart)
                            values.Clear();
                        else if (depth == 2)
                            key = null; // a nested mapping as a value: left out
                        break;
                    case MappingEnd or SequenceEnd:
                        if (depth == 2 && key is not null)
                        {
                            Assign(output, key, values);
                            key = null;
                        }
                        depth--;
                        break;
                    case Scalar scalar when depth == 1:
                        if (key is null)
                        {
                            key = scalar.Value;
                        }
                        else
                        {
                            Assign(output, key, [scalar.Value]);
                            key = null;
                        }
                        break;
                    case Scalar scalar when depth == 2 && key is not null:
                        values.Add(scalar.Value);
                        break;
                    case AnchorAlias when depth == 1:
                        key = null; // an alias as a value: left out
                        break;
                }
            }
        }
        catch (YamlException)
        {
            output.Title ??= Title(text);
        }
    }

    private static void Assign(HDocument output, string key, List<string> values)
    {
        var clean = values.Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        if (clean.Count == 0)
            return;
        switch (key.Trim().ToLowerInvariant())
        {
            case "title":
                output.Title = string.Join(" ", clean);
                break;
            case "subtitle":
                output.Subtitle = string.Join(" ", clean);
                break;
            case "author" or "authors":
                output.Authors.AddRange(clean);
                break;
            case "date":
                output.Date = string.Join(" ", clean);
                break;
        }
    }

    /// <summary>The "title:" line of front matter that isn't valid YAML.</summary>
    private static string? Title(string yaml)
    {
        foreach (var line in yaml.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
                return trimmed["title:".Length..].Trim().Trim('"', '\'') is { Length: > 0 } title ? title : null;
        }
        return null;
    }
}
