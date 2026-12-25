// The "copy the selection with Ctrl + C" switch (TriggerGesture.CopySelection) on Settings > Shortcuts, and the keys
// Filee sends for it, which its own global hook must not take for the user's.

using Filee.App.Services.Triggers;
using Filee.App.ViewModels.Pages;
using Filee.Core.Platform;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using SharpHook.Data;

namespace Filee.App.Tests;

public class CopySelectionShortcutTests
{
    private static TriggerGesture Shortcut() => new() { Kind = TriggerKind.KeyChord, Modifiers = ModifierKeys.Ctrl | ModifierKeys.Alt, Key = "Space" };

    [Fact]
    public void Only_a_keyboard_shortcut_where_keys_can_be_sent_offers_the_switch()
    {
        var shortcut = new TriggerGestureViewModel(Shortcut(), new KeyLocalizer(), () => { }, copySelectionAvailable: true);
        Assert.True(shortcut.UsesCopySelection);
        Assert.False(shortcut.CopySelection);

        var drag = new TriggerGestureViewModel(new TriggerGesture { Kind = TriggerKind.Drag }, new KeyLocalizer(), () => { }, copySelectionAvailable: true);
        Assert.False(drag.UsesCopySelection);

        Assert.False(new TriggerGestureViewModel(Shortcut(), new KeyLocalizer(), () => { }).UsesCopySelection);
    }

    [Fact]
    public void Switching_it_saves_the_shortcut()
    {
        var gesture = Shortcut();
        var saves = 0;
        var vm = new TriggerGestureViewModel(gesture, new KeyLocalizer(), () => saves++, copySelectionAvailable: true);

        vm.CopySelection = true;

        Assert.True(gesture.CopySelection);
        Assert.Equal(1, saves);
    }

    [Fact]
    public void The_switch_is_hidden_while_the_clipboard_switch_is_on()
    {
        var vm = new TriggerGestureViewModel(Shortcut(), new KeyLocalizer(), () => { }, clipboardAvailable: true, copySelectionAvailable: true);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Clipboard = true;

        Assert.False(vm.UsesCopySelection);
        Assert.Contains(nameof(vm.UsesCopySelection), changed);
        vm.Clipboard = false;
        Assert.True(vm.UsesCopySelection);
    }

    [Theory]
    [InlineData(KeyCode.VcLeftControl)]
    [InlineData(KeyCode.VcC)]
    public void The_keys_Filee_sends_are_not_taken_for_the_users(KeyCode code)
    {
        using var triggers = new TriggerService(new NullPlatformServices(), NullLogger<TriggerService>.Instance);
        Assert.False(triggers.IsSentCopyKey(code, simulated: true)); // nothing sent: another program's keys count

        triggers.ExpectSentCopy();

        Assert.True(triggers.IsSentCopyKey(code, simulated: true));
        Assert.False(triggers.IsSentCopyKey(code, simulated: false)); // the user's own
        Assert.False(triggers.IsSentCopyKey(KeyCode.VcV, simulated: true));
    }
}
