// The slide decks Filee's slide renderer reads (PptxSlideReader, PowerPoint 97–2003 through the PPTX package it
// translates to; OpenDocument presentations through OdfDrawReader): the Filee renderer takes them to PDF and to a
// picture per slide. A reader for another deck format adds its format here.

using Filee.Engines.Odf.Draw;

namespace Filee.Engines.Slides;

internal static class SlideFormats
{
    /// <summary>
    /// PowerPoint 2007+ decks: presentations, macro-enabled ones, templates and slide shows; PowerPoint 97–2003
    /// (.ppt, .pps, .pot), read as the PPTX package it translates to (SlidePackage); and OpenDocument presentations and
    /// templates, packaged or flat (Odf/Draw).
    /// </summary>
    public static readonly string[] Decks = ["pptx", "pptm", "potx", "potm", "ppsx", "ppsm", "ppt", .. OdfDrawReader.Presentations];

    /// <summary>What a deck becomes through the slide renderer.</summary>
    public static readonly string[] Targets = ["pdf", "png", "jpg"];

    /// <summary>
    /// Reads a deck of format <paramref name="format"/> with its reader (PPT goes through PptxSlideReader too), with what
    /// the renderer leaves out of it or draws another way (<see cref="SlideDeck.LeftOut"/>).
    /// </summary>
    public static SlideDeck Read(string path, string format, CancellationToken cancellationToken) =>
        OdfDrawReader.Presentations.Contains(format, StringComparer.OrdinalIgnoreCase)
            ? OdfDrawReader.Read(path, cancellationToken: cancellationToken)
            : PptxSlideReader.Read(path, cancellationToken: cancellationToken, leftOut: true);

    /// <summary>The first thing in the deck its reader doesn't draw (the capability check of the format); null when it draws everything.</summary>
    /// <param name="forOdp">For the ODP writer, which also keeps what the renderer only draws roughly (3D).</param>
    /// <param name="editable">
    /// For a deck written as another one: also what a picture doesn't show (animations, videos) of an OpenDocument
    /// presentation, and what is on the hidden slides of a PowerPoint one.
    /// </param>
    public static string? FirstUnsupported(string path, string format, CancellationToken cancellationToken = default, bool forOdp = false, bool editable = false) =>
        OdfDrawReader.Presentations.Contains(format, StringComparer.OrdinalIgnoreCase)
            ? OdfDrawReader.FirstUnsupported(path, cancellationToken, editable)
            : SlideCapabilities.FirstUnsupported(path, cancellationToken, forOdp, editable);
}
