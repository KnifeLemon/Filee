// The modifier buttons on the Shortcuts page go by each system's own key names: ⌃ Control, ⌥ Option and ⌘ Cmd on
// macOS, with the symbols its keyboards print; Ctrl, Alt and Win or Super elsewhere (#2450).

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.App.Views.Pages;
using Filee.Core.Localization;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public sealed class ModifierButtonNamesTests
{
    /// <summary>
    /// The keys stay on one row, beside the mouse button or, on a narrower page, above it. The widths are the page's:
    /// in the app it is the window less the sidebar (230 open, 64 closed) and 64 of margins. The keys go beside the
    /// mouse button from a page of 782 on macOS (a window of 1076 with the sidebar open) and 622 elsewhere; 526 is the
    /// narrowest window, 820, with the sidebar open. The Material You style draws the names bolder, and bolder still
    /// with every key pressed; they fit there too at the narrowest width that puts them beside the mouse button.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(800, true, true, false)]
    [InlineData(782, true, true, false)]
    [InlineData(781, false, true, false)]
    [InlineData(622, false, true, false)]
    [InlineData(621, false, false, false)]
    [InlineData(526, false, false, false)]
    [InlineData(782, true, true, true)]
    [InlineData(622, false, true, true)]
    public void The_modifier_buttons_have_the_key_names_of_this_system(int width, bool besideOnMac, bool besideElsewhere, bool materialYou)
    {
        TestServices.EnsureInitialized();
        var store = AppHost.Get<UserDataStore>();
        var theme = AppHost.Get<ThemeService>();
        var before = store.Settings.Triggers.Select(t => t.Clone()).ToList();
        Window? window = null;
        try
        {
            store.Settings.Triggers.Clear();
            store.Settings.Triggers.Add(new TriggerGesture { Kind = TriggerKind.Drag });
            var vm = new TriggersPageViewModel(store, AppHost.Get<ILocalizer>());
            window = new Window { Content = new TriggersPage { DataContext = vm }, Width = width, Height = 1200 };
            if (materialYou)
            {
                theme.Apply(new ThemeSettings { Style = ThemeStyle.MaterialYou }, "en");
                theme.ApplyWindowClass(window);
            }

            window.Show();
            RenderTests.Pump();

            // The row of modifier buttons is the one holding Shift, whose name is the same everywhere.
            var row = window.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "Shift").Parent;
            var buttons = Assert.IsType<WrapPanel>(row).Children.OfType<ToggleButton>().ToList();
            if (materialYou)
            {
                buttons.ForEach(b => b.IsChecked = true);
                RenderTests.Pump();
            }

            string[] expected = OperatingSystem.IsMacOS() ? ["⌃ Control", "⌥ Option", "Shift", "⌘ Cmd"]
                : OperatingSystem.IsLinux() ? ["Ctrl", "Alt", "Shift", "Super"]
                : ["Ctrl", "Alt", "Shift", "Win"];
            RenderTests.Save(window, $"triggers-modifier-names-{width}{(materialYou ? "-material-you" : "")}.png");
            Assert.Equal(expected, buttons.Select(b => b.Content as string));
            Assert.All(buttons, b => Assert.Equal(buttons[0].Bounds.Y, b.Bounds.Y));

            // The keys' column, and the mouse button's after it: side by side, or one above the other.
            var keys = Assert.IsAssignableFrom<Control>(row!.Parent);
            var mouse = Assert.IsAssignableFrom<Panel>(keys.Parent).Children[1];
            var beside = mouse.Bounds.Y == keys.Bounds.Y && mouse.Bounds.X > keys.Bounds.Right;
            Assert.Equal(OperatingSystem.IsMacOS() ? besideOnMac : besideElsewhere, beside);
            Assert.True(beside || mouse.Bounds.Y >= keys.Bounds.Bottom, $"the mouse button at {mouse.Bounds}, the keys at {keys.Bounds}");
        }
        finally
        {
            window?.Close();
            if (materialYou)
                theme.Apply(new ThemeSettings(), "en");
            store.Settings.Triggers.Clear();
            store.Settings.Triggers.AddRange(before);
        }
    }
}
