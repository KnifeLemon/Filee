// Excel 2 to 2003 workbooks for the tests of Filee's reader, one for each thing the format has: built from records in
// code (BiffBuilder), as no version of Excel is at hand.

using System.Text;

namespace Filee.Engines.Tests;

internal static class XlsCases
{
    public static BiffBuilder Build(string name) => name switch
    {
        "every record, Excel 2" => Records(2),
        "every record, Excel 3" => Records(3),
        "every record, Excel 4" => Records(4),
        "every record, Excel 5" => Records(5),
        "every record, Excel 97" => Records(8),
        "shared strings" => SharedStrings(),
        "split strings" => SplitStrings(),
        "formula texts" => FormulaTexts(),
        "1904 dates" => Dates1904(),
        "sheets" => Sheets(),
        "merged cells" => Merged(),
        "number formats" => NumberFormats(),
        "old records in a new workbook" => OldRecords(),
        "Korean code page" => CodePage(949, "한글"),
        "Cyrillic code page" => CodePage(1251, "Привет"),
        "Macintosh code page" => CodePage(0x8000, "é"),
        "font character sets" => CharacterSets(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    /// <summary>Each kind of cell record the version has, with a date, a duration, a format with decimals and alignment.</summary>
    public static BiffBuilder Records(int version, BiffEncryption encryption = BiffEncryption.None)
    {
        var book = new BiffBuilder(version) { Encryption = encryption };
        book.Formats.AddRange(version <= 4
            ? [(0, "General"), (0, "0"), (0, "0.00"), (0, "yyyy\\-mm\\-dd"), (0, "[h]:mm")]
            : [(164, "yyyy\\-mm\\-dd"), (165, "[h]:mm")]);
        var date = book.Xf(version <= 4 ? 3 : 164);
        var duration = book.Xf(version <= 4 ? 4 : 165);
        var decimals = book.Xf(2);
        var right = book.Xf(0, 3);
        var sheet = book.Sheet("First");
        sheet.Dimension(0, 8, 0, 5);
        sheet.Number(0, 0, 1.5).Number(0, 1, 45123.25, date).Number(0, 2, 1.75, duration).Number(0, 3, 3.14159, decimals)
            .Label(1, 0, "héllo", right).Bool(1, 1, true).Error(1, 2, 0x2A).Blank(1, 3, decimals)
            .Formula(2, 0, 99.5, version == 2 ? 0 : decimals);
        if (version == 2)
            sheet.Integer(3, 0, 65535);
        else
            sheet.FormulaBool(2, 1, false).FormulaError(2, 2, 0x07).FormulaText(2, 3, "result", right).FormulaEmpty(2, 4)
                .Rk(3, 0, BiffBuilder.RkInteger(-12345)).Rk(3, 1, BiffBuilder.RkInteger(12345, hundredths: true)).Rk(3, 2, BiffBuilder.RkDouble(2.5));
        if (version >= 5)
        {
            sheet.MulRk(4, 1, (decimals, BiffBuilder.RkInteger(1)), (date, BiffBuilder.RkInteger(40000)), (0, BiffBuilder.RkDouble(-0.5)))
                .MulBlank(5, 0, 0, 1, 2).RichLabel(5, 4, "rich");
        }
        return book;
    }

    private static BiffBuilder SharedStrings()
    {
        var book = new BiffBuilder(8);
        book.Strings.AddRange(["one", "한글", "", new string('x', 300), "last é"]);
        var sheet = book.Sheet("Shared");
        for (var i = 0; i < book.Strings.Count; i++)
            sheet.Shared(i, 0, i);
        sheet.Shared(5, 0, 99).Number(6, 0, 1); // a string that isn't there
        return book;
    }

    /// <summary>A shared string table whose strings go on in CONTINUE records in every way they may.</summary>
    private static BiffBuilder SplitStrings()
    {
        static byte[] Latin(string text) => Encoding.Latin1.GetBytes(text);
        static byte[] Wide(string text) => Encoding.Unicode.GetBytes(text);
        var book = new BiffBuilder(8)
        {
            StringTable =
            [
                (0x00FC, [.. BiffBuilder.U32(9), .. BiffBuilder.U32(9), 6, 0, 0, .. Latin("abc")]), // one byte a character ...
                (0x003C, [0, .. Latin("def"), 6, 0, 0, .. Latin("abc")]),
                (0x003C, [1, .. Wide("한글자"), 6, 0, 1, .. Wide("한글자")]), // ... then two, and back
                (0x003C, [0, .. Latin("xyz")]),
                (0x003C, [3, 0, 0, .. Latin("own"), 4, 0, 0]), // between a string's head and its characters
                (0x003C, [0, .. Latin("head")]),
                (0x003C, [4, 0, 8, 2, 0, .. Latin("rich"), 0, 0, 1, 0]), // formatting runs, split
                (0x003C, [2, 0, 2, 0, 3, 0, 4, 6, 0, 0, 0, .. Latin("pho"), 1, 2]), // phonetic data, split
                (0x003C, [3, 4, 5, 6, 5, 0, 0x0D, 1, 0, 4, 0, 0, 0, .. Wide("모두")]), // both, in two bytes and then one
                (0x003C, [0, .. Latin("abc"), 0, 0, 1, 0, 9, 9]),
                (0x003C, [9, 9, 3, 0, 0, .. Latin("end")]),
            ],
        };
        var sheet = book.Sheet("Split");
        for (var i = 0; i < 9; i++)
            sheet.Shared(i, 0, i);
        return book;
    }

    /// <summary>The text of a formula, straight after it or after the record of a shared formula.</summary>
    private static BiffBuilder FormulaTexts()
    {
        var book = new BiffBuilder(8);
        book.Sheet("Formulas")
            .FormulaText(0, 0, "plain")
            .FormulaText(1, 0, "shared", 0, (0x04BC, [1, 0, 1, 0, 0, 0, 0, 1, 0, 0]))
            .FormulaText(3, 0, "한글 결과")
            .Number(5, 0, 7);
        return book;
    }

    private static BiffBuilder Dates1904()
    {
        var book = new BiffBuilder(8) { Date1904 = true };
        book.Formats.AddRange([(164, "yyyy\\-mm\\-dd"), (165, "[h]:mm"), (166, "0.0")]);
        int date = book.Xf(164), duration = book.Xf(165), number = book.Xf(166);
        book.Sheet("Dates").Number(0, 0, 0, date).Number(1, 0, 43661.5, date).Number(2, 0, 1.75, duration).Number(3, 0, 43661.5, number)
            .Rk(4, 0, BiffBuilder.RkInteger(43661), date).Formula(5, 0, 43661.25, date);
        return book;
    }

    private static BiffBuilder Sheets()
    {
        var book = new BiffBuilder(8);
        book.Sheet("First").Number(0, 0, 1);
        book.Sheet("Hidden", state: 1).Number(0, 0, 2);
        book.Sheet("Macros", kind: 1).Number(0, 0, 3);
        book.Sheet("Very hidden", state: 2).Number(0, 0, 4);
        book.Sheet("Chart", kind: 2);
        book.Sheet("Empty");
        book.Sheet("둘째 시트").Label(2, 1, "last");
        return book;
    }

    private static BiffBuilder Merged()
    {
        var book = new BiffBuilder(8);
        book.Sheet("Merged").Label(0, 0, "title").Number(40000, 3, 1).Merge((0, 0, 0, 3), (2, 1, 4, 1)).Merge((40000, 3, 40001, 4), (6, 6, 6, 6));
        return book;
    }

    private static BiffBuilder NumberFormats()
    {
        var book = new BiffBuilder(8);
        book.Formats.AddRange([(164, "#,##0.000"), (165, "0.0%;[Red]-0.0%"), (166, "\"kg \"0"), (5, "\"€\"#,##0")]);
        var sheet = book.Sheet("Formats");
        var row = 0;
        foreach (var format in (int[])[0, 1, 2, 3, 4, 9, 10, 11, 12, 37, 39, 45, 47, 48, 49, 5, 6, 164, 165, 166])
            sheet.Number(row++, 0, -1234.5678, book.Xf(format));
        sheet.Number(row, 0, 2, 4000); // a cell format that isn't there
        return book;
    }

    private static BiffBuilder OldRecords()
    {
        var book = new BiffBuilder(8);
        var decimals = book.Xf(2);
        book.Sheet("Old")
            .Record(0x0002, [0, 0, 0, 0, 0, 0, 0, 42, 0])
            .Record(0x0003, [1, 0, 0, 0, 0, 0, 0, .. BitConverter.GetBytes(2.5)])
            .Record(0x0206, [2, 0, 0, 0, (byte)decimals, 0, .. BitConverter.GetBytes(3.5), 0, 0, 0, 0, 0, 0, 0, 0]);
        return book;
    }

    private static BiffBuilder CodePage(int page, string text)
    {
        var book = new BiffBuilder(4) { CodePage = page };
        book.Sheet().Label(0, 0, text).FormulaText(1, 0, text);
        return book;
    }

    /// <summary>Excel 5 cells in fonts of other character sets than the workbook's code page.</summary>
    private static BiffBuilder CharacterSets()
    {
        var book = new BiffBuilder(5);
        static byte[] Font(int charset) => [200, 0, 0, 0, 0xFF, 0x7F, 0x90, 1, 0, 0, 0, 0, (byte)charset, 0, 5, .. "Arial"u8];
        // Fonts 0 to 3, then 5: no font has the index 4.
        foreach (var charset in (int[])[0, 129, 204, 0, 238])
            book.Globals.Add((0x0031, Font(charset)));
        var sheet = book.Sheet("Sets");
        var row = 0;
        foreach (var (font, bytes) in ((int, byte[])[])[(0, [0xE9]), (1, [0xC7, 0xD1]), (2, [0xCF]), (5, [0xA3])])
        {
            var xf = book.Globals.Count(g => g.Id == 0x00E0);
            book.Globals.Add((0x00E0, [(byte)font, 0, 0, 0, 1, 0, 0x20, 0xFC, 0, 0, 0, 0, 0, 0, 0, 0]));
            sheet.Record(0x0204, [(byte)row++, 0, 0, 0, (byte)xf, 0, (byte)bytes.Length, 0, .. bytes]);
        }
        return book;
    }
}
