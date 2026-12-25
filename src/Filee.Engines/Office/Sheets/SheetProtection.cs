// The protection of sheets and workbooks, for spreadsheet → spreadsheet conversions: what is locked, what a protected
// sheet still allows, which cells aren't locked, and the check of the password that takes the protection away.
//
// Files don't hold the password but something it can be checked with, of three kinds:
//   XLS, XLSB, XLSX   a 16-bit verifier ([MS-XLS] 2.2.9, sheetProtection@password)
//   XLSB, XLSX        a salted hash worked over many times (algorithmName, hashValue, saltValue, spinCount)
//   ODS               a plain hash of the password's UTF-8 bytes (table:protection-key)
// None can be made from another without the password, so a check goes along where the output has the same kind. Elsewhere
// the sheet stays protected but anyone can take that away, and the notice says so. A password is never guessed.
//
// OpenDocument has no word for what a protected sheet allows besides changing unlocked cells, nor for locked windows.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Filee.Engines.Office.Sheets;

/// <summary>What a protected sheet still allows; the bits of BIFF8's EnhancedProtection.</summary>
[Flags]
internal enum SheetAllowed
{
    None = 0,
    Objects = 1 << 0,
    Scenarios = 1 << 1,
    FormatCells = 1 << 2,
    FormatColumns = 1 << 3,
    FormatRows = 1 << 4,
    InsertColumns = 1 << 5,
    InsertRows = 1 << 6,
    InsertHyperlinks = 1 << 7,
    DeleteColumns = 1 << 8,
    DeleteRows = 1 << 9,
    SelectLockedCells = 1 << 10,
    Sort = 1 << 11,
    AutoFilter = 1 << 12,
    PivotTables = 1 << 13,
    SelectUnlockedCells = 1 << 14,

    /// <summary>What a protected sheet allows when a file says nothing about it.</summary>
    Selecting = SelectLockedCells | SelectUnlockedCells,
}

internal enum PasswordCheckKind
{
    /// <summary>16 bits, high byte first.</summary>
    Verifier,

    /// <summary>A salted hash worked over <see cref="PasswordCheck.Spins"/> times.</summary>
    Salted,

    /// <summary>OpenDocument's hash of the password alone; the algorithm is its IRI.</summary>
    Plain,
}

/// <summary>What a file checks a password with. It isn't the password, and doesn't tell it.</summary>
internal sealed record PasswordCheck(PasswordCheckKind Kind, byte[] Hash)
{
    /// <summary>The longest hash or salt taken over, in bytes (SHA-512 gives 64).</summary>
    public const int MaxBytes = 256;

    /// <summary>[MS-XLSB]: the most times a hash is worked over.</summary>
    public const int MaxSpins = 10_000_000;

    public string Algorithm { get; init; } = "";
    public byte[] Salt { get; init; } = [];
    public int Spins { get; init; }

    public ushort Verifier => Kind == PasswordCheckKind.Verifier ? BinaryPrimitives.ReadUInt16BigEndian(Hash) : (ushort)0;

    /// <summary>Null for 0, which stands for no password.</summary>
    public static PasswordCheck? OfVerifier(ushort verifier) => verifier == 0 ? null : new PasswordCheck(PasswordCheckKind.Verifier, [(byte)(verifier >> 8), (byte)verifier]);

    /// <summary>A salted hash, or null for one that is damaged.</summary>
    public static PasswordCheck? OfSalted(string? algorithm, byte[]? hash, byte[]? salt, uint spins) =>
        hash is { Length: > 0 and <= MaxBytes } && salt is { Length: <= MaxBytes } && spins <= MaxSpins && algorithm is { Length: > 0 and <= 32 } && algorithm.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? new PasswordCheck(PasswordCheckKind.Salted, hash) { Algorithm = algorithm, Salt = salt, Spins = (int)spins } : null;
}

/// <summary>The protection of a sheet.</summary>
internal sealed record SheetProtection(SheetAllowed Allowed, PasswordCheck? Password)
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts protections under that keep everything but the password.</summary>
    public const string PasswordPart = "protection_password";

    /// <summary>What it counts details of protections under: what a sheet still allows, unlocked cells, ranges with passwords of their own, locked windows.</summary>
    public const string RulesPart = "protection_rules";

    /// <summary>Counts the password as left out if the output has no such check.</summary>
    public static PasswordCheck? Keep(Workbook book, PasswordCheck? password, params ReadOnlySpan<PasswordCheckKind> kinds)
    {
        if (password is null || kinds.Contains(password.Kind))
            return password;
        book.LeaveOut(PasswordPart);
        return null;
    }

    // ───────────────────────── SpreadsheetML ─────────────────────────

    /// <summary>The attributes of sheetProtection that lock something, and whether they do when the file doesn't say.</summary>
    private static readonly (string Name, SheetAllowed Of, bool Locks)[] Locks =
    [
        ("objects", SheetAllowed.Objects, false),
        ("scenarios", SheetAllowed.Scenarios, false),
        ("formatCells", SheetAllowed.FormatCells, true),
        ("formatColumns", SheetAllowed.FormatColumns, true),
        ("formatRows", SheetAllowed.FormatRows, true),
        ("insertColumns", SheetAllowed.InsertColumns, true),
        ("insertRows", SheetAllowed.InsertRows, true),
        ("insertHyperlinks", SheetAllowed.InsertHyperlinks, true),
        ("deleteColumns", SheetAllowed.DeleteColumns, true),
        ("deleteRows", SheetAllowed.DeleteRows, true),
        ("selectLockedCells", SheetAllowed.SelectLockedCells, false),
        ("sort", SheetAllowed.Sort, true),
        ("autoFilter", SheetAllowed.AutoFilter, true),
        ("pivotTables", SheetAllowed.PivotTables, true),
        ("selectUnlockedCells", SheetAllowed.SelectUnlockedCells, false),
    ];

    /// <summary>Null for an element that protects nothing.</summary>
    public static SheetProtection? OfXml(Workbook book, XElement? element)
    {
        if (!Is(element?.Attribute("sheet"), false))
            return null;
        var allowed = SheetAllowed.None;
        foreach (var (name, of, locks) in Locks)
        {
            if (!Is(element!.Attribute(name), locks))
                allowed |= of;
        }
        return new SheetProtection(allowed, PasswordOfXml(book, element!, "password", "algorithmName", "hashValue", "saltValue", "spinCount"));
    }

    private static bool Is(XAttribute? attribute, bool otherwise) => attribute is null ? otherwise : attribute.Value.Trim() is "1" or "true";

    /// <summary>The password check in an element's attributes; a damaged one counts as left out.</summary>
    public static PasswordCheck? PasswordOfXml(Workbook book, XElement element, string verifier, string algorithm, string hash, string salt, string spins)
    {
        if ((string?)element.Attribute(hash) is { Length: > 0 } strong)
        {
            var check = PasswordCheck.OfSalted((string?)element.Attribute(algorithm), Bytes(strong), Bytes((string?)element.Attribute(salt) ?? ""),
                element.Attribute(spins) is not { } times ? 0 : uint.TryParse(times.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : uint.MaxValue);
            if (check is null)
                book.LeaveOut(PasswordPart);
            return check;
        }
        if ((string?)element.Attribute(verifier) is not { Length: > 0 } text)
            return null;
        if (ushort.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            return PasswordCheck.OfVerifier(value);
        book.LeaveOut(PasswordPart);
        return null;
    }

    /// <summary>The bytes of a base64 text, or null for a damaged or an overlong one.</summary>
    internal static byte[]? Bytes(string text)
    {
        var bytes = new byte[PasswordCheck.MaxBytes];
        return text.Length <= PasswordCheck.MaxBytes * 2 && Convert.TryFromBase64String(text, bytes, out var length) ? bytes[..length] : null;
    }

    /// <summary>&lt;sheetProtection&gt;, or "" for a sheet that isn't protected.</summary>
    public static string Xml(Workbook book, Worksheet sheet)
    {
        if (sheet.Protection is not { } protection)
            return "";
        var sb = new StringBuilder("<sheetProtection").Append(PasswordXml(book, protection.Password, "password", "algorithmName", "hashValue", "saltValue", "spinCount")).Append(" sheet=\"1\"");
        foreach (var (name, of, locks) in Locks)
        {
            var locked = (protection.Allowed & of) == 0;
            if (locked != locks)
                sb.Append(CultureInfo.InvariantCulture, $" {name}=\"{(locked ? 1 : 0)}\"");
        }
        return sb.Append("/>").ToString();
    }

    public static string PasswordXml(Workbook book, PasswordCheck? password, string verifier, string algorithm, string hash, string salt, string spins) =>
        Keep(book, password, PasswordCheckKind.Verifier, PasswordCheckKind.Salted) switch
        {
            { Kind: PasswordCheckKind.Verifier } check => $" {verifier}=\"{check.Verifier:X4}\"",
            { } check => string.Create(CultureInfo.InvariantCulture, $" {algorithm}=\"{check.Algorithm}\" {hash}=\"{Convert.ToBase64String(check.Hash)}\" {salt}=\"{Convert.ToBase64String(check.Salt)}\" {spins}=\"{check.Spins}\""),
            null => "",
        };

    // ───────────────────────── OpenDocument ─────────────────────────

    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    /// <summary>The algorithm of a protection key whose element names none.</summary>
    private const string DefaultDigest = "http://www.w3.org/2000/09/xmldsig#sha1";

    /// <summary>The key of a protected table or document; a damaged one counts as left out.</summary>
    public static PasswordCheck? PasswordOfOds(Workbook book, XElement element)
    {
        if ((string?)element.Attribute(Table + "protection-key") is not { Length: > 0 } key)
            return null;
        var algorithm = (string?)element.Attribute(Table + "protection-key-digest-algorithm") ?? DefaultDigest;
        if (Bytes(key) is { Length: > 0 } hash && algorithm.Length is > 0 and <= 256)
            return new PasswordCheck(PasswordCheckKind.Plain, hash) { Algorithm = algorithm };
        book.LeaveOut(PasswordPart);
        return null;
    }

    /// <summary>The protection of a table, or null. Calc's own list of what the table allows isn't part of OpenDocument: it only tells that something is lost.</summary>
    public static SheetProtection? OfOds(Workbook book, XElement table)
    {
        if ((string?)table.Attribute(Table + "protected") != "true")
            return null;
        if (table.Elements().FirstOrDefault(e => e.Name.LocalName == "table-protection") is { } more
            && more.Attributes().Any(a => a.Value == (a.Name.LocalName.StartsWith("select-", StringComparison.Ordinal) ? "false" : "true")))
            book.LeaveOut(RulesPart);
        return new SheetProtection(SheetAllowed.Selecting | SheetAllowed.Objects | SheetAllowed.Scenarios, PasswordOfOds(book, table));
    }

    /// <summary>The attributes for a password's key.</summary>
    public static string OdsKey(Workbook book, PasswordCheck? password) => Keep(book, password, PasswordCheckKind.Plain) is { } check
        ? $" table:protection-key=\"{Convert.ToBase64String(check.Hash)}\" table:protection-key-digest-algorithm=\"{XlsxWriter.Escape(check.Algorithm)}\"" : "";

    /// <summary>The attributes of a protected table, or "". What it allows besides selecting cells, and that its drawings are locked, has no word there.</summary>
    public static string OdsTable(Workbook book, Worksheet sheet)
    {
        if (sheet.Protection is not { } protection)
            return "";
        const SheetAllowed Unsaid = SheetAllowed.Objects | SheetAllowed.Scenarios;
        if ((protection.Allowed & ~Unsaid) != SheetAllowed.Selecting || (protection.Allowed & SheetAllowed.Objects) == 0 && sheet.Drawings.Count > 0
            || sheet.UnlockedColumns.Any(c => c >= OdsWriter.SheetColumns)) // not written, so locked again
            book.LeaveOut(RulesPart);
        return " table:protected=\"true\"" + OdsKey(book, protection.Password);
    }
}

/// <summary>The protection of a workbook: its sheets can't be added, moved, renamed or shown, its windows can't be moved.</summary>
internal sealed record BookProtection(bool Structure, bool Windows, PasswordCheck? Password)
{
    /// <summary>Null for an element that protects nothing. Locks of a change history go with the history, which isn't read.</summary>
    public static BookProtection? OfXml(Workbook book, XElement? element)
    {
        if (element is null)
            return null;
        static bool On(XAttribute? attribute) => attribute?.Value.Trim() is "1" or "true";
        var (structure, windows) = (On(element.Attribute("lockStructure")), On(element.Attribute("lockWindows")));
        return !structure && !windows ? null
            : new BookProtection(structure, windows, SheetProtection.PasswordOfXml(book, element, "workbookPassword", "workbookAlgorithmName", "workbookHashValue", "workbookSaltValue", "workbookSpinCount"));
    }

    /// <summary>&lt;workbookProtection&gt;, or "".</summary>
    public static string Xml(Workbook book) => book.Protection is not { } protection ? ""
        : "<workbookProtection" + SheetProtection.PasswordXml(book, protection.Password, "workbookPassword", "workbookAlgorithmName", "workbookHashValue", "workbookSaltValue", "workbookSpinCount")
            + (protection.Structure ? " lockStructure=\"1\"" : "") + (protection.Windows ? " lockWindows=\"1\"" : "") + "/>";

    /// <summary>The attributes of office:spreadsheet, or "". Locked windows have no word there.</summary>
    public static string Ods(Workbook book)
    {
        if (book.Protection is not { } protection)
            return "";
        if (protection.Windows)
            book.LeaveOut(SheetProtection.RulesPart);
        return protection.Structure ? " table:structure-protected=\"true\"" + SheetProtection.OdsKey(book, protection.Password) : "";
    }
}
