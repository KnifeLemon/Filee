// Formulas in XLS output: the tokens [MS-XLS] describes, and every formula read back with Filee's own reader.

using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    private static (byte[] Tokens, byte[] Extra)? Tokens(string formula, bool array = false)
    {
        string[] sheets = ["Sum", "It's data"];
        return new CellFormulaTokens(name => Array.FindIndex(sheets, s => s == name) is >= 0 and var at ? at : null, at => sheets[at]).Write(formula, array);
    }

    private static string? Hex(string formula, bool array = false) =>
        Tokens(formula, array) is var (tokens, extra) ? System.Convert.ToHexString(tokens) + (extra.Length > 0 ? " " + System.Convert.ToHexString(extra) : "") : null;

    [Theory]
    [InlineData("A1*3", "44000000C0" + "1E0300" + "05")]
    [InlineData("-$B$2^0.5%", "4401000100" + "13" + "1F000000000000E03F" + "14" + "07")]
    [InlineData("SUM(A1:A3)", "250000020000C000C0" + "42010400")]
    [InlineData("SUM(A:$B)", "250000FFFF00400100" + "42010400")]
    [InlineData("SUM($A$1:$B$1048576)", "250000FFFF00000100" + "42010400")]
    [InlineData("SUM(2:$3)", "2501000200" + "0080FF00" + "42010400")]
    [InlineData("A1:A3*2", "450000020000C000C0" + "1E0200" + "05")] // of several cells the one beside the formula
    [InlineData("'It''s data'!B$1", "5A010000000140")]
    [InlineData("SUM(Sum!A1:A2)", "3B00000000010000C000C0" + "42010400")]
    [InlineData("IF(A1>1,B1,2)", "44000000C0" + "1E0100" + "0D" + "19020900" + "24000001C0" + "19080A00" + "1E0200" + "19080300" + "42030100")]
    [InlineData("SUM(IF(A1,B1:B2))", "44000000C0" + "19020D00" + "250000010001C001C0" + "19080300" + "22020100" + "42010400")]
    [InlineData("CHOOSE(A1,1,2)", "44000000C0" + "1904020006000700" + "0E00" + "1E0100" + "19080A00" + "1E0200" + "19080300" + "42036400")]
    [InlineData("TODAY()", "19010000" + "41DD00")]
    [InlineData("ABS(A1)&\"é\"", "44000000C0" + "411800" + "170100E9" + "08")]
    [InlineData("\"가\"\"\"", "17020100AC2200")]
    [InlineData("SUMPRODUCT((A1:A3=1)*1)", "650000020000C000C0" + "1E0100" + "0B" + "15" + "1E0100" + "05" + "4201E400")]
    [InlineData("SUMPRODUCT(1/COUNTIF(A1:A2,A1:A2))", "1E0100" + "250000010000C000C0" + "650000010000C000C0" + "615A01" + "06" + "4201E400")]
    [InlineData("SUM({1;-1})", "6000000000000000" + "42010400" + " 000100" + "01000000000000F03F" + "01000000000000F0BF")]
    [InlineData("MATCH(\"x\",{\"x\",TRUE},0)", "17010078" + "6000000000000000" + "1E0000" + "42034000" + " 010000" + "0201000078" + "040100000000000000")]
    [InlineData("IF(A1,,#N/A)", "44000000C0" + "19020500" + "16" + "19080900" + "1C2A" + "19080300" + "42030100")]
    public void A_cells_formula_in_tokens(string formula, string tokens) => Assert.Equal(tokens, Hex(formula));

    [Theory]
    [InlineData("SUM(A1:A3*B1:B3)", "650000020000C000C0" + "650000020001C001C0" + "05" + "62010400")]
    [InlineData("SUM(IF(A1:A2>0,B1:B2))", "650000010000C000C0" + "1E0000" + "0D" + "19020D00" + "250000010001C001C0" + "19080300" + "62020100" + "62010400")]
    [InlineData("{1,2}*2", "6000000000000000" + "1E0200" + "05" + " 010000" + "01000000000000F03F" + "010000000000000040")]
    public void An_array_formula_in_tokens(string formula, string tokens) => Assert.Equal(tokens, Hex(formula, array: true));

    [Theory]
    [InlineData("IFERROR(A1,1)")] // came with Excel 2007
    [InlineData("SUMIFS(A1:A3,B1:B3,1)")]
    [InlineData("EDATE(A1,1)")] // an add-in's
    [InlineData("A65537")]
    [InlineData("IW1")]
    [InlineData("SUM(A1:IW1)")]
    [InlineData("SUM(A1:A65537)")]
    [InlineData("Nobody!A1")]
    [InlineData("{1,2}*2")]
    [InlineData("SUM(A1:A3*2)")] // which cells count isn't known
    [InlineData("LOOKUP(2,1/(A1:A3<>\"\"),B1:B3)")]
    [InlineData("SUM(ROW(A1:A3))")]
    [InlineData("SUMPRODUCT(IF(A1:A3>1,1,0))")]
    [InlineData("SUM(1+OFFSET(A1,1,1,2))")]
    [InlineData("UNKNOWN(1)")]
    [InlineData("A1+")]
    [InlineData("SUM(A1")]
    [InlineData("SUM(A1))")]
    [InlineData("(")]
    [InlineData("'Sum")]
    [InlineData("\"")]
    [InlineData("{")]
    [InlineData("{1")]
    [InlineData("{1;2,3}")]
    [InlineData("{1,}")]
    [InlineData("1E")]
    [InlineData("1E999")]
    [InlineData("$")]
    [InlineData("A$")]
    [InlineData("A1:")]
    [InlineData("A1:B")]
    [InlineData("")]
    public void Formulas_excel_97_does_not_have_or_that_are_not_certain_have_no_tokens(string formula) => Assert.Null(Hex(formula));

    [Fact]
    public void Formulas_past_the_limits_of_excel_97_have_no_tokens()
    {
        static string Nested(int times) => string.Concat(Enumerable.Repeat("ABS(", times)) + "1" + new string(')', times);
        Assert.NotNull(Hex(Nested(8)));
        Assert.Null(Hex(Nested(9)));
        Assert.NotNull(Hex("SUM(" + string.Join(",", Enumerable.Repeat("1", 30)) + ")"));
        Assert.Null(Hex("SUM(" + string.Join(",", Enumerable.Repeat("1", 31)) + ")"));
        Assert.NotNull(Hex("A1" + string.Concat(Enumerable.Repeat("+A1", 200))));
        Assert.Null(Hex("A1" + string.Concat(Enumerable.Repeat("+A1", 400)))); // over 1,800 bytes
        // Operands that wait for each other.
        static string Waiting(int times) => string.Concat(Enumerable.Repeat("1+(", times)) + "1" + new string(')', times);
        Assert.NotNull(Hex(Waiting(39)));
        Assert.Null(Hex(Waiting(40)));
        Assert.Null(Hex(new string('-', 100_000) + "1"));
        Assert.Null(Hex(new string('(', 100_000)));
        Assert.Null(Hex("SUM({" + string.Join(",", Enumerable.Repeat("1", 5_000)) + "})"));
    }

    [Fact]
    public void Formulas_are_kept_with_their_values_in_xls()
    {
        var source = ReadWhole(FormulaBook());
        var path = Save(source, "xls");
        Assert.Equal(3, source.LeftOut["formulas"]); // the web, a group without a first cell, a data table

        var book = ReadWhole(path);
        Assert.Equal(["B2=A2*2", "C2=\"a & \"&A2", "D2=A2>1", "E2=A2/0", "F2=IF(A2>1,\"\")", "B3=A3*$A$2", "B4=A4*$A$2", "A5=A2:A3*2 " + new CellRange(4, 0, 5, 0)], Written(book));
        var sheet = book.Sheets[0];
        Assert.Equal(["4", "a & 2", "TRUE", "#DIV/0!", ""], Enumerable.Range(1, 5).Select(c => sheet.Get(1, c)?.Text ?? ""));
        Assert.Equal(("4", "6", "7", "=1+1"), (sheet.Get(4, 0)!.Text, sheet.Get(5, 0)!.Text, sheet.Get(2, 2)!.Text, sheet.Get(0, 0)!.Text));
        Assert.Empty(book.LeftOut);
        Assert.Empty(Read(path).Sheets[0].Formulas);
        // And on to the others.
        Assert.Equal(Written(book), Written(ReadWhole(Save(book, "xlsx"))));
    }

    private static readonly string[] EveryFunction =
    [
        "COUNT(A1:A3,2)", "IF(A1,B1,C1)", "ISNA(A1)", "ISERROR(A1)", "SUM(A1:B2,C3)", "AVERAGE(A1:A3)", "MIN(A1:A3)", "MAX(A1:A3)", "ROW()", "ROW(A3)", "COLUMN(B1)",
        "NA()", "NPV(A1,B1:B3)", "STDEV(A1:A3)", "SIN(1)", "COS(1)", "TAN(1)", "ATAN(1)", "PI()", "SQRT(4)", "EXP(1)", "LN(2)", "LOG10(10)", "ABS(-1)", "INT(1.5)", "SIGN(A1)",
        "ROUND(A1,2)", "LOOKUP(A1,A1:A3,B1:B3)", "INDEX(A1:B3,2,1)", "REPT(\"x\",3)", "MID(A1,1,2)", "LEN(A1)", "VALUE(\"1\")", "TRUE()", "FALSE()", "AND(A1,B1>2)", "OR(A1:A3)",
        "NOT(A1)", "MOD(A1,2)", "VAR(A1:A3)", "TEXT(A1,\"0.0\")", "PV(A1,B1,C1)", "FV(A1,2,3,4,1)", "NPER(A1,2,3)", "PMT(A1,2,3)", "RATE(1,2,3)", "IRR(A1:A3)", "RAND()",
        "MATCH(A1,A1:A3,0)", "DATE(2026,1,2)", "TIME(1,2,3)", "DAY(A1)", "MONTH(A1)", "YEAR(A1)", "WEEKDAY(A1,2)", "HOUR(A1)", "MINUTE(A1)", "SECOND(A1)", "NOW()", "ROWS(A1:A3)",
        "COLUMNS(A:C)", "OFFSET(A1,1,1,2,2)", "SEARCH(\"a\",A1)", "ATAN2(1,2)", "ASIN(1)", "ACOS(1)", "CHOOSE(A1,B1,B2:B3,\"c\")", "HLOOKUP(A1,A1:C3,2,FALSE)", "VLOOKUP(A1,A1:C3,2)",
        "LOG(8,2)", "LOWER(A1)", "UPPER(A1)", "PROPER(A1)", "LEFT(A1,2)", "RIGHT(A1)", "EXACT(A1,B1)", "TRIM(A1)", "REPLACE(A1,1,2,\"x\")", "SUBSTITUTE(A1,\"a\",\"b\")", "FIND(\"a\",A1,2)",
        "ISERR(A1)", "ISTEXT(A1)", "ISNUMBER(A1)", "ISBLANK(A1)", "SLN(1,2,3)", "IPMT(1,2,3,4)", "PPMT(1,2,3,4)", "COUNTA(A1:A3)", "PRODUCT(A1:A3)", "FACT(3)", "ISNONTEXT(A1)",
        "STDEVP(A1:A3)", "VARP(A1:A3)", "TRUNC(1.5)", "ISLOGICAL(A1)", "ROUNDUP(A1,1)", "ROUNDDOWN(A1,1)", "RANK(A1,A1:A3)", "DAYS360(A1,B1)", "TODAY()", "MEDIAN(A1:A3)",
        "SUMPRODUCT(A1:A3,B1:B3)", "SINH(1)", "COSH(1)", "TANH(1)", "AVEDEV(A1:A3)", "EVEN(1)", "FLOOR(5,2)", "CEILING(5,2)", "ODD(2)", "LARGE(A1:A3,1)", "SMALL(A1:A3,1)", "MODE(A1:A3)",
        "CONCATENATE(A1,\"x\",1)", "POWER(2,3)", "RADIANS(1)", "DEGREES(1)", "SUBTOTAL(109,A1:A3)", "SUMIF(A1:A3,\">1\",B1:B3)", "COUNTIF(A1:A3,A1)", "COUNTBLANK(A1:A3)",
        "'It''s data'!A1+'It''s data'!$B$2", "SUM('It''s data'!A1:B2)", "SUM('It''s data'!A:A)", "SUM(3:4)", "(A1+B1)*C1^2^3", "1-(2-3)", "A1<=B1", "A1<>\"\"", "A1&\"\"&12.5", "-(1+2)%",
        "1E+300*0.1", "65536+65535", "SUM({1,2;3,4})", "IF(A1,,1)", "VLOOKUP(\"b\",{\"a\",1;\"b\",2},2,FALSE)", "IF(OR(A1>1,B1<2),IF(A1=1,\"one\",\"no\"),CHOOSE(2,1,2))",
    ];

    [Fact]
    public void Every_function_of_excel_97_comes_through_xls()
    {
        var book = new Workbook { Sheets = { new Worksheet("Data & more"), new Worksheet("It's data") } };
        foreach (var each in book.Sheets)
            each.Set(0, 0, new SheetCell("1", CellStyle.Default, IsNumber: true) { Value = 1 });
        var sheet = book.Sheets[0];
        SheetCell[] results =
        [
            new("0.5", CellStyle.Default, IsNumber: true) { Value = 0.5 }, new("text", CellStyle.Default), new("가나", CellStyle.Default), new("#N/A", CellStyle.Default) { IsError = true },
            new("TRUE", CellStyle.Default) { IsBoolean = true, Value = 1 }, new("", CellStyle.Default),
        ];
        for (var i = 0; i < EveryFunction.Length; i++)
        {
            sheet.Set(i + 4, i % 200, results[i % results.Length]);
            SheetFormulas.Add(book, sheet, i + 4, i % 200, new SheetFormula(EveryFunction[i], i + 4, i % 200), CellStyle.Default);
        }

        var back = ReadWhole(Save(book, "xls"));

        Assert.Empty(book.LeftOut);
        Assert.Empty(back.LeftOut);
        Assert.Equal(EveryFunction, back.Sheets[0].Formulas.OrderBy(f => f.Key).Select(f => f.Value.Text));
        for (var i = 0; i < EveryFunction.Length; i++)
        {
            var (expected, read) = (results[i % results.Length], back.Sheets[0].Get(i + 4, i % 200));
            Assert.Equal((expected.Text, expected.Value, expected.IsError, expected.IsBoolean), (read?.Text ?? "", read?.Value, read?.IsError ?? false, read?.IsBoolean ?? false));
        }
        // The table has no function the reader doesn't know, and only Excel 2007's aren't written.
        var functions = EveryFunction.SelectMany(f => System.Text.RegularExpressions.Regex.Matches(f, "[A-Z0-9]+(?=\\()").Select(m => m.Value)).ToHashSet();
        Assert.True(functions.Count > 115);
    }

    [Fact]
    public void Long_results_and_crowded_rows_in_xls()
    {
        var book = new Workbook { Sheets = { new Worksheet("S") } };
        var sheet = book.Sheets[0];
        string[] texts = [new('x', 15_000), string.Concat(Enumerable.Repeat("한글", 5_000)), new('y', 8_221), new('z', 8_222)];
        for (var i = 0; i < texts.Length; i++)
        {
            sheet.Set(i, 0, new SheetCell(texts[i], CellStyle.Default));
            SheetFormulas.Add(book, sheet, i, 0, new SheetFormula("B1&\"\"", i, 0), CellStyle.Default);
        }
        // More bytes than a row's place in the file can count.
        for (var column = 0; column < 200; column++)
        {
            sheet.Set(9, column, new SheetCell(new string('w', 300) + column, CellStyle.Default));
            SheetFormulas.Add(book, sheet, 9, column, new SheetFormula("A1&\"\"", 9, column), CellStyle.Default);
        }

        var back = ReadWhole(Save(book, "xls"));

        Assert.Equal(texts, Enumerable.Range(0, 4).Select(r => back.Sheets[0].Get(r, 0)!.Text));
        Assert.InRange(back.Sheets[0].Formulas.Count, 4 + 50, 4 + 100);
        Assert.Equal(204 - back.Sheets[0].Formulas.Count, book.LeftOut["formulas"]);
        Assert.Equal(new string('w', 300) + 199, back.Sheets[0].Get(9, 199)!.Text);
    }

    [Fact]
    public void Array_formulas_have_their_cells_for_themselves_in_xls()
    {
        var book = new Workbook { Sheets = { new Worksheet("S") } };
        var sheet = book.Sheets[0];
        void Array(string text, string range)
        {
            var cells = At(range);
            SheetFormulas.Add(book, sheet, cells.Top, cells.Left, new SheetFormula(text, cells.Top, cells.Left) { Array = cells }, CellStyle.Default);
        }
        Array("A1:B2*2", "D1:E2");
        Array("A1:B2*3", "E2:F3"); // in the one before, which stays values
        Array("SUM(A1:A2*B1:B2)", "H1");
        Array("A1:A3", "J1:J70000");
        Array("A1:IV1", "A9:IV400");
        sheet.Set(0, 3, new SheetCell("8", CellStyle.Default, IsNumber: true) { Value = 8 });

        var back = ReadWhole(Save(book, "xls"));

        Assert.Equal(["H1=SUM(A1:A2*B1:B2) " + At("H1"), "E2=A1:B2*3 " + At("E2:F3")], Written(back));
        Assert.Equal(3, book.LeftOut["formulas"]);
        Assert.Equal("8", back.Sheets[0].Get(0, 3)!.Text);
    }

    [Fact]
    public void Damaged_arrays_of_an_xls_are_no_formulas()
    {
        var file = new BiffBuilder(8);
        var sheet = file.Sheet("S").Number(0, 0, 2);
        BiffSheet Formula(int row, byte[] tokens, params byte[] extra) => sheet.Record(0x0006,
            [.. BiffBuilder.U16(row), .. BiffBuilder.U16(1), 0, 0, .. BitConverter.GetBytes(1.0), 0, 0, 0, 0, 0, 0, .. BiffBuilder.U16(tokens.Length), .. tokens, .. extra]);
        byte[] array = [0x60, 0, 0, 0, 0, 0, 0, 0, 0x42, 1, 4, 0];
        Formula(0, array);
        Formula(1, array, 0xFF, 0xFF, 0xFF, 1, 0, 0); // 16,777,216 values, of which a part of one is there
        Formula(2, array, 0, 0, 0, 2, 0xFF, 0xFF, 1, 0x41); // a text of 65,535 characters
        Formula(3, array, 0, 0, 0, 0x10, 0x2A, 0, 0, 0, 0, 0, 0, 0); // an error
        Formula(4, [0x60, 0, 0], 0, 0, 0);
        Formula(5, [0x01, 5, 0, 1, 0]);
        sheet.Record(0x0221, [5, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0x1E, 1, 0]); // ends before it starts
        Formula(6, [0x01, 6, 0, 1, 0]);
        sheet.Record(0x0221, [6, 0, 7, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0x1E, 1, 0]);
        Formula(7, [0x01, 6, 0, 1, 0]);
        Formula(8, [0x01, 8, 0, 1, 0]);
        sheet.Record(0x0221, [8, 0]);
        Formula(9, array, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0x40, 4, 0, 0, 0, 0, 0, 0, 0, 0);
        var book = ReadWhole(file.Save(Path.Combine(fx.NewFolder(), "book.xls")));

        Assert.Equal(["B10=SUM({2,FALSE})"], Written(book));
        Assert.Equal(9, book.LeftOut["formulas"]);
        Assert.Equal("1", book.Sheets[0].Get(5, 1)!.Text);
    }

    [Fact]
    public async Task An_xls_with_formulas_has_no_notice_of_them()
    {
        Assert.Equal([new("notice.sheets_left_out.formulas", 3)], (await Convert(FormulaBook(), "xls"))!.Parts);
        var book = new Workbook { Sheets = { new Worksheet("S") { PageSetup = new SheetPageSetup() } } };
        book.Sheets[0].Set(0, 0, new SheetCell("2", CellStyle.Default, IsNumber: true) { Value = 2 });
        SheetFormulas.Add(book, book.Sheets[0], 0, 0, new SheetFormula("1+1", 0, 0), CellStyle.Default);
        Assert.Null(await Convert(Save(book, "xlsx"), "xls"));
    }
}
