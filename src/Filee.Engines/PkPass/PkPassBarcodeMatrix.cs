// Barcodes of a Wallet pass as matrices of dark and light modules. QR codes use QRCoder (already in Filee for
// Filee Connect); PDF417, Aztec and the linear formats are encoded here from their specifications. A payload that does
// not fit its format, or a format Filee cannot draw, comes back as an error so the pass card can show its message text
// instead of an unscannable code.

using QRCoder;

namespace Filee.Engines.PkPass;

/// <summary>A barcode as dark and light modules, quiet zone included, first row at the top.</summary>
internal sealed class PkPassBarcodeMatrix
{
    private PkPassBarcodeMatrix(int width, int height, bool[] modules)
    {
        Width = width;
        Height = height;
        Modules = modules;
    }

    public int Width { get; }
    public int Height { get; }
    public bool[] Modules { get; }

    public bool this[int x, int y] => Modules[(y * Width) + x];

    /// <summary>Builds a matrix from rows of strings; '1' and '#' are dark, all else light.</summary>
    public static PkPassBarcodeMatrix FromRows(IReadOnlyList<string> rows)
    {
        var width = rows.Count == 0 ? 0 : rows.Max(r => r.Length);
        var height = rows.Count;
        var modules = new bool[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = rows[y];
            for (var x = 0; x < row.Length; x++)
                modules[(y * width) + x] = row[x] is '1' or '#';
        }
        return new PkPassBarcodeMatrix(width, height, modules);
    }

    public static PkPassBarcodeMatrix FromModules(int width, int height, bool[] modules) => new(width, height, modules);

    /// <summary>Adds a light quiet zone of <paramref name="modules"/> modules around the matrix.</summary>
    public PkPassBarcodeMatrix WithQuietZone(int modules)
    {
        if (modules <= 0)
            return this;
        var width = Width + (modules * 2);
        var height = Height + (modules * 2);
        var result = new bool[width * height];
        for (var y = 0; y < Height; y++)
            Array.Copy(Modules, y * Width, result, ((y + modules) * width) + modules, Width);
        return new PkPassBarcodeMatrix(width, height, result);
    }
}

/// <summary>The outcome of encoding a pass barcode.</summary>
/// <param name="Matrix">The modules, or null when the barcode could not be drawn.</param>
/// <param name="Error">Why it could not be drawn, for the log and the fallback text.</param>
internal sealed record PkPassBarcodeResult(PkPassBarcodeMatrix? Matrix, string? Error)
{
    public static PkPassBarcodeResult Ok(PkPassBarcodeMatrix matrix) => new(matrix, null);
    public static PkPassBarcodeResult Unsupported(string error) => new(null, error);
}

/// <summary>Encodes the barcode of a Wallet pass.</summary>
internal static class PkPassBarcodes
{
    /// <summary>Encodes <paramref name="barcode"/> into a module matrix with its quiet zone.</summary>
    public static PkPassBarcodeResult Encode(PkPassBarcode barcode) => barcode.Kind switch
    {
        PkPassBarcodeKind.Qr => EncodeQr(barcode.Bytes),
        PkPassBarcodeKind.Pdf417 => PkPassPdf417.Encode(barcode.Bytes),
        PkPassBarcodeKind.Aztec => PkPassAztec.Encode(barcode.Bytes),
        PkPassBarcodeKind.Code128 => PkPassLinearBarcodes.EncodeCode128(barcode.Bytes),
        PkPassBarcodeKind.Code39 => PkPassLinearBarcodes.EncodeCode39(barcode.Bytes),
        PkPassBarcodeKind.Codabar => PkPassLinearBarcodes.EncodeCodabar(barcode.Bytes),
        PkPassBarcodeKind.Ean13 => PkPassLinearBarcodes.EncodeEan13(barcode.Bytes),
        PkPassBarcodeKind.I2of5 => PkPassLinearBarcodes.EncodeI2of5(barcode.Bytes),
        _ => PkPassBarcodeResult.Unsupported($"barcode format {barcode.Format} is not supported"),
    };

    private static PkPassBarcodeResult EncodeQr(byte[] data)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var code = generator.CreateQrCode(data, QRCodeGenerator.ECCLevel.M);
            var matrix = code.ModuleMatrix;
            var size = matrix.Count;
            var modules = new bool[size * size];
            for (var y = 0; y < size; y++)
            {
                var row = matrix[y];
                for (var x = 0; x < Math.Min(size, row.Length); x++)
                    modules[(y * size) + x] = row[x];
            }
            // QRCoder includes the 4-module quiet zone in ModuleMatrix; add it only when a build does not.
            var result = PkPassBarcodeMatrix.FromModules(size, size, modules);
            return PkPassBarcodeResult.Ok(HasQuietZone(result) ? result : result.WithQuietZone(4));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return PkPassBarcodeResult.Unsupported("the message does not fit a QR code: " + ex.Message);
        }
    }

    private static bool HasQuietZone(PkPassBarcodeMatrix matrix)
    {
        for (var i = 0; i < 4 && i < matrix.Width; i++)
        {
            for (var j = 0; j < matrix.Width; j++)
                if (matrix[i, j] || matrix[matrix.Height - 1 - i, j] || matrix[j, i] || matrix[j, matrix.Width - 1 - i])
                    return false;
        }
        return true;
    }
}
