// Outlook mailbox (.pst and .ost) reader and exporter per [MS-PST]: validates the header and message store (refusing
// unsupported versions/encryption and password-protected stores), walks the folder hierarchy and contents tables, reads
// message, recipient and attachment properties into Filee's shared MAPI → MIME builder (OutlookMessage), and exports
// one .eml file per message in its folder tree as a ZIP or an extracted folder.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Core.Web;
using Filee.Engines.Archives;
using MimeKit;

namespace Filee.Engines.Email;

/// <summary>Reads an Outlook .pst or .ost mailbox and exports its messages as .eml files in their original folder layout.</summary>
internal sealed class PstFile : IDisposable
{
    private const uint NidMessageStore = 0x0021;
    private const uint NidRootFolder = 0x0122;
    private const uint NidAttachmentTable = 0x0671;
    private const uint NidRecipientTable = 0x0692;

    private const uint NidTypeMask = 0x1F;
    private const uint NidTypeNormalFolder = 0x02;
    private const uint NidTypeNormalMessage = 0x04;
    private const uint NidTypeHierarchyTable = 0x0D;
    private const uint NidTypeContentsTable = 0x0E;

    // MAPI property IDs ([MS-OXPROPS] / [MS-PST]).
    private const ushort PidTagSubject = 0x0037;
    private const ushort PidTagClientSubmitTime = 0x0039;
    private const ushort PidTagSentRepresentingName = 0x0042;
    private const ushort PidTagSentRepresentingEmailAddress = 0x0065;
    private const ushort PidTagTransportMessageHeaders = 0x007D;
    private const ushort PidTagRecipientType = 0x0C15;
    private const ushort PidTagSenderName = 0x0C1A;
    private const ushort PidTagSenderEmailAddress = 0x0C1F;
    private const ushort PidTagMessageDeliveryTime = 0x0E06;
    private const ushort PidTagBody = 0x1000;
    private const ushort PidTagHtml = 0x1013;
    private const ushort PidTagInternetMessageId = 0x1035;
    private const ushort PidTagDisplayName = 0x3001;
    private const ushort PidTagEmailAddress = 0x3003;
    private const ushort PidTagCreationTime = 0x3007;
    private const ushort PidTagIpmSubTreeEntryId = 0x35E0;
    private const ushort PidTagAttachDataBinary = 0x3701;
    private const ushort PidTagAttachFilename = 0x3704;
    private const ushort PidTagAttachMethod = 0x3705;
    private const ushort PidTagAttachLongFilename = 0x3707;
    private const ushort PidTagAttachMimeTag = 0x370E;
    private const ushort PidTagAttachContentId = 0x3712;
    private const ushort PidTagSmtpAddress = 0x39FE;
    private const ushort PidTagInternetCodepage = 0x3FDE;
    private const ushort PidTagMessageCodepage = 0x3FFD;
    private const ushort PidTagSenderSmtpAddress = 0x5D01;
    private const ushort PidTagSentRepresentingSmtpAddress = 0x5D02;
    private const ushort PidTagLtpRowId = 0x67F2;
    private const ushort PidTagPstPassword = 0x67FF;

    private const int AttachByValue = 1;
    private const int AttachEmbeddedMessage = 5;

    private static readonly HashSet<string> WrapperFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Top of Personal Folders",
        "Top of Outlook data file",
        "Top of Information Store",
        "IPM_SUBTREE",
        "Root - Mailbox",
    };

    static PstFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private readonly PstNdb _ndb;
    private readonly uint _startFolderNid;
    private readonly int _storeCodePage;

    internal long FileReadBytes => _ndb.FileReadBytes;

    private PstFile(PstNdb ndb, uint startFolderNid, int storeCodePage)
    {
        _ndb = ndb;
        _startFolderNid = startFolderNid;
        _storeCodePage = storeCodePage;
    }

    public static PstFile Open(string path, PstLimits? limits = null, CancellationToken cancellationToken = default)
    {
        var ndb = PstNdb.Open(path, limits, cancellationToken);
        try
        {
            return Initialize(ndb, cancellationToken);
        }
        catch
        {
            ndb.Dispose();
            throw;
        }
    }

    public static PstFile Open(Stream stream, bool ownsStream = false, PstLimits? limits = null, CancellationToken cancellationToken = default)
    {
        var ndb = PstNdb.Open(stream, ownsStream, limits, cancellationToken);
        try
        {
            return Initialize(ndb, cancellationToken);
        }
        catch
        {
            ndb.Dispose();
            throw;
        }
    }

    private static PstFile Initialize(PstNdb ndb, CancellationToken cancellationToken)
    {
        var defaultCodePage = ndb.IsUnicode ? 65001 : 1252;
        var storeCodePage = defaultCodePage;
        uint ipmSubTreeNid = 0;
        if (ndb.TryGetNode(NidMessageStore, out var storeNode) && storeNode.BidData != 0)
        {
            var storeSubnodes = ndb.ReadSubnodes(storeNode.BidSub, cancellationToken);
            var storePc = PstLtp.ReadPropertyContext(ndb, storeNode.BidData, storeSubnodes, cancellationToken);

            // OST stores write -1 here as a no-password marker; a real CRC-32 hash still means a locked store.
            if (storePc.GetInt32(PidTagPstPassword) is { } passwordHash && passwordHash != 0
                && !(ndb.IsOst && passwordHash == -1))
                throw new ConversionRefusedException("error.pst_password_protected");

            storeCodePage = ResolveCodePage(storePc, defaultCodePage);

            if (storePc.GetBinary(PidTagIpmSubTreeEntryId) is { Length: >= 24 } entryId)
                ipmSubTreeNid = BinaryPrimitives.ReadUInt32LittleEndian(entryId.AsSpan(20, 4));
        }

        uint startFolderNid;
        if (ipmSubTreeNid != 0 && (ipmSubTreeNid & NidTypeMask) == NidTypeNormalFolder && ndb.TryGetNode(ipmSubTreeNid, out _))
        {
            startFolderNid = ipmSubTreeNid;
        }
        else if (ndb.TryGetNode(NidRootFolder, out _))
        {
            startFolderNid = NidRootFolder;
        }
        else
        {
            throw new ConversionRefusedException("error.pst_invalid", "root folder");
        }

        return new PstFile(ndb, startFolderNid, storeCodePage);
    }

    public void Dispose() => _ndb.Dispose();

    /// <summary>Plans every exportable message in the mailbox with its sanitized relative folder segments and message NID.</summary>
    internal List<PlannedMessage> PlanMessages(CancellationToken cancellationToken)
    {
        var planned = new List<PlannedMessage>();
        var visitedFolders = new HashSet<uint>();
        var folderCount = 0;

        var startNid = UnwrapRootWrappers(_startFolderNid, cancellationToken);
        WalkFolder(startNid, [], depth: 0, visitedFolders, ref folderCount, planned, cancellationToken);
        return planned;
    }

    /// <summary>
    /// Exports every message in <paramref name="pstPath"/> as an .eml file inside <paramref name="zipPath"/>, writing
    /// to a temporary file beside <paramref name="zipPath"/> and moving it into place only on success.
    /// </summary>
    public static void ExportToZip(
        string pstPath,
        string zipPath,
        IProgress<double>? progress = null,
        PstLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        using var pst = Open(pstPath, limits, cancellationToken);
        var planned = pst.PlanMessages(cancellationToken);
        if (planned.Count == 0)
            throw new ConversionRefusedException("error.pst_no_messages");

        var temp = $"{zipPath}.filee-{Guid.NewGuid():N}.tmp";
        try
        {
            var tracker = new OutputByteTracker(pst._ndb.Limits.MaxTotalOutputBytes);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var usedNamesByFolder = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                var countByFolder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < planned.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = planned[i];
                    var mail = pst.ReadMessage(item.MessageNid, cancellationToken);
                    var mime = OutlookMessage.ToMime(mail);

                    var folderKey = string.Join('/', item.FolderSegments);
                    var number = countByFolder.TryGetValue(folderKey, out var n) ? n + 1 : 1;
                    countByFolder[folderKey] = number;

                    if (!usedNamesByFolder.TryGetValue(folderKey, out var usedNames))
                    {
                        usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        usedNamesByFolder[folderKey] = usedNames;
                    }

                    var fileName = MakeUniqueEmlName(number, mail.Subject, usedNames);
                    var entryName = folderKey.Length == 0 ? fileName : $"{folderKey}/{fileName}";

                    using (var entryStream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open())
                    using (var counted = new BoundedCountingStream(entryStream, tracker))
                        mime.WriteTo(FormatOptions.Default, counted, cancellationToken);

                    progress?.Report(0.1 + 0.85 * (i + 1) / planned.Count);
                }
            }

            File.Move(temp, zipPath, overwrite: true);
        }
        catch
        {
            ArchiveFiles.TryDeleteFile(temp);
            throw;
        }
    }

    /// <summary>
    /// Exports every message in <paramref name="pstPath"/> as an .eml file inside <paramref name="folderPath"/>,
    /// staging into a hidden sibling folder and moving it into place only when complete.
    /// </summary>
    public static void ExportToFolder(
        string pstPath,
        string folderPath,
        IProgress<double>? progress = null,
        PstLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        using var pst = Open(pstPath, limits, cancellationToken);
        var planned = pst.PlanMessages(cancellationToken);
        if (planned.Count == 0)
            throw new ConversionRefusedException("error.pst_no_messages");

        var parentDir = Path.GetDirectoryName(Path.GetFullPath(folderPath))!;
        Directory.CreateDirectory(parentDir);
        var staging = Path.Combine(parentDir, $".{Path.GetFileName(folderPath)}.filee-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(staging).Attributes |= FileAttributes.Hidden;
        try
        {
            var fullStaging = Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging));
            var tracker = new OutputByteTracker(pst._ndb.Limits.MaxTotalOutputBytes);
            var usedNamesByFolder = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var countByFolder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < planned.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = planned[i];
                var mail = pst.ReadMessage(item.MessageNid, cancellationToken);
                var mime = OutlookMessage.ToMime(mail);

                var folderKey = string.Join('/', item.FolderSegments);
                var number = countByFolder.TryGetValue(folderKey, out var n) ? n + 1 : 1;
                countByFolder[folderKey] = number;

                if (!usedNamesByFolder.TryGetValue(folderKey, out var usedNames))
                {
                    usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    usedNamesByFolder[folderKey] = usedNames;
                }

                var fileName = MakeUniqueEmlName(number, mail.Subject, usedNames);
                var targetDir = item.FolderSegments.Length == 0
                    ? fullStaging
                    : Path.GetFullPath(Path.Combine([fullStaging, .. item.FolderSegments]));
                EnsureInsideRoot(fullStaging, targetDir);
                Directory.CreateDirectory(targetDir);

                var targetFile = Path.GetFullPath(Path.Combine(targetDir, fileName));
                EnsureInsideRoot(fullStaging, targetFile);

                using (var file = new FileStream(targetFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                using (var counted = new BoundedCountingStream(file, tracker))
                    mime.WriteTo(FormatOptions.Default, counted, cancellationToken);

                progress?.Report(0.1 + 0.85 * (i + 1) / planned.Count);
            }

            MarkOfTheWeb.Copy(pstPath, Directory.EnumerateFiles(staging, "*",
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }));
            ArchiveFiles.MoveFolder(staging, folderPath);
        }
        finally
        {
            ArchiveFiles.TryDeleteFolder(staging);
        }
    }

    private uint UnwrapRootWrappers(uint folderNid, CancellationToken cancellationToken)
    {
        var current = folderNid;
        for (var depth = 0; depth < 3; depth++)
        {
            if (ReadContentsMessageNids(current, cancellationToken).Count > 0)
                break;

            var children = ReadHierarchyFolderNids(current, cancellationToken);
            if (children.Count == 0)
                break;

            // A single "Top of Personal Folders", "Root - Mailbox", etc. wrapper is the store itself.
            if (children.Count == 1 && IsWrapperFolderName(ReadFolderDisplayName(children[0], cancellationToken)))
            {
                current = children[0];
                continue;
            }

            // Real OST stores have "Root - Public" beside "Root - Mailbox", whose contents hold "IPM_SUBTREE".
            var mailbox = children.FirstOrDefault(child => string.Equals(
                ReadFolderDisplayName(child, cancellationToken)?.Trim(), "Root - Mailbox", StringComparison.OrdinalIgnoreCase));
            if (mailbox != 0)
            {
                current = mailbox;
                continue;
            }
            var ipm = children.FirstOrDefault(child => string.Equals(
                ReadFolderDisplayName(child, cancellationToken)?.Trim(), "IPM_SUBTREE", StringComparison.OrdinalIgnoreCase));
            if (ipm != 0)
            {
                current = ipm;
                continue;
            }
            break;
        }
        return current;
    }

    private static bool IsWrapperFolderName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && WrapperFolderNames.Contains(name.Trim());

    private void WalkFolder(
        uint folderNid,
        string[] folderSegments,
        int depth,
        HashSet<uint> visitedFolders,
        ref int folderCount,
        List<PlannedMessage> planned,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (depth > _ndb.Limits.MaxFolderDepth)
            throw new ConversionRefusedException("error.document_too_large", $"folder depth > {_ndb.Limits.MaxFolderDepth}");
        if (!visitedFolders.Add(folderNid))
            throw new ConversionRefusedException("error.pst_invalid", "folder cycle");
        if (++folderCount > _ndb.Limits.MaxFolders)
            throw new ConversionRefusedException("error.document_too_large", $"folders > {_ndb.Limits.MaxFolders}");

        foreach (var messageNid in ReadContentsMessageNids(folderNid, cancellationToken))
        {
            if (planned.Count >= _ndb.Limits.MaxMessages)
                throw new ConversionRefusedException("error.document_too_large", $"messages > {_ndb.Limits.MaxMessages}");
            planned.Add(new PlannedMessage(folderSegments, messageNid));
        }

        var usedChildNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var childNid in ReadHierarchyFolderNids(folderNid, cancellationToken))
        {
            var rawName = ReadFolderDisplayName(childNid, cancellationToken);
            var safeName = MakeUniqueSegment(SafeName(rawName, "folder"), usedChildNames);
            string[] nextSegments = [.. folderSegments, safeName];
            WalkFolder(childNid, nextSegments, depth + 1, visitedFolders, ref folderCount, planned, cancellationToken);
        }
    }

    private List<uint> ReadHierarchyFolderNids(uint folderNid, CancellationToken cancellationToken)
    {
        var tableNid = (folderNid & ~NidTypeMask) | NidTypeHierarchyTable;
        if (!_ndb.TryGetNode(tableNid, out var tableNode) || tableNode.BidData == 0)
            return [];

        var subnodes = _ndb.ReadSubnodes(tableNode.BidSub, cancellationToken);
        var rows = PstLtp.ReadTableContext(_ndb, tableNode.BidData, subnodes, cancellationToken);
        var result = new List<uint>(rows.Count);
        foreach (var (rowId, props) in rows)
        {
            var childNid = props.GetUInt32(PidTagLtpRowId) ?? rowId;
            if ((childNid & NidTypeMask) == NidTypeNormalFolder && _ndb.TryGetNode(childNid, out _))
                result.Add(childNid);
        }
        return result;
    }

    private List<uint> ReadContentsMessageNids(uint folderNid, CancellationToken cancellationToken)
    {
        var tableNid = (folderNid & ~NidTypeMask) | NidTypeContentsTable;
        if (!_ndb.TryGetNode(tableNid, out var tableNode) || tableNode.BidData == 0)
            return [];

        var subnodes = _ndb.ReadSubnodes(tableNode.BidSub, cancellationToken);
        var rows = PstLtp.ReadTableContext(_ndb, tableNode.BidData, subnodes, cancellationToken);
        var result = new List<uint>(rows.Count);
        foreach (var (rowId, props) in rows)
        {
            var msgNid = props.GetUInt32(PidTagLtpRowId) ?? rowId;
            if ((msgNid & NidTypeMask) == NidTypeNormalMessage && _ndb.TryGetNode(msgNid, out _))
                result.Add(msgNid);
        }
        return result;
    }

    private string? ReadFolderDisplayName(uint folderNid, CancellationToken cancellationToken)
    {
        if (!_ndb.TryGetNode(folderNid, out var node) || node.BidData == 0)
            return null;
        var subnodes = _ndb.ReadSubnodes(node.BidSub, cancellationToken);
        var pc = PstLtp.ReadPropertyContext(_ndb, node.BidData, subnodes, cancellationToken);
        var codePage = ResolveCodePage(pc, _storeCodePage);
        return pc.GetString(PidTagDisplayName, codePage);
    }

    internal OutlookMail ReadMessage(uint messageNid, CancellationToken cancellationToken)
    {
        if (!_ndb.TryGetNode(messageNid, out var node) || node.BidData == 0)
            throw new ConversionRefusedException("error.pst_invalid", $"missing message 0x{messageNid:X}");
        var context = new MessageReadContext(_ndb.Limits);
        return ReadMessageData(node.BidData, node.BidSub, embeddedDepth: 0, context, cancellationToken);
    }

    private OutlookMail ReadMessageData(
        ulong bidData,
        ulong bidSub,
        int embeddedDepth,
        MessageReadContext context,
        CancellationToken cancellationToken)
    {
        var pathKey = (bidData & ~1UL, bidSub & ~1UL);
        context.EmbeddingPath.Add(pathKey);
        try
        {
            var subnodes = _ndb.ReadSubnodes(bidSub, cancellationToken, context.Budget);
            var pc = PstLtp.ReadPropertyContext(_ndb, bidData, subnodes, cancellationToken, context.Budget);
            var codePage = ResolveCodePage(pc, _storeCodePage);

            var subject = NormalizeSubject(pc.GetString(PidTagSubject, codePage));
            var senderName = FirstNonEmpty(
                pc.GetString(PidTagSenderName, codePage),
                pc.GetString(PidTagSentRepresentingName, codePage));
            var senderEmail = PreferSmtp(
                pc.GetString(PidTagSenderSmtpAddress, codePage),
                pc.GetString(PidTagSenderEmailAddress, codePage),
                pc.GetString(PidTagSentRepresentingSmtpAddress, codePage),
                pc.GetString(PidTagSentRepresentingEmailAddress, codePage));
            var sentOn = pc.GetFileTime(PidTagClientSubmitTime)
                ?? pc.GetFileTime(PidTagMessageDeliveryTime)
                ?? pc.GetFileTime(PidTagCreationTime);
            var messageId = pc.GetString(PidTagInternetMessageId, codePage);

            // Parse RFC 5322 transport headers when present for reply threading and missing sender/date/Message-ID fallbacks.
            string? inReplyTo = null;
            var references = new List<string>();
            var replyTo = new List<OutlookAddress>();
            var rawHeaders = pc.GetString(PidTagTransportMessageHeaders, codePage);
            if (!string.IsNullOrWhiteSpace(rawHeaders))
                ApplyTransportHeaders(rawHeaders, ref senderName, ref senderEmail, ref sentOn, ref messageId, ref inReplyTo, references, replyTo);

            var bodyText = pc.GetString(PidTagBody, codePage);
            var bodyHtml = pc.GetHtml(PidTagHtml, codePage);

            var mail = new OutlookMail
            {
                Sender = string.IsNullOrWhiteSpace(senderName) && string.IsNullOrWhiteSpace(senderEmail)
                    ? null
                    : new OutlookAddress(senderName, senderEmail),
                Subject = subject,
                SentOn = sentOn,
                MessageId = messageId,
                InReplyTo = inReplyTo,
                BodyText = bodyText,
                BodyHtml = bodyHtml,
            };
            mail.References.AddRange(references);
            mail.ReplyTo.AddRange(replyTo);

            if (subnodes.TryGetValue(NidRecipientTable, out var recipNode) && recipNode.BidData != 0)
            {
                var recipSubnodes = _ndb.ReadSubnodes(recipNode.BidSub, cancellationToken, context.Budget);
                var rows = PstLtp.ReadTableContext(_ndb, recipNode.BidData, recipSubnodes, cancellationToken, context.Budget);
                foreach (var (_, row) in rows)
                {
                    var rawKind = (row.GetInt32(PidTagRecipientType) ?? 1) & 0x0FFFFFFF;
                    var kind = rawKind switch
                    {
                        2 => OutlookRecipientKind.Cc,
                        3 => OutlookRecipientKind.Bcc,
                        _ => OutlookRecipientKind.To,
                    };
                    var name = row.GetString(PidTagDisplayName, codePage);
                    var email = PreferSmtp(row.GetString(PidTagSmtpAddress, codePage), row.GetString(PidTagEmailAddress, codePage));
                    mail.Recipients.Add(new OutlookRecipient(name, email, kind));
                }
            }

            if (subnodes.TryGetValue(NidAttachmentTable, out var attachTableNode) && attachTableNode.BidData != 0)
            {
                var attachTableSubs = _ndb.ReadSubnodes(attachTableNode.BidSub, cancellationToken, context.Budget);
                var rows = PstLtp.ReadTableContext(_ndb, attachTableNode.BidData, attachTableSubs, cancellationToken, context.Budget);
                if (rows.Count > _ndb.Limits.MaxAttachmentsPerMessage)
                    throw new ConversionRefusedException("error.document_too_large", $"attachments > {_ndb.Limits.MaxAttachmentsPerMessage}");

                var seenAttachmentNids = new HashSet<uint>();
                foreach (var (rowId, row) in rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var attNid = row.GetUInt32(PidTagLtpRowId) ?? rowId;
                    if (!seenAttachmentNids.Add(attNid))
                        continue;
                    if (!subnodes.TryGetValue(attNid, out var attNode) || attNode.BidData == 0)
                        continue;

                    var attSubnodes = _ndb.ReadSubnodes(attNode.BidSub, cancellationToken, context.Budget);
                    var attPc = PstLtp.ReadPropertyContext(_ndb, attNode.BidData, attSubnodes, cancellationToken, context.Budget);
                    var method = attPc.GetInt32(PidTagAttachMethod) ?? AttachByValue;

                    if (method == AttachByValue)
                    {
                        var data = attPc.GetBinary(PidTagAttachDataBinary);
                        if (data is null)
                            continue;
                        context.AddAttachmentBytes(data.Length);
                        var fileName = FirstNonEmpty(
                            attPc.GetString(PidTagAttachLongFilename, codePage),
                            attPc.GetString(PidTagAttachFilename, codePage),
                            attPc.GetString(PidTagDisplayName, codePage));
                        var mimeType = attPc.GetString(PidTagAttachMimeTag, codePage);
                        var contentId = attPc.GetString(PidTagAttachContentId, codePage);
                        mail.Attachments.Add(new OutlookFileAttachment(fileName, data, mimeType, contentId));
                    }
                    else if (method == AttachEmbeddedMessage
                        && embeddedDepth < _ndb.Limits.MaxEmbeddedMessageDepth
                        && context.EmbeddedMessageCount < _ndb.Limits.MaxEmbeddedMessagesPerMessage)
                    {
                        var obj = attPc.GetBinary(PidTagAttachDataBinary);
                        if (obj is { Length: >= 4 })
                        {
                            var embeddedNid = BinaryPrimitives.ReadUInt32LittleEndian(obj);
                            if (attSubnodes.TryGetValue(embeddedNid, out var embeddedNode) && embeddedNode.BidData != 0)
                            {
                                var embeddedKey = (embeddedNode.BidData & ~1UL, embeddedNode.BidSub & ~1UL);
                                if (context.EmbeddingPath.Contains(embeddedKey))
                                    continue;
                                context.EmbeddedMessageCount++;
                                mail.Attachments.Add(new OutlookMessageAttachment(
                                    ReadMessageData(embeddedNode.BidData, embeddedNode.BidSub, embeddedDepth + 1, context, cancellationToken)));
                            }
                        }
                    }
                }
            }

            return mail;
        }
        finally
        {
            context.EmbeddingPath.Remove(pathKey);
        }
    }

    private static int ResolveCodePage(PstPropertyBag pc, int fallbackCodePage)
    {
        if (pc.GetInt32(PidTagInternetCodepage) is > 0 and var internetCp)
            return internetCp;
        if (pc.GetInt32(PidTagMessageCodepage) is > 0 and var messageCp)
            return messageCp;
        return fallbackCodePage;
    }

    private static void ApplyTransportHeaders(
        string rawHeaders,
        ref string? senderName,
        ref string? senderEmail,
        ref DateTimeOffset? sentOn,
        ref string? messageId,
        ref string? inReplyTo,
        List<string> references,
        List<OutlookAddress> replyTo)
    {
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(rawHeaders));
            var headers = HeaderList.Load(stream);
            if (string.IsNullOrWhiteSpace(messageId) && headers[HeaderId.MessageId] is { Length: > 0 } hdrId)
                messageId = hdrId.Trim();
            if (headers[HeaderId.InReplyTo] is { Length: > 0 } hdrReply)
                inReplyTo = hdrReply.Trim();
            if (headers[HeaderId.References] is { Length: > 0 } hdrRefs)
            {
                foreach (var token in hdrRefs.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    references.Add(token);
            }
            if (headers[HeaderId.ReplyTo] is { Length: > 0 } hdrReplyTo
                && InternetAddressList.TryParse(hdrReplyTo, out var replyList))
            {
                foreach (var mb in replyList.Mailboxes)
                    replyTo.Add(new OutlookAddress(mb.Name, mb.Address));
            }
            if (sentOn is null && headers[HeaderId.Date] is { Length: > 0 } hdrDate
                && MimeKit.Utils.DateUtils.TryParse(hdrDate, out var parsedDate))
            {
                sentOn = parsedDate;
            }
            if (string.IsNullOrWhiteSpace(senderEmail) && headers[HeaderId.From] is { Length: > 0 } hdrFrom
                && InternetAddressList.TryParse(hdrFrom, out var fromList)
                && fromList.Mailboxes.FirstOrDefault() is { } fromMb)
            {
                senderName = string.IsNullOrWhiteSpace(senderName) ? fromMb.Name : senderName;
                senderEmail = fromMb.Address;
            }
        }
        catch
        {
            // Ignore malformed internet headers; MAPI properties remain intact.
        }
    }

    /// <summary>Strips Outlook's optional 2-char subject prefix marker (\x01 + length byte, [MS-OXCMSG] §2.2.1.46).</summary>
    private static string? NormalizeSubject(string? subject)
    {
        if (subject is { Length: >= 2 } && subject[0] == '\x01')
            return subject[2..];
        return subject;
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }
        return null;
    }

    private static string? PreferSmtp(params string?[] candidates)
    {
        string? fallback = null;
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            var trimmed = candidate.Trim();
            if (trimmed.Contains('@'))
                return trimmed;
            fallback ??= trimmed;
        }
        return fallback;
    }

    private static string MakeUniqueSegment(string baseName, HashSet<string> used)
    {
        var candidate = baseName;
        for (var i = 2; !used.Add(candidate); i++)
            candidate = $"{baseName} ({i})";
        return candidate;
    }

    /// <summary>A folder name or subject as one file name: a slash is part of the name ("Q3/Q4"), not a path.</summary>
    private static string SafeName(string? name, string fallback) =>
        WebFileNames.Sanitize(name?.Replace('/', '_').Replace('\\', '_'), fallback);

    private static string MakeUniqueEmlName(int number, string? subject, HashSet<string> used)
    {
        var safeSubject = SafeName(subject, "message");
        var baseName = $"{number} - {safeSubject}";
        var candidate = baseName + ".eml";
        for (var i = 2; !used.Add(candidate); i++)
            candidate = $"{baseName} ({i}).eml";
        return candidate;
    }

    private static void EnsureInsideRoot(string fullRoot, string candidate)
    {
        if (!candidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(candidate, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConversionRefusedException("error.pst_invalid", "unsafe path");
        }
    }

    internal readonly record struct PlannedMessage(string[] FolderSegments, uint MessageNid);

    private sealed class MessageReadContext(PstLimits limits)
    {
        private long _attachmentBytes;

        public PstReadBudget Budget { get; } = new(limits.MaxMessageReadBytes, "message");
        public HashSet<(ulong BidData, ulong BidSub)> EmbeddingPath { get; } = [];
        public int EmbeddedMessageCount { get; set; }

        public void AddAttachmentBytes(long bytes)
        {
            if (bytes <= 0)
                return;
            if (_attachmentBytes > limits.MaxMessageReadBytes - bytes)
                throw new ConversionRefusedException("error.document_too_large", $"attachments > {PstReadBudget.FormatBytes(limits.MaxMessageReadBytes)}");
            _attachmentBytes += bytes;
        }
    }

    private sealed class OutputByteTracker(long maxBytes)
    {
        private long _written;

        public void Add(int count)
        {
            _written += count;
            if (_written > maxBytes)
                throw new ConversionRefusedException("error.document_too_large", $"output > {maxBytes / (1024 * 1024)} MB");
        }
    }

    private sealed class BoundedCountingStream(Stream inner, OutputByteTracker tracker) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            tracker.Add(count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            tracker.Add(buffer.Length);
            inner.Write(buffer);
        }
    }
}
