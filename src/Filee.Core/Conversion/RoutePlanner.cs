// Finds the cheapest chain of converters from a source format to a target format.
//
// Why a graph search: engines only know direct conversions (edges). Many useful conversions need
// two hops, e.g. HWPX → PDF (rhwp) → PNG (PDFium). Treating formats as nodes and converter edges as
// weighted arcs lets new engines automatically unlock new routes without touching any other code.

using Filee.Core.Formats;

namespace Filee.Core.Conversion;

/// <summary>One hop of a route.</summary>
/// <param name="Unshaped">The hop draws text without complex-script shaping (<see cref="ConversionEdge.Unshaped"/>).</param>
/// <param name="Metadata">The hop writes metadata changes only (<see cref="ConversionEdge.Metadata"/>).</param>
public sealed record RouteStep(IConverter Converter, string From, string To, bool Unshaped = false,
    bool Translate = false, bool Metadata = false);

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
        public Route? Plan(string from, string to, bool shaping = false,
        bool ocr = false, bool translate = false, bool metadata = false,
        string? ocrThrough = null, bool removeBackgroundAi = false)
    {
        from = from.ToLowerInvariant();
        to = to.ToLowerInvariant();

        // Nothing else may write the file: any other engine would re-encode it, and no other step may come with it.
        if (metadata)
        {
            var writer = from == to ? EdgesFrom(from).Where(e => e.Edge.To == to && e.Edge.Metadata).OrderBy(e => e.Cost).FirstOrDefault() : default;
            return writer.Converter is null ? null : new Route([new RouteStep(writer.Converter, from, to, Metadata: true)], writer.Cost);
        }

        if (removeBackgroundAi)
            return PlanWithRemoveBackgroundAi(from, to, shaping);

        if (ocr)
            return PlanWithOcr(from, to, shaping, ocrThrough);

        if (translate)
            return PlanWithTranslate(from, to, shaping);

        // Same-format "conversions" (re-encode, split, compress) must use an explicit self edge.
        if (from == to)
        {
            var best = EdgesFrom(from)
                .Where(e => e.Edge.To == to && !e.Edge.Ocr && !e.Edge.Translate
                    && !e.Edge.Metadata && !e.Edge.RemoveBackgroundAi)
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
                if (edge.To == edge.From || edge.Ocr || edge.Translate || edge.RemoveBackgroundAi
                    || (edge.ImageSourcesOnly && !imageSource) || (edge.NotForImageSources && imageSource)
                    || (edge.Unshaped && shaping)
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
                /// <param name="ocr">Recognize the text first (see <see cref="Plan"/>).</param>
        /// <param name="metadata">Write metadata changes only (see <see cref="Plan"/>).</param>
    public bool CanConvert(string from, string to, bool ocr = false, bool translate = false,
        bool metadata = false) =>
        Plan(from, to, ocr: ocr, translate: translate, metadata: metadata) is not null;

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
    /// Even when <paramref name="through"/> already equals <paramref name="to"/>, append a same-format conversion step.
    /// </param>
    public Route? PlanThrough(string from, string through, string to, bool shaping = false,
        bool ocr = false, bool translate = false,
        bool reprocess = false, bool removeBackgroundAi = false)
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
        if (through == to && !(ocr || translate || reprocess || removeBackgroundAi))
            return new Route([step], open.Cost);
        return Plan(through, to, shaping, ocr, translate, removeBackgroundAi: removeBackgroundAi) is { } rest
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

    /// <summary>
    /// Fase 3: a route that ends in the RMBG cut-out. A direct AI edge from the source format wins; otherwise
    /// the picture first becomes a PNG by an ordinary route and the AI edge runs from there. Null when the
    /// model is not downloaded (the engine is unavailable, so no AI edge exists) or the source is not a
    /// picture the ordinary planner can turn into a PNG: the caller reports that, never a plain fallback.
    /// </summary>
    private Route? PlanWithRemoveBackgroundAi(string from, string to, bool shaping)
    {
        if (to != "png")
            return null;
        var direct = EdgesFrom(from)
            .Where(e => e.Edge.To == "png" && e.Edge.RemoveBackgroundAi)
            .OrderBy(e => e.Cost).FirstOrDefault();
        if (direct.Converter is not null)
            return new Route([new RouteStep(direct.Converter, from, "png")], direct.Cost);
        if (from == "png")
            return null;
        var ai = EdgesFrom("png")
            .Where(e => e.Edge.To == "png" && e.Edge.RemoveBackgroundAi)
            .OrderBy(e => e.Cost).FirstOrDefault();
        if (ai.Converter is null)
            return null;
        var first = Plan(from, "png", shaping);
        return first is null
            ? null
            : new Route([.. first.Steps, new RouteStep(ai.Converter, "png", "png")], first.Cost + ai.Cost);
    }

    private Route? PlanWithOcr(string from, string to, bool shaping, string? through)
    {
        var steps = new List<RouteStep>();
        var cost = 0;
        var source = from;
        through ??= OcrEdge(from).Converter is null ? "png" : null;
        if (through is not null)
        {
            // A picture OCR can't open (HEIC, PSD, …) becomes a PNG first; a clean scan, the picture asked for.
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
