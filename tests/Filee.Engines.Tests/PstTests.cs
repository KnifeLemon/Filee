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
    public async Task Ost_file_is_refused_with_ost_key()
    {
        var builder = new PstBuilder { ClientMagic = 0x4F53 }; // "SO"
        builder.Folders.Add(new PstBuilder.FolderSpec("Inbox"));
        var pst = WritePst("cache.pst", builder.Build().Bytes);

        var job = await fx.ConvertAsync([pst], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.pst_ost_unsupported", Assert.Single(job.Files).ErrorKey);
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

        // Total output byte cap
        var outZip = Path.Combine(fx.NewFolder(), "tiny.zip");
        var outEx = Assert.Throws<ConversionRefusedException>(() =>
            PstFile.ExportToZip(samplePath, outZip, limits: new PstLimits { MaxTotalOutputBytes = 64 }, cancellationToken: Ct));
        Assert.Equal("error.document_too_large", outEx.ErrorKey);
        Assert.False(File.Exists(outZip));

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
            Subject = "CON",
            SenderName = "Sender",
            SenderEmail = "s@example.com",
            BodyText = "second",
        });
        builder.Folders.Add(evil1);
        builder.Folders.Add(evil2);

        var pst = WritePst("names.pst", builder.Build().Bytes);
        var zipPath = await ConvertOkAsync(pst, "zip");

        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal(2, zip.Entries.Count);
        foreach (var entry in zip.Entries)
        {
            Assert.DoesNotContain("..", entry.FullName, StringComparison.Ordinal);
            Assert.DoesNotContain("\\", entry.FullName, StringComparison.Ordinal);
            Assert.DoesNotContain(":", entry.FullName, StringComparison.Ordinal);
            Assert.False(Path.IsPathRooted(entry.FullName));
        }
        // Duplicate sibling folder names are de-duplicated with " (2)"
        var folders = zip.Entries.Select(e => e.FullName.Split('/')[0]).Order(StringComparer.Ordinal).ToList();
        Assert.NotEqual(folders[0], folders[1]);
        Assert.EndsWith(" (2)", folders[1], StringComparison.Ordinal);

        // Also extract to folder and verify nothing escapes outside the output folder
        var extracted = await ConvertOkAsync(pst, FormatRegistry.Folder);
        var files = Directory.GetFiles(extracted, "*.eml", SearchOption.AllDirectories);
        Assert.Equal(2, files.Length);
    }

    [Fact]
    public async Task Existing_output_survives_a_failed_conversion()
    {
        var dir = fx.NewFolder();
        var pst = Path.Combine(dir, "broken.pst");
        File.WriteAllBytes(pst, new PstBuilder { PasswordHash = 42 }.Build().Bytes);

        var existingZip = Path.Combine(dir, "broken.zip");
        var sentinel = "keep my existing zip intact"u8.ToArray();
        File.WriteAllBytes(existingZip, sentinel);

        var preset = new Preset
        {
            TargetFormat = "zip",
            Output = { Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([pst], preset);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.pst_password_protected", Assert.Single(job.Files).ErrorKey);
        Assert.True(File.Exists(existingZip));
        Assert.Equal(sentinel, File.ReadAllBytes(existingZip));
    }
}
