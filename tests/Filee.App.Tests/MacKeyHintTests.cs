// The help lines of the tool windows name the keys a Mac has (#2450): ⌘ where Filee takes Command, ⌥ for Option.
// Each line with a Ctrl or Alt shortcut has a "_macos" twin in every language, the same words with the Mac key names
// (kept left to right in a language written right to left), and every page that shows the line shows the twin on macOS.

using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;

namespace Filee.App.Tests;

public sealed partial class MacKeyHintTests
{

    /// <summary>The line of a switch only Windows shows (<c>SupportsCopySelection</c>).</summary>
    private const string WindowsOnly = "triggers.copy_selection_note";

    /// <summary>English lines with a Ctrl or Alt shortcut, less those a Mac never shows.</summary>
    private static List<string> KeyHints() =>
        Languages.Load("en").Where(e => !e.Key.EndsWith("_macos", StringComparison.Ordinal) && !e.Key.StartsWith("triggers.linux_", StringComparison.Ordinal) && e.Key != WindowsOnly
                              && WindowsKeys().IsMatch(e.Value))
            .Select(e => e.Key).ToList();

    [Fact]
    public void Every_key_hint_has_a_mac_twin_with_mac_key_names_in_every_language()
    {
        Assert.NotEmpty(KeyHints());
        foreach (var (code, _) in LocalizationService.Languages)
        {
            var strings = Languages.Load(code);
            foreach (var key in KeyHints())
            {
                Assert.True(strings.TryGetValue(key + "_macos", out var mac), $"{code}: {key}_macos is missing");
                Assert.False(mac.Contains("Ctrl", StringComparison.Ordinal) || mac.Contains("Strg", StringComparison.Ordinal) || WindowsKeys().IsMatch(mac),
                    $"{code}: {key}_macos still names Ctrl or Alt: {mac}");
                Assert.True(mac.Contains('⌘') || mac.Contains('⌥'), $"{code}: {key}_macos names no Mac key: {mac}");
                // The same words as the line, so a line reworded without its twin shows.
                Assert.Equal(Mac(code, strings[key]), mac);
            }
        }
    }

    /// <summary>
    /// A line with the Mac key names: Ctrl+Shift+Z and Ctrl+Y redo as ⇧⌘Z, Ctrl+Z is ⌘Z, Alt+↑ is ⌥↑. In a language
    /// written right to left each shortcut, or "⌥↑ / ⌥↓" together, sits between U+200E marks, since its symbols take
    /// the direction of the words around them and would otherwise read backwards ("Z⌘"); a mark the line already has
    /// around it is kept, not doubled. Korean takes the particle that follows ⌘'s name, 커맨드. These are the shortcuts
    /// and Shift words Filee's lines use today; a line with another (Ctrl+Shift+S is ⇧⌘S on a Mac, Alt with a click
    /// is ⌥-click) needs its rule here, or this would ask for a wrong twin.
    /// </summary>
    private static string Mac(string code, string line)
    {
        const string ctrl = "(?:Ctrl|Strg)", shift = "(?:Shift|Umschalt|Maj|Mayús|Maiusc)";
        var mac = Regex.Replace(line, ctrl + @"\s*\+\s*" + shift + @"\s*\+\s*Z", "⇧⌘Z");
        mac = Regex.Replace(mac, ctrl + @"\s*\+\s*Y", "⇧⌘Z");
        mac = Regex.Replace(mac, ctrl + @"\s*\+\s*([A-Z])", "⌘$1");
        mac = Regex.Replace(mac, @"\bAlt\s*\+\s*([↑↓])", "⌥$1");
        mac = Regex.Replace(mac, ctrl, "⌘");
        if (SoftPalette.IsRightToLeft(code))
            mac = Regex.Replace(mac, "\u200e?[⇧⌘⌥]+[A-Z↑↓]?(?: / [⇧⌘⌥]+[A-Z↑↓]?)*\u200e?", m => "\u200e" + m.Value.Trim('\u200e') + "\u200e");
        return code == "ko" ? mac.Replace("⌘이나", "⌘나", StringComparison.Ordinal) : mac;
    }

    [Fact]
    public void Every_page_that_shows_a_key_hint_shows_its_twin_on_macos()
    {
        var wrong = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Languages.AppSource, "*.axaml", SearchOption.AllDirectories))
        {
            var xaml = File.ReadAllText(file);
            foreach (var key in KeyHints())
            {
                var shown = Regex.Count(xaml, @"\{DynamicResource " + Regex.Escape(key) + @"\}");
                var paired = Regex.Count(xaml, @"\{OnPlatform Default=\{DynamicResource " + Regex.Escape(key) + @"\}, macOS=\{DynamicResource " + Regex.Escape(key) + @"_macos\}\}");
                var twins = Regex.Count(xaml, @"\{DynamicResource " + Regex.Escape(key) + @"_macos\}");
                if (shown != paired || twins != paired)
                    wrong.Add($"{Path.GetFileName(file)}: {key} shown {shown} times, its Mac twin {twins}, {paired} paired");
            }
        }

        Assert.Empty(wrong);
    }

    /// <summary>
    /// The Merge window's line, as it opens: the twin on macOS, the line itself elsewhere. It follows a change of
    /// language made while the window is open, as every other line does.
    /// </summary>
    [AvaloniaFact]
    public void The_merge_window_names_the_keys_of_this_system()
    {
        TestServices.EnsureInitialized();
        var loc = AppHost.Get<ILocalizer>();
        var window = new MergeOrderWindow { DataContext = new MergeOrderViewModel([@"C:\a.pdf", @"C:\b.pdf"]) };
        try
        {
            window.Show();
            RenderTests.Pump();
            void AssertShown()
            {
                var expected = loc[OperatingSystem.IsMacOS() ? "merge.order_hint_macos" : "merge.order_hint"];
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == expected);
                Assert.Equal(OperatingSystem.IsMacOS(), expected.Contains("⌥↑", StringComparison.Ordinal));
            }

            AssertShown();
            TestServices.EnsureInitialized("de");
            RenderTests.Pump();
            Assert.Contains("Reihenfolge", loc["merge.order_hint"], StringComparison.Ordinal);
            AssertShown();
        }
        finally
        {
            window.Close();
            TestServices.EnsureInitialized();
        }
    }

    [GeneratedRegex(@"\bCtrl\b|\bAlt\s*\+")]
    private static partial Regex WindowsKeys();
}
