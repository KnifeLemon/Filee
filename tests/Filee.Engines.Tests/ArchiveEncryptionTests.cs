// Password-protected ZIP, 7z and RAR archives read in-process (#1791): the right, a wrong and no password,
// plain entries beside encrypted ones, encrypted names, damaged and cut-off data, volumes, keys that would take forever,
// cancelling. The archives come from EncryptedArchiveBuilders and ArchiveFormatBuilders; where 7-Zip is there it
// checks those builders, and Filee unpacks what 7-Zip encrypts. The primitives are checked against published vectors.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.ArchiveFormatBuilders;

namespace Filee.Engines.Tests;

public class ArchiveEncryptionTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Password = "test pässword 열쇠";

    /// <summary>For ZIPs 7-Zip opens: it reads their passwords in the system's code page, which may lack the letters above.</summary>
    private const string PlainPassword = "test password";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly List<TestEntry> Files =
    [
        new("a.txt", Words(50_000)),
        new("docs", null),
        new("docs/noise.bin", Noise(70_001, 3)),
        new("docs/small.bin", Noise(5, 4)),
        new("empty.txt", []),
        new("large.txt", [.. Words(200_000), .. Noise(150_000, 9)]),
    ];

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private Task<string> UnpackAsync(string archive, string format, string? password) => UnpackUntilAsync(archive, format, password, Ct);

    private async Task<string> UnpackUntilAsync(string archive, string format, string? password, CancellationToken cancellationToken)
    {
        var scratch = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "scratch")).FullName;
        return await new ArchiveExtractor(password: password).ExtractAsync(archive, format, scratch, cancellationToken);
    }

    private async Task AssertUnpacksAsync(string archive, string format, string? password, IReadOnlyList<TestEntry> entries)
    {
        var folder = await UnpackAsync(archive, format, password);
        foreach (var entry in entries)
        {
            var path = Path.Combine(folder, entry.Name.TrimEnd('/'));
            if (entry.IsFolder)
            {
                Assert.True(Directory.Exists(path), entry.Name);
                continue;
            }
            Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(entry.Data), entry.Name);
            Assert.Equal(entry.Time, File.GetLastWriteTime(path));
        }
        Assert.Equal(entries.Count(e => !e.IsFolder), Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>The archive asks for a password, says a wrong one is wrong, and names neither.</summary>
    private async Task AssertAsksAsync(string archive, string format, string wrong = "not the password")
    {
        var none = await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(archive, format, null));
        Assert.False(none.WrongPassword);
        Assert.Contains("password-protected", none.Message);
        var error = await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(archive, format, wrong));
        Assert.True(error.WrongPassword);
        Assert.Contains("the password is wrong", error.Message);
        Assert.DoesNotContain(wrong, error.Message);
    }

    private async Task<string> DamagedAsync(string archive, string format, string? password = Password) =>
        (await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(archive, format, password))).Message;

    /// <summary>7-Zip, where it is installed, reads the archive with the password: the builder is right about the format.</summary>
    private static async Task SevenZipAgreesAsync(string archive, string password = Password)
    {
        if (SevenZipExe is not null)
            await Run7zAsync("t", "-sccUTF-8", "-p" + password, archive);
    }

    // ───────── The primitives, against published vectors ─────────

    [Fact]
    public void Hash_rounds_match_the_fips_180_vectors()
    {
        // The one-million-"a" messages of FIPS 180, as 2^6 rounds of 15,625, without a round number.
        var locked = new ArchiveLock("x", "x", Ct);
        var seed = Encoding.ASCII.GetBytes(new string('a', 15_625));
        Assert.Equal("CDC76E5C9914FB9281A1C7E284D73E67F1809A48A497200E046D39CCC7112CD0",
            Convert.ToHexString(locked.HashRounds(HashAlgorithmName.SHA256, seed, 6, 0)));
        Assert.Equal("34AA973CD4C4DAA4F61EEB2BDBAD27316534016F",
            Convert.ToHexString(locked.HashRounds(HashAlgorithmName.SHA1, seed, 6, 0, (_, _) => { })));
    }

    [Fact]
    public void Cbc_matches_the_nist_vector()
    {
        // SP 800-38A, F.2.6 (CBC-AES256.Decrypt).
        var key = Convert.FromHexString("603DEB1015CA71BE2B73AEF0857D77811F352C073B6108D72D9810A30914DFF4");
        var iv = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        var cipher = Convert.FromHexString("F58C4C04D6E5F1BA779EABFB5F7BFBD69CFC4E967EDB808D679F777BC6702C7D"
                                           + "39F23369A9D9BACFA530E26304231461B2EB05E2C39BE9FCDA6C19078C6A9D1B");
        using var stream = new CbcReadStream(new MemoryStream(cipher), key, iv, "x");
        var plain = new byte[64];
        stream.ReadExactly(plain);
        Assert.Equal("6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E51"
                     + "30C81C46A35CE411E5FBC1191A0A52EFF69F2445DF4F9B17AD2B417BE66C3710", Convert.ToHexString(plain));
        Assert.Equal(0, stream.Read(plain));
    }

    // ───────── ZIP ─────────

    private static List<ZipLockedEntry> Mixed(ZipLock locked, int method) =>
        [.. Files.Select((e, i) => new ZipLockedEntry(e.IsFolder ? e with { Name = e.Name + "/" } : e, e.IsFolder || i == 3 ? ZipLock.None : locked, method))];

    public static TheoryData<ZipLock, int> ZipKinds()
    {
        var data = new TheoryData<ZipLock, int>();
        foreach (var locked in Enum.GetValues<ZipLock>().Where(l => l != ZipLock.None))
            foreach (var method in new[] { 0, 8, 12, 14 })
                data.Add(locked, method);
        return data;
    }

    [Theory]
    [MemberData(nameof(ZipKinds))]
    public async Task Encrypted_zip_unpacks_with_plain_entries_beside(ZipLock locked, int method)
    {
        var zip = Write("locked.zip", EncryptedArchiveBuilders.Zip(Mixed(locked, method), Password));
        if ((locked, method) != (ZipLock.ZipCryptoStreamed, 14)) // 7-Zip wants an end marker in LZMA with a descriptor
            await SevenZipAgreesAsync(Write("plain-password.zip", EncryptedArchiveBuilders.Zip(Mixed(locked, method), PlainPassword)), PlainPassword);
        await AssertUnpacksAsync(zip, "zip", Password, Files);
        await AssertAsksAsync(zip, "zip");
    }

    [Fact]
    public async Task A_password_for_a_plain_archive_is_not_in_the_way()
    {
        await AssertUnpacksAsync(Write("open.zip", EncryptedArchiveBuilders.Zip(Mixed(ZipLock.None, 8), "")), "zip", Password, Files);
        await AssertUnpacksAsync(Write("open.7z", SevenZip(Files)), "7z", Password, Files);
        await AssertUnpacksAsync(Write("open.rar", Rar5(Files)), "rar", Password, Files);
    }

    [Fact]
    public async Task Zip_volumes_and_a_zip_with_something_in_front_unpack()
    {
        var bytes = EncryptedArchiveBuilders.Zip(Mixed(ZipLock.Aes256, 8), Password);
        // Plain pieces: name.zip.001 …
        var first = Write("cut.zip.001", bytes[..40_000]);
        await File.WriteAllBytesAsync(Path.ChangeExtension(first, ".002"), bytes[40_000..], Ct);
        await AssertUnpacksAsync(first, "split", Password, Files);
        await AssertAsksAsync(first, "split");
        // ZIP's own volumes: name.z01 and name.zip.
        var (start, end) = EncryptedArchiveBuilders.ZipVolumes(bytes, second: 3);
        var last = Write("volumes.zip", end);
        await File.WriteAllBytesAsync(Path.ChangeExtension(last, ".z01"), start, Ct);
        await AssertUnpacksAsync(last, "zip", Password, Files);
        await AssertAsksAsync(last, "zip");
        (start, end) = EncryptedArchiveBuilders.ZipVolumes(EncryptedArchiveBuilders.Zip(Mixed(ZipLock.Aes256, 8), PlainPassword), second: 3);
        last = Write("plain-password.zip", end);
        await File.WriteAllBytesAsync(Path.ChangeExtension(last, ".z01"), start, Ct);
        await SevenZipAgreesAsync(last, PlainPassword);
        // Not encrypted, the same way.
        (start, end) = EncryptedArchiveBuilders.ZipVolumes(EncryptedArchiveBuilders.Zip(Mixed(ZipLock.None, 8), ""), second: 5);
        last = Write("plain.zip", end);
        await File.WriteAllBytesAsync(Path.ChangeExtension(last, ".z01"), start, Ct);
        await AssertUnpacksAsync(last, "zip", null, Files);
        // A program in front (a self-extracting ZIP), which the offsets don't count.
        await AssertUnpacksAsync(Write("front.zip", [.. Noise(3_000, 1), .. bytes]), "zip", Password, Files);
    }

    [Fact]
    public async Task A_zip_password_in_the_systems_code_page_opens()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("ko-KR"); // code page 949, as Korean programs wrote it
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            foreach (var locked in new[] { ZipLock.ZipCrypto, ZipLock.Aes256 })
            {
                var zip = Write("korean.zip", EncryptedArchiveBuilders.Zip(Mixed(locked, 8), "비밀번호", Encoding.GetEncoding(949)));
                await AssertUnpacksAsync(zip, "zip", "비밀번호", Files);
                await AssertAsksAsync(zip, "zip", "틀린번호");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public async Task Entries_with_another_password_are_said_to_need_it()
    {
        var entries = Enumerable.Range(0, 8)
            .Select(i => new ZipLockedEntry(new($"{i}.txt", Words(1_000 + i)), ZipLock.Aes128, 8, i == 6 ? "another" : null)).ToList();
        var zip = Write("two.zip", EncryptedArchiveBuilders.Zip(entries, Password));
        Assert.True((await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(zip, "zip", Password))).WrongPassword);
    }

    [Fact]
    public async Task Tampered_zip_data_is_damage_not_a_wrong_password()
    {
        // Stored, so only the authentication code can tell. The data follows the 30-byte header, the name, the extra
        // field, the salt and the check bytes.
        const int data = 30 + 5 + 11 + 16 + 2;
        foreach (var at in new[] { data + 2_500, data + 5_000 + 3 }) // the data, the code itself
        {
            var bytes = EncryptedArchiveBuilders.Zip([new(new("a.txt", Words(5_000)), ZipLock.Aes256, 0)], Password);
            bytes[at] ^= 0x10;
            Assert.Contains("authentication code of a.txt", await DamagedAsync(Write("tampered.zip", bytes), "zip"));
        }
        // Several ZipCrypto entries have let the password through: a checksum that is off is damage.
        var many = EncryptedArchiveBuilders.Zip(
            [.. Enumerable.Range(0, 5).Select(i => new ZipLockedEntry(new($"{i}.txt", Words(1_000 + i)), ZipLock.ZipCrypto, 0))], Password);
        many[600] ^= 1;
        Assert.Contains("checksum error in 0.txt", await DamagedAsync(Write("many.zip", many), "zip"));
        // One entry alone could have let a wrong one through (1 in 256): ask again.
        var single = EncryptedArchiveBuilders.Zip([new(new("0.txt", Words(1_000)), ZipLock.ZipCrypto, 0)], Password);
        single[600] ^= 1;
        var error = await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(Write("single.zip", single), "zip", Password));
        Assert.True(error.WrongPassword);
    }

    [Fact]
    public async Task Every_wrong_password_for_one_zipcrypto_entry_is_refused()
    {
        // About one in 256 passes the check byte; the data then doesn't unpack.
        var zip = Write("one.zip", EncryptedArchiveBuilders.Zip([new(new("a.txt", Words(300)), ZipLock.ZipCrypto)], Password));
        for (var i = 0; i < 600; i++)
            Assert.True((await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(zip, "zip", "wrong" + i))).WrongPassword);
    }

    [Theory]
    [InlineData(ZipLock.ZipCrypto)]
    [InlineData(ZipLock.Aes256)]
    public async Task Lying_and_cut_off_encrypted_zips_are_refused(ZipLock locked)
    {
        var bytes = EncryptedArchiveBuilders.Zip([new(new("a.txt", Words(5_000)), locked, 0)], Password);
        Assert.Contains("damaged or incomplete", await DamagedAsync(Write("cut.zip", bytes[..^40]), "zip"));

        var central = bytes.AsSpan().LastIndexOf("PK\x01\x02"u8);
        foreach (var size in new[] { 5, 1 << 20 }) // less than the encryption takes, more than there is
        {
            var lying = (byte[])bytes.Clone();
            BitConverter.GetBytes(size).CopyTo(lying, central + 20);
            Assert.Contains("damaged or incomplete", await DamagedAsync(Write("lying.zip", lying), "zip"));
        }

        var slip = EncryptedArchiveBuilders.Zip([new(new("../evil.txt", Words(100)), locked)], Password);
        Assert.Contains("outside the target folder", await DamagedAsync(Write("slip.zip", slip), "zip"));
    }

    [Fact]
    public async Task Zip_encryption_filee_does_not_read_is_refused_by_name()
    {
        var bytes = EncryptedArchiveBuilders.Zip([new(new("a.txt", Words(100)), ZipLock.ZipCrypto)], Password);
        bytes[bytes.AsSpan().LastIndexOf("PK\x01\x02"u8) + 8] |= 0x40; // PKWARE's strong encryption
        var error = await Assert.ThrowsAsync<ConversionRefusedException>(() => UnpackAsync(Write("strong.zip", bytes), "zip", Password));
        Assert.Equal(ArchiveExtractor.Unsupported, error.ErrorKey);
    }

    // ───────── 7z ─────────

    [Theory]
    [InlineData(true, false, 10, 0)]
    [InlineData(true, true, 19, 0)]
    [InlineData(true, true, 8, 16)]
    [InlineData(false, false, 0, 1)]
    [InlineData(false, true, 63, 0)]
    public async Task Encrypted_7z_unpacks(bool lzma, bool names, int cycles, int saltSize)
    {
        var archive = Write("locked.7z", SevenZip(Files, lzma, password: Password, lockNames: names, cycles: cycles, salt: Noise(saltSize, 2)));
        await SevenZipAgreesAsync(archive);
        Assert.Null(SevenZipReaderTests.UnreadMethod(archive, Password));
        await AssertUnpacksAsync(archive, "7z", Password, Files);
        await AssertAsksAsync(archive, "7z");
    }

    [Fact]
    public async Task A_tar_in_an_encrypted_7z_unpacks_to_its_files()
    {
        var archive = Write("backup.tar.7z", SevenZip([new("backup.tar", Tar(Files))], password: Password, lockNames: true));
        await AssertUnpacksAsync(archive, "tar7z", Password, Files);
        await AssertAsksAsync(archive, "tar7z");
    }

    [Fact]
    public async Task Damaged_encrypted_7z_is_damage_once_the_password_is_known_to_be_right()
    {
        // The header opened with the password, so data that doesn't match its CRC is damaged.
        var bytes = SevenZip(Files, lzma: false, password: Password, lockNames: true);
        bytes[32 + 60_000] ^= 1;
        Assert.Contains("damaged or incomplete", await DamagedAsync(Write("known.7z", bytes), "7z"));
        // Plain names and nothing unpacked yet: it can as well be the password.
        bytes = SevenZip(Files, lzma: false, password: Password);
        bytes[32 + 100] ^= 1;
        var error = await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(Write("open.7z", bytes), "7z", Password));
        Assert.True(error.WrongPassword);
        Assert.Contains("damaged or incomplete", await DamagedAsync(Write("cut.7z", bytes[..^100]), "7z"));
    }

    /// <summary>An encrypted 7z whose (plain) header asks for another number of rounds than its data was made with.</summary>
    private static byte[] WithRounds(int power)
    {
        var bytes = SevenZip(Files, password: Password);
        var at = bytes.AsSpan().LastIndexOf<byte>([0x24, 0x06, 0xF1, 0x07, 0x01]) + 6;
        Assert.Equal(10 | 0x40, bytes[at]);
        bytes[at] = (byte)(power | 0x40);
        var header = BitConverter.ToInt32(bytes, 12) + 32;
        BitConverter.GetBytes(Crc32.Compute(bytes.AsSpan(header))).CopyTo(bytes, 28);
        BitConverter.GetBytes(Crc32.Compute(bytes.AsSpan(12, 20))).CopyTo(bytes, 8);
        return bytes;
    }

    [Theory]
    [InlineData(25)]
    [InlineData(62)]
    public async Task A_7z_key_that_takes_too_long_is_refused(int power)
    {
        Assert.Contains($"2^{power} rounds", await DamagedAsync(Write("slow.7z", WithRounds(power)), "7z"));
        Assert.Contains($"2^{power} rounds", await DamagedAsync(Write("slow.7z", WithRounds(power)), "7z", null));
    }

    [Fact]
    public async Task Making_a_key_can_be_cancelled()
    {
        // The most rounds allowed, with a long password: far more than the time until the cancel.
        using var cancel = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            UnpackUntilAsync(Write("slow.7z", WithRounds(24)), "7z", new string('x', 2_000), cancel.Token));
    }

    // ───────── RAR ─────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Encrypted_rar4_unpacks(bool names)
    {
        var archive = Write("locked4.rar", EncryptedArchiveBuilders.Rar4(Files, Password, names));
        await SevenZipAgreesAsync(archive);
        await AssertUnpacksAsync(archive, "rar", Password, Files);
        await AssertAsksAsync(archive, "rar");
    }

    /// <summary>RAR 4 hashes passwords its own way once the hash takes whole blocks out of them; 7-Zip checks the builder.</summary>
    [Theory]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(45)]
    [InlineData(127)]
    public async Task Rar4_with_a_long_password_unpacks(int length)
    {
        // Without quotation marks, which 7-Zip's command line reads its own way.
        var password = string.Concat(Enumerable.Range(0, length).Select(i => (char)('#' + i * 7 % 88)));
        List<TestEntry> one = [new("a.txt", Words(5_000))];
        var archive = Write("long4.rar", EncryptedArchiveBuilders.Rar4(one, password));
        await SevenZipAgreesAsync(archive, password);
        await AssertUnpacksAsync(archive, "rar", password, one);
        await AssertAsksAsync(archive, "rar");
    }

    [Fact]
    public void The_hash_for_long_rar4_passwords_is_sha1_while_no_whole_block_comes_from_them()
    {
        // 56 bytes of password and 8 of salt are not enough for a block of their own wherever they start.
        var seed = Noise(64, 5);
        var same = new List<byte[]>();
        var other = new List<byte[]>();
        var locked = new ArchiveLock("a.rar", "", Ct);
        Assert.Equal(locked.HashRounds(HashAlgorithmName.SHA1, seed, 8, 3, (_, h) => same.Add(h)),
            RarSha1.HashRounds((byte[])seed.Clone(), 8, (_, h) => other.Add(h), Ct));
        Assert.Equal(same, other);
        var longer = Noise(66, 5);
        Assert.NotEqual(locked.HashRounds(HashAlgorithmName.SHA1, longer, 8, 3),
            RarSha1.HashRounds((byte[])longer.Clone(), 8, (_, _) => { }, Ct));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task Encrypted_rar5_unpacks(bool names, bool mac, bool check)
    {
        var archive = Write("locked5.rar", EncryptedArchiveBuilders.Rar5(Files, Password, names, mac: mac, check: check));
        await SevenZipAgreesAsync(archive);
        await AssertUnpacksAsync(archive, "rar", Password, Files);
        await AssertAsksAsync(archive, "rar");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Encrypted_rar5_volumes_unpack(bool names)
    {
        var volumes = EncryptedArchiveBuilders.Rar5Volumes(Files, Password, [16_000, 200_000], names);
        var first = Write("set.part1.rar", volumes[0]);
        for (var i = 1; i < volumes.Length; i++)
            await File.WriteAllBytesAsync(first.Replace("part1", $"part{i + 1}"), volumes[i], Ct);
        await SevenZipAgreesAsync(first);
        await AssertUnpacksAsync(first, "rar", Password, Files);
        await AssertAsksAsync(first, "rar");
        File.Delete(first.Replace("part1", "part3"));
        Assert.Contains("damaged or incomplete", await DamagedAsync(first, "rar"));
    }

    [Fact]
    public async Task Damaged_encrypted_rar_is_refused()
    {
        List<TestEntry> one = [new("a.txt", Words(5_000))];
        // RAR 5 checks the password first, so a checksum that is off is damage; the stored one is keyed.
        var rar5 = EncryptedArchiveBuilders.Rar5(one, Password);
        rar5[^2_000] ^= 1;
        Assert.Contains("checksum error in a.txt", await DamagedAsync(Write("a5.rar", rar5), "rar"));
        // RAR 4 with encrypted names: they opened.
        var rar4 = EncryptedArchiveBuilders.Rar4(one, Password, names: true);
        rar4[^2_000] ^= 1;
        Assert.Contains("checksum error in a.txt", await DamagedAsync(Write("a4.rar", rar4), "rar"));
        foreach (var bytes in new[] { rar5, rar4 })
            Assert.Contains("damaged or incomplete", await DamagedAsync(Write("cut.rar", bytes[..^3_000]), "rar"));
        // 2^25 rounds for the key: more than RAR itself takes. The file's block follows the 8-byte signature and the
        // 8-byte main block; the encryption record is its end.
        var slow = EncryptedArchiveBuilders.Rar5(one, Password);
        var salt = slow.AsSpan().IndexOf(Noise(16, "a.txt".Length));
        slow[salt - 1] = 25;
        var end = salt + 16 + 16 + 12;
        BitConverter.GetBytes(Crc32.Compute(slow.AsSpan(20, end - 20))).CopyTo(slow, 16);
        Assert.Contains("2^25 rounds", await DamagedAsync(Write("slow.rar", slow), "rar"));
    }

    // ───────── What 7-Zip encrypts ─────────

    public static TheoryData<string, string> SevenZipSwitches() => new()
    {
        { "zip", "-mem=ZipCrypto" },
        { "zip", "-mem=AES128 -mm=Deflate" },
        { "zip", "-mem=AES192 -mm=Copy" },
        { "zip", "-mem=AES256 -mm=Deflate64" },
        { "zip", "-mem=AES256 -mm=BZip2" },
        { "zip", "-mem=AES256 -mm=LZMA" },
        { "zip", "-mem=AES256 -mm=PPMd" },
        { "zip", "-mem=ZipCrypto -mm=LZMA" },
        { "7z", "-mhe=on" },
        { "7z", "-mhe=off -ms=off" },
        { "7z", "-mhe=on -m0=LZMA" },
        { "7z", "-mhe=on -mf=BCJ2 -m0=LZMA2" },
        { "7z", "-mhe=on -mf=BCJ" },
        { "7z", "-mhe=on -m0=BZip2" },
        { "7z", "-mhe=on -m0=Deflate" },
        { "7z", "-mhe=off -mx=0" },
        { "7z", "-mhe=on -m0=PPMd" },
        { "7z", "-mhe=off -m0=PPMd" },
    };

    [Theory]
    [MemberData(nameof(SevenZipSwitches))]
    public async Task What_7zip_encrypts_unpacks_in_process(string type, string switches)
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the archives this test reads; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "tree");
        // Something with x86 code in it, for the branch filters.
        File.Copy(typeof(Enumerable).Assembly.Location, Path.Combine(tree, "code.dll"));
        var archive = Path.Combine(dir, "locked." + type);
        const string password = "sesame 12!";
        await Run7zAsync(["a", "-t" + type, "-p" + password, .. switches.Split(' '), archive, tree]);

        var folder = await UnpackAsync(archive, type, password);
        Assert.Equal(Snapshot(tree), Snapshot(Path.Combine(folder, "tree")));
        await AssertAsksAsync(archive, type);
    }
}
