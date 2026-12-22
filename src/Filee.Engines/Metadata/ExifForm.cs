// How the values of EXIF fields (Exif 3.0, TIFF 6.0) are written for people, and read back from that: "Rotate 90 CW",
// "1/120", "45 deg 30' 6.12\"". The Metadata tool's presets keep values in the form ExifTool prints, so these are the
// same words and numbers for the fields Filee knows. A field whose value has no way back is shown and can't be changed.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Filee.Engines.Metadata;

/// <summary>A value as an EXIF directory holds it, its bytes in the block's byte order.</summary>
internal readonly record struct ExifValue(ushort Type, uint Count, byte[] Data, bool Big)
{
    public const ushort Byte = 1, Ascii = 2, Short = 3, Long = 4, Rational = 5, Undefined = 7, SignedRational = 10;

    public static ExifValue Text(byte[] text) => new(Ascii, (uint)text.Length + 1, [.. text, 0], false);

    public static ExifValue Raw(ushort type, byte[] data) => new(type, (uint)data.Length, data, false);

    /// <summary>Whole numbers or rationals (two numbers each) of <paramref name="type"/>.</summary>
    public static ExifValue Numbers(ushort type, bool big, params ReadOnlySpan<long> numbers)
    {
        var size = type switch { Byte or Undefined => 1, Short => 2, _ => 4 };
        var data = new byte[numbers.Length * size];
        for (var i = 0; i < numbers.Length; i++)
        {
            var at = data.AsSpan(i * size, size);
            for (var j = 0; j < size; j++)
                at[big ? size - 1 - j : j] = (byte)(numbers[i] >> (8 * j));
        }
        return new ExifValue(type, (uint)(type is Rational or SignedRational ? numbers.Length / 2 : numbers.Length), data, big);
    }

    /// <summary>The whole numbers of the value; null for another type.</summary>
    public long[]? Whole()
    {
        var size = Type switch { 1 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 13 => 4, _ => 0 };
        if (size == 0)
            return null;
        var numbers = new long[Data.Length / size];
        for (var i = 0; i < numbers.Length; i++)
        {
            var at = Data.AsSpan(i * size, size);
            var number = size switch { 1 => at[0], 2 => U16(at), _ => U32(at) };
            numbers[i] = Type switch { 6 => (sbyte)number, 8 => (short)number, 9 => (int)number, _ => number };
        }
        return numbers;
    }

    /// <summary>The value's numbers, whole or not; null for another type. Of 0/0 not a number, of 1/0 infinity.</summary>
    public double[]? Real()
    {
        if (Type is not (Rational or SignedRational))
            return Whole()?.Select(n => (double)n).ToArray();
        var numbers = new double[Data.Length / 8];
        for (var i = 0; i < numbers.Length; i++)
        {
            double above = U32(Data.AsSpan(i * 8)), below = U32(Data.AsSpan(i * 8 + 4));
            if (Type == SignedRational)
                (above, below) = ((int)(uint)above, (int)(uint)below);
            numbers[i] = below == 0 ? above == 0 ? double.NaN : double.PositiveInfinity : above / below;
        }
        return numbers;
    }

    private ushort U16(ReadOnlySpan<byte> at) => Big ? BinaryPrimitives.ReadUInt16BigEndian(at) : BinaryPrimitives.ReadUInt16LittleEndian(at);

    private uint U32(ReadOnlySpan<byte> at) => Big ? BinaryPrimitives.ReadUInt32BigEndian(at) : BinaryPrimitives.ReadUInt32LittleEndian(at);
}

/// <summary>A value for people; <paramref name="Sure"/> is false for text in letters nobody can be sure of.</summary>
internal readonly record struct Printed(string Text, bool Sure = true);

/// <summary>One way a field is printed, and read back.</summary>
/// <param name="print">The value for people, or null when it isn't one the field can have.</param>
/// <param name="parse">
/// The value from that text, in the byte order asked for; null when the field can't take it. Without it the field can't
/// be changed.
/// </param>
internal sealed class ExifForm(Func<ExifValue, Printed?> print, Func<string, bool, ExifValue?>? parse = null)
{
    /// <summary>The most numbers printed: a field with more is a table.</summary>
    private const int MostNumbers = 64;

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    public bool CanParse => parse is not null;

    public Printed? Print(ExifValue value) => print(value);

    public ExifValue? Parse(string text, bool big) => parse?.Invoke(text, big);

    private static ExifForm Of(Func<ExifValue, string?> print, Func<string, bool, ExifValue?>? parse = null) =>
        new(v => print(v) is { } text ? new Printed(text) : null, parse);

    // ───────── Text ─────────

    /// <summary>Text up to its first nought.</summary>
    public static ExifForm Words { get; } = new(v => TextOf(v, trim: false), (text, _) => TextValue(text));

    /// <summary>Text some cameras fill up with blanks.</summary>
    public static ExifForm Trimmed { get; } = new(v => TextOf(v, trim: true), (text, _) => TextValue(text));

    /// <summary>The photographer's copyright and the editor's, each ended by a nought: a line each.</summary>
    public static ExifForm Copyright { get; } = new(v =>
    {
        if (v.Type is not (ExifValue.Ascii or 129 or ExifValue.Undefined))
            return null;
        var parts = v.Data.AsSpan();
        var first = parts.IndexOf((byte)0);
        if (first < 0 || !parts[(first + 1)..].ContainsAnyExcept((byte)0))
            return TextOf(v, trim: true);
        var editor = parts[(first + 1)..];
        var end = editor.IndexOf((byte)0);
        return Decoded([.. parts[..first].TrimEnd((byte)' '), (byte)'\n', .. end < 0 ? editor : editor[..end]]);
    }, (text, _) =>
    {
        var line = text.IndexOf('\n');
        if (line < 0)
            return TextValue(text);
        if (text.Contains('\0'))
            return null;
        // Nothing of the photographer's is one blank.
        var photographer = text[..line].TrimEnd('\r');
        return ExifValue.Text([.. Encoding.UTF8.GetBytes(photographer.Length == 0 ? " " : photographer), 0, .. Encoding.UTF8.GetBytes(text[(line + 1)..])]);
    });

    /// <summary>"2026:08:12 18:42:10".</summary>
    public static ExifForm Date { get; } = new(v => TextOf(v, trim: false),
        (text, _) => MetadataDates.DateTime(text) is { } date ? TextValue(date) : null);

    /// <summary>"2026:08:12".</summary>
    public static ExifForm Day { get; } = new(v => TextOf(v, trim: false), (text, _) => MetadataDates.Day(text) is { } day ? TextValue(day) : null);

    /// <summary>"+09:00".</summary>
    public static ExifForm Offset { get; } = new(v => TextOf(v, trim: false),
        (text, _) => MetadataDates.IsOffset(text) ? TextValue(text) : null);

    /// <summary>Text after eight letters that name its character set.</summary>
    public static ExifForm Comment { get; } = new(v =>
    {
        if (v.Data.Length < 8 || v.Type is not (ExifValue.Undefined or ExifValue.Ascii or ExifValue.Byte))
            return null;
        var text = v.Data.AsSpan(8);
        if (v.Data.AsSpan().StartsWith("UNICODE\0"u8))
            return new Printed((v.Big ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(text).TrimEnd('\0', ' '));
        // JIS and unknown sets: nobody can say.
        if (!v.Data.AsSpan().StartsWith("ASCII\0\0\0"u8) && v.Data.AsSpan(0, 8).ContainsAnyExcept((byte)0))
            return null;
        var end = text.IndexOf((byte)0);
        return Decoded((end < 0 ? text : text[..end]).TrimEnd((byte)' '));
    }, (text, big) =>
    {
        if (text.Contains('\0'))
            return null;
        byte[] data = text.All(char.IsAscii) ? [.. "ASCII\0\0\0"u8, .. Encoding.ASCII.GetBytes(text)]
            : [.. "UNICODE\0"u8, .. (big ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes(text)];
        return ExifValue.Raw(ExifValue.Undefined, data) with { Big = big };
    });

    /// <summary>Windows' title, comment, author, keywords and subject: UTF-16, whatever the block's byte order.</summary>
    public static ExifForm Windows { get; } = Of(v => v.Type is ExifValue.Byte or ExifValue.Undefined ? Encoding.Unicode.GetString(v.Data).TrimEnd('\0') : null,
        (text, _) => text.Contains('\0') ? null : ExifValue.Raw(ExifValue.Byte, [.. Encoding.Unicode.GetBytes(text), 0, 0]));

    /// <summary>Four digits: "0232".</summary>
    public static ExifForm Digits { get; } = Of(v => v.Data.Length == 4 && v.Data.All(b => char.IsAsciiLetterOrDigit((char)b)) ? Encoding.ASCII.GetString(v.Data) : null);

    private static Printed? TextOf(ExifValue value, bool trim)
    {
        if (value.Type is not (ExifValue.Ascii or 129 or ExifValue.Undefined))
            return null;
        var bytes = value.Data.AsSpan();
        var end = bytes.IndexOf((byte)0);
        if (end >= 0)
            bytes = bytes[..end];
        return Decoded(trim ? bytes.TrimEnd((byte)' ') : bytes);
    }

    /// <summary>UTF-8, as most programs write it; what isn't reads as Latin-1, and isn't sure.</summary>
    public static Printed Decoded(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return new Printed(Strict.GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            return new Printed(Encoding.Latin1.GetString(bytes), Sure: false);
        }
    }

    private static ExifValue? TextValue(string text) => text.Contains('\0') ? null : ExifValue.Text(Encoding.UTF8.GetBytes(text));

    // ───────── Numbers ─────────

    /// <summary>A number as programs print it: at most 10 digits that count, "inf" and "undef" for what is none.</summary>
    public static string Number(double value) =>
        double.IsNaN(value) ? "undef" : double.IsInfinity(value) ? "inf"
        : double.Parse(value.ToString("G10", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture).ToString("G15", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);

    private static string? Join(ExifValue value, string separator = " ") =>
        value.Real() is { Length: > 0 and <= MostNumbers } numbers ? string.Join(separator, numbers.Select(Number)) : null;

    private static double? One(ExifValue value) => value.Real() is [var number, ..] ? number : null;

    /// <summary>Numbers of any type with blanks between them, to look at only.</summary>
    public static ExifForm Listed { get; } = Of(v => Join(v));

    /// <summary>Whole numbers.</summary>
    public static ExifForm Whole(ushort type, int most = 1, string separator = " ") => Of(v => v.Type is ExifValue.Rational or ExifValue.SignedRational ? null : Join(v, separator),
        (text, big) =>
        {
            var parts = text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            var limit = type switch { ExifValue.Byte => byte.MaxValue, ExifValue.Short => ushort.MaxValue, _ => uint.MaxValue };
            var numbers = parts.Select(p => uint.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= limit ? n : -1L).ToArray();
            return numbers.Length < 1 || numbers.Length > most || numbers.Contains(-1) ? null : ExifValue.Numbers(type, big, numbers);
        });

    /// <summary>A number of two others, with what is written after it (" m").</summary>
    public static ExifForm Ratio(bool signed = false, string unit = "", string? format = null) => Of(
        v => One(v) is not { } number ? null : !double.IsFinite(number) ? Number(number)
            : (format is null ? Number(number) : Fixed(number, format)) + unit,
        (text, big) => RatioValue(Without(text, unit), signed, big));

    /// <summary>The seconds of an exposure: "1/120", "2.5".</summary>
    public static ExifForm Exposure { get; } = Of(v => One(v) is { } seconds ? Seconds(seconds) : null, (text, big) => RatioValue(text, false, big));

    /// <summary>The same kept as the power of a half (APEX).</summary>
    public static ExifForm Shutter { get; } = Of(v => One(v) is { } apex && double.IsFinite(apex) ? Math.Abs(apex) < 100 ? Seconds(Math.Pow(2, -apex)) : "0" : null,
        (text, big) => RealOf(text) is > 0 and var seconds ? Approximated(-Math.Log2(seconds), true, big) : null);

    /// <summary>The f-number kept as the power of the square root of two (APEX).</summary>
    public static ExifForm Aperture { get; } = Of(v => One(v) is { } apex && double.IsFinite(apex) ? Fixed(Math.Pow(2, apex / 2), "F1") : null,
        (text, big) => RealOf(text) is >= 1 and var number ? Approximated(2 * Math.Log2(number), false, big) : null);

    /// <summary>"2.8", or "0.95" below 1.</summary>
    public static ExifForm FNumber { get; } = Of(v => One(v) is not { } number ? null : double.IsFinite(number) ? Fixed(number, number is > 0 and < 1 ? "F2" : "F1") : Number(number),
        (text, big) => RatioValue(text, false, big));

    /// <summary>"+1/3", "-0.7", "0".</summary>
    public static ExifForm Bias { get; } = Of(v =>
    {
        if (One(v) is not { } value || !double.IsFinite(value))
            return null;
        if (value == 0)
            return "0";
        foreach (var part in new[] { 1, 2, 3 })
        {
            // A camera's third is 0.33 or 33/100: near enough to be one.
            var whole = Math.Round(value * part);
            if (whole != 0 && Math.Abs(value * part - whole) <= 0.001 * Math.Abs(whole))
                return whole.ToString("+0;-0", CultureInfo.InvariantCulture) + (part == 1 ? "" : string.Create(CultureInfo.InvariantCulture, $"/{part}"));
        }
        return (value > 0 ? "+" : "") + double.Parse(value.ToString("G3", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
    }, (text, big) => RatioValue(text.StartsWith('+') ? text[1..] : text, true, big));

    /// <summary>A lens: "24-70mm f/2.8", its shortest and longest focal length and the f-number at each.</summary>
    public static ExifForm Lens { get; } = Of(v =>
    {
        if (v.Real() is not { Length: 4 } four)
            return null;
        string Shown(double number) => double.IsFinite(number) ? Number(number) : "?";
        var (shortest, longest, wide, tele) = (Shown(four[0]), Shown(four[1]), Shown(four[2]), Shown(four[3]));
        return shortest + (longest == shortest ? "" : "-" + longest) + "mm f/" + wide + (tele == wide ? "" : "-" + tele);
    });

    private static string Fixed(double number, string format) => Math.Round(number, format[1] - '0', MidpointRounding.ToEven).ToString(format, CultureInfo.InvariantCulture);

    private static string? Seconds(double seconds) =>
        !double.IsFinite(seconds) ? Number(seconds)
        : seconds is > 0 and < 0.25001 && 1 / seconds < long.MaxValue ? string.Create(CultureInfo.InvariantCulture, $"1/{(long)(0.5 + 1 / seconds)}")
        : Fixed(seconds, "F1") is var text && text.EndsWith(".0", StringComparison.Ordinal) ? text[..^2] : text;

    private static string Without(string text, string unit) =>
        unit.Length > 0 && text.EndsWith(unit.Trim(), StringComparison.Ordinal) ? text[..^unit.Trim().Length].TrimEnd() : text;

    private static double? RealOf(string text) => Fraction(text) is { } two ? (double)two.Above / two.Below : null;

    private static ExifValue? RatioValue(string text, bool signed, bool big)
    {
        if (Fraction(text) is not { } two || two.Above < 0 && !signed)
            return null;
        var most = signed ? int.MaxValue : uint.MaxValue;
        return Int128.Abs(two.Above) <= most && two.Below <= most ? ExifValue.Numbers(signed ? ExifValue.SignedRational : ExifValue.Rational, big, (long)two.Above, (long)two.Below)
            : Approximated((double)two.Above / two.Below, signed, big);
    }

    private static ExifValue? Approximated(double value, bool signed, bool big)
    {
        const long below = 1_000_000;
        var above = Math.Round(value * below);
        if (!signed && above < 0 || Math.Abs(above) > (signed ? int.MaxValue : uint.MaxValue))
            return null;
        return ExifValue.Numbers(signed ? ExifValue.SignedRational : ExifValue.Rational, big, (long)above, below);
    }

    /// <summary>"1/120" or "2.8" as two whole numbers, or null.</summary>
    internal static (Int128 Above, long Below)? Fraction(string text)
    {
        text = text.Trim();
        var slash = text.IndexOf('/');
        if (slash > 0)
        {
            return long.TryParse(text.AsSpan(0, slash), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var above)
                && long.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var under) && under > 0 ? (above, under) : null;
        }
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (text.Length > 24 || !decimal.TryParse(text, style, CultureInfo.InvariantCulture, out var number) || Math.Abs(number) > uint.MaxValue)
            return null;
        long below = 1;
        while (number != decimal.Truncate(number) && below < 1_000_000_000)
        {
            number *= 10;
            below *= 10;
        }
        var whole = (long)Math.Round(number);
        for (var (a, b) = (Math.Abs(whole), below); ;)
        {
            if (b == 0)
                return (whole / a, below / a);
            (a, b) = (b, a % b);
        }
    }

    // ───────── One of several ─────────

    /// <summary>A number that stands for a word.</summary>
    public static ExifForm Choice(ushort type, params (int Number, string Word)[] words)
    {
        var names = words.ToDictionary(w => w.Number, w => w.Word);
        return Of(v => v.Whole() is [var number, ..] ? names.TryGetValue((int)Math.Min(number, int.MaxValue), out var word) ? word : string.Create(CultureInfo.InvariantCulture, $"Unknown ({number})") : null,
            (text, big) => words.FirstOrDefault(w => w.Word.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)) is { Word: not null } word
                ? ExifValue.Numbers(type, big, word.Number) : null);
    }

    /// <summary>Words for the numbers from 0 up.</summary>
    public static ExifForm Choice(params string[] words) => Choice(ExifValue.Short, [.. words.Select((word, i) => (i, word))]);

    /// <summary>A letter that stands for a word: "N" is North.</summary>
    public static ExifForm Letter(params (char Letter, string Word)[] words) => new(v =>
    {
        if (TextOf(v, trim: true) is not { } text)
            return null;
        return words.FirstOrDefault(w => text.Text == w.Letter.ToString()) is { Word: not null } word ? new Printed(word.Word) : new Printed($"Unknown ({text.Text})", text.Sure);
    }, (text, _) => words.FirstOrDefault(w => w.Word.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase) || w.Letter.ToString() == text.Trim()) is { Word: not null } word
        ? TextValue(word.Letter.ToString()) : null);

    // ───────── The place ─────────

    /// <summary>"45 deg 30' 6.12\"", of degrees, minutes and seconds.</summary>
    public static ExifForm Degrees { get; } = Of(v =>
    {
        if (v.Type != ExifValue.Rational || v.Real() is not { Length: 3 } parts || !double.IsFinite(parts[0]))
            return null;
        // Some cameras leave the seconds, or both, as 0/0.
        var degrees = parts[0] + (double.IsFinite(parts[1]) ? parts[1] / 60 : 0) + (double.IsFinite(parts[2]) ? parts[2] / 3600 : 0);
        return DegreesText(degrees);
    }, (text, big) =>
    {
        if (DegreesOf(text) is not { } degrees || degrees > 180)
            return null;
        var whole = decimal.Truncate(degrees);
        var minutes = (degrees - whole) * 60;
        var seconds = Math.Round((minutes - decimal.Truncate(minutes)) * 60, 6);
        minutes = decimal.Truncate(minutes);
        if (seconds >= 60)
            (minutes, seconds) = (minutes + 1, 0);
        if (minutes >= 60)
            (whole, minutes) = (whole + 1, 0);
        return Fraction(seconds.ToString(CultureInfo.InvariantCulture)) is { } last
            ? ExifValue.Numbers(ExifValue.Rational, big, (long)whole, 1, (long)minutes, 1, (long)last.Above, last.Below) : null;
    });

    internal static string DegreesText(double degrees)
    {
        // In hundredths of a second, so none of the three prints as 60.
        var all = (long)Math.Round(Math.Min(degrees, 1_000_000) * 360_000);
        return string.Create(CultureInfo.InvariantCulture, $"{all / 360_000} deg {all / 6000 % 60}' {all % 6000 / 100.0:F2}\"");
    }

    /// <summary>"45.5017", "45 30 6.12" or "45 deg 30' 6.12\"" in degrees, not below 0; null for anything else.</summary>
    internal static decimal? DegreesOf(string text)
    {
        var parts = text.Replace("deg", " ", StringComparison.Ordinal).Split([' ', '°', '\'', '"'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 3)
            return null;
        decimal degrees = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 20 || !decimal.TryParse(parts[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) || number >= (i == 0 ? 361 : 60))
                return null;
            degrees += number / (i == 0 ? 1 : i == 1 ? 60 : 3600);
        }
        // What three rounded parts give back is meant whole.
        return Math.Round(degrees, 12);
    }

    /// <summary>"18:42:10", of hours, minutes and seconds.</summary>
    public static ExifForm Clock { get; } = Of(v =>
    {
        if (v.Type != ExifValue.Rational || v.Real() is not { Length: 3 } parts || parts.Any(p => !double.IsFinite(p) || p > 1_000_000))
            return null;
        var seconds = (decimal)Math.Round(parts[0] * 3600 + parts[1] * 60 + parts[2], 6);
        var whole = (long)seconds;
        var rest = (seconds - whole).ToString("0.######", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{whole / 3600:00}:{whole / 60 % 60:00}:{whole % 60:00}{(rest == "0" ? "" : rest[1..])}");
    }, (text, big) =>
    {
        var parts = text.Trim().Split(':');
        return parts.Length == 3 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) && hours < 24
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes < 60
            && !parts[2].Contains('/') && Fraction(parts[2]) is { } seconds && seconds.Above >= 0 && seconds.Above < 60 * (Int128)seconds.Below
            ? ExifValue.Numbers(ExifValue.Rational, big, hours, 1, minutes, 1, (long)seconds.Above, seconds.Below) : null;
    });

    /// <summary>"2.3.0.0".</summary>
    public static ExifForm Dotted { get; } = Of(v => v.Type is ExifValue.Byte or ExifValue.Undefined && v.Data.Length == 4 ? string.Join('.', v.Data) : null,
        (text, _) => text.Split('.').Select(p => byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var part) ? part : -1).ToList() is { Count: 4 } parts
            && !parts.Contains(-1) ? ExifValue.Raw(ExifValue.Byte, [.. parts.Select(p => (byte)p)]) : null);

    // ───────── How the picture is kept ─────────

    /// <summary>"Y, Cb, Cr, -".</summary>
    public static ExifForm Components { get; } = Of(v => v.Data.Length == 4 && v.Data.All(b => b < 7)
        ? string.Join(", ", v.Data.Select(b => new[] { "-", "Y", "Cb", "Cr", "R", "G", "B" }[b])) : null);

    /// <summary>"YCbCr4:2:0 (2 2)".</summary>
    public static ExifForm Subsampling { get; } = Of(v => v.Whole() is [var across, var down] ? SubsamplingText((int)Math.Min(across, 99), (int)Math.Min(down, 99)) : null);

    internal static string? SubsamplingText(int across, int down) => (across, down) switch
    {
        (1, 1) => "YCbCr4:4:4 (1 1)",
        (2, 1) => "YCbCr4:2:2 (2 1)",
        (2, 2) => "YCbCr4:2:0 (2 2)",
        (4, 1) => "YCbCr4:1:1 (4 1)",
        (4, 2) => "YCbCr4:1:0 (4 2)",
        (1, 2) => "YCbCr4:4:0 (1 2)",
        _ => null,
    };

    /// <summary>The colours of a sensor's filter: "[Red,Green][Green,Blue]".</summary>
    public static ExifForm Filter { get; } = Of(v =>
    {
        string[] colours = ["Red", "Green", "Blue", "Cyan", "Magenta", "Yellow", "White"];
        if (v.Data.Length is < 5 or > 68)
            return null;
        // The two sizes in the block's byte order, or in the other: cameras differ.
        int across = v.Data[0] << 8 | v.Data[1], down = v.Data[2] << 8 | v.Data[3];
        if (across * down != v.Data.Length - 4)
            (across, down) = (v.Data[1] << 8 | v.Data[0], v.Data[3] << 8 | v.Data[2]);
        if (across * down != v.Data.Length - 4 || v.Data.Skip(4).Any(c => c >= colours.Length))
            return null;
        return string.Concat(v.Data.Skip(4).Chunk(down).Select(line => $"[{string.Join(',', line.Select(c => colours[c]))}]"));
    });
}

/// <summary>Dates and times in the forms metadata keeps them.</summary>
internal static class MetadataDates
{
    /// <summary>"2026:08:12 18:42:10" of a date and a time in that form or ISO's, or null.</summary>
    public static string? DateTime(string text)
    {
        string[] forms = ["yyyy:MM:dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "yyyy/MM/dd HH:mm:ss", "yyyy:MM:dd HH:mm", "yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm"];
        return System.DateTime.TryParseExact(text.Trim(), forms, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy':'MM':'dd HH':'mm':'ss", CultureInfo.InvariantCulture) : null;
    }

    /// <summary>"2026:08:12", or null.</summary>
    public static string? Day(string text) =>
        System.DateTime.TryParseExact(text.Trim(), ["yyyy:MM:dd", "yyyy-MM-dd", "yyyy/MM/dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy':'MM':'dd", CultureInfo.InvariantCulture) : null;

    public static bool IsOffset(string text) =>
        text is [('+' or '-'), var a, var b, ':', var c, var d] && new[] { a, b, c, d }.All(char.IsAsciiDigit) && (a - '0') * 10 + b - '0' <= 14 && c < '6';

    /// <summary>
    /// "2026:08:12 18:42:10+09:00" of XMP's "2026-08-12T18:42:10+09:00": its parts are the same, as many as there are.
    /// The text itself when it is no such date.
    /// </summary>
    public static string FromIso(string text)
    {
        var day = text.Split('T', 2)[0];
        if (day.Length is not (4 or 7 or 10) || !day.Select((c, i) => i is 4 or 7 ? c == '-' : char.IsAsciiDigit(c)).All(right => right))
            return text;
        return day.Replace('-', ':') + (text.Length > day.Length ? " " + text[(day.Length + 1)..] : "");
    }

    /// <summary>The way back, or null when it isn't one: every part must be one a date or a time can have.</summary>
    public static string? ToIso(string text)
    {
        text = text.Trim();
        var parts = text.Split([' ', 'T'], 2);
        var day = parts[0].Replace(':', '-').Replace('/', '-');
        if (!System.DateTime.TryParseExact(day, ["yyyy", "yyyy-MM", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return null;
        if (parts.Length == 1)
            return day;
        var time = parts[1];
        var zone = time.IndexOfAny(['Z', '+', '-']);
        var clock = zone < 0 ? time : time[..zone];
        if (day.Length != 10 || zone >= 0 && time[zone..] != "Z" && !IsOffset(time[zone..]))
            return null;
        var fraction = clock.IndexOf('.');
        var whole = fraction < 0 ? clock : clock[..fraction];
        if (!System.DateTime.TryParseExact(whole, fraction < 0 ? ["HH:mm", "HH:mm:ss"] : ["HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || fraction >= 0 && (fraction == clock.Length - 1 || clock.Length - fraction > 10 || !clock[(fraction + 1)..].All(char.IsAsciiDigit)))
            return null;
        return $"{day}T{time}";
    }
}
