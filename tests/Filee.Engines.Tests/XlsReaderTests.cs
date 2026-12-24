// Filee's reader of Excel 2 to 2003 workbooks (XlsReader over XlsFile, XlsDecryption, XlsCells and XlsLayout), on
// workbooks built from records in code (XlsCases, BiffBuilder).

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public class XlsReaderTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private string NewFile => Path.Combine(fx.NewFolder(), "book.xls");

    private Worksheet Only(BiffBuilder book) => Assert.Single(XlsReader.Read(book.Save(NewFile), TestContext.Current.CancellationToken).Sheets);

    private static string? Text(Worksheet sheet, int row, int column = 0) => sheet.Get(row, column)?.Text;

    [Fact]
    public void A_formula_that_gives_no_text_is_not_an_empty_cell()
    {
        var book = new BiffBuilder(8);
        book.Sheet().Blank(0, 0).FormulaEmpty(1, 0).FormulaText(2, 0, "").FormulaText(3, 0, "x");

        Assert.Equal([(1, 0), (2, 0)], Only(book).EmptyTexts.Order());
    }

    // ───────────────────────── Every kind of record ─────────────────────────

    /// <summary>What each workbook of XlsCases holds, equal to what the package that read these files before gave.</summary>
    private static readonly Dictionary<string, string> Expected = new()
    {
        ["every record, Excel 2"] = """
            [Sheet]
            0,0 number 1.5 '1.5'
            0,1 number 45123.25 '2023-07-16' as yyyy\-mm\-dd
            0,2 number 1.75 '42:00' as [h]:mm
            0,3 number 3.14159 '3.14' as 0.00
            1,0 text 'héllo' Right
            1,1 boolean 1 'TRUE'
            1,2 error '#N/A'
            2,0 number 99.5 '99.5'
            3,0 number 65535 '65535'
            """,
        ["every record, Excel 3"] = """
            [Sheet]
            0,0 number 1.5 '1.5'
            0,1 number 45123.25 '2023-07-16' as yyyy\-mm\-dd
            0,2 number 1.75 '42:00' as [h]:mm
            0,3 number 3.14159 '3.14' as 0.00
            1,0 text 'héllo' Right
            1,1 boolean 1 'TRUE'
            1,2 error '#N/A'
            2,0 number 99.5 '99.50' as 0.00
            2,1 boolean 0 'FALSE'
            2,2 error '#DIV/0!'
            2,3 text 'result' Right
            3,0 number -12345 '-12345'
            3,1 number 123.45 '123.45'
            3,2 number 2.5 '2.5'
            """,
        ["every record, Excel 4"] = """
            [Sheet]
            0,0 number 1.5 '1.5'
            0,1 number 45123.25 '2023-07-16' as yyyy\-mm\-dd
            0,2 number 1.75 '42:00' as [h]:mm
            0,3 number 3.14159 '3.14' as 0.00
            1,0 text 'héllo' Right
            1,1 boolean 1 'TRUE'
            1,2 error '#N/A'
            2,0 number 99.5 '99.50' as 0.00
            2,1 boolean 0 'FALSE'
            2,2 error '#DIV/0!'
            2,3 text 'result' Right
            3,0 number -12345 '-12345'
            3,1 number 123.45 '123.45'
            3,2 number 2.5 '2.5'
            """,
        ["every record, Excel 5"] = """
            [First]
            0,0 number 1.5 '1.5'
            0,1 number 45123.25 '2023-07-16' as yyyy\-mm\-dd
            0,2 number 1.75 '42:00' as [h]:mm
            0,3 number 3.14159 '3.14' as 0.00
            1,0 text 'héllo' Right
            1,1 boolean 1 'TRUE'
            1,2 error '#N/A'
            2,0 number 99.5 '99.50' as 0.00
            2,1 boolean 0 'FALSE'
            2,2 error '#DIV/0!'
            2,3 text 'result' Right
            3,0 number -12345 '-12345'
            3,1 number 123.45 '123.45'
            3,2 number 2.5 '2.5'
            4,1 number 1 '1.00' as 0.00
            4,2 number 40000 '2009-07-06' as yyyy\-mm\-dd
            4,3 number -0.5 '-0.5'
            5,4 text 'rich'
            """,
        ["every record, Excel 97"] = """
            [First]
            0,0 number 1.5 '1.5'
            0,1 number 45123.25 '2023-07-16' as yyyy\-mm\-dd
            0,2 number 1.75 '42:00' as [h]:mm
            0,3 number 3.14159 '3.14' as 0.00
            1,0 text 'héllo' Right
            1,1 boolean 1 'TRUE'
            1,2 error '#N/A'
            2,0 number 99.5 '99.50' as 0.00
            2,1 boolean 0 'FALSE'
            2,2 error '#DIV/0!'
            2,3 text 'result' Right
            3,0 number -12345 '-12345'
            3,1 number 123.45 '123.45'
            3,2 number 2.5 '2.5'
            4,1 number 1 '1.00' as 0.00
            4,2 number 40000 '2009-07-06' as yyyy\-mm\-dd
            4,3 number -0.5 '-0.5'
            5,4 text 'rich'
            """,
        ["shared strings"] = """
            [Shared]
            0,0 text 'one'
            1,0 text '한글'
            3,0 text 'xxx... 300'
            4,0 text 'last é'
            6,0 number 1 '1'
            """,
        ["split strings"] = """
            [Split]
            0,0 text 'abcdef'
            1,0 text 'abc한글자'
            2,0 text '한글자xyz'
            3,0 text 'own'
            4,0 text 'head'
            5,0 text 'rich'
            6,0 text 'pho'
            7,0 text '모두abc'
            8,0 text 'end'
            """,
        ["formula texts"] = """
            [Formulas]
            0,0 text 'plain'
            1,0 text 'shared'
            3,0 text '한글 결과'
            5,0 number 7 '7'
            """,
        ["1904 dates"] = """
            [Dates]
            0,0 number 1462 '1904-01-01' as yyyy\-mm\-dd
            1,0 number 45123.5 '2023-07-16' as yyyy\-mm\-dd
            2,0 number 1.75 '42:00' as [h]:mm
            3,0 number 43661.5 '43661.5' as 0.0
            4,0 number 45123 '2023-07-16' as yyyy\-mm\-dd
            5,0 number 45123.25 '2023-07-16' as yyyy\-mm\-dd
            """,
        ["sheets"] = """
            [First]
            0,0 number 1 '1'
            [Empty]
            [둘째 시트]
            2,1 text 'last'
            """,
        ["merged cells"] = """
            [Merged]
            0,0 text 'title'
            40000,3 number 1 '1'
            merged 0,0 to 0,3
            merged 2,1 to 4,1
            merged 40000,3 to 40001,4
            """,
        ["number formats"] = """
            [Formats]
            0,0 number -1234.5678 '-1234.5678'
            1,0 number -1234.5678 '-1235' as 0
            2,0 number -1234.5678 '-1234.57' as 0.00
            3,0 number -1234.5678 '-1,235' as #,##0
            4,0 number -1234.5678 '-1,234.57' as #,##0.00
            5,0 number -1234.5678 '-123457%' as 0%
            6,0 number -1234.5678 '-123456.78%' as 0.00%
            7,0 number -1234.5678 '-1.23E+03' as 0.00E+00
            8,0 number -1234.5678 '-1234 4/7' as # ?/?
            9,0 number -1234.5678 '(1,235)' as #,##0 ;(#,##0)
            10,0 number -1234.5678 '(1,234.57)' as #,##0.00;(#,##0.00)
            11,0 number -1234.5678 '37:37' as mm:ss
            12,0 number -1234.5678 '3737.920' as mmss.0
            13,0 number -1234.5678 '-1.2E+3' as ##0.0E+0
            14,0 number -1234.5678 '-1234.5678' as @
            15,0 number -1234.5678 '-€1,235' as "€"#,##0
            16,0 number -1234.5678 '($1,235)' as "$"#,##0_);[Red]("$"#,##0)
            17,0 number -1234.5678 '-1,234.568' as #,##0.000
            18,0 number -1234.5678 '-123456.8%' as 0.0%;[Red]-0.0%
            19,0 number -1234.5678 '-kg 1235' as "kg "0
            20,0 number 2 '2'
            """,
        ["old records in a new workbook"] = """
            [Old]
            0,0 number 42 '42'
            1,0 number 2.5 '2.5'
            2,0 number 3.5 '3.50' as 0.00
            """,
        ["Korean code page"] = """
            [Sheet]
            0,0 text '한글'
            1,0 text '한글'
            """,
        ["Cyrillic code page"] = """
            [Sheet]
            0,0 text 'Привет'
            1,0 text 'Привет'
            """,
        ["Macintosh code page"] = """
            [Sheet]
            0,0 text 'é'
            1,0 text 'é'
            """,
        ["font character sets"] = """
            [Sets]
            0,0 text 'é'
            1,0 text '한'
            2,0 text 'П'
            3,0 text 'Ł'
            """,
    };

    public static TheoryData<string> Cases => [.. Expected.Keys];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_kind_of_record_is_read(string name)
    {
        var book = XlsCases.Build(name);
        var expected = Expected[name].ReplaceLineEndings("\n");

        Assert.Equal(expected, Describe(XlsReader.Read(book.Save(NewFile), TestContext.Current.CancellationToken)));
        // The records alone, as some programs write them.
        Assert.Equal(expected, Describe(XlsReader.Read(book.Save(NewFile, compound: false), TestContext.Current.CancellationToken)));
    }

    // ───────────────────────── Cells ─────────────────────────

    [Fact]
    public void Text_of_array_and_table_formulas_follows_their_records()
    {
        var book = new BiffBuilder(8);
        book.Sheet().FormulaText(0, 0, "array", 0, (0x0221, [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]))
            .FormulaText(1, 0, "table", 0, (0x0236, new byte[16])).FormulaText(2, 0, null).Number(3, 0, 7);

        var sheet = Only(book);

        Assert.Equal("array", Text(sheet, 0));
        Assert.Equal("table", Text(sheet, 1));
        Assert.Null(sheet.Get(2, 0)); // a formula whose text is missing takes nothing from the record after it
        Assert.Equal("7", Text(sheet, 3));
    }

    [Fact]
    public void Excel_2_formulas_give_texts_booleans_and_errors()
    {
        var book = new BiffBuilder(2);
        book.Sheet().FormulaText(0, 0, "result").FormulaBool(1, 0, true).FormulaError(2, 0, 0x07).FormulaEmpty(3, 0).Formula(4, 0, 2.5);

        Assert.Equal("[Sheet]\n0,0 text 'result'\n1,0 boolean 1 'TRUE'\n2,0 error '#DIV/0!'\n4,0 number 2.5 '2.5'",
            Describe(XlsReader.Read(book.Save(NewFile), TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void Excel_2_cells_without_cell_formats_name_their_own()
    {
        var book = new BiffBuilder(2);
        book.Xfs.Clear();
        book.Formats.AddRange([(0, "General"), (0, "0.00")]);
        // The attributes: XF 0, format 1, right-aligned.
        book.Sheet().Record(0x0003, [0, 0, 0, 0, 0, 1, 3, .. BitConverter.GetBytes(2.5)]);

        Assert.Equal("[Sheet]\n0,0 number 2.5 '2.50' as 0.00 Right", Describe(XlsReader.Read(book.Save(NewFile), TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void Excel_2_keeps_its_widths_and_heights()
    {
        var book = new BiffBuilder(2);
        book.Sheet().Row(1, 30).Row(2, 0).Width(1, 2, 20).Width(4, 4, 0).Number(1, 1, 1);

        var sheet = Only(book);

        Assert.Equal(30, sheet.RowHeights[1]);
        Assert.Equal([2], sheet.HiddenRows);
        Assert.Equal(20, sheet.ColumnWidths[2]);
        Assert.Equal([4], sheet.HiddenColumns);
    }

    /// <summary>The built-in formats that aren't in every program's file; 41 and 43 have no currency sign.</summary>
    [Theory]
    [InlineData(5, "$1,235 ")]
    [InlineData(7, "$1,234.57 ")]
    [InlineData(41, " 1,235 ")]
    [InlineData(42, " $1,235 ")]
    [InlineData(43, " 1,234.57 ")]
    [InlineData(44, " $1,234.57 ")]
    public void Currency_formats_the_file_leaves_out_are_known(int format, string text)
    {
        var book = new BiffBuilder(8);
        book.Sheet().Number(0, 0, 1234.567, book.Xf(format));

        Assert.Equal(text.Replace(" ", ""), Text(Only(book), 0)!.Replace(" ", ""));
    }

    /// <summary>Korean Excel 5 files name no character set in their fonts more often than not: the code page says it.</summary>
    [Fact]
    public void Excel_5_text_is_in_the_code_page_unless_its_font_says_otherwise()
    {
        var book = new BiffBuilder(5) { CodePage = 949 };
        book.Sheet("시트").Label(0, 0, "한글").RichLabel(1, 0, "서식").FormulaText(2, 0, "결과");

        var sheet = Only(book);

        Assert.Equal("시트", sheet.Name);
        Assert.Equal(["한글", "서식", "결과"], [Text(sheet, 0), Text(sheet, 1), Text(sheet, 2)]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1200)]
    [InlineData(12345)]
    public void An_unknown_code_page_is_read_as_windows_latin(int page)
    {
        var book = new BiffBuilder(5);
        book.Globals.Add((0x0042, BiffBuilder.U16(page)));
        book.Sheet().Label(0, 0, "é");

        Assert.Equal("é", Text(Only(book), 0));
    }

    // ───────────────────────── Encryption ─────────────────────────

    [Theory]
    [InlineData(2, BiffEncryption.Xor, 0)]
    [InlineData(3, BiffEncryption.Xor, 0)]
    [InlineData(4, BiffEncryption.Xor, 0)]
    [InlineData(5, BiffEncryption.Xor, 0)]
    [InlineData(8, BiffEncryption.Xor, 0)]
    [InlineData(8, BiffEncryption.Rc4, 0)]
    [InlineData(8, BiffEncryption.Rc4CryptoApi, 40)]
    [InlineData(8, BiffEncryption.Rc4CryptoApi, 56)]
    [InlineData(8, BiffEncryption.Rc4CryptoApi, 128)]
    internal void The_default_password_opens_a_workbook_and_any_other_is_asked_for(int version, BiffEncryption encryption, int keyBits)
    {
        var book = XlsCases.Records(version, encryption);
        book.KeyBits = keyBits;

        Assert.Equal(Describe(XlsReader.Read(XlsCases.Records(version).Save(NewFile), TestContext.Current.CancellationToken)), Describe(XlsReader.Read(book.Save(NewFile), TestContext.Current.CancellationToken)));
        book.Password = "secret";
        var locked = book.Save(NewFile);
        Assert.Contains("password", Assert.Throws<InvalidDataException>(() => XlsReader.Read(locked, TestContext.Current.CancellationToken)).Message);
    }

    [Theory]
    [InlineData(BiffEncryption.Xor)]
    [InlineData(BiffEncryption.Rc4)]
    [InlineData(BiffEncryption.Rc4CryptoApi)]
    internal void An_encrypted_workbook_keeps_its_fonts_and_sizes(BiffEncryption encryption)
    {
        var book = XlsCases.Records(8, encryption);
        book.Sheet("Sizes").Row(1, 30).Width(1, 1, 20).Label(1, 1, "x");

        var read = XlsReader.Read(book.Save(NewFile), TestContext.Current.CancellationToken);

        Assert.Equal("Arial", read.DefaultFontName);
        Assert.Equal(10, read.Sheets[1].Get(1, 1)!.Style.FontSize);
        Assert.Equal(30, read.Sheets[1].RowHeights[1]);
        Assert.Equal(20, read.Sheets[1].ColumnWidths[1]);
    }

    /// <summary>A record with a wrong length hides the sheets after it from a walk through the stream, not from their offsets.</summary>
    [Fact]
    public void Encrypted_sheets_behind_a_damaged_record_are_read()
    {
        var stream = XlsCases.Records(8, BiffEncryption.Rc4).Build();
        for (var at = 0; ; at += 4 + BitConverter.ToUInt16(stream, at + 2))
        {
            if (BitConverter.ToUInt16(stream, at) != 0x00FC)
                continue;
            stream[at + 3] = 0x40; // the shared strings are 16 KB longer than they are
            break;
        }
        var path = NewFile;
        File.WriteAllBytes(path, stream);

        Assert.Contains("0,0 number 1.5 '1.5'", Describe(XlsReader.Read(path, TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_encrypted_package_with_an_xls_name_opens_with_the_default_password(bool agile)
    {
        var folder = fx.NewFolder();
        var xlsx = Path.Combine(folder, "book.xlsx");
        XlsxWriter.Write(XlsWriterTests.Rich(), xlsx);
        var package = File.ReadAllBytes(xlsx);

        var read = XlsReader.Read(OoxmlEncryption.Save(package, BiffBuilder.DefaultPassword, agile, Path.Combine(folder, "book.xls")), TestContext.Current.CancellationToken);

        Assert.Equal(Describe(XlsxReader.Read(xlsx)), Describe(read));
        var locked = OoxmlEncryption.Save(package, "secret", agile, Path.Combine(folder, "locked.xls"));
        Assert.Contains("password", Assert.Throws<InvalidDataException>(() => XlsReader.Read(locked, TestContext.Current.CancellationToken)).Message);
    }

    [Fact]
    public void An_encrypted_package_with_damaged_encryption_data_is_refused()
    {
        var folder = fx.NewFolder();
        var xlsx = Path.Combine(folder, "book.xlsx");
        XlsxWriter.Write(XlsWriterTests.Rich(), xlsx);
        var path = OoxmlEncryption.Save(File.ReadAllBytes(xlsx), BiffBuilder.DefaultPassword, true, Path.Combine(folder, "book.xls"));
        var file = File.ReadAllBytes(path);
        var at = file.AsSpan().IndexOf("cipherAlgorithm"u8);
        Assert.True(at > 0);
        file[at] = 0; // no longer XML
        File.WriteAllBytes(path, file);

        Assert.Throws<InvalidDataException>(() => XlsReader.Read(path, TestContext.Current.CancellationToken));
    }

    // ───────────────────────── Damaged and hostile files ─────────────────────────

    [Fact]
    public void Records_cut_short_lose_their_cell_only()
    {
        var book = new BiffBuilder(8);
        book.Sheet().Number(0, 0, 1).Record(0x0203, [1, 0, 0, 0, 0, 0, 1, 2]).Record(0x027E, [2, 0]).Record(0x00BD, [3, 0, 0, 0, 0])
            .Record(0x0204, [4, 0, 0, 0, 0, 0, 200, 0, 0, .. "cut"u8]).Record(0x0006, [5, 0, 0, 0, 0, 0]).Record(0x00E5, [9, 0, 1]).Number(6, 0, 2);

        Assert.Equal("[Sheet1]\n0,0 number 1 '1'\n4,0 text 'cut'\n6,0 number 2 '2'", Describe(XlsReader.Read(book.Save(NewFile), TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void The_last_cell_of_the_grid_costs_nothing_more()
    {
        var book = new BiffBuilder(8);
        book.Sheet().Dimension(0, 65536, 0, 256).Number(65535, 255, 7).Number(65535, 256, 8);

        var sheet = Only(book);

        Assert.Equal(7, Assert.Single(Assert.Single(sheet.Rows).Value).Value.Value);
    }

    [Fact]
    public void Limits_of_cells_and_text_are_kept()
    {
        var book = new BiffBuilder(8);
        book.Sheet("Big").Number(0, 0, 1).Number(1, 0, 2).Label(2, 0, "twelve chars");
        var path = book.Save(NewFile);

        Assert.Equal(3, XlsReader.Read(path, 3, 14, TestContext.Current.CancellationToken).Sheets[0].Rows.Count);
        Assert.Contains("Big: over 2 cells", Assert.Throws<ConversionRefusedException>(() => XlsReader.Read(path, 2, 14, TestContext.Current.CancellationToken)).Message);
        Assert.Contains("over 13 characters", Assert.Throws<ConversionRefusedException>(() => XlsReader.Read(path, 3, 13, TestContext.Current.CancellationToken)).Message);
    }

    /// <summary>A few bytes for each sheet that all name the same records would make a small file a huge workbook.</summary>
    [Fact]
    public void Sheets_that_share_their_records_are_read_a_few_times_only()
    {
        var book = new BiffBuilder(8);
        var big = book.Sheet("Big");
        for (var row = 0; row < 20_000; row++)
            big.Number(row, 0, row);
        for (var i = 0; i < 200; i++)
            book.Sheet("Copy" + i);
        var stream = book.Build();
        byte[]? first = null;
        for (var at = 0; BitConverter.ToUInt16(stream, at) != 0x000A; at += 4 + BitConverter.ToUInt16(stream, at + 2))
        {
            if (BitConverter.ToUInt16(stream, at) != 0x0085)
                continue;
            first ??= stream[(at + 4)..(at + 8)];
            first.CopyTo(stream, at + 4);
        }
        var path = NewFile;
        File.WriteAllBytes(path, stream);

        Assert.Contains("over and over", Assert.Throws<InvalidDataException>(() => XlsReader.Read(path, TestContext.Current.CancellationToken)).Message);
    }

    [Fact]
    public void A_sheet_past_the_end_refuses_the_file()
    {
        var book = new BiffBuilder(8);
        book.Sheet().Number(0, 0, 1);
        var stream = book.Build();
        var path = NewFile;
        File.WriteAllBytes(path, stream[..(stream.Length - 4 - 18 - 20)]);

        Assert.Contains("ends before its sheets", Assert.Throws<InvalidDataException>(() => XlsReader.Read(path, TestContext.Current.CancellationToken)).Message);
    }

    [Fact]
    public void Reading_stops_when_the_conversion_is_cancelled()
    {
        var path = XlsCases.Records(8).Save(NewFile);

        Assert.Throws<OperationCanceledException>(() => XlsReader.Read(path, new CancellationToken(canceled: true)));
    }

    /// <summary>Only the sectors on the way to the workbook's stream have to be right.</summary>
    [Fact]
    public void A_compound_file_with_a_broken_directory_tree_still_opens()
    {
        var path = XlsCases.Records(8).Save(NewFile);
        var file = File.ReadAllBytes(path);
        var directory = (BitConverter.ToInt32(file, 48) + 1) * 512;
        BitConverter.GetBytes(0x00FFFFFF).CopyTo(file, directory + 76); // the root's child: an entry that isn't there
        File.WriteAllBytes(path, file);

        Assert.Equal(Describe(XlsReader.Read(XlsCases.Records(8).Save(NewFile), TestContext.Current.CancellationToken)), Describe(XlsReader.Read(path, TestContext.Current.CancellationToken)));
    }

    /// <summary>A chain that runs in a circle, for a stream that claims 4 GB, ends where it meets itself.</summary>
    [Fact]
    public void A_circular_chain_of_sectors_ends()
    {
        var book = new BiffBuilder(8);
        var sheet = book.Sheet();
        for (var row = 0; row < 2000; row++)
            sheet.Number(row, 0, row);
        var path = book.Save(NewFile);
        var file = File.ReadAllBytes(path);
        var table = (BitConverter.ToInt32(file, 76) + 1) * 512;
        var directory = (BitConverter.ToInt32(file, 48) + 1) * 512;
        var start = BitConverter.ToInt32(file, directory + 128 + 116);
        BitConverter.GetBytes(start).CopyTo(file, table + (start + 3) * 4);
        BitConverter.GetBytes(0xFFFFFFF0).CopyTo(file, directory + 128 + 120);

        Assert.Null(XlsFile.Salvage(file));
    }

    // ───────────────────────── Description ─────────────────────────

    /// <summary>The cells of a workbook as lines: sheet, place, kind, value, text, number format, alignment; then the merged ranges.</summary>
    private static string Describe(Workbook book)
    {
        var lines = new List<string>();
        foreach (var sheet in book.Sheets)
        {
            lines.Add($"[{sheet.Name}]");
            foreach (var (row, cells) in sheet.Rows)
            {
                foreach (var (column, cell) in cells)
                {
                    if (cell.Text.Length > 0)
                        lines.Add(Line(row, column, cell.IsError ? "error" : cell.IsBoolean ? "boolean" : cell.IsNumber ? "number" : "text",
                            cell.Value, cell.Text, cell.NumberFormat, cell.Style.Align));
                }
            }
            lines.AddRange(sheet.Merges.Select(m => $"merged {m.Top},{m.Left} to {m.Bottom},{m.Right}"));
        }
        return string.Join('\n', lines);
    }

    private static string Line(int row, int column, string kind, double? value, string text, string? format, CellAlign align)
    {
        var line = new StringBuilder($"{row},{column} {kind}");
        if (value is { } number)
            line.Append(CultureInfo.InvariantCulture, $" {number:G10}");
        line.Append(" '").Append(text.Length > 40 ? $"{text[..3]}... {text.Length}" : text).Append('\'');
        if (format is not null)
            line.Append(" as ").Append(format);
        if (align != CellAlign.General)
            line.Append(' ').Append(align);
        return line.ToString();
    }
}
