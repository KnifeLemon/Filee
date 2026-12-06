// The built-in "Clean" detectors (see PiiDetector.cs). Each one is a regular expression that finds candidates and a few
// rules that throw out what only looks like one (a date read as a phone number, a version read as an address, a word
// read as a key). They aim to cover too much rather than too little: the review screen lets the user turn a box off.

using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Filee.Core.Redaction;

/// <summary>Helpers the detectors share.</summary>
internal static class Chars
{
    public static int Digits(ReadOnlySpan<char> s)
    {
        var n = 0;
        foreach (var c in s)
            if (char.IsAsciiDigit(c))
                n++;
        return n;
    }

    public static string DigitsOf(string s) => new([.. s.Where(char.IsAsciiDigit)]);
}

/// <summary>E-mail addresses: <c>name@example.com</c>.</summary>
public sealed partial class EmailDetector : IPiiDetector
{
    public string Id => "email";
    public PiiKind Kind => PiiKind.Email;

    [GeneratedRegex(@"(?<![\w.+-])[A-Za-z0-9](?:[A-Za-z0-9._%+-]{0,62}[A-Za-z0-9_%+-])?@(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,24}(?![\w-])")]
    private static partial Regex Pattern();

    public IEnumerable<PiiMatch> Find(string text)
    {
        foreach (Match m in Pattern().Matches(text))
        {
            // "a..b@x.com" isn't an address; ".." inside the name never is.
            if (!m.Value.Contains("..", StringComparison.Ordinal))
                yield return new(Kind, m.Index, m.Length, Id);
        }
    }
}

/// <summary>
/// Phone numbers: Indian mobiles (<c>+91 98765 43210</c>, <c>098765-43210</c>, <c>9876543210</c>), international numbers
/// written with a <c>+</c> and North American ones (<c>(415) 555-0132</c>). Dates, times, IP addresses and long runs of
/// digits without separators (card numbers, ids) are left to other detectors or alone.
/// </summary>
public sealed partial class PhoneDetector : IPiiDetector
{
    public string Id => "phone";
    public PiiKind Kind => PiiKind.Phone;

    // +91 / 0 / nothing, then a 10-digit mobile number starting 6–9, optionally split 5+5 or 3+3+4.
    [GeneratedRegex(@"(?<![\w+.])(?:(?:\+|00)91[\s.-]?|0)?[6-9]\d{2}(?:[\s.-]?\d){7}(?![\w.]|-\d)")]
    private static partial Regex Indian();

    // + then a country code and groups of digits with spaces, dots, dashes or brackets between them.
    [GeneratedRegex(@"(?<![\w+])\+\d{1,3}(?:[\s.-]?\(?\d{1,5}\)?){2,6}(?![\w])")]
    private static partial Regex International();

    // (415) 555-0132, 415-555-0132, 415.555.0132
    [GeneratedRegex(@"(?<![\w.+-])(?:\(\d{3}\)\s?|\d{3}[.-])\d{3}[.-]\d{4}(?![\w.]|-\d)")]
    private static partial Regex NorthAmerican();

    public IEnumerable<PiiMatch> Find(string text)
    {
        var found = new List<PiiMatch>();
        foreach (var regex in new[] { International(), Indian(), NorthAmerican() })
        {
            foreach (Match m in regex.Matches(text))
            {
                var digits = Chars.Digits(m.Value);
                if (digits is < 10 or > 15 || LooksLikeDate(m.Value))
                    continue;
                if (found.Any(f => m.Index < f.End && f.Start < m.Index + m.Length))
                    continue;
                found.Add(new(Kind, m.Index, m.Length, Id));
            }
        }
        return found.OrderBy(f => f.Start);
    }

    [GeneratedRegex(@"^\d{4}[-./]\d{1,2}[-./]\d{1,2}|^\d{1,2}[-./]\d{1,2}[-./]\d{2,4}$")]
    private static partial Regex Date();

    private static bool LooksLikeDate(string value) => Date().IsMatch(value.Trim());
}

/// <summary>IPv4 (each part 0–255) and IPv6 addresses.</summary>
public sealed partial class IpAddressDetector : IPiiDetector
{
    public string Id => "ip";
    public PiiKind Kind => PiiKind.IpAddress;

    [GeneratedRegex(@"(?<![\w.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\w]|\.\d)")]
    private static partial Regex V4();

    [GeneratedRegex(@"(?<![\w:.])[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,7}(?:%[\w]+)?(?![\w:])")]
    private static partial Regex V6();

    public IEnumerable<PiiMatch> Find(string text)
    {
        foreach (Match m in V4().Matches(text))
            yield return new(Kind, m.Index, m.Length, Id);
        foreach (Match m in V6().Matches(text))
        {
            var value = m.Value;
            var groups = value.Split(':').Count(g => g.Length > 0);
            // "d::" and "a::b" are code (C++'s std::, Rust's paths); an address has a digit and parts enough.
            var enough = groups >= 3 || (value.Contains("::", StringComparison.Ordinal) && groups >= 2 && value.Any(char.IsAsciiDigit));
            if (enough && IPAddress.TryParse(value, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6)
                yield return new(Kind, m.Index, m.Length, Id);
        }
    }
}

/// <summary>
/// The user's name in a home folder: <c>C:\Users\<b>name</b>\…</c>, <c>/home/<b>name</b></c>, <c>/Users/<b>name</b></c>.
/// Only the name is matched, so the rest of the path stays readable.
/// </summary>
public sealed partial class UserPathDetector : IPiiDetector
{
    public string Id => "user-path";
    public PiiKind Kind => PiiKind.UserPath;

    private static readonly HashSet<string> NotPeople = new(StringComparer.OrdinalIgnoreCase)
    {
        "Public", "Default", "Default User", "All Users", "Shared", "Guest", "root", "user", "username", "<name>", "%USERNAME%",
    };

    // A Windows profile name may hold spaces ("Jane Doe"); then a separator has to follow, or a sentence after the path
    // would be taken in. Without spaces, the name runs to the next character a name can't hold.
    [GeneratedRegex(@"(?i)\b[A-Z]:[\\/]+Users[\\/]+(?<name>[^\\/:*?""<>|\r\n\t]+?(?=[\\/])|[^\\/:*?""<>|\s,;'`)\]]+)")]
    private static partial Regex Windows();

    [GeneratedRegex(@"(?<![\w.~:])/(?:home|Users)/(?<name>[^/\s:*?""<>|,;'`)\]]+)")]
    private static partial Regex Unix();

    public IEnumerable<PiiMatch> Find(string text)
    {
        var found = new List<PiiMatch>();
        foreach (var regex in new[] { Windows(), Unix() })
        {
            foreach (Match m in regex.Matches(text))
            {
                var name = m.Groups["name"];
                if (name.Success && name.Length > 0 && !NotPeople.Contains(name.Value.Trim()))
                    found.Add(new(Kind, name.Index, name.Length, Id));
            }
        }
        return found.OrderBy(f => f.Start);
    }
}

/// <summary>
/// API keys and tokens with a known shape: AWS access key ids, GitHub tokens, OpenAI and Anthropic keys, Slack tokens,
/// Google API keys and JSON Web Tokens.
/// </summary>
public sealed partial class ApiKeyDetector : IPiiDetector
{
    public string Id => "api-key";
    public PiiKind Kind => PiiKind.Secret;

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_-])(?:" +
        @"(?:AKIA|ASIA|AGPA|AIDA|AROA|ANPA|ANVA|AIPA)[0-9A-Z]{16}" +          // AWS access key ids
        @"|gh[pousr]_[A-Za-z0-9]{36,255}" +                                    // GitHub classic and app tokens
        @"|github_pat_[A-Za-z0-9_]{22,255}" +                                  // GitHub fine-grained tokens
        @"|sk-(?:ant-[A-Za-z0-9]+-|proj-|svcacct-|admin-)?[A-Za-z0-9_-]{20,}" + // Anthropic and OpenAI keys
        @"|xox[abposr]-[A-Za-z0-9-]{10,}" +                                     // Slack tokens
        @"|AIza[0-9A-Za-z_-]{35}" +                                             // Google API keys
        @"|eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}" +    // JSON Web Tokens
        @")(?![A-Za-z0-9_-])")]
    private static partial Regex Pattern();

    public IEnumerable<PiiMatch> Find(string text)
    {
        foreach (Match m in Pattern().Matches(text))
            yield return new(Kind, m.Index, m.Length, Id);
    }
}

/// <summary>
/// Long strings that look random (a password, a key of a service the other detectors don't know): 24 or more letters,
/// digits and <c>+/_=-</c>, with letters and digits both, and about 4 bits of entropy per character or more. Words,
/// paths, URLs and hexadecimal hashes (a Git commit, a file checksum) are left alone.
/// </summary>
public sealed partial class HighEntropyDetector : IPiiDetector
{
    /// <summary>The fewest characters a token has to have.</summary>
    public const int MinLength = 24;

    /// <summary>Shannon entropy in bits per character a token needs.</summary>
    public const double MinBitsPerChar = 4.0;

    public string Id => "high-entropy";
    public PiiKind Kind => PiiKind.Secret;

    [GeneratedRegex(@"(?<![A-Za-z0-9+/_=-])[A-Za-z0-9+/_=-]{24,}(?![A-Za-z0-9+/_=-])")]
    private static partial Regex Token();

    public IEnumerable<PiiMatch> Find(string text)
    {
        foreach (Match m in Token().Matches(text))
        {
            var value = m.Value.TrimEnd('=');
            if (value.Length < MinLength || !value.Any(char.IsAsciiDigit) || !value.Any(char.IsAsciiLetter))
                continue;
            if (value.All(char.IsAsciiHexDigit))
                continue; // a hash, not a secret
            if (value.Count(c => c == '/') >= 2 && !value.Any(c => c is '+' or '='))
                continue; // a path
            if (!value.Any(char.IsAsciiLetterUpper) || !value.Any(char.IsAsciiLetterLower))
                continue; // snake_case_identifiers_2 and SHOUTING_CONSTANTS_3
            if (Entropy(value) >= MinBitsPerChar)
                yield return new(Kind, m.Index, m.Length, Id);
        }
    }

    /// <summary>Shannon entropy of <paramref name="s"/> in bits per character.</summary>
    public static double Entropy(string s)
    {
        if (s.Length == 0)
            return 0;
        var counts = new Dictionary<char, int>();
        foreach (var c in s)
            counts[c] = counts.GetValueOrDefault(c) + 1;
        double bits = 0;
        foreach (var n in counts.Values)
        {
            var p = (double)n / s.Length;
            bits -= p * Math.Log2(p);
        }
        return bits;
    }
}

/// <summary>Payment card numbers: 13–19 digits, optionally in groups, that pass the Luhn check.</summary>
public sealed partial class CardNumberDetector : IPiiDetector
{
    public string Id => "card";
    public PiiKind Kind => PiiKind.CardNumber;

    [GeneratedRegex(@"(?<![\w.-])\d(?:[ -]?\d){12,18}(?![\w]|[.-]\d)")]
    private static partial Regex Pattern();

    public IEnumerable<PiiMatch> Find(string text)
    {
        foreach (Match m in Pattern().Matches(text))
        {
            var digits = Chars.DigitsOf(m.Value);
            // Card numbers start 2–6 (Mastercard, Visa, Amex, Discover, RuPay, UnionPay …); all one digit is a test pattern.
            if (digits.Length is >= 13 and <= 19 && digits[0] is >= '2' and <= '6' && digits.Distinct().Count() > 1 && Luhn(digits))
                yield return new(Kind, m.Index, m.Length, Id);
        }
    }

    /// <summary>Whether <paramref name="digits"/> (only digits) pass the Luhn check.</summary>
    public static bool Luhn(string digits)
    {
        var sum = 0;
        var doubled = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (d is < 0 or > 9)
                return false;
            if (doubled && (d *= 2) > 9)
                d -= 9;
            sum += d;
            doubled = !doubled;
        }
        return digits.Length > 0 && sum % 10 == 0;
    }
}
