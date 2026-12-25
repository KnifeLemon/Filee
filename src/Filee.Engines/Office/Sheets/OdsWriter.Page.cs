// The page setup of an ODS sheet: a page layout and a master page in styles.xml, shared by sheets with the same setup,
// which the sheet's table style names. Excel's top margin goes to the cells with the header inside it, OpenDocument's
// to the header: the header takes the room between, as OdsReader.PageSetup reads it.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static partial class OdsWriter
{
    /// <summary>The page layouts and master pages of a workbook.</summary>
    private sealed class PageStyles(Workbook book)
    {
        private readonly StringBuilder _layouts = new();
        private readonly StringBuilder _masters = new();
        private readonly StringBuilder _texts = new();
        private readonly Dictionary<string, string> _textNames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pages = new(StringComparer.Ordinal);

        /// <summary>The master page for a page setup; null for a sheet that has none.</summary>
        public string? Master(SheetPageSetup setup)
        {
            if (ReferenceEquals(setup, SheetPageSetup.Unset))
                return null;
            var layout = Layout(setup);
            var master = Texts(setup.HeaderFooter);
            if (setup.HeaderFooter.Pictures.Count > 0)
                book.LeaveOut(SpreadsheetConverter.PrintPart); // Calc's headers have text only
            if (!_pages.TryGetValue(layout + master, out var name))
            {
                var number = (_pages.Count + 1).ToString(CultureInfo.InvariantCulture);
                _pages[layout + master] = name = "Page" + number;
                _layouts.Append(CultureInfo.InvariantCulture, $"<style:page-layout style:name=\"pm{number}\">{layout}</style:page-layout>");
                _masters.Append(CultureInfo.InvariantCulture, $"<style:master-page style:name=\"{name}\" style:display-name=\"Page {number}\" style:page-layout-name=\"pm{number}\">{master}</style:master-page>");
            }
            return name;
        }

        /// <summary>office:automatic-styles and office:master-styles of styles.xml; "" when no sheet has a page setup.</summary>
        public string Xml() => _pages.Count == 0 ? ""
            : $"<office:automatic-styles>{_texts}{_layouts}</office:automatic-styles><office:master-styles>{_masters}</office:master-styles>";

        private static string Layout(SheetPageSetup setup)
        {
            static string Points(double points) => string.Create(CultureInfo.InvariantCulture, $"{(double.IsFinite(points) ? Math.Clamp(points, 0, 49 * 72) : 54):0.##}pt");
            var (width, height) = setup.PageSize;
            var texts = setup.HeaderFooter;
            var (header, footer) = (HasHeader(texts), HasFooter(texts));
            var sb = new StringBuilder("<style:page-layout-properties");
            sb.Append(CultureInfo.InvariantCulture, $" fo:page-width=\"{width:0.##}pt\" fo:page-height=\"{height:0.##}pt\" style:print-orientation=\"{(setup.Landscape ? "landscape" : "portrait")}\"");
            sb.Append(CultureInfo.InvariantCulture, $" fo:margin-top=\"{Points(header ? setup.HeaderMargin : setup.TopMargin)}\" fo:margin-bottom=\"{Points(footer ? setup.FooterMargin : setup.BottomMargin)}\" fo:margin-left=\"{Points(setup.LeftMargin)}\" fo:margin-right=\"{Points(setup.RightMargin)}\"");
            sb.Append(CultureInfo.InvariantCulture, $" style:print=\"{(setup.PrintHeadings ? "headers " : "")}{(setup.PrintGridLines ? "grid " : "")}{(setup.Comments == SheetCommentsPrint.AtEnd ? "annotations " : "")}objects charts drawings zero-values\"");
            sb.Append(CultureInfo.InvariantCulture, $" style:print-page-order=\"{(setup.OverThenDown ? "ltr" : "ttb")}\"");
            if (setup.CenterHorizontally || setup.CenterVertically)
                sb.Append(CultureInfo.InvariantCulture, $" style:table-centering=\"{(!setup.CenterVertically ? "horizontal" : setup.CenterHorizontally ? "both" : "vertical")}\"");
            if (setup.FitToPage)
                sb.Append(CultureInfo.InvariantCulture, $" style:scale-to-X=\"{Math.Clamp(setup.FitWidth, 0, 32_767)}\" style:scale-to-Y=\"{Math.Clamp(setup.FitHeight, 0, 32_767)}\"");
            else if (setup.Scale != 100)
                sb.Append(CultureInfo.InvariantCulture, $" style:scale-to=\"{Math.Clamp(setup.Scale, 10, 400)}%\"");
            if (setup.FirstPageNumber is > 0 and var first)
                sb.Append(CultureInfo.InvariantCulture, $" style:first-page-number=\"{first}\"");
            sb.Append(" style:writing-mode=\"lr-tb\"/>");
            foreach (var (name, side, there, room) in new[] { ("header", "bottom", header, setup.TopMargin - setup.HeaderMargin), ("footer", "top", footer, setup.BottomMargin - setup.FooterMargin) })
                sb.Append(CultureInfo.InvariantCulture, $"<style:{name}-style>{(there ? $"<style:header-footer-properties fo:min-height=\"{Points(Math.Max(0, room))}\" fo:margin-left=\"0pt\" fo:margin-right=\"0pt\" fo:margin-{side}=\"0pt\"/>" : "")}</style:{name}-style>");
            return sb.ToString();
        }

        private static bool Any(SheetHeaderFooter texts, string? odd, string? even, string? first) =>
            !string.IsNullOrEmpty(odd) || texts.DifferentOddEven && !string.IsNullOrEmpty(even) || texts.DifferentFirst && !string.IsNullOrEmpty(first);

        private static bool HasHeader(SheetHeaderFooter texts) => Any(texts, texts.OddHeader, texts.EvenHeader, texts.FirstHeader);

        private static bool HasFooter(SheetHeaderFooter texts) => Any(texts, texts.OddFooter, texts.EvenFooter, texts.FirstFooter);

        private string Texts(SheetHeaderFooter texts)
        {
            var sb = new StringBuilder();
            Region("header", HasHeader(texts), texts.OddHeader, texts.EvenHeader, texts.FirstHeader);
            Region("footer", HasFooter(texts), texts.OddFooter, texts.EvenFooter, texts.FirstFooter);
            return sb.ToString();

            void Region(string name, bool there, string? odd, string? even, string? first)
            {
                if (!there)
                {
                    sb.Append(CultureInfo.InvariantCulture, $"<style:{name} style:display=\"false\"/>");
                    return;
                }
                sb.Append(CultureInfo.InvariantCulture, $"<style:{name}>{Sections(odd)}</style:{name}>");
                if (texts.DifferentOddEven)
                    sb.Append(CultureInfo.InvariantCulture, $"<style:{name}-left>{Sections(even)}</style:{name}-left>");
                if (texts.DifferentFirst)
                    sb.Append(CultureInfo.InvariantCulture, $"<style:{name}-first>{Sections(first)}</style:{name}-first>");
            }
        }

        private string Sections(string? code)
        {
            var sections = HeaderFooterText.Parse(code);
            return $"<style:region-left>{Paragraphs(sections.Left)}</style:region-left><style:region-center>{Paragraphs(sections.Center)}</style:region-center><style:region-right>{Paragraphs(sections.Right)}</style:region-right>";
        }

        private string Paragraphs(IReadOnlyList<HeaderPiece> pieces)
        {
            var sb = new StringBuilder("<text:p>");
            for (var i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                var style = Text(piece);
                var (open, close) = style is null ? ("", "") : ($"<text:span text:style-name=\"{style}\">", "</text:span>");
                if (piece.Field == HeaderField.None)
                {
                    foreach (var (n, line) in piece.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Index())
                    {
                        if (n > 0)
                            sb.Append("</text:p><text:p>");
                        Line(sb, line, 0, line.Length, open, close);
                    }
                    continue;
                }
                var full = piece.Field == HeaderField.Path && i + 1 < pieces.Count && pieces[i + 1].Field == HeaderField.FileName;
                if (full)
                    i++;
                if (piece.Offset != 0)
                    book.LeaveOut(SpreadsheetConverter.PrintPart); // Calc numbers pages by the page only
                sb.Append(open).Append(piece.Field switch
                {
                    HeaderField.Page => "<text:page-number>1</text:page-number>",
                    HeaderField.Pages => "<text:page-count>1</text:page-count>",
                    HeaderField.Date => "<text:date/>",
                    HeaderField.Time => "<text:time/>",
                    HeaderField.SheetName => "<text:sheet-name>???</text:sheet-name>",
                    HeaderField.FileName => "<text:file-name text:display=\"name-and-extension\">???</text:file-name>",
                    HeaderField.Path => $"<text:file-name text:display=\"{(full ? "full" : "path")}\">???</text:file-name>",
                    _ => "", // a picture, counted with the page setup
                }).Append(close);
            }
            return sb.Append("</text:p>").ToString();
        }

        /// <summary>The text style of a piece, or null for one in the plain font.</summary>
        private string? Text(HeaderPiece piece)
        {
            var properties = AutomaticStyles.TextProperties(new CellStyle
            {
                Bold = piece.Bold,
                Italic = piece.Italic,
                Underline = piece.Underline || piece.DoubleUnderline,
                DoubleUnderline = piece.DoubleUnderline,
                Strike = piece.Strike,
                Script = piece.Script,
                FontName = piece.Font,
                FontSize = piece.Size,
                Color = piece.Color,
            }, whole: false).ToString();
            if (properties.Length == 0)
                return null;
            if (!_textNames.TryGetValue(properties, out var name))
            {
                _textNames[properties] = name = "MT" + (_textNames.Count + 1).ToString(CultureInfo.InvariantCulture);
                _texts.Append(CultureInfo.InvariantCulture, $"<style:style style:name=\"{name}\" style:family=\"text\"><style:text-properties{properties}/></style:style>");
            }
            return name;
        }
    }

    /// <summary>table:print-ranges of a sheet, or "".</summary>
    /// <param name="name">The sheet's name in the file.</param>
    private static string PrintRanges(Worksheet sheet, string name)
    {
        var prefix = SheetLinks.Quote(name) + ".";
        var ranges = sheet.PrintArea.Where(area => area.Top >= 0 && area.Left >= 0 && area.Bottom >= area.Top && area.Right >= area.Left)
            .Select(area => prefix + SheetComments.CellName(area.Top, area.Left) + ":" + prefix + SheetComments.CellName(area.Bottom, area.Right)).ToList();
        return ranges.Count == 0 ? "" : $" table:print-ranges=\"{Escape(string.Join(' ', ranges))}\"";
    }

    /// <summary>
    /// The rows (or columns) of a sheet in runs that can be written as one: page breaks start a run, and the ones
    /// repeated on every page are in an element of their own, as is every group of the outline. Groups hold the element of
    /// the repeated ones, never the other way round: where one starts or ends among them there are two.
    /// </summary>
    /// <param name="what">"row" or "column".</param>
    /// <param name="limit">The sheet's last one.</param>
    private sealed class Spans(string what, SortedSet<int> breaks, (int First, int Last)? titles, int limit, List<SheetGroup> groups)
    {
        private readonly ILookup<int, SheetGroup> _starts = groups.ToLookup(g => g.First);
        private readonly ILookup<int, SheetGroup> _ends = groups.ToLookup(g => g.Last + 1);
        private readonly int[] _edges = [.. groups.SelectMany(g => new[] { g.First, g.Last + 1 }).Distinct().Order()];
        private int _nextEdge;
        private readonly int[] _breaks = [.. breaks.Where(at => at > 0)];
        private readonly (int First, int Last) _titles = titles is var (first, last) && first >= 0 && last >= first && first <= limit ? (first, Math.Min(last, limit)) : (int.MaxValue, int.MaxValue);
        private int _next;

        /// <summary>The last one that is repeated, or -1.</summary>
        public int LastTitle => _titles.Last == int.MaxValue ? -1 : _titles.Last;

        /// <summary>The last one in a group, or -1.</summary>
        public int LastGrouped => _edges.Length == 0 ? -1 : _edges[^1] - 1;

        /// <summary>Whether the run from <paramref name="at"/> on starts a page, and where it must end (exclusive). Runs are asked for in order.</summary>
        public (bool Break, int End) From(int at)
        {
            while (_next < _breaks.Length && _breaks[_next] < at)
                _next++;
            if (_next < _breaks.Length && _breaks[_next] == at)
                return (true, at + 1);
            while (_nextEdge < _edges.Length && _edges[_nextEdge] <= at)
                _nextEdge++;
            var end = Math.Min(_next < _breaks.Length ? _breaks[_next] : int.MaxValue, _nextEdge < _edges.Length ? _edges[_nextEdge] : int.MaxValue);
            if (at < _titles.First)
                end = Math.Min(end, _titles.First);
            else if (at <= _titles.Last && _titles.Last != int.MaxValue)
                end = Math.Min(end, _titles.Last + 1);
            return (false, end);
        }

        private bool IsTitle(int at) => _titles.Last != int.MaxValue && at >= _titles.First && at <= _titles.Last;

        private bool IsEdge(int at) => _starts.Contains(at) || _ends.Contains(at);

        public string Open(int at) => (_edges.Length == 0 ? "" : string.Concat(_starts[at].Select(g => $"<table:table-{what}-group{(g.Collapsed ? " table:display=\"false\"" : "")}>")))
            + (IsTitle(at) && (at == _titles.First || IsEdge(at)) ? $"<table:table-header-{what}s>" : "");

        /// <param name="next">The first one after the run just written.</param>
        public string Close(int next) => (IsTitle(next - 1) && (next == _titles.Last + 1 || IsEdge(next)) ? $"</table:table-header-{what}s>" : "")
            + (_edges.Length == 0 ? "" : string.Concat(_ends[next].Select(_ => $"</table:table-{what}-group>")));
    }
}
