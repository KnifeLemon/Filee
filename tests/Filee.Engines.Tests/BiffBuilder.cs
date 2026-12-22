// Builds the record streams of Excel files of every BIFF version for tests: BIFF2, 3 and 4 (Excel 2 to 4: one sheet,
// a stream without a compound file), the BIFF4 workbook, BIFF5 (Excel 5 and 95, byte strings in a code page) and BIFF8
// (Excel 97 to 2003), with the encryptions their FILEPASS record names. Only what a reader of cells needs is written;
// anything else goes in as raw records. The layouts are those of [MS-XLS], [MS-OFFCRYPTO] and the published
// description of the older versions.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Tests;

/// <summary>One substream (a sheet, or the workbook globals): its records after the BOF.</summary>
internal sealed class BiffSheet(BiffBuilder book, string name, int kind, int state)
{
    public string Name => name;

    /// <summary>The BOUNDSHEET type: 0 worksheet, 1 macro sheet, 2 chart, 6 Visual Basic module.</summary>
    public int Kind => kind;

    /// <summary>0 visible, 1 hidden, 2 very hidden.</summary>
    public int State => state;

    public List<(int Id, byte[] Data)> Records { get; } = [];

    /// <summary>Written instead of the substream's own BOF (its data), or null.</summary>
    public byte[]? Bof { get; set; }

    /// <summary>Leaves out the EOF record.</summary>
    public bool Unfinished { get; set; }

    private int Version => book.Version;

    public BiffSheet Record(int id, params byte[] data)
    {
        Records.Add((id, data));
        return this;
    }

    /// <summary>The identifier of a record that changed with BIFF3 (0x0003 → 0x0203).</summary>
    private int Id(int id) => Version == 2 ? id : id | 0x0200;

    private byte[] Head(int row, int column, int xf)
    {
        if (Version != 2)
            return [.. BiffBuilder.U16(row), .. BiffBuilder.U16(column), .. BiffBuilder.U16(xf)];
        // BIFF2 keeps 6 bits of the XF index, and the format and alignment again; IXFE before the cell holds bigger ones.
        if (xf >= 63)
            Record(0x0044, BiffBuilder.U16(xf));
        var (format, horizontal) = book.Xfs.ElementAtOrDefault(xf);
        return [.. BiffBuilder.U16(row), .. BiffBuilder.U16(column), (byte)Math.Min(xf, 63), (byte)(format & 0x3F), (byte)horizontal];
    }

    public BiffSheet Blank(int row, int column, int xf = 0) => Record(Id(0x0001), Head(row, column, xf));

    /// <summary>BIFF2's INTEGER.</summary>
    public BiffSheet Integer(int row, int column, int value, int xf = 0) => Record(0x0002, [.. Head(row, column, xf), .. BiffBuilder.U16(value)]);

    public BiffSheet Number(int row, int column, double value, int xf = 0) =>
        Record(Id(0x0003), [.. Head(row, column, xf), .. BitConverter.GetBytes(value)]);

    public BiffSheet Rk(int row, int column, uint rk, int xf = 0) => Record(0x027E, [.. Head(row, column, xf), .. BiffBuilder.U32(rk)]);

    public BiffSheet MulRk(int row, int first, params (int Xf, uint Rk)[] cells) =>
        Record(0x00BD, [.. BiffBuilder.U16(row), .. BiffBuilder.U16(first), .. cells.SelectMany(c => (byte[])[.. BiffBuilder.U16(c.Xf), .. BiffBuilder.U32(c.Rk)]),
            .. BiffBuilder.U16(first + cells.Length - 1)]);

    public BiffSheet MulBlank(int row, int first, params int[] xfs) =>
        Record(0x00BE, [.. BiffBuilder.U16(row), .. BiffBuilder.U16(first), .. xfs.SelectMany(BiffBuilder.U16), .. BiffBuilder.U16(first + xfs.Length - 1)]);

    public BiffSheet Label(int row, int column, string text, int xf = 0) =>
        Record(Id(0x0004), [.. Head(row, column, xf), .. book.Text(text, longLength: Version != 2)]);

    /// <summary>RSTRING: a rich text cell with one formatting run.</summary>
    public BiffSheet RichLabel(int row, int column, string text, int xf = 0) =>
        Record(0x00D6, [.. Head(row, column, xf), .. book.Text(text, longLength: true), .. Version == 8 ? new byte[] { 1, 0, 1, 0, 1, 0 } : [1, 1, 1]]);

    public BiffSheet Shared(int row, int column, int index, int xf = 0) => Record(0x00FD, [.. Head(row, column, xf), .. BiffBuilder.U32((uint)index)]);

    public BiffSheet Bool(int row, int column, bool value, int xf = 0) => Record(Id(0x0005), [.. Head(row, column, xf), (byte)(value ? 1 : 0), 0]);

    public BiffSheet Error(int row, int column, int code, int xf = 0) => Record(Id(0x0005), [.. Head(row, column, xf), (byte)code, 1]);

    public BiffSheet Formula(int row, int column, double value, int xf = 0) => Formula(row, column, BitConverter.GetBytes(value), xf);

    public BiffSheet FormulaBool(int row, int column, bool value, int xf = 0) => Formula(row, column, [1, 0, (byte)(value ? 1 : 0), 0, 0, 0, 0xFF, 0xFF], xf);

    public BiffSheet FormulaError(int row, int column, int code, int xf = 0) => Formula(row, column, [2, 0, (byte)code, 0, 0, 0, 0xFF, 0xFF], xf);

    /// <summary>BIFF8's result of a formula that gives an empty string.</summary>
    public BiffSheet FormulaEmpty(int row, int column, int xf = 0) => Formula(row, column, [3, 0, 0, 0, 0, 0, 0xFF, 0xFF], xf);

    /// <summary>A formula with a string result, its text in the STRING record after it (and after <paramref name="between"/>).</summary>
    public BiffSheet FormulaText(int row, int column, string? text, int xf = 0, params (int Id, byte[] Data)[] between)
    {
        Formula(row, column, [0, 0, 0, 0, 0, 0, 0xFF, 0xFF], xf);
        Records.AddRange(between);
        return text is null ? this : Record(Id(0x0007), book.Text(text, longLength: Version != 2));
    }

    /// <summary>A FORMULA record with a small expression (the number 1).</summary>
    public BiffSheet Formula(int row, int column, byte[] result, int xf = 0) => Record(Version switch { 3 => 0x0206, 4 => 0x0406, _ => 0x0006 },
        Version switch
        {
            2 => [.. Head(row, column, xf), .. result, 0, 3, 0x1E, 1, 0],
            3 or 4 => [.. Head(row, column, xf), .. result, 0, 0, 3, 0, 0x1E, 1, 0],
            _ => [.. Head(row, column, xf), .. result, 0, 0, 0, 0, 0, 0, 3, 0, 0x1E, 1, 0],
        });

    public BiffSheet Dimension(int firstRow, int endRow, int firstColumn, int endColumn) => Record(Version == 2 ? 0x0000 : 0x0200,
        Version == 8
            ? [.. BiffBuilder.U32((uint)firstRow), .. BiffBuilder.U32((uint)endRow), .. BiffBuilder.U16(firstColumn), .. BiffBuilder.U16(endColumn), 0, 0]
            : [.. BiffBuilder.U16(firstRow), .. BiffBuilder.U16(endRow), .. BiffBuilder.U16(firstColumn), .. BiffBuilder.U16(endColumn), .. Version == 2 ? new byte[0] : [0, 0]]);

    public BiffSheet Row(int row, double points, bool custom = true, bool hidden = false) => Record(Id(0x0008), Version == 2
        ? [.. BiffBuilder.U16(row), 0, 0, 0, 1, .. BiffBuilder.U16((int)(points * 20) | (custom ? 0 : 0x8000)), 0, 0, 0, 0, 0]
        : [.. BiffBuilder.U16(row), 0, 0, 0, 1, .. BiffBuilder.U16((int)(points * 20) | (custom ? 0 : 0x8000)), 0, 0, 0, 0,
            (byte)((custom ? 0x40 : 0) | (hidden ? 0x20 : 0)), 1, 15, 0]);

    public BiffSheet Width(int first, int last, double characters, bool hidden = false) => Version == 2
        ? Record(0x0024, [(byte)first, (byte)last, .. BiffBuilder.U16((int)(characters * 256))])
        : Record(0x007D, [.. BiffBuilder.U16(first), .. BiffBuilder.U16(last), .. BiffBuilder.U16((int)(characters * 256)), 15, 0, (byte)(hidden ? 1 : 0), 0, 0, 0]);

    public BiffSheet Merge(params (int Top, int Left, int Bottom, int Right)[] ranges) => Record(0x00E5,
        [.. BiffBuilder.U16(ranges.Length), .. ranges.SelectMany(r => (byte[])[.. BiffBuilder.U16(r.Top), .. BiffBuilder.U16(r.Bottom), .. BiffBuilder.U16(r.Left), .. BiffBuilder.U16(r.Right)])]);
}

/// <summary>How <see cref="BiffBuilder"/> encrypts the stream (what its FILEPASS record says).</summary>
internal enum BiffEncryption
{
    None,
    Xor,
    Rc4,
    Rc4CryptoApi,
}

/// <param name="version">2, 3, 4, 5 or 8.</param>
internal sealed class BiffBuilder(int version)
{
    static BiffBuilder() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The password Excel opens a workbook with before it asks for one.</summary>
    public const string DefaultPassword = "VelvetSweatshop";

    public int Version => version;

    /// <summary>The CODEPAGE record, and what byte strings are written in.</summary>
    public int CodePage { get; set; } = version == 8 ? 1200 : 1252;

    public bool Date1904 { get; set; }

    /// <summary>Number formats by id (BIFF5 and 8) or in order (BIFF2 to 4, where the id is the position).</summary>
    public List<(int Id, string Code)> Formats { get; } = [];

    /// <summary>Cell formats: the number format's id and the horizontal alignment.</summary>
    public List<(int Format, int Horizontal)> Xfs { get; } = [(0, 0)];

    /// <summary>The shared strings as raw records (SST and its CONTINUE records), or null for a table made of <see cref="Strings"/>.</summary>
    public List<(int Id, byte[] Data)>? StringTable { get; set; }

    public List<string> Strings { get; } = [];

    /// <summary>Records of the globals written before the sheets' BOUNDSHEET records.</summary>
    public List<(int Id, byte[] Data)> Globals { get; } = [];

    /// <summary>Writes a BIFF4 workbook: sheets one after the other, each after a SHEETHDR record with its name.</summary>
    public bool Workspace { get; set; }

    public BiffEncryption Encryption { get; set; }
    public string Password { get; set; } = DefaultPassword;

    /// <summary>The bits of the RC4 CryptoAPI key.</summary>
    public int KeyBits { get; set; } = 128;

    private readonly List<BiffSheet> _sheets = [];

    public BiffSheet Sheet(string name = "Sheet1", int kind = 0, int state = 0)
    {
        var sheet = new BiffSheet(this, name, kind, state);
        _sheets.Add(sheet);
        return sheet;
    }

    /// <summary>Adds a cell format and returns its index.</summary>
    public int Xf(int format, int horizontal = 0)
    {
        Xfs.Add((format, horizontal));
        return Xfs.Count - 1;
    }

    // ───────────────────────── The stream ─────────────────────────

    /// <summary>The workbook's stream, encrypted when <see cref="Encryption"/> says so.</summary>
    public byte[] Build()
    {
        var stream = new MemoryStream();
        var bodies = new List<(int Id, int Start, int Length)>();
        void Write(int id, byte[] data)
        {
            stream.Write(U16(id));
            stream.Write(U16(data.Length));
            bodies.Add((id, (int)stream.Position, data.Length));
            stream.Write(data);
        }

        if (version <= 4 && !Workspace)
        {
            var sheet = _sheets.Single();
            Write(BofId, sheet.Bof ?? Bof(0x0010));
            WriteShared(Write);
            WriteSheet(sheet, Write);
        }
        else
        {
            Write(BofId, Bof(Workspace ? 0x0100 : 0x0005));
            WriteShared(Write);
            var fields = new List<long>();
            if (Workspace)
            {
                Write(0x008E, U32((uint)(stream.Position + 8 + 4))); // SHEETSOFFSET: the first SHEETHDR, after the EOF
            }
            else
            {
                foreach (var sheet in _sheets)
                {
                    fields.Add(stream.Position + 4);
                    Write(0x0085, [0, 0, 0, 0, (byte)sheet.State, (byte)sheet.Kind, .. Text(sheet.Name, longLength: false)]);
                }
                foreach (var (id, data) in StringTable ?? (version == 8 ? [(0x00FC, SharedStrings())] : []))
                    Write(id, data);
            }
            Write(0x000A, []);
            for (var i = 0; i < _sheets.Count; i++)
            {
                var sheet = _sheets[i];
                if (Workspace)
                    Write(0x008F, [0, 0, 0, 0, .. Text(sheet.Name, longLength: false)]);
                var start = stream.Position;
                if (!Workspace)
                {
                    stream.Position = fields[i];
                    stream.Write(U32((uint)start));
                    stream.Position = start;
                }
                Write(BofId, sheet.Bof ?? Bof(sheet.Kind switch { 1 => 0x0040, 2 => 0x0020, 6 => 0x0006, _ => 0x0010 }));
                WriteSheet(sheet, Write);
                if (Workspace)
                {
                    var end = stream.Position;
                    stream.Position = start - 4 - 1 - sheet.Name.Length; // SHEETHDR's length of the substream after it
                    stream.Write(U32((uint)(end - start)));
                    stream.Position = end;
                }
            }
        }
        var bytes = stream.ToArray();
        Encrypt(bytes, bodies);
        return bytes;
    }

    /// <summary>Saves the stream in a compound file as "Workbook" ("Book" before BIFF8), or alone.</summary>
    public string Save(string path, bool compound = true, string? name = null)
    {
        if (!compound || (version <= 4 && name is null))
        {
            File.WriteAllBytes(path, Build());
            return path;
        }
        var file = new Hwp.Binary.CompoundFileWriter();
        file.Add(name ?? (version == 8 ? "Workbook" : "Book"), Build());
        using (var output = File.Create(path))
            file.Write(output);
        return path;
    }

    private int BofId => version switch { 2 => 0x0009, 3 => 0x0209, 4 => 0x0409, _ => 0x0809 };

    private byte[] Bof(int type) => version switch
    {
        2 => [.. U16(0x0200), .. U16(type)],
        3 => [.. U16(0x0300), .. U16(type), 0, 0],
        4 => [.. U16(0x0400), .. U16(type), 0, 0],
        5 => [.. U16(0x0500), .. U16(type), .. U16(0x096C), .. U16(0x07C9)],
        _ => XlsBuilder.Bof(type),
    };

    /// <summary>The records that sheets share: FILEPASS, CODEPAGE, DATE1904, FONT, FORMAT and XF.</summary>
    private void WriteShared(Action<int, byte[]> write)
    {
        if (Encryption != BiffEncryption.None)
            write(0x002F, FilePass());
        write(0x0042, U16(CodePage));
        foreach (var (id, data) in Globals)
            write(id, data);
        write(0x0022, U16(Date1904 ? 1 : 0));
        write(version is 2 or 5 or 8 ? 0x0031 : 0x0231, version switch
        {
            2 => [.. U16(200), 0, 0, .. Text("Arial", longLength: false)],
            3 or 4 => [.. U16(200), 0, 0, .. U16(0x7FFF), .. Text("Arial", longLength: false)],
            _ => [.. U16(200), 0, 0, .. U16(0x7FFF), .. U16(400), 0, 0, 0, 0, 0, 0, .. Text("Arial", longLength: false)],
        });
        foreach (var (id, code) in Formats)
        {
            write(version <= 3 ? 0x001E : 0x041E, version switch
            {
                <= 3 => Text(code, longLength: false),
                4 => [0, 0, .. Text(code, longLength: false)],
                _ => [.. U16(id), .. Text(code, longLength: version == 8)],
            });
        }
        foreach (var (format, horizontal) in Xfs)
        {
            write(version switch { 2 => 0x0043, 3 => 0x0243, 4 => 0x0443, _ => 0x00E0 }, version switch
            {
                2 => [0, 0, (byte)format, (byte)horizontal],
                3 => [0, (byte)format, 1, 0xFC, (byte)horizontal, 0, 0, 0, 0, 0, 0, 0],
                4 => [0, (byte)format, 1, 0, (byte)(horizontal | 0x20), 0xFC, 0, 0, 0, 0, 0, 0],
                5 => [0, 0, .. U16(format), 1, 0, (byte)(horizontal | 0x20), 0xFC, 0, 0, 0, 0, 0, 0, 0, 0],
                _ => [0, 0, .. U16(format), 1, 0, (byte)(horizontal | 0x20), 0, 0, 0xFC, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            });
        }
    }

    private static void WriteSheet(BiffSheet sheet, Action<int, byte[]> write)
    {
        foreach (var (id, data) in sheet.Records)
            write(id, data);
        if (!sheet.Unfinished)
            write(0x000A, []);
    }

    private byte[] SharedStrings() =>
        [.. U32((uint)Strings.Count), .. U32((uint)Strings.Count), .. Strings.SelectMany(s => Text(s, longLength: true))];

    /// <summary>A string as this version stores it: bytes in the code page, or BIFF8's one or two bytes a character.</summary>
    public byte[] Text(string text, bool longLength)
    {
        if (version == 8)
        {
            var wide = text.Any(ch => ch > 0xFF);
            return [.. longLength ? U16(text.Length) : [(byte)text.Length], (byte)(wide ? 1 : 0), .. (wide ? Encoding.Unicode : Encoding.Latin1).GetBytes(text)];
        }
        var bytes = Encoding.GetEncoding(CodePage switch { 0x8000 => 10000, 0x8001 or 1200 => 1252, 367 => 20127, _ => CodePage }).GetBytes(text);
        return [.. longLength ? U16(bytes.Length) : [(byte)bytes.Length], .. bytes];
    }

    public static byte[] U16(int value) => BitConverter.GetBytes((ushort)value);
    public static byte[] U32(uint value) => BitConverter.GetBytes(value);

    /// <summary>An RK number: a 30-bit integer, or with <paramref name="hundredths"/> the number times 100.</summary>
    public static uint RkInteger(int value, bool hundredths = false) => (uint)value << 2 | 2u | (hundredths ? 1u : 0u);

    /// <summary>An RK number holding the upper 30 bits of a floating-point number.</summary>
    public static uint RkDouble(double value, bool hundredths = false) =>
        (uint)(BitConverter.DoubleToUInt64Bits(value) >> 32) & 0xFFFFFFFC | (hundredths ? 1u : 0u);

    // ───────────────────────── Encryption ─────────────────────────

    private static readonly byte[] Salt = [.. Enumerable.Range(1, 16).Select(i => (byte)(i * 7))];
    private static readonly byte[] Verifier = [.. Enumerable.Range(1, 16).Select(i => (byte)(i * 11))];

    private byte[] FilePass()
    {
        switch (Encryption)
        {
            case BiffEncryption.Xor:
                var (key, hash) = (XorKey(Password), XorVerifier(Password));
                return [.. version == 8 ? U16(0) : [], .. U16(key), .. U16(hash)];
            case BiffEncryption.Rc4:
                {
                    // The verifier and its digest, encrypted one after the other with the key of block 0.
                    byte[] secret = [.. Verifier, .. MD5.HashData(Verifier)];
                    new Rc4(Key(0)).Apply(secret);
                    return [.. U16(1), .. U16(1), .. U16(1), .. Salt, .. secret];
                }
            default:
                {
                    byte[] secret = [.. Verifier, .. SHA1.HashData(Verifier)];
                    new Rc4(Key(0)).Apply(secret);
                    byte[] header = [.. U32(4), .. U32(0), .. U32(0x6801), .. U32(0x8004), .. U32((uint)KeyBits), .. U32(1), .. U32(0), .. U32(0),
                        .. Encoding.Unicode.GetBytes("Microsoft Enhanced Cryptographic Provider v1.0\0")];
                    return [.. U16(1), .. U16(2), .. U16(2), .. U32(4), .. U32((uint)header.Length), .. header, .. U32(16), .. Salt, .. secret[..16], .. U32(20), .. secret[16..]];
                }
        }
    }

    /// <summary>The RC4 key of a block of 1,024 bytes of the stream.</summary>
    private byte[] Key(int block)
    {
        if (Encryption == BiffEncryption.Rc4CryptoApi)
        {
            var hash = SHA1.HashData([.. Salt, .. Encoding.Unicode.GetBytes(Password)]);
            var key = SHA1.HashData([.. hash, .. U32((uint)block)])[..(KeyBits / 8)];
            return KeyBits == 40 ? [.. key, .. new byte[11]] : key;
        }
        var first = MD5.HashData(Encoding.Unicode.GetBytes(Password))[..5];
        var salted = MD5.HashData([.. Enumerable.Repeat((byte[])[.. first, .. Salt], 16).SelectMany(b => b)])[..5];
        return MD5.HashData([.. salted, .. U32((uint)block)]);
    }

    /// <summary>Encrypts what follows the FILEPASS record: record headers, BOFs and BOUNDSHEET's offsets stay readable.</summary>
    private void Encrypt(byte[] stream, List<(int Id, int Start, int Length)> bodies)
    {
        if (Encryption == BiffEncryption.None)
            return;
        var pads = Encryption == BiffEncryption.Xor ? XorPads(Password) : [];
        byte[] keys = [];
        if (Encryption != BiffEncryption.Xor)
        {
            keys = new byte[(stream.Length + 1023) / 1024 * 1024];
            for (var block = 0; block * 1024 < keys.Length; block++)
                new Rc4(Key(block)).Apply(keys.AsSpan(block * 1024, 1024));
        }
        foreach (var (id, start, length) in bodies.SkipWhile(b => b.Id != 0x002F).Skip(1))
        {
            if (id is 0x0009 or 0x0209 or 0x0409 or 0x0809 or 0x00E1)
                continue;
            for (var i = id == 0x0085 ? 4 : 0; i < length; i++)
            {
                ref var b = ref stream[start + i];
                b = Encryption == BiffEncryption.Xor ? (byte)((byte)(b << 5 | b >> 3) ^ pads[(start + length + i) % 16]) : (byte)(b ^ keys[start + i]);
            }
        }
    }

    private static int XorVerifier(string password)
    {
        var hash = 0;
        foreach (var ch in password.Reverse().Append((char)password.Length))
            hash = (hash >> 14 & 1 | hash << 1 & 0x7FFF) ^ ch;
        return hash ^ 0xCE4B;
    }

    /// <summary>The 16-bit key: two shift registers, one read where the password has bits, the other always stepped.</summary>
    private static int XorKey(string password)
    {
        int key = 0, step = 0x8000, end = 0xFFFF;
        static int Next(int value) => (value << 1 & 0xFFFF | value >> 15) is var next && (next & 1) != 0 ? next ^ 0x1020 : next;
        foreach (var ch in password.Reverse())
        {
            for (var bit = 0; bit < 8; bit++)
            {
                step = Next(step);
                end = Next(end);
                if ((ch & 0x7F & 1 << bit) != 0)
                    key ^= step;
            }
        }
        return key ^ end;
    }

    private static byte[] XorPads(string password)
    {
        byte[] fill = [0xBB, 0xFF, 0xFF, 0xBA, 0xFF, 0xFF, 0xB9, 0x80, 0x00, 0xBE, 0x0F, 0x00, 0xBF, 0x0F, 0x00];
        var key = XorKey(password);
        byte[] pads = [.. password.Select(ch => (byte)ch), .. fill[..(16 - password.Length)]];
        for (var i = 0; i < 16; i++)
        {
            var b = (byte)(pads[i] ^ (i % 2 == 0 ? key : key >> 8));
            pads[i] = (byte)(b >> 1 | b << 7);
        }
        return pads;
    }

    /// <summary>The RC4 stream cipher, written a second time here so that the reader's own is checked against it.</summary>
    private sealed class Rc4
    {
        private readonly byte[] _state = [.. Enumerable.Range(0, 256).Select(i => (byte)i)];
        private int _i;
        private int _j;

        public Rc4(byte[] key)
        {
            for (int i = 0, j = 0; i < 256; i++)
            {
                j = (j + _state[i] + key[i % key.Length]) & 0xFF;
                (_state[i], _state[j]) = (_state[j], _state[i]);
            }
        }

        public void Apply(Span<byte> data)
        {
            foreach (ref var b in data)
            {
                _i = (_i + 1) & 0xFF;
                _j = (_j + _state[_i]) & 0xFF;
                (_state[_i], _state[_j]) = (_state[_j], _state[_i]);
                b ^= _state[(_state[_i] + _state[_j]) & 0xFF];
            }
        }
    }
}
