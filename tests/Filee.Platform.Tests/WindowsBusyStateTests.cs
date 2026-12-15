// The update notice waits while a full-screen game or video, or a presentation, is in front: which of the shell's
// notification states count as busy.

using System.Runtime.Versioning;
using Filee.Platform.Windows;

namespace Filee.Platform.Tests;

// Plain checks: they run on every OS, the class is only marked for the Windows-only type.
[SupportedOSPlatform("windows")]
public sealed class WindowsBusyStateTests
{
    [Theory]
    [InlineData(1, false)] // QUNS_NOT_PRESENT: locked or screen saver, the card waits on screen
    [InlineData(2, true)]  // QUNS_BUSY: a full-screen app, or Presentation Settings
    [InlineData(3, true)]  // QUNS_RUNNING_D3D_FULL_SCREEN: a full-screen Direct3D game
    [InlineData(4, true)]  // QUNS_PRESENTATION_MODE
    [InlineData(5, false)] // QUNS_ACCEPTS_NOTIFICATIONS
    [InlineData(6, false)] // QUNS_QUIET_TIME: a new account's first hour
    [InlineData(7, false)] // QUNS_APP: any Store app, windowed ones too
    [InlineData(0, false)] // not a state
    public void Full_screen_and_presentations_count_as_busy(int state, bool busy) =>
        Assert.Equal(busy, WindowsPlatformServices.IsBusyState(state));

    [Fact]
    public void The_shell_answers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "SHQueryUserNotificationState is Windows'.");
        Assert.True(NativeMethods.SHQueryUserNotificationState(out var state) >= 0);
        Assert.InRange(state, NativeMethods.QUNS_NOT_PRESENT, NativeMethods.QUNS_APP);
        _ = new WindowsPlatformServices().IsUserBusy();
    }
}
