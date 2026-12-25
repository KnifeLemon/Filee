// Anything → PPTX slides without PowerPoint, LibreOffice or Pandoc: a reader from DocumentReaders turns the source into
// the document model and PptxWriter makes a slide per heading (Pandoc's rules), with title, section and content
// slides, lists, tables, pictures and code.
//
// OpenDocument presentations (ODP, OTP, FODP, and SXI / STI) are decks already: read into the slide model with their
// masters, notes and hidden slides (OdfDrawReader, editable) and written slide for slide by PptxDeckWriter, as PPTX, a
// slide show (PPSX), a template (POTX) or the macro-enabled kind of each (without macros). Their edges cost 8 too, below
// LibreOffice's fallback (25), are DirectOnly (a deck written here is no step to another format) and Checked: a deck with
// what the model doesn't have (animations and transitions, videos, form controls, WordArt, objects without a picture)
// takes LibreOffice's route where LibreOffice is installed. Without it the check names nothing, since the other route
// left leads through a Word document, which keeps only the text and pictures: the deck is written here, and its result
// says what was left out.
//
// Two edges per source format of the others:
//  * the conversion to PPTX itself costs 8 (as the DOCX and ODT writers), below Pandoc's slides (20), and is
//    DirectOnly, so a document → PDF never takes the shortcut through slides and LibreOffice's cheap PPTX → PDF;
//  * as a step towards other presentation formats (Markdown → PPTX → ODP / PPT through LibreOffice) it costs as much
//    as a fallback (25), so it is only taken where nothing else reaches the target.
// PDF has slides of its own (PdfSlidesConverter); the PowerPoint formats themselves are the OOXML engine's job.
// PowerPoint 97–2003 (PPT) is the exception: its slides are written out as the PPTX package it translates to
// (Office/Ppt), one edge at the writer's cost, checked so that a PowerPoint 95 file takes LibreOffice.

using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Pptx;
using Filee.Engines.Infrastructure;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Office.Ppt;
using Filee.Engines.Slides;

namespace Filee.Engines.Office;

/// <summary>Writes PPTX slides with the built-in PresentationML writer.</summary>
public sealed class PptxWriterConverter : IConverter, ICapabilityCheck
{
    /// <summary>Below Pandoc's slides (20) even when Pandoc stands first in the engine order and this writer last (8 + 9).</summary>
    internal const int Cost = 8;

    /// <summary>As a step to ODP, PPT, ...: as expensive as LibreOffice's fallback edges.</summary>
    internal const int StepCost = 25;

    /// <summary>Formats that don't become document slides: presentations already, and PDF (its own slides).</summary>
    private static readonly HashSet<string> NotSources = new(StringComparer.OrdinalIgnoreCase) { "pptx", "pptm", "potx", "potm", "ppsx", "ppsm", "pdf", PptReader.Format };

    private readonly Func<bool> _findLibreOffice;
    private bool? _pandoc;

    /// <param name="libreOfficeInstalled">Whether LibreOffice is there (tests stand one in); <see cref="LibreOfficeConverter.Installed"/> by default.</param>
    public PptxWriterConverter(Func<bool>? libreOfficeInstalled = null) => _findLibreOffice = libreOfficeInstalled ?? LibreOfficeConverter.Installed;

    public string Id => "pptx-writer";
    public string DisplayName => "PPTX writer (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges
    {
        get
        {
            var sources = Sources(_pandoc ??= PandocConverter.Locate() is not null).ToList();
            return
            [
                .. sources.Select(from => new ConversionEdge(from, "pptx", Cost, DirectOnly: true, Checked: DocumentReaders.Checked(from))),
                .. sources.Select(from => new ConversionEdge(from, "pptx", StepCost, Checked: DocumentReaders.Checked(from))),
                new ConversionEdge(PptReader.Format, "pptx", Cost, Checked: true),
                .. from source in OdfDrawReader.Presentations
                   from to in PptxDeckWriter.Targets
                   select new ConversionEdge(source, to, Cost, DirectOnly: true, Checked: true),
            ];
        }
    }

    /// <summary>
    /// For an OpenDocument presentation, the first thing in it that would be left out, when LibreOffice is there to take
    /// it; for a document, a Word 6.0 / 95 or Works file with a .doc or .wps name, which the DOC reader doesn't read.
    /// </summary>
    public string? FirstUnsupported(string sourcePath, string sourceFormat) =>
        !IsPresentation(sourceFormat) ? DocumentReaders.Unsupported(sourcePath, sourceFormat)
        : _findLibreOffice() ? SlideFormats.FirstUnsupported(sourcePath, sourceFormat, editable: true)
        : null;

    private static bool IsPresentation(string format) => OdfDrawReader.Presentations.Contains(format, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Sources(bool pandoc) => DocumentReaders.Formats(pandoc).Where(f => !NotSources.Contains(f))
        // OpenDocument presentations are decks already, not documents to lay out on slides.
        .Where(f => !IsPresentation(f));

    public EngineStatus GetStatus()
    {
        _pandoc = PandocConverter.Locate() is not null;
        return EngineStatus.Available(string.Join(", ", Sources(_pandoc.Value).Append(PptReader.Format).Select(f => f.ToUpperInvariant())) + " → PPTX; " +
                                      string.Join(", ", OdfDrawReader.Presentations.Select(f => f.ToUpperInvariant())) + " → " + string.Join(", ", PptxDeckWriter.Targets.Select(f => f.ToUpperInvariant())), EngineVersions.BuiltIn);
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(0.1);
        if (step.From == PptReader.Format)
        {
            if (step.Output.Allocate("pptx") is not { } package)
                return [];
            var kinds = await Task.Run(() => PptReader.ToPptx(step.InputPath, package, cancellationToken: cancellationToken), cancellationToken);
            var leftOut = new SlideLeftOut();
            foreach (var (kind, count) in kinds)
                leftOut.Add(kind, count);
            if (!leftOut.IsEmpty)
                step.LeftOut?.Invoke(new LeftOutNotice("notice.renderer_left_out", leftOut.Parts));
            progress?.Report(1);
            return [package];
        }
        if (IsPresentation(step.From))
            return await ConvertDeckAsync(step, progress, cancellationToken);
        var document = await DocumentReaders.ReadAsync(step.InputPath, step.From, step.WorkDirectory, cancellationToken);
        progress?.Report(0.6);

        var output = step.Output.Allocate("pptx");
        if (output is null)
            return [];
        await Task.Run(() => PptxWriter.Write(document, output, cancellationToken), cancellationToken);
        progress?.Report(1);
        return [output];
    }

    /// <summary>An OpenDocument presentation slide for slide, with a note of what was left out.</summary>
    private async Task<IReadOnlyList<string>> ConvertDeckAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var deck = await Task.Run(() => OdfDrawReader.Read(step.InputPath, cancellationToken: cancellationToken, editable: true), cancellationToken);
        progress?.Report(0.5);
        if (step.Output.Allocate(step.To) is not { } output)
            return [];
        await Task.Run(() => PptxDeckWriter.Write(deck, output, step.To, cancellationToken: cancellationToken), cancellationToken);
        if (PptxDeckWriter.LeftOut(deck) is { Count: > 0 } leftOut)
            step.LeftOut?.Invoke(new LeftOutNotice(_findLibreOffice() ? "notice.renderer_left_out" : "notice.renderer_left_out_libreoffice", leftOut));
        progress?.Report(1);
        return [output];
    }
}
