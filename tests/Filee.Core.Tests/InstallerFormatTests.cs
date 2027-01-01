// Windows installer programs (.exe, #1369): detected by contents, read-only archive format, and the donuts they open.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;

namespace Filee.Core.Tests;

public class InstallerFormatTests
{
    private static readonly byte[] SevenZipMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    private static byte[] PeWithOverlay(byte[]? overlay)
    {
        var bytes = new byte[0x400 + (overlay?.Length ?? 0)];
        Encoding.ASCII.GetBytes("MZ").CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x3C), 0x40);
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(bytes, 0x40);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x44), 0x14c);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x46), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x54), 224);
        var optional = bytes.AsSpan(0x58, 224);
        BinaryPrimitives.WriteUInt16LittleEndian(optional, 0x10b);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[92..], 16);
        var section = bytes.AsSpan(0x58 + 224, 40);
        Encoding.ASCII.GetBytes(".text").CopyTo(section);
        BinaryPrimitives.WriteUInt32LittleEndian(section[8..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(section[12..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(section[16..], 0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(section[20..], 0x200);
        overlay?.CopyTo(bytes, 0x400);
        return bytes;
    }

    /// <summary>A minimal PE with the legacy Inno pointer at 0x30 and a valid revision 2 offset table.</summary>
    private static byte[] InnoInstaller(bool validCrc = true)
    {
        var bytes = PeWithOverlay(null);
        Array.Resize(ref bytes, 0x800);
        const uint tableOffset = 0x180;
        const uint offset0 = 0x400;
        const uint offset1 = 0x500;
        Encoding.ASCII.GetBytes("Inno").CopyTo(bytes, 0x30);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x34), tableOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x38), ~tableOffset);

        var table = bytes.AsSpan((int)tableOffset, 64);
        Encoding.ASCII.GetBytes("rDlPtS").CopyTo(table);
        table[6] = 0xCD;
        table[7] = 0xE6;
        table[8] = 0xD7;
        table[9] = 0x7B;
        table[10] = 0x0B;
        table[11] = 0x2A;
        BinaryPrimitives.WriteUInt32LittleEndian(table[12..], 2);
        BinaryPrimitives.WriteUInt64LittleEndian(table[16..], (ulong)bytes.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(table[40..], offset0);
        BinaryPrimitives.WriteUInt64LittleEndian(table[48..], offset1);
        var crc = Crc32(table[..60]);
        BinaryPrimitives.WriteUInt32LittleEndian(table[60..], validCrc ? crc : ~crc);
        Encoding.ASCII.GetBytes("Inno Setup Setup Data (6.7.0)").CopyTo(bytes, (int)offset0);
        return bytes;
    }

    private static byte[] SevenZipHeader()
    {
        var bytes = new byte[48];
        SevenZipMagic.CopyTo(bytes, 0);
        bytes[6] = 0;
        bytes[7] = 4;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(12), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(20), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), Crc32(bytes.AsSpan(12, 20)));
        return bytes;
    }

    private static byte[] ZipLocalHeader()
    {
        var bytes = new byte[35];
        new byte[] { 0x50, 0x4B, 0x03, 0x04 }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 5);
        Encoding.ASCII.GetBytes("a.txt").CopyTo(bytes, 30);
        return bytes;
    }

    private static byte[] CabHeader()
    {
        var bytes = new byte[40];
        new byte[] { 0x4D, 0x53, 0x43, 0x46 }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 36);
        bytes[24] = 3;
        bytes[25] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 1);
        return bytes;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    private static string Save(TempDir dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir.Path, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Installer_programs_are_read_only_archives()
    {
        var format = FormatRegistry.Get(FormatRegistry.Installer);
        Assert.Equal(("installer", FormatCategory.Archive, false, false), (format.Id, format.Category, format.Writable, format.Readable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["archive"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal(FormatRegistry.Program, FormatRegistry.FindByExtension("exe")?.Id);
        Assert.Equal(FormatRegistry.Program, FormatRegistry.FindByExtension("dll")?.Id);
        Assert.Equal(FormatRegistry.Program, FormatRegistry.Get(FormatRegistry.Program).Id);
    }

    [Theory]
    [InlineData("nsis")]
    [InlineData("7z")]
    [InlineData("zip")]
    [InlineData("cab")]
    public void Common_installer_markers_are_recognized(string kind)
    {
        byte[] marker = kind switch
        {
            "nsis" => [0, 0, 0, 0, 0xEF, 0xBE, 0xAD, 0xDE, .. Encoding.ASCII.GetBytes("NullsoftInst")],
            "7z" => SevenZipHeader(),
            "zip" => ZipLocalHeader(),
            _ => CabHeader(),
        };
        using var dir = new TempDir();
        var path = Save(dir, "setup.exe", PeWithOverlay(marker));

        var expected = kind switch
        {
            "nsis" => InstallerKind.Nsis,
            "7z" => InstallerKind.SevenZip,
            "zip" => InstallerKind.Zip,
            _ => InstallerKind.Cab,
        };
        Assert.Equal(expected, InstallerFormat.Detect(path));
        Assert.Equal(FormatRegistry.Installer, FormatRegistry.Detect(path)?.Id);
        Assert.True(FormatRegistry.IsProgram(path));
    }

    [Fact]
    public void Inno_installers_are_recognized_from_their_legacy_pointer()
    {
        using var dir = new TempDir();
        var path = Save(dir, "setup.exe", InnoInstaller());

        var table = InstallerFormat.ReadInnoOffsetTable(path);
        Assert.NotNull(table);
        Assert.Equal((2, 0x400L, 0x500L), (table.Value.Revision, table.Value.Offset0, table.Value.Offset1));
        Assert.Equal(InstallerKind.Inno, InstallerFormat.Detect(path));
        Assert.Equal(FormatRegistry.Installer, FormatRegistry.Detect(path)?.Id);
    }

    [Fact]
    public void Malformed_and_non_installer_programs_stay_program_icons()
    {
        using var dir = new TempDir();
        var badCrc = Save(dir, "bad-inno.exe", InnoInstaller(validCrc: false));
        var plain = Save(dir, "tool.exe", PeWithOverlay(null));
        var unknown = Save(dir, "wrapper.exe", PeWithOverlay(Encoding.ASCII.GetBytes("not an installer payload")));
        var text = Save(dir, "notes.exe", Encoding.UTF8.GetBytes("not a PE file"));
        var truncated = Save(dir, "short.exe", [0x4D, 0x5A]);
        var library = Save(dir, "shell.dll", PeWithOverlay([0, 0, 0, 0, 0xEF, 0xBE, 0xAD, 0xDE, .. Encoding.ASCII.GetBytes("NullsoftInst")]));

        Assert.Null(InstallerFormat.ReadInnoOffsetTable(badCrc));
        Assert.Equal(InstallerKind.None, InstallerFormat.Detect(badCrc));
        foreach (var path in new[] { badCrc, plain, unknown, text, truncated, library })
            Assert.Equal(FormatRegistry.Program, FormatRegistry.Detect(path)?.Id);
    }

    [Fact]
    public void Installers_open_the_archives_donut_and_other_programs_keep_images()
    {
        using var dir = new TempDir();
        var installer = Save(dir, "setup.exe", PeWithOverlay([0, 0, 0, 0, 0xEF, 0xBE, 0xAD, 0xDE, .. Encoding.ASCII.GetBytes("NullsoftInst")]));
        var program = Save(dir, "tool.exe", PeWithOverlay(null));
        var zip = Save(dir, "payload.zip", [0x50, 0x4B, 0x05, 0x06, .. new byte[18]]);
        var photo = Save(dir, "photo.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var profiles = BuiltInData.CreateProfiles();
        Assert.Equal("archives", ProfileSelector.Select(profiles, [installer])?.Id);
        Assert.Equal("images", ProfileSelector.Select(profiles, [program])?.Id);
        Assert.Equal("archives", ProfileSelector.Select(profiles, [installer, zip])?.Id);
        Assert.Equal("mixed", ProfileSelector.Select(profiles, [installer, photo])?.Id);
        Assert.Equal("mixed", ProfileSelector.Select(profiles, [installer, program])?.Id);

        profiles.Insert(0, new ToolbarProfile { Id = "mine", Name = "Mine", Extensions = ["exe"] });
        Assert.Equal("mine", ProfileSelector.Select(profiles, [installer])?.Id);
    }
}
