using Filee.App.Services;

namespace Filee.App.Tests;

public sealed class UnixPortableUpdatePathsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filee-portable-paths-").FullName;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Package_boundaries_keep_macos_data_outside_the_bundle(bool macOS)
    {
        var directory = macOS ? Path.Combine(_root, "Filee.app", "Contents", "MacOS") : _root;
        Directory.CreateDirectory(directory);
        var executable = Path.Combine(directory, "Filee");
        File.WriteAllText(executable, "test");
        Assert.Throws<InvalidDataException>(() => UnixPortableUpdatePaths.Resolve(executable, macOS));
        File.WriteAllText(Path.Combine(_root, "filee.portable"), "");
        var paths = UnixPortableUpdatePaths.Resolve(executable, macOS);
        Assert.Equal(_root, paths.Root);
        Assert.Equal(macOS ? Path.Combine(_root, "Filee.app") : _root, paths.Application);
        Assert.Equal(executable, paths.Executable);
    }

    [Fact]
    public void A_marker_in_the_wrong_folder_does_not_make_a_bundle_portable()
    {
        var directory = Path.Combine(_root, "Filee.app", "Contents", "MacOS");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Filee"), "test");
        File.WriteAllText(Path.Combine(directory, "filee.portable"), "");
        Assert.Throws<InvalidDataException>(() => UnixPortableUpdatePaths.Resolve(Path.Combine(directory, "Filee"), true));
    }

    [Fact]
    public void Translocated_bundles_are_refused()
    {
        var root = Path.Combine(_root, "AppTranslocation", "copy");
        var directory = Path.Combine(root, "Filee.app", "Contents", "MacOS");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Filee"), "test");
        File.WriteAllText(Path.Combine(root, "filee.portable"), "");
        Assert.Throws<InvalidDataException>(() => UnixPortableUpdatePaths.Resolve(Path.Combine(directory, "Filee"), true));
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
            Assert.Equal("old", File.ReadAllText(Path.Combine(target, $".backup-{int.MaxValue}", "Filee")));
        }
        else
        {
            Assert.Equal(["--background"], launches[1]);
            Assert.False(Path.Exists(Path.Combine(target, "filee-cli")));
        }
    }

    public void Dispose() => Directory.Delete(_root, true);
}
