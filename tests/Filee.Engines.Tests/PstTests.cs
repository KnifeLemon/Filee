// Outlook mailbox (.pst, #1056) → ZIP or folder of .eml files: verifies Unicode & ANSI reading, NONE/PERMUTE/CYCLIC
// block decoding, XBLOCK large attachments, folder/subject sanitization, DoS caps, honest refusals, and atomic outputs.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Email;
using MimeKit;

namespace Filee.Engines.Tests;

public class PstTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> ConvertOkAsync(string input, string targetFormat)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = targetFormat });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private string WritePst(string fileName, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task Unicode_pst_exports_eml_files_in_folder_tree_as_zip_and_folder()
    {
        var pst = WritePst("mailbox.pst", PstBuilder.CreateSample().Build().Bytes);

        // 1. Export as ZIP
        var zipPath = await ConvertOkAsync(pst, "zip");
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var names = zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(
            [
                "Inbox/1 - Welcome aboard.eml",
                "Inbox/2 - Quarterly report.eml",
                "Work/Alpha/1 - Nested update.eml",
            ], names);

            // Check plain-text message in Inbox
            var msg1 = await MimeMessage.LoadAsync(zip.GetEntry("Inbox/1 - Welcome aboard.eml")!.Open(), Ct);
            Assert.Equal("Welcome aboard", msg1.Subject);
            Assert.Equal(("Alice", "alice@example.com"), (msg1.From.Mailboxes.Single().Name, msg1.From.Mailboxes.Single().Address));
            Assert.Equal("bob@example.com", msg1.To.Mailboxes.Single().Address);
            Assert.Equal("carol@example.com", msg1.Cc.Mailboxes.Single().Address);
            Assert.Equal("msg-1@example.com", msg1.MessageId);
            Assert.Equal(new DateTimeOffset(2026, 10, 1, 9, 30, 0, TimeSpan.Zero), msg1.Date.ToUniversalTime());
            Assert.Contains("Welcome to the project.", msg1.TextBody);

            // Check HTML + attachment message in Inbox
            var msg2 = await MimeMessage.LoadAsync(zip.GetEntry("Inbox/2 - Quarterly report.eml")!.Open(), Ct);
            Assert.Equal("Quarterly report", msg2.Subject);
            Assert.Contains("<b>attached</b>", msg2.HtmlBody);
            var pdf = Assert.IsType<MimePart>(Assert.Single(msg2.Attachments));
            Assert.Equal("report.pdf", pdf.FileName);
            using var attStream = new MemoryStream();
            await pdf.Content!.DecodeToAsync(attStream, Ct);
            Assert.Equal("%PDF-1.4 sample"u8.ToArray(), attStream.ToArray());

            // Check nested folder message with transport headers
            var msg3 = await MimeMessage.LoadAsync(zip.GetEntry("Work/Alpha/1 - Nested update.eml")!.Open(), Ct);
            Assert.Equal("Nested update", msg3.Subject);
            Assert.Equal("msg-3@example.com", msg3.MessageId);
            Assert.Equal("msg-1@example.com", msg3.InReplyTo);
            Assert.Contains("Update from nested folder.", msg3.TextBody);
        }

        // 2. Export to folder (FormatRegistry.Folder)
        var folder = await ConvertOkAsync(pst, FormatRegistry.Folder);
        Assert.True(File.Exists(Path.Combine(folder, "Inbox", "1 - Welcome aboard.eml")));
        Assert.True(File.Exists(Path.Combine(folder, "Inbox", "2 - Quarterly report.eml")));
        Assert.True(File.Exists(Path.Combine(folder, "Work", "Alpha", "1 - Nested update.eml")));
    }

    [Theory]
    [InlineData(PstEncoding.CryptPermute)]
    [InlineData(PstEncoding.CryptCyclic)]
    public async Task Permute_and_cyclic_encoded_blocks_decode_cleanly(byte cryptMethod)
    {
        var pst = WritePst($"crypt-{cryptMethod}.pst", PstBuilder.CreateSample(cryptMethod: cryptMethod).Build().Bytes);
        var zipPath = await ConvertOkAsync(pst, "zip");

        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal(3, zip.Entries.Count);
        var msg = await MimeMessage.LoadAsync(zip.GetEntry("Inbox/1 - Welcome aboard.eml")!.Open(), Ct);
        Assert.Equal("Welcome aboard", msg.Subject);
        Assert.Contains("Welcome to the project.", msg.TextBody);
    }

    [Fact]
    public async Task Ansi_pst_and_large_xblock_attachment_are_supported()
    {
        // ANSI 32-bit PST
        var ansiPst = WritePst("legacy.pst", PstBuilder.CreateSample(cryptMethod: PstEncoding.CryptPermute, isUnicode: false).Build().Bytes);
        var ansiZip = await ConvertOkAsync(ansiPst, "zip");
        using (var zip = ZipFile.OpenRead(ansiZip))
        {
            Assert.Equal(3, zip.Entries.Count);
            var msg = await MimeMessage.LoadAsync(zip.GetEntry("Inbox/1 - Welcome aboard.eml")!.Open(), Ct);
            Assert.Equal("Welcome aboard", msg.Subject);
        }

        // Large attachment spanning multiple blocks via XBLOCK (> 8000 bytes)
        var bigPayload = new byte[20_000];
        for (var i = 0; i < bigPayload.Length; i++)
            bigPayload[i] = (byte)(i * 31);

        var builder = new PstBuilder { CryptMethod = PstEncoding.CryptPermute };
        var inbox = new PstBuilder.FolderSpec("Inbox");
        inbox.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Large binary",
            SenderName = "Alice",
            SenderEmail = "alice@example.com",
            BodyText = "Attached big file.",
            Attachments = { ("big.bin", bigPayload, "application/octet-stream", null) },
        });
        builder.Folders.Add(inbox);

        var xblockPst = WritePst("xblock.pst", builder.Build().Bytes);
        var xblockZip = await ConvertOkAsync(xblockPst, "zip");
        using var archive = ZipFile.OpenRead(xblockZip);
        var eml = await MimeMessage.LoadAsync(archive.Entries.Single().Open(), Ct);
        var part = Assert.IsType<MimePart>(Assert.Single(eml.Attachments));
        using var decoded = new MemoryStream();
        await part.Content!.DecodeToAsync(decoded, Ct);
        Assert.Equal(bigPayload, decoded.ToArray());
    }

    [Fact]
    public async Task Password_protected_pst_is_refused()
    {
        var builder = new PstBuilder { PasswordHash = 0x12345678 };
        builder.Folders.Add(new PstBuilder.FolderSpec("Inbox"));
        var pst = WritePst("locked.pst", builder.Build().Bytes);

        var job = await fx.ConvertAsync([pst], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.pst_password_protected", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Ost_password_marker_is_not_a_lock_but_a_real_hash_is_refused()
    {
        var unlocked = WritePst("unlocked.ost", PstBuilder.CreateSample(isOst: true, passwordHash: -1).Build().Bytes);
        var zipPath = await ConvertOkAsync(unlocked, "zip");
        using (var zip = ZipFile.OpenRead(zipPath))
            Assert.Equal(3, zip.Entries.Count);

        var locked = WritePst("locked.ost", PstBuilder.CreateSample(isOst: true, passwordHash: 0x12345678).Build().Bytes);
        var job = await fx.ConvertAsync([locked], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.pst_password_protected", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Ost_512_page_mailbox_exports_eml_files_as_zip_and_folder()
    {
        var ost = WritePst("cache.ost", PstBuilder.CreateSample(cryptMethod: PstEncoding.CryptPermute, isOst: true).Build().Bytes);

        var zipPath = await ConvertOkAsync(ost, "zip");
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            Assert.Equal(
            [
                "Inbox/1 - Welcome aboard.eml",
                "Inbox/2 - Quarterly report.eml",
                "Work/Alpha/1 - Nested update.eml",
            ], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ToList());
            var msg = await MimeMessage.LoadAsync(zip.GetEntry("Inbox/2 - Quarterly report.eml")!.Open(), Ct);
            Assert.Equal("Quarterly report", msg.Subject);
            Assert.Equal("report.pdf", Assert.IsType<MimePart>(Assert.Single(msg.Attachments)).FileName);
        }

        var folder = await ConvertOkAsync(ost, FormatRegistry.Folder);
        Assert.True(File.Exists(Path.Combine(folder, "Inbox", "1 - Welcome aboard.eml")));
        Assert.True(File.Exists(Path.Combine(folder, "Work", "Alpha", "1 - Nested update.eml")));
    }

    [Theory]
    [InlineData(PstEncoding.CryptNone)]
    [InlineData(PstEncoding.CryptPermute)]
    [InlineData(PstEncoding.CryptCyclic)]
    public async Task Ost_4k_pages_with_compressed_blocks_export_eml_files(byte cryptMethod)
    {
        var bigText = "<<<OST4KBODY>>>" + new string('A', 20_000) + "<<<OST4KEND>>>";
        var bigAttachment = Encoding.ASCII.GetBytes(new string('Z', 24_000));
        var builder = PstBuilder.CreateSample(cryptMethod: cryptMethod, isOst: true, is4K: true);
        builder.Folders[0].Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Large compressed item",
            SenderName = "Zed",
            SenderEmail = "zed@example.com",
            BodyText = bigText,
            Recipients = { ("Bob", "bob@example.com", 1) },
            Attachments = { ("big.txt", bigAttachment, "text/plain", null) },
        });

        var built = builder.Build();
        Assert.True(built.FirstCompressedBlockOffset >= 0);
        var ost = WritePst("cache-4k.ost", built.Bytes);

        var zipPath = await ConvertOkAsync(ost, "zip");
        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal(4, zip.Entries.Count);
        Assert.NotNull(zip.GetEntry("Inbox/3 - Large compressed item.eml"));
        var msg = await MimeMessage.LoadAsync(zip.GetEntry("Inbox/3 - Large compressed item.eml")!.Open(), Ct);
        Assert.Equal("Large compressed item", msg.Subject);
        Assert.Contains("<<<OST4KBODY>>>" + new string('A', 20_000) + "<<<OST4KEND>>>", msg.TextBody);
        var attachment = Assert.IsAssignableFrom<MimePart>(Assert.Single(msg.Attachments));
        using var decoded = new MemoryStream();
        await attachment.Content!.DecodeToAsync(decoded, Ct);
        Assert.Equal(bigAttachment, decoded.ToArray());

        var folder = await ConvertOkAsync(ost, FormatRegistry.Folder);
        Assert.True(File.Exists(Path.Combine(folder, "Inbox", "3 - Large compressed item.eml")));
    }

    [Fact]
    public async Task Ost_4k_multi_page_trees_and_compressed_table_export_all_messages()
    {
        var builder = new PstBuilder { ClientMagic = 0x4F53, Is4K = true };
        var inbox = new PstBuilder.FolderSpec("Inbox");
        for (var i = 0; i < 160; i++)
        {
            inbox.Messages.Add(new PstBuilder.MessageSpec
            {
                Subject = $"Calendar item {i}",
                SenderName = "Calendar",
                SenderEmail = "calendar@example.com",
                BodyText = $"Event number {i}",
            });
        }
        builder.Folders.Add(inbox);

        var built = builder.Build();
        Assert.True(built.FirstCompressedBlockOffset >= 0);
        var ost = WritePst("calendar-4k.ost", built.Bytes);
        var zipPath = await ConvertOkAsync(ost, "zip");
        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal(160, zip.Entries.Count);
        Assert.NotNull(zip.GetEntry("Inbox/1 - Calendar item 0.eml"));
        Assert.NotNull(zip.GetEntry("Inbox/160 - Calendar item 159.eml"));
        var last = await MimeMessage.LoadAsync(zip.GetEntry("Inbox/160 - Calendar item 159.eml")!.Open(), Ct);
        Assert.Equal("Event number 159", (last.TextBody ?? "").Trim());
    }

    [Fact]
    public async Task Ost_mailbox_and_ipm_subtree_wrappers_are_removed()
    {
        var builder = new PstBuilder { ClientMagic = 0x4F53, UseIpmSubTree = false };
        var rootPublic = new PstBuilder.FolderSpec("Root - Public");
        var rootMailbox = new PstBuilder.FolderSpec("Root - Mailbox");
        var ipmSubtree = new PstBuilder.FolderSpec("IPM_SUBTREE");
        var inbox = new PstBuilder.FolderSpec("Inbox");
        inbox.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Clean path",
            SenderName = "Alice",
            SenderEmail = "alice@example.com",
            BodyText = "Nested under wrapper folders.",
        });
        ipmSubtree.Subfolders.Add(inbox);
        rootMailbox.Subfolders.Add(ipmSubtree);
        rootMailbox.Subfolders.Add(new PstBuilder.FolderSpec("Views"));
        builder.Folders.Add(rootPublic);
        builder.Folders.Add(rootMailbox);

        var ost = WritePst("wrapped.ost", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(ost, "zip");
        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal("Inbox/1 - Clean path.eml", Assert.Single(zip.Entries).FullName);
    }

    [Fact]
    public async Task Exchange_only_and_malformed_addresses_keep_display_names()
    {
        var builder = new PstBuilder { ClientMagic = 0x4F53 };
        var inbox = new PstBuilder.FolderSpec("Inbox");
        inbox.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Directory addresses",
            SenderName = "Exchange User",
            SenderEmail = "EX:/o=Example/ou=Exchange Administrative Group/cn=Recipients/cn=user",
            BodyText = "Body",
            Recipients = { ("Bad Recipient", "not an address", 1) },
        });
        builder.Folders.Add(inbox);

        var ost = WritePst("addresses.ost", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(ost, "zip");
        using var zip = ZipFile.OpenRead(zipPath);
        using var entryStream = Assert.Single(zip.Entries).Open();
        using var buffer = new MemoryStream();
        await entryStream.CopyToAsync(buffer, Ct);
        var bytes = buffer.ToArray();
        var raw = Encoding.UTF8.GetString(bytes);
        Assert.Contains("From: Exchange User <>", raw);
        Assert.Contains("To: Bad Recipient <>", raw);
        var eml = await MimeMessage.LoadAsync(new MemoryStream(bytes), Ct);
        Assert.Equal("Body", eml.TextBody?.Trim());
    }

    [Fact]
    public async Task Corrupt_compressed_ost_block_is_refused_honestly()
    {
        var builder = PstBuilder.CreateSample(isOst: true, is4K: true);
        builder.Folders[0].Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Compressed",
            BodyText = new string('Q', 12_000),
        });
        var built = builder.Build();
        Assert.True(built.FirstCompressedBlockOffset >= 0);
        var bytes = (byte[])built.Bytes.Clone();
        bytes[built.FirstCompressedBlockOffset + 2] ^= 0xFF;
        var ost = WritePst("corrupt-4k.ost", bytes);

        var job = await fx.ConvertAsync([ost], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.pst_invalid", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Unsupported_version_and_encryption_are_refused_honestly()
    {
        var badVer = WritePst("v99.pst", new PstBuilder { VersionOverride = 99 }.Build().Bytes);
        var jobVer = await fx.ConvertAsync([badVer], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, jobVer.State);
        Assert.Equal("error.pst_unsupported_version", Assert.Single(jobVer.Files).ErrorKey);

        var badCrypt = WritePst("edp.pst", new PstBuilder { CryptMethod = 0x10 }.Build().Bytes);
        var jobCrypt = await fx.ConvertAsync([badCrypt], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, jobCrypt.State);
        Assert.Equal("error.pst_unsupported_encryption", Assert.Single(jobCrypt.Files).ErrorKey);

        var wip = WritePst("wip.ost", new PstBuilder { ClientMagic = 0x4F53, Is4K = true, VersionOverride = 37 }.Build().Bytes);
        var jobWip = await fx.ConvertAsync([wip], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, jobWip.State);
        Assert.Equal("error.pst_unsupported_encryption", Assert.Single(jobWip.Files).ErrorKey);

        var wipCrypt = WritePst("wip-crypt.ost", new PstBuilder { ClientMagic = 0x4F53, Is4K = true, CryptMethod = 0x10 }.Build().Bytes);
        var jobWipCrypt = await fx.ConvertAsync([wipCrypt], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, jobWipCrypt.State);
        Assert.Equal("error.pst_unsupported_encryption", Assert.Single(jobWipCrypt.Files).ErrorKey);
    }

    [Fact]
    public async Task Bad_magic_bad_page_type_cycle_and_truncated_file_are_refused()
    {
        // Bad magic
        var notPst = WritePst("fake.pst", "not a pst file at all"u8.ToArray());
        var jobFake = await fx.ConvertAsync([notPst], new Preset { TargetFormat = "zip" });
        Assert.Equal("error.pst_invalid", Assert.Single(jobFake.Files).ErrorKey);

        // Bad page type on NBT page
        var built = PstBuilder.CreateSample().Build();
        var badPage = (byte[])built.Bytes.Clone();
        badPage[built.NbtRootOffset + 496] = 0xFF;
        var badPagePath = WritePst("bad-page.pst", badPage);
        var jobPage = await fx.ConvertAsync([badPagePath], new Preset { TargetFormat = "zip" });
        Assert.Equal("error.pst_invalid", Assert.Single(jobPage.Files).ErrorKey);

        // Bad page type on a 4 KB-page OST NBT page
        var built4k = PstBuilder.CreateSample(isOst: true, is4K: true).Build();
        var bad4kPage = (byte[])built4k.Bytes.Clone();
        bad4kPage[built4k.NbtRootOffset + 4072] = 0xFF;
        var bad4kPath = WritePst("bad-4k-page.ost", bad4kPage);
        var job4kPage = await fx.ConvertAsync([bad4kPath], new Preset { TargetFormat = "zip" });
        Assert.Equal("error.pst_invalid", Assert.Single(job4kPage.Files).ErrorKey);

        // BTree self-cycle: turn NBT root into cLevel=1 pointing back to itself
        var cycle = (byte[])built.Bytes.Clone();
        var nbt = cycle.AsSpan(built.NbtRootOffset, 512);
        nbt[488] = 1;  // cEnt = 1
        nbt[490] = 24; // cbEnt = 24 (BTENTRY)
        nbt[491] = 1;  // cLevel = 1
        BinaryPrimitives.WriteUInt64LittleEndian(nbt[16..], (ulong)built.NbtRootOffset);
        var cyclePath = WritePst("cycle.pst", cycle);
        var jobCycle = await fx.ConvertAsync([cyclePath], new Preset { TargetFormat = "zip" });
        Assert.Equal("error.pst_invalid", Assert.Single(jobCycle.Files).ErrorKey);

        // Truncated file (cut off before the BTree pages at the end)
        var truncated = built.Bytes[..Math.Min(built.BbtRootOffset + 100, built.Bytes.Length - 256)];
        var truncPath = WritePst("truncated.pst", truncated);
        var jobTrunc = await fx.ConvertAsync([truncPath], new Preset { TargetFormat = "zip" });
        Assert.Equal("error.pst_invalid", Assert.Single(jobTrunc.Files).ErrorKey);
    }

    [Fact]
    public async Task Caps_refuse_too_many_nodes_deep_folders_and_large_output()
    {
        var sampleBytes = PstBuilder.CreateSample().Build().Bytes;
        var samplePath = WritePst("capped.pst", sampleBytes);

        // Node count cap
        var nodeEx = Assert.Throws<ConversionRefusedException>(() =>
            PstFile.Open(samplePath, new PstLimits { MaxNodes = 2 }, Ct));
        Assert.Equal("error.document_too_large", nodeEx.ErrorKey);

        // Total output byte cap: pre-existing sentinel output must survive unchanged.
        var outZip = Path.Combine(fx.NewFolder(), "tiny.zip");
        var sentinel = "pre-existing zip sentinel"u8.ToArray();
        File.WriteAllBytes(outZip, sentinel);
        var outEx = Assert.Throws<ConversionRefusedException>(() =>
            PstFile.ExportToZip(samplePath, outZip, limits: new PstLimits { MaxTotalOutputBytes = 64 }, cancellationToken: Ct));
        Assert.Equal("error.document_too_large", outEx.ErrorKey);
        Assert.Equal(sentinel, File.ReadAllBytes(outZip));

        // Folder depth cap (> MaxFolderDepth = 64)
        var deepBuilder = new PstBuilder();
        var root = new PstBuilder.FolderSpec("L0");
        var current = root;
        for (var i = 1; i <= 66; i++)
        {
            var next = new PstBuilder.FolderSpec($"L{i}");
            current.Subfolders.Add(next);
            current = next;
        }
        current.Messages.Add(new PstBuilder.MessageSpec { Subject = "Too deep", BodyText = "hi" });
        deepBuilder.Folders.Add(root);

        var deepPath = WritePst("deep.pst", deepBuilder.Build().Bytes);
        var jobDeep = await fx.ConvertAsync([deepPath], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, jobDeep.State);
        Assert.Equal("error.document_too_large", Assert.Single(jobDeep.Files).ErrorKey);
    }

    [Fact]
    public async Task Empty_mailbox_refuses_with_pst_no_messages()
    {
        var builder = new PstBuilder();
        builder.Folders.Add(new PstBuilder.FolderSpec("Inbox"));
        var pst = WritePst("empty.pst", builder.Build().Bytes);

        var job = await fx.ConvertAsync([pst], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.pst_no_messages", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Unsafe_folder_and_subject_names_are_sanitized_and_deduplicated()
    {
        var builder = new PstBuilder();
        var evil1 = new PstBuilder.FolderSpec(@"..\..\evil:dir");
        evil1.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = @"Re: ..\secret\path:2026",
            SenderName = "Sender",
            SenderEmail = "s@example.com",
            BodyText = "first",
        });
        var evil2 = new PstBuilder.FolderSpec(@"..\..\evil:dir");
        evil2.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Follow-up",
            SenderName = "Sender",
            SenderEmail = "s@example.com",
            BodyText = "second",
        });
        // Reserved Windows device names as folder names (no "n - " prefix, so they hit the reserved-name path).
        var reserved1 = new PstBuilder.FolderSpec("CON");
        reserved1.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "In reserved folder",
            SenderName = "Sender",
            SenderEmail = "s@example.com",
            BodyText = "third",
        });
        var reserved2 = new PstBuilder.FolderSpec("CON .txt");
        reserved2.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Trimmed reserved stem",
            SenderName = "Sender",
            SenderEmail = "s@example.com",
            BodyText = "fourth",
        });
        var reserved3 = new PstBuilder.FolderSpec("COM0");
        reserved3.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "COM0 folder",
            SenderName = "Sender",
            SenderEmail = "s@example.com",
            BodyText = "fifth",
        });
        builder.Folders.Add(evil1);
        builder.Folders.Add(evil2);
        builder.Folders.Add(reserved1);
        builder.Folders.Add(reserved2);
        builder.Folders.Add(reserved3);

        var pst = WritePst("names.pst", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(pst, "zip");

        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal(5, zip.Entries.Count);
        foreach (var entry in zip.Entries)
        {
            Assert.DoesNotContain(entry.FullName.Split('/'), segment => segment is "." or "..");
            Assert.DoesNotContain("\\", entry.FullName, StringComparison.Ordinal);
            Assert.DoesNotContain(":", entry.FullName, StringComparison.Ordinal);
            Assert.False(Path.IsPathRooted(entry.FullName));
        }

        var folders = zip.Entries.Select(e => e.FullName.Split('/')[0]).Order(StringComparer.Ordinal).ToList();
        Assert.Contains("_CON", folders);
        Assert.Contains("_CON .txt", folders);
        Assert.Contains("_COM0", folders);
        // Duplicate sibling folder names are de-duplicated with " (2)"
        // (a backslash or slash is part of the name, so "..\..\evil:dir" stays one folder: "_.._evil_dir")
        var evilFolders = folders.Where(f => f.Contains("evil_dir", StringComparison.Ordinal)).ToList();
        Assert.Equal(["_.._evil_dir", "_.._evil_dir (2)"], evilFolders);

        // Also extract to folder and verify nothing escapes outside the output folder and reserved folders succeed on Windows
        var extracted = await ConvertOkAsync(pst, FormatRegistry.Folder);
        var files = Directory.GetFiles(extracted, "*.eml", SearchOption.AllDirectories);
        Assert.Equal(5, files.Length);
    }

    [Fact]
    public void Existing_output_survives_a_failed_conversion()
    {
        var dir = fx.NewFolder();
        var pst = Path.Combine(dir, "mailbox.pst");
        File.WriteAllBytes(pst, PstBuilder.CreateSample().Build().Bytes);

        // Fail mid-export on the output cap so temp-then-move is exercised for ZIP export.
        var existingZip = Path.Combine(dir, "mailbox.zip");
        var sentinel = "keep my existing zip intact"u8.ToArray();
        File.WriteAllBytes(existingZip, sentinel);

        var zipEx = Assert.Throws<ConversionRefusedException>(() =>
            PstFile.ExportToZip(pst, existingZip, limits: new PstLimits { MaxTotalOutputBytes = 64 }, cancellationToken: Ct));
        Assert.Equal("error.document_too_large", zipEx.ErrorKey);
        Assert.Equal(sentinel, File.ReadAllBytes(existingZip));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

        // Fail mid-export on the output cap for folder export: pre-existing folder stays untouched and staging is cleaned up.
        var existingFolder = Path.Combine(dir, "mailbox");
        Directory.CreateDirectory(existingFolder);
        var existingMarker = Path.Combine(existingFolder, "keep.txt");
        File.WriteAllBytes(existingMarker, sentinel);

        var folderEx = Assert.Throws<ConversionRefusedException>(() =>
            PstFile.ExportToFolder(pst, existingFolder, limits: new PstLimits { MaxTotalOutputBytes = 64 }, cancellationToken: Ct));
        Assert.Equal("error.document_too_large", folderEx.ErrorKey);
        Assert.Equal(sentinel, File.ReadAllBytes(existingMarker));
        Assert.Equal([existingFolder], Directory.GetDirectories(dir));
    }

    [Fact]
    public void Lazy_contents_table_skips_unread_large_values_and_caches_shared_subnodes()
    {
        // 1. Contents table with 200 rows all referencing one 256 KB aliased subnode (51 MB if resolved eagerly).
        //    With lazy resolution, PlanMessages only reads PidTagLtpRowId and never touches the 256 KB subnode,
        //    so it succeeds even when MaxFileReadBytes is smaller than that single subnode.
        var leaf8k = new byte[8000];
        Array.Fill(leaf8k, (byte)'A');

        var builder = new PstBuilder();
        var inbox = new PstBuilder.FolderSpec("Inbox")
        {
            SharedContentsSubnode = (0x0037, MapiType.String, leaf8k, 32), // 256 KB logical value
        };
        for (var i = 0; i < 200; i++)
        {
            inbox.Messages.Add(new PstBuilder.MessageSpec
            {
                Subject = $"Msg {i}",
                SenderName = "Alice",
                SenderEmail = "alice@example.com",
                BodyText = "short",
            });
        }
        builder.Folders.Add(inbox);

        var pstBytes = builder.Build().Bytes;
        var pstPath = WritePst("lazy-tc.pst", pstBytes);

        using (var pst = PstFile.Open(pstPath, new PstLimits { MaxFileReadBytes = 128 * 1024 }, Ct))
        {
            var planned = pst.PlanMessages(Ct);
            Assert.Equal(200, planned.Count);
            Assert.True(pst.FileReadBytes < 128 * 1024);
        }

        // 2. When a getter DOES read a shared subnode column across all 200 rows, the resolver caches by HNID,
        //    so a 32 KB subnode referenced 200 times costs 32 KB once (instead of 6.4 MB).
        var cacheBuilder = new PstBuilder();
        var leaf4k = Encoding.Unicode.GetBytes(new string('X', 2000)); // 4000 bytes
        var cacheFolder = new PstBuilder.FolderSpec("Cache")
        {
            SharedContentsSubnode = (0x3001, MapiType.String, leaf4k, 8), // 32 KB logical value
        };
        for (var i = 0; i < 200; i++)
            cacheFolder.Messages.Add(new PstBuilder.MessageSpec { Subject = $"M{i}", BodyText = "b" });
        cacheBuilder.Folders.Add(cacheFolder);

        var cachePath = WritePst("cache-tc.pst", cacheBuilder.Build().Bytes);
        using var ndb = PstNdb.Open(cachePath, new PstLimits { MaxFileReadBytes = 128 * 1024 }, Ct);
        var contentsNode = ndb.Nodes.First(n => (n.Nid & 0x1F) == 0x0E && n.BidSub != 0);
        var subs = ndb.ReadSubnodes(contentsNode.BidSub, Ct);
        var rows = PstLtp.ReadTableContext(ndb, contentsNode.BidData, subs, Ct);
        Assert.Equal(200, rows.Count);
        foreach (var (_, props) in rows)
            Assert.Equal(16_000, props.GetString(0x3001)!.Length);
        Assert.True(ndb.FileReadBytes < 128 * 1024);
    }

    [Fact]
    public void Read_byte_budgets_refuse_aliased_message_and_file_overruns()
    {
        var leaf8k = new byte[8000];
        Array.Fill(leaf8k, (byte)'B');

        // Per-message read budget: 10 distinct attachments all pointing to a 32 KB aliased data tree (320 KB > 100 KB).
        var msgBuilder = new PstBuilder();
        var msgFolder = new PstBuilder.FolderSpec("Inbox");
        msgFolder.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Aliased attachments",
            BodyText = "boom",
            SharedBinaryAttachments = (leaf8k, RepeatBlocks: 4, Count: 10),
        });
        msgBuilder.Folders.Add(msgFolder);

        var msgPst = WritePst("msg-budget.pst", msgBuilder.Build().Bytes);
        var msgOut = Path.Combine(fx.NewFolder(), "msg-budget.zip");
        var msgEx = Assert.Throws<ConversionRefusedException>(() =>
            PstFile.ExportToZip(msgPst, msgOut, limits: new PstLimits { MaxMessageReadBytes = 100 * 1024 }, cancellationToken: Ct));
        Assert.Equal("error.document_too_large", msgEx.ErrorKey);

        // Per-file read budget: 10 messages each with a 24 KB attachment (240 KB total > 100 KB, each under message cap).
        var payload24k = new byte[24_000];
        Array.Fill(payload24k, (byte)'C');
        var fileBuilder = new PstBuilder();
        var fileFolder = new PstBuilder.FolderSpec("Inbox");
        for (var i = 0; i < 10; i++)
        {
            fileFolder.Messages.Add(new PstBuilder.MessageSpec
            {
                Subject = $"Big {i}",
                BodyText = "hi",
                Attachments = { ("part.bin", payload24k, "application/octet-stream", null) },
            });
        }
        fileBuilder.Folders.Add(fileFolder);

        var filePst = WritePst("file-budget.pst", fileBuilder.Build().Bytes);
        var fileOut = Path.Combine(fx.NewFolder(), "file-budget.zip");
        var fileEx = Assert.Throws<ConversionRefusedException>(() =>
            PstFile.ExportToZip(filePst, fileOut, limits: new PstLimits { MaxFileReadBytes = 100 * 1024 }, cancellationToken: Ct));
        Assert.Equal("error.document_too_large", fileEx.ErrorKey);
    }

    [Fact]
    public async Task Embedded_message_duplicates_cycles_and_fanout_are_bounded()
    {
        // 1. Repeated attachment NID rows pointing to the same embedded message are skipped.
        var dupBuilder = new PstBuilder();
        var dupFolder = new PstBuilder.FolderSpec("Inbox");
        dupFolder.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Duplicate attNid",
            BodyText = "outer",
            OrderedAttachments =
            {
                new PstBuilder.EmbeddedMessageSpec(
                    new PstBuilder.MessageSpec { Subject = "Inner", BodyText = "inside" },
                    DuplicateRowCount: 50),
            },
        });
        dupBuilder.Folders.Add(dupFolder);

        var dupPath = WritePst("dup-emb.pst", dupBuilder.Build().Bytes);
        using (var pst = PstFile.Open(dupPath, cancellationToken: Ct))
        {
            var planned = pst.PlanMessages(Ct);
            var mail = pst.ReadMessage(Assert.Single(planned).MessageNid, Ct);
            var single = Assert.IsType<OutlookMessageAttachment>(Assert.Single(mail.Attachments));
            Assert.Equal("Inner", single.Message.Subject);
        }

        // 2. Self-cycle on (BidData, BidSub) along the embedding path is skipped.
        var cycleBuilder = new PstBuilder();
        var cycleFolder = new PstBuilder.FolderSpec("Inbox");
        cycleFolder.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Self cycle",
            BodyText = "cycle body",
            EmbedSelfCycle = true,
        });
        cycleBuilder.Folders.Add(cycleFolder);

        var cyclePath = WritePst("cycle-emb.pst", cycleBuilder.Build().Bytes);
        using (var pst = PstFile.Open(cyclePath, cancellationToken: Ct))
        {
            var planned = pst.PlanMessages(Ct);
            var mail = pst.ReadMessage(Assert.Single(planned).MessageNid, Ct);
            Assert.Empty(mail.Attachments);
        }

        // 3. Fan-out DAG (12 x 12 = 156 embedded messages) is capped cleanly without throwing.
        var leaf = new PstBuilder.MessageSpec { Subject = "Leaf", BodyText = "leaf" };
        var mid = new PstBuilder.MessageSpec
        {
            Subject = "Mid",
            BodyText = "mid",
            SharedEmbeddedAttachments = (leaf, Count: 12),
        };
        var root = new PstBuilder.MessageSpec
        {
            Subject = "Fan-out root",
            BodyText = "root",
            SharedEmbeddedAttachments = (mid, Count: 12),
        };
        var fanBuilder = new PstBuilder();
        var fanFolder = new PstBuilder.FolderSpec("Inbox");
        fanFolder.Messages.Add(root);
        fanBuilder.Folders.Add(fanFolder);

        var fanPath = WritePst("fanout-emb.pst", fanBuilder.Build().Bytes);
        var fanZip = Path.Combine(fx.NewFolder(), "fanout.zip");
        PstFile.ExportToZip(fanPath, fanZip, limits: new PstLimits { MaxEmbeddedMessagesPerMessage = 5 }, cancellationToken: Ct);

        using var archive = ZipFile.OpenRead(fanZip);
        var eml = await MimeMessage.LoadAsync(Assert.Single(archive.Entries).Open(), Ct);
        static int CountEmbedded(MimeMessage message)
        {
            var count = 0;
            foreach (var part in message.Attachments.OfType<MessagePart>())
            {
                count++;
                if (part.Message is not null)
                    count += CountEmbedded(part.Message);
            }
            return count;
        }
        Assert.Equal(5, CountEmbedded(eml));
    }

    [Fact]
    public async Task Ansi_folder_names_use_store_codepage()
    {
        var builder = new PstBuilder
        {
            IsUnicode = false,
            StoreCodePage = 949,
        };
        var inbox = new PstBuilder.FolderSpec("받은 편지함");
        inbox.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "안녕하세요",
            SenderName = "홍길동",
            SenderEmail = "hong@example.com",
            BodyText = "한글 본문입니다.",
        });
        builder.Folders.Add(inbox);

        var pst = WritePst("ansi-cp949.pst", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(pst, "zip");

        using var zip = ZipFile.OpenRead(zipPath);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("받은 편지함/1 - 안녕하세요.eml", entry.FullName);
        var msg = await MimeMessage.LoadAsync(entry.Open(), Ct);
        Assert.Equal("안녕하세요", msg.Subject);
        Assert.Contains("한글 본문입니다.", msg.TextBody);
    }

    [Fact]
    public async Task Euc_kr_codepage_is_read_as_cp949_in_an_ansi_pst()
    {
        // Outlook marks mail that arrived as euc-kr with code page 51949, strict EUC-KR, which holds only the 2,350
        // Hangul syllables of KS X 1001. The bytes are CP949, so 똠 and 뷁 came out as junk.
        var builder = new PstBuilder
        {
            IsUnicode = false,
            StoreCodePage = 949,
        };
        var inbox = new PstBuilder.FolderSpec("받은 편지함");
        inbox.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "똠방각하 회의",
            SenderName = "홍길동",
            SenderEmail = "hong@example.com",
            BodyText = "뷁 본문입니다.",
            CodePage = 51949,
        });
        builder.Folders.Add(inbox);

        var pst = WritePst("ansi-euc-kr.pst", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(pst, "zip");

        using var zip = ZipFile.OpenRead(zipPath);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("받은 편지함/1 - 똠방각하 회의.eml", entry.FullName);
        var msg = await MimeMessage.LoadAsync(entry.Open(), Ct);
        Assert.Equal("똠방각하 회의", msg.Subject);
        Assert.Contains("뷁 본문입니다.", msg.TextBody);
    }

    [Fact]
    public async Task Euc_kr_codepage_is_read_as_cp949_in_an_html_body()
    {
        // A Unicode PST keeps the HTML body as the bytes the mail arrived in, decoded with the message's code page.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var html = Encoding.GetEncoding(949).GetBytes("<html><body><p>똠방각하 회의</p></body></html>");
        var builder = new PstBuilder();
        var inbox = new PstBuilder.FolderSpec("Inbox");
        inbox.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Meeting",
            SenderName = "Hong",
            SenderEmail = "hong@example.com",
            BodyHtmlBytes = html,
            CodePage = 51949,
        });
        builder.Folders.Add(inbox);

        var pst = WritePst("unicode-euc-kr-html.pst", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(pst, "zip");

        using var zip = ZipFile.OpenRead(zipPath);
        var msg = await MimeMessage.LoadAsync(Assert.Single(zip.Entries).Open(), Ct);
        Assert.Contains("똠방각하 회의", msg.HtmlBody);
    }

    [Fact]
    public async Task Pst_preserves_interleaved_file_and_embedded_message_attachment_order()
    {
        var builder = new PstBuilder();
        var inbox = new PstBuilder.FolderSpec("Inbox");
        inbox.Messages.Add(new PstBuilder.MessageSpec
        {
            Subject = "Ordered attachments",
            SenderName = "Alice",
            SenderEmail = "alice@example.com",
            BodyText = "See items in order.",
            OrderedAttachments =
            {
                new PstBuilder.FileAttachmentSpec("first.txt", "one"u8.ToArray(), "text/plain"),
                new PstBuilder.EmbeddedMessageSpec(new PstBuilder.MessageSpec { Subject = "Middle mail", BodyText = "mid" }),
                new PstBuilder.FileAttachmentSpec("last.txt", "two"u8.ToArray(), "text/plain"),
            },
        });
        builder.Folders.Add(inbox);

        var pst = WritePst("ordered-att.pst", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(pst, "zip");

        using var zip = ZipFile.OpenRead(zipPath);
        var eml = await MimeMessage.LoadAsync(Assert.Single(zip.Entries).Open(), Ct);
        var attachments = eml.Attachments.ToList();
        Assert.Equal(3, attachments.Count);
        Assert.Equal("first.txt", Assert.IsAssignableFrom<MimePart>(attachments[0]).FileName);
        Assert.Equal("Middle mail", Assert.IsType<MessagePart>(attachments[1]).Message!.Subject);
        Assert.Equal("last.txt", Assert.IsAssignableFrom<MimePart>(attachments[2]).FileName);
    }

    [Fact]
    public void Table_context_row_offset_overflow_is_refused()
    {
        // Build a folder with 2 messages (rowSize = 5 bytes, row matrix = 10 bytes).
        // Patch the second row's dwRowIndex to 0x33333334: in 32-bit int math, 0x33333334 * 5 wraps to 4
        // (within the 10-byte block!), while 64-bit long math catches the out-of-range offset cleanly.
        var builder = new PstBuilder();
        var inbox = new PstBuilder.FolderSpec("Inbox");
        inbox.Messages.Add(new PstBuilder.MessageSpec { Subject = "One", BodyText = "1" });
        inbox.Messages.Add(new PstBuilder.MessageSpec { Subject = "Two", BodyText = "2" });
        builder.Folders.Add(inbox);

        var bytes = builder.Build().Bytes;
        uint targetMsgNid;
        using (var pst = PstFile.Open(new MemoryStream(bytes), ownsStream: true, cancellationToken: Ct))
            targetMsgNid = pst.PlanMessages(Ct)[1].MessageNid;

        // Locate the 8-byte BTH leaf entry (dwRowID = targetMsgNid, dwRowIndex = 1) inside the unencrypted PST.
        var needle = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(needle, targetMsgNid);
        BinaryPrimitives.WriteUInt32LittleEndian(needle.AsSpan(4), 1);
        var index = bytes.AsSpan().IndexOf(needle);
        Assert.True(index > 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index + 4), 0x33333334u);

        using var badPst = PstFile.Open(new MemoryStream(bytes), ownsStream: true, cancellationToken: Ct);
        var ex = Assert.Throws<ConversionRefusedException>(() => badPst.PlanMessages(Ct));
        Assert.Equal("error.pst_invalid", ex.ErrorKey);
    }
}
