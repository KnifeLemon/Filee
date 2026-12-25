// 7-Zip (https://www.7-zip.org, LGPL-2.1), an independent reader and writer of archives and disk images, for tests only: it
// makes archives Filee didn't write and checks the ones Filee and the tests' builders do. Filee neither ships nor runs it.
// It is looked for in engines/7zip in the repository, where build/fetch-engines.ps1 -Only 7zip puts it (on Linux and macOS
// build/fetch-portable-engines.ps1); without it these tests are skipped.

namespace Filee.Engines.Tests;

internal static class SevenZipProgram
{
    public const string Missing = "7-Zip not found (pwsh build/fetch-engines.ps1 -Only 7zip)";

    /// <summary>The program, or null when it wasn't fetched.</summary>
    public static string? Executable { get; } = Find();

    /// <summary>Unpacks <paramref name="archive"/>; entries whose names clash are numbered.</summary>
    public static Task ExtractAsync(string archive, string folder) => ArchiveBuilders.Run7zAsync("x", "-y", "-aou", "-o" + folder, archive);

    private static string? Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Filee.slnx")))
                return Path.Combine(dir.FullName, "engines", "7zip", OperatingSystem.IsWindows() ? "7z.exe" : "7zz") is var exe && File.Exists(exe) ? exe : null;
        return null;
    }
}
