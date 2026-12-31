using System.Globalization;

namespace Filee.Core.Presets;

/// <summary>
/// Bates numbers (#2298, <see cref="PdfOptions.BatesNumber"/>): the digits at the end of the first one ("ABC-000001")
/// count, and keep their width. A text without digits at its end gets six of them.
/// </summary>
public static class BatesNumbers
{
    /// <summary>The number <paramref name="pages"/> after <paramref name="first"/>.</summary>
    public static string After(string first, int pages)
    {
        // Nine digits always fit; any before them stay as they are.
        var digits = Math.Min(9, first.Reverse().TakeWhile(char.IsAsciiDigit).Count());
        if (digits == 0)
            return After(first + "000001", pages);
        var number = long.Parse(first[^digits..], NumberStyles.None, CultureInfo.InvariantCulture) + pages;
        return first[..^digits] + number.ToString("D" + digits, CultureInfo.InvariantCulture);
    }
}
