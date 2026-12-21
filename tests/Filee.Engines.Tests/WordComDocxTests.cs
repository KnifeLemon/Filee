// Fase 2 Juanvert: mode opsional Akurasi Word lewat Word COM (converter id "word-com",
// class WordComConverter di namespace Filee.Engines.Word, rute docx/docm/doc ke pdf).
//
// Pola skip mengikuti DocumentEngineTests: Assert.SkipUnless dengan alasan jelas, tidak ada
// skip permanen. Deteksi Word sengaja lewat kontrak IConverter (terdaftar di registry dan
// GetStatus().IsAvailable), bukan nama helper internal seperti IsWordInstalled(), supaya test
// tidak rapuh bila nama helper itu beda. Asumsi kontrak yang dipakai test ini: word-com
// terdaftar di EngineRegistry.CreateAll dan statusnya mencerminkan ada/tidaknya Word di mesin
// ini, bukan nilai AppSettings.UseWordAccuracy (fixture tidak punya API untuk menyalakan
// setting itu; lihat WordAccuracySettingsTests di Filee.Core.Tests untuk batas notice-nya).
//
// Nama kelas mengandung "Docx" supaya ikut filter verifikasi Engines "Docx|Pdf".

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Engines.Tests;

public class WordComDocxTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private IConverter? WordCom => fx.Converters.SingleOrDefault(c => c.Id == "word-com");

    /// <summary>Converter word-com yang siap jalan; skip anggun bila Windows/Word tidak ada.</summary>
    private IConverter RequireWord()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(),
            "Word COM hanya ada di Windows; mesin ini bukan Windows");
        var converter = WordCom;
        Assert.SkipUnless(converter is not null,
            "converter word-com tidak terdaftar di EngineRegistry");
        var status = fx.Catalog.StatusOf(converter!);
        Assert.SkipUnless(status.IsAvailable,
            $"Microsoft Word tidak terdeteksi atau tidak bisa dipakai ({status.ReasonKey} {status.Detail})".Trim());
        return converter!;
    }

    [Fact]
    public void Word_com_declares_docx_docm_and_doc_to_pdf_edges()
    {
        var converter = WordCom;
        Assert.SkipUnless(converter is not null,
            "converter word-com tidak terdaftar di EngineRegistry");

        var edges = converter!.Edges;
        foreach (var from in new[] { "docx", "docm", "doc" })
            Assert.Contains(edges, e => e.From == from && e.To == "pdf");
        // Mode ini hanya untuk hasil PDF; edge ke format lain berarti rute lain ikut berubah.
        Assert.All(edges, e => Assert.Equal("pdf", e.To));
    }

    [Fact]
    public void Word_com_is_not_available_off_windows()
    {
        var converter = WordCom;
        Assert.SkipUnless(converter is not null && !OperatingSystem.IsWindows(),
            "hanya untuk mesin non-Windows dengan word-com terdaftar");

        Assert.False(fx.Catalog.StatusOf(converter!).IsAvailable,
            "Word COM tidak boleh mengaku tersedia di luar Windows");
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("docm")]
    public void Without_word_com_the_real_registry_still_routes_to_pdf_through_rhwp(string from)
    {
        // Rute fallback yang nyata (bukan fake): registry asli tanpa word-com, prioritas
        // default. Ini rute saat setting mati dan saat Word tidak ada.
        var rhwp = fx.Converters.SingleOrDefault(c => c.Id == "rhwp");
        Assert.SkipUnless(rhwp is not null && fx.Catalog.StatusOf(rhwp).IsAvailable,
            "rhwp tidak tersedia di mesin ini, rute fallback tidak bisa dinilai");

        var catalog = new ConverterCatalog(fx.Converters.Where(c => c.Id != "word-com"))
        {
            Priority = new AppSettings().EnginePriority,
        };
        var route = catalog.CreatePlanner().Plan(from, "pdf");

        Assert.NotNull(route);
        Assert.DoesNotContain(route.Steps, s => s.Converter.Id == "word-com");
        Assert.Equal("rhwp", route.Steps[^1].Converter.Id);
    }

    [Fact]
    public async Task Word_com_converts_a_docx_to_pdf_without_touching_the_original()
    {
        var converter = RequireWord();
        var dir = fx.NewFolder();
        var docx = new DocxBuilder()
            .Paragraph(DocxBuilder.P(DocxBuilder.R("Juanvert Akurasi Word: dokumen contoh.")))
            .Paragraph(DocxBuilder.P(DocxBuilder.R("Baris kedua supaya PDF-nya tidak kosong.")))
            .Save(Path.Combine(dir, "contoh.docx"));

        await ConvertWithWordAsync(converter, docx);
    }

    [Fact]
    public async Task Word_com_converts_a_docm_to_pdf_without_touching_the_original()
    {
        var converter = RequireWord();
        var dir = fx.NewFolder();
        var docx = new DocxBuilder()
            .Paragraph(DocxBuilder.P(DocxBuilder.R("Juanvert Akurasi Word: contoh docm tanpa makro.")))
            .Save(Path.Combine(dir, "contoh.docx"));
        var docm = MakeMacroFreeDocm(docx, Path.Combine(dir, "contoh.docm"));

        await ConvertWithWordAsync(converter, docm);
    }

    // .doc lama (format biner OLE) tidak diuji integrasinya: membuatnya tanpa Word berarti
    // mengarang fixture biner. Rute doc ke pdf hanya diasersi deklarasinya di test edge di atas.

    /// <summary>
    /// Konversi lewat katalog berisi word-com saja, supaya hasil PDF benar-benar dari Word,
    /// bukan rute rhwp yang kebetulan lebih murah. Asersi: job selesai, PDF ada dan berawalan
    /// %PDF, file asli tidak berubah (hash dan waktu modifikasi sama), tidak ada notice
    /// fallback, dan tidak ada proses WINWORD baru yang tertinggal. Proses yang sudah jalan
    /// sebelum test tidak disentuh dan tidak dihitung; tidak ada proses yang dibunuh.
    /// </summary>
    private async Task ConvertWithWordAsync(IConverter converter, string source)
    {
        var hashBefore = SHA256.HashData(await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        var modifiedBefore = File.GetLastWriteTimeUtc(source);
        var wordBefore = WinwordPids();

        var catalog = new ConverterCatalog([converter]) { UseWordAccuracy = true };
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = "pdf" }, catalog);

        Assert.True(job.State == JobState.Completed,
            string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var pdf = Assert.Single(job.Outputs);
        Assert.True(File.Exists(pdf), $"PDF hasil tidak ada: {pdf}");
        var bytes = await File.ReadAllBytesAsync(pdf, TestContext.Current.CancellationToken);
        Assert.True(bytes.Length > 500, $"PDF hasil terlalu kecil ({bytes.Length} byte), kemungkinan kosong");
        Assert.Equal("%PDF"u8.ToArray(), bytes[..4]);
        Assert.NotEqual("notice.word_fallback_rhwp", Assert.Single(job.Files).NoticeKey);

        var hashAfter = SHA256.HashData(await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(modifiedBefore, File.GetLastWriteTimeUtc(source));

        // Word yang dibuka converter harus ditutup lagi olehnya. Beri waktu prosesnya keluar
        // sendiri; WINWORD baru yang masih hidup sesudah itu adalah yatim dari konversi ini
        // (kecuali pengguna membuka Word sendiri persis saat test jalan).
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        var orphans = WinwordPids().Except(wordBefore).ToList();
        while (orphans.Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(500, TestContext.Current.CancellationToken);
            orphans = WinwordPids().Except(wordBefore).ToList();
        }
        Assert.True(orphans.Count == 0,
            $"proses WINWORD baru tertinggal sesudah konversi (pid {string.Join(", ", orphans)})");
    }

    private static HashSet<int> WinwordPids()
    {
        var processes = Process.GetProcessesByName("WINWORD");
        try
        {
            return processes.Select(p => p.Id).ToHashSet();
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    /// <summary>
    /// .docm tanpa makro yang jujur: paket yang sama dengan .docx contoh, hanya content type
    /// part utamanya diganti ke macroEnabled. Tidak ada vbaProject karangan; Word membuka
    /// .docm tanpa makro seperti ini. Bila Word menolaknya, test docm gagal dan itu temuan
    /// nyata soal fixture ini, bukan disembunyikan.
    /// </summary>
    private static string MakeMacroFreeDocm(string docxPath, string docmPath)
    {
        const string docxMain = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
        const string docmMain = "application/vnd.ms-word.document.macroEnabled.main+xml";
        var replaced = false;

        using var source = ZipFile.OpenRead(docxPath);
        using var target = ZipFile.Open(docmPath, ZipArchiveMode.Create);
        foreach (var entry in source.Entries)
        {
            var copy = target.CreateEntry(entry.FullName);
            using var input = entry.Open();
            using var output = copy.Open();
            if (entry.FullName == "[Content_Types].xml")
            {
                using var reader = new StreamReader(input, Encoding.UTF8);
                var xml = reader.ReadToEnd();
                replaced = xml.Contains(docxMain, StringComparison.Ordinal);
                var bytes = new UTF8Encoding(false).GetBytes(xml.Replace(docxMain, docmMain, StringComparison.Ordinal));
                output.Write(bytes);
            }
            else
            {
                input.CopyTo(output);
            }
        }

        Assert.True(replaced, "content type utama docx tidak ketemu, fixture docm tidak terbentuk");
        return docmPath;
    }
}
