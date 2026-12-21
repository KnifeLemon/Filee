// THE place where conversion engines are registered. Adding an engine = one line in CreateAll.
//
// Fase 1 (fork pribadi Juan): scope dipotong ke DOCX, PDF, gambar, spreadsheet, dan markdown.
// Engine lain (video, audio, CAD, ebook, arsip, OCR, dan seterusnya) tidak didaftarkan di sini,
// jadi tidak muncul di aplikasi. Kode engine-nya dihapus bertahap per kelompok sesudah ini.

using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Engines.Hwp;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Office;
using Filee.Engines.Pdf;
using Filee.Engines.Text;
using Filee.Engines.Wic;
using Microsoft.Extensions.Logging;

namespace Filee.Engines;

/// <summary>Creates every built-in converter.</summary>
public static class EngineRegistry
{
    /// <summary>
    /// Instantiates all converters. Order only matters as a tie-breaker when no priority is set, so it mirrors
    /// AppSettings.EnginePriority: built-in engines first, the optional downloads last. Software installed on the
    /// system (Microsoft Office, a system-wide LibreOffice) is never used.
    /// </summary>
    /// <param name="loggers">The app's log.</param>
    /// <remarks>With the administrator policy that turns AI off (<see cref="AiPolicy"/>), the AI engines are left out.</remarks>
    public static IReadOnlyList<IConverter> CreateAll(EngineEnvironment env, ILoggerFactory? loggers = null) =>
        [.. Every(env, loggers).Where(c => !AiPolicy.DisablesAi || !AiPolicy.ConverterIds.Contains(c.Id))];

    private static IConverter[] Every(EngineEnvironment env, ILoggerFactory? loggers) =>
    [
        new MagickImageConverter(loggers?.CreateLogger<MagickImageConverter>()),
        new PdfSharpConverter(),
        new PdfiumConverter(),
        new RhwpConverter(),
        new MarkdownConverter(),
        new SpreadsheetConverter(),
        new OoxmlConverter(),
        new DocxWriterConverter(loggers?.CreateLogger<DocxWriterConverter>()),
        new PdfTextConverter(),
        new WicImageConverter(),
    ];

    /// <summary>Finds the PDF merger among the converters.</summary>
    public static IPdfMerger? FindPdfMerger(IEnumerable<IConverter> converters) =>
        converters.OfType<IPdfMerger>().FirstOrDefault();

    /// <summary>Finds the engine that writes several pages into one multi-page TIFF.</summary>
    public static ITiffMerger? FindTiffMerger(IEnumerable<IConverter> converters) =>
        converters.OfType<ITiffMerger>().FirstOrDefault();

    /// <summary>Finds the engine that packs several files into one archive ("Compress into one archive").</summary>
    public static IFileCombiner? FindFileCombiner(IEnumerable<IConverter> converters) =>
        converters.OfType<IFileCombiner>().FirstOrDefault();

    /// <summary>The engine that joins videos, audio files and pictures into one (FFmpeg).</summary>
    public static IMediaJoiner? FindMediaJoiner(IEnumerable<IConverter> converters) =>
        converters.OfType<IMediaJoiner>().FirstOrDefault();
}
