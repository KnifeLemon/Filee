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

public class SheetConversionTests(EngineFixture fx) : IClassFixture<EngineFixture>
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
        var stream = XlsWriter.Build(book, template: false, out _);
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
