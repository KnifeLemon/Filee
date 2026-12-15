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
/// written with a <c>+</c>, North American ones (<c>(415) 555-0132</c>, <c>415 555 0132</c>, <c>4155550132</c>) and the
/// usual domestic shapes elsewhere: groups of digits with spaces, dots or dashes between them (<c>010-1234-5678</c> in
/// Korea, <c>090-1234-5678</c> in Japan, <c>020 7946 0958</c> in the UK, <c>06.12.34.56.78</c> in France,
/// <c>0171 1234567</c> in Germany). Dates, times, IP addresses, versions, card
/// numbers and long runs of digits without separators (ids) are left to other detectors or alone.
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

    // (415) 555-0132, 415-555-0132, 415.555.0132, 415 555 0132
    [GeneratedRegex(@"(?<![\w.+-])(?:\(\d{3}\)\s?|\d{3}[ .-])\d{3}[ .-]\d{4}(?![\w.]|-\d)")]
    private static partial Regex NorthAmerican();

    // 2–5 groups of 2–5 digits, one space, dot or dash between them, the first maybe in brackets: most countries'
    // domestic numbers (010-1234-5678, 020 7946 0958, 06 12 34 56 78, (02) 9374 4000).
    [GeneratedRegex(@"(?<![\w.+-])(?:\(\d{2,5}\)\s?|\d{2,5}[ .-])\d{2,5}(?:[ .-]\d{2,5}){0,3}(?![\w]|[.-]\d)")]
    private static partial Regex Grouped();

    // An area code with its 0, then the rest in one piece, as in Germany: 0171 1234567, 0151/23456789.
    [GeneratedRegex(@"(?<![\w.+-])0\d{2,4}[ /-]\d{6,8}(?![\w]|[.-]\d)")]
    private static partial Regex AreaCodeAndNumber();

    // Without separators: 10 digits as North America writes them (area codes start 2–9), or 11 starting with 0 (a
    // mobile in Korea, Japan, the UK …). Anything longer is an id.
    [GeneratedRegex(@"(?<![\w.+-])(?:[2-9]\d{9}|0\d{10})(?![\w]|[.-]\d)")]
    private static partial Regex Bare();

    public IEnumerable<PiiMatch> Find(string text)
    {
        var found = new List<PiiMatch>();
        foreach (var regex in new[] { International(), Indian(), NorthAmerican(), Grouped(), AreaCodeAndNumber(), Bare() })
        {
            foreach (Match m in regex.Matches(text))
            {
                var digits = Chars.Digits(m.Value);
                if (digits is < 9 or > 15 || LooksLikeDate(m.Value) || LooksLikeAddressOrVersion(m.Value)
                    || IpAddressDetector.IsSplitAddress(m.Value) || LooksLikeCard(m.Value))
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

    /// <summary>
    /// Dots between four short groups: 192.168.10.42, 10.0.19041.1 (an address or a version, not a number to call).
    /// Three groups (415.555.0132) or five (06.12.34.56.78) with a phone number's digits are one.
    /// </summary>
    private static bool LooksLikeAddressOrVersion(string value)
    {
        var parts = value.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 5 && p.All(char.IsAsciiDigit));
    }

    /// <summary>13 or more digits that pass the Luhn check with a card's first digit: the card detector's.</summary>
    private static bool LooksLikeCard(string value) =>
        Chars.DigitsOf(value) is { Length: >= 13 } digits && digits[0] is >= '2' and <= '6' && CardNumberDetector.Luhn(digits);
}

/// <summary>IPv4 (each part 0–255) and IPv6 addresses.</summary>
public sealed partial class IpAddressDetector : IPiiDetector
{
    public string Id => "ip";
    public PiiKind Kind => PiiKind.IpAddress;

    [GeneratedRegex(@"(?<![\w.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\w]|\.\d)")]
    private static partial Regex V4();

    // Text recognition splits an address at a dot, and Windows' Korean recognizer drops the last dot ("192.168.10 42").
    // One space is taken beside a dot, or in place of the last one ("10.5 20.3" stays two numbers); from 10 up, so
    // "1.2.3 42" stays a version.
    [GeneratedRegex(@"(?<![\w.])(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]\d)(?:(?:\.| \.|\. )(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){2}(?:\.| \.?|\. )(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?![\w]|\.\d)")]
    private static partial Regex SplitV4();

    /// <summary>All of <paramref name="value"/> is an IPv4 address with one space in it, not a phone number.</summary>
    internal static bool IsSplitAddress(string value) =>
        value.Count(c => c == ' ') == 1 && SplitV4().Match(value) is { Success: true } m && m.Length == value.Length;

    [GeneratedRegex(@"(?<![\w:.])[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,7}(?:%[\w]+)?(?![\w:])")]
    private static partial Regex V6();

    public IEnumerable<PiiMatch> Find(string text)
    {
        foreach (Match m in V4().Matches(text))
            yield return new(Kind, m.Index, m.Length, Id);
        foreach (Match m in SplitV4().Matches(text))
        {
            if (IsSplitAddress(m.Value))
                yield return new(Kind, m.Index, m.Length, Id);
        }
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
        // AWS: the unique-id prefixes of AWS IAM's documentation ("IAM identifiers", unique identifiers): AKIA access
        // keys, ASIA temporary keys, and the user, group, role and policy ids that appear beside them.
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

/// <summary>
/// Payment card numbers: 13–19 digits, optionally in groups, that pass the Luhn check. Screenshots put a card number
/// next to its expiry or security code (<c>4242 4242 4242 4242 12/26</c>, <c>4111 1111 1111 1111 123</c>): every run of
/// whole groups is tried, and a run without separators from its start, so the number is found within the longer run.
/// </summary>
public sealed partial class CardNumberDetector : IPiiDetector
{
    public string Id => "card";
    public PiiKind Kind => PiiKind.CardNumber;

    // Digits with single spaces or dashes between them, as long as they go (the card is looked for inside).
    [GeneratedRegex(@"(?<![\w.-])\d+(?:[ -]\d+)*")]
    private static partial Regex Run();

    public IEnumerable<PiiMatch> Find(string text)
    {
        foreach (Match m in Run().Matches(text))
        {
            if (Chars.Digits(m.Value) < 13 || Best(m.Value) is not { } span)
                continue;
            yield return new(Kind, m.Index + span.Start, span.Length, Id);
        }
    }

    /// <summary>The longest card number in <paramref name="run"/> (digits and single separators), as a range of it.</summary>
    internal static (int Start, int Length)? Best(string run)
    {
        // The groups of digits and where each lies in the run.
        var groups = new List<(int Start, int Length)>();
        for (var i = 0; i < run.Length;)
        {
            if (!char.IsAsciiDigit(run[i]))
            {
                i++;
                continue;
            }
            var start = i;
            while (i < run.Length && char.IsAsciiDigit(run[i]))
                i++;
            groups.Add((start, i - start));
        }
        (int Start, int Length)? best = null;
        var bestDigits = 0;
        void Try(int start, int end, string digits)
        {
            if (digits.Length is >= 13 and <= 19 && digits.Length > bestDigits && IsCard(digits))
            {
                best = (start, end - start);
                bestDigits = digits.Length;
            }
        }
        if (groups.Count == 1)
        {
            // One unbroken run: the card is at its start (an id or code typed after it would follow).
            var (start, length) = groups[0];
            for (var n = Math.Min(19, length); n >= 13; n--)
                Try(start, start + n, run.Substring(start, n));
            // A longer unbroken run is a number of another kind: only one of exactly a card's length is taken.
            return length <= 19 ? best : null;
        }
        for (var first = 0; first < groups.Count; first++)
        {
            var digits = "";
            for (var last = first; last < groups.Count; last++)
            {
                digits += run.Substring(groups[last].Start, groups[last].Length);
                if (digits.Length > 19)
                    break;
                Try(groups[first].Start, groups[last].Start + groups[last].Length, digits);
            }
        }
        return best;
    }

    /// <summary>A card's first digit (2–6: Mastercard, Visa, Amex, Discover, RuPay, UnionPay …), not all one digit, Luhn.</summary>
    private static bool IsCard(string digits) =>
        digits[0] is >= '2' and <= '6' && digits.Distinct().Count() > 1 && Luhn(digits);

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
