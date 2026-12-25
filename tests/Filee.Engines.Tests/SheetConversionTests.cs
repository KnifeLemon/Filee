// Spreadsheet → spreadsheet: what a workbook keeps on its way through the model besides values and looks. Workbooks are
// built in code, written by XlsxWriter, XlsWriter and OdsWriter and read back by Filee's readers; XLSX files are also
// checked by the Open XML SDK.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;

using XlsbRecords = Filee.Engines.Tests.RecordWriter;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Writes <paramref name="book"/> in <paramref name="format"/>; an XLSX must be one the Open XML SDK finds nothing wrong with.</summary>
    private string Save(Workbook book, string format)
    {
        var path = Path.Combine(fx.NewFolder(), "book." + format);
        switch (format)
        {
            case "xlsx":
                XlsxWriter.Write(book, path);
                using (var document = SpreadsheetDocument.Open(path, false))
                {
                    Assert.Empty(new OpenXmlValidator(FileFormatVersions.Microsoft365).Validate(document, Cancel)
                        .Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}"));
                }
                break;
            case "xls":
                Assert.False(XlsWriter.Write(book, path, cancellationToken: Cancel));
                break;
            default:
                OdsWriter.Write(book, path);
                break;
        }
        return path;
    }

    private static Workbook Read(string path) => Path.GetExtension(path) switch
    {
        ".xlsx" => XlsxReader.Read(path),
        ".xls" => XlsReader.Read(path, Cancel),
        _ => OdsReader.Read(path),
    };

    private static double[] Points(Workbook book, int columns)
    {
        using var fonts = new SheetFonts();
        return SheetPagination.Widths(book.Sheets[0], columns, fonts.Pixels(book.DefaultFontName, book.DefaultFontSize));
    }

    // ───────────────────────── Widths ─────────────────────────

    [Theory]
    [InlineData("Calibri", 11, "xlsx")]
    [InlineData("Calibri", 11, "xls")]
    [InlineData("Arial", 20, "xlsx")]
    [InlineData("Arial", 20, "xls")]
    public void An_ods_columns_length_is_the_same_length_in_excels_digits(string font, double size, string format)
    {
        var book = new Workbook { DefaultFontName = font, DefaultFontSize = size };
        var sheet = new Worksheet("Widths") { WidthsInPoints = true, DefaultColumnWidth = 63 / OdsReader.PointsPerCharacter };
        sheet.Set(0, 0, new SheetCell("a", CellStyle.Default));
        sheet.ColumnWidths[0] = 150 / OdsReader.PointsPerCharacter;
        sheet.ColumnWidths[1] = 30 / OdsReader.PointsPerCharacter;
        book.Sheets.Add(sheet);

        var back = Read(Save(book, format));

        Assert.Equal((font, size), (back.DefaultFontName, back.DefaultFontSize));
        Assert.Equal([150, 30, 63], Points(back, 3));
    }

    [Theory]
    [InlineData("Calibri", 11)]
    [InlineData("Arial", 20)]
    public void Excels_digits_are_the_same_length_in_an_ods(string font, double size)
    {
        var book = new Workbook { DefaultFontName = font, DefaultFontSize = size };
        var sheet = new Worksheet("Widths");
        sheet.Set(0, 0, new SheetCell("a", CellStyle.Default));
        sheet.Set(0, 2, new SheetCell("c", CellStyle.Default));
        sheet.ColumnWidths[0] = 20.7109375;
        sheet.ColumnWidths[1] = 3;
        book.Sheets.Add(sheet);

        var back = Read(Save(book, "ods"));

        Assert.Equal((font, size), (back.DefaultFontName, back.DefaultFontSize));
        Assert.Equal(Points(book, 4), Points(back, 4), (a, b) => Math.Abs(a - b) < 0.01);
    }

    // ───────────────────────── Links ─────────────────────────

    /// <summary>Every kind of link, on cells of a sheet whose name needs quotes, and one that isn't allowed.</summary>
    private static Workbook LinkedBook()
    {
        var book = new Workbook();
        var sheet = new Worksheet("Start");
        var other = new Worksheet("Bob's 50% sheet");
        other.Set(4, 2, new SheetCell("here", CellStyle.Default));
        book.Sheets.Add(sheet);
        book.Sheets.Add(other);
        book.Names["Goal"] = "'Bob''s 50% sheet'!$C$5";
        var addresses = new (string? Address, string? Location, string? Tooltip)[]
        {
            ("https://filee.sh/docs?a=1&b=2#links", null, "The \"docs\" & more"),
            ("mailto:info@example.com?subject=Hello%20there", null, null),
            (@"C:\Reports\Year 1\보고서 5%.xlsx", null, null),
            (@"\\server\share\plan.docx", null, null),
            (@"..\other folder\notes.txt", null, null),
            ("budget.xlsx", "Sheet2!B3", null),
            (null, "'Bob''s 50% sheet'!C5:D6", "Inside"),
            (null, "Goal", null),
            (null, "B2", null),
        };
        for (var i = 0; i < addresses.Length; i++)
        {
            sheet.Set(i, 0, new SheetCell("Link " + i, CellStyle.Default));
            SheetLinks.Add(book, sheet, new CellRange(i, 0, i, 0), addresses[i].Address, addresses[i].Location, addresses[i].Tooltip);
        }
        sheet.Set(1, 3, new SheetCell("a", CellStyle.Default));
        sheet.Set(2, 3, new SheetCell("b", CellStyle.Default));
        sheet.Set(3, 3, new SheetCell("12.50", CellStyle.Default, IsNumber: true) { Value = 12.5, NumberFormat = "0.00" });
        SheetLinks.Add(book, sheet, new CellRange(1, 3, 3, 4), "http://example.com/range", null, null);
        return book;
    }

    private static Workbook ReadWhole(string path) => SpreadsheetConverter.Read(path, Path.GetExtension(path)[1..], Cancel, whole: true);

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Links_go_where_they_went(string format)
    {
        var book = LinkedBook();
        var path = Save(book, format);
        Assert.Empty(book.LeftOut);

        var back = ReadWhole(path);

        Assert.Empty(back.LeftOut);
        var links = back.Sheets[0].Links;
        SheetLink At(int row, int column = 0) => links.First(l => l.Range.Contains(row, column));
        Assert.Equal(("https://filee.sh/docs?a=1&b=2", "links", "The \"docs\" & more"), (At(0).Address, At(0).Location, At(0).Tooltip));
        Assert.Equal("mailto:info@example.com?subject=Hello%20there", At(1).Address);
        Assert.Equal("file:///C:/Reports/Year%201/보고서%205%25.xlsx", Uri.UnescapeDataString(At(2).Address!).Replace("%", "%25").Replace(" ", "%20"));
        Assert.Equal("file://server/share/plan.docx", At(3).Address);
        Assert.Equal("../other%20folder/notes.txt", At(4).Address);
        Assert.Equal(("budget.xlsx", "Sheet2!B3"), (At(5).Address, At(5).Location));
        Assert.Equal("Inside", At(6).Tooltip);
        var names = SheetLinks.Names(back.Sheets, back.Sheets.Select(s => s.Name));
        (string, CellRange)? Place(int row) => SheetLinks.Place(back, back.Sheets[0], At(row).Location!, names);
        Assert.Equal(("Bob's 50% sheet", new CellRange(4, 2, 5, 3)), Place(6));
        Assert.Equal(("Bob's 50% sheet", new CellRange(4, 2, 4, 2)), Place(7));
        Assert.Equal(("Start", new CellRange(1, 1, 1, 1)), Place(8));
        foreach (var row in new[] { 1, 2, 3 })
            Assert.Equal("http://example.com/range", At(row, 3).Address);
        Assert.Equal((12.5, "0.00", true), (back.Sheets[0].Get(3, 3)!.Value, back.Sheets[0].Get(3, 3)!.NumberFormat, back.Sheets[0].Get(3, 3)!.IsNumber));

        Assert.Empty(Read(path).Sheets[0].Links); // what shows a workbook reads none
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("vbscript:x")]
    [InlineData("data:text/html,x")]
    [InlineData("ms-word:ofe|u|http://example.com/a.docx")]
    [InlineData("ftp://example.com/a")]
    [InlineData("java\tscript:alert(1)")]
    [InlineData("//server/share")]
    [InlineData("file:")]
    [InlineData("http://exa mple:port")]
    [InlineData("a:b")]
    public void Addresses_links_may_not_have_are_left_out_and_counted(string address)
    {
        var book = new Workbook();
        var sheet = new Worksheet("S");
        SheetLinks.Add(book, sheet, new CellRange(0, 0, 0, 0), address, null, null);
        Assert.Empty(sheet.Links);
        Assert.Equal(1, book.LeftOut["links"]);
    }

    [Fact]
    public void Links_to_sheets_that_are_not_written_are_counted()
    {
        foreach (var format in new[] { "xlsx", "xls", "ods" })
        {
            var book = new Workbook();
            var sheet = new Worksheet("S");
            sheet.Set(0, 0, new SheetCell("a", CellStyle.Default));
            SheetLinks.Add(book, sheet, new CellRange(0, 0, 0, 0), null, "Gone!A1", null);
            book.Sheets.Add(sheet);
            Assert.Empty(ReadWhole(Save(book, format)).Sheets[0].Links);
            Assert.Equal(1, book.LeftOut["links"]);
        }
    }

    [Theory]
    [InlineData("HYPERLINK(\"http://a.b/c\",\"Text, with (this)\")", "http://a.b/c")]
    [InlineData("hyperlink(\"#Sheet1!A1\")", "#Sheet1!A1")]
    [InlineData("HYPERLINK(\"http://a.b\",A1)", "http://a.b")]
    [InlineData("HYPERLINK(\"http://a.b/\"&A1,\"x\")", null)]
    [InlineData("HYPERLINK(A1)", null)]
    [InlineData("HYPERLINK(\"http://a.b\")&\"x\"", null)]
    public void A_hyperlink_formula_with_a_written_address_is_a_link(string formula, string? address) =>
        Assert.Equal(address, SheetLinks.OfFormula(formula));

    [Fact]
    public void Damaged_hlink_records_are_no_links()
    {
        var data = XlsLinks.Write(new CellRange(0, 0, 0, 0), "file:///C:/보고서.xlsx", "Sheet1!A1")!;
        Assert.Equal(("file:///C:/보고서.xlsx", "Sheet1!A1"), (SheetLinks.Safe(XlsLinks.Read(data)!.Value.Address!), XlsLinks.Read(data)!.Value.Location));
        for (var length = 0; length < data.Length; length++)
            XlsLinks.Read(data.AsSpan(0, length));
        var random = new Random(53);
        for (var i = 0; i < 5000; i++)
        {
            var copy = (byte[])data.Clone();
            for (var n = 0; n < 3; n++)
                copy[random.Next(24, copy.Length)] = (byte)random.Next(256);
            XlsLinks.Read(copy);
        }
    }

    // ───────────────────────── Hidden sheets, rows and columns ─────────────────────────

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Hidden_sheets_rows_and_columns_stay_hidden(string format)
    {
        var book = new Workbook();
        foreach (var (name, visibility) in new[] { ("Lists", SheetVisibility.Hidden), ("Data", SheetVisibility.Visible), ("Secret", SheetVisibility.VeryHidden), ("More", SheetVisibility.Visible) })
        {
            var sheet = new Worksheet(name) { Visibility = visibility };
            for (var i = 0; i < 4; i++)
                sheet.Set(i, i, new SheetCell(name + i, CellStyle.Default));
            sheet.HiddenRows.Add(1);
            sheet.RowHeights[1] = 30;
            sheet.HiddenColumns.Add(2);
            sheet.ColumnWidths[2] = 20;
            book.Sheets.Add(sheet);
        }

        var path = Save(book, format);
        var back = ReadWhole(path);

        Assert.Equal([("Lists", SheetVisibility.Hidden), ("Data", SheetVisibility.Visible),
            ("Secret", format == "ods" ? SheetVisibility.Hidden : SheetVisibility.VeryHidden), ("More", SheetVisibility.Visible)],
            back.Sheets.Select(s => (s.Name, s.Visibility)));
        Assert.All(back.Sheets, s =>
        {
            Assert.Equal((s.Name + "1", s.Name + "2"), (s.Get(1, 1)!.Text, s.Get(2, 2)!.Text));
            Assert.Equal([1], s.HiddenRows);
            Assert.Equal([2], s.HiddenColumns);
            // The sizes they have when they are shown again.
            Assert.Equal(30, s.RowHeights[1]);
            Assert.Equal(105, SheetPagination.WidthPoints(s, s.ColumnWidths[2], 7), 0.1);
        });
        // What shows a workbook has the visible sheets only, as ever.
        Assert.Equal(["Data", "More"], Read(path).Sheets.Select(s => s.Name));
        // The first sheet that shows is the open one.
        using var zip = format == "xls" ? null : ZipFile.OpenRead(path);
        if (format == "xlsx")
            Assert.Contains("activeTab=\"1\"", Part(zip!, "xl/workbook.xml"));
        if (format == "ods")
            Assert.Contains("config:name=\"ActiveTable\" config:type=\"string\">Data<", Part(zip!, "settings.xml"));
    }

    private static string Part(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void A_workbook_of_hidden_sheets_shows_the_first(string format)
    {
        // What is left of a workbook whose only visible sheet is a chart sheet.
        var book = new Workbook { Sheets = { new Worksheet("A") { Visibility = SheetVisibility.VeryHidden }, new Worksheet("B") { Visibility = SheetVisibility.Hidden } } };
        Assert.Equal([SheetVisibility.Visible, SheetVisibility.Hidden], ReadWhole(Save(book, format)).Sheets.Select(s => s.Visibility));
    }

    [Fact]
    public void Xlsb_keeps_hidden_sheets_and_links()
    {
        var xlsb = new XlsbBuilder();
        var sheet = xlsb.Sheet("Shown");
        xlsb.Sheet("Hidden", state: 1);
        xlsb.Sheet("Very", state: 2);
        sheet.Relationships.Add(("rId9", "hyperlink", "https://filee.sh/a#b"));
        static byte[] Link(int row, string? id, string place, string tip) => XlsbRecords.Encode(494,
            [.. XlsbBuilder.U32((uint)row), .. XlsbBuilder.U32((uint)row), .. XlsbBuilder.U32(0), .. XlsbBuilder.U32(1),
                .. id is null ? XlsbBuilder.NullString() : XlsbBuilder.WideString(id), .. XlsbBuilder.WideString(place), .. XlsbBuilder.WideString(tip), .. XlsbBuilder.WideString("")]);
        sheet.ExtraRecords.Add(Link(0, null, "Hidden!B2", "Tip"));
        sheet.ExtraRecords.Add(Link(1, "rId77", "", ""));
        var path = xlsb.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb"));

        var book = ReadWhole(path);

        Assert.Equal([SheetVisibility.Visible, SheetVisibility.Hidden, SheetVisibility.VeryHidden], book.Sheets.Select(s => s.Visibility));
        Assert.Equal(new SheetLink(new CellRange(0, 0, 0, 1), null, "Hidden!B2") { Tooltip = "Tip" }, Assert.Single(book.Sheets[0].Links));
        Assert.Equal(1, book.LeftOut["links"]); // a relationship that isn't there
        Assert.Equal(["Shown"], XlsbReader.Read(path).Sheets.Select(s => s.Name));
    }

    // ───────────────────────── Rich text ─────────────────────────

    /// <summary>A cell's text by its looks: bold, italic, underlined, struck through, size, colour, font, raised or lowered.</summary>
    private static List<(string, bool, bool, bool, bool, double, string?, string, int)> Looks(Workbook book, SheetCell cell)
    {
        var pieces = CellRuns.Of(cell) ?? [(0, cell.Style)];
        return [.. pieces.Select((piece, i) => (cell.Text[piece.Start..(i + 1 < pieces.Count ? pieces[i + 1].Start : cell.Text.Length)], piece.Font.Bold, piece.Font.Italic, piece.Font.Underline,
            piece.Font.Strike, piece.Font.FontSize ?? book.DefaultFontSize, piece.Font.Color, piece.Font.FontName ?? book.DefaultFontName, piece.Font.Script))];
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Rich_text_keeps_its_fonts(string format)
    {
        var book = new Workbook();
        var sheet = new Worksheet("S");
        book.Sheets.Add(sheet);
        var red = new CellStyle { Color = "#C00000", Bold = true, FontSize = 14 };
        CellRun[] runs =
        [
            new("Plain "), new("bold  ") { Bold = true }, new("  red\nnext line ") { Color = "#FF0000", Italic = true }, new("x"), new("2") { Script = 1 }, new("0") { Script = -1 },
            new("\tstruck") { Strike = true, Underline = true }, new(" not bold") { Bold = false, FontSize = 8, FontName = "Arial" }, new(" 한글 & <b> 😀") { Color = "#00B050" },
        ];
        var text = string.Concat(runs.Select(run => run.Text));
        sheet.Set(0, 0, new SheetCell(text, CellStyle.Default) { Runs = runs });
        sheet.Set(1, 0, new SheetCell(text, red) { Runs = runs });
        sheet.Set(2, 0, new SheetCell(text, CellStyle.Default));
        sheet.Set(3, 0, new SheetCell(text, CellStyle.Default) { Runs = [new("another text")] });
        sheet.Set(4, 0, new SheetCell("linked words", CellStyle.Default) { Runs = [new("linked"), new(" words") { Bold = true }] });
        SheetLinks.Add(book, sheet, new CellRange(4, 0, 4, 0), "https://filee.sh", null, null);

        var path = Save(book, format);
        var back = ReadWhole(path);

        for (var row = 0; row < 5; row++)
        {
            var cell = back.Sheets[0].Get(row, 0)!;
            Assert.Equal(sheet.Get(row, 0)!.Text, cell.Text);
            Assert.Equal(Looks(book, sheet.Get(row, 0)!), Looks(back, cell));
        }
        Assert.Null(CellRuns.Of(back.Sheets[0].Get(2, 0)!));
        Assert.Equal("https://filee.sh", Assert.Single(back.Sheets[0].Links).Address);
        // XLSX rich text was always read; the others give it to spreadsheets only.
        if (format != "xlsx")
            Assert.Null(Read(path).Sheets[0].Get(0, 0)!.Runs);
    }

    [Fact]
    public void Xls_rich_text_goes_on_in_the_next_record()
    {
        // Many strings, so that the ends of the 8,224-byte records fall into headers, characters and runs alike.
        var book = new Workbook();
        var sheet = new Worksheet("S");
        book.Sheets.Add(sheet);
        for (var row = 0; row < 3000; row++)
        {
            CellRun[] runs = [.. Enumerable.Range(0, 1 + row % 13).Select(i => new CellRun((row % 3 == 0 ? "가" : "a") + row.ToString(CultureInfo.InvariantCulture)) { Bold = i % 2 == 0, Italic = i % 3 == 0 })];
            sheet.Set(row, 0, new SheetCell(string.Concat(runs.Select(run => run.Text)), CellStyle.Default) { Runs = runs });
        }

        var back = ReadWhole(Save(book, "xls"));

        for (var row = 0; row < 3000; row++)
            Assert.Equal(Looks(book, sheet.Get(row, 0)!), Looks(back, back.Sheets[0].Get(row, 0)!));
    }

    // ───────────────────────── Notes ─────────────────────────

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Notes_keep_their_text_author_and_place(string format)
    {
        var book = new Workbook();
        var (first, plain, second) = (new Worksheet("One"), new Worksheet("Two"), new Worksheet("Three"));
        book.Sheets.AddRange([first, plain, second]);
        first.Set(0, 0, new SheetCell("a", CellStyle.Default));
        first.Merges.Add(new CellRange(10, 0, 11, 1));
        first.Set(10, 0, new SheetCell("merged", CellStyle.Default));
        CellRun[] runs = [new("Kim:") { Bold = true, FontName = "Tahoma", FontSize = 9 }, new("\ncheck <this> & 한글") { FontName = "Tahoma", FontSize = 9 }];
        first.Comments.Add(new SheetComment(0, 0, string.Concat(runs.Select(r => r.Text))) { Runs = runs, Author = "Kim" });
        first.Comments.Add(new SheetComment(4, 3, "On an empty cell") { Shown = true });
        first.Comments.Add(new SheetComment(11, 1, "In a merged one") { Author = new string('n', 80) });
        first.Comments.Add(new SheetComment(20, 0, "Why?") { Threaded = true, Author = "Ann", Replies = [("Bob", "Because."), (null, "Fine")] });
        first.Comments.Add(new SheetComment(65_535, 255, new string('가', 20_000)) { Author = "End" });
        for (var i = 0; i < 2500; i++) // more shapes than a thousand of ids holds
            second.Comments.Add(new SheetComment(i, i % 3, "Note " + i.ToString(CultureInfo.InvariantCulture)));

        var path = Save(book, format);
        var back = ReadWhole(path);

        Assert.Empty(book.LeftOut);
        Assert.Equal([5, 0, 2500], back.Sheets.Select(s => s.Comments.Count));
        var notes = back.Sheets[0].Comments.ToDictionary(n => (n.Row, n.Column));
        Assert.Equal(("Kim:\ncheck <this> & 한글", "Kim", false), (notes[(0, 0)].Text, notes[(0, 0)].Author, notes[(0, 0)].Shown));
        if (format != "ods")
            Assert.Equal([("Kim:", true), ("\ncheck <this> & 한글", false)], notes[(0, 0)].Runs!.Select(r => (r.Text, r.Bold == true)));
        Assert.Equal(("On an empty cell", true), (notes[(4, 3)].Text, notes[(4, 3)].Shown));
        Assert.Equal(new string('n', format == "xls" ? 54 : 80), notes[(11, 1)].Author);
        Assert.Equal("Ann:\nWhy?\nBob:\nBecause.\nFine", notes[(20, 0)].Text);
        Assert.Equal(new string('가', 20_000), notes[(65_535, 255)].Text);
        Assert.All(back.Sheets[2].Comments, (note, i) => Assert.Equal((i, i % 3, "Note " + i.ToString(CultureInfo.InvariantCulture)), (note.Row, note.Column, note.Text)));
        if (format == "xls")
            Assert.Empty(Read(path).Sheets[0].Comments); // as ever: the printer has no notes of XLS
        else
            Assert.Equal((3, 4), (notes[(4, 3)].Column, notes[(4, 3)].Row));
        if (format != "ods")
        {
            // Excel's own place for a note: beside its cell, 108 points wide.
            var box = notes[(4, 3)].Box!;
            Assert.Equal((3, 4), (box.Row, box.Column));
            Assert.InRange(box.To!.Value.Column, 5, 7);
            Assert.InRange(box.To!.Value.Row, 6, 8);
        }
    }

    [Fact]
    public void Xls_leaves_out_notes_past_its_sheet_and_counts_them()
    {
        var book = new Workbook { Sheets = { new Worksheet("S") { Comments = { new SheetComment(65_536, 0, "a"), new SheetComment(0, 256, "b"), new SheetComment(1, 1, "c"), new SheetComment(1, 1, "twice") } } } };
        Assert.Equal("c", Assert.Single(ReadWhole(Save(book, "xls")).Sheets[0].Comments).Text);
        Assert.Equal(3, book.LeftOut["comments"]);
    }

    [Fact]
    public void Damaged_xls_notes_do_not_stop_the_reader()
    {
        var book = new Workbook { Sheets = { new Worksheet("S") { Comments = { new SheetComment(1, 1, "Some text") { Author = "Kim" }, new SheetComment(2, 1, "More") } } } };
        SheetLinks.Add(book, book.Sheets[0], new CellRange(0, 0, 0, 0), "https://filee.sh", "x", "tip");
        CellRun[] runs = [new("rich "), new("text") { Bold = true }];
        book.Sheets[0].Set(0, 0, new SheetCell("rich text", CellStyle.Default) { Runs = runs });
        var stream = XlsWriter.Build(book, template: false, out _, Cancel);
        var random = new Random(5353);
        for (var i = 0; i < 1500; i++)
        {
            var copy = (byte[])stream.Clone();
            for (var n = 0; n < 4; n++)
                copy[random.Next(copy.Length)] = (byte)random.Next(256);
            var path = Path.Combine(_damaged ??= fx.NewFolder(), "damaged.xls");
            var file = new CompoundFileWriter();
            file.Add("Workbook", copy);
            using (var output = File.Create(path))
                file.Write(output);
            try
            {
                XlsReader.Read(path, whole: true, Cancel);
            }
            catch (Exception exception) when (exception is InvalidDataException or Core.Conversion.ConversionRefusedException)
            {
                // Told as a damaged file.
            }
        }
    }

    private string? _damaged;

    // ───────────────────────── Formulas ─────────────────────────

    /// <summary>A formula of B2 on the sheet "Sum" as it is written for one format, or null when it stays a value.</summary>
    private static string? Formula(string text, bool ods, Action<Workbook>? change = null, SheetFormula? formula = null)
    {
        var book = new Workbook { Sheets = { new Worksheet("Sum"), new Worksheet("It's data") } };
        book.Names["Rate"] = "'It''s data'!$C$1";
        book.Names["Moving"] = "'It''s data'!C1";
        book.Names["Gone"] = "Other!$C$1";
        book.Names["Two"] = "Sum!$A$1,Sum!$A$3";
        change?.Invoke(book);
        var sheet = book.Sheets[0];
        SheetFormulas.Add(book, sheet, 1, 1, formula ?? new SheetFormula(text, 1, 1), CellStyle.Default);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Sum"] = "Sum", ["It's data"] = "It's data" };
        var written = new SheetFormulas(book, sheet, names, ods).Of(1, 1, new SheetCell("1", CellStyle.Default, IsNumber: true) { Value = 1 });
        Assert.Equal(written is null ? 1 : 0, book.LeftOut.GetValueOrDefault("formulas"));
        return written?.Text;
    }

    [Theory]
    [InlineData("SUM(A1:A3)", "SUM(A1:A3)", "SUM([.A1:.A3])")]
    [InlineData(" sum( $A$1 : A3 , 2 ) ", null, null)] // spaces in a reference
    [InlineData("sum($A$1,\nA3) * 2%", "SUM($A$1,A3)*2%", "SUM([.$A$1];[.A3])*2%")]
    [InlineData("-2^2+(1-3)/.5", "-2^2+(1-3)/0.5", "-2^2+(1-3)/0.5")]
    [InlineData("IF(A1>=1.5E3,\"a\"\"b;,\"&A2,TRUE)", "IF(A1>=1500,\"a\"\"b;,\"&A2,TRUE)", "IF([.A1]>=1500;\"a\"\"b;,\"&[.A2];TRUE())")]
    [InlineData("'It''s data'!A1:B2", "'It''s data'!A1:B2", "[$'It''s data'.A1:.B2]")]
    [InlineData("SUM(sum!A:$B)", "SUM(Sum!A:$B)", "SUM([$'Sum'.A$1:.$B$1048576])")]
    [InlineData("SUM(1:3)", "SUM(1:3)", null)]
    [InlineData("A1*Rate", "A1*'It''s data'!$C$1", "[.A1]*[$'It''s data'.$C$1]")]
    [InlineData("SUM({1,2;3,-4})", "SUM({1,2;3,-4})", "SUM({1;2|3;-4})")]
    [InlineData("SUM({1,2;3})", null, null)]
    [InlineData("SUM({TRUE,\"x\"})", "SUM({TRUE,\"x\"})", null)]
    [InlineData("IF(A1,,2)", "IF(A1,,2)", null)]
    [InlineData("IFERROR(A1,#N/A)", "IFERROR(A1,#N/A)", null)]
    [InlineData("VLOOKUP(A1,A1:B3,2,FALSE)", "VLOOKUP(A1,A1:B3,2,FALSE)", "VLOOKUP([.A1];[.A1:.B3];2;FALSE())")]
    [InlineData("INDEX(A1:A9,2)", "INDEX(A1:A9,2)", "INDEX([.A1:.A9];2)")]
    [InlineData("INDEX(A1:C1,2)", "INDEX(A1:C1,2)", null)]
    [InlineData("SUBTOTAL(109,A1:A3)", "SUBTOTAL(109,A1:A3)", "SUBTOTAL(109;[.A1:.A3])")]
    [InlineData("SUBTOTAL(9,A1:A3)", null, null)]
    [InlineData("DATE(2026,A1,1)", "DATE(2026,A1,1)", "DATE(2026;[.A1];1)")]
    [InlineData("DATE(YEAR(A1)+1,1,1)", "DATE(YEAR(A1)+1,1,1)", "DATE(YEAR([.A1])+1;1;1)")]
    [InlineData("DATE(A1,1,1)", "DATE(A1,1,1)", null)] // the year 20 is another one in Calc
    [InlineData("TEXT(A1,\"0.0\")", "TEXT(A1,\"0.0\")", null)]
    [InlineData("COUNTIF(A1:A3,\"a*\")", "COUNTIF(A1:A3,\"a*\")", "COUNTIF([.A1:.A3];\"a*\")")]
    [InlineData("SUMIFS(A1:A3,B4:B6,1)", "SUMIFS(A1:A3,B4:B6,1)", "SUMIFS([.A1:.A3];[.B4:.B6];1)")]
    [InlineData("COUNTIF({1,2},1)", null, null)] // Excel takes a range only
    [InlineData("SUMIFS(A1:A3,B4:B6)", null, null)]
    [InlineData("SUM()", null, null)]
    [InlineData("WEBSERVICE(\"https://filee.sh\")", null, null)]
    [InlineData("CALL(\"a\",\"b\",\"c\")", null, null)]
    [InlineData("REGISTER(\"a\")", null, null)]
    [InlineData("SUM(CALL(\"a\"))", null, null)]
    [InlineData("INDIRECT(\"A1\")", null, null)]
    [InlineData("_xlfn.SINGLE(A1)", null, null)]
    [InlineData("cmd|'/c calc'!A0", null, null)]
    [InlineData("DDE(\"a\",\"b\",\"c\")", null, null)]
    [InlineData("[1]Sheet1!A1", null, null)]
    [InlineData("'[other.xlsx]Sheet1'!A1", null, null)]
    [InlineData("'C:\\[other.xlsx]Sheet1'!A1", null, null)]
    [InlineData("SUM(Sum:Data!A1)", null, null)]
    [InlineData("Table1[Amount]", null, null)]
    [InlineData("SUM(@A1)", null, null)]
    [InlineData("A1#", null, null)]
    [InlineData("SUM((A1,A3))", null, null)]
    [InlineData("SUM(A1:A3 A2:B2)", null, null)]
    [InlineData("Nobody!A1", null, null)]
    [InlineData("Gone", null, null)]
    [InlineData("Moving", null, null)]
    [InlineData("Two", null, null)]
    [InlineData("Unknown", null, null)]
    [InlineData("#REF!+1", null, null)]
    [InlineData("A1+", null, null)]
    [InlineData("SUM(A1", null, null)]
    [InlineData("A1)", null, null)]
    [InlineData("\"open", null, null)]
    [InlineData("{1,2", null, null)]
    [InlineData("'open", null, null)]
    [InlineData("A1048577", null, null)]
    [InlineData("XFE1", null, null)]
    [InlineData("A0", null, null)]
    [InlineData("=1", null, null)]
    [InlineData("", null, null)]
    public void Formulas_are_written_only_when_every_part_is_known(string formula, string? excel, string? open)
    {
        Assert.Equal(excel, Formula(formula, ods: false));
        Assert.Equal(open, Formula(formula, ods: true));
    }

    [Fact]
    public void Formulas_nested_deep_or_long_stay_values()
    {
        Assert.NotNull(Formula(new string('(', 60) + "1" + new string(')', 60), ods: false));
        Assert.Null(Formula(new string('(', 5000) + "1" + new string(')', 3000), ods: false));
        Assert.Null(Formula(string.Concat(Enumerable.Repeat("ABS(", 2000)), ods: true));
        Assert.Null(Formula("SUM(" + string.Join(",", Enumerable.Repeat("1", 256)) + ")", ods: false));
        Assert.Null(Formula("\"" + new string('x', 256) + "\"", ods: false));
        Assert.Null(Formula("1" + string.Concat(Enumerable.Repeat("+1", 4096)), ods: false));
    }

    [Fact]
    public void Formulas_follow_the_rules_of_their_workbook()
    {
        // Text compared by other rules; circles, rounded numbers or dates from 1904.
        Assert.Null(Formula("A1=\"a\"", ods: false, book => book.ExcelTextRules = false));
        Assert.Null(Formula("MATCH(A1,A1:A3)", ods: false, book => book.ExcelTextRules = false));
        Assert.Equal("SUM(A1)", Formula("SUM(A1)", ods: false, book => book.ExcelTextRules = false));
        Assert.Null(Formula("SUM(A1)", ods: false, book => book.KeepsFormulas = false));
        Assert.Null(Formula("TEXT(A1,\"0\")", ods: false, book => book.OpenFormula = true));

        // Shared by cells: moved to this one, but not past the edge of the sheet it comes from.
        Assert.Equal("$A$1+C2+C$1", Formula("", ods: false, formula: new SheetFormula("$A$1+B1+B$1", 0, 0)));
        Assert.Null(Formula("", ods: false, formula: new SheetFormula("B1", 2, 0)));
        Assert.Equal("[.IW2]", Formula("", ods: true, formula: new SheetFormula("IV1", 0, 0)));
        Assert.Null(Formula("", ods: true, book => book.FormulaSheet = (65536, 256), new SheetFormula("IV1", 0, 0)));
    }

    /// <summary>A workbook with formulas of every kind of result, written by hand into an XLSX.</summary>
    private string FormulaBook()
    {
        var book = new Workbook { Sheets = { new Worksheet("Sum") } };
        book.Sheets[0].Set(0, 0, new SheetCell("=1+1", CellStyle.Default)); // a text
        var path = Path.Combine(fx.NewFolder(), "source.xlsx");
        XlsxWriter.Write(book, path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = zip.Entries.Single(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal));
        string xml;
        using (var reader = new StreamReader(entry.Open()))
            xml = reader.ReadToEnd();
        var name = entry.FullName;
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(xml.Replace("</sheetData>", """
            <row r="2"><c r="A2"><v>2</v></c><c r="B2"><f>A2*2</f><v>4</v></c><c r="C2" t="str"><f>"a &amp; "&amp;A2</f><v>a &amp; 2</v></c><c r="D2" t="b"><f>A2&gt;1</f><v>1</v></c><c r="E2" t="e"><f>A2/0</f><v>#DIV/0!</v></c><c r="F2" t="str"><f>IF(A2&gt;1,"")</f><v></v></c></row>
            <row r="3"><c r="A3"><v>3</v></c><c r="B3"><f t="shared" ref="B3:B4" si="0">A3*$A$2</f><v>6</v></c><c r="C3"><f>WEBSERVICE("https://filee.sh")</f><v>7</v></c></row>
            <row r="4"><c r="A4"><v>4</v></c><c r="B4"><f t="shared" si="0"/><v>8</v></c><c r="C4"><f t="shared" si="9"/><v>1</v></c></row>
            <row r="5"><c r="A5"><f t="array" ref="A5:A6">A2:A3*2</f><v>4</v></c><c r="B5"><f t="dataTable" ref="B5:B6" r1="A1"/><v>5</v></c></row>
            <row r="6"><c r="A6"><v>6</v></c><c r="B6" t="str"><f>HYPERLINK("https://filee.sh","Site")</f><v>Site</v></c></row>
            </sheetData>
            """, StringComparison.Ordinal));
        return path;
    }

    private static List<string> Written(Workbook book) => [.. book.Sheets[0].Formulas.OrderBy(f => f.Key)
        .Select(f => $"{XlsxWriter.ColumnName(f.Key.Column)}{f.Key.Row + 1}={f.Value.Text}{(f.Value.Array is { } array ? " " + array : "")}")];

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    public void Formulas_are_kept_with_their_values(string format)
    {
        var source = ReadWhole(FormulaBook());
        var path = Save(source, format);
        Assert.Equal(3, source.LeftOut["formulas"]); // the web, a group without a first cell, a data table

        var book = ReadWhole(path);
        Assert.Equal(["B2=A2*2", "C2=\"a & \"&A2", "D2=A2>1", "E2=A2/0", "F2=IF(A2>1,\"\")", "B3=A3*$A$2", "B4=A4*$A$2", "A5=A2:A3*2 " + new CellRange(4, 0, 5, 0)],
            Written(book).OrderBy(f => int.Parse(f[1..2], CultureInfo.InvariantCulture)));
        var sheet = book.Sheets[0];
        Assert.Equal(["4", "a & 2", "TRUE", "#DIV/0!", ""], Enumerable.Range(1, 5).Select(c => sheet.Get(1, c)?.Text ?? ""));
        Assert.Equal("7", sheet.Get(2, 2)!.Text);
        Assert.Equal("=1+1", sheet.Get(0, 0)!.Text);
        Assert.Equal("https://filee.sh", Assert.Single(sheet.Links).Address);
        Assert.Equal(sheet.Rows.Sum(r => r.Value.Count(c => c.Value.HasContent)), Read(path).Sheets[0].Rows.Sum(r => r.Value.Count(c => c.Value.HasContent)));
        Assert.Empty(Read(path).Sheets[0].Formulas);
    }

    [Fact]
    public void Xls_keeps_the_values_of_formulas_and_counts_them()
    {
        var source = ReadWhole(FormulaBook());
        var book = ReadWhole(Save(source, "xls"));

        Assert.Equal(2 + 8 + 1, source.LeftOut["formulas"]);
        Assert.Empty(book.Sheets[0].Formulas);
        Assert.Equal("a & 2", book.Sheets[0].Get(1, 2)!.Text);
    }

    [Theory]
    [InlineData("<calcPr iterate=\"1\"/>", false)]
    [InlineData("<calcPr fullPrecision=\"0\"/>", false)]
    [InlineData("<calcPr calcId=\"1\"/>", true)]
    public void Workbooks_that_calculate_by_other_rules_keep_values(string settings, bool kept)
    {
        var path = FormulaBook();
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var xml = Part(zip, "xl/workbook.xml");
            zip.GetEntry("xl/workbook.xml")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("xl/workbook.xml").Open());
            writer.Write(xml.Replace("</sheets>", "</sheets>" + settings, StringComparison.Ordinal));
        }
        Assert.Equal(kept, ReadWhole(path).Sheets[0].Formulas.Count > 0);
    }

    [Theory]
    [InlineData("of:=SUM([.A1:.A2])", "case-sensitive=\"false\" table:use-wildcards=\"true\" table:use-regular-expressions=\"false\"", "SUM(A1:A2)")]
    [InlineData("oooc:=[.A1]=[.A2]", "case-sensitive=\"false\" table:use-wildcards=\"true\" table:use-regular-expressions=\"false\"", "A1=A2")]
    [InlineData("of:=[.A1]=[.A2]", "case-sensitive=\"true\"", null)]
    [InlineData("of:=SUM({1;2|3;4})", "precision-as-shown=\"false\"", "SUM({1,2;3,4})")]
    [InlineData("of:=SUM([.A1])", "precision-as-shown=\"true\"", null)]
    [InlineData("=SUM(A1)", "null-year=\"1930\"", null)]
    [InlineData("msoxl:=SUM(A1)", "null-year=\"1930\"", null)]
    [InlineData("of:=['file:///C:/other.ods'#$Sheet1.A1]", "null-year=\"1930\"", null)]
    [InlineData("of:=DDE(\"soffice\";\"a\";\"b\")", "null-year=\"1930\"", null)]
    [InlineData("of:=SUM([.A1]~[.A2])", "null-year=\"1930\"", null)]
    [InlineData("of:=CEILING([.A1];2)", "null-year=\"1930\"", null)]
    public void Openformula_goes_into_xlsx(string formula, string settings, string? expected)
    {
        var book = new Workbook { Sheets = { new Worksheet("S") } };
        book.Sheets[0].Set(0, 0, new SheetCell("1", CellStyle.Default, IsNumber: true) { Value = 1 });
        SheetFormulas.Add(book, book.Sheets[0], 0, 1, new SheetFormula("PI()", 0, 1), CellStyle.Default);
        book.Sheets[0].Set(0, 1, new SheetCell("5", CellStyle.Default, IsNumber: true) { Value = 5 });
        var path = Save(book, "ods");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var xml = Part(zip, "content.xml");
            Assert.Contains("table:formula=\"of:=PI()\"", xml, StringComparison.Ordinal);
            zip.GetEntry("content.xml")!.Delete();
            var start = xml.IndexOf("<table:calculation-settings", StringComparison.Ordinal);
            var end = xml.IndexOf("/>", start, StringComparison.Ordinal);
            using var writer = new StreamWriter(zip.CreateEntry("content.xml").Open());
            writer.Write((xml[..start] + "<table:calculation-settings table:" + settings + xml[end..]).Replace("of:=PI()", formula.Replace("\"", "&quot;", StringComparison.Ordinal), StringComparison.Ordinal));
        }

        var source = ReadWhole(path);
        var result = ReadWhole(Save(source, "xlsx"));

        Assert.Equal(expected is null ? [] : ["B1=" + expected], Written(result));
        Assert.Equal("5", result.Sheets[0].Get(0, 1)!.Text);
        Assert.Equal(expected is null ? 1 : 0, source.LeftOut.GetValueOrDefault("formulas"));
    }

    [Fact]
    public void Xls_formulas_are_read_from_their_tokens()
    {
        var file = new BiffBuilder(8);
        var sheet = file.Sheet("S");
        BiffSheet Formula(int row, int column, double value, params byte[] tokens) => sheet.Record(0x0006,
            [.. BiffBuilder.U16(row), .. BiffBuilder.U16(column), 0, 0, .. BitConverter.GetBytes(value), 0, 0, 0, 0, 0, 0, .. BiffBuilder.U16(tokens.Length), .. tokens]);
        sheet.Number(0, 0, 2);
        Formula(0, 1, 6, 0x44, 0, 0, 0, 0xC0, 0x1E, 3, 0, 0x05); // A1*3
        Formula(1, 1, 8, 0x01, 1, 0, 1, 0); // shared by B2:B3
        sheet.Record(0x04BC, [1, 0, 2, 0, 1, 1, 0, 2, 9, 0, 0x4C, 0, 0, 0xFF, 0xC0, 0x1E, 4, 0, 0x05]); // the cell to the left * 4
        Formula(2, 1, 0, 0x01, 1, 0, 1, 0);
        Formula(3, 1, 3.5, 0x1E, 1, 0, 0x42, 1, 15, 0); // SIN(1), said to take a varying number of arguments
        Formula(4, 1, 1, 0x01, 9, 0, 9, 0); // shares a formula that isn't there
        Formula(5, 1, 1, 0x18, 1, 2, 3); // no such token here
        var path = file.Save(Path.Combine(fx.NewFolder(), "book.xls"));

        var book = ReadWhole(path);
        var result = ReadWhole(Save(book, "xlsx"));

        Assert.Equal(["B1=A1*3", "B2=A2*4", "B3=A3*4", "B4=SIN(1)"], Written(result));
        Assert.Equal(["6", "8", "0", "3.5", "1", "1"], Enumerable.Range(0, 6).Select(r => result.Sheets[0].Get(r, 1)!.Text));
        Assert.Equal(2, book.LeftOut["formulas"]);
        Assert.Empty(XlsReader.Read(path, Cancel).Sheets[0].Formulas);
    }

    [Fact]
    public void Xlsb_formulas_are_read_from_their_tokens()
    {
        var file = new XlsbBuilder();
        var sheet = file.Sheet("S");
        static byte[] Record(int type, int column, byte[] value, byte[] tokens, byte[] extra) => XlsbRecords.Encode(type,
            [.. XlsbBuilder.U32((uint)column), .. XlsbBuilder.U32(0), .. value, .. XlsbBuilder.U16(0), .. XlsbBuilder.U32((uint)tokens.Length), .. tokens, .. XlsbBuilder.U32((uint)extra.Length), .. extra]);
        sheet.Text(4, 0, "last");
        byte[] a5 = [0x44, 4, 0, 0, 0, 0, 0xC0];
        sheet.ExtraRecords.Add(Record(9, 1, XlsbBuilder.F64(6), [.. a5, 0x1E, 3, 0, 0x05], [])); // A5*3
        sheet.ExtraRecords.Add(Record(8, 2, XlsbBuilder.WideString("x"), [0x01, 4, 0, 0, 0], XlsbBuilder.U32(2))); // shared from C5
        byte[] left = [0x4C, 0, 0, 0, 0, 0xFF, 0xFF, 0x17, 1, 0, (byte)'x', 0, 0x08];
        sheet.ExtraRecords.Add(XlsbRecords.Encode(427, [.. XlsbBuilder.U32(4), .. XlsbBuilder.U32(4), .. XlsbBuilder.U32(2), .. XlsbBuilder.U32(3), .. XlsbBuilder.U32((uint)left.Length), .. left, .. XlsbBuilder.U32(0)]));
        sheet.ExtraRecords.Add(Record(10, 3, [1], [0x01, 4, 0, 0, 0], XlsbBuilder.U32(2)));
        sheet.ExtraRecords.Add(Record(11, 4, [0x07], [0x18], []));
        var path = file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb"));

        var book = ReadWhole(path);
        var result = ReadWhole(Save(book, "xlsx"));

        Assert.Equal(["B5=A5*3", "C5=B5&\"x\"", "D5=C5&\"x\""], Written(result));
        Assert.Equal(["last", "6", "x", "TRUE", "#DIV/0!"], Enumerable.Range(0, 5).Select(c => result.Sheets[0].Get(4, c)!.Text));
        Assert.Equal(1, book.LeftOut["formulas"]);
        Assert.Empty(XlsbReader.Read(path).Sheets[0].Formulas);
    }

    // ───────────────────────── What is left out ─────────────────────────

    private async Task<Core.Conversion.LeftOutNotice?> Convert(string input, string to)
    {
        Core.Conversion.LeftOutNotice? leftOut = null;
        await new SpreadsheetConverter().ConvertAsync(new Core.Conversion.ConversionStep(input, Path.GetExtension(input)[1..], to, new Core.Presets.Preset(),
            new HwpxAssert.FixedPath(Path.Combine(fx.NewFolder(), "out." + to)), fx.NewFolder(), LeftOut: notice => leftOut = notice), null, Cancel);
        return leftOut;
    }

    [Theory]
    [InlineData("xlsx", 3)]
    [InlineData("ods", 3)]
    [InlineData("xls", 11)]
    [InlineData("csv", 0)]
    public async Task A_converted_workbook_names_the_formulas_it_lost(string to, int formulas)
    {
        var source = FormulaBook();
        if (to == "xlsx")
        {
            var moved = Path.ChangeExtension(source, ".xlsm");
            File.Move(source, moved);
            source = moved;
        }
        var notice = await Convert(source, to);
        if (formulas == 0)
        {
            Assert.Null(notice);
            return;
        }
        Assert.Equal("notice.sheets_left_out", notice!.Key);
        Assert.Equal([new("notice.sheets_left_out.formulas", formulas)], notice.Parts);
    }

    [Fact]
    public void Everything_the_writers_do_not_have_is_named()
    {
        var sheet = new Worksheet("S");
        var book = new Workbook { Sheets = { sheet } };
        Assert.Null(SpreadsheetConverter.NotKept(book, "xlsx", 0));

        sheet.PageSetup = new SheetPageSetup { HeaderFooter = new SheetHeaderFooter { OddHeader = "&CHeader" } };
        Assert.Null(SpreadsheetConverter.NotKept(book, "xls", 0));
        Assert.Equal([new("notice.sheets_left_out.print_settings", 0)], SpreadsheetConverter.NotKept(book, "ods", 0)!.Parts);
        book.OpenFormula = true; // Calc writes headers by itself
        Assert.Null(SpreadsheetConverter.NotKept(book, "xlsx", 0));
        sheet.PageSetup = new SheetPageSetup { HeaderFooter = new SheetHeaderFooter { FirstHeader = "&CFirst", DifferentFirst = true } };
        Assert.NotNull(SpreadsheetConverter.NotKept(book, "xls", 0));

        sheet.PageSetup = new SheetPageSetup();
        sheet.PrintArea.Add(new CellRange(0, 0, 1, 1));
        sheet.Drawings.Add(new SheetPicture([], 0, 0, 0, 0, 1, 1));
        sheet.Drawings.Add(new SheetShape("rect", 0, 0, 0, 0, 1, 1));
        sheet.ConditionalFormats.Add(new ConditionalFormat([new CellRange(0, 0, 1, 1)], "expression", 1));
        book.LeaveOut("charts", 2);
        book.LeaveOut("links");
        book.LeaveOut("comments", 4);
        book.LeaveOut("validation", 5);
        Assert.Equal(
            [
                new("notice.renderer_left_out.charts", 2), new("notice.renderer_left_out.pictures", 2), new("notice.renderer_left_out.conditional_formats", 1),
                new("notice.renderer_left_out.shapes_left_out", 1), new("notice.sheets_left_out.links", 1), new("notice.sheets_left_out.comments", 4),
                new("notice.sheets_left_out.validation", 0), new("notice.sheets_left_out.print_settings", 0),
            ],
            SpreadsheetConverter.NotKept(book, "xlsx", 1)!.Parts);
    }

    [Fact]
    public async Task Objects_of_an_xls_are_named()
    {
        var file = new BiffBuilder(8);
        var sheet = file.Sheet("S").Number(0, 0, 1);
        foreach (var kind in new[] { 0x08, 0x08, 0x02, 0x0B, 0x14, 0x00, 0x19 }) // pictures, a rectangle, a check box, a filter's arrow, a group, a note
            sheet.Record(0x005D, [0x15, 0, 0x12, 0, (byte)kind, 0, 1, 0, 0x11, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        sheet.Record(0x01BE, new byte[20]);
        var path = file.Save(Path.Combine(fx.NewFolder(), "book.xls"));

        var notice = await Convert(path, "xlsx");

        Assert.Equal(
            [
                new("notice.renderer_left_out.pictures", 2), new("notice.renderer_left_out.shapes_left_out", 1), new("notice.renderer_left_out.form_controls", 1),
                new("notice.sheets_left_out.validation", 0),
            ],
            notice!.Parts);
        Assert.Null(await Convert(path, "csv"));
    }

    [Fact]
    public void Rows_and_columns_before_the_first_are_not_measured()
    {
        var sheet = new Worksheet("Odd");
        sheet.Set(-1, 0, new SheetCell("negative row", CellStyle.Default with { FontSize = 40 }));
        sheet.Set(0, -3, new SheetCell("negative column, wrapped in no width at all", CellStyle.Default with { Wrap = true }));
        sheet.Set(1, 0, new SheetCell("tall", CellStyle.Default with { FontSize = 40 }));
        var book = new Workbook { Sheets = { sheet } };
        using var fonts = new SheetFonts();
        var font = fonts.Pixels(book.DefaultFontName, book.DefaultFontSize);

        var heights = SheetRowHeights.Measure(book, sheet, 2, fonts, font, SheetPagination.Widths(sheet, 1, font), new SheetIndex(sheet), Cancel);

        Assert.Equal(2, heights.Length);
        Assert.True(heights[1] > 40);
    }
}
