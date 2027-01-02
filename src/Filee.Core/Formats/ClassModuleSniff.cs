// Tells a LaTeX class file (.cls) from a VBA class module (.cls) by its text, never by its extension alone.

using System.Text;

namespace Filee.Core.Formats;

/// <summary>
/// Recognises LaTeX class files that share the <c>.cls</c> extension with VBA class modules (#2704). Only the start
/// of the file is inspected; VBA exports begin with <c>VERSION 1.0 CLASS</c> or carry <c>Attribute VB_</c> lines,
/// while a LaTeX class defines itself with <c>\ProvidesClass</c>, <c>\NeedsTeXFormat</c> or <c>\LoadClass</c>.
/// </summary>
internal static class ClassModuleSniff
{
    private static readonly string[] LatexCommands = ["ProvidesClass", "NeedsTeXFormat", "LoadClass", "DeclareOption", "ProcessOptions"];

    /// <summary>True when <paramref name="head"/> looks like a LaTeX class file rather than a VBA class module.</summary>
    public static bool IsLatexClass(byte[] head)
    {
        var text = Decode(head);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r').TrimStart();
            if (line.Length == 0)
                continue;
            if (line.StartsWith("VERSION 1.0 CLASS", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Attribute VB_", StringComparison.OrdinalIgnoreCase))
                return false;
            if (line[0] != '\\')
                continue;
            var end = 1;
            while (end < line.Length && char.IsAsciiLetter(line[end]))
                end++;
            var command = line[1..end];
            if (LatexCommands.Contains(command, StringComparer.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>Decodes the head far enough to read its ASCII directives, with or without a byte order mark.</summary>
    private static string Decode(byte[] head)
    {
        if (head is [0xEF, 0xBB, 0xBF, ..])
            return Encoding.UTF8.GetString(head, 3, head.Length - 3);
        if (head is [0xFF, 0xFE, ..])
            return Encoding.Unicode.GetString(head, 2, head.Length - 2);
        if (head is [0xFE, 0xFF, ..])
            return Encoding.BigEndianUnicode.GetString(head, 2, head.Length - 2);
        if (head.Length >= 4 && head[1] == 0 && head[3] == 0 && head[0] != 0)
            return Encoding.Unicode.GetString(head);
        if (head.Length >= 4 && head[0] == 0 && head[2] == 0 && head[1] != 0)
            return Encoding.BigEndianUnicode.GetString(head);
        return Encoding.Latin1.GetString(head);
    }
}
