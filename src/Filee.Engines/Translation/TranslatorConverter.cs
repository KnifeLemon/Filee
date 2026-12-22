using System.Net.Http;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Platform;
using Filee.Engines.Ebooks;
using Filee.Engines.Hwp;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Translation;

/// <summary>
/// Digital document and e-book translator preserving layout, formatting, tags, images, and tables.
/// </summary>
public sealed class TranslatorConverter : IConverter
{
    private static readonly string[] WritableFormats =
    [
        "docx", "hwpx", "epub", "kepub", "fb2", "htmlz", "txtz", "md", "txt", "html"
    ];

    private static readonly string[] KindleFormats =
    [
        "mobi", "azw3", "azw", "prc"
    ];

    // Subtitle formats are translated cue-by-cue: only each cue's text goes to the model, so cue numbers and
    // timestamps are kept unchanged (the subtitle writer writes them again). SRT and WebVTT, the two formats with
    // nothing structural to lose; the other subtitle readers/writers stay untouched.
    private static readonly string[] SubtitleFormats =
    [
        "srt", "vtt"
    ];

    private readonly ITranslationService? _translationService;
    private readonly ILogger? _logger;

    public TranslatorConverter(ILogger<TranslatorConverter>? logger = null)
        : this(null, logger)
    {
    }

    public TranslatorConverter(ITranslationService? translationService, ILogger<TranslatorConverter>? logger = null)
    {
        _translationService = translationService;
        _logger = logger;
    }

    public string Id => "translator";
    public string DisplayName => "Translator";
    public int MaxParallelism => 1;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
        WritableFormats.SelectMany(from =>
            WritableFormats.Select(to => new ConversionEdge(from, to, from == to ? 10 : 12, Translate: true)))
        .Concat(KindleFormats.Select(from => new ConversionEdge(from, "epub", 12, Translate: true)))
        .Concat(SubtitleFormats.Select(from => new ConversionEdge(from, from, 10, Translate: true)))
        .ToList();

    // The very first GetStatus call waits for its answer, so that one check stays short. Every other check runs
    // off the caller's thread and gives a busy or just-starting Ollama time to answer before it counts as missing.
    private static readonly TimeSpan FirstCheckLimit = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(2);

    private static readonly HttpClient SharedStatusClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(1)
    })
    {
        Timeout = CheckLimit
    };

    private static volatile EngineStatus _cachedStatus = StatusFor(false);
    private static int _checkInProgress;
    private static long _lastCheckedTicks;

    public static event Action? StatusChanged;

    public EngineStatus GetStatus()
    {
        if (_translationService is not null)
            return EngineStatus.Available("embedded", "Test Translator");

        var last = Interlocked.Read(ref _lastCheckedTicks);
        if (last == 0)
        {
            Check(FirstCheckLimit);
            return _cachedStatus;
        }

        var now = Environment.TickCount64;
        if (now - last > 3000)
        {
            TriggerBackgroundCheck();
        }

        return _cachedStatus;
    }

    /// <summary>Asks Ollama now and updates the cached status. Callers run it off the UI thread.</summary>
    public static void PerformCheck() => Check(CheckLimit);

    private static void Check(TimeSpan limit)
    {
        try
        {
            Interlocked.Exchange(ref _lastCheckedTicks, Environment.TickCount64);
            var isAvailable = IsServerAnsweringAsync(AiServer.ModelsUri, limit, CancellationToken.None).GetAwaiter().GetResult();
            Publish(StatusFor(isAvailable));
        }
        catch
        {
            _cachedStatus = StatusFor(false);
        }
    }

    private static void TriggerBackgroundCheck()
    {
        if (Interlocked.CompareExchange(ref _checkInProgress, 1, 0) == 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    Interlocked.Exchange(ref _lastCheckedTicks, Environment.TickCount64);
                    var isAvailable = await IsServerAnsweringAsync(AiServer.ModelsUri, CheckLimit, CancellationToken.None);
                    Publish(StatusFor(isAvailable));
                }
                catch
                {
                    _cachedStatus = StatusFor(false);
                }
                finally
                {
                    Interlocked.Exchange(ref _checkInProgress, 0);
                }
            });
        }
    }

    private static void Publish(EngineStatus newStatus)
    {
        var oldStatus = _cachedStatus;
        _cachedStatus = newStatus;
        if (oldStatus.IsAvailable != newStatus.IsAvailable)
            StatusChanged?.Invoke();
    }

    private static EngineStatus StatusFor(bool isAvailable) => isAvailable
        ? EngineStatus.Available(AiServer.Address, AiServer.IsOpenAi ? "OpenAI-compatible (Local Offline)" : "Ollama (Local Offline)")
        : EngineStatus.Unavailable(AiServer.IsOpenAi ? "engine.reason.ai_server" : "engine.reason.download_translator", detail: AiServer.Address);

    /// <summary>
    /// True when the server lists its models at <paramref name="modelsUri"/> (<c>/api/tags</c> or <c>/v1/models</c>)
    /// within <paramref name="limit"/>. False for a null address (a /v1 one that isn't on this computer).
    /// </summary>
    internal static async Task<bool> IsServerAnsweringAsync(Uri? modelsUri, TimeSpan limit, CancellationToken cancellationToken)
    {
        // The administrator policy that turns AI off (#1592): the AI server isn't asked at all.
        if (modelsUri is null || AiPolicy.DisablesAi)
            return false;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(limit);
            using var request = AiServer.Request(HttpMethod.Get, modelsUri);
            using var res = await SharedStatusClient.SendAsync(request, cts.Token).ConfigureAwait(false);
            return res.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (_translationService is null && !AiServer.IsOpenAi && OllamaEndpoint.IgnoredValue is { } ignored)
            _logger?.LogWarning("Ignored {Variable}={Value}: Filee only uses an Ollama on this computer, so it uses {Address}",
                OllamaEndpoint.Variable, ignored, OllamaEndpoint.Address);
        // A /v1 address on another computer is refused, never replaced: the document text would leave this one.
        if (_translationService is null && AiServer.IsOpenAi && AiServer.OpenAiBase is null)
            throw new ConversionRefusedException("error.ai_server_not_local", AiServer.Address);

        var isAvailable = _translationService is not null || await TranslationService.IsLocalOllamaAvailableAsync(cancellationToken);
        if (!isAvailable)
            throw new ConversionRefusedException(AiServer.IsOpenAi ? "error.translation_needs_server" : "error.translation_needs_engine", AiServer.Address);

        progress?.Report(0.05);
        var work = EbookFiles.NewFolder(step.WorkDirectory, "translate");
        var targetLang = step.Preset.Translate.TargetLanguage;
        var sourceLang = step.Preset.Translate.SourceLanguage;

        var service = _translationService ?? new TranslationService(step.Preset.Translate, logger: _logger);

        // Subtitles: only the cue text goes to the model; cue numbers, timestamps and headers are written back
        // by the subtitle writer, so timings survive untouched.
        if (SubtitleFormats.Contains(step.From, StringComparer.OrdinalIgnoreCase))
            return await SubtitleTranslator.TranslateAsync(step, service, targetLang, sourceLang, progress, cancellationToken);

        // 1. Read document / e-book into in-memory model
        progress?.Report(0.15);
        var (book, doc) = Read(step, work, cancellationToken);

        // 2. Translate text while preserving structural layout and inline tags
        progress?.Report(0.25);
        var transProgress = new Progress<double>(p => progress?.Report(0.25 + 0.65 * p));

        if (book is not null)
        {
            await DocumentTranslator.TranslateBookAsync(book, targetLang, sourceLang, service, transProgress, cancellationToken);
        }
        else if (doc is not null)
        {
            await DocumentTranslator.TranslateDocumentAsync(doc, targetLang, sourceLang, service, transProgress, cancellationToken);
        }

        // 3. Write translated model to requested output format
        progress?.Report(0.92);
        var ext = FormatRegistry.FindById(step.To)?.PrimaryExtension ?? step.To;
        var output = step.Output.Allocate(ext);
        if (output is null)
            return [];

        Write(book, doc, step, output, work, _logger, cancellationToken);
        progress?.Report(1.0);
        return [output];
    }

    private static (Book? Book, HDocument? Document) Read(ConversionStep step, string work, CancellationToken cancellationToken)
    {
        var input = step.InputPath;
        var media = Path.Combine(work, "media");
        Directory.CreateDirectory(media);

        switch (step.From)
        {
            case "epub" or "kepub":
                return (EpubReader.ReadBook(input, work, cancellationToken), null);
            case "mobi" or "azw3" or "azw" or "prc":
                return (MobiReader.ReadBook(input, work, cancellationToken), null);
            case "fb2":
                return (Fb2Reader.ReadBook(input, work), null);
            case "htmlz":
                return (ZippedText.ReadHtmlzBook(input, work, cancellationToken), null);
            case "txtz":
                return (ZippedText.ReadTxtzBook(input, work), null);
            case "html":
                {
                    var document = HtmlReader.Read(input, media);
                    return (new Book(document, new BookMetadata { Title = document.Title }), document);
                }
            case "md":
                {
                    var text = HwpxConverter.DecodeText(File.ReadAllBytes(input));
                    var document = MarkdownReader.Read(text, Path.GetDirectoryName(Path.GetFullPath(input))!);
                    return (new Book(document, new BookMetadata { Title = document.Title }), document);
                }
            case "txt":
                {
                    var text = HwpxConverter.DecodeText(File.ReadAllBytes(input));
                    var document = PlainText.ToDocument(text);
                    return (new Book(document, new BookMetadata()), document);
                }
            case "docx":
                {
                    var document = DocxReader.Read(input, media);
                    return (new Book(document, new BookMetadata { Title = document.Title }), document);
                }
            case "hwpx":
                {
                    var document = HwpxReader.Read(input, media);
                    return (new Book(document, new BookMetadata { Title = document.Title }), document);
                }
            default:
                throw new NotSupportedException($"Translation from format {step.From} is not supported.");
        }
    }

    private static void Write(Book? book, HDocument? doc, ConversionStep step, string output, string work, ILogger? logger, CancellationToken cancellationToken)
    {
        var document = doc ?? book?.Document ?? throw new InvalidOperationException("No document available to write.");
        var b = book ?? new Book(document, new BookMetadata { Title = document.Title });

        switch (step.To)
        {
            case "epub":
                EpubWriter.Write(b, output, step.InputPath, work);
                break;
            case "kepub":
                {
                    var tempEpub = Path.Combine(work, "temp.epub");
                    EpubWriter.Write(b, tempEpub, step.InputPath, work);
                    Kepub.FromEpub(tempEpub, output, cancellationToken);
                    break;
                }
            case "hwpx":
                HwpxWriter.Write(document, output, cancellationToken: cancellationToken, logger: logger);
                break;
            case "docx":
                DocxWriter.Write(document, output, logger);
                break;
            case "txt":
                File.WriteAllText(output, PlainTextWriter.Write(document), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                break;
            case "html":
                {
                    var images = EbookFiles.NewFolder(work, "html-images");
                    var page = XhtmlWriter.Write(document, new XhtmlOptions { ImageSource = path => DataUri(path, images) }).Single();
                    File.WriteAllText(output, XhtmlWriter.Page(document.Title ?? "", page.Body, b.DisplayLanguage(), null, epub: false), new UTF8Encoding(false));
                    break;
                }
            case "md":
                File.WriteAllText(output, MarkdownWriter.Write(document, _ => null), new UTF8Encoding(false));
                break;
            case "fb2":
                Fb2Writer.Write(b, output, step.InputPath, work);
                break;
            case "htmlz":
                ZippedText.WriteHtmlz(b, output, step.InputPath, work);
                break;
            case "txtz":
                ZippedText.WriteTxtz(b, output, step.InputPath, work);
                break;
            default:
                throw new NotSupportedException($"Writing to format {step.To} is not supported.");
        }
    }

    private static string? DataUri(string path, string convertFolder) =>
        EbookFiles.CommonImage(path, convertFolder, gifAndSvg: true) is ({ } file, { } mediaType)
            ? $"data:{mediaType};base64,{System.Convert.ToBase64String(File.ReadAllBytes(file))}"
            : null;
}
