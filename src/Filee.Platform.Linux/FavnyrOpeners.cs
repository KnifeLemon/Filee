// Keeps Filee's "Convert with Filee" command in Favnyr's openers.toml without touching the user's own commands.

using System.Globalization;
using System.Text;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Filee.Platform.Linux;

/// <summary>
/// Favnyr (https://github.com/GlitchAwakened/Favnyr) has no scripts folder: what it shows on right-click are
/// "openers", the <c>[[openers]]</c> entries of one <c>$XDG_DATA_HOME/favnyr/openers.toml</c> that also holds the
/// user's own commands. As with Thunar's uca.xml, only the entry with Filee's id is replaced; the rest of the file is
/// kept as it was, comments and layout included.
/// </summary>
internal static class FavnyrOpeners
{
    /// <summary>The <c>id</c> of Filee's entry. Favnyr generates <c>op-…</c> ids for its own, so this one can't clash.</summary>
    internal const string Id = "filee-convert";

    private const string TableName = "openers";

    // Favnyr's ctx_menu bits: 1 = right-click on a file, 2 = on a folder, 4 = on the view's background. Files only, as
    // the Nemo action (Extensions=nodirs) and the Thunar action (file patterns) do.
    private const long FilesOnly = 1;

    // {files} is a whole argument that Favnyr expands into one argument per selected path, so a selection opens one
    // Filee window, as %F does in the desktop entries. Favnyr runs the program without a shell.
    private static readonly string[] Arguments = ["--convert", "{files}"];

    /// <summary>
    /// <paramref name="contents"/> with Filee's entry added, updated or removed. Returns the same string when there is
    /// nothing to change, so the counters Favnyr keeps in the entry (use_count, used_exts) survive a restart of Filee.
    /// Throws <see cref="InvalidDataException"/> for a file Favnyr itself couldn't read, rather than writing over it.
    /// </summary>
    internal static string Update(string contents, bool enabled, string executablePath, string label)
    {
        var document = Parse(contents);
        var own = OwnEntries(document).ToList();
        var add = enabled && CanLaunch(executablePath);
        if (add && own.Count == 1 && IsCurrent(own[0], executablePath, label))
            return contents;
        if (!add && own.Count == 0)
            return contents;
        var updated = Remove(contents, document, own);
        return add ? Append(updated, executablePath, label) : updated;
    }

    /// <summary>
    /// <paramref name="contents"/> without the entries Filee added for <paramref name="executablePath"/>, or null when
    /// there are none (another copy's entry, the user's commands and an unreadable file are left alone).
    /// </summary>
    internal static string? RemoveOwned(string contents, string executablePath)
    {
        DocumentSyntax document;
        try { document = Parse(contents); }
        catch (InvalidDataException) { return null; }
        var owned = OwnEntries(document).Where(entry => Field(entry, "program") as string == executablePath).ToList();
        return owned.Count == 0 ? null : Remove(contents, document, owned);
    }

    /// <summary>
    /// Whether Favnyr would launch <paramref name="executablePath"/> as written. It expands <c>$NAME</c> and
    /// <c>${NAME}</c> in an opener's program with no way to escape them, so a path like that could run something else.
    /// A <c>$</c> followed by anything else stays literal.
    /// </summary>
    internal static bool CanLaunch(string executablePath)
    {
        for (var i = executablePath.IndexOf('$'); i >= 0 && i + 1 < executablePath.Length; i = executablePath.IndexOf('$', i + 1))
        {
            var next = executablePath[i + 1];
            if (next is '{' or '_' || char.IsAsciiLetter(next))
                return false;
        }
        return true;
    }

    private static DocumentSyntax Parse(string contents)
    {
        var document = SyntaxParser.Parse(contents, "openers.toml", validate: true);
        if (document.HasErrors)
            throw new InvalidDataException("Favnyr's openers.toml is not valid TOML: " + string.Join("; ", document.Diagnostics));
        // An "openers" written another way ("openers = [...]", "[openers]") can't take one more [[openers]] header:
        // Favnyr would no longer read the file and would set all of the user's commands aside.
        if (document.KeyValues.Any(item => KeyName(item.Key) == TableName)
            || document.Tables.Any(table => table is not TableArraySyntax && KeyName(table.Name) == TableName))
            throw new InvalidDataException("Favnyr's openers.toml has an \"openers\" that isn't an array of tables.");
        return document;
    }

    private static IEnumerable<TableArraySyntax> OwnEntries(DocumentSyntax document) => document.Tables
        .OfType<TableArraySyntax>()
        .Where(table => KeyName(table.Name) == TableName && Field(table, "id") as string == Id);

    private static string? KeyName(KeySyntax? key) => key?.ToString().Trim();

    // Reads one entry on its own, so values are compared after TOML unescaping whichever spelling Favnyr saved.
    private static object? Field(TableArraySyntax entry, string name)
    {
        var table = TomlSerializer.Deserialize<TomlTable>(entry.ToString());
        return table is not null && table.TryGetValue(TableName, out var array) && array is TomlTableArray { Count: 1 } entries
            && entries[0].TryGetValue(name, out var value) ? value : null;
    }

    private static bool IsCurrent(TableArraySyntax entry, string executablePath, string label) =>
        Field(entry, "program") as string == executablePath
        && Field(entry, "label") as string == label
        && Field(entry, "assoc") is null
        && Field(entry, "archive_dialog") is null or false
        && Field(entry, "ctx_menu") is long menu && menu == FilesOnly
        && Strings(Field(entry, "args")).SequenceEqual(Arguments)
        && Strings(Field(entry, "ctx_exts")).SequenceEqual(["*"]);

    private static IEnumerable<string?> Strings(object? value) => value is TomlArray array ? array.Select(item => item as string) : [];

    private static string Remove(string contents, DocumentSyntax document, List<TableArraySyntax> entries)
    {
        if (entries.Count == 0)
            return contents;
        foreach (var entry in entries)
            document.Tables.RemoveChild(entry);
        // The blank line Filee put before its entry would be left at the end: trailing blank lines become one newline.
        var updated = document.ToString().TrimEnd('\n', '\r', ' ', '\t');
        return updated.Length == 0 ? "" : updated + "\n";
    }

    private static string Append(string contents, string executablePath, string label)
    {
        var entry = new StringBuilder();
        if (contents.Length > 0)
            entry.Append(contents.EndsWith('\n') ? "\n" : "\n\n");
        entry.Append("[[").Append(TableName).Append("]]\n")
            .Append("id = ").Append(Quote(Id)).Append('\n')
            .Append("label = ").Append(Quote(label)).Append('\n')
            .Append("program = ").Append(Quote(executablePath)).Append('\n')
            .Append("args = [").Append(string.Join(", ", Arguments.Select(Quote))).Append("]\n")
            .Append("ctx_menu = ").Append(FilesOnly.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append("ctx_exts = [").Append(Quote("*")).Append("]\n");
        return contents + entry;
    }

    /// <summary>A TOML basic string: backslash, quote and control characters escaped.</summary>
    internal static string Quote(string value)
    {
        var quoted = new StringBuilder("\"");
        foreach (var character in value)
        {
            quoted.Append(character switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' or '\u007f' => "\\u" + ((int)character).ToString("X4", CultureInfo.InvariantCulture),
                _ => character.ToString(),
            });
        }
        return quoted.Append('"').ToString();
    }
}
