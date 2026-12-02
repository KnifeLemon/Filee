using Filee.Core.Settings;

namespace Filee.Engines.Translation;

/// <summary>
/// The local AI server the translator talks to (#1722): Ollama's API, or an OpenAI-compatible one (<c>/v1</c>). Set
/// from the settings at start-up and whenever they're saved, like the LibreOffice switches in EngineEnvironment.
/// </summary>
public static class AiServer
{
    public static AiServerKind Kind { get; set; }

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
