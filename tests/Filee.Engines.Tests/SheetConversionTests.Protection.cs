// Spreadsheet → spreadsheet: the protection of sheets and workbooks, which cells it leaves open, and the checks of its
// passwords, which go along where both formats have the same kind and are named in the notice where they don't.

using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using XlsbRecords = Filee.Engines.Tests.RecordWriter;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    private const SheetAllowed Everything = (SheetAllowed)0x7FFF;

    private static readonly byte[] Salt = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
    private static readonly PasswordCheck Short = PasswordCheck.OfVerifier(0xCC1A)!;
    private static readonly PasswordCheck Salted = PasswordCheck.OfSalted("SHA-512", [.. Enumerable.Range(0, 64).Select(i => (byte)(i * 3))], Salt, 100_000)!;
    private static readonly PasswordCheck Plain = new(PasswordCheckKind.Plain, [.. Enumerable.Range(0, 32).Select(i => (byte)(i * 7))]) { Algorithm = "http://www.w3.org/2000/09/xmldsig#sha256" };

    private static string Say(PasswordCheck? check) => check is null ? "none"
        : $"{check.Kind} {check.Algorithm} {System.Convert.ToHexString(check.Hash)} {System.Convert.ToHexString(check.Salt)} {check.Spins}";

    private static string Say(SheetProtection? protection) => protection is null ? "open" : $"{protection.Allowed} {Say(protection.Password)}";

    private static string Say(BookProtection? protection) => protection is null ? "open" : $"{protection.Structure} {protection.Windows} {Say(protection.Password)}";

    /// <summary>A form: a title, an answer that can be typed in, a formula that doesn't show, and open and locked empty cells.</summary>
    private static Workbook FormBook(SheetProtection? protection)
    {
        var open = CellStyle.Default with { Unlocked = true };
        var sheet = new Worksheet("Form") { PageSetup = new SheetPageSetup(), Protection = protection };
        sheet.Set(0, 0, new SheetCell("Name", CellStyle.Default));
        sheet.Set(0, 1, new SheetCell("here", open with { Fill = "#FFFF00" }));
        sheet.Set(1, 0, new SheetCell("3", CellStyle.Default with { HidesFormula = true }, IsNumber: true) { Value = 3 });
        sheet.Formulas[(1, 0)] = new SheetFormula("1+2", 1, 0);
        sheet.Set(1, 1, new SheetCell("4", open with { HidesFormula = true }, IsNumber: true) { Value = 4 });
        for (var row = 3; row < 6; row++)
            sheet.Set(row, 1, new SheetCell("", open));
        sheet.UnlockedColumns.UnionWith([4, 5]);
        sheet.Set(0, 4, new SheetCell("Total", CellStyle.Default));
        sheet.Set(2, 4, new SheetCell("", CellStyle.Default));
        sheet.LockRow(8, true);
        sheet.LockRow(9, false);
        sheet.Set(8, 2, new SheetCell("", CellStyle.Default));
        return new Workbook { Sheets = { sheet } };
    }

    /// <summary>Which cells of the corner aren't locked (o), and which hide their formula (h).</summary>
    private static string Locks(Worksheet sheet) => string.Join('/', Enumerable.Range(0, 11).Select(row => string.Concat(Enumerable.Range(0, 7).Select(column =>
        sheet.Get(row, column)?.Style is { } style ? style.Unlocked ? style.HidesFormula ? 'O' : 'o' : style.HidesFormula ? 'h' : '.' : sheet.IsUnlocked(row, column) ? 'o' : '.'))));

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Protected_sheets_stay_protected_and_their_open_cells_open(string format)
    {
        var book = FormBook(new SheetProtection(SheetAllowed.Selecting | SheetAllowed.Objects | SheetAllowed.Scenarios, null));
        book.Protection = new BookProtection(Structure: true, Windows: false, null);
        var locks = Locks(book.Sheets[0]);
        Assert.Equal(".o...o./hO..oo./.....o./.o..oo./.o..oo./.o..oo./....oo./....oo./oo.oooo/......./....oo.", locks);

        var path = Save(book, format);
        var back = ReadWhole(path);

        Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
        Assert.Empty(back.LeftOut);
        Assert.Equal(locks, Locks(back.Sheets[0]));
        Assert.Equal(Say(book.Sheets[0].Protection), Say(back.Sheets[0].Protection));
        Assert.Equal(Say(book.Protection), Say(back.Protection));

        // And on to every format: a book that was read has no cell in the format of its open columns and rows.
        foreach (var to in new[] { "xlsx", "xls", "ods" })
        {
            var again = ReadWhole(path);
            Assert.Equal(locks, Locks(ReadWhole(Save(again, to)).Sheets[0]));
            Assert.Null(SpreadsheetConverter.NotKept(again, to, 0));
        }

        // Printing and CSV don't ask.
        var plain = Read(path).Sheets[0];
        Assert.Null(plain.Protection);
        Assert.Null(plain.Get(3, 1));
        Assert.False(plain.Get(0, 1)!.Style.Unlocked);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    public void What_a_protected_sheet_allows_is_kept(string format)
    {
        for (var bit = 0; bit < 15; bit++)
        {
            foreach (var allowed in new[] { (SheetAllowed)(1 << bit), Everything & ~(SheetAllowed)(1 << bit) })
            {
                var book = FormBook(new SheetProtection(allowed, null));
                Assert.Equal(allowed, ReadWhole(Save(book, format)).Sheets[0].Protection!.Allowed);
                Assert.Empty(book.LeftOut);
            }
        }
    }

    [Fact]
    public void Ods_cannot_say_what_a_protected_sheet_allows()
    {
        foreach (var (allowed, lost) in new[] { (SheetAllowed.Selecting, false), (SheetAllowed.SelectUnlockedCells, true), (SheetAllowed.Selecting | SheetAllowed.Sort, true) })
        {
            var book = FormBook(new SheetProtection(allowed, null));
            Assert.NotNull(ReadWhole(Save(book, "ods")).Sheets[0].Protection);
            Assert.Equal(lost ? [new("notice.sheets_left_out.protection_rules", 0)] : null, SpreadsheetConverter.NotKept(book, "ods", 0)?.Parts);
        }
        var far = FormBook(new SheetProtection(SheetAllowed.Selecting, null));
        far.Sheets[0].UnlockedColumns.Add(1024);
        Save(far, "ods");
        Assert.Equal([new("notice.sheets_left_out.protection_rules", 0)], SpreadsheetConverter.NotKept(far, "ods", 0)!.Parts);
        var windows = FormBook(null);
        windows.Protection = new BookProtection(Structure: false, Windows: true, Short);
        Assert.Null(ReadWhole(Save(windows, "ods")).Protection);
        Assert.Equal([new("notice.sheets_left_out.protection_rules", 0)], SpreadsheetConverter.NotKept(windows, "ods", 0)!.Parts);
    }

    public static TheoryData<string, string, bool> PasswordKinds() => new()
    {
        { "xlsx", "short", true }, { "xlsx", "salted", true }, { "xlsx", "plain", false },
        { "xls", "short", true }, { "xls", "salted", false }, { "xls", "plain", false },
        { "ods", "short", false }, { "ods", "salted", false }, { "ods", "plain", true },
    };

    [Theory]
    [MemberData(nameof(PasswordKinds))]
    public void Password_checks_go_along_only_where_the_format_has_the_same_kind(string format, string kind, bool kept)
    {
        var check = kind switch { "short" => Short, "salted" => Salted, _ => Plain };
        var book = FormBook(new SheetProtection(SheetAllowed.Selecting, check));
        book.Protection = new BookProtection(true, false, check);

        var back = ReadWhole(Save(book, format));

        // Protected either way; without the check, the notice says that anyone can take the protection away.
        Assert.Equal(kept ? Say(check) : "none", Say(back.Sheets[0].Protection!.Password));
        Assert.Equal(kept ? Say(check) : "none", Say(back.Protection!.Password));
        Assert.Equal(kept ? null : [new("notice.sheets_left_out.protection_password", 0)], SpreadsheetConverter.NotKept(book, format, 0)?.Parts);
    }

    [Theory]
    [InlineData("hashValue=\"!!\" algorithmName=\"SHA-512\" saltValue=\"AAAA\" spinCount=\"1\"", true)]
    [InlineData("hashValue=\"AAAA\" algorithmName=\"SHA-512\" saltValue=\"AAAA\" spinCount=\"99999999999\"", true)]
    [InlineData("hashValue=\"AAAA\" algorithmName=\"SHA-512\" saltValue=\"AAAA\" spinCount=\"10000001\"", true)]
    [InlineData("hashValue=\"AAAA\" algorithmName=\"&quot;/&gt;\" saltValue=\"AAAA\" spinCount=\"1\"", true)]
    [InlineData("hashValue=\"AAAA\"", true)]
    [InlineData("password=\"12345\"", true)]
    [InlineData("password=\"zz\"", true)]
    [InlineData("password=\"0000\"", false)]
    [InlineData("password=\"\"", false)]
    public void Damaged_password_checks_are_left_out_and_said(string attributes, bool said)
    {
        var path = Changed(FormBook(null), "xlsx", ("xl/worksheets/sheet1.xml", "</sheetData>", $"</sheetData><sheetProtection sheet=\"1\" {attributes}/>"));
        var book = ReadWhole(path);
        Assert.Equal(SheetAllowed.Selecting | SheetAllowed.Objects | SheetAllowed.Scenarios, book.Sheets[0].Protection!.Allowed);
        Assert.Null(book.Sheets[0].Protection!.Password);
        Assert.Equal(said ? 1 : 0, book.LeftOut.GetValueOrDefault("protection_password"));
    }

    [Fact]
    public void Overlong_password_checks_are_left_out_and_said()
    {
        var key = System.Convert.ToBase64String(new byte[100_000]);
        var xlsx = Changed(FormBook(null), "xlsx", ("xl/worksheets/sheet1.xml", "</sheetData>", $"</sheetData><sheetProtection sheet=\"1\" algorithmName=\"SHA-1\" hashValue=\"{key}\" saltValue=\"AAAA\" spinCount=\"1\"/>"));
        var ods = Changed(FormBook(null), "ods", ("content.xml", "<table:table table:name=\"Form\"", $"<table:table table:protected=\"true\" table:protection-key=\"{key}\" table:name=\"Form\""));
        foreach (var book in new[] { ReadWhole(xlsx), ReadWhole(ods) })
        {
            Assert.NotNull(book.Sheets[0].Protection);
            Assert.Null(book.Sheets[0].Protection!.Password);
            Assert.Equal(1, book.LeftOut["protection_password"]);
        }
    }

    [Fact]
    public void Elements_that_protect_nothing_protect_nothing()
    {
        var path = Changed(FormBook(null), "xlsx",
            ("xl/worksheets/sheet1.xml", "</sheetData>", "</sheetData><sheetProtection password=\"CC1A\" formatCells=\"0\"/>"),
            ("xl/workbook.xml", "<bookViews>", "<workbookProtection lockRevision=\"1\" workbookPassword=\"CC1A\"/><bookViews>"));
        var book = ReadWhole(path);
        Assert.Null(book.Sheets[0].Protection);
        Assert.Null(book.Protection);
        Assert.Empty(book.LeftOut);
    }

    [Fact]
    public void Ranges_with_passwords_of_their_own_and_files_to_read_only_are_named()
    {
        var path = Changed(FormBook(null), "xlsx",
            ("xl/worksheets/sheet1.xml", "</sheetData>", "</sheetData><sheetProtection sheet=\"1\"/><protectedRanges><protectedRange sqref=\"A1:A3\" name=\"R\" password=\"CC1A\"/></protectedRanges>"),
            ("xl/workbook.xml", "<bookViews>", "<fileSharing readOnlyRecommended=\"1\"/><bookViews>"));
        Assert.Equal([new("notice.sheets_left_out.protection", 0), new("notice.sheets_left_out.protection_rules", 0)], SpreadsheetConverter.NotKept(ReadWhole(path), "xlsx", 0)!.Parts);
    }

    [Theory]
    [InlineData("none", "o", false)]
    [InlineData("formula-hidden", "O", false)]
    [InlineData("protected", ".", false)]
    [InlineData("protected formula-hidden", "h", false)]
    [InlineData("hidden-and-protected", "h", true)] // the whole cell is hidden, which only OpenDocument can
    public void Ods_words_for_locked_cells(string word, string locks, bool lost)
    {
        var path = Changed(FormBook(new SheetProtection(SheetAllowed.Selecting, null)), "ods", ("content.xml", "style:cell-protect=\"none\"", $"style:cell-protect=\"{word}\""));
        var book = ReadWhole(path);
        Assert.Equal(locks[0], Locks(book.Sheets[0])[1]);
        Assert.Equal(lost ? 1 : 0, book.LeftOut.GetValueOrDefault("protection_rules"));
    }

    [Fact]
    public void Open_cells_of_ods_repeated_over_the_whole_sheet_are_said()
    {
        var book = FormBook(new SheetProtection(SheetAllowed.Selecting, null));
        var open = "<table:table-row table:number-rows-repeated=\"900000\"><table:table-cell table:style-name=\"ce1\" table:number-columns-repeated=\"3\"/></table:table-row></table:table>";
        var path = Changed(book, "ods", ("content.xml", "</table:table>", open));
        Assert.Equal(1, ReadWhole(path).LeftOut["protection_rules"]);

        // As do more columns than are copied; in a sheet that isn't protected there is nothing to say.
        var wide = "<table:table-row><table:table-cell table:style-name=\"ce1\" table:number-columns-repeated=\"16000\"/></table:table-row></table:table>";
        Assert.Equal(1, ReadWhole(Changed(book, "ods", ("content.xml", "</table:table>", wide))).LeftOut["protection_rules"]);
        Assert.Empty(ReadWhole(Changed(FormBook(null), "ods", ("content.xml", "</table:table>", wide))).LeftOut);
    }

    [Fact]
    public void Xls_protection_records_are_read()
    {
        var file = new BiffBuilder(8);
        file.Sheet("S").Number(0, 0, 1).Record(0x0012, [1, 0]).Record(0x00DD, [1, 0]).Record(0x0063, [1, 0]).Record(0x0013, [0x1A, 0xCC])
            .Record(0x0867, [0x67, 0x08, .. new byte[10], 2, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]) // all, but objects and scenarios have records of their own
            .Record(0x0868, [0x68, 0x08, .. new byte[10], 2, 0, .. new byte[20]]);
        file.Sheet("Damaged").Number(0, 0, 1).Record(0x0012, [1]).Record(0x0013, [1]).Record(0x0867, [0x67, 0x08, .. new byte[10], 2, 0]);
        file.Sheet("Old").Number(0, 0, 1).Record(0x0012, [1, 0]);
        var book = ReadWhole(file.Save(Path.Combine(fx.NewFolder(), "book.xls")));

        Assert.Equal($"{Everything & ~SheetAllowed.Objects & ~SheetAllowed.Scenarios} {Say(Short)}", Say(book.Sheets[0].Protection));
        Assert.Null(book.Sheets[1].Protection);
        Assert.Equal($"{SheetAllowed.Selecting | SheetAllowed.Objects | SheetAllowed.Scenarios} none", Say(book.Sheets[2].Protection));
        Assert.Equal(new Dictionary<string, int> { ["protection_rules"] = 1 }, book.LeftOut); // the range with a password of its own
    }

    [Fact]
    public void Xlsb_protection_records_are_read()
    {
        static byte[] U32(params int[] values) => [.. values.SelectMany(v => XlsbBuilder.U32((uint)v))];
        static byte[] Counted(byte[] bytes) => [.. XlsbBuilder.U32((uint)bytes.Length), .. bytes];
        var file = new XlsbBuilder();
        file.ExtraWorkbookRecords.Add(XlsbRecords.Encode(677, [.. U32(100_000, 0), 1, 0, .. Counted(Salted.Hash), .. Counted(Salt), .. XlsbBuilder.WideString("SHA-512"), .. U32(0, 0, -1)]));
        file.ExtraWorkbookRecords.Add(XlsbRecords.Encode(534, [0, 0, 0, 0, 1, 0]));
        var one = file.Sheet("One");
        one.Text(0, 0, "a");
        var flags = U32(1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1);
        one.ExtraRecords.Add(XlsbRecords.Encode(535, [0x1A, 0xCC, .. flags]));
        var two = file.Sheet("Two");
        two.Text(0, 0, "a");
        two.ExtraRecords.Add(XlsbRecords.Encode(678, [.. U32(100_000), .. flags, .. Counted(Salted.Hash), .. Counted(Salt), .. XlsbBuilder.WideString("SHA-512")]));
        two.ExtraRecords.Add(XlsbRecords.Encode(535, [0, 0, .. flags]));
        two.ExtraRecords.Add(XlsbRecords.Encode(536, [1]));

        var book = ReadWhole(file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb")));

        var allowed = SheetAllowed.Selecting | SheetAllowed.FormatCells;
        Assert.Equal($"True False {Say(Salted)}", Say(book.Protection));
        Assert.Equal([$"{allowed} {Say(Short)}", $"{allowed} {Say(Salted)}"], book.Sheets.Select(s => Say(s.Protection)));
        Assert.False(book.Sheets[0].Get(0, 0)!.Style.Unlocked);
        Assert.Equal(new Dictionary<string, int> { ["protection_rules"] = 1 }, book.LeftOut);

        // A hash longer than its record says is damage; one longer than any there is is left out.
        file = new XlsbBuilder();
        file.Sheet("S").ExtraRecords.Add(XlsbRecords.Encode(678, [.. U32(1), .. flags, .. U32(int.MaxValue), 1, 2]));
        Assert.Throws<InvalidDataException>(() => ReadWhole(file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb"))));
        file = new XlsbBuilder();
        file.Sheet("S").ExtraRecords.AddRange([XlsbRecords.Encode(678, [.. U32(1), .. flags, .. Counted(new byte[5000]), .. Counted([]), .. XlsbBuilder.WideString("SHA-1")]), XlsbRecords.Encode(535, [0, 0, .. flags])]);
        book = ReadWhole(file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb")));
        Assert.Null(book.Sheets[0].Protection!.Password);
        Assert.Equal(1, book.LeftOut["protection_password"]);
    }
}
