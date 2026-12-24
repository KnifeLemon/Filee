// The contract every conversion engine implements. Adding a new engine = one class implementing IConverter.
// See docs/ADDING-A-CONVERTER.md.

using Filee.Core.Presets;

namespace Filee.Core.Conversion;

/// <summary>
/// One direct conversion a converter can perform, e.g. <c>docx → pdf</c>.
/// </summary>
/// <param name="From">Source format id.</param>
/// <param name="To">Target format id. May equal <paramref name="From"/> (e.g. re-encode a JPG at lower quality).</param>
/// <param name="Cost">
/// Relative cost used by <see cref="RoutePlanner"/>. Use 10 for a normal direct conversion,
/// higher for lossy or slow paths. Multi-step routes add up their costs.
/// </param>
/// <param name="ImageSourcesOnly">
/// The edge is used only in routes that start from a raster image (<see cref="Formats.FormatCategory.Image"/>): image
/// tracing may follow ICNS → PNG, but must never redraw a PDF, a vector drawing or a video frame that became a PNG.
/// </param>
/// <param name="NotForImageSources">
/// The opposite: never used in routes that start from a raster image. PDF → SVG (the built-in writer, or LibreOffice)
/// keeps a PDF's vectors, but a photo that became a PDF would only come back as a picture inside an SVG, so images
/// are traced.
/// </param>
/// <param name="DirectOnly">
/// The edge is a route of its own only: the file being converted is a <paramref name="From"/> file and
/// <paramref name="To"/> is what the user asked for. PDF → PPTX puts pictures of the pages on slides; a Word document
/// rendered to PDF must not become pictures on slides, and a picture deck must not be a step towards ODP or PPSX.
/// </param>
/// <param name="FrameSequence">
/// The edge writes every frame of a video as numbered pictures into a folder (<see cref="Presets.MediaOptions.SaveEveryFrame"/>).
/// It is never part of an ordinary route (a video → JPG stays one still frame), and with
/// <see cref="RoutePlanner.Plan"/> asking for frames it is the whole route.
/// </param>
/// <param name="Unshaped">
/// The engine draws text one character after the other, left to right, without complex-script shaping (no joined
/// Arabic letters, no right-to-left order, no reordered vowel signs, conjuncts or placed marks). A source whose text
/// needs shaping is never routed through the edge: <see cref="JobQueue"/> asks the engine
/// (<see cref="ITextShapingCheck"/>) and plans again without it. Text the engine draws but has no widths for
/// (letters outside ASCII and Latin-1 other than full-width CJK — Polish, Turkish, Vietnamese, Greek, Cyrillic —
/// rhwp#8143) takes a route without the edge only when one exists.
/// </param>
/// <param name="MotionPhoto">
/// The edge takes the video out of a Live / Motion Photo (<see cref="Presets.MediaOptions.ExtractMotionPhoto"/>). It is
/// never part of an ordinary route (a photo → MP4 is otherwise a video of the still picture), and with
/// <see cref="RoutePlanner.Plan"/> asking for it it is the whole route.
/// </param>
/// <param name="LivePhoto">
/// The edge makes a Live / Motion Photo of a short clip of a video (<see cref="Presets.MediaOptions.LivePhoto"/>). It is
/// never part of an ordinary route (a video → JPG is otherwise one still frame), and with
/// <see cref="RoutePlanner.Plan"/> asking for it it is the whole route.
/// </param>
/// <param name="Ocr">
/// The edge recognizes the text of a scan or a picture and writes a searchable PDF (<see cref="Presets.PdfOptions.Ocr"/>).
/// It is never part of an ordinary route, and with <see cref="RoutePlanner.Plan"/>
/// asking for it the route starts with it.
/// </param>
/// <param name="Caption">
/// The edge transcribes speech to SRT subtitles or plain text using Whisper (<see cref="Presets.MediaOptions.Caption"/>).
/// </param>
/// <param name="Metadata">
/// The edge writes a file's metadata changes into a copy of it in its own format, the picture, sound or document itself
/// left as it is (<see cref="Presets.Preset.Metadata"/>). It is never part of an ordinary route, and with
/// <see cref="RoutePlanner.Plan"/> asking for it it is the whole route.
/// </param>
/// <param name="RemovesOnly">
/// With <paramref name="Metadata"/>: the edge takes the location or everything out and changes no single field
/// (Filee's own cleaner). It is used, before any other, for changes that ask for nothing else
/// (<see cref="Presets.MetadataEdits.RemovesOnly"/>).
/// </param>
/// <param name="Checked">
/// The engine draws only some of what a source can hold, and checks each file first (<see cref="ICapabilityCheck"/>):
/// when it names something it can't draw, <see cref="JobQueue"/> plans again without the edge, so the file takes the
/// route it would have taken without the engine. Only a route's first step, where the file is the one the engine
/// looked at.
/// </param>
/// <param name="DrawsNamed">
/// With <paramref name="Checked"/>: the engine converts a file it named something in as well, and the result says what
/// was left out (<see cref="ConversionStep.LeftOut"/>). Such a file goes only to a route with a
/// <paramref name="HandedOver"/> edge; without one it stays here, rather than taking a route that keeps less of it
/// without saying so.
/// </param>
/// <param name="HandedOver">
/// The edge is used only for a file the engine of a <paramref name="Checked"/> edge named something in, at a cost that
/// wins there: LibreOffice draws such a document or deck, while the cheaper built-in route keeps less of it. When the
/// engine fails on the file, <see cref="JobQueue"/> goes back to the one that named something.
/// </param>
/// <param name="Sources">
/// The edge is used only in routes that start from one of these formats (ids, lower case); null for every source.
/// WeasyPrint's HTML → PDF serves pages, Markdown and e-mails, which become HTML first, but must not become a hop for
/// a Word document or an e-book that the HTML writers could also turn into a page.
/// </param>
public readonly record struct ConversionEdge(
    string From, string To, int Cost = 10, bool ImageSourcesOnly = false, bool NotForImageSources = false,
    bool DirectOnly = false, bool FrameSequence = false, bool Unshaped = false, bool MotionPhoto = false, bool LivePhoto = false,
    bool Ocr = false, bool Caption = false, bool Translate = false, bool Metadata = false, bool Upscale = false,
    bool Checked = false, bool HandedOver = false, IReadOnlyList<string>? Sources = null, bool RemovesOnly = false,
    bool DrawsNamed = false);

/// <summary>
/// A conversion an engine refuses with a reason the user can act on, shown in their language (the file's
/// <see cref="FileResult.ErrorKey"/>) instead of "The engine reported an error".
/// </summary>
/// <param name="errorKey">Localization key of the reason, e.g. <c>error.too_many_frames</c>.</param>
/// <param name="detail">Non-localized detail shown after it in brackets (numbers, a name), or null.</param>
public sealed class ConversionRefusedException(string errorKey, string? detail = null)
    : Exception(detail is null ? errorKey : $"{errorKey} ({detail})")
{
    public string ErrorKey { get; } = errorKey;

    public string? Detail { get; } = detail;
}

/// <summary>Whether an engine can currently be used.</summary>
/// <param name="IsAvailable">True if conversions can run.</param>
/// <param name="ReasonKey">Localization key explaining why the engine is unavailable (e.g. <c>engine.reason.not_installed</c>).</param>
/// <param name="Detail">Extra, non-localized detail such as the program's path (shown as a tooltip).</param>
/// <param name="Version">Version label shown in Settings → Engines, e.g. <c>"Markdig 1.4.0"</c> or <c>"0.8.6"</c>.</param>
public sealed record EngineStatus(bool IsAvailable, string? ReasonKey = null, string? Detail = null, string? Version = null)
{
    public static EngineStatus Available(string? detail = null, string? version = null) => new(true, null, detail, version);
    public static EngineStatus Unavailable(string reasonKey, string? detail = null) => new(false, reasonKey, detail);
}

/// <summary>Hands out output paths to a converter.</summary>
public interface IOutputAllocator
{
    /// <summary>
    /// Returns the path the converter should write the next output file to.
    /// </summary>
    /// <param name="extension">
    /// Extension of the file being written, without dot. Empty asks for a folder path (archive extraction); the
    /// converter creates the folder.
    /// </param>
    /// <param name="suffix">Optional name suffix such as <c>"_p2"</c> when one input produces several files.</param>
    /// <returns>A path, or <c>null</c> if this output must be skipped (existing file + "skip" policy).</returns>
    string? Allocate(string extension, string? suffix = null);
}

/// <summary>Everything a converter needs to perform one step.</summary>
/// <param name="InputPath">File to read.</param>
/// <param name="From">Format id of <paramref name="InputPath"/>.</param>
/// <param name="To">Format id to produce.</param>
/// <param name="Preset">Options chosen by the user.</param>
/// <param name="Output">Where to write results.</param>
/// <param name="WorkDirectory">Private scratch directory for this job; deleted afterwards.</param>
/// <param name="FrameSequence">
/// The step takes a <see cref="ConversionEdge.FrameSequence"/> edge: every frame of the video becomes a picture of
/// format <paramref name="To"/> in one output folder.
/// </param>
/// <param name="Notice">
/// Records a note on a step that worked, as a localization key (e.g. <c>notice.pdf_not_smaller</c>): shown with the
/// file's result. Null when nobody listens.
/// </param>
/// <param name="CountedNotice">
/// Like <paramref name="Notice"/>, with what it counted: localization keys that take the count as <c>{0}</c>
/// ("tables: {0}"), shown after it. Null when nobody listens.
/// </param>
/// <param name="MissingFonts">
/// Reports document font families that aren't installed (and have no known metric-compatible installed substitute).
/// Rendering continues: graphical clients can offer trusted sources without blocking CLI or watched jobs.
/// </param>
/// <param name="OriginalSourcePath">The user's original input, before any intermediate conversion steps.</param>
/// <param name="MotionPhoto">
/// The step takes a <see cref="ConversionEdge.MotionPhoto"/> edge: the video of the Live / Motion Photo becomes the
/// output, not its still picture.
/// </param>
/// <param name="LivePhoto">
/// The step takes a <see cref="ConversionEdge.LivePhoto"/> edge: a clip of the video becomes a Live / Motion Photo
/// (<see cref="Presets.MediaOptions.LivePhoto"/> says which kind).
/// </param>
/// <param name="Caption">The step takes a <see cref="ConversionEdge.Caption"/> edge to transcribe speech to SRT subtitles using Whisper.</param>
/// <param name="LeftOut">
/// Reports what a step that worked drew only approximately or left out of the document (<see cref="LeftOutNotice"/>),
/// shown with the file's result. Null when nobody listens.
/// </param>
public sealed record ConversionStep(
    string InputPath,
    string From,
    string To,
    Preset Preset,
    IOutputAllocator Output,
    string WorkDirectory,
    bool FrameSequence = false,
    Action<string>? Notice = null,
    bool MotionPhoto = false,
    bool LivePhoto = false,
    Action<IReadOnlyList<string>>? MissingFonts = null,
    string? OriginalSourcePath = null,
    bool Caption = false,
    bool Translate = false,
    Action<LeftOutNotice>? LeftOut = null,
    Action<string, IReadOnlyList<NoticeCount>>? CountedNotice = null)
{
    /// <summary>The converter that will consume this step's output, if the route continues.</summary>
    public string? NextConverterId { get; init; }

    /// <summary>The password of an encrypted archive, when one was given or asked for (#1791); null otherwise.</summary>
    public ArchivePassword? ArchivePassword { get; init; }

    /// <summary>
    /// The route's result is a part the job joins with others (a merged PDF's pages, a multi-page TIFF's, a video's
    /// pictures, merged images), not a file of its own.
    /// </summary>
    public bool ForJoining { get; init; }

    /// <summary>The step writes the conversion's output: the route ends here and the job joins nothing.</summary>
    public bool WritesOutput => NextConverterId is null && !ForJoining;
}

/// <summary>One kind of thing an engine left out of a document or drew only approximately, and how many.</summary>
/// <param name="Key">
/// Localization key: with <paramref name="Count"/> 1 its <c>_one</c> form ("1 chart left out"), with more the key
/// itself with the number for {0} ("{0} charts left out").
/// </param>
/// <param name="Count">How many the document holds; 0 for a kind that isn't counted ("vertical text set horizontally").</param>
public sealed record LeftOutPart(string Key, int Count);

/// <summary>
/// A note on a document an engine converted without all of it: <paramref name="Key"/> is the localization key of the
/// sentence, whose {0} is the list of <paramref name="Parts"/> (each kind once, in the order given).
/// </summary>
public sealed record LeftOutNotice(string Key, IReadOnlyList<LeftOutPart> Parts);

/// <summary>
/// A conversion engine (ImageMagick, LibreOffice, rhwp, ...).
/// </summary>
/// <remarks>
/// Implementations must be thread-safe up to <see cref="MaxParallelism"/> concurrent calls,
/// must honour the cancellation token, and must never modify the input file.
/// </remarks>
public interface IConverter
{
    /// <summary>Stable id used in settings (engine priority, custom paths). Lower-case, no spaces.</summary>
    string Id { get; }

    /// <summary>Human readable engine name (not localized, e.g. "LibreOffice").</summary>
    string DisplayName { get; }

    /// <summary>Direct conversions this engine supports.</summary>
    IReadOnlyList<ConversionEdge> Edges { get; }

    /// <summary>How many conversions may run at the same time. 0 means "one per CPU core".</summary>
    int MaxParallelism { get; }

    /// <summary>Checks if the engine is installed / usable. Should be cheap; results may be cached.</summary>
    EngineStatus GetStatus();

    /// <summary>Performs one conversion step and returns the files that were written.</summary>
    Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// An engine that turns and mirrors images (<see cref="ImageOptions.Rotation"/>, <see cref="ImageOptions.Flip"/>) in
/// some of its conversions. A route through none of those can't rotate or flip: <see cref="JobQueue"/> refuses it
/// rather than write the file unturned (a PDF or a video copied "as rotated"), and it turns the image in the first
/// step that can, not again in a later one.
/// </summary>
public interface IImageTransformer
{
    /// <summary>True if converting <paramref name="from"/> → <paramref name="to"/> applies the rotation and flip.</summary>
    bool Transforms(string from, string to);
}

/// <summary>
/// An engine that can cheaply estimate the working memory a conversion step needs from its input file's header
/// (width, height, channels and bit depth) before starting it, so <see cref="ImageMemoryGate"/> can hold back new
/// parallel starts when free physical memory is low.
/// </summary>
public interface IMemoryEstimator
{
    /// <summary>
    /// Estimated working memory in bytes for converting <paramref name="inputPath"/> from <paramref name="from"/>
    /// to <paramref name="to"/>, or 0 when it cannot be read cheaply.
    /// </summary>
    long EstimateBytes(string inputPath, string from, string to);
}

/// <summary>
/// The scripts of a file's text an engine would draw wrong, from one scan.
/// </summary>
/// <param name="NeedsShaping">
/// The name of the first script that needs complex-script shaping (e.g. "Gujarati"), or null. Takes precedence:
/// <see cref="JobQueue"/> refuses a file with it (or routes it around the engine), never merely reroutes it for
/// <paramref name="WithoutWidths"/>.
/// </param>
/// <param name="WithoutWidths">
/// The name of the first script the engine draws but has no widths for (e.g. "Latin Extended" or "Cyrillic"), or
/// null. Weaker than <paramref name="NeedsShaping"/>: such a file is not refused for it, <see cref="JobQueue"/>
/// only takes a route without the unshaped edge when one exists.
/// </param>
public sealed record TextScripts(string? NeedsShaping, string? WithoutWidths);

/// <summary>
/// An engine with <see cref="ConversionEdge.Unshaped"/> edges: tells whether a source file has text that needs
/// complex-script shaping (Arabic, Hebrew, the Indic scripts, Thai, ...), which those edges would draw broken,
/// or text the engine has no widths for (letters outside ASCII and Latin-1 other than full-width CJK — Polish,
/// Turkish, Vietnamese, Greek, Cyrillic, ...), which they lay out wrong.
/// </summary>
public interface ITextShapingCheck
{
    /// <summary>
    /// Scans the text of <paramref name="sourcePath"/> once and answers both questions. Quick: it scans the file's
    /// text, it doesn't convert it — and it is asked again when the file is converted again, never cached.
    /// </summary>
    /// <param name="sourceFormat">Format id of the file.</param>
    TextScripts ScanScripts(string sourcePath, string sourceFormat);
}

/// <summary>
/// An engine with <see cref="ConversionEdge.Checked"/> edges: names the first thing in a source file it can't draw
/// yet (vertical text, an OLE object, an EMF picture, ...), or null when it draws the whole file.
/// </summary>
public interface ICapabilityCheck
{
    /// <summary>
    /// Looks through <paramref name="sourcePath"/> without converting it. Quick, asked again on every conversion.
    /// </summary>
    /// <param name="sourceFormat">Format id of the file.</param>
    string? FirstUnsupported(string sourcePath, string sourceFormat);

    /// <summary>
    /// Whether the engine reads the file at all, though it named something in it: false for one in a format only
    /// another engine reads (Word 6.0, PowerPoint 95), which doesn't come back when that engine fails on it.
    /// </summary>
    bool Reads(string sourcePath, string sourceFormat) => true;
}

/// <summary>
/// An engine that opens envelopes: files that wrap one file of another format, such as a signed .p7m around a PDF or
/// an XML invoice. Which format is inside is known only from the file, so <see cref="JobQueue"/> asks before planning
/// and plans the route from that format, with the engine's step to it first (<see cref="RoutePlanner.PlanThrough"/>).
/// The engine has an edge from the envelope to every format it can find inside.
/// </summary>
public interface IEnvelopeOpener
{
    /// <summary>True for an envelope format this engine opens.</summary>
    bool Opens(string format);

    /// <summary>
    /// The format id of the file inside <paramref name="path"/> (an envelope of <paramref name="format"/>). Throws
    /// <see cref="ConversionRefusedException"/> when it can't be opened or holds nothing Filee converts.
    /// </summary>
    string InnerFormat(string path, string format);
}

/// <summary>
/// An engine that reads which audio format a video's sound is copied into as it is (<see cref="BuiltInData.SameAsAudio"/>).
/// <see cref="JobQueue"/> asks before planning, and plans the route to that format.
/// </summary>
public interface IAudioCopyTarget
{
    /// <summary>
    /// The audio format id that holds the codec of the sound track <paramref name="path"/> would give. Throws
    /// <see cref="ConversionRefusedException"/> when the file has no sound.
    /// </summary>
    Task<string> AudioCopyTargetAsync(string path, CancellationToken cancellationToken);
}

/// <summary>A PDF to merge and the name of its original source file.</summary>
/// <param name="PdfPath">The PDF path, possibly produced by conversion or OCR.</param>
/// <param name="SourceName">The original source's basename, including its extension, without directories.</param>
/// <param name="BlankPageAfter">Whether to put a blank page after this source in the merged PDF.</param>
public sealed record PdfMergeInput(string PdfPath, string SourceName, bool BlankPageAfter = false);

/// <summary>The paper size and orientation shared by every page of a merged PDF.</summary>
/// <param name="Paper">The target paper, or the visible physical size of the first imported page.</param>
/// <param name="Orientation">The target orientation, chosen once from the first imported page when automatic.</param>
public readonly record struct PdfMergePaper(PdfSheetPaper Paper, PdfSheetOrientation Orientation);

/// <summary>Merges several PDF files into one. Implemented by the PDF engine.</summary>
public interface IPdfMerger
{
    /// <summary>Imports the input PDFs in order and writes their pages and supported structure into one PDF.</summary>
    /// <param name="inputs">PDFs and original source names in the order to merge.</param>
    /// <param name="outputPath">File to create.</param>
    /// <param name="sourceBookmarks">Add a parent bookmark for each original source file.</param>
    /// <param name="paper">Fit merged pages to this paper, or null to preserve their original geometry.</param>
    /// <param name="cancellationToken">Cancels the merge without modifying the inputs.</param>
    Task MergeAsync(IReadOnlyList<PdfMergeInput> inputs, string outputPath, bool sourceBookmarks, PdfMergePaper? paper,
        CancellationToken cancellationToken);
}

/// <summary>
/// Adds a watermark and page numbers to a finished PDF and locks it with a password
/// (<see cref="Presets.PdfOptions.FinishesPdf"/>). Implemented by the PDF engine; <see cref="JobQueue"/> runs it on
/// every PDF a job writes, whichever engine made it, and on a merged PDF once, after merging.
/// </summary>
public interface IPdfFinisher
{
    /// <summary>Rewrites <paramref name="path"/> in place.</summary>
    Task FinishAsync(string path, Presets.PdfOptions options, CancellationToken cancellationToken);
}

/// <summary>
/// Makes a finished PDF a PDF/A (<see cref="Presets.DocumentOptions.PdfA"/>). Implemented by the PDF engine (built in)
/// and the Ghostscript engine; <see cref="JobQueue"/> runs them after the finishing on every PDF a job writes,
/// whichever engine made it, and on a merged PDF once, so the box means the same for every route. They are tried in
/// engine order until one makes the PDF PDF/A.
/// </summary>
public interface IPdfArchiver
{
    /// <summary>
    /// Rewrites <paramref name="path"/> in place as PDF/A, unless it already is one and <paramref name="changed"/> is
    /// false (LibreOffice and Skia write PDF/A themselves; a watermark added since breaks it).
    /// </summary>
    /// <returns>What it did; <see cref="PdfArchiveOutcome.NotArchived"/> when it can't (Ghostscript isn't installed):
    /// the PDF is left as it is.</returns>
    /// <exception cref="ConversionRefusedException">This PDF can't be made to conform here (its error key says why);
    /// the PDF is left as it is and the next archiver gets it.</exception>
    Task<PdfArchiveOutcome> ArchiveAsync(string path, bool changed, string workDirectory, CancellationToken cancellationToken);
}

/// <summary>What <see cref="IPdfArchiver.ArchiveAsync"/> did with a PDF.</summary>
public enum PdfArchiveOutcome
{
    /// <summary>It couldn't (Ghostscript isn't installed): the PDF is left as it is.</summary>
    NotArchived,

    /// <summary>The PDF is PDF/A: rewritten, or kept because it already was one.</summary>
    Archived,

    /// <summary>Rewritten as PDF/A from a PDF with form fields, which are no longer fields in it.</summary>
    ArchivedWithoutFormFields,
}

/// <summary>
/// Writes TIFF pages (and every page of multi-page TIFFs) into one multi-page TIFF, in order. Implemented by the
/// ImageMagick engine; <see cref="JobQueue"/> uses it when a preset sets <see cref="Presets.ImageOptions.MultiPageTiff"/>.
/// </summary>
public interface ITiffMerger
{
    Task MergeAsync(IReadOnlyList<string> inputPaths, string outputPath, Presets.ImageOptions options, CancellationToken cancellationToken);
}

/// <summary>
/// Joins several videos or audio files into one, one after the other, turns pictures into one slideshow video, or
/// encodes a numbered image sequence into one video ("Merge videos", "Merge audio", "Video from images", "Frames to
/// video"). Implemented by the FFmpeg engine; <see cref="JobQueue"/> uses it for <see cref="Preset.JoinsIntoOneMedia"/>
/// and <see cref="Preset.EncodesFrameSequence"/>.
/// </summary>
public interface IMediaJoiner
{
    /// <summary>
    /// Writes every file of <paramref name="inputPaths"/>, in order, into <paramref name="outputPath"/>: video or audio
    /// clips back to back, pictures shown one after the other (<see cref="MediaOptions.Slideshow"/>), or a numbered
    /// image sequence (<see cref="MediaOptions.FrameSequence"/>). Into MP4, audio files among the videos are music:
    /// played in their order under the videos (<see cref="MediaOptions.LoopMusic"/>).
    /// </summary>
    /// <param name="inputPaths">Videos, audio files, or pictures (frames directly readable by FFmpeg, or intermediate PNGs).</param>
    /// <param name="outputPath">File to create; removed again when the join fails.</param>
    /// <param name="format">Target format id, e.g. <c>"mp4"</c>, <c>"mov"</c>, <c>"mkv"</c>, <c>"webm"</c> or <c>"m4a"</c>.</param>
    /// <param name="preset">Options, e.g. <see cref="MediaOptions.SlideSeconds"/> or <see cref="MediaOptions.SequenceFrameRate"/>.</param>
    /// <param name="workDirectory">Scratch directory for intermediate files; deleted after the job.</param>
    Task JoinAsync(IReadOnlyList<string> inputPaths, string outputPath, string format, Preset preset,
        string workDirectory, IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Puts several pictures into one image, one under another or side by side ("Merge images"). Implemented by the
/// ImageMagick engine; <see cref="JobQueue"/> uses it when a preset merges pictures (<see cref="Preset.JoinsImages"/>).
/// </summary>
public interface IImageJoiner
{
    /// <summary>True if pictures of <paramref name="format"/> are read as they are; others become PNG first.</summary>
    bool CanRead(string format);

    /// <summary>True if the merged image can be written as <paramref name="format"/>.</summary>
    bool CanWrite(string format);

    /// <summary>
    /// Writes the pictures of <paramref name="inputs"/>, in order, into one image laid out as
    /// <paramref name="options"/> say (<see cref="ImageOptions.JoinDirection"/>, …). Refuses with
    /// <c>error.merged_image_too_large</c> when the image would be too large to make.
    /// </summary>
    /// <param name="inputs">Each picture and its format id.</param>
    /// <param name="outputPath">File to create.</param>
    /// <param name="format">Target format id, one <see cref="CanWrite"/> takes.</param>
    Task JoinAsync(IReadOnlyList<(string Path, string Format)> inputs, string outputPath, string format, ImageOptions options,
        IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Stacks the bands of two or more GeoTIFF rasters, in order, into one multi-band GeoTIFF ("Stack bands"). Implemented
/// by the ImageMagick engine; <see cref="JobQueue"/> uses it when a preset stacks bands (<see cref="Preset.StacksBands"/>).
/// </summary>
public interface IRasterBandStacker
{
    /// <summary>
    /// Reads the GeoTIFFs of <paramref name="inputPaths"/> in order, checks that their size, sample type, grid and
    /// no-data value match, and writes every band in order into <paramref name="outputPath"/> with the first file's
    /// GeoTIFF tags.
    /// </summary>
    /// <param name="inputPaths">GeoTIFF files to stack, in band order.</param>
    /// <param name="outputPath">File to create.</param>
    /// <param name="options">TIFF output options (compression, DPI).</param>
    Task StackAsync(IReadOnlyList<string> inputPaths, string outputPath, ImageOptions options,
        IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Packs several files, unchanged, into one archive ("Compress into one archive"). Implemented by the archive engine;
/// <see cref="JobQueue"/> uses it when a preset sets <see cref="ArchiveOptions.CombineIntoOne"/>.
/// </summary>
public interface IFileCombiner
{
    /// <summary>True if files can be packed into <paramref name="format"/> now (e.g. the tool it needs is installed).</summary>
    bool CanCombineInto(string format);

    /// <summary>Writes every file of <paramref name="inputPaths"/> into one archive of <paramref name="format"/>.</summary>
    /// <param name="inputPaths">Files to pack, stored under their own names (renamed "name (2)" on clashes).</param>
    /// <param name="outputPath">Archive to create; written only when complete.</param>
    /// <param name="format">Archive format id, e.g. <c>"zip"</c>.</param>
    /// <param name="preset">Options, e.g. <see cref="ArchiveOptions.Level"/>.</param>
    /// <param name="workDirectory">Scratch directory for intermediate files; deleted after the job.</param>
    Task CombineAsync(IReadOnlyList<string> inputPaths, string outputPath, string format, Preset preset,
        string workDirectory, IProgress<double>? progress, CancellationToken cancellationToken);
}
