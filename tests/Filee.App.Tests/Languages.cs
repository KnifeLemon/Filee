using System.Text.Json;

namespace Filee.App.Tests;

/// <summary>The app's source folder and its language files, read as the tests of the key hints need them.</summary>
internal static class Languages
{
    /// <summary>The app's source folder, <c>src/Filee.App</c>.</summary>
    internal static string AppSource => Path.Combine(WhatsNewMedia.RepositoryRoot, "src", "Filee.App");

    /// <summary>The folder of the language files.</summary>
    internal static string Folder => Path.Combine(AppSource, "Assets", "i18n");

    /// <summary>The strings of the language <paramref name="code"/>, such as <c>en</c> or <c>ar</c>.</summary>
    internal static Dictionary<string, string> Load(string code) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Folder, code + ".json")))!;
}
