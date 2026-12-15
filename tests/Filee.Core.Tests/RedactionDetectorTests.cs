// "Clean": each detector finds what it is for and leaves alone what only looks like it. Tokens are put together from
// pieces so that no secret scanner mistakes this file for a leak.

using Filee.Core.Redaction;

namespace Filee.Core.Tests;

public class RedactionDetectorTests
{
    private static List<string> Found(IPiiDetector detector, string text) =>
        [.. detector.Find(text).Select(m => text.Substring(m.Start, m.Length))];

    // ───────────────────────── E-mail ─────────────────────────

    [Theory]
    [InlineData("mail me at jane.doe@example.com today", "jane.doe@example.com")]
    [InlineData("<a.b+tag@sub.mail.co.in>", "a.b+tag@sub.mail.co.in")]
    [InlineData("user_1@x-y.org.", "user_1@x-y.org")]
    public void Email_finds_addresses(string text, string expected) =>
        Assert.Equal([expected], Found(new EmailDetector(), text));

    [Theory]
    [InlineData("no address here")]
    [InlineData("@handle on social media")]
    [InlineData("a..b@example.com")]
    [InlineData("name@localhost")]
    [InlineData("git@github")]
    public void Email_ignores_what_isnt_an_address(string text) => Assert.Empty(Found(new EmailDetector(), text));

    // ───────────────────────── Phone ─────────────────────────

    [Theory]
    [InlineData("Call +91 98765 43210 now", "+91 98765 43210")]
    [InlineData("+919876543210", "+919876543210")]
    [InlineData("mobile: 9876543210", "9876543210")]
    [InlineData("098765-43210", "098765-43210")]
    [InlineData("+91-987-654-3210", "+91-987-654-3210")]
    [InlineData("US office (415) 555-0132", "(415) 555-0132")]
    [InlineData("415-555-0132", "415-555-0132")]
    [InlineData("London +44 20 7946 0958", "+44 20 7946 0958")]
    [InlineData("+1 (415) 555-0132", "+1 (415) 555-0132")]
    [InlineData("+49 30 901820", "+49 30 901820")]
    [InlineData("Korea 010-1234-5678", "010-1234-5678")]
    [InlineData("Japan 090-1234-5678", "090-1234-5678")]
    [InlineData("UK 020 7946 0958", "020 7946 0958")]
    [InlineData("call 415 555 0132", "415 555 0132")]
    [InlineData("4155550132", "4155550132")]
    [InlineData("01012345678", "01012345678")]
    [InlineData("France 06 12 34 56 78", "06 12 34 56 78")]
    [InlineData("Sydney (02) 9374 4000", "(02) 9374 4000")]
    [InlineData("415.555.0132", "415.555.0132")]
    [InlineData("Paris 06.12.34.56.78.", "06.12.34.56.78")]
    [InlineData("Handy 0171 1234567", "0171 1234567")]
    [InlineData("0151/23456789", "0151/23456789")]
    public void Phone_finds_numbers(string text, string expected) =>
        Assert.Equal([expected], Found(new PhoneDetector(), text));

    [Theory]
    [InlineData("on 2024-01-15 at 10:30")]
    [InlineData("version 1.2.3.4")]
    [InlineData("order #12345")]
    [InlineData("1234567890")]           // 10 digits that don't start like an Indian mobile
    [InlineData("12/05/2024")]
    [InlineData("4111111111111111")]     // a card number is not a phone number
    [InlineData("192.168.1.100")]
    [InlineData("98765432101234")]       // too long a run of digits
    [InlineData("10.0.19041.1")]         // a version
    [InlineData("192.168.10.42")]
    [InlineData("Server 192.168.10 42 is down")] // an address that lost its last dot in text recognition
    [InlineData("file 4711 1234567")]    // no area code's 0 in front
    [InlineData("3782 822463 10005")]    // an Amex number in its own groups
    [InlineData("12:30:45")]
    public void Phone_ignores_dates_versions_and_ids(string text) => Assert.Empty(Found(new PhoneDetector(), text));

    // ───────────────────────── IP ─────────────────────────

    [Theory]
    [InlineData("ssh root@192.168.1.10", "192.168.1.10")]
    [InlineData("host 8.8.8.8:53", "8.8.8.8")]
    [InlineData("from 2001:db8:85a3::8a2e:370:7334 to", "2001:db8:85a3::8a2e:370:7334")]
    [InlineData("link-local fe80::1%eth0", "fe80::1%eth0")]
    [InlineData("::ffff:10.0.0.1", "10.0.0.1")]
    [InlineData("Server 192.168.10 42 is down", "192.168.10 42")]  // the last dot lost by Windows' Korean recognizer
    [InlineData("10.0. 0.5", "10.0. 0.5")]
    public void Ip_finds_addresses(string text, string expected) =>
        Assert.Contains(expected, Found(new IpAddressDetector(), text));

    [Theory]
    [InlineData("version 1.2.3.4.5")]
    [InlineData("999.1.1.1")]
    [InlineData("at 12:30:45")]
    [InlineData("std::vector<int> v")]
    [InlineData("a::b::c")]
    [InlineData("v10.0.19041")]
    [InlineData("1.2.3 42")]
    [InlineData("10.5 20.3")]
    public void Ip_ignores_versions_times_and_code(string text) => Assert.Empty(Found(new IpAddressDetector(), text));

    // ───────────────────────── User paths ─────────────────────────

    [Theory]
    [InlineData(@"C:\Users\alice\Documents\cv.pdf", "alice")]
    [InlineData(@"opened c:\users\Bob.Smith\AppData", "Bob.Smith")]
    [InlineData(@"C:\Users\Jane Doe\Downloads\x.png", "Jane Doe")]
    [InlineData(@"C:/Users/carol/source", "carol")]
    [InlineData(@"C:\Users\dave", "dave")]
    [InlineData("/home/erin/.ssh/id_rsa", "erin")]
    [InlineData("cd /Users/frank/Projects", "frank")]
    public void User_path_finds_only_the_name(string text, string expected) =>
        Assert.Equal([expected], Found(new UserPathDetector(), text));

    [Theory]
    [InlineData(@"C:\Users\Public\Desktop")]
    [InlineData(@"C:\Users\Default\NTUSER.DAT")]
    [InlineData("/Users/Shared/file")]
    [InlineData(@"C:\Program Files\Filee")]
    [InlineData("/usr/home/bin")]
    [InlineData("https://example.com/home/page")]
    public void User_path_ignores_shared_folders_and_other_paths(string text) =>
        Assert.Empty(Found(new UserPathDetector(), text));

    [Fact]
    public void A_name_with_a_space_needs_a_separator_after_it() =>
        Assert.Equal(["jane"], Found(new UserPathDetector(), @"see C:\Users\jane and more"));

    // ───────────────────────── API keys ─────────────────────────

    private static string Rep(string chunk, int length) => string.Concat(Enumerable.Repeat(chunk, length / chunk.Length + 1))[..length];

    public static TheoryData<string> Keys() => new()
    {
        "AKIA" + "IOSFODNN7" + "EXAMPLE",
        "ASIA" + Rep("Q7Z3", 16),
        "gh" + "p_" + Rep("aB3dE5fG7h", 36),
        "gh" + "s_" + Rep("Zx9Yw8Vu7T", 36),
        "github" + "_pat_" + Rep("11ABCDEFG0_", 60),
        "sk" + "-proj-" + Rep("Ab3_De6-Gh9", 48),
        "sk" + "-ant-api03-" + Rep("Xy7Zw5Vu3T", 80),
        "sk" + "-" + Rep("Ab12Cd34Ef56", 48),
        "xo" + "xb-" + "1234567890-1234567890123-" + Rep("AbCdEf", 24),
        "AI" + "za" + Rep("SyA1b2C3d4E5f6", 35),
        "ey" + "JhbGciOiJIUzI1NiJ9" + ".ey" + "JzdWIiOiIxMjM0NTY3ODkwIn0" + ".dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U",
    };

    [Theory]
    [MemberData(nameof(Keys))]
    public void Api_keys_are_found_whole(string key) =>
        Assert.Equal([key], Found(new ApiKeyDetector(), $"token = \"{key}\";"));

    [Theory]
    [InlineData("task-list-item")]
    [InlineData("AKIA1234")]                // too short
    [InlineData("ghp_short")]
    [InlineData("sk-learn is a library")]
    [InlineData("eyJ.alone")]
    [InlineData("xoxo-love")]
    public void Api_key_ignores_lookalikes(string text) => Assert.Empty(Found(new ApiKeyDetector(), text));

    // ───────────────────────── High entropy ─────────────────────────

    [Theory]
    [InlineData("password: Zq8Lr2Vx9Pw4Tn7Kb3Hd6Fs1Jm5")]
    [InlineData("secret=aB9+xK2/pL7mQ4zR8tW1vN6yE3uC0s=")]
    public void High_entropy_finds_random_strings(string text) => Assert.Single(Found(new HighEntropyDetector(), text));

    [Theory]
    [InlineData("a1b2c3d4e5f60718293a4b5c6d7e8f9012345678")]  // a Git commit
    [InlineData("d41d8cd98f00b204e9800998ecf8427e")]            // an MD5
    [InlineData("SupercalifragilisticExpialidocious")]          // a word
    [InlineData("this_is_a_long_snake_case_identifier_2")]
    [InlineData("MAX_CONNECTION_POOL_SIZE_DEFAULT_10")]
    [InlineData("/var/lib/docker/overlay2/abc123/merged")]
    [InlineData("AaAaAaAaAaAaAaAaAaAaAaAa1")]                  // long, but not random
    public void High_entropy_ignores_hashes_words_and_identifiers(string text) =>
        Assert.Empty(Found(new HighEntropyDetector(), text));

    // ───────────────────────── Card numbers ─────────────────────────

    [Theory]
    [InlineData("card 4111 1111 1111 1111 exp", "4111 1111 1111 1111")]
    [InlineData("5555-5555-5555-4444", "5555-5555-5555-4444")]
    [InlineData("378282246310005", "378282246310005")]   // Amex, 15 digits
    [InlineData("6011111111111117", "6011111111111117")] // Discover
    [InlineData("4242 4242 4242 4242 12/26", "4242 4242 4242 4242")]  // with its expiry
    [InlineData("4111 1111 1111 1111 123", "4111 1111 1111 1111")]   // with its security code
    [InlineData("card 5555-5555-5555-4444 exp", "5555-5555-5555-4444")]
    [InlineData("4111111111111111123", "4111111111111111")]           // unbroken, the code typed after it
    public void Card_finds_numbers_that_pass_luhn(string text, string expected) =>
        Assert.Equal([expected], Found(new CardNumberDetector(), text));

    [Theory]
    [InlineData("4111 1111 1111 1112")]  // fails Luhn
    [InlineData("0000000000000000")]
    [InlineData("1234567812345670")]     // passes Luhn but no card starts with 1
    [InlineData("4111 1111")]            // too short
    [InlineData("v4.111.111.111.111.111")]
    public void Card_ignores_numbers_that_arent_cards(string text) => Assert.Empty(Found(new CardNumberDetector(), text));

    [Theory]
    [InlineData("79927398713", true)]
    [InlineData("79927398710", false)]
    [InlineData("", false)]
    [InlineData("12a4", false)]
    public void Luhn_check(string digits, bool valid) => Assert.Equal(valid, CardNumberDetector.Luhn(digits));

    // ───────────────────────── All together ─────────────────────────

    [Fact]
    public void Detector_ids_are_unique_and_stable()
    {
        var ids = PiiDetectors.All.Select(d => d.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(["email", "phone", "ip", "user-path", "api-key", "high-entropy", "card"], ids);
    }

    [Fact]
    public void Turned_off_detectors_are_left_out()
    {
        var enabled = PiiDetectors.Enabled(["PHONE", "card"]);
        Assert.DoesNotContain(enabled, d => d.Id is "phone" or "card");
        Assert.Equal(PiiDetectors.All.Count - 2, enabled.Count);
    }

    [Fact]
    public void Overlapping_matches_become_one()
    {
        // The generic check and the API key detector both find the key: one range.
        var key = "gh" + "p_" + Rep("aB3dE5fG7h", 36);
        var matches = PiiDetectors.FindAll($"x {key} y", PiiDetectors.All);
        var only = Assert.Single(matches);
        Assert.Equal(2, only.Start);
        Assert.Equal(key.Length, only.Length);
    }

    [Fact]
    public void A_screenshot_line_with_many_kinds()
    {
        const string line = @"jane@corp.io 192.168.0.4 C:\Users\jane\notes.txt +91 98765 43210";
        var kinds = PiiDetectors.FindAll(line, PiiDetectors.All).Select(m => m.Kind).ToList();
        Assert.Equal([PiiKind.Email, PiiKind.IpAddress, PiiKind.UserPath, PiiKind.Phone], kinds);
    }
}
