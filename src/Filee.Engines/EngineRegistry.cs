// THE place where conversion engines are registered. Adding an engine = one line in CreateAll.
//
// Fase 1 (fork pribadi Juan): scope dipotong ke DOCX, PDF, gambar, spreadsheet, dan markdown.
// Engine lain (video, audio, CAD, ebook, arsip, OCR, dan seterusnya) tidak didaftarkan di sini,
// jadi tidak muncul di aplikasi. Kode engine-nya dihapus bertahap per kelompok sesudah ini.

using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Engines.Ai;
using Filee.Engines.Hwp;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Icns;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Office;
using Filee.Engines.Pdf;
using Filee.Engines.Text;
using Filee.Engines.Vector;
using Filee.Engines.Wic;
using Filee.Engines.Word;
using Microsoft.Extensions.Logging;

namespace Filee.Engines;

/// <summary>Creates every built-in converter.</summary>
public static class EngineRegistry
{
    /// <summary>
    /// Instantiates all converters. Order only matters as a tie-breaker when no priority is set, so it mirrors
    /// AppSettings.EnginePriority: built-in engines first, the optional downloads last. Software installed on the
    /// system is never used, with one opt-in exception (Fase 2, Akurasi Word): Microsoft Word is registered when
    /// detected, and routed to only while AppSettings.UseWordAccuracy is on (the gate is in ConverterCatalog).
    /// </summary>
    /// <param name="loggers">The app's log.</param>
    /// <remarks>With the administrator policy that turns AI off (<see cref="AiPolicy"/>), the AI engines are left out.</remarks>
    public static IReadOnlyList<IConverter> CreateAll(EngineEnvironment env, ILoggerFactory? loggers = null) =>
        [.. Every(env, loggers).Where(c => !AiPolicy.DisablesAi || !AiPolicy.ConverterIds.Contains(c.Id))];

    private static IConverter[] Every(EngineEnvironment env, ILoggerFactory? loggers)
    {
        List<IConverter> converters =
        [
            new MagickImageConverter(),
            new PdfSharpConverter(),
            new PdfiumConverter(),
            new RhwpConverter(),
            // Jembatan DOCX/XLSX/PPTX ke HWPX, tanpa ini rute DOCX ke PDF putus (rhwp hanya membaca HWP/HWPX).
            new HwpxConverter(loggers?.CreateLogger<HwpxConverter>()),
            new MarkdownConverter(),
            new SpreadsheetConverter(),
            new OoxmlConverter(),
            new DocxWriterConverter(loggers?.CreateLogger<DocxWriterConverter>()),
            new PdfTextConverter(),
            new WicImageConverter(),
            // Jembatan yang terbukti perlu dari graf rute (audit 21 Des 2026): tanpa Unhwp, DOCX/XLSX/TXT ke MD/HTML
            // putus dan DOCX ke TXT hanya lewat PDF; tanpa PdfTables, slice XLSX di donut PDF putus; tanpa
            // DocumentTables, DOCX/HTML ke XLSX/CSV/ODS putus; tanpa Vector, slice trace SVG di donut gambar dan
            // SVG ke PNG/PDF putus; tanpa Icns, preset ICNS dan sumber .icns di donut gambar putus.
            new UnhwpConverter(),
            new PdfTablesConverter(),
            new DocumentTablesConverter(),
            new VectorConverter(),
            new IcnsConverter(),
        ];
        // Fase 3 (Hapus Background AI): always registered, unlike Word below. The model is downloadable from
        // inside the app, so the engine (and its preset) must be discoverable before the download: GetStatus
        // reports it unavailable with the reason until RmbgModel.IsDownloaded, the planner then leaves it out,
        // and the UI offers the consented download instead. It can never become the default image route: its
        // edges are flagged RemoveBackgroundAi and ordinary planning skips them (RoutePlanner). With the
        // administrator AI policy on, CreateAll filters it out like Whisper.
        converters.Add(new RmbgConverter(loggers?.CreateLogger<RmbgConverter>()));
        // Fase 2 (Akurasi Word): registered only where Word is detected, so a machine without Word never sees the
        // engine at all. Registration alone must not make Word the default renderer; ConverterCatalog keeps it out
        // of every planner until the user turns the setting on.
        if (IsWordInstalled(loggers?.CreateLogger("Filee.Engines.EngineRegistry")))
            converters.Add(new WordComConverter(loggers?.CreateLogger<WordComConverter>()));
        return [.. converters];
    }

    /// <summary>
    /// Whether Microsoft Word is installed, by its COM ProgID. A ProgID lookup only reads the registry: it does
    /// not start Word and touches no network. Windows-only; everywhere else Word accuracy simply doesn't exist.
    /// </summary>
    private static bool IsWordInstalled(ILogger? log)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            return Type.GetTypeFromProgID("Word.Application") is not null;
        }
        catch (Exception ex)
        {
            // A broken COM registration must not stop start-up: no Word engine, the rhwp route stays the only one.
            log?.LogWarning(ex, "Could not check whether Microsoft Word is installed; the Word accuracy engine stays off");
            return false;
        }
    }

    /// <summary>Finds the PDF merger among the converters.</summary>
    public static IPdfMerger? FindPdfMerger(IEnumerable<IConverter> converters) =>
        converters.OfType<IPdfMerger>().FirstOrDefault();

    /// <summary>Finds the engine that writes several pages into one multi-page TIFF.</summary>
    public static ITiffMerger? FindTiffMerger(IEnumerable<IConverter> converters) =>
        converters.OfType<ITiffMerger>().FirstOrDefault();
}
