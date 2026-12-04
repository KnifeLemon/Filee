// XLSB (Excel binary workbook, BIFF12 inside a ZIP package) → Workbook without Excel or LibreOffice: the binary
// records are read by ExcelDataReader (MIT) through the same cell loop as XlsReader.
// ExcelDataReader exposes no fonts, fills or borders, so XLSB cells keep the default look.

using System.IO.Compression;
using ExcelDataReader.Exceptions;
using Filee.Core.Conversion;
using Filee.Engines.Archives;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Office.Sheets;

internal static class XlsbReader
{
    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>Reads every visible sheet of <paramref name="path"/>.</summary>
    public static Workbook Read(string path) =>
        Read(path, BoundedXml.MaxPartBytes, BoundedXml.MaxPackageBytes, XlsReader.MaxCells, XlsReader.MaxTextCharacters);

    /// <summary>Reads every visible sheet of <paramref name="path"/> with explicit part, package, cell and text limits (for tests).</summary>
    internal static Workbook Read(string path, long maxPartBytes, long maxPackageBytes, long maxCells, long maxTextCharacters)
    {
        if (XlsReader.StartsWith(path, OleSignature))
        {
            // A password-protected OOXML workbook (XLSB/XLSX) is wrapped in an OLE compound file with an
            // EncryptionInfo / EncryptedPackage stream; an ordinary OLE file (such as an .xls saved with an .xlsb
            // name) goes to XlsReader instead.
            if (IsEncryptedOoxml(path))
                throw new InvalidDataException("The workbook is protected with a password (encrypted). Remove the password in Excel and convert it again.");
            return XlsReader.Read(path, maxCells, maxTextCharacters);
        }

        if (!XlsReader.StartsWith(path, "PK"u8))
            throw new InvalidDataException("The file is not an Excel binary workbook (XLSB).");

        var hasWorkbookBin = false;
        var hasWorkbookXml = false;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var buffer = new byte[81920];
            long totalDeclared = 0;
            long totalUnpacked = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Equals("xl/workbook.bin", StringComparison.OrdinalIgnoreCase))
                    hasWorkbookBin = true;
                else if (entry.FullName.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase))
                    hasWorkbookXml = true;

                // ExcelDataReader unpacks ZIP entries without a size cap: verify both declared sizes and actual
                // decompressed bytes before handing the package over, so a lying header cannot bypass the budget.
                if (entry.Length > maxPartBytes)
                    throw TooLarge(entry.FullName, "over " + BoundedXml.Size(maxPartBytes));
                if (entry.Length > maxPackageBytes - totalDeclared)
                    throw TooLarge(entry.FullName, "the package unpacks to over " + BoundedXml.Size(maxPackageBytes));
                totalDeclared += entry.Length;

                using var part = entry.Open();
                long partBytes = 0;
                int count;
                while ((count = part.Read(buffer)) > 0)
                {
                    partBytes += count;
                    if (partBytes > maxPartBytes)
                        throw TooLarge(entry.FullName, "over " + BoundedXml.Size(maxPartBytes));
                    totalUnpacked += count;
                    if (totalUnpacked > maxPackageBytes)
                        throw TooLarge(entry.FullName, "the package unpacks to over " + BoundedXml.Size(maxPackageBytes));
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The file is not an Excel binary workbook (XLSB).", ex);
        }

        if (!hasWorkbookBin)
        {
            // XLSX files saved with an .xlsb name still convert through the XLSX reader (same courtesy as XlsReader).
            if (hasWorkbookXml)
                return XlsxReader.Read(path);
            throw new InvalidDataException("The file is not an Excel binary workbook (XLSB).");
        }

        try
        {
            using var stream = File.OpenRead(path);
            return XlsReader.ReadWithExcelDataReader(stream, layouts: null, maxCells, maxTextCharacters);
        }
        catch (InvalidPasswordException)
        {
            throw new InvalidDataException("The workbook is protected with a password (encrypted). Remove the password in Excel and convert it again.");
        }
        catch (Exception ex) when (ex is ExcelReaderException or NotSupportedException or EndOfStreamException or InvalidDataException)
        {
            throw new InvalidDataException("The Excel binary workbook (XLSB) could not be read: " + ex.Message, ex);
        }
    }

    private static bool IsEncryptedOoxml(string path)
    {
        try
        {
            using var compound = CompoundFile.Open(path);
            return compound.Streams.Any(s =>
                s.Name.Equals("EncryptedPackage", StringComparison.OrdinalIgnoreCase)
                || s.Name.Equals("EncryptionInfo", StringComparison.OrdinalIgnoreCase));
        }
        catch (ConversionRefusedException)
        {
            return false;
        }
    }

    private static ConversionRefusedException TooLarge(string part, string reason) =>
        new("error.document_too_large", $"{part}: {reason}");
}
