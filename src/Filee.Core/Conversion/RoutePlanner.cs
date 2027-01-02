// Finds the cheapest chain of converters from a source format to a target format.
//
// Why a graph search: engines only know direct conversions (edges). Many useful conversions need
// two hops, e.g. HWPX → PDF (rhwp) → PNG (PDFium). Treating formats as nodes and converter edges as
// weighted arcs lets new engines automatically unlock new routes without touching any other code.

using Filee.Core.Formats;

namespace Filee.Core.Conversion;

/// <summary>One hop of a route.</summary>
/// <param name="FrameSequence">The hop saves every frame of a video (<see cref="ConversionEdge.FrameSequence"/>).</param>
/// <param name="Unshaped">The hop draws text without complex-script shaping (<see cref="ConversionEdge.Unshaped"/>).</param>
/// <param name="MotionPhoto">The hop takes the video of a Live / Motion Photo (<see cref="ConversionEdge.MotionPhoto"/>).</param>
/// <param name="LivePhoto">The hop makes a Live / Motion Photo of a video (<see cref="ConversionEdge.LivePhoto"/>).</param>
/// <param name="Caption">The hop transcribes speech to SRT subtitles using Whisper (<see cref="ConversionEdge.Caption"/>).</param>
/// <param name="Metadata">The hop writes metadata changes only (<see cref="ConversionEdge.Metadata"/>).</param>
/// <param name="Cover">The hop writes cover art changes only (<see cref="ConversionEdge.Cover"/>).</param>
/// <param name="Slices">The hop cuts the finished picture into PNG tiles (<see cref="ConversionEdge.Slices"/>).</param>
public sealed record RouteStep(IConverter Converter, string From, string To, bool FrameSequence = false, bool Unshaped = false,
    bool MotionPhoto = false, bool LivePhoto = false, bool Caption = false, bool Translate = false, bool Metadata = false,
    bool Upscale = false, bool Cover = false, bool Slices = false, bool Browser = false);

/// <summary>A planned conversion from one format to another.</summary>
public sealed record Route(IReadOnlyList<RouteStep> Steps, int Cost)
{
    /// <summary>Index of the first step that turns and mirrors images (<see cref="IImageTransformer"/>), or -1.</summary>
    public int FirstTransformStep()
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            if (Steps[i].Converter is IImageTransformer transformer && transformer.Transforms(Steps[i].From, Steps[i].To))
                return i;
        }
        return -1;
    }
}

/// <summary>Plans conversion routes over the available converters.</summary>
public sealed class RoutePlanner
{
    /// <summary>Maximum number of hops. Longer chains are almost always lossy and slow.</summary>
    public const int MaxSteps = 3;

    /// <summary>Every edge with its cost (priority penalty included), by source format.</summary>
    private readonly Dictionary<string, List<(IConverter Converter, ConversionEdge Edge, int Cost)>> _edgesFrom;

    /// <param name="converters">Converters that are currently available.</param>
    /// <param name="priorityPenalty">
    /// Extra cost per step for a converter, derived from the user's engine priority order.
    /// Keep it small (0..9) so priority breaks ties between engines without making routes longer.
    /// </param>
    public RoutePlanner(IEnumerable<IConverter> converters, Func<IConverter, int>? priorityPenalty = null)
    {
        var penalty = priorityPenalty ?? (_ => 0);
        _edgesFrom = converters
            .SelectMany(c => c.Edges.Select(e =>
                (c, e with { From = e.From.ToLowerInvariant(), To = e.To.ToLowerInvariant() }, e.Cost + penalty(c))))
            .GroupBy(e => e.Item2.From)
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>Returns the cheapest route, or <c>null</c> if the conversion is impossible.</summary>
    /// <param name="frames">
    /// Save every frame of a video (<see cref="Presets.Preset.SavesFramesOf"/>): the route is one
    /// <see cref="ConversionEdge.FrameSequence"/> edge from <paramref name="from"/> to <paramref name="to"/>, or none.
    /// Without it those edges are never taken.
    /// </param>
    /// <param name="shaping">
    /// The source has text that needs complex-script shaping — or letters the unshaped engine has no widths for
    /// (outside ASCII and Latin-1 other than full-width CJK): <see cref="ConversionEdge.Unshaped"/> edges are
    /// left out.
    /// </param>
    /// <param name="motionPhoto">
    /// Take the video of a Live / Motion Photo (<see cref="Presets.Preset.ExtractsMotionOf"/>): the route is one
    /// <see cref="ConversionEdge.MotionPhoto"/> edge, or none. Without it those edges are never taken.
    /// </param>
    /// <param name="livePhoto">
    /// Make a Live / Motion Photo of a video (<see cref="Presets.Preset.MakesLivePhotoOf"/>): the route is one
    /// <see cref="ConversionEdge.LivePhoto"/> edge, or none. Without it those edges are never taken.
    /// </param>
    /// <param name="ocr">
    /// Recognize the text first (<see cref="Presets.Preset.RecognizesTextOf"/>): an <see cref="ConversionEdge.Ocr"/>
    /// edge to PDF, from the file itself or from a PNG of a picture Tesseract can't read, then the cheapest route from
    /// that PDF on. Without it those edges are never taken.
    /// </param>
    /// <param name="ocrThrough">
    /// With <paramref name="ocr"/>, for a picture: made into this picture format first (by an engine that applies the
    /// image options), and the text recognized on that. "Clean scan" (#1512) cleans the page before Tesseract reads it.
    /// </param>
    /// <param name="invoice">
    /// The source is an electronic invoice (<see cref="IInvoiceCheck"/>): <see cref="ConversionEdge.Invoice"/> edges may be
    /// taken. Without it they never are.
    /// </param>
    /// <param name="caption">Transcribe speech to SRT subtitles using Whisper (<see cref="Presets.Preset.CaptionsVideo"/>).</param>
    /// <param name="metadata">
    /// Write metadata changes only (<see cref="Presets.Preset.EditsMetadata"/>): the route is one
    /// <see cref="ConversionEdge.Metadata"/> edge from the format to itself, or none. Without it those edges are never
    /// taken.
    /// </param>
    /// <param name="cover">
    /// Write cover art changes only (<see cref="Presets.Preset.EditsCover"/>): the route is one
    /// <see cref="ConversionEdge.Cover"/> edge from the format to itself, or none. Without it those edges are never
    /// taken.
    /// </param>
    /// <param name="slices">
    /// Cut the finished picture into PNG tiles (<see cref="Presets.Preset.SlicesPicture"/>): the route ends with one
    /// <see cref="ConversionEdge.Slices"/> edge from PNG to PNG, after the cheapest route from
    /// <paramref name="from"/> to PNG. Without it those edges are never taken.
    /// </param>
    public Route? Plan(string from, string to, bool frames = false, bool shaping = false, bool motionPhoto = false, bool livePhoto = false,
        bool ocr = false, bool caption = false, bool translate = false, bool metadata = false, bool upscale = false,
        string? ocrThrough = null, bool invoice = false, bool cover = false, bool slices = false)
    {
        from = from.ToLowerInvariant();
        to = to.ToLowerInvariant();

        if (slices)
        {
            if (to != "png")
                return null;
            var slicer = EdgesFrom("png").Where(e => e.Edge.To == "png" && e.Edge.Slices).OrderBy(e => e.Cost).FirstOrDefault();
            if (slicer.Converter is null)
                return null;
            var step = new RouteStep(slicer.Converter, "png", "png", Slices: true);
            if (from == "png")
                return new Route([step], slicer.Cost);
            // A browser on the computer renders the page faithfully when it is available; otherwise Filee's own
            // page -> PDF -> PNG route is used (no browser download, no network).
            var browser = EdgesFrom(from).Where(e => e.Edge.To == "png" && e.Edge.Browser).OrderBy(e => e.Cost).FirstOrDefault();
            if (browser.Converter is not null)
                return new Route([new RouteStep(browser.Converter, from, "png", Browser: true), step], browser.Cost + slicer.Cost);
            var toPng = Plan(from, "png", shaping: shaping, ocr: ocr, caption: caption, invoice: invoice);
            return toPng is null ? null : new Route([.. toPng.Steps, step], toPng.Cost + slicer.Cost);
        }

        // Only a cover editor may write the file: FFmpeg rewrites tags and any other engine would re-encode it.
        if (cover)
        {
            var writer = from == to ? EdgesFrom(from).Where(e => e.Edge.To == to && e.Edge.Cover).OrderBy(e => e.Cost).FirstOrDefault() : default;
            return writer.Converter is null ? null : new Route([new RouteStep(writer.Converter, from, to, Cover: true)], writer.Cost);
        }

        // Nothing else may write the file: any other engine would re-encode it, and no other step may come with it.
        if (metadata)
        {
            var writer = from == to ? EdgesFrom(from).Where(e => e.Edge.To == to && e.Edge.Metadata).OrderBy(e => e.Cost).FirstOrDefault() : default;
            return writer.Converter is null ? null : new Route([new RouteStep(writer.Converter, from, to, Metadata: true)], writer.Cost);
        }

        if (ocr)
            return PlanWithOcr(from, to, shaping, ocrThrough);

        // Captions, then translated (#1743): Whisper writes the SRT or TXT, then the translator writes the same format
        // in another language, its times unchanged.
        if (caption && translate)
        {
            var captioned = Plan(from, to, caption: true);
            var translator = EdgesFrom(to).Where(e => e.Edge.To == to && e.Edge.Translate).OrderBy(e => e.Cost).FirstOrDefault();
            return captioned is null || translator.Converter is null
                ? null
                : new Route([.. captioned.Steps, new RouteStep(translator.Converter, to, to, Translate: true)], captioned.Cost + translator.Cost);
        }

        if (translate)
            return PlanWithTranslate(from, to, shaping);

        if (upscale)
        {
            var direct = EdgesFrom(from)
                .Where(e => e.Edge.To == to && e.Edge.Upscale)
                .OrderBy(e => e.Cost)
                .FirstOrDefault();
            if (direct.Converter is not null)
                return new Route([new RouteStep(direct.Converter, from, to, Upscale: true)], direct.Cost);

            var toPng = Plan(from, "png", shaping: shaping);
            if (toPng is not null)
            {
                var fromPng = EdgesFrom("png")
                    .Where(e => e.Edge.To == to && e.Edge.Upscale)
                    .OrderBy(e => e.Cost)
                    .FirstOrDefault();
                if (fromPng.Converter is not null)
                    return new Route([.. toPng.Steps, new RouteStep(fromPng.Converter, "png", to, Upscale: true)], toPng.Cost + fromPng.Cost);
            }
            return null;
        }

        if (frames || motionPhoto || livePhoto || caption)
        {
            // One of them: frames, then the video of a photo, then a photo of a video, then caption.
            motionPhoto &= !frames;
            livePhoto &= !frames && !motionPhoto;
            caption &= !frames && !motionPhoto && !livePhoto;
            var special = EdgesFrom(from)
                .Where(e => e.Edge.To == to && (frames ? e.Edge.FrameSequence : motionPhoto ? e.Edge.MotionPhoto : livePhoto ? e.Edge.LivePhoto : caption ? e.Edge.Caption : false))
                .OrderBy(e => e.Cost)
                .FirstOrDefault();
            return special.Converter is null
                ? null
                : new Route([new RouteStep(special.Converter, from, to, FrameSequence: frames, MotionPhoto: motionPhoto, LivePhoto: livePhoto, Caption: caption)],
                    special.Cost);
        }

        // Same-format "conversions" (re-encode, split, compress) must use an explicit self edge.
        if (from == to)
        {
            var best = EdgesFrom(from)
                .Where(e => e.Edge.To == to && !e.Edge.FrameSequence && !e.Edge.MotionPhoto && !e.Edge.LivePhoto && !e.Edge.Ocr && !e.Edge.Caption && !e.Edge.Translate
                    && !e.Edge.Metadata && !e.Edge.Upscale && !e.Edge.Cover && !e.Edge.Slices && !e.Edge.Browser)
                .OrderBy(e => e.Cost)
                .FirstOrDefault();
            return best.Converter is null
                ? null
                : new Route([new RouteStep(best.Converter, from, to)], best.Cost);
        }

        // Edges for raster images only (tracing) are left out unless the file itself is one.
        var imageSource = FormatRegistry.FindById(from)?.Category == FormatCategory.Image;

        // Dijkstra over (format, hops used). The hops have to be part of the state: a cheaper route that has spent
        // every allowed hop must not hide a dearer one that still has room for the next step.
        var dist = new Dictionary<(string Format, int Hops), int> { [(from, 0)] = 0 };
        var prev = new Dictionary<(string Format, int Hops), (string Format, int Hops, RouteStep Step)>();
        // Cheapest first, and the fewest hops when two routes cost the same: the first state of the target that comes
        // out of the queue is the answer, so the search can stop there. Then the one found first, in the order the
        // engines list their formats: PNG rather than MIFF between two equal ways.
        var queue = new PriorityQueue<(string Format, int Hops), (int Cost, int Hops, int Order)>();
        queue.Enqueue((from, 0), (0, 0, 0));
        var order = 0;
        (string Format, int Hops)? end = null;
        // The fewest hops a format has come out of the queue with: from then on only a route to it with fewer still is
        // worth following, so most formats are looked at once (the palette asks for hundreds of presets at a time).
        var settled = new Dictionary<string, int>();

        while (queue.TryDequeue(out var state, out var priority))
        {
            if (priority.Cost > dist[state])
                continue; // stale queue entry
            var (node, used) = state;
            if (node == to)
            {
                end = state;
                break;
            }
            if (used >= MaxSteps || (settled.TryGetValue(node, out var fewest) && fewest <= used))
                continue;
            settled[node] = used;

            var last = used + 1 == MaxSteps;
            foreach (var (converter, edge, edgeCost) in EdgesFrom(node))
            {
                if (last && edge.To != to)
                    continue; // no step left after this one
                if (edge.To == edge.From || edge.FrameSequence || edge.MotionPhoto || edge.LivePhoto || edge.Ocr || edge.Translate || edge.Caption || edge.Upscale || edge.Cover || edge.Slices || edge.Browser
                    || (edge.ImageSourcesOnly && !imageSource) || (edge.NotForImageSources && imageSource)
                    || (edge.Unshaped && shaping)
                    || (edge.Invoice && !invoice)
                    || (edge.Sources is { } sources && !sources.Contains(from))
                    || (edge.DirectOnly && (node != from || edge.To != to)))
                    continue;
                var nextCost = priority.Cost + edgeCost;
                var next = (edge.To, used + 1);
                if (settled.TryGetValue(edge.To, out var reached) && reached <= used + 1)
                    continue;
                if (dist.TryGetValue(next, out var known) && known <= nextCost)
                    continue;

                dist[next] = nextCost;
                prev[next] = (node, used, new RouteStep(converter, edge.From, edge.To, Unshaped: edge.Unshaped));
                queue.Enqueue(next, (nextCost, next.Item2, ++order));
            }
        }

        if (end is not { } target)
            return null;

        var steps = new List<RouteStep>();
        var cursor = target;
        while (cursor != (from, 0))
        {
            var (previousFormat, previousHops, step) = prev[cursor];
            steps.Add(step);
            cursor = (previousFormat, previousHops);
        }
        steps.Reverse();
        return new Route(steps, dist[target]);
    }

    /// <summary>True if <paramref name="from"/> can be converted to <paramref name="to"/>.</summary>
    /// <param name="frames">Every frame of a video as pictures (see <see cref="Plan"/>).</param>
    /// <param name="motionPhoto">The video of a Live / Motion Photo (see <see cref="Plan"/>).</param>
    /// <param name="livePhoto">A Live / Motion Photo of a video (see <see cref="Plan"/>).</param>
    /// <param name="ocr">Recognize the text first (see <see cref="Plan"/>).</param>
    /// <param name="caption">Transcribe speech to SRT subtitles using Whisper (see <see cref="Plan"/>).</param>
    /// <param name="metadata">Write metadata changes only (see <see cref="Plan"/>).</param>
    /// <param name="cover">Write cover art changes only (see <see cref="Plan"/>).</param>
    public bool CanConvert(string from, string to, bool frames = false, bool motionPhoto = false, bool livePhoto = false, bool ocr = false, bool caption = false, bool translate = false,
        bool metadata = false, bool upscale = false, bool cover = false, bool slices = false) =>
        Plan(from, to, frames, motionPhoto: motionPhoto, livePhoto: livePhoto, ocr: ocr, caption: caption, translate: translate, metadata: metadata, upscale: upscale, cover: cover,
            slices: slices) is not null;

    /// <summary>The engine <paramref name="converterId"/> is among those planned over, for work it does outside a route (PDF/A).</summary>
    public bool Includes(string converterId) =>
        _edgesFrom.Values.Any(edges => edges.Any(e => e.Converter.Id == converterId));

    /// <summary>
    /// The route for an envelope (<see cref="IEnvelopeOpener"/>): the cheapest edge from <paramref name="from"/> to the
    /// format inside it, <paramref name="through"/>, then the route from there to <paramref name="to"/> as
    /// <see cref="Plan"/> finds it with the same options. Null when the envelope can't be opened to that format or the
    /// file inside can't become <paramref name="to"/>.
    /// </summary>
    /// <param name="reprocess">
    /// Even when <paramref name="through"/> already equals <paramref name="to"/>, append a same-format conversion step
    /// (for example a fragmented MP4 playlist opened to MP4 and then re-encoded by FFmpeg for "Compress video").
    /// </param>
    public Route? PlanThrough(string from, string through, string to, bool frames = false, bool shaping = false, bool motionPhoto = false,
        bool livePhoto = false, bool ocr = false, bool caption = false, bool translate = false, bool upscale = false,
        bool reprocess = false, bool slices = false)
    {
        from = from.ToLowerInvariant();
        through = through.ToLowerInvariant();
        to = to.ToLowerInvariant();
        var open = EdgesFrom(from)
            .Where(e => e.Edge.To == through && e.Edge.To != from)
            .OrderBy(e => e.Cost)
            .FirstOrDefault();
        if (open.Converter is null)
            return null;
        var step = new RouteStep(open.Converter, from, through);
        if (through == to && !(frames || motionPhoto || livePhoto || ocr || caption || translate || upscale || reprocess || slices))
            return new Route([step], open.Cost);
        return Plan(through, to, frames, shaping, motionPhoto, livePhoto, ocr, caption, translate, upscale: upscale, slices: slices) is { } rest
            ? new Route([step, .. rest.Steps], open.Cost + rest.Cost)
            : null;
    }

    private Route? PlanWithTranslate(string from, string to, bool shaping)
    {
        var direct = EdgesFrom(from)
            .Where(e => e.Edge.To == to && e.Edge.Translate)
            .OrderBy(e => e.Cost)
            .FirstOrDefault();
        if (direct.Converter is not null)
            return new Route([new RouteStep(direct.Converter, from, to, Translate: true)], direct.Cost);

        if (from is "azw3" or "mobi" or "azw" or "prc")
        {
            var toEpub = EdgesFrom(from)
                .Where(e => e.Edge.To == "epub" && e.Edge.Translate)
                .OrderBy(e => e.Cost)
                .FirstOrDefault();
            if (toEpub.Converter is null)
                return null;

            var translateStep = new RouteStep(toEpub.Converter, from, "epub", Translate: true);
            if (to == "epub")
                return new Route([translateStep], toEpub.Cost);

            var rest = Plan("epub", to, shaping: shaping);
            if (rest is null)
                return null;

            return new Route([translateStep, .. rest.Steps], toEpub.Cost + rest.Cost);
        }

        var selfTranslate = EdgesFrom(from)
            .Where(e => e.Edge.To == from && e.Edge.Translate)
            .OrderBy(e => e.Cost)
            .FirstOrDefault();
        if (selfTranslate.Converter is not null)
        {
            var translateStep = new RouteStep(selfTranslate.Converter, from, from, Translate: true);
            var rest = Plan(from, to, shaping: shaping);
            if (rest is not null)
                return new Route([translateStep, .. rest.Steps], selfTranslate.Cost + rest.Cost);
        }

        return null;
    }

    private Route? PlanWithOcr(string from, string to, bool shaping, string? through)
    {
        var steps = new List<RouteStep>();
        var cost = 0;
        var source = from;
        through ??= OcrEdge(from).Converter is null ? "png" : null;
        if (through is not null)
        {
            // A picture Tesseract can't open (HEIC, PSD, …) becomes a PNG first; a clean scan, the picture asked for.
            if (FormatRegistry.FindById(from)?.Category != FormatCategory.Image || Plan(from, through, shaping: shaping) is not { } first)
                return null;
            steps.AddRange(first.Steps);
            cost += first.Cost;
            source = through;
        }
        var ocr = OcrEdge(source);
        if (ocr.Converter is null)
            return null;
        steps.Add(new RouteStep(ocr.Converter, source, "pdf"));
        cost += ocr.Cost;
        if (to != "pdf")
        {
            if (Plan("pdf", to, shaping: shaping) is not { } rest)
                return null;
            steps.AddRange(rest.Steps);
            cost += rest.Cost;
        }
        return new Route(steps, cost);
    }

    private (IConverter Converter, ConversionEdge Edge, int Cost) OcrEdge(string from) =>
        EdgesFrom(from).Where(e => e.Edge.Ocr && e.Edge.To == "pdf").OrderBy(e => e.Cost).FirstOrDefault();

    private IReadOnlyList<(IConverter Converter, ConversionEdge Edge, int Cost)> EdgesFrom(string format) =>
        _edgesFrom.TryGetValue(format, out var edges) ? edges : [];
}
