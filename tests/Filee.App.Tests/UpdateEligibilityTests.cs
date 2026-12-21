using Filee.App.Services;

namespace Filee.App.Tests;

public class UpdateEligibilityTests
{
    [Theory]
    [InlineData(true, false, false, true, false, true)]  // Windows installed
    [InlineData(true, false, false, false, true, true)]  // Windows portable
    [InlineData(true, false, false, false, false, false)] // Windows source copy
    [InlineData(false, true, false, true, false, true)]  // Linux installed
    [InlineData(false, true, false, false, true, true)]  // Linux portable
    [InlineData(false, true, false, false, false, false)] // Linux source copy
    [InlineData(false, false, true, true, false, true)]  // macOS installed bundle
    [InlineData(false, false, true, false, true, false)]  // macOS portable marker
    [InlineData(false, false, true, false, false, false)] // macOS source copy
    public void Can_self_update_includes_installed_macos_bundles(
        bool isWindows, bool isLinux, bool isMacOS, bool isInstalled, bool isPortable, bool expected) =>
        Assert.Equal(expected, UpdateService.CanSelfUpdateFor(isWindows, isLinux, isMacOS, isInstalled, isPortable));
}
