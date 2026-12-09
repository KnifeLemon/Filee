// Minimal test-only Microsoft Access Jet 4 (.mdb) writer used by MdbTests.
// Builds valid 4096-byte page files with RC4-scrambled page 0 headers, MSysObjects at page 2, table definitions
// (single or chained TDEF pages), inline (type 0) and reference (type 1) usage maps, data pages with deleted and
// single-hop overflow rows, and inline / single-page / chained LVAL values.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Data;

namespace Filee.Engines.Tests;

internal sealed class JetTestDatabase
{
    private const int PageSize = JetDatabase.PageSize;

    private readonly List<byte[]> _pages = [];
    private readonly List<TableSpec> _tables = [];
    private readonly List<CatalogRowSpec> _extraCatalogRows = [];

    public uint JetVersion { get; set; } = 1;
    public string FormatMagic { get; set; } = "Standard Jet DB\0";
    public uint EncodingKey { get; set; }
    public string? Password { get; set; }

    /// <summary>Creation date (OLE days) in the header; its whole days mask the password field.</summary>
    public double Created { get; set; } = 46339.597798194445;
    public ushort CodePage { get; set; } = 1252;

    public TableSpec AddTable(string name, bool useReferenceUsageMap = false, int maxRowsPerPage = 100, bool splitTdefAcrossTwoPages = false)
    {
        var spec = new TableSpec(name, useReferenceUsageMap, maxRowsPerPage, splitTdefAcrossTwoPages);
        _tables.Add(spec);
        return spec;
    }

    public void AddExtraCatalogRow(int id, int parentId, string name, short type, int flags) =>
        _extraCatalogRows.Add(new CatalogRowSpec(id, parentId, name, type, flags));

    public BuiltJetDatabase Build()
    {
        _pages.Clear();
        // Page 0: database header; Page 1: usage maps data page; Page 2: MSysObjects TDEF.
        AllocPage(); // 0
        var usageMapPage = AllocPage(); // 1
        var msysTdefPage = AllocPage(); // 2

        InitHeaderPage(_pages[0]);
        InitDataPage(_pages[(int)usageMapPage], msysTdefPage);
        var usageMapRows = new List<byte[]>();

        var catalogEntries = new List<CatalogRowSpec>
        {
            new((int)msysTdefPage, 0, "MSysObjects", 1, unchecked((int)0x80000000)),
        };
        catalogEntries.AddRange(_extraCatalogRows);

        var tablePages = new Dictionary<string, TableLayout>(StringComparer.Ordinal);
        foreach (var table in _tables)
        {
            var tdefPage = AllocPage();
            var secondTdefPage = table.SplitTdefAcrossTwoPages ? AllocPage() : 0u;
            var dataPages = new List<uint>();
            var overflowPages = new List<uint>();
            var lvalPages = new List<uint>();

            var currentRows = new List<BuiltRow>();
            void FlushDataPage()
            {
                if (currentRows.Count == 0)
                    return;
                var dpg = AllocPage();
                WriteDataPage(_pages[(int)dpg], tdefPage, currentRows);
                dataPages.Add(dpg);
                currentRows.Clear();
            }

            foreach (var rowSpec in table.Rows)
            {
                var rowBytes = EncodeRow(table, rowSpec.Values, lvalPages);
                if (rowSpec.IsOverflow)
                {
                    var ovPage = AllocPage();
                    // Access marks overflow target slots with 0x8000 so sequential scans skip them.
                    WriteDataPage(_pages[(int)ovPage], tdefPage, [new BuiltRow(rowBytes, Deleted: true, Overflow: false)]);
                    overflowPages.Add(ovPage);

                    var ptr = new byte[4];
                    ptr[0] = 0; // target row index 0
                    ptr[1] = (byte)(ovPage & 0xFF);
                    ptr[2] = (byte)((ovPage >> 8) & 0xFF);
                    ptr[3] = (byte)((ovPage >> 16) & 0xFF);
                    currentRows.Add(new BuiltRow(ptr, Deleted: false, Overflow: true));
                }
                else
                {
                    currentRows.Add(new BuiltRow(rowBytes, rowSpec.IsDeleted, Overflow: false));
                }

                if (currentRows.Count >= table.MaxRowsPerPage)
                    FlushDataPage();
            }
            FlushDataPage();

            // Build usage map (inline type 0 or reference type 1 with type-5 bitmap page).
            var mapRowBytes = BuildUsageMap(dataPages, table.UseReferenceUsageMap);
            var mapRowIdx = usageMapRows.Count;
            usageMapRows.Add(mapRowBytes);
            var usedPagesPtr = (usageMapPage << 8) | (uint)mapRowIdx;

            WriteTableDef(tdefPage, secondTdefPage, table, (uint)table.Rows.Count(r => !r.IsDeleted), usedPagesPtr);
            catalogEntries.Add(new CatalogRowSpec((int)tdefPage, 0, table.Name, 1, 0));
            tablePages[table.Name] = new TableLayout(tdefPage, secondTdefPage, [.. dataPages], [.. overflowPages], [.. lvalPages], usageMapPage, mapRowIdx);
        }

        // Build MSysObjects table at page 2.
        var msysSpec = new TableSpec("MSysObjects", false, 100, false);
        msysSpec.AddColumn("Id", JetDatabase.ColInt32);
        msysSpec.AddColumn("ParentId", JetDatabase.ColInt32);
        msysSpec.AddColumn("Name", JetDatabase.ColText);
        msysSpec.AddColumn("Type", JetDatabase.ColInt16);
        msysSpec.AddColumn("Flags", JetDatabase.ColInt32);

        var msysBuiltRows = new List<BuiltRow>();
        foreach (var entry in catalogEntries)
        {
            var encoded = EncodeRow(msysSpec, [entry.Id, entry.ParentId, entry.Name, entry.Type, entry.Flags], []);
            msysBuiltRows.Add(new BuiltRow(encoded, Deleted: false, Overflow: false));
        }

        var msysDataPage = AllocPage();
        WriteDataPage(_pages[(int)msysDataPage], msysTdefPage, msysBuiltRows);
        var msysMapRowIdx = usageMapRows.Count;
        usageMapRows.Add(BuildUsageMap([msysDataPage], useReference: false));
        var msysUsedPagesPtr = (usageMapPage << 8) | (uint)msysMapRowIdx;
        WriteTableDef(msysTdefPage, 0, msysSpec, (uint)msysBuiltRows.Count, msysUsedPagesPtr);

        // Finalize page 1 with all usage map rows.
        WriteDataPage(_pages[(int)usageMapPage], msysTdefPage, usageMapRows.Select(b => new BuiltRow(b, false, false)).ToList());

        var result = new byte[_pages.Count * PageSize];
        for (var i = 0; i < _pages.Count; i++)
            Buffer.BlockCopy(_pages[i], 0, result, i * PageSize, PageSize);

        return new BuiltJetDatabase(result, tablePages, msysDataPage);
    }

    private uint AllocPage()
    {
        var idx = (uint)_pages.Count;
        _pages.Add(new byte[PageSize]);
        return idx;
    }

    private void InitHeaderPage(byte[] page)
    {
        page[0] = 0x00;
        page[1] = 0x01;
        page[2] = 0x00;
        page[3] = 0x00;
        var magicBytes = Encoding.ASCII.GetBytes(FormatMagic);
        Buffer.BlockCopy(magicBytes, 0, page, 4, Math.Min(16, magicBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(0x14, 4), JetVersion);

        Span<byte> headerBlock = stackalloc byte[JetDatabase.HeaderScrambleLength];
        BinaryPrimitives.WriteUInt16LittleEndian(headerBlock.Slice(0x24, 2), CodePage);
        BinaryPrimitives.WriteUInt32LittleEndian(headerBlock.Slice(0x26, 4), EncodingKey);
        // Like Access: the password field is always XORed with the creation date's whole days, so even an empty password
        // is stored as non-zero bytes.
        BinaryPrimitives.WriteDoubleLittleEndian(headerBlock.Slice(0x5A, 8), Created);
        Span<byte> mask = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(mask, (int)Created);
        var password = headerBlock.Slice(0x2A, 40);
        if (!string.IsNullOrEmpty(Password))
        {
            var pwBytes = Encoding.Unicode.GetBytes(Password);
            pwBytes.AsSpan(0, Math.Min(40, pwBytes.Length)).CopyTo(password);
        }
        for (var i = 0; i < password.Length; i++)
            password[i] ^= mask[i & 3];

        JetDatabase.ApplyHeaderRc4(headerBlock);
        headerBlock.CopyTo(page.AsSpan(JetDatabase.HeaderScrambleOffset, JetDatabase.HeaderScrambleLength));
    }

    private byte[] BuildUsageMap(List<uint> dataPages, bool useReference)
    {
        if (!useReference)
        {
            var startPage = dataPages.Count > 0 ? dataPages.Min() : 0u;
            var maxPage = dataPages.Count > 0 ? dataPages.Max() : startPage;
            var byteCount = (int)((maxPage - startPage) / 8) + 1;
            var map = new byte[5 + byteCount];
            map[0] = 0x00;
            BinaryPrimitives.WriteUInt32LittleEndian(map.AsSpan(1, 4), startPage);
            foreach (var p in dataPages)
            {
                var rel = (int)(p - startPage);
                map[5 + (rel >> 3)] |= (byte)(1 << (rel & 7));
            }
            return map;
        }

        const int pagesPerBitmapPage = (PageSize - 4) * 8;
        var bitmapPage = AllocPage();
        var bm = _pages[(int)bitmapPage];
        bm[0] = 0x05;
        foreach (var p in dataPages)
        {
            if (p >= pagesPerBitmapPage)
                throw new InvalidOperationException("Test builder supports one bitmap page in reference maps.");
            bm[4 + ((int)p >> 3)] |= (byte)(1 << ((int)p & 7));
        }

        var refMap = new byte[1 + 4];
        refMap[0] = 0x01;
        BinaryPrimitives.WriteUInt32LittleEndian(refMap.AsSpan(1, 4), bitmapPage);
        return refMap;
    }

    private void WriteTableDef(uint firstPage, uint secondPage, TableSpec table, uint numRows, uint usedPagesPtr)
    {
        var fixedOffset = (ushort)0;
        var varColIdx = (ushort)0;
        var resolved = new List<(ColumnSpec Spec, ushort ColNum, ushort VarColNum, ushort FixedOffset, ushort Size, bool IsFixed)>();

        for (var i = 0; i < table.Columns.Count; i++)
        {
            var c = table.Columns[i];
            var isFixed = c.IsFixed;
            var size = c.Size;
            ushort colFixedOffset = 0;
            ushort colVarNum = 0;
            if (isFixed)
            {
                colFixedOffset = fixedOffset;
                fixedOffset += size;
            }
            else
            {
                colVarNum = varColIdx++;
            }
            resolved.Add((c, (ushort)i, colVarNum, colFixedOffset, size, isFixed));
        }

        // Write into a flat payload buffer starting at 0x08 so splitting across TDEF pages is exact.
        var totalSize = Math.Max(PageSize, 0x3F + resolved.Count * 25 + resolved.Sum(r => 2 + r.Spec.Name.Length * 2) + 64);
        var buf = new byte[totalSize];
        buf[0] = 0x02;
        buf[1] = 0x01;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x04, 4), secondPage);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x10, 4), numRows);
        buf[0x28] = (byte)(table.Name.StartsWith("MSys", StringComparison.Ordinal) ? 'S' : 'N');
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x29, 2), (ushort)resolved.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x2B, 2), varColIdx);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x2D, 2), (ushort)resolved.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x2F, 4), 0); // numIdx
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x33, 4), 0); // numRealIdx
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x37, 4), usedPagesPtr);

        var pos = 0x3F;
        foreach (var r in resolved)
        {
            buf[pos + 0] = r.Spec.Type;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 5, 2), r.ColNum);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 7, 2), r.VarColNum);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 9, 2), r.ColNum);
            buf[pos + 11] = r.Spec.Precision;
            buf[pos + 12] = r.Spec.Scale;
            buf[pos + 15] = (byte)(r.IsFixed ? 0x01 : 0x02);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 21, 2), r.FixedOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos + 23, 2), r.Size);
            pos += 25;
        }

        // If splitTdefAcrossTwoPages is requested, push the column names past byte 4096 by adding dummy real-index slots!
        if (secondPage != 0)
        {
            var realIdxSlots = 340u; // 340 * 12 = 4080 bytes → pushes columns cleanly onto page 2!
            var expanded = new byte[PageSize + PageSize - 8];
            Buffer.BlockCopy(buf, 0, expanded, 0, 0x3F);
            BinaryPrimitives.WriteUInt32LittleEndian(expanded.AsSpan(0x33, 4), realIdxSlots);
            var colStart = 0x3F + (int)realIdxSlots * 12;
            Buffer.BlockCopy(buf, 0x3F, expanded, colStart, resolved.Count * 25);
            pos = colStart + resolved.Count * 25;
            foreach (var r in resolved)
            {
                var nameBytes = Encoding.Unicode.GetBytes(r.Spec.Name);
                BinaryPrimitives.WriteUInt16LittleEndian(expanded.AsSpan(pos, 2), (ushort)nameBytes.Length);
                pos += 2;
                Buffer.BlockCopy(nameBytes, 0, expanded, pos, nameBytes.Length);
                pos += nameBytes.Length;
            }
            Buffer.BlockCopy(expanded, 0, _pages[(int)firstPage], 0, PageSize);
            var page2 = _pages[(int)secondPage];
            page2[0] = 0x02;
            page2[1] = 0x01;
            Buffer.BlockCopy(expanded, PageSize, page2, 8, PageSize - 8);
            return;
        }

        foreach (var r in resolved)
        {
            var nameBytes = Encoding.Unicode.GetBytes(r.Spec.Name);
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(pos, 2), (ushort)nameBytes.Length);
            pos += 2;
            Buffer.BlockCopy(nameBytes, 0, buf, pos, nameBytes.Length);
            pos += nameBytes.Length;
        }

        Buffer.BlockCopy(buf, 0, _pages[(int)firstPage], 0, PageSize);
    }

    private byte[] EncodeRow(TableSpec table, object?[] values, List<uint> lvalPages)
    {
        if (values.Length != table.Columns.Count)
            throw new ArgumentException($"Expected {table.Columns.Count} values for table {table.Name}, got {values.Length}.");

        var fixedSize = table.Columns.Where(c => c.IsFixed).Sum(c => c.Size);
        var fixedBuf = new byte[fixedSize];
        var fixedPos = 0;
        var varChunks = new List<byte[]>();
        var nullMask = new byte[(table.Columns.Count + 7) / 8];

        for (var i = 0; i < table.Columns.Count; i++)
        {
            var col = table.Columns[i];
            var val = values[i];

            if (col.Type == JetDatabase.ColBool)
            {
                if (val is true)
                    nullMask[i >> 3] |= (byte)(1 << (i & 7));
                continue;
            }

            if (val is null)
            {
                if (col.IsFixed)
                    fixedPos += col.Size;
                else
                    varChunks.Add([]);
                continue;
            }

            // Mark NOT NULL in bitmask.
            nullMask[i >> 3] |= (byte)(1 << (i & 7));

            if (col.IsFixed)
            {
                WriteFixedValue(col, val, fixedBuf.AsSpan(fixedPos, col.Size));
                fixedPos += col.Size;
            }
            else
            {
                varChunks.Add(EncodeVariableValue(col, val, lvalPages));
            }
        }

        using var ms = new MemoryStream();
        Span<byte> u16 = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(u16, (ushort)table.Columns.Count);
        ms.Write(u16);
        ms.Write(fixedBuf);

        var varOffsets = new List<ushort>(varChunks.Count + 1);
        foreach (var chunk in varChunks)
        {
            varOffsets.Add((ushort)ms.Position);
            ms.Write(chunk);
        }
        varOffsets.Add((ushort)ms.Position); // EOD

        if (varChunks.Count > 0)
        {
            // Jet 4 variable offset table is stored backwards: EOD first, then var[n-1]..var[0], then varColCount.
            for (var v = varChunks.Count; v >= 0; v--)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(u16, varOffsets[v]);
                ms.Write(u16);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(u16, (ushort)varChunks.Count);
            ms.Write(u16);
        }

        ms.Write(nullMask);
        return ms.ToArray();
    }

    private static void WriteFixedValue(ColumnSpec col, object val, Span<byte> dest)
    {
        switch (col.Type)
        {
            case JetDatabase.ColByte:
                dest[0] = Convert.ToByte(val);
                break;
            case JetDatabase.ColInt16:
                BinaryPrimitives.WriteInt16LittleEndian(dest, Convert.ToInt16(val));
                break;
            case JetDatabase.ColInt32:
                BinaryPrimitives.WriteInt32LittleEndian(dest, Convert.ToInt32(val));
                break;
            case JetDatabase.ColMoney:
                var money = (decimal)val;
                BinaryPrimitives.WriteInt64LittleEndian(dest, decimal.ToInt64(decimal.Round(money * 10000m)));
                break;
            case JetDatabase.ColSingle:
                BinaryPrimitives.WriteSingleLittleEndian(dest, Convert.ToSingle(val));
                break;
            case JetDatabase.ColDouble:
                BinaryPrimitives.WriteDoubleLittleEndian(dest, Convert.ToDouble(val));
                break;
            case JetDatabase.ColDateTime:
                var oa = val is DateTime dt ? dt.ToOADate() : Convert.ToDouble(val);
                BinaryPrimitives.WriteDoubleLittleEndian(dest, oa);
                break;
            case JetDatabase.ColGuid:
                ((Guid)val).TryWriteBytes(dest);
                break;
            case JetDatabase.ColNumeric:
                EncodeNumeric((decimal)val, col.Scale, dest);
                break;
            case JetDatabase.ColBinary:
                var bin = (byte[])val;
                bin.AsSpan(0, Math.Min(bin.Length, dest.Length)).CopyTo(dest);
                break;
            default:
                if (val is byte[] raw)
                    raw.AsSpan(0, Math.Min(raw.Length, dest.Length)).CopyTo(dest);
                break;
        }
    }

    private static void EncodeNumeric(decimal value, byte scale, Span<byte> dest)
    {
        var isNeg = value < 0;
        var scaled = decimal.Abs(value);
        for (var i = 0; i < scale; i++)
            scaled *= 10m;
        var bits = decimal.GetBits(decimal.Truncate(scaled));
        dest[0] = (byte)(isNeg ? 0x80 : 0x00);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(1, 4), 0); // top 32 bits
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(5, 4), (uint)bits[2]); // hi
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(9, 4), (uint)bits[1]); // mid
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(13, 4), (uint)bits[0]); // lo
    }

    private byte[] EncodeVariableValue(ColumnSpec col, object val, List<uint> lvalPages)
    {
        switch (col.Type)
        {
            case JetDatabase.ColText:
                return val switch
                {
                    CompressedText ct => EncodeCompressedUnicode(ct.Text),
                    RawBytes rb => rb.Bytes,
                    string s => Encoding.Unicode.GetBytes(s),
                    _ => throw new ArgumentException($"Unsupported text value {val.GetType()}"),
                };

            case JetDatabase.ColBinary:
                return (byte[])val;

            case JetDatabase.ColMemo:
                return val switch
                {
                    LvalSpec lval => EncodeLval(lval.Data, lval.Kind, lvalPages, lval.ChunkSize),
                    CompressedText ct => EncodeLval(EncodeCompressedUnicode(ct.Text), LvalKind.Inline, lvalPages, 2000),
                    string s => EncodeLval(Encoding.Unicode.GetBytes(s), LvalKind.Inline, lvalPages, 2000),
                    _ => throw new ArgumentException($"Unsupported memo value {val.GetType()}"),
                };

            case JetDatabase.ColOle:
                return val switch
                {
                    LvalSpec lval => EncodeLval(lval.Data, lval.Kind, lvalPages, lval.ChunkSize),
                    byte[] raw => EncodeLval(raw, LvalKind.Inline, lvalPages, 2000),
                    _ => throw new ArgumentException($"Unsupported OLE value {val.GetType()}"),
                };

            default:
                return val as byte[] ?? [];
        }
    }

    private byte[] EncodeLval(byte[] payload, LvalKind kind, List<uint> lvalPages, int chunkSize)
    {
        var desc = new byte[kind == LvalKind.Inline ? 12 + payload.Length : 12];
        var len = (uint)payload.Length;

        switch (kind)
        {
            case LvalKind.Inline:
                BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(0, 4), 0x80000000u | len);
                Buffer.BlockCopy(payload, 0, desc, 12, payload.Length);
                return desc;

            case LvalKind.SinglePage:
                var singlePage = AllocPage();
                WriteLvalPage(_pages[(int)singlePage], [payload]);
                lvalPages.Add(singlePage);
                BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(0, 4), 0x40000000u | len);
                BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(4, 4), (singlePage << 8) | 0u);
                return desc;

            case LvalKind.ChainedPages:
                var chunks = new List<byte[]>();
                for (var offset = 0; offset < payload.Length; offset += chunkSize)
                {
                    var take = Math.Min(chunkSize, payload.Length - offset);
                    chunks.Add(payload.AsSpan(offset, take).ToArray());
                }
                if (chunks.Count == 0)
                    chunks.Add([]);

                var chainPageNums = new uint[chunks.Count];
                for (var i = 0; i < chunks.Count; i++)
                {
                    chainPageNums[i] = AllocPage();
                    lvalPages.Add(chainPageNums[i]);
                }

                for (var i = 0; i < chunks.Count; i++)
                {
                    var nextPage = i + 1 < chunks.Count ? chainPageNums[i + 1] : 0u;
                    var row = new byte[4 + chunks[i].Length];
                    row[0] = 0; // next row index 0
                    row[1] = (byte)(nextPage & 0xFF);
                    row[2] = (byte)((nextPage >> 8) & 0xFF);
                    row[3] = (byte)((nextPage >> 16) & 0xFF);
                    Buffer.BlockCopy(chunks[i], 0, row, 4, chunks[i].Length);
                    WriteLvalPage(_pages[(int)chainPageNums[i]], [row]);
                }

                BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(0, 4), len); // top 2 bits = 00
                BinaryPrimitives.WriteUInt32LittleEndian(desc.AsSpan(4, 4), (chainPageNums[0] << 8) | 0u);
                return desc;

            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    internal static byte[] EncodeCompressedUnicode(string text)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0xFF);
        ms.WriteByte(0xFE);
        var compressed = true;
        foreach (var ch in text)
        {
            if (ch is > (char)0 and <= (char)0xFF)
            {
                if (!compressed)
                {
                    ms.WriteByte(0x00);
                    compressed = true;
                }
                ms.WriteByte((byte)ch);
            }
            else
            {
                if (compressed)
                {
                    ms.WriteByte(0x00);
                    compressed = false;
                }
                ms.WriteByte((byte)(ch & 0xFF));
                ms.WriteByte((byte)(ch >> 8));
            }
        }
        return ms.ToArray();
    }

    private static void InitDataPage(byte[] page, uint tdefPage)
    {
        page[0] = 0x01;
        page[1] = 0x01;
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(4, 4), tdefPage);
    }

    private static void WriteDataPage(byte[] page, uint tdefPage, List<BuiltRow> rows)
    {
        InitDataPage(page, tdefPage);
        WritePageRows(page, rows);
    }

    private static void WriteLvalPage(byte[] page, List<byte[]> rows)
    {
        page[0] = 0x01;
        page[1] = 0x01;
        "LVAL"u8.CopyTo(page.AsSpan(4, 4));
        WritePageRows(page, rows.Select(b => new BuiltRow(b, false, false)).ToList());
    }

    private static void WritePageRows(byte[] page, List<BuiltRow> rows)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(0x0C, 2), (ushort)rows.Count);
        var cursor = PageSize;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            cursor -= r.Bytes.Length;
            if (cursor < 0x0E + rows.Count * 2)
                throw new InvalidOperationException("Rows overflowed a single 4096-byte test data page.");
            Buffer.BlockCopy(r.Bytes, 0, page, cursor, r.Bytes.Length);
            var entry = (ushort)cursor;
            if (r.Deleted)
                entry |= 0x8000;
            if (r.Overflow)
                entry |= 0x4000;
            BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(0x0E + i * 2, 2), entry);
        }
        var freeSpace = (ushort)(cursor - (0x0E + rows.Count * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(2, 2), freeSpace);
    }

    private readonly record struct BuiltRow(byte[] Bytes, bool Deleted, bool Overflow);
    private readonly record struct CatalogRowSpec(int Id, int ParentId, string Name, short Type, int Flags);

    internal sealed record CompressedText(string Text);
    internal sealed record RawBytes(byte[] Bytes);
    internal enum LvalKind { Inline, SinglePage, ChainedPages }
    internal sealed record LvalSpec(byte[] Data, LvalKind Kind, int ChunkSize = 2000);

    internal sealed record ColumnSpec(string Name, byte Type, bool IsFixed, ushort Size, byte Precision = 0, byte Scale = 0);
    internal sealed record RowSpec(object?[] Values, bool IsDeleted = false, bool IsOverflow = false);

    internal sealed class TableSpec(string name, bool useReferenceUsageMap, int maxRowsPerPage, bool splitTdefAcrossTwoPages)
    {
        public string Name { get; } = name;
        public bool UseReferenceUsageMap { get; } = useReferenceUsageMap;
        public int MaxRowsPerPage { get; } = maxRowsPerPage;
        public bool SplitTdefAcrossTwoPages { get; } = splitTdefAcrossTwoPages;
        public List<ColumnSpec> Columns { get; } = [];
        public List<RowSpec> Rows { get; } = [];

        public TableSpec AddColumn(string name, byte type, byte precision = 0, byte scale = 0, ushort? customSize = null, bool? isFixed = null)
        {
            var (defaultFixed, defaultSize) = type switch
            {
                JetDatabase.ColBool => (true, (ushort)0),
                JetDatabase.ColByte => (true, (ushort)1),
                JetDatabase.ColInt16 => (true, (ushort)2),
                JetDatabase.ColInt32 => (true, (ushort)4),
                JetDatabase.ColMoney => (true, (ushort)8),
                JetDatabase.ColSingle => (true, (ushort)4),
                JetDatabase.ColDouble => (true, (ushort)8),
                JetDatabase.ColDateTime => (true, (ushort)8),
                JetDatabase.ColGuid => (true, (ushort)16),
                JetDatabase.ColNumeric => (true, (ushort)17),
                JetDatabase.ColBinary => (false, (ushort)255),
                JetDatabase.ColText => (false, (ushort)510),
                JetDatabase.ColOle => (false, (ushort)0),
                JetDatabase.ColMemo => (false, (ushort)0),
                _ => (true, (ushort)4),
            };
            Columns.Add(new ColumnSpec(name, type, isFixed ?? defaultFixed, customSize ?? defaultSize, precision, scale));
            return this;
        }

        public TableSpec AddRow(params object?[] values)
        {
            Rows.Add(new RowSpec(values));
            return this;
        }

        public TableSpec AddDeletedRow(params object?[] values)
        {
            Rows.Add(new RowSpec(values, IsDeleted: true));
            return this;
        }

        public TableSpec AddOverflowRow(params object?[] values)
        {
            Rows.Add(new RowSpec(values, IsOverflow: true));
            return this;
        }
    }

    internal sealed record TableLayout(
        uint TdefPage,
        uint SecondTdefPage,
        uint[] DataPages,
        uint[] OverflowPages,
        uint[] LvalPages,
        uint UsageMapPage,
        int UsageMapRow);

    internal sealed record BuiltJetDatabase(
        byte[] Bytes,
        Dictionary<string, TableLayout> Tables,
        uint MSysObjectsDataPage);
}
