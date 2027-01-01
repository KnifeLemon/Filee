// Renders selected articles of an OpenZIM archive as one self-contained HTML document: a metadata header, a linked
// table of contents and each article with embedded pictures and style sheets. Article links are rewritten to local
// anchors (redirects followed), unsafe markup and external asset references are dropped, and every size is bounded.

using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Filee.Core.Conversion;

namespace Filee.Engines.Ebooks.Zim;

/// <summary>What the HTML rendering produced, including what had to be left out.</summary>
internal sealed record ZimRenderResult(string Html, int IncludedArticles, int TotalArticles, int AssetsLeftOut)
{
    /// <summary>Whether some articles did not fit the conversion budget.</summary>
    public bool ArticlesLeftOut => IncludedArticles < TotalArticles;
}

/// <summary>Builds the combined HTML document from a <see cref="ZimArchive"/>.</summary>
internal sealed partial class ZimHtmlBuilder(ZimArchive archive)
{
    /// <summary>How many articles one conversion includes at most (main page first, then title order).</summary>
    internal const int MaxArticles = 1000;

    /// <summary>Upper bound on the generated HTML, before adding the CSS.</summary>
    internal const int MaxBodyBytes = 64 * 1024 * 1024;

    private const int MaxAssetBytes = 8 * 1024 * 1024;
    private const int MaxCssBytes = 1024 * 1024;
    private const int MaxCssPerSheet = 256 * 1024;
    private const int MaxArticleBytes = 8 * 1024 * 1024;
    private static readonly HtmlParser Parser = new(new HtmlParserOptions { IsScripting = false });

    private readonly Dictionary<string, string> _anchors = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Base, string Url), string> _embeddedAssets = [];
    private readonly List<(string Anchor, string Label)> _toc = [];
    private readonly HashSet<string> _stylesheets = new(StringComparer.Ordinal);
    private readonly StringBuilder _css = new();
    private readonly StringBuilder _body = new();
    private int _assetsLeftOut;
    private int _included;

    /// <summary>Renders the archive within the article and byte budgets, honouring cancellation.</summary>
    internal ZimRenderResult Render(string sourceName, IProgress<double>? progress, CancellationToken ct,
        Action<string>? notice = null)
    {
        var articles = archive.Articles;
        var total = articles.Count;
        var take = Math.Min(total, MaxArticles);
        for (var i = 0; i < take; i++)
        {
            var entry = articles[i];
            ct.ThrowIfCancellationRequested();
            var blob = archive.GetBlob(entry, ct);
            if (blob is null || blob.Length > MaxArticleBytes)
            {
                _assetsLeftOut += blob is not null ? 1 : 0;
                continue;
            }
            var html = Decode(blob);
            if (_body.Length + html.Length > MaxBodyBytes)
                break;
            RenderArticle(entry, html, i, ct);
            _included++;
            progress?.Report((i + 1) / (double)take * 0.9);
        }
        if (_included == 0)
            throw new InvalidDataException("The ZIM file has no readable HTML articles.");
        var result = new ZimRenderResult(Compose(sourceName, total, progress, ct), _included, total, _assetsLeftOut);
        if (result.ArticlesLeftOut)
            notice?.Invoke("notice.zim_articles_left_out");
        else if (result.AssetsLeftOut > 0)
            notice?.Invoke("notice.zim_assets_left_out");
        return result;
    }

    private void RenderArticle(ZimEntry entry, string html, int index, CancellationToken ct)
    {
        var key = entry.Key;
        var anchor = $"zim-a{index}";
        _anchors.TryAdd(key, anchor);
        _toc.Add((anchor, !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title : entry.Path));
        var document = Parser.ParseDocument(html);
        var title = document.Title?.Trim() is { Length: > 0 } docTitle ? docTitle : entry.Title;
        var cssLinks = document.QuerySelectorAll("link[rel~='stylesheet'][href]")
            .Select(e => e.GetAttribute("href")!).ToList();
        foreach (var element in document.QuerySelectorAll(
            "head, script, style, noscript, iframe, object, embed, form, input, button, select, textarea, video, audio, canvas, template, base, link, meta"))
            element.Remove();
        if (document.Body is null)
            return;
        Sanitize(document.Body, key, anchor, ct);
        PrefixIds(document.Body, anchor);
        foreach (var href in cssLinks)
            AddStylesheet(href, key, ct);
        if (document.Body.QuerySelectorAll("h1").Length == 0 && !string.IsNullOrWhiteSpace(title))
        {
            var heading = document.CreateElement("h1");
            heading.TextContent = title;
            document.Body.InsertBefore(heading, document.Body.FirstChild);
        }
        _body.Append("<section id=\"").Append(anchor).Append("\" class=\"zim-article\">")
            .Append(document.Body.InnerHtml).Append("</section>\n");
    }

    private void Sanitize(IElement root, string articleKey, string anchor, CancellationToken ct)
    {
        foreach (var element in root.QuerySelectorAll("*").ToList())
        {
            ct.ThrowIfCancellationRequested();
            foreach (var attr in element.Attributes.ToList())
            {
                if (attr.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                {
                    element.RemoveAttribute(attr.Name);
                    continue;
                }
                if (attr.Name.Equals("style", StringComparison.OrdinalIgnoreCase)
                    && attr.Value.Contains("url(", StringComparison.OrdinalIgnoreCase))
                {
                    element.RemoveAttribute(attr.Name);
                }
            }
            switch (element.LocalName.ToLowerInvariant())
            {
                case "a":
                    RewriteLink(element, articleKey, anchor);
                    break;
                case "img":
                case "source":
                case "image":
                    RewriteMedia(element, articleKey, ct);
                    break;
                case "td":
                case "th":
                case "table":
                    RewriteBackground(element, articleKey, ct);
                    break;
            }
        }
    }

    private void RewriteLink(IElement element, string articleKey, string anchor)
    {
        var href = element.GetAttribute("href");
        if (href is null)
            return;
        var trimmed = href.Trim();
        if (trimmed.StartsWith('#'))
        {
            var id = trimmed[1..];
            element.SetAttribute("href", id.Length == 0 ? $"#{anchor}" : $"#{anchor}-{EncodeId(id)}");
            return;
        }
        if (IsUnsafeScheme(trimmed))
        {
            element.RemoveAttribute("href");
            return;
        }
        if (IsExternal(trimmed))
        {
            element.SetAttribute("href", trimmed);
            element.SetAttribute("target", "_blank");
            element.SetAttribute("rel", "noopener noreferrer");
            return;
        }
        foreach (var candidate in Candidates(articleKey, trimmed))
        {
            if (!archive.TryResolveKey(candidate, out var target))
                continue;
            if (_anchors.TryGetValue(target.Key, out var targetAnchor))
            {
                element.SetAttribute("href", "#" + targetAnchor);
                return;
            }
        }
        // An internal link to an article outside the conversion budget becomes plain text, not a dead link.
        element.RemoveAttribute("href");
    }

    private void RewriteMedia(IElement element, string articleKey, CancellationToken ct)
    {
        var src = element.GetAttribute("src") ?? element.GetAttribute("href");
        if (src is null && element.HasAttribute("srcset"))
        {
            var srcset = element.GetAttribute("srcset")!;
            src = srcset.Split(',')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        if (src is not null)
        {
            var uri = Embed(src, articleKey, ct, imageOnly: true);
            if (uri is not null)
            {
                element.SetAttribute(element.HasAttribute("src") ? "src" : "href", uri);
                element.RemoveAttribute("srcset");
            }
            else if (element.LocalName.Equals("img", StringComparison.OrdinalIgnoreCase))
            {
                element.RemoveAttribute("src");
                element.RemoveAttribute("srcset");
            }
        }
    }

    private void RewriteBackground(IElement element, string articleKey, CancellationToken ct)
    {
        var background = element.GetAttribute("background");
        if (background is null)
            return;
        var uri = Embed(background, articleKey, ct, imageOnly: true);
        if (uri is not null)
            element.SetAttribute("background", uri);
        else
            element.RemoveAttribute("background");
    }

    private void PrefixIds(IElement root, string anchor)
    {
        foreach (var element in root.QuerySelectorAll("[id], [name]"))
        {
            foreach (var attribute in new[] { "id", "name" })
            {
                var value = element.GetAttribute(attribute);
                if (string.IsNullOrEmpty(value))
                    continue;
                element.SetAttribute(attribute, $"{anchor}-{EncodeId(value)}");
            }
        }
    }

    private void AddStylesheet(string href, string articleKey, CancellationToken ct)
    {
        if (_css.Length >= MaxCssBytes || IsUnsafeScheme(href) || IsExternal(href))
            return;
        foreach (var candidate in Candidates(articleKey, href))
        {
            if (!archive.TryResolveKey(candidate, out var entry) || !entry.HasBlob)
                continue;
            if (!_stylesheets.Add(entry.Key))
                return;
            var blob = archive.GetBlob(entry, ct);
            if (blob is null || blob.Length > MaxCssPerSheet)
            {
                _assetsLeftOut++;
                return;
            }
            var mime = entry.MimeIndex < archive.MimeTypes.Count ? ZimArchive.BaseMime(archive.MimeTypes[entry.MimeIndex]) : "";
            if (mime is not ("text/css" or "text/plain"))
                continue;
            var css = RewriteCss(Decode(blob), candidate, ct);
            if (_css.Length + css.Length <= MaxCssBytes)
                _css.Append(css).Append('\n');
            return;
        }
        _assetsLeftOut++;
    }

    private string RewriteCss(string css, string cssKey, CancellationToken ct)
    {
        css = ImportRule().Replace(css, "");
        return CssUrl().Replace(css, match =>
        {
            ct.ThrowIfCancellationRequested();
            var quote = match.Groups[1].Value;
            var url = match.Groups[2].Value.Trim();
            if (url.Length == 0 || url[0] == '#' || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return match.Value;
            var embedded = Embed(url, cssKey, ct, imageOnly: false);
            return embedded is null ? "none" : $"url({quote}{embedded}{quote})";
        });
    }

    private string? Embed(string url, string baseKey, CancellationToken ct, bool imageOnly)
    {
        if (_embeddedAssets.TryGetValue((baseKey, url), out var known))
            return known;
        if (IsUnsafeScheme(url) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;
        if (IsExternal(url))
            return null;
        foreach (var candidate in Candidates(baseKey, url))
        {
            if (!archive.TryResolveKey(candidate, out var entry) || !entry.HasBlob)
                continue;
            var blob = archive.GetBlob(entry, ct);
            if (blob is null || blob.Length > MaxAssetBytes)
            {
                _assetsLeftOut++;
                return null;
            }
            var mime = entry.MimeIndex < archive.MimeTypes.Count
                ? ZimArchive.BaseMime(archive.MimeTypes[entry.MimeIndex]) : "";
            if (imageOnly && !mime.StartsWith("image/", StringComparison.Ordinal))
                return null;
            if (!imageOnly && mime is not ("text/css" or "text/plain") && !mime.StartsWith("image/", StringComparison.Ordinal))
                return null;
            var uri = $"data:{mime};base64,{Convert.ToBase64String(blob)}";
            _embeddedAssets.TryAdd((baseKey, url), uri);
            return uri;
        }
        _assetsLeftOut++;
        return null;
    }

    /// <summary>Resolves a ZIM reference (absolute <c>ns/path</c> or relative to a document's directory).</summary>
    private static IEnumerable<string> Candidates(string baseKey, string reference)
    {
        var clean = reference.Split('#')[0].Split('?')[0].Trim();
        if (clean.Length == 0 || IsUnsafeScheme(clean) || IsExternal(clean))
            yield break;
        try
        {
            clean = Uri.UnescapeDataString(clean);
        }
        catch (UriFormatException)
        {
            // A literal "%" in an article path is not a percent-escape.
        }
        clean = clean.Replace('\\', '/');
        if (clean.StartsWith('/'))
            clean = clean.TrimStart('/');
        var ns = baseKey[0];
        string path;
        if (clean.Length > 1 && clean[1] == '/' && IsNamespace(clean[0]))
        {
            ns = clean[0];
            path = clean[2..];
        }
        else
        {
            var baseDir = baseKey.Contains('/') ? baseKey[..baseKey.LastIndexOf('/')] : "";
            path = baseDir.Length == 0 ? clean : $"{baseDir}/{clean}";
        }
        var segments = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".")
                continue;
            if (part == "..")
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(part);
        }
        var normalized = string.Join('/', segments);
        if (normalized.Length == 0)
            yield break;
        // After resolving ".." the path itself may begin with a namespace ("I/logo.png", "-/s/style.css").
        if (normalized.Length > 1 && normalized[1] == '/' && IsNamespace(normalized[0]))
        {
            yield return normalized;
            yield break;
        }
        yield return $"{ns}/{normalized}";
        foreach (var other in new[] { '-', 'I', 'C', 'A' })
            if (other != ns)
                yield return $"{other}/{normalized}";
    }

    private static bool IsNamespace(char c) =>
        c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-' or '+';

    private static bool IsExternal(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnsafeScheme(string value)
    {
        // A colon inside an article path (e.g. "A/Category:Science.html") isn't a URI scheme.
        var colon = value.IndexOf(':');
        if (colon <= 0)
            return false;
        if (colon < value.Length - 1 && value[colon + 1] == '/')
            return false;
        var scheme = value[..colon];
        if (scheme.Any(c => c is '/' or '?' or '#' or ' '))
            return false;
        return !scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
            && !scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            && !scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase);
    }

    private static string EncodeId(string id) => WebUtility.HtmlEncode(id).Replace(' ', '_');

    private static string Decode(byte[] blob)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(blob);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.UTF8.GetString(blob);
        }
    }

    private string Compose(string sourceName, int total, IProgress<double>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var title = archive.MetadataText("Title") ?? archive.MetadataText("Name") ?? Path.GetFileNameWithoutExtension(sourceName);
        var language = archive.MetadataText("Language");
        var description = archive.MetadataText("Description");
        var creator = archive.MetadataText("Creator");
        var date = archive.MetadataText("Date");
        var html = new StringBuilder(_body.Length + _css.Length + 8192);
        html.Append("<!doctype html><html lang=\"").Append(WebUtility.HtmlEncode(language ?? "en")).Append("\"><head><meta charset=\"utf-8\"><title>")
            .Append(WebUtility.HtmlEncode(title)).Append("</title><style>");
        html.Append("body{font-family:system-ui,-apple-system,'Segoe UI',sans-serif;line-height:1.55;margin:2em auto;max-width:56em;padding:0 1em;color:#1f2328;}"
            + "h1,h2,h3{line-height:1.25;}img{max-width:100%;height:auto;}table{border-collapse:collapse;}pre{white-space:pre-wrap;overflow-wrap:anywhere;}"
            + ".zim-meta{border-bottom:1px solid #d0d7de;padding-bottom:1em;margin-bottom:1.5em;}"
            + ".zim-meta-line{color:#57606a;font-size:0.9em;}.zim-article{page-break-before:always;border-bottom:1px solid #d0d7de;padding:1em 0;}"
            + ".zim-article:first-of-type{page-break-before:auto;}.zim-toc ol{columns:2;}\n");
        if (_css.Length > 0)
            html.Append(_css);
        html.Append("</style></head><body><header class=\"zim-meta\"><h1>").Append(WebUtility.HtmlEncode(title)).Append("</h1>");
        if (!string.IsNullOrEmpty(description))
            html.Append("<p>").Append(WebUtility.HtmlEncode(description)).Append("</p>");
        html.Append("<p class=\"zim-meta-line\">");
        var details = new List<string> { $"{_included:N0} of {total:N0} articles" };
        if (!string.IsNullOrEmpty(language)) details.Add("Language: " + language);
        if (!string.IsNullOrEmpty(creator)) details.Add("Creator: " + creator);
        if (!string.IsNullOrEmpty(date)) details.Add("Date: " + date);
        html.Append(WebUtility.HtmlEncode(string.Join(" · ", details))).Append("</p></header>");
        html.Append("<section class=\"zim-toc\"><h2>Contents</h2><ol>");
        foreach (var (anchor, label) in _toc)
        {
            ct.ThrowIfCancellationRequested();
            html.Append("<li><a href=\"#").Append(anchor).Append("\">").Append(WebUtility.HtmlEncode(label)).Append("</a></li>");
        }
        html.Append("</ol></section>\n");
        html.Append(_body).Append("</body></html>");
        progress?.Report(1);
        return html.ToString();
    }

    [GeneratedRegex(@"@import\s+[^;]+;?", RegexOptions.IgnoreCase)]
    private static partial Regex ImportRule();

    [GeneratedRegex(@"url\(\s*(['""]?)([^'"")]+)\1\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrl();
}
