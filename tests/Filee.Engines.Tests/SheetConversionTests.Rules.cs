// Spreadsheet → spreadsheet: conditional formats and sparklines. A rule is kept when the cells look the same after the
// way through a file: what ConditionalFormatting makes of the cells is compared, so a rule may be put another way.

using System.IO.Compression;
using System.Text;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    private static readonly DateTime Now = new(2026, 11, 21, 15, 0, 0);

    /// <summary>Numbers, texts, an error, blanks and days around <see cref="Now"/>, with a second sheet to point to.</summary>
    private static Workbook RuleBook(params ConditionalFormat[] rules)
    {
        var book = new Workbook();
        var sheet = new Worksheet("Rules & more");
        var other = new Worksheet("Bob's");
        for (var row = 0; row < 12; row++)
        {
            sheet.Set(row, 0, Number(row - 4));
            sheet.Set(row, 1, Number(row % 5 * 10));
            var day = Now.Date.AddDays((row - 5) * 4).ToOADate();
            sheet.Set(row, 3, new SheetCell("day", CellStyle.Default, IsNumber: true) { Value = day, NumberFormat = "yyyy-mm-dd" });
            other.Set(row, 0, Number(row * 2));
        }
        string[] texts = ["alpha", "say \"beta\"", "beta & <gamma>", "", "  ", "betas", "ALPHA", "x"];
        for (var row = 0; row < texts.Length; row++)
            sheet.Set(row, 2, new SheetCell(texts[row], CellStyle.Default));
        sheet.Set(8, 2, new SheetCell("#N/A", CellStyle.Default) { IsError = true });
        book.Sheets.Add(sheet);
        book.Sheets.Add(other);
        book.Names["Limit"] = "'Bob''s'!$A$4";
        sheet.ConditionalFormats.AddRange(rules);
        return book;

        static SheetCell Number(double value) => new(value.ToString("0", System.Globalization.CultureInfo.InvariantCulture), CellStyle.Default, IsNumber: true) { Value = value };
    }

    private static readonly DifferentialStyle Alarm = new() { Fill = "#FFC7CE", Color = "#9C0006", Bold = true };

    private static ConditionalFormat Of(string type, string cells, params string[] formulas) =>
        new([.. cells.Split(' ').Select(c => CellRange.Parse(c)!.Value)], type, 1) { Formulas = formulas, Style = Alarm };

    /// <summary>The text of every part of a package.</summary>
    private static string Whole(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return string.Concat(zip.Entries.Select(e => Part(zip, e.FullName)));
    }

    /// <summary>What the rules of the first sheet make of its cells, as text, and how many aren't applied.</summary>
    private static string Looks(Workbook book)
    {
        var look = new ConditionalFormatting(book.Sheets[0], book, Now).Evaluate(new CellRange(0, 0, 19, 5));
        static string Style(CellStyle s) => $"{s.Fill} {s.Color} {s.Bold} {s.Italic} {s.Underline} {s.Strike} {s.Left} {s.Right} {s.Top} {s.Bottom} {s.Gradient?.Stops.Count}";
        return string.Join('\n', look.Styles.Select(s => $"{s.Key} {Style(s.Value)}")
            .Concat(look.Bars.Select(b => (b.Key, Bar: b.Value with { Bar = b.Value.Bar with { RightToLeft = b.Value.Bar.RightToLeft == true, Negative = b.Value.Bar.Negative ?? b.Value.Bar.Color, AxisColor = b.Value.Axis is null ? null : b.Value.Bar.AxisColor } })).Select(b => $"{b.Key} bar {b.Bar}")).Concat(look.Icons.Select(i => $"{i.Key} icon {i.Value}")).Concat(look.WithoutValue.Select(w => $"{w} hidden"))
            .Concat(look.Cells.Select(c => $"{c.Key} shows {c.Value.Text}")).Order(StringComparer.Ordinal).Append($"left out {look.LeftOut}"));
    }

    private static readonly Dictionary<string, ConditionalFormat> Rules = new()
    {
        ["greater"] = Of("cellIs", "A1:A12", "3") with { Operator = "greaterThan" },
        ["between"] = Of("cellIs", "A1:B12", "-1", "$B$2") with { Operator = "between" },
        ["not between"] = Of("cellIs", "A1:B12", "0", "4+1") with { Operator = "notBetween" },
        ["not equal text"] = Of("cellIs", "C1:C8", "\"x\"") with { Operator = "notEqual" },
        ["relative formula"] = Of("expression", "A2:B12 D3:D5", "AND($A2>0,MOD(ROW(A2),2)=0)"),
        ["base elsewhere"] = Of("expression", "B3:B12", "A1>2") with { Base = (0, 0) },
        ["contains"] = Of("containsText", "C1:C12") with { Text = "beta" },
        ["contains quotes"] = Of("containsText", "C1:C12") with { Text = "\"beta\"" },
        ["contains not"] = Of("notContainsText", "C1:C8") with { Text = "& <gamma" },
        ["begins"] = Of("beginsWith", "C1:C12") with { Text = "beta" },
        ["ends"] = Of("endsWith", "C1:C12") with { Text = "pha" },
        ["blanks"] = Of("containsBlanks", "C1:C12"),
        ["no blanks"] = Of("notContainsBlanks", "C1:C8"),
        ["errors"] = Of("containsErrors", "C1:C12"),
        ["no errors"] = Of("notContainsErrors", "C1:C12"),
        ["duplicates"] = Of("duplicateValues", "A1:B12"),
        ["unique"] = Of("uniqueValues", "A1:B12"),
        ["top"] = Of("top10", "A1:A12") with { Rank = 3 },
        ["bottom percent"] = Of("top10", "A1:A12") with { Rank = 25, Percent = true, Bottom = true },
        ["above average"] = Of("aboveAverage", "A1:A12"),
        ["below or equal average"] = Of("aboveAverage", "A1:A12") with { AboveAverage = false, EqualAverage = true },
        ["today"] = Of("timePeriod", "D1:D12") with { Period = "today" },
        ["last 7 days"] = Of("timePeriod", "D1:D12") with { Period = "last7Days" },
        ["next week"] = Of("timePeriod", "D1:D12") with { Period = "nextWeek" },
        ["this month"] = Of("timePeriod", "D1:D12") with { Period = "thisMonth" },
        ["scale"] = Of("colorScale", "A1:A12") with { Style = null, Scale = [new("min", 0, "#F8696B"), new("percentile", 50, "#FFEB84"), new("max", 0, "#63BE7B")] },
        ["scale of numbers"] = Of("colorScale", "A1:A12") with { Style = null, Scale = [new("num", -2.5, "#FFFFFF"), new("percent", 80, "#112233")] },
        ["bar"] = Of("dataBar", "B1:B12") with { Style = null, Bar = new DataBar(new("min", 0), new("max", 0), "#638EC6") },
        ["icons"] = Of("iconSet", "A1:A12") with { Style = null, Icons = new IconSet("3TrafficLights1", [new("percent", 0), new("percent", 33), new("num", 5)]) { Reverse = true, ShowValue = false } },
        ["icons above"] = Of("iconSet", "A1:A12") with { Style = null, Icons = new IconSet("3Arrows", [new("percent", 0), new("num", 2) { OrEqual = false }, new("num", 5) { OrEqual = false }]) },
        ["five icons"] = Of("iconSet", "A1:A12") with { Style = null, Icons = new IconSet("5Quarters", [new("percent", 0), new("percent", 20), new("percent", 40), new("percent", 60), new("percentile", 80)]) },
    };

    /// <summary>Rules that Excel 97–2003 has no place for.</summary>
    private static readonly Dictionary<string, ConditionalFormat> LaterRules = new()
    {
        ["another sheet"] = Of("cellIs", "A1:A12", "'Bob''s'!$A$3") with { Operator = "greaterThan" },
        ["a name"] = Of("expression", "A1:A12", "A1>Limit-3"),
        ["later bar"] = Of("dataBar", "A1:A12") with
        {
            Style = null,
            Bar = new DataBar(new("autoMin", 0), new("autoMax", 0), "#638EC6") { MinLength = 0, MaxLength = 100, Gradient = false, Negative = "#FF0000", Axis = DataBarAxis.Automatic, AxisColor = "#000000" },
        },
        ["middle bar"] = Of("dataBar", "A1:A12") with
        {
            Style = null,
            Bar = new DataBar(new("num", -4), new("percent", 90), "#638EC6") { MinLength = 0, MaxLength = 100, Negative = "#FF0000", Axis = DataBarAxis.Middle, AxisColor = "#336699", ShowValue = false },
        },
        ["stars"] = Of("iconSet", "A1:A12") with { Style = null, Icons = new IconSet("3Stars", [new("percent", 0), new("percent", 33), new("percent", 67)]) },
        ["own icons"] = Of("iconSet", "A1:A12") with
        {
            Style = null,
            Icons = new IconSet("3Arrows", [new("percent", 0), new("num", 1), new("num", 5)]) { Custom = [("3Flags", 0), (ConditionalIcons.None, 0), ("5Boxes", 4)] },
        },
    };

    public static TheoryData<string, string> KeptRules()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Rules.Keys.Concat(LaterRules.Keys))
        {
            data.Add(name, "xlsx");
            if (Rules.ContainsKey(name))
                data.Add(name, "xls");
            if (name != "icons above")
                data.Add(name, "ods");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(KeptRules))]
    public void A_rule_gives_the_same_look(string name, string format)
    {
        var book = RuleBook(Rules.GetValueOrDefault(name) ?? LaterRules[name]);
        // An error without a formula is a text in OpenDocument.
        if (format == "ods")
            book.Sheets[0].Formulas[(8, 2)] = new SheetFormula("NA()", 8, 2);
        else
            book.Sheets[0].Set(9, 2, new SheetCell("#DIV/0!", CellStyle.Default) { IsError = true });
        var before = Looks(book);
        Assert.EndsWith("left out 0", before);
        Assert.Contains('\n', before);

        var back = ReadWhole(Save(book, format));

        Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
        Assert.Equal(before, Looks(back));
        Assert.Single(back.Sheets[0].ConditionalFormats);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void What_a_rule_changes_is_kept(string format)
    {
        var line = new CellBorder("thin", "#0000FF");
        var book = RuleBook(
            Of("cellIs", "A1:A12", "3") with
            {
                Operator = "greaterThan",
                Style = new DifferentialStyle { Italic = true, Bold = false, Strike = true, Underline = true, DoubleUnderline = true, NumberFormat = "0.00", Left = line, Right = line, Top = line, Bottom = line },
            },
            Of("cellIs", "B1:B12", "3") with { Operator = "lessThan", Priority = 2, Style = new DifferentialStyle { Underline = false, Fill = "#00FF00" } });
        var before = Looks(book);

        var back = ReadWhole(Save(book, format));

        Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
        Assert.Equal(before, Looks(back));
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Rules_that_stop_others_still_do(string format)
    {
        ConditionalFormat Rule(int priority, string over, DifferentialStyle style, bool stop = false, int group = 0) =>
            Of("cellIs", "A1:A12", over) with { Operator = "greaterThan", Priority = priority, Style = style, StopIfTrue = stop, Group = group };
        // By priority, not by place; the first stops the second, and the third adds to both.
        var excel = RuleBook(
            Rule(3, "-3", new DifferentialStyle { Italic = true }),
            Rule(1, "5", new DifferentialStyle { Fill = "#FF0000" }, stop: true),
            Rule(2, "2", new DifferentialStyle { Bold = true }));
        if (format != "ods") // Calc has one look for a cell of a list, so rules there don't stop those of other lists
            Assert.Equal(Looks(excel), Looks(ReadWhole(Save(excel, format))));

        // OpenDocument's lists: only the first that holds counts.
        var list = RuleBook(
            Rule(1, "5", new DifferentialStyle { Fill = "#FF0000" }, group: 7),
            Rule(2, "2", new DifferentialStyle { Bold = true }, group: 7),
            Rule(3, "0", new DifferentialStyle { Bold = true, Italic = true }, group: 7));
        Assert.Equal(Looks(list), Looks(ReadWhole(Save(list, format))));
    }

    [Theory]
    [InlineData("xlsx", 5)]
    [InlineData("xls", 7)]
    [InlineData("ods", 7)]
    public void Rules_a_format_does_not_have_are_counted(string format, int lost)
    {
        var book = RuleBook(
            Of(ConditionalFormat.Unread, "A1:A2"),
            Of("expression", "A1:A2", "WEBSERVICE(\"http://example.com\")=1"),
            Of("expression", "A1:A2", "[Other.xlsx]S!A1=1"),
            Of("cellIs", "A1:A2", "cmd|'/c calc'!A1") with { Operator = "equal" },
            Of("iconSet", "A1:A2") with { Style = null, Icons = new IconSet("3Unknown", [new("percent", 0), new("percent", 33), new("percent", 67)]) },
            // Excel's only.
            Of("aboveAverage", "A1:A2") with { StdDev = 1 },
            Of("expression", "A1:A2", "A1>0") with { Style = new DifferentialStyle { Fill = "#FF0000", Gradient = new CellGradient(90, [(0, "#FF0000"), (1, "#0000FF")]) } },
            // Changes nothing, so nothing is lost.
            Of("expression", "A1:A2", "INFO(\"x\")=1") with { Style = null });

        var path = Save(book, format);

        Assert.Equal([new("notice.renderer_left_out.conditional_formats", lost)], SpreadsheetConverter.NotKept(book, format, 0)!.Parts);
        var text = format == "xls" ? Encoding.Latin1.GetString(File.ReadAllBytes(path)) : Whole(path);
        Assert.DoesNotContain("WEBSERVICE", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cmd", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Other.xlsx", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Damaged_rules_do_not_break_the_file(string format)
    {
        var book = RuleBook(
            Of("cellIs", "A1:A2") with { Operator = "between" },
            Of("cellIs", "A1:A2", "1") with { Operator = "\"/><x>" },
            Of("top10", "A1:A2") with { Rank = -5 },
            Of("aboveAverage", "A1:A2") with { StdDev = 99 },
            Of("containsText", "A1:A2") with { Text = new string('x', 5000) },
            Of("containsText", "A1:A2") with { Text = "a\u0001b" },
            Of("timePeriod", "A1:A2") with { Period = "\"<" },
            Of("colorScale", "A1:A2") with { Scale = [new("num", double.NaN, "#000000"), new("num", double.PositiveInfinity, "#000000")] },
            Of("colorScale", "A1:A2") with { Scale = [new("min", 0, "#000000")] },
            Of("dataBar", "A1:A2"),
            Of("dataBar", "A1:A2") with { Bar = new DataBar(new("num", double.NaN), new("what", 0), "#000000") { MinLength = double.NaN, MaxLength = 1e9 } },
            Of("iconSet", "A1:A2") with { Icons = new IconSet("3Arrows", []) },
            Of("iconSet", "A1:A2") with { Icons = new IconSet("3Arrows", [new("num", 0), new("num", 1), new("num", 2)]) { Custom = [("3Flags", 9), ("3Flags", -1), ("x", 0)] } },
            Of("expression", "A1:A2", "") with { Style = new DifferentialStyle { NumberFormat = new string('0', 9000) } },
            new ConditionalFormat([new CellRange(-5, -5, -1, -1), new CellRange(0, 0, int.MaxValue, int.MaxValue)], "duplicateValues", int.MinValue) { Style = Alarm });
        for (var i = 0; i < 300; i++)
            book.Sheets[0].Sparklines.Add(new Sparkline(i - 5, i, new SparklineGroup(SparklineType.Line) { Weight = double.NaN, Min = double.NaN, Max = double.NegativeInfinity, MinType = SparklineEnd.Custom, MaxType = SparklineEnd.Custom, ByDate = true, Dates = "nonsense(" }, i % 2 == 0 ? "A1:A5" : "]["));

        ReadWhole(Save(book, format));

        Assert.True(book.LeftOut.GetValueOrDefault("conditional_formats") >= 9);
        Assert.True(book.LeftOut.GetValueOrDefault("sparklines") >= 150);
    }

    /// <summary>Rules only later Excels have: an XLS gets what Excel 2007 had of them, or nothing, and says so.</summary>
    [Fact]
    public void Later_rules_are_counted_in_an_xls()
    {
        var book = RuleBook([.. LaterRules.Values]);

        var back = ReadWhole(Save(book, "xls"));

        Assert.Equal(["dataBar", "dataBar"], back.Sheets[0].ConditionalFormats.Select(r => r.Type));
        Assert.Equal([new("notice.renderer_left_out.conditional_formats", LaterRules.Count)], SpreadsheetConverter.NotKept(book, "xls", 0)!.Parts);
    }

    /// <summary>A rule's formula as tokens and back, with the brackets it needs, in the classes functions take.</summary>
    [Theory]
    [InlineData("(A1+2)*3-B2^2", null)]
    [InlineData("-(A1+1)%", null)]
    [InlineData("IF($A1>0,SUM($A$1:A1),\"no \"\"way\"\"\")&\"한\"", null)]
    [InlineData("INDEX($A:$C,MATCH(A1,$A:$A,0),2)=TRUE", null)]
    [InlineData("COUNTIF($A$1:$B$9,A1)>1.5", null)]
    [InlineData("A1-(B1-C1)", null)]
    [InlineData("OR(A1=\"\",ISNA(A1),A1=#N/A)", null)]
    [InlineData("A1:B2>1", "")]
    [InlineData("IFERROR(A1,1)", "")]
    [InlineData("Sheet2!A1=1", "")]
    [InlineData("SomeName=1", "")]
    [InlineData("$A$70000=1", "")]
    [InlineData("$IW$1=1", "")]
    public void A_rules_formula_in_tokens(string formula, string? tokensOrNone)
    {
        var tokens = FormulaTokenWriter.Write(formula, (0, 0));
        if (tokensOrNone == "")
        {
            Assert.Null(tokens);
            return;
        }
        Assert.Equal(formula, new FormulaTokens(true, (0, 0)).Text(tokens));
        // For the cell two rows down and one to the right the relative references move along.
        Assert.Equal(formula.Replace("A1+1", "B3+1"), formula.StartsWith("-(") ? new FormulaTokens(true, (2, 1)).Text(tokens) : formula);
    }

    [Theory]
    [InlineData("xlsx", 0)]
    [InlineData("ods", 1)]
    public void Sparklines_are_kept(string format, int lost)
    {
        var book = RuleBook();
        var sheet = book.Sheets[0];
        var line = new SparklineGroup(SparklineType.Line)
        {
            Color = "#112233",
            Markers = "#445566",
            High = "#00FF00",
            Low = "#FF0000",
            First = "#010203",
            Last = "#040506",
            Negative = "#777777",
            Axis = "#000000",
            Weight = 2.25,
            Blanks = SparklineBlanks.Span,
            Hidden = true,
            MinType = SparklineEnd.Group,
            MaxType = SparklineEnd.Custom,
            Max = 12.5,
        };
        var columns = new SparklineGroup(SparklineType.Column) { Color = "#ABCDEF", Blanks = SparklineBlanks.Gap, RightToLeft = true };
        var dated = new SparklineGroup(SparklineType.WinLoss) { ByDate = true, Dates = "D1:D12" };
        sheet.Sparklines.AddRange([
            new Sparkline(0, 5, line, "A1:A12"), new Sparkline(1, 5, line, "'Bob''s'!A1:A12"), new Sparkline(2, 5, columns, "$B$1:$B$12"), new Sparkline(3, 5, dated, "'Rules & more'!A1:A12"),
        ]);

        var back = ReadWhole(Save(book, format)).Sheets[0].Sparklines;

        var expected = new[] { line, line, columns, format == "xlsx" ? dated with { Dates = "'Rules & more'!D1:D12" } : dated with { ByDate = false, Dates = null } };
        Assert.Equal(expected, back.Select(s => s.Group));
        Assert.Equal([(0, 5), (1, 5), (2, 5), (3, 5)], back.Select(s => (s.Row, s.Column)));
        Assert.Equal(["'Rules & more'!A1:A12", "'Bob''s'!A1:A12", "'Rules & more'!B1:B12", "'Rules & more'!A1:A12"], back.Select(s => s.Source));
        Assert.Equal(lost, book.LeftOut.GetValueOrDefault("sparklines"));
    }
}
