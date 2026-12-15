using Filee.App.Services;

namespace Filee.App.Tests;

public sealed class UnixPortableUpdatePathsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filee-portable-paths-").FullName;

    [Theory]
    [InlineData("ancestor", true)]
    [InlineData("nested", true)]
    [InlineData("root", false)]
    [InlineData("filee.portable", false)]
    [InlineData("Filee", false)]
    public void Only_ancestor_links_are_allowed(string linkedEntry, bool allowed)
    {
        if (OperatingSystem.IsWindows())
            return;

        var parent = Directory.CreateDirectory(Path.Combine(_root, "parent")).FullName;
        var root = Directory.CreateDirectory(Path.Combine(parent, "package")).FullName;
        var exe = Path.Combine(root, "Filee");
        var marker = Path.Combine(root, "filee.portable");
        File.WriteAllText(exe, "test");
        File.WriteAllText(marker, "");

        var alias = Path.Combine(_root, "alias");
        if (linkedEntry == "ancestor")
        {
            Directory.CreateSymbolicLink(alias, parent);
            exe = Path.Combine(alias, "package", "Filee");
        }
        else if (linkedEntry == "nested")
        {
            var linkedParent = Path.Combine(_root, "linked-parent");
            Directory.CreateSymbolicLink(linkedParent, _root);
            Directory.CreateSymbolicLink(alias, Path.Combine(linkedParent, "parent"));
            exe = Path.Combine(alias, "package", "Filee");
        }
        else if (linkedEntry == "root")
        {
            Directory.CreateSymbolicLink(alias, root);
            exe = Path.Combine(alias, "Filee");
        }
        else
        {
            var linkedFile = Path.Combine(root, linkedEntry);
            File.Move(linkedFile, alias);
            File.CreateSymbolicLink(linkedFile, alias);
        }

        if (allowed)
            Assert.Equal(UnixPortableUpdatePaths.ResolveRoot(Path.Combine(root, "Filee")), UnixPortableUpdatePaths.ResolveRoot(exe));
        else
            Assert.Throws<InvalidDataException>(() => UnixPortableUpdatePaths.ResolveRoot(exe));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Linux_swap_preserves_portable_data_and_restores_files_if_restart_fails(bool restartSucceeds)
    {
        if (!OperatingSystem.IsLinux())
            return;

        var target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        var staging = Directory.CreateDirectory(Path.Combine(_root, "staging")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(target, "data")).FullName;
        var executable = Path.Combine(target, "Filee");
        var stagedExecutable = Path.Combine(staging, "Filee");
        var marker = Path.Combine(target, "filee.portable");
        var failureMarker = Path.Combine(data, ".update-failed");
        File.WriteAllText(executable, "old");
        File.WriteAllText(stagedExecutable, "new");
        File.SetUnixFileMode(stagedExecutable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.WriteAllText(marker, "marker");
        File.WriteAllText(Path.Combine(staging, "filee.portable"), "replacement");
        File.WriteAllText(Path.Combine(data, "settings.json"), "settings");
        File.CreateSymbolicLink(Path.Combine(staging, "filee-cli"), "Filee");

        var launches = new List<string[]>();
        var result = PortableUpdateHelper.Run(new(int.MaxValue, target, Path.Combine(data, "update.log"), failureMarker, staging),
            start =>
            {
                Assert.Equal(executable, start.FileName);
                launches.Add(start.ArgumentList.ToArray());
                return restartSucceeds || launches.Count > 1;
            }, stagedExecutable);

        Assert.Equal(restartSucceeds ? 0 : 1, result);
        Assert.Equal(restartSucceeds ? "new" : "old", File.ReadAllText(executable));
        Assert.Equal("marker", File.ReadAllText(marker));
        Assert.Equal("settings", File.ReadAllText(Path.Combine(data, "settings.json")));
        Assert.Equal(["--background", "--whats-new"], launches[0]);
        Assert.Equal(!restartSucceeds, File.Exists(failureMarker));
        if (restartSucceeds)
        {
            Assert.True(File.GetUnixFileMode(executable).HasFlag(UnixFileMode.UserExecute));
            Assert.Equal("Filee", new FileInfo(Path.Combine(target, "filee-cli")).LinkTarget);
            var backup = Path.Combine(target, $".backup-{int.MaxValue}");
            Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "Filee")));
            UpdateService.CleanupPortableUpdateArtifacts(target, _root);
            Assert.False(Directory.Exists(backup));
            Assert.Equal("new", File.ReadAllText(executable));
            Assert.Equal("settings", File.ReadAllText(Path.Combine(data, "settings.json")));
        }
        else
        {
            Assert.Equal(["--background"], launches[1]);
            Assert.False(Path.Exists(Path.Combine(target, "filee-cli")));
        }
    }

    public void Dispose() => Directory.Delete(_root, true);
}
