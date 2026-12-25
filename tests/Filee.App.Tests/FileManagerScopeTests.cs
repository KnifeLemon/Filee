// Gestures set to "File managers and desktop" also start over file managers other than Explorer (issue #124).

using System.Runtime.Versioning;
using Filee.Platform.Linux;
using Filee.Platform.MacOS;
using Filee.Platform.Windows;

namespace Filee.App.Tests;

// Plain string checks: they run on every OS, the class is only marked for the Windows-only type.
[SupportedOSPlatform("windows")]
public class FileManagerScopeTests
{
    [Theory]
    [InlineData("CabinetWClass", "explorer")]
    [InlineData("Progman", "explorer")]
    [InlineData("WinUIDesktopWin32WindowClass", "Files")]
    [InlineData("dopus.lister", "dopus")]
    [InlineData("TTOTAL_CMD", "TOTALCMD64")]
    [InlineData("ThunderRT6FormDC", "XYplorer")]
    [InlineData("Unknown", "FPilot")] // File Pilot: found by its process name alone
    [InlineData("ATL:ExplorerFrame", "xplorer2_64")] // xplorer² (#1424)
    [InlineData("Zed::Window", "rustyfiles")] // rustyfiles (#1714)
    [InlineData("Zed::Window", "arke")] // Arke (#1790)
    [InlineData("Zed::Window", "arke-0.13.2")] // run as downloaded, with its version (#2394)
    [InlineData("Zed::Window", "Arke_v1.0")]
    public void Explorer_the_desktop_and_other_file_managers_count(string windowClass, string process) =>
        Assert.True(WindowsPlatformServices.IsFileManager(windowClass, process));

    [Theory]
    [InlineData("Chrome_WidgetWin_1", "chrome")]
    [InlineData("Notepad", "notepad")]
    [InlineData("WinUIDesktopWin32WindowClass", "FilesBackup")]
    [InlineData("Notepad", "notepad-0.13.2")]
    [InlineData("Notepad", "Files2")]
    [InlineData("Notepad", "-1.0")]
    [InlineData(null, null)]
    public void Other_programs_dont(string? windowClass, string? process) =>
        Assert.False(WindowsPlatformServices.IsFileManager(windowClass, process));
}

// Plain string checks: they run on every OS, the class is only marked for the Linux-only type.
[SupportedOSPlatform("linux")]
public class LinuxFileManagerScopeTests
{
    [Theory]
    [InlineData("thunar")]
    [InlineData("nautilus")]
    [InlineData("dolphin")]
    [InlineData("xfdesktop")]
    [InlineData("flea")]
    [InlineData("ROX-Filer")]
    [InlineData("rox-filer")]
    [InlineData("rox")]
    [InlineData("ROX-Pinboard")]
    public void Recognized_Linux_file_managers_and_desktops_count(string process) =>
        Assert.True(LinuxPlatformServices.IsFileManager(process));

    [Theory]
    [InlineData("firefox")]
    [InlineData("vivaldi-bin")]
    [InlineData("ROX-FilerBackup")]
    [InlineData("favnyr")] // can't drag files out on Linux, so the donut would never get any
    [InlineData("")]
    [InlineData(null)]
    public void Other_Linux_programs_dont(string? process) =>
        Assert.False(LinuxPlatformServices.IsFileManager(process));
}

// Plain string checks: they run on every OS, the class is only marked for the macOS-only type.
[SupportedOSPlatform("macos")]
public class MacOSFileManagerScopeTests
{
    [Theory]
    [InlineData("Finder")]
    [InlineData("QSpace")] // #2463
    [InlineData("QSpace Pro")]
    [InlineData("qspace pro")]
    public void Recognized_macOS_file_managers_count(string process) =>
        Assert.True(MacOSPlatformServices.IsFileManager(process));

    [Theory]
    [InlineData("Safari")]
    [InlineData("QSpace Helper")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_macOS_programs_dont(string? process) =>
        Assert.False(MacOSPlatformServices.IsFileManager(process));
}
