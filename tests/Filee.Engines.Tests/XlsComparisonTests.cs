// Filee's reader of Excel 2 to 2003 workbooks against the ExcelDataReader package on the same files: sheet names and their
// order, each cell's place, kind, value, text, number format and horizontal alignment, and the merged ranges.

using ExcelDataReader;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public class XlsComparisonTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData("every record, Excel 2")]
    [InlineData("every record, Excel 3")]
    [InlineData("every record, Excel 4")]
    [InlineData("every record, Excel 5")]
    [InlineData("every record, Excel 97")]
    [InlineData("shared strings")]
    [InlineData("split strings")]
    [InlineData("formula texts")]
    [InlineData("1904 dates")]
    [InlineData("sheets")]
    [InlineData("merged cells")]
    [InlineData("number formats")]
    [InlineData("old records in a new workbook")]
    [InlineData("Korean code page")]
    [InlineData("Cyrillic code page")]
    [InlineData("Macintosh code page")]
    [InlineData("font character sets")]
    public void Reads_what_the_package_reads(string name)
    {
        var book = XlsCases.Build(name);
        var folder = fx.NewFolder();
        Compare(book.Save(Path.Combine(folder, "book.xls")), book.Version);
        Compare(book.Save(Path.Combine(folder, "records.xls"), compound: false), book.Version);
    }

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
    internal void Decrypts_what_the_package_decrypts(int version, BiffEncryption encryption, int keyBits)
    {
        var book = XlsCases.Records(version, encryption);
        book.KeyBits = keyBits;
        Compare(book.Save(Path.Combine(fx.NewFolder(), "encrypted.xls")), version);
        book.Password = "secret";
        var locked = book.Save(Path.Combine(fx.NewFolder(), "locked.xls"));
        Assert.Throws<ExcelDataReader.Exceptions.InvalidPasswordException>(() => Package(locked, version));
        Assert.Contains("password", Assert.Throws<InvalidDataException>(() => XlsReader.Read(locked)).Message);
    }

    [Fact]
    public void Reads_what_the_package_reads_of_the_writers_files()
    {
        var path = Path.Combine(fx.NewFolder(), "book.xls");
        XlsWriter.Write(XlsWriterTests.Rich(), path, cancellationToken: TestContext.Current.CancellationToken);
        Compare(path, 8);
        XlsWriter.Write(XlsxReader.Read(SheetPrintTests.RichXlsx(fx.NewFolder())), path, cancellationToken: TestContext.Current.CancellationToken);
        Compare(path, 8);
    }

    private static void Compare(string path, int version)
    {
        var own = XlsReaderTests.Describe(XlsReader.Read(path));
        Assert.Contains("0,0 ", own);
        Assert.Equal(Package(path, version), own);
    }

    private static string Package(string path, int version)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var lines = new List<string>();
        var formatter = new NumberFormatter();
        using var stream = File.OpenRead(path);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        do
        {
            if (reader.VisibleState != "visible")
                continue;
            lines.Add($"[{(string.IsNullOrEmpty(reader.Name) ? "Sheet" : reader.Name)}]");
            for (var row = 0; reader.Read(); row++)
            {
                for (var column = 0; column < reader.FieldCount; column++)
                {
                    var align = reader.GetCellStyle(column)?.HorizontalAlignment switch
                    {
                        HorizontalAlignment.Left => CellAlign.Left,
                        HorizontalAlignment.Center or HorizontalAlignment.Centered or HorizontalAlignment.CenteredAcrossSelection => CellAlign.Center,
                        HorizontalAlignment.Right => CellAlign.Right,
                        _ => CellAlign.General,
                    };
                    if (reader.GetCellError(column) is { } error)
                    {
                        var text = error switch { CellError.NA => "#N/A", CellError.DIV0 => "#DIV/0!", CellError.NAME => "#NAME?", CellError.VALUE => "#VALUE!", _ => "#" + error + "!" };
                        lines.Add(XlsReaderTests.Line(row, column, "error", null, text, null, align));
                        continue;
                    }
                    var value = reader.GetValue(column);
                    if (value is null or "")
                        continue;
                    if (value is string or bool)
                    {
                        lines.Add(value is bool on ? XlsReaderTests.Line(row, column, "boolean", on ? 1 : 0, on ? "TRUE" : "FALSE", null, align)
                            : XlsReaderTests.Line(row, column, "text", null, (string)value, null, align));
                        continue;
                    }
                    var number = value switch
                    {
                        DateTime date => NumberFormatter.ToSerial(date),
                        TimeSpan duration => duration.TotalDays,
                        _ => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
                    };
                    // Filee writes the built-in formats of its own table; before Excel 5 a format's number means nothing.
                    var format = (version >= 5 ? formatter.BuiltIn(reader.GetNumberFormatIndex(column)) : null) ?? reader.GetNumberFormatString(column);
                    lines.Add(XlsReaderTests.Line(row, column, "number", number, formatter.Format(number, format),
                        NumberFormatter.IsGeneral(format) ? null : format, align));
                }
            }
            lines.AddRange((reader.MergeCells ?? []).Select(m => (Top: m.FromRow & 0xFFFF, Bottom: m.ToRow & 0xFFFF, m.FromColumn, m.ToColumn))
                .Where(m => m.Bottom > m.Top || m.ToColumn > m.FromColumn).Select(m => $"merged {m.Top},{m.FromColumn} to {m.Bottom},{m.ToColumn}"));
        }
        while (reader.NextResult());
        return string.Join('\n', lines);
    }
}
