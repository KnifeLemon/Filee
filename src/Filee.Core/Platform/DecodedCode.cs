// One code read from a picture: its payload as text and the 2D symbology it was encoded in.

namespace Filee.Core.Platform;

/// <summary>The four 2D symbologies Read QR code reads.</summary>
public enum CodeSymbology
{
    Qr,
    Aztec,
    DataMatrix,
    Pdf417,
}

/// <summary>One decoded code from a picture.</summary>
/// <param name="Text">The payload as displayable text, without trailing line breaks, or hex when <see cref="IsBinary"/>.</param>
/// <param name="Symbology">The symbology that carried <see cref="Text"/>.</param>
/// <param name="IsBinary">True when the payload isn't text and <see cref="Text"/> holds hex digits.</param>
public sealed record DecodedCode(string Text, CodeSymbology Symbology, bool IsBinary = false)
{
    /// <summary>Whether Open link may launch <see cref="Text"/> in the system browser or mail app.</summary>
    public bool IsLink => !IsBinary && CodeLink.KindOf(Text) != CodeLinkKind.None;
}

/// <summary>Which safe scheme a code's text uses, if any.</summary>
public enum CodeLinkKind
{
    None,
    Web,
    Mailto,
}

/// <summary>
/// Only <c>http</c>, <c>https</c> and <c>mailto</c> addresses may be opened from a code: anything else (plain text,
/// Wi-Fi strings, <c>file:</c>, <c>javascript:</c>, ...) gets Copy alone.
/// </summary>
public static class CodeLink
{
    /// <summary>The safe scheme of <paramref name="text"/>, or <see cref="CodeLinkKind.None"/>.</summary>
    public static CodeLinkKind KindOf(string? text) => UriOf(text) is { } uri
        ? uri.Scheme switch
        {
            "http" or "https" => CodeLinkKind.Web,
            "mailto" => CodeLinkKind.Mailto,
            _ => CodeLinkKind.None,
        }
        : CodeLinkKind.None;

    /// <summary>A safe absolute <see cref="Uri"/> for <paramref name="text"/>, or null.</summary>
    public static Uri? UriOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();
        if (trimmed.Any(char.IsControl))
            return null;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return null;
        if (uri.Scheme is "http" or "https")
            return string.IsNullOrEmpty(uri.Host) ? null : uri;
        if (uri.Scheme == "mailto")
            return trimmed.Length > "mailto:".Length && trimmed.Contains('@') ? uri : null;
        return null;
    }
}
