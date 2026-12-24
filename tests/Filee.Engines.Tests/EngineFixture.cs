using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines;
using Filee.Engines.Infrastructure;
using ImageMagick;

namespace Filee.Engines.Tests;

/// <summary>Real engines + a temp folder with generated sample files.</summary>
public sealed class EngineFixture : IDisposable
{
    public EngineFixture()
    {
        Directory.CreateDirectory(Root);
        var env = new EngineEnvironment(Path.Combine(Root, "data"));
        Converters = EngineRegistry.CreateAll(env);
        Catalog = new ConverterCatalog(Converters) { Priority = new AppSettings().EnginePriority };
        RhwpCatalog = new ConverterCatalog(Converters.Where(c => c.Id != "layout")) { Priority = Catalog.Priority };
    }

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "filee-engine-tests", Guid.NewGuid().ToString("N")[..8]);
    public IReadOnlyList<IConverter> Converters { get; }
    public ConverterCatalog Catalog { get; }

    /// <summary>
    /// The engines without the Filee renderer, as with its switch in Settings → Engines off: documents go to PDF through
    /// the HWPX writer and rhwp. Only for tests about that route; a test about a document uses <see cref="Catalog"/>.
    /// </summary>
    public ConverterCatalog RhwpCatalog { get; }

    /// <summary>Writes a small 한글 document with the built-in HWPX writer (no external engine needed).</summary>
    public async Task<string> MakeHwpxAsync(string folder)
    {
        var txt = Path.Combine(folder, "sample.txt");
        await File.WriteAllTextAsync(txt, "Filee 한글 문서 테스트\n\n두 번째 문단입니다. 文件转换 Hello");
        var job = await ConvertAsync([txt], new Preset { TargetFormat = "hwpx" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    /// <summary>Creates a fresh sub folder for one test.</summary>
    public string NewFolder()
    {
        var dir = Path.Combine(Root, Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Writes a 320×200 gradient image with a transparent corner in the given format.</summary>
    public static string MakeImage(string folder, string name, MagickFormat format, uint width = 320, uint height = 200)
    {
        using var image = new MagickImage("gradient:#7F77DD-#1D9E75", width, height);
        image.Alpha(AlphaAction.Set);
        // Punch a fully transparent 40×40 hole in the top-left corner (RGBA = 0).
        using (var pixels = image.GetPixels())
            pixels.SetArea(0, 0, 40, 40, new byte[40 * 40 * image.ChannelCount]);
        var path = Path.Combine(folder, name);
        image.Write(path, format);
        return path;
    }

    /// <summary>Writes a multi-page TIFF.</summary>
    public static string MakeMultiPageTiff(string folder, int pages)
    {
        using var collection = new MagickImageCollection();
        for (var i = 0; i < pages; i++)
            collection.Add(new MagickImage(i % 2 == 0 ? MagickColors.Coral : MagickColors.Teal, 120, 80));
        var path = Path.Combine(folder, "pages.tiff");
        collection.Write(path, MagickFormat.Tiff);
        return path;
    }

    /// <param name="catalog">Other engines than <see cref="Catalog"/>, e.g. one of them set up differently.</param>
    /// <param name="askArchivePassword">Answers the password window of an encrypted archive (#1791).</param>
    /// <param name="archivePassword">The password given up front, as the CLI's --password.</param>
    public async Task<ConversionJob> ConvertAsync(IReadOnlyList<string> sources, Preset preset, ConverterCatalog? catalog = null,
        Func<ArchivePasswordRequest, CancellationToken, Task<string?>>? askArchivePassword = null, ArchivePassword? archivePassword = null,
        Action<ConversionJob>? onJob = null)
    {
        await using var queue = new JobQueue(catalog ?? Catalog, EngineRegistry.FindPdfMerger(Converters),
            combiner: EngineRegistry.FindFileCombiner(Converters), tiffMerger: EngineRegistry.FindTiffMerger(Converters),
            mediaJoiner: EngineRegistry.FindMediaJoiner(Converters));
        var job = new ConversionJob(sources, preset, preset.Name)
        {
            AskArchivePassword = askArchivePassword,
            ArchivePassword = archivePassword,
        };
        onJob?.Invoke(job);
        await queue.RunAsync(job);
        return job;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}

/// <summary>
/// The engine tests convert as the app does by default: the Filee renderer is on for all of them, set before any test
/// starts. A test about the route without it uses <see cref="EngineFixture.RhwpCatalog"/>.
/// </summary>
internal static class FileeRendererOn
{
    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255", Justification = "The tests read no settings, where the renderer is on by default.")]
    internal static void Initialize() => EngineEnvironment.FileeRenderer = true;
}
