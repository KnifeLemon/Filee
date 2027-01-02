// Formatting of pass field values: dates and times in the wallet's date/time styles, numbers with currency or number
// styles, relative dates, and the limited attributedValue HTML (text plus the first link).

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Filee.Engines.PkPass;

/// <summary>Formats field values of a Wallet pass.</summary>
internal static partial class PkPassValueFormat
{
    private static readonly Dictionary<string, CultureInfo> CurrencyCultures = BuildCurrencyCultures();

    /// <summary>
    /// A date/time value in the field's style, or null when the text is not an ISO 8601 date and the caller should keep
    /// the text as it is.
    /// </summary>
    public static string? Date(string text, PkPassDateStyle dateStyle, PkPassDateStyle timeStyle, bool relative, bool ignoreTimeZone, CultureInfo culture)
    {
        if (dateStyle == PkPassDateStyle.None && timeStyle == PkPassDateStyle.None && !relative)
            return null;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed))
            return null;
        var value = ignoreTimeZone ? parsed : parsed.ToLocalTime();
        if (relative)
            return Relative(value - DateTimeOffset.Now);
        var date = DatePart(value, dateStyle, culture);
        var time = TimePart(value, timeStyle, culture);
        return (date, time) switch
        {
            (not null, not null) => $"{date}, {time}",
            (not null, null) => date,
            (null, not null) => time,
            _ => null,
        };
    }

    private static string? DatePart(DateTimeOffset value, PkPassDateStyle style, CultureInfo culture)
    {
        var text = style switch
        {
            PkPassDateStyle.Short => value.ToString("d", culture),
            PkPassDateStyle.Medium => value.ToString("MMM d, yyyy", culture),
            PkPassDateStyle.Long => value.ToString("D", culture),
            PkPassDateStyle.Full => value.ToString("dddd, MMMM d, yyyy", culture),
            _ => null,
        };
        return text?.Replace('\u202F', ' ');
    }

    private static string? TimePart(DateTimeOffset value, PkPassDateStyle style, CultureInfo culture)
    {
        var text = style switch
        {
            PkPassDateStyle.Short => value.ToString("t", culture),
            PkPassDateStyle.Medium => value.ToString("h:mm:ss tt", culture),
            PkPassDateStyle.Long => value.ToString("h:mm:ss tt zzz", culture),
            PkPassDateStyle.Full => value.ToString("h:mm:ss tt zzzz", culture),
            _ => null,
        };
        return text?.Replace('\u202F', ' ');
    }

    /// <summary>"in 3 days" or "2 hours ago" for a relative date field.</summary>
    private static string Relative(TimeSpan difference)
    {
        var future = difference >= TimeSpan.Zero;
        var span = future ? difference : difference.Negate();
        string amount;
        if (span.TotalSeconds < 60)
            amount = $"{(int)span.TotalSeconds} second{((int)span.TotalSeconds == 1 ? "" : "s")}";
        else if (span.TotalMinutes < 60)
            amount = $"{(int)span.TotalMinutes} minute{((int)span.TotalMinutes == 1 ? "" : "s")}";
        else if (span.TotalHours < 24)
            amount = $"{(int)span.TotalHours} hour{((int)span.TotalHours == 1 ? "" : "s")}";
        else if (span.TotalDays < 7)
            amount = $"{(int)span.TotalDays} day{((int)span.TotalDays == 1 ? "" : "s")}";
        else if (span.TotalDays < 30)
            amount = $"{(int)(span.TotalDays / 7)} week{((int)(span.TotalDays / 7) == 1 ? "" : "s")}";
        else if (span.TotalDays < 365)
            amount = $"{(int)(span.TotalDays / 30)} month{((int)(span.TotalDays / 30) == 1 ? "" : "s")}";
        else
            amount = $"{(int)(span.TotalDays / 365)} year{((int)(span.TotalDays / 365) == 1 ? "" : "s")}";
        return future ? $"in {amount}" : $"{amount} ago";
    }

    /// <summary>A numeric field value in its number style or currency.</summary>
    public static string Number(decimal value, PkPassNumberStyle style, string? currencyCode, CultureInfo culture)
    {
        if (!string.IsNullOrWhiteSpace(currencyCode))
        {
            var code = currencyCode.Trim().ToUpperInvariant();
            var format = (NumberFormatInfo)culture.NumberFormat.Clone();
            if (CurrencyCultures.TryGetValue(code, out var money))
                format.CurrencySymbol = money.NumberFormat.CurrencySymbol;
            else
                format.CurrencySymbol = code;
            format.CurrencyDecimalDigits = 2;
            return value.ToString("C", format);
        }
        return style switch
        {
            PkPassNumberStyle.Percent => value.ToString("P2", culture),
            PkPassNumberStyle.Scientific => value.ToString("0.###E+0", culture),
            PkPassNumberStyle.SpellOut => SpellOut(value, culture),
            PkPassNumberStyle.Decimal => value.ToString("#,##0.###", culture),
            _ => value.ToString(CultureInfo.InvariantCulture) is var text && text.Contains('.', StringComparison.Ordinal)
                ? value.ToString("#,##0.###", culture)
                : value.ToString("N0", culture),
        };
    }

    private static string SpellOut(decimal value, CultureInfo culture)
    {
        if (value != decimal.Truncate(value) || value < 0 || value > 999_999_999_999m)
            return value.ToString("#,##0.###", culture);
        return Words((long)value);
    }

    private static string Words(long value)
    {
        if (value == 0)
            return "zero";
        string[] ones = ["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
        string[] tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
        var parts = new List<string>();
        void Group(long n, string suffix)
        {
            if (n == 0)
                return;
            var words = new StringBuilder();
            if (n >= 100)
            {
                words.Append(ones[n / 100]).Append(" hundred");
                n %= 100;
                if (n > 0)
                    words.Append(' ');
            }
            if (n >= 20)
            {
                words.Append(tens[n / 10]);
                if (n % 10 > 0)
                    words.Append('-').Append(ones[n % 10]);
            }
            else if (n > 0)
                words.Append(ones[n]);
            if (suffix.Length > 0)
                words.Append(' ').Append(suffix);
            parts.Add(words.ToString());
        }
        Group(value / 1_000_000_000, "billion");
        Group(value / 1_000_000 % 1000, "million");
        Group(value / 1000 % 1000, "thousand");
        Group(value % 1000, "");
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Text and first link of an attributedValue: the wallet allows HTML links there; other tags are dropped, entities
    /// decoded, and line breaks kept.
    /// </summary>
    public static (string Text, string? Link) Attributed(string html)
    {
        string? link = null;
        var normalized = html.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var withText = TagRegex().Replace(normalized, match =>
        {
            var tag = match.Value;
            if (tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase))
                return "\n";
            if (tag.StartsWith("</p", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("</div", StringComparison.OrdinalIgnoreCase))
                return "\n";
            if (link is null && tag.StartsWith("<a ", StringComparison.OrdinalIgnoreCase))
                link = HrefRegex().Match(tag) is { Success: true } href ? WebUtility.HtmlDecode(href.Groups[2].Value) : null;
            return "";
        });
        var text = WebUtility.HtmlDecode(withText).Trim();
        return (text, link);
    }

    /// <summary>True when a value holds simple HTML (old passes put links in backFields' plain value).</summary>
    public static bool LooksLikeMarkup(string text) => MarkupRegex().IsMatch(text);

    private static Dictionary<string, CultureInfo> BuildCurrencyCultures()
    {
        var map = new Dictionary<string, CultureInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var code = new RegionInfo(culture.Name).ISOCurrencySymbol;
                if (!string.IsNullOrEmpty(code) && !map.ContainsKey(code))
                    map[code] = culture;
            }
            catch (ArgumentException)
            {
                // Cultures without a region have no currency.
            }
        }
        return map;
    }

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex TagRegex();

    [GeneratedRegex("href\\s*=\\s*([\"'])(.*?)\\1", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();

    [GeneratedRegex(@"<\s*(?:a|b|i|u|em|strong|br|p|div|span|small|big|font)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MarkupRegex();
}
