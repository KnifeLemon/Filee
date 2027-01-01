// E-mail messages (.eml, RFC 5322 / MIME) with MimeKitLite (MIT): the message as a web page (the headers and the HTML
// body, or the plain text; pictures sent inline with "cid:" links become data URIs), as plain text, or its attachments
// as a ZIP. MimeKit decodes the transfer encodings (quoted-printable, base64), encoded headers (RFC 2047 / 2231) and
// charsets, including the Korean ones (EUC-KR / CP949, ISO-2022-KR); header text in raw 8-bit that is not UTF-8 is read
// as CP949, as older Korean mail programs wrote it. Outlook .msg files are rebuilt as MIME messages first (see
// OutlookMessage) and take the same path; MSG → EML writes that message. MHTML web archives are MIME messages too:
// MhtmlArchive turns the saved page into one HTML file with the same sanitizer.

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;
using MimeKit;

namespace Filee.Engines.Email;

/// <summary>EML and MSG → HTML, TXT and ZIP (attachments); MSG → EML; PST/OST → ZIP / folder of EMLs; MHTML → HTML.</summary>
public sealed partial class EmlConverter : IConverter
{
    public string Id => "email";
    public string DisplayName => "E-mail (built-in)";
    public int MaxParallelism => 0;

    // MimeKit learns which charsets exist the first time it is used and never asks again. Register the code pages
    // (CP949/EUC-KR, Shift_JIS, GBK…) before anything touches MimeKit, or a MSG converted first leaves every later
    // Korean EML decoded as Latin-1.
    static EmlConverter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // MSG has direct edges too: through EML (cost 20) would rebuild and parse the message twice.
    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("eml", "html"), new("eml", "txt"), new("eml", "zip"),
        new("msg", "eml"), new("msg", "html"), new("msg", "txt"), new("msg", "zip"),
        // Outlook mailbox (.pst, #1056; .ost, #2594): one .eml per message in its folder tree, as a ZIP or a folder.
        new("pst", "zip"), new("pst", FormatRegistry.Folder),
        new("ost", "zip"), new("ost", FormatRegistry.Folder),
        // A web archive becomes its page; every HTML target follows from there. The HWPX and DOCX writers read it
        // directly (DocumentReaders), one step shorter.
        new("mhtml", "html"),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available("EML, MSG → HTML, TXT, ZIP (attachments); MSG → EML; PST/OST → ZIP, folder (EML); MHTML → HTML",
        $"{EngineVersions.BuiltIn} · {EngineVersions.Library("MimeKitLite", typeof(MimeKit.MimeMessage))} · {EngineVersions.Library("MsgReader", typeof(MsgReader.Outlook.Storage))}");

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            progress?.Report(0.1);
            if (step.From == "mhtml")
            {
                var page = MhtmlArchive.Html(MhtmlArchive.Load(step.InputPath, cancellationToken));
                progress?.Report(0.8);
                if (step.Output.Allocate("html") is not { } html)
                    return [];
                File.WriteAllText(html, page, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                progress?.Report(1);
                return [html];
            }
            if (step.From is "pst" or "ost")
            {
                if (step.To == FormatRegistry.Folder)
                {
                    if (step.Output.Allocate("") is not { } folder)
                        return [];
                    PstFile.ExportToFolder(step.InputPath, folder, progress, cancellationToken: cancellationToken);
                    progress?.Report(1);
                    return [folder];
                }
                if (step.Output.Allocate("zip") is not { } zip)
                    return [];
                PstFile.ExportToZip(step.InputPath, zip, progress, cancellationToken: cancellationToken);
                progress?.Report(1);
                return [zip];
            }
            var message = step.From == "msg" ? OutlookMessage.Load(step.InputPath) : Load(step.InputPath, cancellationToken);
            progress?.Report(0.5);
            if (step.To == "eml")
            {
                if (step.Output.Allocate("eml") is not { } eml)
                    return [];
                using (var file = File.Create(eml))
                    message.WriteTo(FormatOptions.Default, file, cancellationToken);
                progress?.Report(1);
                return [eml];
            }
            if (step.To == "zip")
            {
                var attachments = Attachments(message);
                if (attachments.Count == 0)
                    throw new InvalidOperationException("The e-mail has no attachments.");
                if (step.Output.Allocate("zip") is not { } zip)
                    return [];
                WriteZip(attachments, zip, cancellationToken);
                progress?.Report(1);
                return [zip];
            }

            var output = step.Output.Allocate(step.To);
            if (output is null)
                return [];
            var text = step.To == "html" ? Html(message) : PlainText(message);
            File.WriteAllText(output, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: step.To == "txt"));
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    /// <summary>Parses a message; 8-bit header text that is not UTF-8 is read as CP949 (Korean).</summary>
    internal static MimeMessage Load(string path, CancellationToken cancellationToken = default)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var options = ParserOptions.Default.Clone();
        options.CharsetEncoding = Encoding.GetEncoding(949);
        using var stream = File.OpenRead(path);
        var message = MimeMessage.Load(options, stream, cancellationToken);
        ReadKoreanAsCp949(message);
        return message;
    }

    /// <summary>
    /// MimeKit reads "euc-kr" and "ks_c_5601-1987" (Korean Outlook's label) as strict EUC-KR, which has only the 2,350
    /// Hangul syllables of KS X 1001, while Korean mail is saved as CP949: 똠, 뷁 and many names came out as junk in
    /// the body, the subject, the senders and the attachment names. Every EUC-KR label (<see cref="DeclaredEncoding"/>)
    /// in a text part's charset, an encoded word (RFC 2047) or an RFC 2231 parameter is renamed "cp949", which MimeKit
    /// reads as code page 949. An attached message is saved before the rename (<see cref="OriginalMessages"/>), so the
    /// copy written to a ZIP keeps the labels other mail programs know.
    /// </summary>
    private static void ReadKoreanAsCp949(MimeMessage message)
    {
        RenameKoreanCharsets(message.Headers);
        using var iterator = new MimeIterator(message);
        while (iterator.MoveNext())
        {
            if (iterator.Current is MessagePart { Message: { } attached })
            {
                using var original = new MemoryStream();
                attached.WriteTo(original);
                OriginalMessages.AddOrUpdate(attached, original.ToArray());
            }
            RenameKoreanCharsets(iterator.Current.Headers);
            if (iterator.Current is TextPart text && DeclaredEncoding.IsKorean(text.ContentType.Charset))
                text.ContentType.Charset = "cp949";
        }
    }

    /// <summary>
    /// An attached message as it was before <see cref="ReadKoreanAsCp949"/> renamed its labels: "cp949" is not a label
    /// browsers or Thunderbird know, so the message written out keeps "euc-kr" or "ks_c_5601-1987".
    /// </summary>
    private static readonly ConditionalWeakTable<MimeMessage, byte[]> OriginalMessages = [];

    private static void RenameKoreanCharsets(HeaderList headers)
    {
        foreach (var header in headers)
        {
            // Encoded words and RFC 2231 values are ASCII, so Latin-1 round-trips the raw bytes unchanged.
            var raw = Encoding.Latin1.GetString(header.RawValue);
            if (!raw.Contains("=?", StringComparison.Ordinal) && !raw.Contains("*=", StringComparison.Ordinal))
                continue;
            var renamed = KoreanEncodedWord().Replace(raw, m => DeclaredEncoding.IsKorean(m.Groups["charset"].Value) ? $"=?cp949{m.Groups["language"].Value}?" : m.Value);
            renamed = KoreanExtendedValue().Replace(renamed, m => DeclaredEncoding.IsKorean(m.Groups["charset"].Value) ? $"{m.Groups["name"].Value}cp949'" : m.Value);
            if (renamed != raw)
                header.SetRawValue(Encoding.Latin1.GetBytes(renamed));
        }
    }

    /// <summary>The start of an encoded word: <c>=?charset*language?</c> followed by B or Q.</summary>
    [GeneratedRegex(@"=\?(?<charset>[^?*\s]+)(?<language>\*[^?\s]*)?\?(?=[BbQq]\?)")]
    private static partial Regex KoreanEncodedWord();

    /// <summary>The charset of an RFC 2231 value: <c>name*=charset'language'…</c> (or <c>name*0*=…</c>).</summary>
    [GeneratedRegex(@"(?<name>\*(?:\d+\*)?=\s*""?)(?<charset>[A-Za-z0-9_.:-]+)'")]
    private static partial Regex KoreanExtendedValue();

    // ───────────────────────── Headers ─────────────────────────

    /// <summary>The headers shown above the body: name and value, only those the message has.</summary>
    private static List<(string Name, string Value)> Headers(MimeMessage message)
    {
        var headers = new List<(string, string)>();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                headers.Add((name, value.Trim()));
        }
        Add("From", Addresses(message.From));
        Add("To", Addresses(message.To));
        Add("Cc", Addresses(message.Cc));
        if (message.Headers.Contains(HeaderId.Date))
            Add("Date", message.Date.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        Add("Subject", message.Subject);
        var attachments = Attachments(message).Select(a => a.Name).ToList();
        if (attachments.Count > 0)
            Add("Attachments", string.Join(", ", attachments));
        return headers;
    }

    private static string Addresses(InternetAddressList list) =>
        string.Join(", ", list.Mailboxes.Select(m => string.IsNullOrWhiteSpace(m.Name) ? m.Address : $"{m.Name} <{m.Address}>"));

    // ───────────────────────── HTML ─────────────────────────

    /// <summary>A standalone web page: the headers in a table, then the HTML body (or the text body, escaped).</summary>
    internal static string Html(MimeMessage message)
    {
        var styles = new StringBuilder();
        string body;
        if (message.HtmlBody is { } html)
        {
            var safe = SafeHtml(InlinePictures(html, message));
            body = safe.Body;
            styles.Append(safe.Styles);
        }
        else
        {
            body = $"<pre class=\"filee-mail-text\">{WebUtility.HtmlEncode(message.TextBody ?? "")}</pre>";
        }

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append(ContentSecurityPolicy).Append('\n');
        sb.Append($"<title>{WebUtility.HtmlEncode(message.Subject ?? "")}</title>\n");
        sb.Append("<style>\n.filee-mail-headers { border-collapse: collapse; margin: 0 0 12px 0; font-family: sans-serif; font-size: 14px; }\n")
          .Append(".filee-mail-headers th { text-align: left; vertical-align: top; padding: 2px 16px 2px 0; color: #555; font-weight: 600; }\n")
          .Append(".filee-mail-headers td { padding: 2px 0; }\n")
          .Append(".filee-mail-text { white-space: pre-wrap; font-family: inherit; }\n</style>\n");
        sb.Append(styles);
        sb.Append("</head>\n<body>\n<table class=\"filee-mail-headers\">\n");
        foreach (var (name, value) in Headers(message))
            sb.Append($"<tr><th>{name}</th><td>{WebUtility.HtmlEncode(value)}</td></tr>\n");
        sb.Append("</table>\n<hr>\n");
        sb.Append(body);
        sb.Append("\n</body>\n</html>\n");
        return sb.ToString();
    }

    /// <summary>Only inline styles and data: pictures, should a browser meet anything the sanitizer let through.</summary>
    internal const string ContentSecurityPolicy =
        "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">";

    /// <summary>"cid:" references → data URIs of the parts with that Content-ID, so the page needs no other files.</summary>
    private static string InlinePictures(string html, MimeMessage message)
    {
        var parts = new Dictionary<string, MimePart>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in message.BodyParts.OfType<MimePart>())
        {
            if (part.ContentId is { Length: > 0 } id)
                parts.TryAdd(id.Trim('<', '>'), part);
        }
        if (parts.Count == 0)
            return html;
        return ContentIdReference().Replace(html, match =>
        {
            var id = Uri.UnescapeDataString(match.Groups[1].Value);
            if (!parts.TryGetValue(id, out var part) || part.Content is null)
                return match.Value;
            using var data = new MemoryStream();
            part.Content.DecodeTo(data);
            return $"data:{part.ContentType.MimeType};base64,{Convert.ToBase64String(data.ToArray())}";
        });
    }

    /// <summary>Keep readable mail markup while dropping browser-active elements, attributes and remote images.</summary>
    internal static (string Body, string Styles) SafeHtml(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        // Raw-text elements (noembed, xmp…) and comments go too: browsers read them as text, other HTML readers may not.
        foreach (var element in document.QuerySelectorAll("script, noscript, iframe, object, embed, applet, frame, frameset, portal, input, button, textarea, select, option, meta, link, base, svg, math, template, video, audio, source, track, noembed, noframes, xmp, plaintext").ToArray())
            element.Parent?.RemoveChild(element);
        foreach (var comment in document.Descendants<IComment>().ToArray())
            comment.Parent?.RemoveChild(comment);
        // Newsletters wrap whole bodies in forms: keep the content, the controls are gone already.
        foreach (var form in document.QuerySelectorAll("form").ToArray())
        {
            while (form.FirstChild is { } child)
                form.Parent!.InsertBefore(child, form);
            form.Parent!.RemoveChild(form);
        }

        foreach (var element in document.QuerySelectorAll("*").ToArray())
        {
            foreach (var attribute in element.Attributes.ToArray())
            {
                var name = attribute.Name;
                if (SafeHtmlAttributes.Contains(name)
                    || name == "alt" && element.LocalName == "img"
                    || name == "href" && element.LocalName == "a" && SafeLink(attribute.Value)
                    || name == "src" && element.LocalName == "img" && SafeInlineImage(attribute.Value))
                    continue;
                element.RemoveAttribute(name);
            }
        }

        var styles = string.Concat(document.QuerySelectorAll("style").Select(element => element.OuterHtml));
        foreach (var style in document.Body?.QuerySelectorAll("style").ToArray() ?? [])
            style.Parent?.RemoveChild(style);
        return (document.Body?.InnerHtml ?? "", styles);
    }

    internal static readonly HashSet<string> SafeHtmlAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "class", "id", "title", "lang", "dir", "style", "align", "valign", "width", "height", "colspan", "rowspan",
        "cellpadding", "cellspacing", "border", "bgcolor", "color", "face", "size", "nowrap", "start", "type",
        "span", "scope", "headers", "abbr", "summary", "hspace", "vspace", "clear", "noshade", "frame", "rules", "open",
    };

    private static bool SafeLink(string value) => value.StartsWith('#')
        || Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";

    /// <summary>Any raster data: image (old Outlook writes image/x-png, image/pjpeg…), never SVG, which can carry script.</summary>
    internal static bool SafeInlineImage(string value) => RasterDataImage().IsMatch(value);

    // ───────────────────────── Text ─────────────────────────

    /// <summary>The headers, an empty line and the text body (or the HTML body as text).</summary>
    internal static string PlainText(MimeMessage message)
    {
        var sb = new StringBuilder();
        foreach (var (name, value) in Headers(message))
            sb.Append(name).Append(": ").Append(value).Append("\r\n");
        sb.Append("\r\n");
        var text = message.TextBody ?? (message.HtmlBody is { } html ? HtmlToText(html) : "");
        sb.Append(text.Replace("\r\n", "\n").Replace("\n", "\r\n").TrimEnd()).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>Rough text of an HTML body: blocks and line breaks become new lines, tags go, entities are decoded.</summary>
    internal static string HtmlToText(string html)
    {
        var text = ScriptBlock().Replace(html, "");
        text = StyleBlock().Replace(text, "");
        text = HeadBlock().Replace(text, "");
        text = LineBreakTag().Replace(text, "\n");
        text = BlockEndTag().Replace(text, "\n");
        text = AnyTag().Replace(text, "");
        text = WebUtility.HtmlDecode(text).Replace(' ', ' ');
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => SpaceRun().Replace(l, " ").Trim());
        return MultipleBlankLines().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    // ───────────────────────── Attachments ─────────────────────────

    /// <summary>Attached files and messages with a unique, safe file name each.</summary>
    internal static List<(string Name, MimeEntity Entity)> Attachments(MimeMessage message)
    {
        var result = new List<(string, MimeEntity)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in message.BodyParts)
        {
            string? name = entity switch
            {
                MessagePart attached => (attached.ContentDisposition?.FileName ?? attached.Message?.Subject ?? "message") + ".eml",
                MimePart part when part.IsAttachment || (part.FileName is { Length: > 0 } && part.ContentId is null) =>
                    part.FileName ?? $"attachment{MimeTypes.TryGetExtension(part.ContentType.MimeType, out var extension) switch { true => extension, false => ".bin" }}",
                _ => null,
            };
            if (name is null)
                continue;
            name = SafeName(name);
            var unique = name;
            for (var i = 2; !names.Add(unique); i++)
                unique = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            result.Add((unique, entity));
        }
        return result;
    }

    private static void WriteZip(List<(string Name, MimeEntity Entity)> attachments, string path, CancellationToken cancellationToken)
    {
        var temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            foreach (var (name, entity) in attachments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var target = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                switch (entity)
                {
                    case MessagePart { Message: { } attached } when OriginalMessages.TryGetValue(attached, out var original):
                        target.Write(original);
                        break;
                    case MessagePart { Message: { } attached }:
                        attached.WriteTo(target, cancellationToken);
                        break;
                    case MimePart { Content: { } content }:
                        content.DecodeTo(target, cancellationToken);
                        break;
                }
            }
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>A file name without folders or characters Windows does not allow.</summary>
    private static string SafeName(string name)
    {
        name = Path.GetFileName(name.Replace('\\', '/').Split('/')[^1]);
        var invalid = Path.GetInvalidFileNameChars();
        name = new string([.. name.Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch)]).Trim(' ', '.');
        return name.Length == 0 ? "attachment" : name.Length > 150 ? name[..150] : name;
    }

    // ───────────────────────── Patterns ─────────────────────────

    [GeneratedRegex("<head[^>]*>.*?</head>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeadBlock();

    [GeneratedRegex("<style[^>]*>.*?</style>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex StyleBlock();

    [GeneratedRegex("<script[^>]*>.*?</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptBlock();

    [GeneratedRegex("^data:image/(?!svg)[a-z0-9.+-]+;base64,", RegexOptions.IgnoreCase)]
    private static partial Regex RasterDataImage();

    [GeneratedRegex("cid:([^\"'\\s)>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ContentIdReference();

    [GeneratedRegex("<br\\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTag();

    [GeneratedRegex("</(p|div|tr|li|h[1-6]|table|blockquote)>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEndTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex AnyTag();

    [GeneratedRegex("[ \\t]+")]
    private static partial Regex SpaceRun();

    [GeneratedRegex("\\n{3,}")]
    private static partial Regex MultipleBlankLines();
}
