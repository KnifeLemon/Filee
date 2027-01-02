// Presents a parsed NetCDF-3 variable as a worksheet: 1D values as rows, 2D grids as matrices and higher ranks as rows.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.NetCdf;

internal static class NetCdfWorkbook
{
    private const long MaxCells = 10_000_000;
    private const int MaxSheetColumns = 16_384;
    private const int MaxSheetRows = 1_048_576;

    public static Workbook Read(string path) => Build(NetCdf3Reader.Read(path));

    public static Workbook Build(NetCdf3File file)
    {
        var book = new Workbook();
        var budget = new CellBudget();
        foreach (var variable in file.Variables)
            book.Sheets.Add(BuildSheet(file, variable, budget));
        return book;
    }

    private static Worksheet BuildSheet(NetCdf3File file, NetCdf3Variable variable, CellBudget budget)
    {
        var sheet = new Worksheet(variable.Name);
        if (variable.Shape.Length == 0)
        {
            SetCell(sheet, 0, 0, variable.GetValue(0));
            budget.Add(1);
            return sheet;
        }
        if (variable.Shape.Length == 1)
        {
            BuildOneDimension(file, variable, sheet, budget);
            return sheet;
        }
        if (variable.Shape.Length == 2 && variable.Shape[0] + 1 <= MaxSheetRows && variable.Shape[1] + 1 <= MaxSheetColumns)
        {
            BuildGrid(file, variable, sheet, budget);
            return sheet;
        }
        BuildRows(file, variable, sheet, budget);
        return sheet;
    }

    private static void BuildOneDimension(NetCdf3File file, NetCdf3Variable variable, Worksheet sheet, CellBudget budget)
    {
        var count = variable.Shape[0];
        var isCoordinate = IsCoordinateVariable(file, variable);
        budget.Add((long)(count + 1) * (isCoordinate ? 1 : 2));
        SetCell(sheet, 0, 0, isCoordinate ? variable.Name : file.Dimensions[variable.DimensionIds[0]].Name);
        if (!isCoordinate)
            SetCell(sheet, 0, 1, variable.Name);
        for (var i = 0; i < count; i++)
        {
            if (!isCoordinate)
                SetCell(sheet, i + 1, 0, CoordinateValue(file, variable.DimensionIds[0], i));
            SetCell(sheet, i + 1, isCoordinate ? 0 : 1, variable.GetValue(i));
        }
        sheet.FrozenRows = 1;
    }

    private static void BuildGrid(NetCdf3File file, NetCdf3Variable variable, Worksheet sheet, CellBudget budget)
    {
        var rows = variable.Shape[0];
        var columns = variable.Shape[1];
        budget.Add((long)(rows + 1) * (columns + 1));
        SetCell(sheet, 0, 0, file.Dimensions[variable.DimensionIds[0]].Name);
        for (var c = 0; c < columns; c++)
            SetCell(sheet, 0, c + 1, CoordinateValue(file, variable.DimensionIds[1], c));
        for (var r = 0; r < rows; r++)
        {
            SetCell(sheet, r + 1, 0, CoordinateValue(file, variable.DimensionIds[0], r));
            for (var c = 0; c < columns; c++)
                SetCell(sheet, r + 1, c + 1, variable.GetValue((long)r * columns + c));
        }
        sheet.FrozenRows = 1;
    }

    private static void BuildRows(NetCdf3File file, NetCdf3Variable variable, Worksheet sheet, CellBudget budget)
    {
        var shape = variable.Shape;
        var total = 1L;
        foreach (var length in shape)
            total = checked(total * length);
        var width = shape.Length + 1;
        budget.Add((total + 1) * width);
        for (var d = 0; d < shape.Length; d++)
            SetCell(sheet, 0, d, file.Dimensions[variable.DimensionIds[d]].Name);
        SetCell(sheet, 0, shape.Length, variable.Name);
        var indices = new int[shape.Length];
        for (var row = 0L; row < total; row++)
        {
            var rest = row;
            for (var d = shape.Length - 1; d >= 0; d--)
            {
                indices[d] = (int)(rest % shape[d]);
                rest /= shape[d];
            }
            var sheetRow = checked((int)row + 1);
            for (var d = 0; d < shape.Length; d++)
                SetCell(sheet, sheetRow, d, CoordinateValue(file, variable.DimensionIds[d], indices[d]));
            SetCell(sheet, sheetRow, shape.Length, variable.GetValue(row));
        }
        sheet.FrozenRows = 1;
    }

    private static bool IsCoordinateVariable(NetCdf3File file, NetCdf3Variable variable) =>
        variable.Name.Equals(file.Dimensions[variable.DimensionIds[0]].Name, StringComparison.OrdinalIgnoreCase);

    private static object? CoordinateValue(NetCdf3File file, int dimensionId, int index)
    {
        var coordinate = file.Variables.FirstOrDefault(v =>
            v.DimensionIds.Count == 1 && v.DimensionIds[0] == dimensionId &&
            v.Name.Equals(file.Dimensions[dimensionId].Name, StringComparison.OrdinalIgnoreCase));
        if (coordinate is not null && index < coordinate.Length && coordinate.GetValue(index) is { } value)
            return value;
        return (long)index;
    }

    private static void SetCell(Worksheet sheet, int row, int column, object? value)
    {
        switch (value)
        {
            case null:
                return;
            case string text:
                if (text.Length > 0)
                    sheet.Set(row, column, new SheetCell(text, CellStyle.Default));
                return;
            case long integer:
                sheet.Set(row, column, new SheetCell(integer.ToString(CultureInfo.InvariantCulture), CellStyle.Default, IsNumber: true)
                {
                    Value = integer,
                });
                return;
            case double number:
                if (!double.IsFinite(number))
                    return;
                sheet.Set(row, column, new SheetCell(number.ToString("R", CultureInfo.InvariantCulture), CellStyle.Default, IsNumber: true)
                {
                    Value = number,
                });
                return;
            default:
                sheet.Set(row, column, new SheetCell(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "", CellStyle.Default));
                return;
        }
    }

    private sealed class CellBudget
    {
        private long _cells;

        public void Add(long count)
        {
            _cells = checked(_cells + count);
            if (_cells > MaxCells)
                throw new ConversionRefusedException("error.document_too_large", $"NetCDF: over {MaxCells:N0} cells");
        }
    }
}
