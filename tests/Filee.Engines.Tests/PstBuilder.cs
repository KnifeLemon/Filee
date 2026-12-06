// Builds small valid Outlook .pst files (Unicode 64-bit and ANSI 32-bit, per [MS-PST]) in memory for tests: header,
// BBT/NBT BTree pages (including multi-page trees), external data blocks (NONE / PERMUTE / CYCLIC), XBLOCK data trees,
// SLBLOCK subnode trees, HN/BTH Property Contexts and Table Contexts, store PC, folders, messages, recipients and
// attachments.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Email;

namespace Filee.Engines.Tests;

internal sealed class PstBuilder
{
    private const uint NidMessageStore = 0x0021;
    private const uint NidRootFolder = 0x0122;
    private const uint NidAttachmentTable = 0x0671;
    private const uint NidRecipientTable = 0x0692;

    public bool IsUnicode { get; init; } = true;
    public byte CryptMethod { get; init; } = PstEncoding.CryptNone;
    public ushort ClientMagic { get; init; } = 0x4D53; // "SM" (PST); 0x4F53 ("SO") for OST
    public ushort? VersionOverride { get; init; }
    public int PasswordHash { get; init; }
    public bool UseIpmSubTree { get; init; } = true;
    public List<FolderSpec> Folders { get; } = [];

    public sealed class FolderSpec(string name)
    {
        public string Name { get; } = name;
        public List<FolderSpec> Subfolders { get; } = [];
        public List<MessageSpec> Messages { get; } = [];
    }

    public sealed class MessageSpec
    {
        public string Subject { get; init; } = "";
        public string SenderName { get; init; } = "";
        public string SenderEmail { get; init; } = "";
        public DateTime SentUtc { get; init; } = new(2026, 10, 1, 9, 30, 0, DateTimeKind.Utc);
        public string? MessageId { get; init; }
        public string? TransportHeaders { get; init; }
        public string? BodyText { get; init; }
        public string? BodyHtml { get; init; }
        public List<(string Name, string Email, int Type)> Recipients { get; } = [];
        public List<(string FileName, byte[] Data, string MimeType, string? ContentId)> Attachments { get; } = [];
    }

    public sealed record BuiltPst(byte[] Bytes, int NbtRootOffset, int BbtRootOffset);

    /// <summary>Builds a standard sample mailbox with 2 top folders (1 nested) and 3 messages (text, HTML+attachment, nested).</summary>
    public static PstBuilder CreateSample(byte cryptMethod = PstEncoding.CryptNone, bool isUnicode = true)
    {
        var builder = new PstBuilder { CryptMethod = cryptMethod, IsUnicode = isUnicode };

        var inbox = new FolderSpec("Inbox");
        inbox.Messages.Add(new MessageSpec
        {
            Subject = "Welcome aboard",
            SenderName = "Alice",
            SenderEmail = "alice@example.com",
            SentUtc = new DateTime(2026, 10, 1, 9, 30, 0, DateTimeKind.Utc),
            MessageId = "<msg-1@example.com>",
            BodyText = "Hello team,\r\nWelcome to the project.",
            Recipients = { ("Bob", "bob@example.com", 1), ("Carol", "carol@example.com", 2) },
        });
        inbox.Messages.Add(new MessageSpec
        {
            Subject = "Quarterly report",
            SenderName = "Dana",
            SenderEmail = "dana@example.com",
            SentUtc = new DateTime(2026, 10, 2, 14, 15, 0, DateTimeKind.Utc),
            MessageId = "<msg-2@example.com>",
            BodyText = "See attached PDF.",
            BodyHtml = "<html><body><p>See <b>attached</b> PDF.</p></body></html>",
            Recipients = { ("Bob", "bob@example.com", 1) },
            Attachments = { ("report.pdf", Encoding.ASCII.GetBytes("%PDF-1.4 sample"), "application/pdf", null) },
        });

        var work = new FolderSpec("Work");
        var alpha = new FolderSpec("Alpha");
        alpha.Messages.Add(new MessageSpec
        {
            Subject = "Nested update",
            SenderName = "Eve",
            SenderEmail = "eve@example.com",
            SentUtc = new DateTime(2026, 10, 3, 8, 0, 0, DateTimeKind.Utc),
            TransportHeaders = "Message-ID: <msg-3@example.com>\r\nIn-Reply-To: <msg-1@example.com>\r\n",
            BodyText = "Update from nested folder.",
            Recipients = { ("Bob", "bob@example.com", 1) },
        });
        work.Subfolders.Add(alpha);

        builder.Folders.Add(inbox);
        builder.Folders.Add(work);
        return builder;
    }

    public BuiltPst Build()
    {
        var writer = new Writer(IsUnicode, CryptMethod, ClientMagic, VersionOverride);

        // Allocate folder NIDs cleanly: root 0x0122, optional IPM subtree 0x8022, then folders/messages.
        uint nextFolderIndex = 0x401;
        uint nextMessageIndex = 0x1001;

        uint AllocFolderNid() => (nextFolderIndex++ << 5) | 0x02u;
        uint AllocMessageNid() => (nextMessageIndex++ << 5) | 0x04u;

        uint ipmNid = UseIpmSubTree ? AllocFolderNid() : 0;

        // Message Store PC (NID 0x0021).
        var storeProps = new List<(ushort Id, ushort Type, byte[] Data)>
        {
            (0x3001, StrType(), EncodeString("Personal Folders")),
            (0x67FF, MapiType.Int32, Int32Bytes(PasswordHash)),
        };
        if (UseIpmSubTree)
        {
            var entryId = new byte[24];
            BinaryPrimitives.WriteUInt32LittleEndian(entryId.AsSpan(20), ipmNid);
            storeProps.Add((0x35E0, MapiType.Binary, entryId));
        }
        var storeData = writer.WritePropertyContext(storeProps, subnodes: null);
        writer.AddNode(NidMessageStore, storeData.BidData, storeData.BidSub, 0);

        if (UseIpmSubTree)
        {
            var topChildNids = new List<uint>();
            foreach (var folder in Folders)
                topChildNids.Add(WriteFolderTree(writer, folder, ipmNid, AllocFolderNid, AllocMessageNid));

            WriteFolderNode(writer, ipmNid, NidRootFolder, "Top of Personal Folders", topChildNids, []);
            WriteFolderNode(writer, NidRootFolder, NidRootFolder, "", [ipmNid], []);
        }
        else
        {
            var topChildNids = new List<uint>();
            foreach (var folder in Folders)
                topChildNids.Add(WriteFolderTree(writer, folder, NidRootFolder, AllocFolderNid, AllocMessageNid));

            WriteFolderNode(writer, NidRootFolder, NidRootFolder, "", topChildNids, []);
        }

        return writer.Finish();
    }

    private uint WriteFolderTree(
        Writer writer,
        FolderSpec folder,
        uint parentNid,
        Func<uint> allocFolderNid,
        Func<uint> allocMessageNid)
    {
        var nid = allocFolderNid();

        var childFolderNids = new List<uint>();
        foreach (var sub in folder.Subfolders)
            childFolderNids.Add(WriteFolderTree(writer, sub, nid, allocFolderNid, allocMessageNid));

        var messageNids = new List<uint>();
        foreach (var msg in folder.Messages)
        {
            var msgNid = allocMessageNid();
            WriteMessageNode(writer, msgNid, nid, msg);
            messageNids.Add(msgNid);
        }

        WriteFolderNode(writer, nid, parentNid, folder.Name, childFolderNids, messageNids);
        return nid;
    }

    private void WriteFolderNode(
        Writer writer,
        uint folderNid,
        uint parentNid,
        string displayName,
        List<uint> childFolderNids,
        List<uint> messageNids)
    {
        var pc = writer.WritePropertyContext(
            [(0x3001, StrType(), EncodeString(displayName))],
            subnodes: null);
        writer.AddNode(folderNid, pc.BidData, pc.BidSub, parentNid);

        // Hierarchy table: (nid & ~0x1F) | 0x0D
        var hierNid = (folderNid & ~0x1Fu) | 0x0Du;
        var hierRows = childFolderNids.Select(id => (id, new List<(ushort, ushort, byte[])> { (0x67F2, MapiType.Int32, UInt32Bytes(id)) })).ToList();
        var hierTc = writer.WriteTableContext([(0x67F2, MapiType.Int32)], hierRows);
        writer.AddNode(hierNid, hierTc.BidData, hierTc.BidSub, folderNid);

        // Contents table: (nid & ~0x1F) | 0x0E
        var contNid = (folderNid & ~0x1Fu) | 0x0Eu;
        var contRows = messageNids.Select(id => (id, new List<(ushort, ushort, byte[])> { (0x67F2, MapiType.Int32, UInt32Bytes(id)) })).ToList();
        var contTc = writer.WriteTableContext([(0x67F2, MapiType.Int32)], contRows);
        writer.AddNode(contNid, contTc.BidData, contTc.BidSub, folderNid);
    }

    private void WriteMessageNode(Writer writer, uint messageNid, uint folderNid, MessageSpec msg)
    {
        var subnodes = new List<PstSubnodeEntry>();
        var props = new List<(ushort Id, ushort Type, byte[] Data)>
        {
            (0x001A, StrType(), EncodeString("IPM.Note")),
            (0x0037, StrType(), EncodeString(msg.Subject)),
            (0x0C1A, StrType(), EncodeString(msg.SenderName)),
            (0x0C1F, StrType(), EncodeString(msg.SenderEmail)),
            (0x5D01, StrType(), EncodeString(msg.SenderEmail)),
            (0x0039, MapiType.Time, Int64Bytes(msg.SentUtc.ToFileTimeUtc())),
            (0x3FDE, MapiType.Int32, Int32Bytes(65001)),
        };

        if (msg.MessageId is not null)
            props.Add((0x1035, StrType(), EncodeString(msg.MessageId)));
        if (msg.TransportHeaders is not null)
            props.Add((0x007D, StrType(), EncodeString(msg.TransportHeaders)));
        if (msg.BodyText is not null)
            props.Add((0x1000, StrType(), EncodeString(msg.BodyText)));
        if (msg.BodyHtml is not null)
            props.Add((0x1013, MapiType.Binary, Encoding.UTF8.GetBytes(msg.BodyHtml)));

        if (msg.Recipients.Count > 0)
        {
            var recipCols = new List<(ushort Id, ushort Type)>
            {
                (0x0C15, MapiType.Int32),
                (0x3001, StrType()),
                (0x39FE, StrType()),
            };
            var recipRows = new List<(uint RowId, List<(ushort Id, ushort Type, byte[] Data)>)>();
            for (var i = 0; i < msg.Recipients.Count; i++)
            {
                var (name, email, type) = msg.Recipients[i];
                recipRows.Add(((uint)i,
                [
                    (0x0C15, MapiType.Int32, Int32Bytes(type)),
                    (0x3001, StrType(), EncodeString(name)),
                    (0x39FE, StrType(), EncodeString(email)),
                ]));
            }
            var recipTc = writer.WriteTableContext(recipCols, recipRows);
            subnodes.Add(new PstSubnodeEntry(NidRecipientTable, recipTc.BidData, recipTc.BidSub));
        }

        if (msg.Attachments.Count > 0)
        {
            var attRows = new List<(uint RowId, List<(ushort Id, ushort Type, byte[] Data)>)>();
            for (var i = 0; i < msg.Attachments.Count; i++)
            {
                var (fileName, data, mimeType, contentId) = msg.Attachments[i];
                var attNid = ((uint)(0x800 + i) << 5) | 0x05u; // NID_TYPE_ATTACHMENT
                var attProps = new List<(ushort Id, ushort Type, byte[] Data)>
                {
                    (0x3705, MapiType.Int32, Int32Bytes(1)), // ATTACH_BY_VALUE
                    (0x3701, MapiType.Binary, data),
                    (0x3707, StrType(), EncodeString(fileName)),
                    (0x370E, StrType(), EncodeString(mimeType)),
                };
                if (contentId is not null)
                    attProps.Add((0x3712, StrType(), EncodeString(contentId)));

                var attPc = writer.WritePropertyContext(attProps, subnodes: null);
                subnodes.Add(new PstSubnodeEntry(attNid, attPc.BidData, attPc.BidSub));
                attRows.Add((attNid, [(0x67F2, MapiType.Int32, UInt32Bytes(attNid))]));
            }
            var attTc = writer.WriteTableContext([(0x67F2, MapiType.Int32)], attRows);
            subnodes.Add(new PstSubnodeEntry(NidAttachmentTable, attTc.BidData, attTc.BidSub));
        }

        var msgPc = writer.WritePropertyContext(props, subnodes);
        writer.AddNode(messageNid, msgPc.BidData, msgPc.BidSub, folderNid);
    }

    private ushort StrType() => IsUnicode ? MapiType.String : MapiType.String8;

    private byte[] EncodeString(string value) =>
        IsUnicode ? Encoding.Unicode.GetBytes(value) : Encoding.UTF8.GetBytes(value);

    private static byte[] Int32Bytes(int value)
    {
        var buf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        return buf;
    }

    private static byte[] UInt32Bytes(uint value)
    {
        var buf = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        return buf;
    }

    private static byte[] Int64Bytes(long value)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, value);
        return buf;
    }

    private sealed class Writer
    {
        private readonly bool _isUnicode;
        private readonly byte _cryptMethod;
        private readonly ushort _clientMagic;
        private readonly ushort? _versionOverride;
        private readonly MemoryStream _stream = new();
        private readonly List<PstBlockEntry> _blocks = [];
        private readonly List<PstNodeEntry> _nodes = [];
        private ulong _nextBid = 4; // BIDs increment by 4; bit 1 (0x02) marks internal blocks

        public Writer(bool isUnicode, byte cryptMethod, ushort clientMagic, ushort? versionOverride)
        {
            _isUnicode = isUnicode;
            _cryptMethod = cryptMethod;
            _clientMagic = clientMagic;
            _versionOverride = versionOverride;
            // Reserve 1024 bytes for the header (page-aligned at 0x400).
            _stream.Write(new byte[1024]);
        }

        public void AddNode(uint nid, ulong bidData, ulong bidSub, uint nidParent) =>
            _nodes.Add(new PstNodeEntry(nid, bidData, bidSub, nidParent));

        public ulong WriteExternalBlock(byte[] data)
        {
            var bid = _nextBid;
            _nextBid += 4;
            var encoded = (byte[])data.Clone();
            PstEncoding.Encode(encoded, _cryptMethod, bid);
            var offset = WriteAlignedBlock(encoded);
            _blocks.Add(new PstBlockEntry(bid, offset, (ushort)data.Length));
            return bid;
        }

        public ulong WriteInternalBlock(byte[] data)
        {
            var bid = _nextBid | 0x02UL;
            _nextBid += 4;
            var offset = WriteAlignedBlock(data);
            _blocks.Add(new PstBlockEntry(bid, offset, (ushort)data.Length));
            return bid;
        }

        public ulong WriteSubnodeBlock(List<PstSubnodeEntry> subnodes)
        {
            if (subnodes.Count == 0)
                return 0;

            var headerSize = _isUnicode ? 8 : 4;
            var entrySize = _isUnicode ? 24 : 12;
            var buf = new byte[headerSize + subnodes.Count * entrySize];
            buf[0] = 0x02; // SLBLOCK
            buf[1] = 0x00; // cLevel = 0
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2), (ushort)subnodes.Count);

            for (var i = 0; i < subnodes.Count; i++)
            {
                var pos = headerSize + i * entrySize;
                if (_isUnicode)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(pos), subnodes[i].Nid);
                    BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(pos + 8), subnodes[i].BidData);
                    BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(pos + 16), subnodes[i].BidSub);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos), subnodes[i].Nid);
                    BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos + 4), (uint)subnodes[i].BidData);
                    BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos + 8), (uint)subnodes[i].BidSub);
                }
            }

            return WriteInternalBlock(buf);
        }

        public (ulong BidData, ulong BidSub) WritePropertyContext(
            List<(ushort Id, ushort Type, byte[] Data)> properties,
            List<PstSubnodeEntry>? subnodes)
        {
            var allSubnodes = subnodes is null ? new List<PstSubnodeEntry>() : [.. subnodes];
            var heap = new HeapBuilder(PstHeap.ClientPropertyContext);
            uint nextSubNid = 0x10010; // subnode NID with type != 0 (0x10)

            var leafBytes = new byte[properties.Count * 8];
            for (var i = 0; i < properties.Count; i++)
            {
                var (id, type, data) = properties[i];
                var pos = i * 8;
                BinaryPrimitives.WriteUInt16LittleEndian(leafBytes.AsSpan(pos), id);
                BinaryPrimitives.WriteUInt16LittleEndian(leafBytes.AsSpan(pos + 2), type);

                if (MapiType.IsInlineInPc(type))
                {
                    var inline = new byte[4];
                    Buffer.BlockCopy(data, 0, inline, 0, Math.Min(4, data.Length));
                    Buffer.BlockCopy(inline, 0, leafBytes, pos + 4, 4);
                }
                else if (data.Length == 0)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(leafBytes.AsSpan(pos + 4), 0);
                }
                else if (data.Length <= 3500)
                {
                    var hid = heap.AddItem(data);
                    BinaryPrimitives.WriteUInt32LittleEndian(leafBytes.AsSpan(pos + 4), hid);
                }
                else
                {
                    // Store large values in a subnode (using XBLOCK if > 8000 bytes).
                    var subNid = (nextSubNid++ << 5) | 0x01u;
                    var dataBid = WriteDataTree(data);
                    allSubnodes.Add(new PstSubnodeEntry(subNid, dataBid, 0));
                    BinaryPrimitives.WriteUInt32LittleEndian(leafBytes.AsSpan(pos + 4), subNid);
                }
            }

            var hidLeaf = leafBytes.Length > 0 ? heap.AddItem(leafBytes) : 0u;
            var bthHeader = new byte[8];
            bthHeader[0] = 0xB5;
            bthHeader[1] = 2; // cbKey
            bthHeader[2] = 6; // cbEnt
            bthHeader[3] = 0; // bIdxLevels
            BinaryPrimitives.WriteUInt32LittleEndian(bthHeader.AsSpan(4), hidLeaf);
            var hidRoot = heap.AddItem(bthHeader);

            var blockBytes = heap.Finish(hidRoot);
            var bidData = WriteExternalBlock(blockBytes);
            var bidSub = WriteSubnodeBlock(allSubnodes);
            return (bidData, bidSub);
        }

        public (ulong BidData, ulong BidSub) WriteTableContext(
            List<(ushort Id, ushort Type)> columns,
            List<(uint RowId, List<(ushort Id, ushort Type, byte[] Data)> Values)> rows)
        {
            var heap = new HeapBuilder(PstHeap.ClientTableContext);

            // Lay out columns: each column gets 4 bytes (inline Int32 or HNID) or 8 bytes (Time), followed by CEB.
            var colDefs = new (ushort Id, ushort Type, ushort Offset, byte Size, byte Bit)[columns.Count];
            ushort cursor = 0;
            for (var i = 0; i < columns.Count; i++)
            {
                var (id, type) = columns[i];
                byte size = type == MapiType.Time ? (byte)8 : (byte)4;
                colDefs[i] = (id, type, cursor, size, (byte)i);
                cursor += size;
            }
            var cebOffset = cursor;
            var cebSize = (ushort)((columns.Count + 7) / 8);
            var rowSize = (ushort)(cebOffset + cebSize);

            var rowMatrix = new byte[rows.Count * rowSize];
            var rowIndexLeaf = new byte[rows.Count * 8];
            for (var r = 0; r < rows.Count; r++)
            {
                var (rowId, values) = rows[r];
                BinaryPrimitives.WriteUInt32LittleEndian(rowIndexLeaf.AsSpan(r * 8), rowId);
                BinaryPrimitives.WriteUInt32LittleEndian(rowIndexLeaf.AsSpan(r * 8 + 4), (uint)r);

                var rowSpan = rowMatrix.AsSpan(r * rowSize, rowSize);
                foreach (var col in colDefs)
                {
                    var match = values.FirstOrDefault(v => v.Id == col.Id);
                    if (match.Data is null)
                        continue;

                    // Mark CEB bit (MSB-first).
                    rowSpan[cebOffset + (col.Bit / 8)] |= (byte)(1 << (7 - (col.Bit % 8)));

                    if (MapiType.IsInlineInTc(col.Type))
                    {
                        match.Data.AsSpan(0, Math.Min(col.Size, match.Data.Length)).CopyTo(rowSpan.Slice(col.Offset, col.Size));
                    }
                    else
                    {
                        var hid = match.Data.Length > 0 ? heap.AddItem(match.Data) : 0u;
                        BinaryPrimitives.WriteUInt32LittleEndian(rowSpan.Slice(col.Offset, 4), hid);
                    }
                }
            }

            var hidRows = rowMatrix.Length > 0 ? heap.AddItem(rowMatrix) : 0u;
            var hidIndexLeaf = rowIndexLeaf.Length > 0 ? heap.AddItem(rowIndexLeaf) : 0u;
            var bthHeader = new byte[8];
            bthHeader[0] = 0xB5;
            bthHeader[1] = 4; // cbKey = dwRowID
            bthHeader[2] = 4; // cbEnt = dwRowIndex
            bthHeader[3] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(bthHeader.AsSpan(4), hidIndexLeaf);
            var hidRowIndex = heap.AddItem(bthHeader);

            var tcInfo = new byte[22 + colDefs.Length * 8];
            tcInfo[0] = PstHeap.ClientTableContext;
            tcInfo[1] = (byte)colDefs.Length;
            BinaryPrimitives.WriteUInt16LittleEndian(tcInfo.AsSpan(2), cebOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(tcInfo.AsSpan(4), cebOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(tcInfo.AsSpan(6), cebOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(tcInfo.AsSpan(8), rowSize);
            BinaryPrimitives.WriteUInt32LittleEndian(tcInfo.AsSpan(10), hidRowIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(tcInfo.AsSpan(14), hidRows);
            for (var i = 0; i < colDefs.Length; i++)
            {
                var pos = 22 + i * 8;
                var tag = ((uint)colDefs[i].Id << 16) | colDefs[i].Type;
                BinaryPrimitives.WriteUInt32LittleEndian(tcInfo.AsSpan(pos), tag);
                BinaryPrimitives.WriteUInt16LittleEndian(tcInfo.AsSpan(pos + 4), colDefs[i].Offset);
                tcInfo[pos + 6] = colDefs[i].Size;
                tcInfo[pos + 7] = colDefs[i].Bit;
            }
            var hidUserRoot = heap.AddItem(tcInfo);

            var bidData = WriteExternalBlock(heap.Finish(hidUserRoot));
            return (bidData, 0);
        }

        private ulong WriteDataTree(byte[] data)
        {
            if (data.Length <= 8000)
                return WriteExternalBlock(data);

            var chunkBids = new List<ulong>();
            for (var off = 0; off < data.Length; off += 8000)
            {
                var len = Math.Min(8000, data.Length - off);
                chunkBids.Add(WriteExternalBlock(data.AsSpan(off, len).ToArray()));
            }

            var bidSize = _isUnicode ? 8 : 4;
            var xblock = new byte[8 + chunkBids.Count * bidSize];
            xblock[0] = 0x01; // XBLOCK
            xblock[1] = 0x01; // cLevel = 1
            BinaryPrimitives.WriteUInt16LittleEndian(xblock.AsSpan(2), (ushort)chunkBids.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(xblock.AsSpan(4), (uint)data.Length);
            for (var i = 0; i < chunkBids.Count; i++)
            {
                if (_isUnicode)
                    BinaryPrimitives.WriteUInt64LittleEndian(xblock.AsSpan(8 + i * 8), chunkBids[i]);
                else
                    BinaryPrimitives.WriteUInt32LittleEndian(xblock.AsSpan(8 + i * 4), (uint)chunkBids[i]);
            }
            return WriteInternalBlock(xblock);
        }

        private ulong WriteAlignedBlock(byte[] data)
        {
            AlignTo(64);
            var offset = (ulong)_stream.Position;
            _stream.Write(data);
            var trailerSize = _isUnicode ? 16 : 12;
            var total = data.Length + trailerSize;
            var padded = (total + 63) & ~63;
            _stream.Write(new byte[padded - data.Length]);
            return offset;
        }

        private void AlignTo(int alignment)
        {
            var rem = (int)(_stream.Position % alignment);
            if (rem != 0)
                _stream.Write(new byte[alignment - rem]);
        }

        public BuiltPst Finish()
        {
            var bbtRoot = WriteBTree(isNbt: false);
            var nbtRoot = WriteBTree(isNbt: true);

            var bytes = _stream.ToArray();
            var span = bytes.AsSpan();

            // Write [MS-PST] HEADER
            BinaryPrimitives.WriteUInt32LittleEndian(span, 0x4E444221u); // "!BDN"
            BinaryPrimitives.WriteUInt16LittleEndian(span[8..], _clientMagic);
            BinaryPrimitives.WriteUInt16LittleEndian(span[10..], _versionOverride ?? (_isUnicode ? (ushort)23 : (ushort)14));
            BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 19);
            span[14] = 0x01;
            span[15] = 0x01;

            if (_isUnicode)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(span[0xB8..], (ulong)bytes.Length);
                BinaryPrimitives.WriteUInt64LittleEndian(span[0xD8..], 1); // BREFNBT.bid
                BinaryPrimitives.WriteUInt64LittleEndian(span[0xE0..], (ulong)nbtRoot);
                BinaryPrimitives.WriteUInt64LittleEndian(span[0xE8..], 2); // BREFBBT.bid
                BinaryPrimitives.WriteUInt64LittleEndian(span[0xF0..], (ulong)bbtRoot);
                span[0x200] = 0x80; // bSentinel
                span[0x201] = _cryptMethod;
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span[0xA8..], (uint)bytes.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(span[0xB8..], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(span[0xBC..], (uint)nbtRoot);
                BinaryPrimitives.WriteUInt32LittleEndian(span[0xC0..], 2);
                BinaryPrimitives.WriteUInt32LittleEndian(span[0xC4..], (uint)bbtRoot);
                span[0x1CC] = 0x80;
                span[0x1CD] = _cryptMethod;
            }

            return new BuiltPst(bytes, nbtRoot, bbtRoot);
        }

        private int WriteBTree(bool isNbt)
        {
            var entriesArea = _isUnicode ? 488 : 496;
            byte ptype = isNbt ? (byte)0x81 : (byte)0x80;
            int leafEntrySize = isNbt
                ? (_isUnicode ? 32 : 16)
                : (_isUnicode ? 24 : 12);
            var maxLeafEntries = entriesArea / leafEntrySize;

            var leafPages = new List<(ulong Key, int Offset)>();
            if (isNbt)
            {
                var sorted = _nodes.OrderBy(n => n.Nid).ToList();
                if (sorted.Count == 0)
                {
                    leafPages.Add((0, WritePage(ptype, 0, (byte)leafEntrySize, 0, [])));
                }
                else
                {
                    for (var i = 0; i < sorted.Count; i += maxLeafEntries)
                    {
                        var slice = sorted.GetRange(i, Math.Min(maxLeafEntries, sorted.Count - i));
                        var body = new byte[slice.Count * leafEntrySize];
                        for (var j = 0; j < slice.Count; j++)
                        {
                            var pos = j * leafEntrySize;
                            if (_isUnicode)
                            {
                                BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos), slice[j].Nid);
                                BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos + 8), slice[j].BidData);
                                BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos + 16), slice[j].BidSub);
                                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos + 24), slice[j].NidParent);
                            }
                            else
                            {
                                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos), slice[j].Nid);
                                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos + 4), (uint)slice[j].BidData);
                                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos + 8), (uint)slice[j].BidSub);
                                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos + 12), slice[j].NidParent);
                            }
                        }
                        leafPages.Add((slice[0].Nid, WritePage(ptype, (byte)slice.Count, (byte)leafEntrySize, 0, body)));
                    }
                }
            }
            else
            {
                var sorted = _blocks.OrderBy(b => b.Bid).ToList();
                if (sorted.Count == 0)
                {
                    leafPages.Add((0, WritePage(ptype, 0, (byte)leafEntrySize, 0, [])));
                }
                else
                {
                    for (var i = 0; i < sorted.Count; i += maxLeafEntries)
                    {
                        var slice = sorted.GetRange(i, Math.Min(maxLeafEntries, sorted.Count - i));
                        var body = new byte[slice.Count * leafEntrySize];
                        for (var j = 0; j < slice.Count; j++)
                        {
                            var pos = j * leafEntrySize;
                            if (_isUnicode)
                            {
                                BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos), slice[j].Bid);
                                BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos + 8), slice[j].Offset);
                                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(pos + 16), slice[j].Size);
                                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(pos + 18), 2);
                            }
                            else
                            {
                                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos), (uint)slice[j].Bid);
                                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos + 4), (uint)slice[j].Offset);
                                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(pos + 8), slice[j].Size);
                                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(pos + 10), 2);
                            }
                        }
                        leafPages.Add((slice[0].Bid, WritePage(ptype, (byte)slice.Count, (byte)leafEntrySize, 0, body)));
                    }
                }
            }

            // Wrap into intermediate pages if more than one leaf page was needed.
            var current = leafPages;
            var branchEntrySize = _isUnicode ? 24 : 12;
            var maxBranchEntries = entriesArea / branchEntrySize;
            byte level = 1;
            while (current.Count > 1)
            {
                var next = new List<(ulong Key, int Offset)>();
                for (var i = 0; i < current.Count; i += maxBranchEntries)
                {
                    var slice = current.GetRange(i, Math.Min(maxBranchEntries, current.Count - i));
                    var body = new byte[slice.Count * branchEntrySize];
                    for (var j = 0; j < slice.Count; j++)
                    {
                        var pos = j * branchEntrySize;
                        if (_isUnicode)
                        {
                            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos), slice[j].Key);
                            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos + 8), (ulong)(j + 1));
                            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(pos + 16), (ulong)slice[j].Offset);
                        }
                        else
                        {
                            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos), (uint)slice[j].Key);
                            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos + 4), (uint)(j + 1));
                            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos + 8), (uint)slice[j].Offset);
                        }
                    }
                    next.Add((slice[0].Key, WritePage(ptype, (byte)slice.Count, (byte)branchEntrySize, level, body)));
                }
                current = next;
                level++;
            }

            return current[0].Offset;
        }

        private int WritePage(byte ptype, byte cEnt, byte cbEnt, byte cLevel, byte[] entries)
        {
            AlignTo(512);
            var offset = (int)_stream.Position;
            var page = new byte[512];
            Buffer.BlockCopy(entries, 0, page, 0, entries.Length);

            var metaOffset = _isUnicode ? 488 : 496;
            page[metaOffset] = cEnt;
            page[metaOffset + 1] = (byte)(metaOffset / cbEnt);
            page[metaOffset + 2] = cbEnt;
            page[metaOffset + 3] = cLevel;

            var trailerOffset = _isUnicode ? 496 : 500;
            page[trailerOffset] = ptype;
            page[trailerOffset + 1] = ptype;

            _stream.Write(page);
            return offset;
        }
    }

    private sealed class HeapBuilder(byte clientSig)
    {
        private readonly List<byte[]> _items = [];

        public uint AddItem(byte[] data)
        {
            _items.Add(data);
            // 1-based HID index shifted left by 5; block 0 -> upper 16 bits are 0.
            return (uint)(_items.Count << 5);
        }

        public byte[] Finish(uint hidUserRoot)
        {
            var offsets = new ushort[_items.Count + 1];
            var cursor = 12; // HNHDR is 12 bytes
            for (var i = 0; i < _items.Count; i++)
            {
                offsets[i] = (ushort)cursor;
                cursor += _items[i].Length;
            }
            offsets[_items.Count] = (ushort)cursor;
            var ibHnpm = (ushort)cursor;
            var pageMapSize = 4 + offsets.Length * 2;
            var block = new byte[ibHnpm + pageMapSize];

            BinaryPrimitives.WriteUInt16LittleEndian(block, ibHnpm);
            block[2] = 0xEC; // HN signature
            block[3] = clientSig;
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), hidUserRoot);

            for (var i = 0; i < _items.Count; i++)
                Buffer.BlockCopy(_items[i], 0, block, offsets[i], _items[i].Length);

            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(ibHnpm), (ushort)_items.Count);
            for (var i = 0; i < offsets.Length; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(ibHnpm + 4 + i * 2), offsets[i]);

            return block;
        }
    }
}
