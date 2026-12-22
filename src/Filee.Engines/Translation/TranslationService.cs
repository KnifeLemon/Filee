using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Translation;

/// <summary>
/// Offline document and text translation service powered by local AI (Ollama, or an OpenAI-compatible server, #1722).
/// Strictly runs on the user's computer: no text is ever uploaded or sent to third-party web services.
/// </summary>
public sealed class TranslationService : ITranslationService
{
    // No fixed timeout on the client: each request waits for AiServer.AnswerTimeout on its own timer (#2222), so a
    // slow model on a long file isn't cut off at 2 minutes.
    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(5)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private static readonly HttpClient SharedPingClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(1)
    })
    {
        Timeout = TimeSpan.FromSeconds(2)
    };

    private readonly TranslateOptions _options;
    private readonly ILogger? _logger;
    private readonly HttpClient? _http;
    private string? _resolvedModel;

    public TranslationService(TranslateOptions? options = null, HttpClient? httpClient = null, ILogger? logger = null)
    {
        _options = options ?? new TranslateOptions();
        _http = httpClient;
        _logger = logger;
    }

    public static string NormalizeLanguage(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang))
            return "en";
        var trimmed = lang.Trim();
        return LanguageMap.TryGetValue(trimmed, out var code) ? code : trimmed.ToLowerInvariant();
    }

    public static string LanguageDisplayName(string code)
    {
        var norm = NormalizeLanguage(code);
        return CodeToNameMap.TryGetValue(norm, out var name) ? name : code;
    }

    /// <summary>
    /// Checks whether an Ollama model forwards prompts to the cloud (e.g. models ending in '-cloud' or containing 'cloud').
    /// Cloud models are strictly prohibited to ensure document text never leaves the computer.
    /// </summary>
    public static bool IsCloudModel(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return false;
        var name = modelName.Trim();
        return name.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-cloud:", StringComparison.OrdinalIgnoreCase)
            || name.Contains("/cloud", StringComparison.OrdinalIgnoreCase)
            || name.IndexOf("cloud", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool IsCloudModelElement(JsonElement modelElement)
    {
        if (modelElement.TryGetProperty("name", out var n) && IsCloudModel(n.GetString()))
            return true;
        if (modelElement.TryGetProperty("remote_host", out var host) && !string.IsNullOrWhiteSpace(host.GetString()))
            return true;
        if (modelElement.TryGetProperty("remote_model", out var rModel) && !string.IsNullOrWhiteSpace(rModel.GetString()))
            return true;
        if (modelElement.TryGetProperty("details", out var details) && details.TryGetProperty("parent_model", out var parent) && IsCloudModel(parent.GetString()))
            return true;
        return false;
    }

    public static async Task<bool> IsLocalOllamaAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TranslatorConverter.CheckLimit);
            if (AiServer.ModelsUri is not { } models)
                return false;
            using var request = AiServer.Request(HttpMethod.Get, models);
            using var res = await SharedPingClient.SendAsync(request, cts.Token);
            return res.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<string?> GetPreferredLocalOllamaModelAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            var names = await ListLocalModelsAsync(SharedPingClient, cts.Token);
            if (names is not null)
            {
                if (names.Count == 0)
                    return null;

                // Prefer specialized or standard instruction models
                string[] preferred = ["translategemma", "qwen2.5", "llama3.2", "llama3", "mistral", "gemma2", "phi3", "phi4"];
                foreach (var p in preferred)
                {
                    var match = names.FirstOrDefault(n => n.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                    if (match is not null)
                        return match;
                }
                return names[0];
            }
        }
        catch
        {
            // Ignore connection errors
        }
        return null;
    }

    /// <summary>
    /// The server's models that run on this computer: Ollama's <c>/api/tags</c> (<c>models[].name</c>) or an
    /// OpenAI-compatible <c>/v1/models</c> (<c>data[].id</c>), cloud-forwarded ones left out. Null when the server
    /// doesn't answer with a list.
    /// </summary>
    private static async Task<List<string>?> ListLocalModelsAsync(HttpClient client, CancellationToken cancellationToken)
    {
        if (AiServer.ModelsUri is not { } uri)
            return null;
        using var request = AiServer.Request(HttpMethod.Get, uri);
        using var res = await client.SendAsync(request, cancellationToken);
        if (!res.IsSuccessStatusCode)
            return null;

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var (list, key) = AiServer.IsOpenAi ? ("data", "id") : ("models", "name");
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty(list, out var models) || models.ValueKind != JsonValueKind.Array)
            return null;
        return models.EnumerateArray()
            .Where(m => m.ValueKind == JsonValueKind.Object && !IsCloudModelElement(m))
            .Select(m => m.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null)
            .Where(n => !string.IsNullOrEmpty(n) && !IsCloudModel(n))
            .Select(n => n!)
            .ToList();
    }

    private async Task<string> EnsureModelResolvedAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_resolvedModel))
            return _resolvedModel;
        if (AiServer.IsOpenAi && AiServer.OpenAiBase is null)
            throw new ConversionRefusedException("error.ai_server_not_local", AiServer.Address);

        if (!string.IsNullOrWhiteSpace(_options.Model))
        {
            if (IsCloudModel(_options.Model) || await CheckModelRemoteCloudAsync(_options.Model, cancellationToken))
                throw new ConversionRefusedException("error.translation_cloud_model_forbidden");
            _resolvedModel = _options.Model;
            return _resolvedModel;
        }

        var preferred = await GetPreferredLocalOllamaModelAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(preferred))
            throw new ConversionRefusedException(AiServer.IsOpenAi ? "error.ai_server_no_model" : "engines.package.translator.no_model", AiServer.Address);

        if (IsCloudModel(preferred) || await CheckModelRemoteCloudAsync(preferred, cancellationToken))
            throw new ConversionRefusedException("error.translation_cloud_model_forbidden");

        _resolvedModel = preferred;
        return _resolvedModel;
    }

    private async Task<bool> CheckModelRemoteCloudAsync(string modelName, CancellationToken cancellationToken)
    {
        if (AiServer.IsOpenAi)
            return await CheckModelListedAsync(modelName, cancellationToken);
        try
        {
            var client = _http ?? SharedHttpClient;
            var body = new { model = modelName };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(AiServer.AnswerTimeout);
            using var res = await client.PostAsJsonAsync(new Uri(OllamaEndpoint.Base, "/api/show"), body, limit.Token);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new ConversionRefusedException("error.translation_model_not_found");

            if (!res.IsSuccessStatusCode)
                return true;

            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(limit.Token), cancellationToken: limit.Token);
            return IsCloudModelElement(doc.RootElement);
        }
        catch (ConversionRefusedException)
        {
            throw;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// An OpenAI-compatible server has no <c>/api/show</c>: a model it doesn't list is a missing model, as in Ollama.
    /// Returns false (not cloud-forwarded) when it's listed; a server that doesn't answer with a list is a missing server.
    /// </summary>
    private async Task<bool> CheckModelListedAsync(string modelName, CancellationToken cancellationToken)
    {
        List<string>? names;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(AiServer.AnswerTimeout);
            names = await ListLocalModelsAsync(_http ?? SharedHttpClient, limit.Token);
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            // An error, or the server not answering in time: a missing server. The caller's own cancel goes on up.
            names = null;
        }
        if (names is null)
            throw new ConversionRefusedException("error.translation_needs_server", AiServer.Address);
        if (!names.Contains(modelName, StringComparer.Ordinal))
            throw new ConversionRefusedException("error.ai_server_model_not_found");
        return false;
    }

    public async Task<string> TranslateTextAsync(string text, string toLang, string fromLang = "auto", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var targetLang = NormalizeLanguage(toLang);
        var sourceLang = string.IsNullOrWhiteSpace(fromLang) || fromLang.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "auto" : NormalizeLanguage(fromLang);

        if (string.Equals(sourceLang, targetLang, StringComparison.OrdinalIgnoreCase))
            return text;

        var model = await EnsureModelResolvedAsync(cancellationToken);
        return await TranslateWithLocalOllamaAsync(text, targetLang, sourceLang, model, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> TranslateBatchAsync(IReadOnlyList<string> texts, string toLang, string fromLang = "auto", CancellationToken cancellationToken = default)
    {
        if (texts.Count == 0)
            return [];

        await EnsureModelResolvedAsync(cancellationToken);
        var results = new List<string>(texts.Count);
        foreach (var text in texts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await TranslateTextAsync(text, toLang, fromLang, cancellationToken));
        }
        return results;
    }

    private async Task<string> TranslateWithLocalOllamaAsync(string text, string targetLang, string sourceLang, string model, CancellationToken cancellationToken)
    {
        var targetName = LanguageDisplayName(targetLang);
        var system = $"You are a professional book and document translator. Translate the given text into {targetName}.\n" +
                     "Rules:\n" +
                     "- Preserve all formatting tags (such as <b>, <i>, <a>, <div>, etc.) and slot tags (<s0>, <s1>, etc.) exactly.\n" +
                     "- Maintain the exact same paragraph and line structure.\n" +
                     "- Output ONLY the translated text without commentary, intro, rules, or explanation.";

        if (AiServer.IsOpenAi)
            return await TranslateWithOpenAiAsync(text, system, model, cancellationToken);

        var requestBody = new
        {
            model,
            system,
            prompt = text,
            stream = false,
            think = false,
            options = new { temperature = 0.1 }
        };

        var client = _http ?? SharedHttpClient;
        return await WithAnswerTimeoutAsync(async ct =>
        {
            using var response = await client.PostAsJsonAsync(new Uri(OllamaEndpoint.Base, "/api/generate"), requestBody, ct);
            response.EnsureSuccessStatusCode();

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (json.RootElement.TryGetProperty("response", out var resp) && resp.GetString() is { } result && !string.IsNullOrWhiteSpace(result))
            {
                return StripThinkTags(result).Trim();
            }

            throw new ConversionRefusedException("error.translation_empty_response");
        }, cancellationToken);
    }

    /// <summary>
    /// Runs one translate request with its own timer: it waits <see cref="AiServer.AnswerTimeout"/> for the whole
    /// answer (#2222). The caller's cancel stays a cancel; only the timer running out is the timeout error.
    /// </summary>
    private static async Task<string> WithAnswerTimeoutAsync(Func<CancellationToken, Task<string>> request, CancellationToken cancellationToken)
    {
        var limit = AiServer.AnswerTimeout;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(limit);
        try
        {
            return await request(timer.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timer.IsCancellationRequested)
        {
            throw new ConversionRefusedException("error.ai_server_timeout", limit.TotalMinutes.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>The same prompt through an OpenAI-compatible <c>/v1/chat/completions</c>, not streamed.</summary>
    private async Task<string> TranslateWithOpenAiAsync(string text, string system, string model, CancellationToken cancellationToken)
    {
        if (AiServer.OpenAiBase is not { } baseUri)
            throw new ConversionRefusedException("error.ai_server_not_local", AiServer.Address);

        var requestBody = new
        {
            model,
            messages = new[]
            {
                new { role = "system", content = system },
                new { role = "user", content = text },
            },
            stream = false,
            temperature = 0.1,
        };

        var client = _http ?? SharedHttpClient;
        return await WithAnswerTimeoutAsync(async ct =>
        {
            using var request = AiServer.Request(HttpMethod.Post, new Uri(baseUri, "chat/completions"));
            request.Content = JsonContent.Create(requestBody);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
                && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                && content.GetString() is { } result && !string.IsNullOrWhiteSpace(result))
            {
                return StripThinkTags(result).Trim();
            }

            throw new ConversionRefusedException("error.ai_server_empty_response");
        }, cancellationToken);
    }

    private static string StripThinkTags(string text) =>
        Regex.Replace(text, @"<think>.*?</think>", "", RegexOptions.Singleline).Trim();

    private static readonly Dictionary<string, string> LanguageMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["th"] = "th",
        ["thai"] = "th",
        ["ไทย"] = "th",
        ["id"] = "id",
        ["indonesian"] = "id",
        ["bahasa indonesia"] = "id",
        ["en"] = "en",
        ["english"] = "en",
        ["es"] = "es",
        ["spanish"] = "es",
        ["español"] = "es",
        ["fr"] = "fr",
        ["french"] = "fr",
        ["français"] = "fr",
        ["de"] = "de",
        ["german"] = "de",
        ["deutsch"] = "de",
        ["zh"] = "zh",
        ["chinese"] = "zh",
        ["zh-cn"] = "zh",
        ["zh-tw"] = "zh",
        ["hi"] = "hi",
        ["hindi"] = "hi",
        ["हिन्दी"] = "hi",
        ["ja"] = "ja",
        ["japanese"] = "ja",
        ["日本語"] = "ja",
        ["ko"] = "ko",
        ["korean"] = "ko",
        ["한국어"] = "ko",
        ["ru"] = "ru",
        ["russian"] = "ru",
        ["русский"] = "ru",
        ["pt"] = "pt",
        ["portuguese"] = "pt",
        ["português"] = "pt",
        ["ar"] = "ar",
        ["arabic"] = "ar",
        ["العربية"] = "ar",
        ["ne"] = "ne",
        ["nepali"] = "ne",
        ["नेपाली"] = "ne",
        ["it"] = "it",
        ["italian"] = "it",
        ["italiano"] = "it",
        ["nl"] = "nl",
        ["dutch"] = "nl",
        ["nederlands"] = "nl",
        ["pl"] = "pl",
        ["polish"] = "pl",
        ["polski"] = "pl",
        ["tr"] = "tr",
        ["turkish"] = "tr",
        ["türkçe"] = "tr",
        ["uk"] = "uk",
        ["ukrainian"] = "uk",
        ["українська"] = "uk",
        ["vi"] = "vi",
        ["vietnamese"] = "vi",
        ["tiếng việt"] = "vi",
        ["bn"] = "bn",
        ["bn-bd"] = "bn",
        ["bengali"] = "bn",
        ["bangla"] = "bn",
        ["বাংলা"] = "bn",
        ["fa"] = "fa",
        ["persian"] = "fa",
        ["farsi"] = "fa",
        ["فارسی"] = "fa",
        ["et"] = "et",
        ["et-ee"] = "et",
        ["estonian"] = "et",
        ["eesti"] = "et"
    };

    private static readonly Dictionary<string, string> CodeToNameMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "English",
        ["es"] = "Spanish",
        ["fr"] = "French",
        ["de"] = "German",
        ["zh"] = "Chinese",
        ["hi"] = "Hindi",
        ["ja"] = "Japanese",
        ["ko"] = "Korean",
        ["ru"] = "Russian",
        ["pt"] = "Portuguese",
        ["ar"] = "Arabic",
        ["ne"] = "Nepali",
        ["it"] = "Italian",
        ["nl"] = "Dutch",
        ["pl"] = "Polish",
        ["tr"] = "Turkish",
        ["th"] = "Thai",
        ["id"] = "Indonesian",
        ["uk"] = "Ukrainian",
        ["vi"] = "Vietnamese",
        ["bn"] = "Bengali",
        ["fa"] = "Persian",
        ["et"] = "Estonian"
    };
}
