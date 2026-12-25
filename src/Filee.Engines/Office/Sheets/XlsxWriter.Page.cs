// The page setup of an XLSX sheet: printOptions, pageMargins, pageSetup, headerFooter and page breaks; the print area
// and titles as built-in defined names; the pictures of headers and footers as VML shapes named after their section.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static partial class XlsxWriter
{
    /// <summary>Page breaks of each direction on a sheet at most (Excel's files count no further).</summary>
    private const int MaxBreaks = 1022;

    /// <summary>Characters of a defined name's formula Excel takes.</summary>
    private const int MaxFormula = 8192;

    /// <summary>What a sheet says about its pages, from printOptions to colBreaks; "" when it says nothing.</summary>
    private static string Page(Workbook book, Worksheet sheet)
    {
        var sb = new StringBuilder();
        var setup = sheet.PageSetup;
        if (!ReferenceEquals(setup, SheetPageSetup.Unset))
        {
            var options = Flag("horizontalCentered", setup.CenterHorizontally) + Flag("verticalCentered", setup.CenterVertically)
                + Flag("headings", setup.PrintHeadings) + Flag("gridLines", setup.PrintGridLines);
            if (options.Length > 0)
                sb.Append(CultureInfo.InvariantCulture, $"<printOptions{options}/>");
            sb.Append(CultureInfo.InvariantCulture, $"<pageMargins left=\"{Inches(setup.LeftMargin)}\" right=\"{Inches(setup.RightMargin)}\" top=\"{Inches(setup.TopMargin)}\" bottom=\"{Inches(setup.BottomMargin)}\" header=\"{Inches(setup.HeaderMargin)}\" footer=\"{Inches(setup.FooterMargin)}\"/>");
            PageSetup(sb, book, setup);
            HeaderFooter(sb, book, setup.HeaderFooter);
        }
        Breaks(sb, book, "rowBreaks", sheet.RowBreaks, SheetPagination.MaxRow, SheetPagination.MaxColumn);
        Breaks(sb, book, "colBreaks", sheet.ColumnBreaks, SheetPagination.MaxColumn, SheetPagination.MaxRow);
        return sb.ToString();
    }

    private static string Flag(string name, bool on) => on ? $" {name}=\"1\"" : "";

    private static string Inches(double points) => (double.IsFinite(points) ? Math.Clamp(points / 72, 0, 49) : 0.75).ToString("0.####", CultureInfo.InvariantCulture);

    private static void PageSetup(StringBuilder sb, Workbook book, SheetPageSetup setup)
    {
        var paper = Paper.Code(setup.PaperWidth, setup.PaperHeight);
        if (paper == 0)
            book.LeaveOut(SpreadsheetConverter.PrintPart); // Excel has no paper of another size without a printer's word for it
        sb.Append("<pageSetup");
        if (paper > 0)
            sb.Append(CultureInfo.InvariantCulture, $" paperSize=\"{paper}\"");
        if (setup.Scale != 100)
            sb.Append(CultureInfo.InvariantCulture, $" scale=\"{Math.Clamp(setup.Scale, 10, 400)}\"");
        if (setup.FirstPageNumber is { } first)
            sb.Append(CultureInfo.InvariantCulture, $" firstPageNumber=\"{Math.Clamp(first, 0, 32_767)}\"");
        if (setup.FitWidth != 1)
            sb.Append(CultureInfo.InvariantCulture, $" fitToWidth=\"{Math.Clamp(setup.FitWidth, 0, 32_767)}\"");
        if (setup.FitHeight != 1)
            sb.Append(CultureInfo.InvariantCulture, $" fitToHeight=\"{Math.Clamp(setup.FitHeight, 0, 32_767)}\"");
        if (setup.OverThenDown)
            sb.Append(" pageOrder=\"overThenDown\"");
        sb.Append(setup.Landscape ? " orientation=\"landscape\"" : " orientation=\"portrait\"");
        if (setup.Comments != SheetCommentsPrint.None)
            sb.Append(setup.Comments == SheetCommentsPrint.AtEnd ? " cellComments=\"atEnd\"" : " cellComments=\"asDisplayed\"");
        if (setup.FirstPageNumber is not null)
            sb.Append(" useFirstPageNumber=\"1\"");
        sb.Append("/>");
    }

    private static void HeaderFooter(StringBuilder sb, Workbook book, SheetHeaderFooter texts)
    {
        if (texts.IsEmpty)
            return;
        sb.Append(CultureInfo.InvariantCulture, $"<headerFooter{Flag("differentOddEven", texts.DifferentOddEven)}{Flag("differentFirst", texts.DifferentFirst)}{(texts.ScaleWithDocument ? "" : " scaleWithDoc=\"0\"")}{(texts.AlignWithMargins ? "" : " alignWithMargins=\"0\"")}>");
        Text("oddHeader", texts.OddHeader, true);
        Text("oddFooter", texts.OddFooter, true);
        Text("evenHeader", texts.EvenHeader, texts.DifferentOddEven);
        Text("evenFooter", texts.EvenFooter, texts.DifferentOddEven);
        Text("firstHeader", texts.FirstHeader, texts.DifferentFirst);
        Text("firstFooter", texts.FirstFooter, texts.DifferentFirst);
        sb.Append("</headerFooter>");

        void Text(string element, string? code, bool used)
        {
            if (used && !string.IsNullOrEmpty(code))
                sb.Append(CultureInfo.InvariantCulture, $"<{element}>{Escape(HeaderFooterText.Fit(book, code))}</{element}>");
        }
    }

    /// <param name="last">The last row or column a page can start at.</param>
    /// <param name="end">Where a break across the whole sheet ends.</param>
    private static void Breaks(StringBuilder sb, Workbook book, string element, IEnumerable<int> breaks, int last, int end)
    {
        var inside = breaks.Where(at => at > 0 && at <= last).ToList();
        if (inside.Count == 0)
            return;
        if (inside.Count > MaxBreaks)
            book.LeaveOut(SpreadsheetConverter.PrintPart);
        var count = Math.Min(inside.Count, MaxBreaks);
        sb.Append(CultureInfo.InvariantCulture, $"<{element} count=\"{count}\" manualBreakCount=\"{count}\">");
        foreach (var at in inside.Take(count))
            sb.Append(CultureInfo.InvariantCulture, $"<brk id=\"{at}\" max=\"{end}\" man=\"1\"/>");
        sb.Append(CultureInfo.InvariantCulture, $"</{element}>");
    }

    /// <summary>The built-in names of a sheet's print area and titles.</summary>
    /// <param name="name">The sheet's name in the file.</param>
    private static void PrintNames(StringBuilder sb, Workbook book, Worksheet sheet, int index, string name)
    {
        var prefix = SheetLinks.Quote(name) + "!";
        var areas = new StringBuilder();
        foreach (var area in sheet.PrintArea.Select(Inside).OfType<CellRange>())
        {
            var text = (areas.Length > 0 ? "," : "") + prefix + SheetLinks.Fixed(area);
            if (areas.Length + text.Length > MaxFormula)
            {
                book.LeaveOut(SpreadsheetConverter.PrintPart);
                break;
            }
            areas.Append(text);
        }
        Name("_xlnm.Print_Area", areas.ToString());
        var titles = new List<string>();
        if (sheet.TitleColumns is var (left, right) && left >= 0 && right >= left && left <= SheetPagination.MaxColumn)
            titles.Add($"{prefix}${ColumnName(left)}:${ColumnName(Math.Min(right, SheetPagination.MaxColumn))}");
        if (sheet.TitleRows is var (top, bottom) && top >= 0 && bottom >= top && top <= SheetPagination.MaxRow)
            titles.Add(string.Create(CultureInfo.InvariantCulture, $"{prefix}${top + 1}:${Math.Min(bottom, SheetPagination.MaxRow) + 1}"));
        Name("_xlnm.Print_Titles", string.Join(',', titles));

        void Name(string builtIn, string formula)
        {
            if (formula.Length > 0)
                sb.Append(CultureInfo.InvariantCulture, $"<definedName name=\"{builtIn}\" localSheetId=\"{index}\">{Escape(formula)}</definedName>");
        }
    }

    /// <summary>The part of a range on the sheet, or null for one that isn't.</summary>
    private static CellRange? Inside(CellRange range) =>
        range.Top < 0 || range.Left < 0 || range.Bottom < range.Top || range.Right < range.Left || range.Top > SheetPagination.MaxRow || range.Left > SheetPagination.MaxColumn ? null
            : range with { Bottom = Math.Min(range.Bottom, SheetPagination.MaxRow), Right = Math.Min(range.Right, SheetPagination.MaxColumn) };

    /// <summary>The VML drawing with a sheet's header and footer pictures, and the files it shows; null for a sheet without any.</summary>
    /// <param name="cluster">The first thousand of shape ids that is free; becomes the next drawing's.</param>
    private static (string Xml, List<string> Files)? HeaderPictures(Workbook book, Worksheet sheet, CellPictureFiles pictures, ref int cluster)
    {
        var files = new List<string>();
        var shapes = new StringBuilder();
        foreach (var section in SheetHeaderFooter.PictureSections)
        {
            if (!sheet.PageSetup.HeaderFooter.Pictures.TryGetValue(section, out var picture))
                continue;
            if (pictures.Name(picture.Data) is not { } file)
            {
                book.LeaveOut(SpreadsheetConverter.PrintPart);
                continue;
            }
            files.Add(file);
            static double Side(double points) => points is > 0 and < 10_000 ? points : 72;
            shapes.Append(CultureInfo.InvariantCulture, $"<v:shape id=\"{section}\" o:spid=\"_x0000_s{cluster * 1024 + files.Count}\" type=\"#_x0000_t75\" style=\"position:absolute;margin-left:0;margin-top:0;width:{Side(picture.Width):0.##}pt;height:{Side(picture.Height):0.##}pt;z-index:{files.Count}\"><v:imagedata o:relid=\"rId{files.Count}\" o:title=\"{section}\"/><o:lock v:ext=\"edit\" rotation=\"t\"/></v:shape>");
        }
        if (files.Count == 0)
            return null;
        var xml = "<xml xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:x=\"urn:schemas-microsoft-com:office:excel\">" +
            string.Create(CultureInfo.InvariantCulture, $"<o:shapelayout v:ext=\"edit\"><o:idmap v:ext=\"edit\" data=\"{cluster}\"/></o:shapelayout>") +
            "<v:shapetype id=\"_x0000_t75\" coordsize=\"21600,21600\" o:spt=\"75\" o:preferrelative=\"t\" path=\"m,l,21600r21600,l21600,xe\" filled=\"f\" stroked=\"f\"><v:stroke joinstyle=\"miter\"/><v:path o:extrusionok=\"f\" gradientshapeok=\"t\" o:connecttype=\"rect\"/><o:lock v:ext=\"edit\" aspectratio=\"t\"/></v:shapetype>" +
            shapes + "</xml>";
        cluster++;
        return (xml, files);
    }
}
