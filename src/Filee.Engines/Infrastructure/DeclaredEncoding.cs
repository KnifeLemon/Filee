// The encoding a file names in its own charset= or encoding="…" declaration, read the way browsers read it.

using System.Text;

namespace Filee.Engines.Infrastructure;

/// <summary>Looks up the encoding a file declares (HTML meta charset, XML encoding, SAMI, vCard CHARSET).</summary>
internal static class DeclaredEncoding
{
    /// <summary>
    /// The labels the WHATWG Encoding Standard reads as EUC-KR, plus Windows' own names for code page 949. .NET's
    /// <see cref="Encoding.GetEncoding(string)"/> maps "euc-kr" to strict EUC-KR (code page 51949), which holds only the
    /// 2,350 Hangul syllables of KS X 1001, and does not know "cp949" or "windows-949" at all.
    /// </summary>
    private static readonly HashSet<string> Korean = new(StringComparer.OrdinalIgnoreCase)
    {
        "cseuckr", "csksc56011987", "euc-kr", "iso-ir-149", "korean", "ks_c_5601-1987", "ks_c_5601-1989", "ksc5601",
        "ksc_5601", "windows-949", "cp949",
    };

    /// <summary>
    /// The encoding <paramref name="label"/> names. Every EUC-KR label means CP949 (EUC-KR plus Microsoft's extra
    /// Hangul), as it does in browsers: Korean files labelled euc-kr are nearly always saved as CP949, and the other
    /// 8,822 syllables (똠, 뷁, many names) came out as junk under strict EUC-KR. Throws <see cref="ArgumentException"/>
    /// for a name no encoding has, like <see cref="Encoding.GetEncoding(string)"/>.
    /// </summary>
    public static Encoding Get(string label)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return IsKorean(label) ? Encoding.GetEncoding(949) : Encoding.GetEncoding(label);
    }

    /// <summary>True when <paramref name="label"/> is one of the EUC-KR names <see cref="Get"/> reads as CP949.</summary>
    public static bool IsKorean(string? label) => label is not null && Korean.Contains(label.Trim());
}
