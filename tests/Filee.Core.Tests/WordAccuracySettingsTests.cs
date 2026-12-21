// Fase 2 Juanvert: mode opsional Akurasi Word (Word COM).
// Kontrak bersama: AppSettings.UseWordAccuracy (bool, default false), converter id "word-com",
// notice "notice.word_fallback_rhwp" bila setting menyala tetapi Word tidak bisa dipakai.
//
// Batas yang jujur: di baseline fase1-scope tidak ada API routing yang menerima UseWordAccuracy
// (ConverterCatalog hanya tahu converter terdaftar + status + Priority, JobQueue hanya menerima
// catalog). Jadi test di file ini menguji lapisan terdekat yang benar-benar bisa diakses dari
// test: default dan persistensi setting, serta perilaku planner/katalog yang menjadi tumpuan
// fallback (word-com tidak terdaftar / tidak tersedia -> rute rhwp tetap ada). Asersi notice
// fallback TIDAK ditulis di sini karena titik pasangnya (siapa yang menyalakan
// FileResult.NoticeKey saat setting on) tidak ada di kontrak API yang bisa dipanggil test;
// mengarangnya lewat FakeConverter.Notice hanya menguji fake-nya sendiri. Koordinator perlu
// memastikan notice itu teruji di lapisan tempat agen 1/3 memasangnya, atau memberi API-nya.

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class WordAccuracySettingsTests
{
    [Fact]
    public void Word_accuracy_is_off_by_default()
    {
        Assert.False(new AppSettings().UseWordAccuracy);
    }

    [Fact]
    public void Word_accuracy_survives_a_settings_round_trip()
    {
        var json = JsonSerializer.Serialize(new AppSettings { UseWordAccuracy = true });

        var back = JsonSerializer.Deserialize<AppSettings>(json);

        Assert.NotNull(back);
        Assert.True(back.UseWordAccuracy);
    }

    [Fact]
    public void Settings_written_before_word_accuracy_existed_read_as_off()
    {
        // Settings lama tidak punya field-nya: harus terbaca mati, bukan menyala atau gagal parse.
        var back = JsonSerializer.Deserialize<AppSettings>("{}");

        Assert.NotNull(back);
        Assert.False(back.UseWordAccuracy);
    }

    /// <summary>
    /// Graf rute DOCX ke PDF yang nyata di baseline: hwpx-writer (docx/docm ke hwpx, cost 10)
    /// lalu rhwp (hwpx ke pdf, Unshaped). Tanpa word-com terdaftar, rute itu harus tetap utuh,
    /// inilah rute yang dipakai saat setting mati maupun saat fallback.
    /// </summary>
    private static ConverterCatalog CatalogWithoutWordCom(params IConverter[] extra)
    {
        var writer = new FakeConverter("hwpx-writer",
            new ConversionEdge("docx", "hwpx"), new ConversionEdge("docm", "hwpx"));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf", Unshaped: true));
        return new ConverterCatalog([writer, rhwp, .. extra]) { Priority = new AppSettings().EnginePriority };
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("docm")]
    public void Without_word_com_registered_the_route_to_pdf_still_goes_through_rhwp(string from)
    {
        var planner = CatalogWithoutWordCom().CreatePlanner();

        var route = planner.Plan(from, "pdf");

        Assert.NotNull(route);
        Assert.Equal(["hwpx-writer", "rhwp"], route.Steps.Select(s => s.Converter.Id));
        Assert.DoesNotContain(route.Steps, s => s.Converter.Id == "word-com");
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("docm")]
    public void An_unavailable_word_com_does_not_block_the_rhwp_route(string from)
    {
        // Setting menyala tetapi Word tidak ada: converter terdaftar namun statusnya tidak
        // tersedia. Katalog harus mengeluarkannya dari planner dan rute rhwp tetap ketemu,
        // bukan gagal total. (Notice-nya sendiri: lihat catatan di kepala file.)
        var wordCom = new FakeConverter("word-com",
            new ConversionEdge("docx", "pdf"), new ConversionEdge("docm", "pdf"), new ConversionEdge("doc", "pdf"))
        {
            Available = false,
        };

        var route = CatalogWithoutWordCom(wordCom).CreatePlanner().Plan(from, "pdf");

        Assert.NotNull(route);
        Assert.Equal(["hwpx-writer", "rhwp"], route.Steps.Select(s => s.Converter.Id));
    }
}
