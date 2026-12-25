// Filters and data validations of an XLSB sheet, for another spreadsheet: BrtBeginAFilter with its columns (also in a
// table's part), BrtDVal and Excel 2010's BrtDVal14.

namespace Filee.Engines.Office.Sheets;

internal sealed partial class XlsbReader
{
    private const int DVal = 64;
    private const int DVal14 = 1053;
    private const int SheetLocks = 535; // BrtSheetProtection
    private const int SheetLocksIso = 678;
    private const int BookLocks = 534; // BrtBookProtection
    private const int BookLocksIso = 677;
    private const int EditableRange = 536; // BrtRangeProtection
    private const int EditableRangeIso = 680;
    private const int FileSharing = 548;
    private const int FileSharingIso = 676;
    private const int UserBookView = 397;
    private const int BeginUserShViews = 422;
    private const int BeginScenMan = 500;
    private const int BkHim = 562;

    /// <summary>The filter of a sheet or a table, from its records (161 to 175).</summary>
    private sealed class FilterRecords(Workbook book)
    {
        private readonly List<FilterColumn> _columns = [];
        private CellRange? _range;
        private FilterColumn? _column;
        private bool _known;

        public SheetFilter? Filter => _range is { } range ? new SheetFilter(range, _columns) : null;

        /// <summary>Takes a record of a filter; false for any other.</summary>
        public bool Take(int type, Records records)
        {
            if (type is < 161 or > 175)
                return false;
            var fields = records.Fields();
            switch (type)
            {
                case 161 when _range is null: // BrtBeginAFilter
                    var (top, bottom, left, right) = (fields.U32(), fields.U32(), fields.U32(), fields.U32());
                    if (top <= bottom && left <= right && bottom <= SheetPagination.MaxRow && right <= SheetPagination.MaxColumn)
                        _range = new CellRange((int)top, (int)left, (int)bottom, (int)right);
                    break;
                case 163 when _range is not null && _columns.Count < SheetFilters.MaxColumns: // BrtBeginFilterColumn
                    _column = new FilterColumn((int)Math.Min(fields.U32(), SheetPagination.MaxColumn)) { NoButton = (fields.U16() & 0x01) != 0 };
                    _known = true;
                    break;
                case 164 when _column is not null: // BrtEndFilterColumn
                    if (!_known)
                    {
                        book.LeaveOut(SheetFilters.Part);
                        _column = new FilterColumn(_column.Column) { NoButton = _column.NoButton };
                    }
                    if (SheetFilters.Checked(book, _column, _range!.Value) is { } column)
                        _columns.Add(column);
                    _column = null;
                    break;
                case 165 when _column is not null: // BrtBeginFilters
                    _column = _column with { Blank = fields.U32() != 0, Values = new List<string>() };
                    break;
                case 167 when _column?.Values is List<string> values: // BrtFilter
                    if (values.Count <= SheetFilters.MaxValues)
                        values.Add(fields.String() ?? "");
                    break;
                case 170 when _column is not null: // BrtTop10Filter
                    var flags = fields.U8();
                    _column = _column with { Top = new FilterTop(fields.F64(), (flags & 0x01) == 0, (flags & 0x02) != 0, (flags & 0x04) != 0 ? fields.F64() : null) };
                    break;
                case 172 when _column is not null: // BrtBeginCustomFilters: 0 is "and"
                    _column = _column with { Both = fields.U32() == 0, Tests = new List<FilterTest>() };
                    break;
                case 174 when _column?.Tests is List<FilterTest> tests: // BrtCustomFilter
                    var (kind, sign) = (fields.U8(), fields.U8());
                    var number = fields.F64();
                    var value = kind switch
                    {
                        0x04 => SheetValidations.Text(number),
                        0x06 => fields.String(),
                        0x08 => (BitConverter.DoubleToInt64Bits(number) & 0xFF) != 0 ? "TRUE" : "FALSE",
                        _ => null,
                    };
                    if (kind == 0x0C)
                        _column = _column with { Blank = true };
                    else if (kind == 0x0E)
                        tests.Add(new FilterTest("notEqual", " "));
                    else if (value is not null && sign is >= 1 and <= 6 && tests.Count <= 2)
                        tests.Add(new FilterTest(SheetFilters.Operators[sign - 1], value));
                    else
                        _known = false;
                    break;
                case 168 or 169 or 171 or 175: // colours, icons, days counted from today, groups of dates
                    _known = false;
                    break;
            }
            return true;
        }
    }

    /// <summary>A defined name with its formula put into words, for the formulas of conditional formats and for other spreadsheets.</summary>
    private void Named((string Name, int? Sheet, byte[] Rgce, uint Flags) name, Dictionary<string, string> names, HashSet<string> hidden)
    {
        if (FormulaText(name.Rgce, default, cells: _whole) is { } formula)
        {
            names[name.Name] = formula;
            if ((name.Flags & 0x21) != 0) // hidden, or one of Excel's own
                hidden.Add(name.Name);
        }
        else if (_whole && (name.Flags & 0x21) == 0 && !SheetNames.IsOwn(name.Name))
        {
            _book.LeaveOut(SheetNames.Part);
        }
    }

    /// <summary>A BrtDVal, or a BrtDVal14, which has its ranges and formulas in front.</summary>
    private SheetValidation? ReadValidation(Fields fields, bool future)
    {
        var (ranges, formulas) = future ? Future(ref fields) : ([], []);
        var flags = fields.U32();
        if (!future)
            ranges = Ranges(ref fields);
        var (errorTitle, error, promptTitle, prompt) = (fields.String(nullable: true), fields.String(nullable: true), fields.String(nullable: true), fields.String(nullable: true));
        if (ranges.Count == 0)
            return null;
        var from = SheetRules.Corner(ranges);
        for (var i = 0; i < 2 && !future; i++)
        {
            if (Formula(ref fields) is not { } formula)
                break;
            formulas.Add(formula);
        }
        // An unused formula is empty.
        string? Words(int at) => at < formulas.Count && formulas[at].Rgce.Length > 0 ? FormulaText(formulas[at].Rgce, from, cells: true) : null;
        return SheetValidations.Create(flags, ranges, Words(0), Words(1), from, (promptTitle, prompt), (errorTitle, error));
    }
}
