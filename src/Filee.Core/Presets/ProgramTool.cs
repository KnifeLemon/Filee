// The command line of a "Run a program" preset: the argument template with its placeholders expanded.
// Pure logic, unit tested. The expansion rules are what issue #966 agrees on with the maintainer:
// every placeholder expands inside one argument and is never split; {inputs} is the one placeholder that
// becomes several arguments (one per path) and only when it stands alone as an argument. The expansion
// runs in ONE pass, so a path that happens to contain "{name}" is never expanded again.

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Formats;
using Filee.Core.Settings;

namespace Filee.Core.Presets;

/// <summary>Expands the argument template of a "Run a program" preset into single arguments.</summary>
public static partial class ProgramTool
{
    /// <summary>The one path of a per-file run.</summary>
    public const string InputPlaceholder = "{input}";

    /// <summary>All paths of an all-files run: the one placeholder that expands into several arguments.</summary>
    public const string InputsPlaceholder = "{inputs}";

    /// <summary>Name without extension of the first input.</summary>
    public const string NamePlaceholder = "{name}";

    /// <summary>Extension without dot of the first input.</summary>
    public const string ExtPlaceholder = "{ext}";

    /// <summary>Directory of the first input.</summary>
    public const string DirPlaceholder = "{dir}";

    /// <summary>The output path Filee picked under the usual output rules.</summary>
    public const string OutputPlaceholder = "{output}";

    /// <summary>The directory the output goes into.</summary>
    public const string OutputDirPlaceholder = "{outputDir}";

    /// <summary>Windows stops accepting a command line past this many characters: the start would fail with no message.</summary>
    public const int MaxCommandLineLength = 32767;

    /// <summary>Key of the error shown for a template that uses <c>{inputs}</c> inside a longer argument.</summary>
    public const string InputsAloneErrorKey = "error.program_inputs_alone";

    [GeneratedRegex(@"\{(input|inputs|name|ext|dir|output|outputDir)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    /// <summary>
    /// Splits the template the way a command line is read (spaces separate, double quotes group) and expands the
    /// placeholders in one pass. Every placeholder fills one argument; <see cref="InputsPlaceholder"/> becomes one
    /// argument per path, but only when it stands alone (see <see cref="InputsAlone"/>). <paramref name="output"/>
    /// may be null while the placeholder still expands, as an empty argument.
    /// </summary>
    /// <exception cref="ArgumentException">The template uses <c>{inputs}</c> inside a longer argument.</exception>
    public static List<string> BuildArguments(string? template, IReadOnlyList<string> inputs, string? output) =>
        ExpandTemplate(template, inputs, name => name switch
        {
            "output" => output ?? "",
            "outputdir" => output is null ? "" : Path.GetDirectoryName(Path.GetFullPath(output)) ?? "",
            _ => FirstValue(inputs, name),
        });

    /// <summary>
    /// The arguments as the confirmation dialog and the editor preview show them: everything expanded except
    /// <c>{output}</c> and <c>{outputDir}</c>, which stay visible so the whole command is there to read.
    /// </summary>
    public static List<string> PreviewArguments(string? template, IReadOnlyList<string> inputs) =>
        ExpandTemplate(template, inputs, name => name switch
        {
            "output" => OutputPlaceholder,
            "outputdir" => OutputDirPlaceholder,
            _ => FirstValue(inputs, name),
        });

    private static List<string> ExpandTemplate(string? template, IReadOnlyList<string> inputs, Func<string, string> valueOf)
    {
        if (!InputsAlone(template))
            throw new ArgumentException($"{InputsPlaceholder} must stand alone as an argument.", nameof(template));

        var arguments = new List<string>();
        foreach (var token in Tokens(template ?? ""))
        {
            if (token.Equals(InputsPlaceholder, StringComparison.OrdinalIgnoreCase))
                arguments.AddRange(inputs); // one ArgumentList entry per path: no shell, no injection surface
            else
                arguments.Add(Expand(token, name => valueOf(name.ToLowerInvariant())));
        }
        return arguments;
    }

    /// <summary>
    /// True unless <c>{inputs}</c> appears inside a longer argument (<c>--files={inputs}</c>): no separator is right
    /// for every program, so the editor refuses it instead of guessing (issue #966).
    /// </summary>
    public static bool InputsAlone(string? template) =>
        template is null
        || Tokens(template).All(token => token.Equals(InputsPlaceholder, StringComparison.OrdinalIgnoreCase)
                                          || !token.Contains(InputsPlaceholder, StringComparison.OrdinalIgnoreCase));

    /// <summary>True if the template asks for the output path Filee picks.</summary>
    public static bool ReferencesOutput(string? template) =>
        template is not null
        && (template.Contains(OutputPlaceholder, StringComparison.OrdinalIgnoreCase)
            || template.Contains(OutputDirPlaceholder, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What the confirmation step of an imported preset hashes: the program, the argument template and the mode —
    /// not the expanded command (every new input would ask again) and not the program's contents (issue #966).
    /// An unusable program path hashes to nothing, so it never counts as confirmed.
    /// </summary>
    public static string CommandHash(string? executable, string? arguments, bool allFiles)
    {
        var program = (executable ?? "").Trim();
        if (!IsUsableExecutable(program))
            return "";
        string full;
        try
        {
            full = Path.GetFullPath(program);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
        // On case-sensitive file systems /opt/Tool and /opt/tool are different programs.
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            full = full.ToLowerInvariant();
        var normalized = full + "\n" + (allFiles ? "all\n" : "one\n") + (arguments ?? "").Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>
    /// True when this exact program, template and mode were approved on this computer. The app and the CLI both ask
    /// before a preset runs: an imported bundle replaces presets by id, so a shared preset must never run unseen
    /// (issue #966).
    /// </summary>
    public static bool IsConfirmed(AppSettings settings, Preset preset) =>
        CommandHash(preset.Program.Executable, preset.Program.Arguments, preset.Program.AllFiles) is { Length: > 0 } hash
        && settings.ConfirmedPrograms.TryGetValue(preset.Id, out var stored)
        && stored == hash;

    /// <summary>Records the approval of a preset's current command, on this computer.</summary>
    public static void MarkConfirmed(AppSettings settings, Preset preset) =>
        settings.ConfirmedPrograms[preset.Id] =
            CommandHash(preset.Program.Executable, preset.Program.Arguments, preset.Program.AllFiles);

    /// <summary>
    /// The longest the start could be on Windows: the program (which .NET always quotes) plus every argument, quoted as
    /// needed, the spaces between them and the terminating null. Past that nothing starts at all, so the job stops first
    /// with a message instead (a big all-files run is what gets there).
    /// </summary>
    public static int CommandLineLength(string? executable, IReadOnlyList<string> arguments)
    {
        var length = QuotedProgram(executable ?? "").Length + 1;
        foreach (var argument in arguments)
            length += 1 + Quoted(argument).Length;
        return length;
    }

    /// <summary>True when the command line exceeds Windows' CreateProcess limit (including the terminating null).</summary>
    public static bool TooLongForWindows(string? executable, IReadOnlyList<string> arguments) =>
        OperatingSystem.IsWindows() && CommandLineLength(executable, arguments) >= MaxCommandLineLength;

    /// <summary>
    /// True for a program path Filee can start: an absolute path with no control or null characters.
    /// <see cref="Path.IsPathFullyQualified(string)"/> rejects <c>C:calc.exe</c> and <c>\Tools\x.exe</c>, which
    /// <see cref="Path.IsPathRooted(string?)"/> accepts (issue #966 review).
    /// </summary>
    public static bool IsUsableExecutable(string? executable)
    {
        var program = (executable ?? "").Trim();
        if (program.Length == 0 || program.Any(char.IsControl) || !Path.IsPathFullyQualified(program))
            return false;
        try
        {
            _ = Path.GetFullPath(program);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// True for an output extension Filee can put in a path: empty (<c>*</c>, same as source) or letters and digits.
    /// Checked both in the editor and in the queue, so a hand-edited or imported preset can't put ".." in a name.
    /// </summary>
    public static bool IsValidOutputExtension(string? extension)
    {
        var ext = (extension ?? "").Trim().TrimStart('.');
        if (ext.Length == 0 || ext == BuiltInData.SameAsSource)
            return true;
        return ext.Length <= 32 && ext.All(char.IsLetterOrDigit);
    }

    /// <summary>
    /// Resolves what the user typed in "Accepted formats": a format id, an extension with or without a dot, or
    /// <c>folder</c>. Returns the canonical format id, or null when Filee doesn't know it.
    /// </summary>
    public static string? NormalizeAccept(string? text)
    {
        var key = (text ?? "").Trim().TrimStart('.').ToLowerInvariant();
        if (key.Length == 0)
            return null;
        return FormatRegistry.FindById(key)?.Id
               ?? FormatRegistry.FindByExtension(key)?.Id
               ?? (key == FormatRegistry.Folder ? FormatRegistry.Folder : null);
    }

    /// <summary>
    /// The sources a <see cref="PresetKind.RunProgram"/> preset actually receives: folders only when
    /// <see cref="ProgramOptions.AcceptsFolders"/>, and files only in its accepted formats when any are named.
    /// Shared by the donut, the CLI and the queue (issue #966 review).
    /// </summary>
    public static List<string> SelectSources(Preset preset, IReadOnlyList<string> sources)
    {
        var accepts = preset.Program.Accepts;
        var results = new List<string>(sources.Count);
        foreach (var path in sources)
        {
            if (Directory.Exists(path))
            {
                if (preset.Program.AcceptsFolders)
                    results.Add(path);
                continue;
            }
            if (accepts.Count == 0
                || FormatRegistry.Detect(path) is { } format
                   && accepts.Any(a => string.Equals(a, format.Id, StringComparison.OrdinalIgnoreCase)))
                results.Add(path);
        }
        return results;
    }

    private static string FirstValue(IReadOnlyList<string> inputs, string name)
    {
        var first = inputs.Count > 0 ? inputs[0] : "";
        return name switch
        {
            "input" or "inputs" => first,
            "name" => Path.GetFileNameWithoutExtension(first),
            "ext" => Path.GetExtension(first).TrimStart('.'),
            "dir" => first.Length == 0 ? "" : Path.GetDirectoryName(Path.GetFullPath(first)) ?? "",
            _ => "",
        };
    }

    /// <summary>Splits a command line into tokens: spaces separate, double quotes group and are removed.</summary>
    private static IEnumerable<string> Tokens(string template)
    {
        var current = new StringBuilder();
        var quoted = false;
        var started = false;
        foreach (var ch in template)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (!quoted && char.IsWhiteSpace(ch))
            {
                if (started || current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                    started = false;
                }
            }
            else
            {
                current.Append(ch);
                started = true;
            }
        }
        if (started || current.Length > 0)
            yield return current.ToString();
    }

    /// <summary>One pass over the whole token: text a path brings in is never expanded again.</summary>
    private static string Expand(string token, Func<string, string> valueOf) =>
        Placeholder().Replace(token, match => valueOf(match.Groups[1].Value));

    private static string QuotedProgram(string argument) => "\"" + argument.Replace("\"", "\\\"") + "\"";

    private static string Quoted(string argument) =>
        argument.Length == 0 || argument.Contains(' ') || argument.Contains('\t')
            ? "\"" + argument.Replace("\"", "\\\"") + "\""
            : argument;
}
