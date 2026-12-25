// THE place where conversion engines are registered. Adding an engine = one line in CreateAll.

using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Engines.Archives;
using Filee.Engines.Cad;
using Filee.Engines.Data;
using Filee.Engines.Drawings;
using Filee.Engines.Ebooks;
using Filee.Engines.Email;
using Filee.Engines.Fonts;
using Filee.Engines.Formats;
using Filee.Engines.Geo;
using Filee.Engines.Hwp;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Icns;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Media;
using Filee.Engines.Metadata;
using Filee.Engines.Models3D;
using Filee.Engines.Ocr;
using Filee.Engines.Office;
using Filee.Engines.Pdf;
using Filee.Engines.Signed;
using Filee.Engines.Subtitles;
using Filee.Engines.Text;
using Filee.Engines.Typesetting;
using Filee.Engines.Vector;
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
    /// <param name="loggers">
    /// The app's log; FFmpeg writes which hardware encoders work and when one failed, LibreOffice when a file needed
    /// its container repacked.
    /// </param>
    /// <remarks>With the administrator policy that turns AI off (<see cref="AiPolicy"/>), the AI engines are left out.</remarks>
    public static IReadOnlyList<IConverter> CreateAll(EngineEnvironment env, ILoggerFactory? loggers = null) =>
        SheetPrintConverter.WithFallback([.. Every(env, loggers).Where(c => !AiPolicy.DisablesAi || !AiPolicy.ConverterIds.Contains(c.Id))]);

    private static IConverter[] Every(EngineEnvironment env, ILoggerFactory? loggers) =>
    [
        new MagickImageConverter(loggers?.CreateLogger<MagickImageConverter>()),
        new FolderIsoConverter(),
        new PdfSharpConverter(),
        new PdfiumConverter(),
        new HwpTextConverter(),
        new MarkdownConverter(),
        new SpreadsheetConverter(),
        new SheetPrintConverter(),
        new OoxmlConverter(),
        new Office.Slides.SlidesMarkdownConverter(),
        new HwpxConverter(loggers?.CreateLogger<HwpxConverter>()),
        new FileeRendererConverter(),
        new Translation.TranslatorConverter(loggers?.CreateLogger<Translation.TranslatorConverter>()),
        new ArchiveConverter(loggers?.CreateLogger<ArchiveConverter>()),
        new VectorConverter(),
        new EmbroideryConverter(),
        new Palettes.PaletteConverter(),
        new IcnsConverter(),
        new FontConverter(),
        new DocxWriterConverter(loggers?.CreateLogger<DocxWriterConverter>()),
        new OdtWriterConverter(),
        new RtfWriterConverter(),
        new Uyap.UyapWriterConverter(),
        new MarkupConverter(),
        new PptxWriterConverter(),
        new OdpWriterConverter(),
        new OdfVariantConverter(),
        new PdfTextConverter(),
        new PdfSlidesConverter(),
        new PdfSvgConverter(),
        new PdfTablesConverter(),
        new PdfPostScriptConverter(loggers?.CreateLogger<PdfPostScriptConverter>()),
        new DocumentTablesConverter(),
        new EmlConverter(),
        new P7mConverter(),
        new WordBackupConverter(),
        new BackupConverter(),
        new HlsPlaylistConverter(),
        new DataConverter(),
        new FcpXmlConverter(),
        new SubtitleConverter(),
        new Music.MidiConverter(),
        new Media.Audacity.AudacityConverter(),
        new WicImageConverter(),
        new WhisperConverter(loggers?.CreateLogger<WhisperConverter>()),
        new MetadataCleanerConverter(),
        new ExifToolConverter(),
        new Upscale.UpscalerConverter(loggers?.CreateLogger<Upscale.UpscalerConverter>()),
        new FfmpegConverter(loggers?.CreateLogger<FfmpegConverter>()),
        new CadConverter(),
        new DrawingConverter(),
        new Djvu.DjvuConverter(),
        new Gcode.GcodeConverter(loggers?.CreateLogger<Gcode.GcodeConverter>()),
        new ModelConverter(),
        new MayoConverter(),
        new ImageTo3DConverter(),
        new GeoConverter(),
        new EbookConverter(),
        new PandocConverter(),
        new GhostscriptConverter(),
        new VisionConverter(), // before Tesseract: a Mac's OCR step (Tesseract reads the languages Vision doesn't)
        new TesseractConverter(loggers?.CreateLogger<TesseractConverter>()),
        new CalibreConverter(),
        new WeasyPrintConverter(),
        new LibreOfficeConverter(env, loggers?.CreateLogger<LibreOfficeConverter>()),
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
