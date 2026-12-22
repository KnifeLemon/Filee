using System.Net.Http.Headers;
using Filee.Core.Platform;
using Filee.Core.Settings;

namespace Filee.Engines.Translation;

/// <summary>
/// The local AI server the translator talks to (#1722): Ollama's API, or an OpenAI-compatible one (<c>/v1</c>). Set
/// from the settings at start-up and whenever they're saved, like the LibreOffice switches in EngineEnvironment.
/// </summary>
public static class AiServer
{
    public static AiServerKind Kind { get; set; }

    /// <summary>The environment variable a /v1 server's key is read from, once per run.</summary>
    public const string ApiKeyVariable = "FILEE_AI_API_KEY";

    private static int _keyRead;

    /// <summary>The /v1 server's key, or null. Kept in memory only: never saved, logged or shown.</summary>
    internal static string? ApiKey { get; set; }

    /// <summary>
    /// Reads <see cref="ApiKeyVariable"/> on the first call (at start-up) and removes it from Filee's own environment,
    /// so no program Filee starts (FFmpeg, 7-Zip, LibreOffice, <c>ollama serve</c>, …) inherits it.
    /// </summary>
    public static void ReadApiKey()
    {
        if (Interlocked.Exchange(ref _keyRead, 1) == 0)
            ApiKey = TakeApiKey();
    }

    /// <summary>The key in the environment (null when empty), which is then taken out of it.</summary>
    internal static string? TakeApiKey()
    {
        var key = Environment.GetEnvironmentVariable(ApiKeyVariable)?.Trim();
        Environment.SetEnvironmentVariable(ApiKeyVariable, null);
        return string.IsNullOrEmpty(key) ? null : key;
    }

    /// <summary>
    /// A request to the AI server. The key goes along only to the /v1 address that passed the local check, never to
    /// Ollama's own API.
    /// </summary>
    public static HttpRequestMessage Request(HttpMethod method, Uri uri)
    {
        if (AiPolicy.DisablesAi)
            throw new InvalidOperationException("An administrator turned Filee's AI features off.");
        var request = new HttpRequestMessage(method, uri);
        if (ApiKey is { } key && IsOpenAi && OpenAiBase is { } openAi && openAi.IsBaseOf(uri))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    /// <summary>The default for <see cref="AnswerTimeout"/>: the same as the setting's default (#2222).</summary>
    public static readonly TimeSpan DefaultAnswerTimeout = TimeSpan.FromMinutes(2);

    private static TimeSpan _answerTimeout = DefaultAnswerTimeout;

    /// <summary>
    /// How long one translate request waits for the server's answer (#2222). Each request has its own timer, so a
    /// slow model can take longer than a fixed client timeout would allow. Zero or less falls back to the default.
    /// </summary>
    public static TimeSpan AnswerTimeout
    {
        get => _answerTimeout;
        set => _answerTimeout = value > TimeSpan.Zero ? value : DefaultAnswerTimeout;
    }

    /// <summary>The OpenAI-compatible server's address as the user typed it.</summary>
    public static string? OpenAiUrl { get; set; }

    public static bool IsOpenAi => Kind == AiServerKind.OpenAiCompatible;

    /// <summary>The OpenAI-compatible base (ending in a slash), or null when the address is empty or not on this computer.</summary>
    public static Uri? OpenAiBase => OllamaEndpoint.ParseOpenAiBase(OpenAiUrl);

    /// <summary>The server's address as shown to the user.</summary>
    public static string Address => IsOpenAi
        ? OpenAiBase?.ToString().TrimEnd('/') ?? OpenAiUrl?.Trim() ?? ""
        : OllamaEndpoint.Address;

    /// <summary>Where the list of models is: <c>/api/tags</c> or <c>/v1/models</c>. Null when the /v1 address isn't usable.</summary>
    public static Uri? ModelsUri => IsOpenAi
        ? OpenAiBase is { } b ? new Uri(b, "models") : null
        : new Uri(OllamaEndpoint.Base, "/api/tags");
}
