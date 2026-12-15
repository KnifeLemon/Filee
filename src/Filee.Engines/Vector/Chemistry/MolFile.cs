// MDL MOL (CTfile V2000) reader for 2D chemical structures (#954).
//
// Reads the published V2000 connection table: 3-line header, counts line, atom block (x, y, z, element symbol,
// mass difference, charge code, optional valence), bond block (1-based atom indices, bond type 1–4, stereo
// 0/1/4/6) and properties block (M  CHG, M  ISO, M  RAD, M  END). Stops cleanly at M  END (so a single-record
// SDF layout with data items and $$$$ after M  END is accepted). V3000 files are refused with their own error
// key; non-MOL or damaged files are refused honestly; file size, line length, line count and atom/bond counts
// are bounded before allocation.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Chemistry;

/// <summary>Bond order from a V2000 bond block.</summary>
internal enum MolBondType
{
    Single = 1,
    Double = 2,
    Triple = 3,
    Aromatic = 4,
}

/// <summary>Bond stereochemistry code from a V2000 bond block.</summary>
internal enum MolBondStereo
{
    None = 0,
    Up = 1,
    CisTransEither = 3,
    Either = 4,
    Down = 6,
}

/// <summary>One atom in a MOL V2000 connection table.</summary>
internal readonly record struct MolAtom(
    double X,
    double Y,
    double Z,
    string Symbol,
    int Charge,
    int Isotope,
    int Radical,
    int ExplicitValence);

/// <summary>One bond in a MOL V2000 connection table (0-based atom indices).</summary>
internal readonly record struct MolBond(
    int Atom1,
    int Atom2,
    MolBondType Type,
    MolBondStereo Stereo);

/// <summary>A parsed MOL V2000 structure.</summary>
internal sealed class MolFile
{
    /// <summary>Maximum input file size (16 MB), checked before reading.</summary>
    public const long MaxFileBytes = 16 * 1024 * 1024;

    /// <summary>Maximum characters allowed on a single line.</summary>
    public const int MaxLineLength = 4096;

    /// <summary>Maximum total lines read from one file.</summary>
    public const int MaxLines = 100_000;

    /// <summary>Maximum atoms allowed in one structure.</summary>
    public const int MaxAtoms = 10_000;

    /// <summary>Maximum bonds allowed in one structure.</summary>
    public const int MaxBonds = 10_000;

    /// <summary>Maximum absolute atom coordinate allowed (CTfile F10.4 cannot exceed ±99999.9999).</summary>
    public const double MaxCoordinate = 1e5;

    /// <summary>Standard atomic mass numbers of common elements, used when an atom line gives a mass difference.</summary>
    private static readonly Dictionary<string, int> StandardMass = new(StringComparer.OrdinalIgnoreCase)
    {
        ["H"] = 1,
        ["He"] = 4,
        ["Li"] = 7,
        ["Be"] = 9,
        ["B"] = 11,
        ["C"] = 12,
        ["N"] = 14,
        ["O"] = 16,
        ["F"] = 19,
        ["Ne"] = 20,
        ["Na"] = 23,
        ["Mg"] = 24,
        ["Al"] = 27,
        ["Si"] = 28,
        ["P"] = 31,
        ["S"] = 32,
        ["Cl"] = 35,
        ["Ar"] = 40,
        ["K"] = 39,
        ["Ca"] = 40,
        ["Ti"] = 48,
        ["V"] = 51,
        ["Cr"] = 52,
        ["Mn"] = 55,
        ["Fe"] = 56,
        ["Co"] = 59,
        ["Ni"] = 58,
        ["Cu"] = 63,
        ["Zn"] = 64,
        ["Ga"] = 70,
        ["Ge"] = 73,
        ["As"] = 75,
        ["Se"] = 79,
        ["Br"] = 79,
        ["Kr"] = 84,
        ["Rb"] = 85,
        ["Sr"] = 88,
        ["Zr"] = 91,
        ["Mo"] = 96,
        ["Pd"] = 106,
        ["Ag"] = 107,
        ["Cd"] = 112,
        ["In"] = 115,
        ["Sn"] = 119,
        ["Sb"] = 121,
        ["Te"] = 128,
        ["I"] = 127,
        ["Xe"] = 131,
        ["Cs"] = 133,
        ["Ba"] = 137,
        ["Pt"] = 195,
        ["Au"] = 197,
        ["Hg"] = 201,
        ["Pb"] = 207,
        ["Bi"] = 209,
    };

    public MolFile(string title, IReadOnlyList<MolAtom> atoms, IReadOnlyList<MolBond> bonds)
    {
        Title = title;
        Atoms = atoms;
        Bonds = bonds;
    }

    public string Title { get; }

    public IReadOnlyList<MolAtom> Atoms { get; }

    public IReadOnlyList<MolBond> Bonds { get; }

    /// <summary>Reads a MOL V2000 file from disk, enforcing size and structure limits.</summary>
    public static MolFile Read(string path, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes)
            throw new ConversionRefusedException("error.mol_too_large", $"{info.Length / (1024 * 1024)} MB");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(stream, ct);
    }

    /// <summary>Reads a MOL V2000 structure from <paramref name="text"/>.</summary>
    public static MolFile Parse(string text, CancellationToken ct = default)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > MaxFileBytes)
            throw new ConversionRefusedException("error.mol_too_large", $"{bytes.Length / (1024 * 1024)} MB");

        using var stream = new MemoryStream(bytes, writable: false);
        return Read(stream, ct);
    }

    /// <summary>Reads a MOL V2000 structure from a stream with strict DoS caps.</summary>
    public static MolFile Read(Stream stream, CancellationToken ct = default)
    {
        if (stream.CanSeek && stream.Length > MaxFileBytes)
            throw new ConversionRefusedException("error.mol_too_large", $"{stream.Length / (1024 * 1024)} MB");

        var lines = ReadBoundedLines(stream, ct);
        if (lines.Count < 4)
            throw new ConversionRefusedException("error.mol_not_mol");

        var title = lines[0].Trim();
        var countsLine = lines[3];

        var (atomCount, bondCount, hasV2000Tag) = ParseCountsLine(countsLine);

        if (atomCount > MaxAtoms || bondCount > MaxBonds)
            throw new ConversionRefusedException("error.mol_too_large", $"{atomCount} / {bondCount}");
        if (atomCount == 0)
        {
            // Check whether V3000 begins immediately after a 0-atom counts line.
            if (lines.Count > 4 && lines[4].StartsWith("M  V30", StringComparison.OrdinalIgnoreCase))
                throw new ConversionRefusedException("error.mol_v3000_unsupported");
            throw new ConversionRefusedException("error.mol_empty");
        }

        var requiredLines = 4L + atomCount + bondCount;
        if (lines.Count < requiredLines)
            throw new ConversionRefusedException("error.mol_not_mol");

        var atoms = new MutableAtom[atomCount];
        for (var i = 0; i < atomCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            atoms[i] = ParseAtomLine(lines[4 + i]);
        }

        var bonds = new MolBond[bondCount];
        var bondStart = 4 + atomCount;
        for (var i = 0; i < bondCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            bonds[i] = ParseBondLine(lines[bondStart + i], atomCount);
        }

        var sawMEnd = false;
        var clearedChargeAndRadical = false;
        var hasMIso = false;

        for (var lineIndex = bondStart + bondCount; lineIndex < lines.Count; lineIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var line = lines[lineIndex];
            if (line.StartsWith("M  END", StringComparison.Ordinal))
            {
                sawMEnd = true;
                break;
            }
            if (line.StartsWith("$$$$", StringComparison.Ordinal))
                break;
            if (line.StartsWith("M  V30", StringComparison.OrdinalIgnoreCase))
                throw new ConversionRefusedException("error.mol_v3000_unsupported");

            if (line.StartsWith("M  CHG", StringComparison.Ordinal))
            {
                if (!clearedChargeAndRadical)
                {
                    clearedChargeAndRadical = true;
                    // CTfile spec: the first M  CHG or M  RAD line supersedes all atom-block charges and radicals.
                    for (var a = 0; a < atoms.Length; a++)
                    {
                        atoms[a].Charge = 0;
                        atoms[a].Radical = 0;
                    }
                }
                ApplyPropertyPairs(line, atoms, static (ref MutableAtom atom, int value) =>
                {
                    if (value is < -15 or > 15)
                        throw new ConversionRefusedException("error.mol_not_mol");
                    atom.Charge = value;
                });
            }
            else if (line.StartsWith("M  ISO", StringComparison.Ordinal))
            {
                if (!hasMIso)
                {
                    hasMIso = true;
                    // CTfile spec: M  ISO supersedes all mass difference fields in the atom block.
                    for (var a = 0; a < atoms.Length; a++)
                        atoms[a].Isotope = 0;
                }
                ApplyPropertyPairs(line, atoms, static (ref MutableAtom atom, int value) =>
                {
                    if (value is < 0 or > 999)
                        throw new ConversionRefusedException("error.mol_not_mol");
                    atom.Isotope = value;
                });
            }
            else if (line.StartsWith("M  RAD", StringComparison.Ordinal))
            {
                if (!clearedChargeAndRadical)
                {
                    clearedChargeAndRadical = true;
                    // CTfile spec: the first M  CHG or M  RAD line supersedes all atom-block charges and radicals.
                    for (var a = 0; a < atoms.Length; a++)
                    {
                        atoms[a].Charge = 0;
                        atoms[a].Radical = 0;
                    }
                }
                ApplyPropertyPairs(line, atoms, static (ref MutableAtom atom, int value) =>
                {
                    if (value is < 0 or > 3)
                        throw new ConversionRefusedException("error.mol_not_mol");
                    atom.Radical = value;
                });
            }
        }

        if (!hasV2000Tag && !sawMEnd)
            throw new ConversionRefusedException("error.mol_not_mol");

        var finalAtoms = new MolAtom[atomCount];
        for (var i = 0; i < atomCount; i++)
        {
            var a = atoms[i];
            finalAtoms[i] = new MolAtom(a.X, a.Y, a.Z, a.Symbol, a.Charge, a.Isotope, a.Radical, a.ExplicitValence);
        }

        return new MolFile(title, finalAtoms, bonds);
    }

    /// <summary>Reads lines from <paramref name="stream"/> with strict byte, line-length and line-count caps.</summary>
    private static List<string> ReadBoundedLines(Stream stream, CancellationToken ct)
    {
        var lines = new List<string>();
        var currentBytes = new List<byte>(128);
        var buffer = new byte[8192];
        long totalBytes = 0;
        var firstChunk = true;
        var sawCr = false;

        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            totalBytes += read;
            if (totalBytes > MaxFileBytes)
                throw new ConversionRefusedException("error.mol_too_large", $"{totalBytes / (1024 * 1024)} MB");

            var start = 0;
            if (firstChunk)
            {
                firstChunk = false;
                if (read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
                    start = 3;
            }

            for (var i = start; i < read; i++)
            {
                var b = buffer[i];
                if (b == 0)
                    throw new ConversionRefusedException("error.mol_not_mol");

                if (sawCr)
                {
                    sawCr = false;
                    if (b == '\n')
                        continue;
                }

                if (b is (byte)'\r' or (byte)'\n')
                {
                    sawCr = b == '\r';
                    if (lines.Count >= MaxLines)
                        throw new ConversionRefusedException("error.mol_too_large", $"{MaxLines}");
                    var finished = Encoding.UTF8.GetString(currentBytes.ToArray());
                    lines.Add(finished);
                    currentBytes.Clear();
                    if (finished.StartsWith("M  END", StringComparison.Ordinal) || finished.StartsWith("$$$$", StringComparison.Ordinal))
                        return lines;
                }
                else
                {
                    if (currentBytes.Count >= MaxLineLength)
                        throw new ConversionRefusedException("error.mol_too_large", $"{MaxLineLength}");
                    currentBytes.Add(b);
                }
            }
        }

        if (currentBytes.Count > 0)
        {
            if (lines.Count >= MaxLines)
                throw new ConversionRefusedException("error.mol_too_large", $"{MaxLines}");
            lines.Add(Encoding.UTF8.GetString(currentBytes.ToArray()));
        }

        return lines;
    }

    private static (int AtomCount, int BondCount, bool HasV2000Tag) ParseCountsLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            throw new ConversionRefusedException("error.mol_not_mol");

        var trimmed = line.TrimEnd();
        var hasV2000Tag = false;

        // Check version token (V2000 / V3000) at the end of the counts line.
        var lastSpace = trimmed.LastIndexOf(' ');
        var lastToken = lastSpace >= 0 ? trimmed[(lastSpace + 1)..] : trimmed;
        if (lastToken.Equals("V3000", StringComparison.OrdinalIgnoreCase))
            throw new ConversionRefusedException("error.mol_v3000_unsupported");

        if (lastToken.Equals("V2000", StringComparison.OrdinalIgnoreCase))
        {
            hasV2000Tag = true;
        }
        else if (!int.TryParse(lastToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            // A non-numeric trailing token that is neither V2000 nor V3000 means this is not a MOL counts line.
            throw new ConversionRefusedException("error.mol_not_mol");
        }

        var atoms = 0;
        var bonds = 0;

        // Standard CTfile V2000 fixed-width: aaa (0..3) and bbb (3..6), right-aligned with spaces.
        // Guard against >3-digit whitespace-separated counts (e.g. "10001 0 ..." or "100000 0 ..."): in valid
        // right-aligned %3d%3d, positions 2 and 5 are digits, position 6 (if present) is a space, and position 3 is
        // never a leading '0' followed by another digit.
        var canUseFixedWidth = line.Length >= 6
            && char.IsAsciiDigit(line[2])
            && char.IsAsciiDigit(line[5])
            && (line.Length == 6 || line[6] == ' ')
            && !(char.IsAsciiDigit(line[0]) && char.IsAsciiDigit(line[1]) && line[3] == '0' && char.IsAsciiDigit(line[4]))
            && TryParseInt(line.AsSpan(0, 3), out atoms)
            && TryParseInt(line.AsSpan(3, 3), out bonds);

        if (!canUseFixedWidth)
        {
            var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2
                || !TryParseInt(tokens[0], out atoms)
                || !TryParseInt(tokens[1], out bonds))
            {
                throw new ConversionRefusedException("error.mol_not_mol");
            }
            if (!hasV2000Tag && tokens.Length < 6)
                throw new ConversionRefusedException("error.mol_not_mol");
        }
        else if (!hasV2000Tag)
        {
            // Legacy counts lines without "V2000" still carry the other numeric header fields.
            var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 5 || !tokens.All(t => TryParseInt(t, out _)))
                throw new ConversionRefusedException("error.mol_not_mol");
        }

        if (atoms < 0 || bonds < 0)
            throw new ConversionRefusedException("error.mol_not_mol");

        return (atoms, bonds, hasV2000Tag);
    }

    private static MutableAtom ParseAtomLine(string line)
    {
        double x, y, z;
        string symbol;
        var massDiff = 0;
        var chargeCode = 0;
        var explicitValence = 0;

        if (line.Length >= 32
            && TryParseDouble(line.AsSpan(0, 10), out x)
            && TryParseDouble(line.AsSpan(10, 10), out y)
            && TryParseDouble(line.AsSpan(20, 10), out z))
        {
            var symStart = 31;
            var symLen = Math.Min(3, line.Length - symStart);
            symbol = symLen > 0 ? line.AsSpan(symStart, symLen).Trim().ToString() : string.Empty;

            if (line.Length >= 36)
                TryParseOptionalInt(line.AsSpan(34, 2), out massDiff);
            if (line.Length >= 39)
                TryParseOptionalInt(line.AsSpan(36, 3), out chargeCode);
            if (line.Length >= 51)
                TryParseOptionalInt(line.AsSpan(48, 3), out explicitValence);
        }
        else
        {
            // Whitespace fallback for relaxed V2000 files with shorter spacing.
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4
                || !TryParseDouble(tokens[0], out x)
                || !TryParseDouble(tokens[1], out y)
                || !TryParseDouble(tokens[2], out z))
            {
                throw new ConversionRefusedException("error.mol_not_mol");
            }
            symbol = tokens[3];
            if (tokens.Length >= 5)
                TryParseOptionalInt(tokens[4], out massDiff);
            if (tokens.Length >= 6)
                TryParseOptionalInt(tokens[5], out chargeCode);
            if (tokens.Length >= 10)
                TryParseOptionalInt(tokens[9], out explicitValence);
        }

        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) || !IsValidSymbol(symbol))
            throw new ConversionRefusedException("error.mol_not_mol");
        if (Math.Abs(x) > MaxCoordinate || Math.Abs(y) > MaxCoordinate || Math.Abs(z) > MaxCoordinate)
            throw new ConversionRefusedException("error.mol_not_mol", MaxCoordinate.ToString("0", CultureInfo.InvariantCulture));

        var (charge, radical) = DecodeAtomBlockCharge(chargeCode);
        var isotope = 0;
        if (massDiff is >= -3 and <= 4 && massDiff != 0 && StandardMass.TryGetValue(symbol, out var baseMass))
            isotope = Math.Max(1, baseMass + massDiff);

        return new MutableAtom
        {
            X = x,
            Y = y,
            Z = z,
            Symbol = NormalizeSymbol(symbol),
            Charge = charge,
            Isotope = isotope,
            Radical = radical,
            ExplicitValence = explicitValence is >= 0 and <= 15 ? explicitValence : 0,
        };
    }

    private static MolBond ParseBondLine(string line, int atomCount)
    {
        var a1 = 0;
        var a2 = 0;
        var typeCode = 0;
        var stereoCode = 0;

        var fixedOk = atomCount <= 999
            && line.Length >= 9
            && TryParseInt(line.AsSpan(0, 3), out a1)
            && TryParseInt(line.AsSpan(3, 3), out a2)
            && TryParseInt(line.AsSpan(6, 3), out typeCode);

        if (fixedOk)
        {
            if (line.Length >= 12)
                TryParseOptionalInt(line.AsSpan(9, 3), out stereoCode);
        }
        else
        {
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3
                || !TryParseInt(tokens[0], out a1)
                || !TryParseInt(tokens[1], out a2)
                || !TryParseInt(tokens[2], out typeCode))
            {
                throw new ConversionRefusedException("error.mol_not_mol");
            }
            if (tokens.Length >= 4)
                TryParseOptionalInt(tokens[3], out stereoCode);
        }

        if (a1 < 1 || a1 > atomCount || a2 < 1 || a2 > atomCount || a1 == a2)
            throw new ConversionRefusedException("error.mol_not_mol");

        var bondType = typeCode switch
        {
            1 => MolBondType.Single,
            2 => MolBondType.Double,
            3 => MolBondType.Triple,
            4 => MolBondType.Aromatic,
            // Query bond types (5–8) map to their closest visual representation.
            5 => MolBondType.Single,
            6 => MolBondType.Aromatic,
            7 => MolBondType.Aromatic,
            8 => MolBondType.Single,
            _ => throw new ConversionRefusedException("error.mol_not_mol"),
        };

        var stereo = stereoCode switch
        {
            1 => MolBondStereo.Up,
            3 => MolBondStereo.CisTransEither,
            4 => MolBondStereo.Either,
            6 => MolBondStereo.Down,
            _ => MolBondStereo.None,
        };

        return new MolBond(a1 - 1, a2 - 1, bondType, stereo);
    }

    private delegate void AtomPropertySetter(ref MutableAtom atom, int value);

    private static void ApplyPropertyPairs(string line, MutableAtom[] atoms, AtomPropertySetter apply)
    {
        if (line.Length < 9)
            return;

        // Standard CTfile format: "M  CHGnn aaa vvv ..." where nn is cols 6..9, then 8-char pairs (4+4).
        // Fall back to whitespace tokens if fields are spaced differently.
        var rest = line[6..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (rest.Length < 1 || !TryParseInt(rest[0], out var count) || count < 0 || count > 8)
            throw new ConversionRefusedException("error.mol_not_mol");
        if (rest.Length < 1 + count * 2)
            throw new ConversionRefusedException("error.mol_not_mol");

        for (var i = 0; i < count; i++)
        {
            if (!TryParseInt(rest[1 + i * 2], out var index) || !TryParseInt(rest[2 + i * 2], out var value))
                throw new ConversionRefusedException("error.mol_not_mol");
            if (index < 1 || index > atoms.Length)
                throw new ConversionRefusedException("error.mol_not_mol");
            apply(ref atoms[index - 1], value);
        }
    }

    private static (int Charge, int Radical) DecodeAtomBlockCharge(int code) => code switch
    {
        1 => (3, 0),
        2 => (2, 0),
        3 => (1, 0),
        4 => (0, 2), // doublet radical
        5 => (-1, 0),
        6 => (-2, 0),
        7 => (-3, 0),
        _ => (0, 0),
    };

    private static bool IsValidSymbol(string symbol)
    {
        if (symbol.Length is 0 or > 3)
            return false;
        foreach (var ch in symbol)
        {
            if (!char.IsAsciiLetter(ch) && ch is not ('*' or '#'))
                return false;
        }
        return true;
    }

    private static string NormalizeSymbol(string symbol)
    {
        if (symbol.Length == 1)
            return char.IsAsciiLetter(symbol[0]) ? char.ToUpperInvariant(symbol[0]).ToString() : symbol;
        if (symbol.Length == 2 && char.IsAsciiLetter(symbol[0]) && char.IsAsciiLetter(symbol[1]))
            return string.Create(2, symbol, static (span, s) =>
            {
                span[0] = char.ToUpperInvariant(s[0]);
                span[1] = char.ToLowerInvariant(s[1]);
            });
        return symbol;
    }

    private static bool TryParseInt(ReadOnlySpan<char> span, out int value) =>
        int.TryParse(span.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static void TryParseOptionalInt(ReadOnlySpan<char> span, out int value)
    {
        var trimmed = span.Trim();
        if (trimmed.IsEmpty || !int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            value = 0;
    }

    private static bool TryParseDouble(ReadOnlySpan<char> span, out double value) =>
        double.TryParse(span.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private struct MutableAtom
    {
        public double X;
        public double Y;
        public double Z;
        public string Symbol;
        public int Charge;
        public int Isotope;
        public int Radical;
        public int ExplicitValence;
    }
}
