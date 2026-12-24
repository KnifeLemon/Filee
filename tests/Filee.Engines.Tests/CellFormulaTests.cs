// The formulas of conditional formats: how CellFormula reads them, what CellFormulaEvaluator makes of them, and how
// FormulaTokens puts the parsed formulas of XLS and XLSB into words.

using System.Globalization;
using System.Text;
using Filee.Engines.Office.Sheets;
using static Filee.Engines.Tests.XlsbBuilder;

namespace Filee.Engines.Tests;

public sealed class CellFormulaTests
{
    /// <summary>
    /// A: 1 2 3 2 (A5 empty); B: "Alpha" "beta 12" "" (a formula's) TRUE #N/A; C: 7 and the text "7"; D: 20, 21 and
    /// 22 November 2026 and 31 January 2026. F1:G4 has the grades F, C, B and A from 0, 50, 70 and 90 on (H1:H4 empty), J the
    /// falling numbers 9 7 5 5, K sorted text. A second sheet "It's" has 5 and "beta 12" in A1:A2.
    /// </summary>
    private static Workbook Book()
    {
        var book = new Workbook();
        var sheet = new Worksheet("Data");
        static SheetCell Number(double value) => new(value.ToString(CultureInfo.InvariantCulture), CellStyle.Default, IsNumber: true) { Value = value };
        static SheetCell Text(string text) => new(text, CellStyle.Default);
        foreach (var (row, value) in new[] { 1.0, 2, 3, 2 }.Index())
            sheet.Set(row, 0, Number(value));
        sheet.Set(0, 1, Text("Alpha"));
        sheet.Set(1, 1, Text("beta 12"));
        sheet.EmptyTexts.Add((2, 1));
        sheet.Set(3, 1, new SheetCell("TRUE", CellStyle.Default) { Value = 1, IsBoolean = true });
        sheet.Set(4, 1, new SheetCell("#N/A", CellStyle.Default) { IsError = true });
        sheet.Set(0, 2, Number(7));
        sheet.Set(1, 2, Text("7"));
        foreach (var (row, day) in new[] { new DateTime(2026, 11, 20), new DateTime(2026, 11, 21), new DateTime(2026, 11, 22), new DateTime(2026, 1, 31) }.Index())
            sheet.Set(row, 3, Number(NumberFormatter.ToSerial(day)));
        foreach (var (row, (from, grade)) in new[] { (0.0, "F"), (50, "C"), (70, "B"), (90, "A") }.Index())
        {
            sheet.Set(row, 5, Number(from));
            sheet.Set(row, 6, Text(grade));
        }
        foreach (var (row, value) in new[] { 9.0, 7, 5, 5 }.Index())
            sheet.Set(row, 9, Number(value));
        foreach (var (row, text) in new[] { "Apple", "Banana", "cherry" }.Index())
            sheet.Set(row, 10, Text(text));
        book.Sheets.Add(sheet);
        var other = new Worksheet("It's");
        other.Set(0, 0, Number(5));
        other.Set(1, 0, Text("beta 12"));
        book.FormulaSheets.Add(other);
        book.Names["Limit"] = "Data!$A$3";
        book.Names["Moving"] = "Data!A3";
        return book;
    }

    /// <summary>The formula for a cell (written for A1) as text; "?" when it isn't worked out.</summary>
    private static string Of(string formula, int row = 0, int column = 0, CancellationToken cancellationToken = default)
    {
        var book = Book();
        var sheet = book.Sheets[0];
        var evaluator = new CellFormulaEvaluator(sheet, new Lazy<SheetIndex>(() => new SheetIndex(sheet)),
            name => book.FormulaSheets.Find(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)), new DateTime(2026, 11, 21, 18, 0, 0), cancellationToken);
        if (CellFormula.Parse(formula, (0, 0), book.Names.GetValueOrDefault) is not { } node || !evaluator.Knows(node))
            return "?";
        try
        {
            return evaluator.Evaluate(node, row, column).AsText();
        }
        catch (FormulaNotWorkedOutException)
        {
            return "?";
        }
    }

    [Theory]
    // Operators: the closest first, signs before ^, percent after its number.
    [InlineData("=1+2*3^2", "19")]
    [InlineData("-2^2", "4")]
    [InlineData("50%*4", "2")]
    [InlineData("(1+2)*3-4/2", "7")]
    [InlineData("1&2+3&\"a\"\"b\"", "15a\"b")]
    [InlineData("1<2=TRUE", "TRUE")]
    [InlineData("0.1+0.2=0.3", "TRUE")]
    [InlineData("1-0.9-0.1=0", "TRUE")]
    [InlineData("1/0", "#DIV/0!")]
    [InlineData("\"abc\"=\"ABC\"", "TRUE")]
    [InlineData("\"a\">999", "TRUE")]
    [InlineData("TRUE>\"z\"", "TRUE")]
    [InlineData("\"3\"+1", "4")]
    [InlineData("\"x\"+1", "#VALUE!")]
    [InlineData("\"3/4\"+1", "?")] // a date in some languages
    // Cells: empty ones are 0 and no text; other sheets; names.
    [InlineData("A5=0", "TRUE")]
    [InlineData("A5=\"\"", "TRUE")]
    [InlineData("B3=\"\"", "TRUE")]
    [InlineData("B3=0", "FALSE")]
    [InlineData("$A$2+A3", "5")]
    [InlineData("Data!A3*'It''s'!A1", "15")]
    [InlineData("B2='It''s'!$A$2", "TRUE")]
    [InlineData("Limit+1", "4")]
    [InlineData("Moving+1", "?")]
    [InlineData("Missing!A1", "?")]
    [InlineData("[1]Data!A1", "?")]
    [InlineData("B5+1", "#N/A")]
    // Conditions and kinds.
    [InlineData("AND(A1=1,B1=\"alpha\")", "TRUE")]
    [InlineData("OR(A1:A4)", "TRUE")]
    [InlineData("AND(B1)", "#VALUE!")]
    [InlineData("NOT(A5)", "TRUE")]
    [InlineData("IF(A1>1,\"x\",IF(A2=2,\"y\"))", "y")]
    [InlineData("IF(A1>1,1)", "FALSE")]
    [InlineData("IFERROR(B5,\"none\")", "none")]
    [InlineData("ISBLANK(A5)", "TRUE")]
    [InlineData("ISBLANK(B3)", "FALSE")]
    [InlineData("ISNUMBER(C2)", "FALSE")]
    [InlineData("ISTEXT(B1)", "TRUE")]
    [InlineData("ISERROR(B5)", "TRUE")]
    [InlineData("ISNA(B5)", "TRUE")]
    [InlineData("ISERR(B5)", "FALSE")]
    [InlineData("ISLOGICAL(B4)", "TRUE")]
    [InlineData("ISODD(3)", "TRUE")]
    [InlineData("ISEVEN(-3)", "FALSE")]
    // Text.
    [InlineData("LEN(B2)", "7")]
    [InlineData("LEFT(B2,4)&RIGHT(B2,2)&MID(B2,2,3)", "beta12eta")]
    [InlineData("LEFT(B2)", "b")]
    [InlineData("SEARCH(\"LP\",B1)", "2")]
    [InlineData("SEARCH(\"a?p*a\",B1)", "1")]
    [InlineData("SEARCH(\"~?\",\"what?\")", "5")]
    [InlineData("FIND(\"a\",B1)", "5")]
    [InlineData("FIND(\"a\",B1,6)", "#VALUE!")]
    [InlineData("NOT(ISERROR(SEARCH(\"zz\",B1)))", "FALSE")]
    [InlineData("TRIM(\"  a   b \")", "a b")]
    [InlineData("EXACT(\"a\",\"A\")", "FALSE")]
    [InlineData("UPPER(B1)&LOWER(B1)", "ALPHAalpha")]
    // Numbers.
    [InlineData("MOD(-1,3)", "2")]
    [InlineData("MOD(ROW(),2)", "1")]
    [InlineData("COLUMN(C4)*10+ROW(C4)", "34")]
    [InlineData("ABS(-2.5)", "2.5")]
    [InlineData("INT(-2.5)", "-3")]
    [InlineData("ROUND(2.5,0)", "3")]
    [InlineData("ROUND(-1.005,2)", "-1.01")]
    [InlineData("ROUND(1234,-2)", "1200")]
    [InlineData("ROUNDUP(2.01,1)", "2.1")]
    [InlineData("ROUNDDOWN(-2.09,1)", "-2")]
    [InlineData("FLOOR(0.3,0.1)*10", "3")]
    // Ranges.
    [InlineData("SUM(A1:A4,B4,10)", "18")]
    [InlineData("AVERAGE($A$1:$A$4)", "2")]
    [InlineData("MIN(A:A)*100+MAX(A:A)", "103")]
    [InlineData("COUNT(A1:C5)", "5")]
    [InlineData("COUNTA(A1:C5)", "11")]
    [InlineData("COUNTBLANK(A1:C5)", "5")]
    [InlineData("SUM(B1:B5)", "#N/A")]
    [InlineData("LARGE(A1:A4,2)-SMALL(A1:A4,1)", "1")]
    [InlineData("LARGE(A1:A4,9)", "#NUM!")]
    [InlineData("COUNTIF($A$1:$A$5,A2)", "2")]
    [InlineData("COUNTIF(A:A,\">1\")", "3")]
    [InlineData("COUNTIF(A1:A5,\"<>2\")", "3")]
    [InlineData("COUNTIF(C1:C2,7)", "2")]
    [InlineData("COUNTIF(B1:B5,\"*a\")", "1")]
    [InlineData("COUNTIF(B1:B5,\"b*\")", "1")]
    [InlineData("COUNTIF(B1:B5,\"\")", "1")]
    [InlineData("COUNTIFS(A1:A5,2,B1:B5,\"beta*\")", "1")]
    [InlineData("COUNTIFS(A1:A5,2,B1:B4,1)", "#VALUE!")]
    [InlineData("MATCH(2,A1:A5,0)", "2")]
    [InlineData("ISNUMBER(MATCH(B2,'It''s'!A:A,0))", "TRUE")]
    [InlineData("MATCH(\"7\",C1:C2,0)", "2")]
    [InlineData("MATCH(9,A1:A5,0)", "#N/A")]
    // The nearest value, in sorted cells only.
    [InlineData("MATCH(75,F1:F4)", "3")]
    [InlineData("MATCH(75,F1:F4,1)*10+MATCH(75,F:F,TRUE)", "33")]
    [InlineData("MATCH(-1,F1:F4)", "#N/A")]
    [InlineData("MATCH(6,J1:J4,-1)", "2")]
    [InlineData("MATCH(5,J1:J4,-1)", "?")]
    [InlineData("MATCH(10,J1:J4,-1)", "#N/A")]
    [InlineData("MATCH(\"blue\",K1:K3)", "2")]
    [InlineData("MATCH(2,A1:A5)", "?")]
    [InlineData("MATCH(2,J1:J4)", "?")]
    [InlineData("MATCH(75,F1:F4,\"x\")", "#VALUE!")]
    // Tables.
    [InlineData("VLOOKUP(A1,A1:B4,2,0)", "Alpha")]
    [InlineData("VLOOKUP(60,F1:G4,2)", "C")]
    [InlineData("VLOOKUP(90,F1:G4,2,TRUE)&VLOOKUP(999,F:G,2)", "AA")]
    [InlineData("VLOOKUP(-1,F1:G4,2)", "#N/A")]
    [InlineData("VLOOKUP(70,F1:G4,2,FALSE)", "B")]
    [InlineData("VLOOKUP(71,F1:G4,2,)", "#N/A")]
    [InlineData("VLOOKUP(\"beta*\",B1:C2,2,0)", "7")]
    [InlineData("VLOOKUP(A5,F1:G4,2)", "F")]
    [InlineData("VLOOKUP(B5,F1:G4,2)", "#N/A")]
    [InlineData("VLOOKUP(1,F1:G4,3)", "#REF!")]
    [InlineData("VLOOKUP(1,F1:G4,0)", "#VALUE!")]
    [InlineData("VLOOKUP(2,A1:B4,2)", "?")]
    [InlineData("VLOOKUP(\"b\",B1:C5,2)", "?")] // a formula's empty text among them
    [InlineData("VLOOKUP(50,F1:H4,3)=\"\"", "TRUE")]
    [InlineData("ISBLANK(VLOOKUP(50,F1:H4,3))", "TRUE")]
    [InlineData("HLOOKUP(7,C1:D2,2,0)", "7")]
    [InlineData("HLOOKUP(10,A1:C2,2)", "7")]
    [InlineData("INDEX(G1:G4,3)&INDEX(F1:G4,2,2)&INDEX(A1:C1,3)", "BC7")]
    [InlineData("INDEX(G1:G4,MATCH(75,F1:F4))", "B")]
    [InlineData("INDEX(G1:G4,5)", "#REF!")]
    [InlineData("INDEX(G1:G4,-1)", "#VALUE!")]
    [InlineData("INDEX(F1:G4,0,1)", "?")]
    [InlineData("INDEX(F1:G4,2)", "?")]
    [InlineData("SUM(INDEX(F1:G4,2,1))", "?")]
    // Days: it is Saturday, 21 November 2026.
    [InlineData("D2=TODAY()", "TRUE")]
    [InlineData("NOW()-TODAY()", "0.75")]
    [InlineData("WEEKDAY(D2)*100+WEEKDAY(D2,2)*10+WEEKDAY(D2,3)", "765")]
    [InlineData("WEEKDAY(D3,11)&WEEKDAY(D3,16)&WEEKDAY(D3,17)", "721")]
    [InlineData("YEAR(D1)&\"-\"&MONTH(D1)&\"-\"&DAY(D1)", "2026-11-20")]
    [InlineData("DATE(2026,13,0)=DATE(2026,12,31)", "TRUE")]
    [InlineData("DATE(1900,1,1)", "1")]
    [InlineData("DAY(EDATE(D4,1))", "28")]
    [InlineData("EOMONTH(D4,1)-D4", "28")]
    // Not read: other functions, ranges as a single value, arrays, damage.
    [InlineData("CHOOSE(1,A1,A2)", "?")]
    [InlineData("VLOOKUP(A1,2,2,0)", "?")]
    [InlineData("A1:A4=2", "?")]
    [InlineData("SUM({1,2})", "?")]
    [InlineData("A1+", "?")]
    [InlineData("(A1", "?")]
    [InlineData("IF(A1)", "?")]
    [InlineData("\"open", "?")]
    [InlineData("", "?")]
    public void Formulas_are_worked_out_as_excel_does(string formula, string expected) =>
        Assert.Equal(expected, Of(formula, cancellationToken: TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("A1", 1, 0, "2")]
    [InlineData("$A1", 2, 5, "3")]
    [InlineData("A$1", 2, 0, "1")]
    [InlineData("ROW()*100+COLUMN()", 1, 2, "203")]
    [InlineData("COUNTIF($A$1:$A1,$A1)", 3, 0, "2")]
    [InlineData("COUNTIF($A$1:$A1,$A1)+COUNTIF($A$1:$A1,$A1)+COUNTIF($A$1:$A1,$A1)", 2, 0, "3")]
    [InlineData("MATCH($A1,$A$2:$A$4,0)*100+MATCH($A1,$A$2:$A$4,0)*10+MATCH($A1,$A$2:$A$4,0)", 2, 0, "222")]
    [InlineData("COUNTIFS($A$2:$A$4,2,$B$2:$B$4,TRUE)*10+COUNTIFS($A$2:$A$4,2,$B$2:$B$4,TRUE)", 0, 0, "11")]
    [InlineData("SUM($A1:$C1)", 0, 1, "8")]
    public void Relative_references_move_with_the_cell(string formula, int row, int column, string expected) =>
        Assert.Equal(expected, Of(formula, row, column, TestContext.Current.CancellationToken));

    [Fact]
    public void Hostile_formulas_are_bounded()
    {
        Assert.Equal("?", Of(new string('(', 5000) + "1" + new string(')', 5000), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("?", Of(string.Concat(Enumerable.Repeat("ABS(", 200)) + "1" + new string(')', 200), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("?", Of("1" + string.Concat(Enumerable.Repeat("+1", 4000)), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("?", Of(new string('9', 9000), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("2", Of(new string('-', 4000) + "2", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("#VALUE!", Of("\"" + new string('a', 8000) + "\"&" + "\"\"+1", cancellationToken: TestContext.Current.CancellationToken));

        // A name that stands for itself.
        Assert.Null(CellFormula.Parse("Loop", (0, 0), _ => "Loop+1"));

        // Comparing a growing range for every one of 100,000 cells costs more than a rule may: it is left out, alone.
        var sheet = new Worksheet("Data");
        for (var r = 0; r < 100_000; r++)
            sheet.Set(r, 0, new SheetCell("1", CellStyle.Default, IsNumber: true) { Value = r });
        sheet.ConditionalFormats.Add(new ConditionalFormat([new CellRange(0, 0, 99_999, 0)], "expression", 1)
        {
            Formulas = ["COUNTIF($A$1:$A1,\">\"&$A1)>1"],
            Style = new DifferentialStyle { Bold = true },
        });
        // Equal cells are looked up.
        sheet.ConditionalFormats.Add(new ConditionalFormat([new CellRange(0, 0, 99_999, 0)], "expression", 2)
        {
            Formulas = ["COUNTIF($A$1:$A1,$A1)=COUNTIF($A:$A,$A1)"],
            Style = new DifferentialStyle { Italic = true },
        });
        var look = new ConditionalFormatting(sheet, null, DateTime.Now, cancellationToken: TestContext.Current.CancellationToken).Evaluate(new CellRange(0, 0, 99_999, 0));
        Assert.Equal(1, look.LeftOut);
        Assert.Equal(100_000, look.Styles.Count);
        Assert.DoesNotContain(look.Styles.Values, s => s.Bold);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => new ConditionalFormatting(sheet, null, DateTime.Now, cancellationToken: cancelled.Token).Evaluate(new CellRange(0, 0, 9, 0)));
    }

    // ───────────────────────── Tokens ─────────────────────────

    private static string? Tokens(bool biff8, params byte[] rgce) =>
        new FormulaTokens(biff8, (4, 2), index => index == 0 ? "It's" : null, name => name == 1 ? "Limit" : null).Text(rgce);

    [Fact]
    public void Constants_are_put_into_words()
    {
        Assert.Equal("7", Tokens(false, 0x1E, 7, 0));
        Assert.Equal("-2.5", Tokens(false, [0x1F, .. F64(2.5), 0x13]));
        Assert.Equal("\"a\"\"b\"", Tokens(false, 0x17, 3, 0, (byte)'a', 0, (byte)'"', 0, (byte)'b', 0));
        Assert.Equal("\"ab\"", Tokens(true, 0x17, 2, 0, (byte)'a', (byte)'b'));
        Assert.Equal("\"가\"", Tokens(true, [0x17, 1, 1, .. Encoding.Unicode.GetBytes("가")]));
        Assert.Equal("TRUE", Tokens(false, 0x1D, 1));
        Assert.Equal("#N/A", Tokens(false, 0x1C, 0x2A));
        // Two values and no operator, a cut string, no number, nothing.
        Assert.Null(Tokens(false, 0x1E, 1, 0, 0x1E, 2, 0));
        Assert.Null(Tokens(false, 0x17, 200, 0, (byte)'a', 0));
        Assert.Null(Tokens(false, [0x1F, .. F64(double.NaN)]));
        Assert.Null(Tokens(false));
    }

    [Fact]
    public void References_and_functions_are_put_into_words()
    {
        // XLSB: offsets from C5 (column relative 0x4000, row relative 0x8000), places, whole columns, another sheet.
        Assert.Equal("$A5", Tokens(false, [0x4C, .. U32(0), .. U16(0x8000)]));
        Assert.Equal("B4", Tokens(false, [0x4C, .. U32(0xFFFFFFFF), .. U16(0xFFFF)]));
        Assert.Equal("$B$2:$C$9", Tokens(false, [0x25, .. U32(1), .. U32(8), .. U16(1), .. U16(2)]));
        Assert.Equal("$A:$A", Tokens(false, [0x25, .. U32(0), .. U32(1_048_575), .. U16(0), .. U16(0)]));
        Assert.Equal("$2:$2", Tokens(false, [0x25, .. U32(1), .. U32(1), .. U16(0), .. U16(16_383)]));
        Assert.Equal("'It''s'!$A$1", Tokens(false, [0x3A, .. U16(0), .. U32(0), .. U16(0)]));
        Assert.Null(Tokens(false, [0x3A, .. U16(9), .. U32(0), .. U16(0)]));
        Assert.Equal("Limit", Tokens(false, [0x23, .. U32(1)]));
        // XLS: a row in 16 bits, a column offset in 8.
        Assert.Equal("$A5", Tokens(true, [0x4C, .. U16(0), .. U16(0x8000)]));
        Assert.Equal("B4", Tokens(true, [0x4C, .. U16(0xFFFF), .. U16(0xC0FF)]));
        Assert.Equal("$A:$B", Tokens(true, [0x25, .. U16(0), .. U16(0xFFFF), .. U16(0), .. U16(1)]));
        Assert.Null(Tokens(true, [0x4C, .. U16(0xFF00), .. U16(0xC000)])); // above the first row

        // AND(MOD(ROW(),2)=0,A1<>"") with the jumps and spaces Excel leaves in, and COUNTIF.
        Assert.Equal("AND(MOD(ROW(),2)=0,A5<>\"\")", Tokens(false, [0x22, 0, .. U16(8), 0x1E, 2, 0, 0x41, .. U16(39), 0x1E, 0, 0, 0x0B,
            0x4C, .. U32(0), .. U16(0xFFFE), 0x19, 0x40, 0, 1, 0x17, 0, 0, 0x0E, 0x42, 2, .. U16(36)]));
        Assert.Equal("COUNTIF($A:$A,$A5)>1", Tokens(false, [0x25, .. U32(0), .. U32(1_048_575), .. U16(0), .. U16(0), 0x4C, .. U32(0), .. U16(0x8000),
            0x41, .. U16(346), 0x1E, 1, 0, 0x0D]));
        Assert.Equal("VLOOKUP(7,$F$1:$G$4,2,)", Tokens(true, [0x1E, 7, 0, 0x25, .. U16(0), .. U16(3), .. U16(5), .. U16(6), 0x1E, 2, 0, 0x16, 0x42, 4, .. U16(102)]));
        Assert.Equal("SUM($A$1)", Tokens(false, [0x24, .. U32(0), .. U16(0), 0x19, 0x10, 0, 0]));
        // Order is kept where the tokens say it without brackets: (1+2)*3, 1-(2-3).
        Assert.Equal("(1+2)*3", Tokens(false, 0x1E, 1, 0, 0x1E, 2, 0, 0x03, 0x1E, 3, 0, 0x05));
        Assert.Equal("1-(2-3)", Tokens(false, 0x1E, 1, 0, 0x1E, 2, 0, 0x1E, 3, 0, 0x04, 0x04));
        // A function that isn't read, one with fewer values than it takes, an array.
        Assert.Null(Tokens(false, [0x1E, 1, 0, 0x41, .. U16(101)]));
        Assert.Null(Tokens(false, [0x1E, 1, 0, 0x42, 5, .. U16(36)]));
        Assert.Null(Tokens(false, [0x20, .. new byte[14]]));
    }

    /// <summary>
    /// Long text costs what it takes to go through it: with every part of a formula counted as one, a few cells of
    /// Excel's longest text kept these busy for minutes before the limit on work stopped them.
    /// </summary>
    [Theory]
    [InlineData("LEN(UPPER(LOWER(UPPER(LOWER(A1)))))")]
    [InlineData("LEN(LEFT(A1,16000)&RIGHT(A1,16000))")]
    [InlineData("EXACT(TRIM(A1),A1)")]
    [InlineData("A1=A1")]
    public void Long_text_uses_up_the_work_of_a_rule(string formula)
    {
        var sheet = new Worksheet("Data");
        sheet.Set(0, 0, new SheetCell(new string('a', 32_767), CellStyle.Default));
        var evaluator = new CellFormulaEvaluator(sheet, new Lazy<SheetIndex>(() => new SheetIndex(sheet)), _ => null, new DateTime(2026, 11, 21), TestContext.Current.CancellationToken);
        var node = CellFormula.Parse(formula, (0, 0), _ => null)!;

        var times = 0;
        Assert.Throws<FormulaNotWorkedOutException>(() =>
        {
            for (; times < 10_000; times++)
                evaluator.Evaluate(node, 0, 0);
        });
        Assert.InRange(times, 100, 10_000);
    }
}
