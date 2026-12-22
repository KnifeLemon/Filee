// Linux keeps the update workspace and the install folder under XDG_DATA_HOME only when it is an absolute path, as the
// XDG spec, .NET and the rest of Filee do (#2125). The variable belongs to the whole process: no test runs beside these.

using Filee.App.Services;

namespace Filee.App.Tests;

[Collection("XDG_DATA_HOME")]
public class UpdateXdgDataHomeTests
{
    [Theory]
    [InlineData("data")]
    [InlineData("./data")]
    public void A_relative_XDG_DATA_HOME_is_ignored(string relative)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "XDG_DATA_HOME is read on Linux only");
        var before = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", relative);
            var share = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

            Assert.Equal(Path.Combine(share, "filee"), UpdateService.GetDefaultWorkspaceBaseDirectory());
            if (!UpdateService.IsLinuxInstalled(AppContext.BaseDirectory))
                Assert.Equal(Path.Combine(share, "filee", "application"), UpdateService.GetLinuxInstallDirectory());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", before);
        }
    }

    [Fact]
    public void An_absolute_XDG_DATA_HOME_is_used()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "XDG_DATA_HOME is read on Linux only");
        var before = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        try
        {
            // A folder that isn't there yet (a new account): still the folder, not "" (GetFolderPath's check).
            var data = Path.Combine(Path.GetTempPath(), $"filee-xdg-{Guid.NewGuid():N}");
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", data);

            Assert.Equal(Path.Combine(data, "filee"), UpdateService.GetDefaultWorkspaceBaseDirectory());
            if (!UpdateService.IsLinuxInstalled(AppContext.BaseDirectory))
                Assert.Equal(Path.Combine(data, "filee", "application"), UpdateService.GetLinuxInstallDirectory());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", before);
        }
    }
}

[CollectionDefinition("XDG_DATA_HOME", DisableParallelization = true)]
public sealed class XdgDataHomeCollection;
