// The Meta key goes by each system's own name: Win on Windows, Super on Linux, ⌘ on macOS (#2126). On macOS the
// summary keeps its symbol ⌃ for Control, and writes ⌥ Option out as the Shortcuts button does (#2450).

using Filee.App.Services;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public class GestureTextTests
{
    [Fact]
    public void The_meta_key_has_the_name_of_this_system()
    {
        var expected = OperatingSystem.IsMacOS() ? "⌘" : OperatingSystem.IsLinux() ? "Super" : "Win";

        Assert.Equal(expected, GestureText.Modifiers(ModifierKeys.Meta));
    }

    [Fact]
    public void The_summary_keeps_its_own_control_and_option_names()
    {
        var expected = OperatingSystem.IsMacOS() ? "⌃ + ⌥ Option" : "Ctrl + Alt";

        Assert.Equal(expected, GestureText.Modifiers(ModifierKeys.Ctrl | ModifierKeys.Alt));
    }
}
