// An RC4-encrypted PDF with an empty open password whose objects sit in an encrypted object stream (#2470, as
// Aspose.Pdf writes them): PdfPig failed in its trailer with an InvalidCastException, so PDF → DOCX failed.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Filee.Engines.Pdf;

namespace Filee.Engines.Tests;

public class EncryptedObjectStreamTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Fact]
    public void An_encrypted_pdf_with_object_streams_is_read()
    {
        var path = Path.Combine(fx.NewFolder(), "aspose.pdf");
        File.WriteAllBytes(path, EncryptedWithObjectStream("Hello encrypted"));

        var text = PdfDocumentReader.PlainText(PdfDocumentReader.ReadText(path));

        Assert.Contains("Hello encrypted", text);
        Assert.Equal(EncryptedWithObjectStream("Hello encrypted"), File.ReadAllBytes(path)); // the file isn't changed
    }

    [Fact]
    public void An_encrypted_pdf_with_object_streams_becomes_slides_and_svg()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "aspose.pdf");
        File.WriteAllBytes(path, EncryptedWithObjectStream("Hello encrypted"));

        var slides = 0;
        PdfDocumentReader.ReadSlides(path, _ => [0], Path.Combine(folder, "media"), 72, _ => slides++, TestContext.Current.CancellationToken);
        Assert.Equal(1, slides);

        var svg = Path.Combine(folder, "page.svg");
        PdfSvgWriter.Write(path, _ => [0], (_, _) => svg, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("<svg", File.ReadAllText(svg));
    }

    private static readonly byte[] Padding = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
    private static readonly byte[] Id = Convert.FromHexString("0123456789ABCDEF0123456789ABCDEF");

    /// <summary>
    /// A one-page PDF, Standard security R2 (RC4, 40 bits), empty user password: catalog, pages, page and font in an
    /// encrypted object stream, the content stream and the encryption dictionary at top level, a cross-reference stream.
    /// </summary>
    private static byte[] EncryptedWithObjectStream(string words)
    {
        var owner = Rc4(MD5.HashData(Encoding.ASCII.GetBytes("owner").Concat(Padding).Take(32).ToArray())[..5], Padding);
        const int Permissions = -4;
        var key = MD5.HashData([.. Padding, .. owner, .. BitConverter.GetBytes(Permissions), .. Id])[..5];
        var user = Rc4(key, Padding);
        byte[] Seal(int number, byte[] data) =>
            Rc4(MD5.HashData([.. key, (byte)number, (byte)(number >> 8), (byte)(number >> 16), 0, 0])[..10], data);

        string[] packed =
        [
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        ];
        int[] packedNumbers = [1, 2, 3, 5];
        var body = new StringBuilder();
        var header = new StringBuilder();
        for (var i = 0; i < packed.Length; i++)
        {
            header.Append(CultureInfo.InvariantCulture, $"{packedNumbers[i]} {body.Length} ");
            body.Append(packed[i]).Append('\n');
        }
        var objectStream = Encoding.ASCII.GetBytes(header + body.ToString());

        var pdf = new MemoryStream();
        var offsets = new Dictionary<int, long>();
        void Write(string s) => pdf.Write(Encoding.ASCII.GetBytes(s));
        void Stream(int number, string dictionary, byte[] data)
        {
            offsets[number] = pdf.Position;
            Write($"{number} 0 obj\n<<{dictionary}/Length {data.Length}>>\nstream\n");
            pdf.Write(data);
            Write("\nendstream\nendobj\n");
        }
        Write("%PDF-1.7\n%\u00e2\u00e3\n");
        Stream(4, "", Seal(4, Encoding.ASCII.GetBytes($"BT /F1 24 Tf 72 700 Td ({words}) Tj ET")));
        offsets[6] = pdf.Position;
        Write($"6 0 obj\n<</Filter/Standard/V 1/R 2/O<{Convert.ToHexString(owner)}>/U<{Convert.ToHexString(user)}>/P {Permissions}>>\nendobj\n");
        Stream(7, $"/Type/ObjStm/N {packed.Length}/First {header.Length}", Seal(7, objectStream));

        // Cross-reference stream (never encrypted): type, field 2, field 3 with widths 1, 4, 2.
        offsets[8] = pdf.Position;
        var rows = new List<byte>();
        void Row(int type, long second, int third) =>
            rows.AddRange([(byte)type, (byte)(second >> 24), (byte)(second >> 16), (byte)(second >> 8), (byte)second, (byte)(third >> 8), (byte)third]);
        Row(0, 0, 0xFFFF);
        for (var number = 1; number <= 8; number++)
        {
            if (Array.IndexOf(packedNumbers, number) is var index and >= 0)
                Row(2, 7, index);
            else
                Row(1, offsets[number], 0);
        }
        var id = Convert.ToHexString(Id);
        Stream(8, $"/Type/XRef/Size 9/W[1 4 2]/Root 1 0 R/Encrypt 6 0 R/ID[<{id}><{id}>]", [.. rows]);
        Write($"startxref\n{offsets[8]}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var output = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 0xFF;
            j = (j + s[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
            output[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 0xFF]);
        }
        return output;
    }
}
