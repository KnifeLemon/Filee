// #2449: on macOS, Finder offers a file dragged with ⌘ held only as a "generic" drag, which Avalonia doesn't pass on,
// so the donut opens but never receives the drop. The Shortcuts page warns under every such gesture's modifier keys.

using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.App.Views.Pages;
using Filee.Core.Localization;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public class CmdDropWarningTests
{
    private const string Key = "triggers.cmd_drop_warning";

    /// <summary>The gestures whose cards show the warning, found by the visible lines that carry it.</summary>
    private static List<TriggerGestureViewModel> Warned(Window window, string text) =>
        window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Text == text && t.IsEffectivelyVisible)
            .Select(t => Assert.IsType<TriggerGestureViewModel>(t.DataContext))
            .ToList();

    [AvaloniaFact]
    public void Only_a_drag_with_cmd_on_macos_is_warned_about_and_the_warning_follows_the_keys_and_the_language()
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var before = store.Settings.Triggers.Select(t => t.Clone()).ToList();
        Window? window = null;
        try
        {
            store.Settings.Triggers.Clear();
            store.Settings.Triggers.AddRange([
                new TriggerGesture { Kind = TriggerKind.Drag, Modifiers = ModifierKeys.Meta },
                new TriggerGesture { Kind = TriggerKind.Drag, Modifiers = ModifierKeys.Alt },
                new TriggerGesture { Kind = TriggerKind.Drag, Modifiers = ModifierKeys.Meta | ModifierKeys.Shift },
                new TriggerGesture { Kind = TriggerKind.Hold, Modifiers = ModifierKeys.Meta },
                new TriggerGesture { Kind = TriggerKind.KeyChord, Modifiers = ModifierKeys.Meta, Key = "F" },
                new TriggerGesture { Kind = TriggerKind.Click, Modifiers = ModifierKeys.Meta },
            ]);
            var vm = new TriggersPageViewModel(store, loc);
            window = new Window { Content = new TriggersPage { DataContext = vm }, Width = 800, Height = 3000 };
            window.Show();
            RenderTests.Pump();

            var g = vm.Gestures;
            var mac = OperatingSystem.IsMacOS();
            Assert.False(string.IsNullOrWhiteSpace(loc[Key]));
            Assert.Equal(mac ? [g[0], g[2]] : [], Warned(window, loc[Key]));

            // The line sits under the modifier keys, in the keys' own column.
            if (mac)
            {
                var line = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == loc[Key] && t.IsEffectivelyVisible);
                var shift = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                    .First(b => b.Content as string == "Shift" && b.DataContext == g[0]);
                var keys = shift.FindAncestorOfType<StackPanel>()!;
                Assert.True(line.GetVisualAncestors().Contains(keys), "the warning is not in the modifier keys' column");
                Assert.True(line.TranslatePoint(new(0, 0), window)!.Value.Y > shift.TranslatePoint(new(0, shift.Bounds.Height), window)!.Value.Y);
            }

            // Turning ⌘ off hides it, turning it on shows it again; a gesture of another kind shows it once it
            // becomes a drag.
            g[0].Meta = false;
            RenderTests.Pump();
            Assert.Equal(mac ? [g[2]] : [], Warned(window, loc[Key]));
            g[0].Meta = true;
            g[3].Kind = g[3].Kinds.First(k => k.Value == TriggerKind.Drag);
            RenderTests.Pump();
            Assert.Equal(mac ? [g[0], g[2], g[3]] : [], Warned(window, loc[Key]));
            g[2].Kind = g[2].Kinds.First(k => k.Value == TriggerKind.Hold);
            RenderTests.Pump();
            Assert.Equal(mac ? [g[0], g[3]] : [], Warned(window, loc[Key]));

            // The warning changes nothing on its own: the gesture keeps ⌘.
            Assert.Equal(ModifierKeys.Meta, store.Settings.Triggers[0].Modifiers);

            TestServices.EnsureInitialized("de");
            RenderTests.Pump();
            Assert.NotEqual(Languages.Load("en")[Key], loc[Key]);
            Assert.Equal(mac ? [g[0], g[3]] : [], Warned(window, loc[Key]));
        }
        finally
        {
            window?.Close();
            TestServices.EnsureInitialized();
            store.Settings.Triggers.Clear();
            store.Settings.Triggers.AddRange(before);
        }
    }

    /// <summary>
    /// Every language names the key to use the way its button does, with a no-break space so a symbol never ends a line
    /// without its name, and in a language written right to left keeps each key's symbol and name left to right, as the
    /// hints do.
    /// </summary>
    [Fact]
    public void Every_language_names_the_keys_and_keeps_them_left_to_right()
    {
        foreach (var file in Directory.GetFiles(Languages.Folder, "*.json"))
        {
            var code = Path.GetFileNameWithoutExtension(file);
            var text = Languages.Load(code)[Key];
            Assert.Contains("⌘", text, StringComparison.Ordinal);
            Assert.Contains("⌥\u00a0Option", text, StringComparison.Ordinal);
            // Only ⌥ Option, the Mac default: ⌃ with a click opens Finder's menu, and no ⌃ drag has been measured.
            Assert.DoesNotContain("⌃", text, StringComparison.Ordinal);
            // The advice says ⌥ Option instead of ⌘, so it still makes sense for a gesture with both.
            Assert.True(Regex.Matches(text, "⌘").Count >= 2, $"{code}: the advice doesn't say ⌥ Option instead of ⌘");
            if (SoftPalette.IsRightToLeft(code))
                Assert.All(Regex.Matches(text, "⌘|⌥\u00a0Option"), m =>
                    Assert.True(m.Index > 0 && text[m.Index - 1] == '\u200e' && m.Index + m.Length < text.Length && text[m.Index + m.Length] == '\u200e',
                        $"{code}: {m.Value} is not kept left to right"));
        }
    }
}
