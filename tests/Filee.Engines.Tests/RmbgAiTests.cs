// Fase 3 Juanvert: remove background AI (RMBG-1.4, converter id "rmbg-ai",
// preset "remove-background-ai"). Mode polos lama ("remove-background", color-to-alpha)
// harus tetap ada dan tetap jalan; test di file ini menjaga itu juga.
//
// TIDAK ADA test di sini yang mengunduh model atau menyentuh network. DownloadAsync
// sengaja tidak diuji: satu-satunya cara jujur mengujinya adalah unduhan asli 176 MB,
// dan itu bukan urusan test. Yang diuji: konstanta model, verifikasi hash file lokal,
// perilaku gagal anggun saat model belum ada, registrasi preset dan converter, dan
// (hanya bila model sudah ada di mesin) inferensi asli.
//
// Kontrak final (agen 1): Filee.Core.Ai.RmbgModel itu STATIS. Konstanta ConverterId,
// PresetId, DownloadUrl, ExpectedSizeBytes, ExpectedSha256, LicenseName, ModelCardUrl;
// ModelPath dan IsDownloaded statis; HashMatchesAsync internal (terlihat dari
// Filee.Engines.Tests lewat InternalsVisibleTo Filee.Core). Converter
// Filee.Engines.Ai.RmbgConverter(ILogger? logger = null), id "rmbg-ai", terdaftar
// selalu, edge gambar -> "png" dengan flag RemoveBackgroundAi dan DirectOnly.
// Karena model statis menunjuk lokasi data aplikasi yang sebenarnya, test yang butuh
// ketiadaan model SKIP anggun bila model sudah terunduh di mesin ini, dan test
// integrasi SKIP bila belum terunduh. Test tidak pernah menghapus atau menimpa model.
//
// Mengukur kecepatan di laptop: unduh model dulu lewat aplikasi, lalu jalankan
//   dotnet test tests/Filee.Engines.Tests --filter "FullyQualifiedName~RmbgAiTests" --logger "console;verbosity=detailed"
// Test integrasi menulis baris "RMBG-TIMING ..." (run pertama termasuk muat
// sesi ONNX, run kedua inferensi hangat).

using System.Diagnostics;
using System.Security.Cryptography;
using Filee.Core.Ai;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Ai;
using ImageMagick;
using ImageMagick.Drawing;

namespace Filee.Engines.Tests;

public class RmbgAiTests(EngineFixture fx, ITestOutputHelper output) : IClassFixture<EngineFixture>
{
    private const string ExpectedUrl =
        "https://huggingface.co/briaai/RMBG-1.4/resolve/main/onnx/model.onnx";
    private const string ExpectedSha256 =
        "8cafcf770b06757c4eaced21b1a88e57fd2b66de01b8045f35f01535ba742e0f";
    private const long ExpectedSizeBytes = 176_153_355;

    // ------------------------------------------------------------------ (a)

    [Fact]
    public void Model_constants_pin_the_exact_rmbg_1_4_download()
    {
        Assert.Equal("rmbg-ai", RmbgModel.ConverterId);
        Assert.Equal("remove-background-ai", RmbgModel.PresetId);

        Assert.Equal(ExpectedUrl, RmbgModel.DownloadUrl);
        Assert.StartsWith("https://", RmbgModel.DownloadUrl);
        Assert.EndsWith("/onnx/model.onnx", RmbgModel.DownloadUrl);

        Assert.Equal(ExpectedSha256, RmbgModel.ExpectedSha256);
        Assert.Equal(64, RmbgModel.ExpectedSha256.Length);
        Assert.All(RmbgModel.ExpectedSha256, c =>
            Assert.True(c is >= '0' and <= '9' or >= 'a' and <= 'f',
                $"karakter hash bukan heks kecil: '{c}'"));

        Assert.Equal(ExpectedSizeBytes, RmbgModel.ExpectedSizeBytes);
        Assert.Equal("bria-rmbg-1.4", RmbgModel.LicenseName);
        Assert.Equal("https://huggingface.co/briaai/RMBG-1.4", RmbgModel.ModelCardUrl);
    }

    // ------------------------------------------------------------------ (b)

    [Fact]
    public async Task Hash_verification_rejects_files_that_are_not_the_pinned_model()
    {
        // HashMatchesAsync membandingkan dengan pin SHA-256 model asli, jadi file
        // temp mana pun harus ditolak. Test ini TIDAK mengklaim menguji penerimaan
        // file yang benar: itu hanya bisa dibuktikan file model asli 176 MB, yang
        // tidak diunduh test. Yang dibuktikan di sini: file kecil, file rusak,
        // file parsial, dan file tidak ada semuanya false, bukan exception dan
        // bukan lolos diam-diam.
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "model-kecil.bin");
        var bytes = new byte[8192];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(i * 31 % 251);
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

        Assert.False(await RmbgModel.HashMatchesAsync(path, TestContext.Current.CancellationToken),
            "file kecil bukan model yang dipin, harus ditolak");

        bytes[4096] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
        Assert.False(await RmbgModel.HashMatchesAsync(path, TestContext.Current.CancellationToken),
            "file rusak satu byte harus ditolak verifikasi hash");

        // Sisa unduhan terputus: ada file, tapi jauh dari ukuran model asli.
        await File.WriteAllBytesAsync(path, new byte[1024], TestContext.Current.CancellationToken);
        Assert.False(await RmbgModel.HashMatchesAsync(path, TestContext.Current.CancellationToken),
            "file parsial harus ditolak verifikasi hash");

        Assert.False(await RmbgModel.HashMatchesAsync(
                Path.Combine(dir, "tidak-ada.bin"), TestContext.Current.CancellationToken),
            "file yang tidak ada harus false, bukan exception");
    }

    [Fact]
    public void Is_downloaded_agrees_with_the_file_at_the_model_path()
    {
        // Model statis tidak bisa diarahkan ke folder temp, jadi yang diasersi
        // adalah konsistensinya dengan file sebenarnya: IsDownloaded true hanya
        // bila file ada DAN ukurannya persis ExpectedSizeBytes (file parsial hasil
        // unduhan terputus tidak dihitung sudah terunduh). Test tidak menyentuh
        // file model itu sendiri.
        Assert.EndsWith("model.onnx", RmbgModel.ModelPath);
        var info = new FileInfo(RmbgModel.ModelPath);
        var expected = info.Exists && info.Length == RmbgModel.ExpectedSizeBytes;
        Assert.Equal(expected, RmbgModel.IsDownloaded);
    }

    // ------------------------------------------------------------------ (c)

    [Fact]
    public async Task Without_the_model_the_converter_refuses_with_a_clear_message()
    {
        Assert.SkipWhen(RmbgModel.IsDownloaded,
            "model sudah terunduh di mesin ini; penolakan tanpa model tidak bisa dinilai");
        var dir = fx.NewFolder();
        var converter = new RmbgConverter();

        var status = converter.GetStatus();
        Assert.False(status.IsAvailable,
            "tanpa model, converter tidak boleh mengaku tersedia");
        Assert.True(MentionsModel($"{status.ReasonKey} {status.Detail}"),
            $"alasan status harus menyebut model/unduhan, dapat: {status.ReasonKey} {status.Detail}");

        var source = SubjectImage(dir, "foto.jpg");
        var hashBefore = SHA256.HashData(
            await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        var allocator = new TempAllocator(dir);
        var step = new ConversionStep(source, "jpg", "png", AiPreset(), allocator, dir);

        var ex = await Assert.ThrowsAsync<ConversionRefusedException>(
            () => converter.ConvertAsync(step, null, TestContext.Current.CancellationToken));

        Assert.Equal("error.rmbg_model_missing", ex.ErrorKey);
        Assert.True(MentionsModel($"{ex.ErrorKey} {ex.Detail} {ex.Message}"),
            $"pesan penolakan harus menyebut model/unduhan, dapat: {ex.ErrorKey} {ex.Detail}");
        Assert.False(File.Exists(allocator.AllocatedPath),
            "penolakan tidak boleh meninggalkan file hasil");
        var hashAfter = SHA256.HashData(
            await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(hashBefore, hashAfter);
    }

    [Fact]
    public async Task Without_the_model_a_job_through_rmbg_ai_fails_gracefully()
    {
        Assert.SkipWhen(RmbgModel.IsDownloaded,
            "model sudah terunduh di mesin ini; kegagalan tanpa model tidak bisa dinilai");
        var dir = fx.NewFolder();
        var catalog = new ConverterCatalog([new RmbgConverter()]);
        var source = SubjectImage(dir, "foto.jpg");
        var hashBefore = SHA256.HashData(
            await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));

        var job = await fx.ConvertAsync([source], AiPreset(), catalog);

        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Empty(job.Outputs);
        var file = Assert.Single(job.Files);
        Assert.False(string.IsNullOrWhiteSpace(file.ErrorKey),
            "job gagal harus membawa ErrorKey yang bisa ditampilkan ke pengguna");
        var hashAfter = SHA256.HashData(
            await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(hashBefore, hashAfter);
    }

    [Fact]
    public async Task The_ai_preset_never_silently_falls_back_to_plain_removal()
    {
        // Registry fixture memakai model statis di lokasi aplikasi sebenarnya.
        // Bila model sudah terunduh, sukses AI asli tidak bisa dibedakan dari
        // fallback, jadi skip anggun.
        Assert.SkipWhen(RmbgModel.IsDownloaded,
            "model sudah terunduh di lokasi aplikasi; fallback tidak bisa dinilai");

        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "remove-background-ai");
        var dir = fx.NewFolder();
        var source = SubjectImage(dir, "foto.jpg");

        var job = await fx.ConvertAsync([source], preset);

        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Empty(job.Outputs);
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(job.Files).ErrorKey),
            "tanpa model, preset AI harus gagal dengan pesan, bukan diam-diam memakai mode polos");
    }

    // ------------------------------------------------------------------ (d)

    [Fact]
    public void Both_background_presets_are_registered_with_the_right_flags()
    {
        var presets = BuiltInData.CreatePresets();

        var ai = Assert.Single(presets, p => p.Id == "remove-background-ai");
        Assert.Equal("png", ai.TargetFormat);
        Assert.True(ai.Image.RemoveBackgroundAi,
            "preset AI harus menyalakan RemoveBackgroundAi");

        var plain = Assert.Single(presets, p => p.Id == "remove-background");
        Assert.Equal("png", plain.TargetFormat);
        Assert.True(plain.Image.RemoveBackground,
            "preset polos lama harus tetap ada apa adanya");
        Assert.False(plain.Image.RemoveBackgroundAi,
            "preset polos tidak boleh ikut menyalakan mode AI");
    }

    [Fact]
    public void Rmbg_ai_is_registered_and_only_writes_png()
    {
        var converter = Assert.Single(fx.Converters, c => c.Id == "rmbg-ai");

        Assert.Contains(converter.Edges, e => e.From == "jpg" && e.To == "png");
        Assert.Contains(converter.Edges, e => e.From == "png" && e.To == "png");
        // Hasil AI selalu PNG transparan; edge ke format lain berarti rute lain
        // ikut berubah (format tanpa alpha akan membuang mask-nya). Setiap edge
        // wajib berflag RemoveBackgroundAi dan DirectOnly, supaya konversi PNG
        // biasa tidak pernah diam-diam menjadi potongan AI dan edge ini tidak
        // pernah jadi hop di rute lain.
        Assert.All(converter.Edges, e =>
        {
            Assert.Equal("png", e.To);
            Assert.True(e.RemoveBackgroundAi,
                $"edge {e.From}->png harus berflag RemoveBackgroundAi");
            Assert.True(e.DirectOnly,
                $"edge {e.From}->png harus DirectOnly");
        });
    }

    [Fact]
    public async Task The_plain_preset_still_removes_a_plain_background()
    {
        var dir = fx.NewFolder();
        var source = Path.Combine(dir, "tanda-tangan.png");
        using (var image = new MagickImage(MagickColors.White, 200, 120))
        {
            new Drawables().FillColor(MagickColors.Black).Rectangle(60, 50, 140, 70).Draw(image);
            image.Write(source, MagickFormat.Png);
        }
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "remove-background");

        var job = await fx.ConvertAsync([source], preset);

        Assert.True(job.State == JobState.Completed,
            string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var result = new MagickImage(job.Outputs.Single());
        Assert.Equal(0, Pixel(result, 5, 5).A);     // kertas jadi transparan
        Assert.Equal(255, Pixel(result, 100, 60).A); // tinta tetap buram
    }

    // ------------------------------------------------------------------ (e)

    [Fact]
    public async Task Real_inference_makes_a_transparent_png_the_same_size()
    {
        Assert.SkipUnless(RmbgModel.IsDownloaded,
            $"model RMBG-1.4 belum ada di {RmbgModel.ModelPath}; unduh dulu lewat aplikasi " +
            "(test ini tidak mengunduh apa pun)");

        var dir = fx.NewFolder();
        var first = SubjectImage(dir, "foto-1.jpg");
        var second = SubjectImage(dir, "foto-2.jpg");
        var hashBefore = SHA256.HashData(
            await File.ReadAllBytesAsync(first, TestContext.Current.CancellationToken));
        var modifiedBefore = File.GetLastWriteTimeUtc(first);

        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "remove-background-ai");
        // Katalog berisi rmbg-ai saja, supaya hasil benar-benar dari inferensi
        // AI, bukan rute gambar biasa yang kebetulan lebih murah.
        var catalog = new ConverterCatalog([new RmbgConverter()]);

        var watch = Stopwatch.StartNew();
        var job = await fx.ConvertAsync([first], preset, catalog);
        watch.Stop();
        var firstSeconds = watch.Elapsed.TotalSeconds;

        watch.Restart();
        var warmJob = await fx.ConvertAsync([second], preset, catalog);
        watch.Stop();
        var warmSeconds = watch.Elapsed.TotalSeconds;

        // Angka kecepatan untuk Juan: run pertama termasuk muat sesi ONNX,
        // run kedua inferensi hangat pada gambar 640x480 yang sama.
        output.WriteLine(
            $"RMBG-TIMING model={RmbgModel.ModelPath} image=640x480 " +
            $"first_run={firstSeconds:F2}s (termasuk muat model) " +
            $"warm_run={warmSeconds:F2}s processors={Environment.ProcessorCount}");

        Assert.True(job.State == JobState.Completed,
            string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.True(warmJob.State == JobState.Completed,
            string.Join("; ", warmJob.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));

        var resultPath = Assert.Single(job.Outputs);
        Assert.NotEqual(first, resultPath);
        using var result = new MagickImage(resultPath);
        Assert.Equal(MagickFormat.Png, result.Format);
        Assert.Equal(640u, result.Width);
        Assert.Equal(480u, result.Height);
        Assert.True(result.HasAlpha, "hasil AI harus PNG transparan");

        var corner = Pixel(result, 5, 5);
        var subject = Pixel(result, 320, 260);
        Assert.True(corner.A < 128,
            $"sudut latar harus transparan, alpha={corner.A}");
        Assert.True(subject.A > 128,
            $"tengah subjek harus buram, alpha={subject.A}");
        Assert.True(corner.A < subject.A,
            $"mask terbalik? sudut alpha={corner.A}, subjek alpha={subject.A}");

        var hashAfter = SHA256.HashData(
            await File.ReadAllBytesAsync(first, TestContext.Current.CancellationToken));
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(modifiedBefore, File.GetLastWriteTimeUtc(first));
    }

    // ------------------------------------------------------------- helpers

    private static Preset AiPreset() => new()
    {
        Id = "remove-background-ai",
        TargetFormat = "png",
        Image = { RemoveBackgroundAi = true },
    };

    /// <summary>
    /// Gambar contoh 640x480: subjek elips merah gelap besar di tengah latar
    /// terang polos. Cukup salient untuk RMBG tanpa perlu foto asli, dan
    /// sudut (5,5) serta tengah (320,260) jadi titik asersi mask.
    /// </summary>
    private static string SubjectImage(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        using var image = new MagickImage(new MagickColor("#E8E8E8"), 640, 480);
        new Drawables()
            .FillColor(new MagickColor("#B03A2E")).Ellipse(320, 260, 150, 170, 0, 360)
            .FillColor(new MagickColor("#7B241C")).Ellipse(320, 260, 80, 100, 0, 360)
            .Draw(image);
        image.Quality = 92;
        image.Write(path, MagickFormat.Jpg);
        return path;
    }

    private static IMagickColor<byte> Pixel(IMagickImage<byte> image, int x, int y) =>
        image.GetPixels().GetPixel(x, y).ToColor()!;

    /// <summary>Pesan jelas = menyebut model atau unduhannya, dalam kunci lokalisasi atau detail.</summary>
    private static bool MentionsModel(string text) =>
        text.Contains("model", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("rmbg", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("download", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("unduh", StringComparison.OrdinalIgnoreCase);

    /// <summary>Allocator hasil tetap di folder test, supaya file hasil (atau ketiadaannya) bisa diasersi.</summary>
    private sealed class TempAllocator(string folder) : IOutputAllocator
    {
        public string AllocatedPath { get; private set; } = "";

        public string? Allocate(string extension, string? suffix = null)
        {
            AllocatedPath = Path.Combine(folder, $"hasil{suffix}.{extension}");
            return AllocatedPath;
        }
    }
}
