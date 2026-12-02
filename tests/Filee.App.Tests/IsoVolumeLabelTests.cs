// ISO label editing validates the active filesystem and survives reopening the shared editor.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public sealed class IsoVolumeLabelTests
{
    [AvaloniaFact]
    public void Custom_labels_validate_save_reopen_and_can_be_cleared()
    {
        TestServices.EnsureInitialized("en");
        var preset = new Preset { Name = "ISO image", TargetFormat = "iso" };
        var editor = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());
        editor.IsoVolumeLabel = "ABCDEFGHIJKLMNOPQ";
        Assert.False(editor.IsValid);
        Assert.NotNull(editor.IsoLabelError);
        Assert.False(editor.Apply());
        editor.IsoFileSystem = editor.IsoFileSystems.Single(c => c.Value == IsoFileSystem.Udf201);
        editor.IsoVolumeLabel = "My disc";
        Assert.Null(editor.IsoLabelError);
        Assert.True(editor.Apply());
        Assert.Equal("My disc", preset.Archive.IsoVolumeLabel);
        var reopened = new PresetEditorViewModel(preset.Clone(), AppHost.Get<ILocalizer>());
        Assert.Equal("My disc", reopened.IsoVolumeLabel);
        reopened.IsoVolumeLabel = "";
        Assert.True(reopened.Apply());
        var theme = AppHost.Get<UserDataStore>().Settings.Theme;
        var motion = Motion.Enabled;
        var window = new PresetEditorWindow { DataContext = editor };
        editor.AskIsoVolumeLabel = true;
        try
        {
            window.Show();
            foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
            {
                AppHost.Get<ThemeService>().Apply(new ThemeSettings { Mode = mode, ReduceMotion = true }, "en");
                RenderTests.Pump();
                var error = window.GetVisualDescendants().OfType<Grid>().Single(c => c.Name == "IsoLabelValidation");
                var checkbox = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "AskIsoVolumeLabel");
                Assert.True(error.TranslatePoint(default, window)!.Value.Y + error.Bounds.Height <= checkbox.TranslatePoint(default, window)!.Value.Y);
                RenderTests.Save(window, $"iso-label-editor-{mode.ToString().ToLowerInvariant()}.png");
            }
        }
        finally
        {
            window.Close();
            AppHost.Get<ThemeService>().Apply(theme, "en");
            Motion.Set(motion);
        }
    }

    [AvaloniaFact]
    public void Every_catalog_contains_the_label_and_validation_text()
    {
        foreach (var language in LocalizationService.Languages)
        {
            var strings = LocalizationService.LoadStrings(language.Code);
            Assert.False(strings.ContainsKey("presets.iso_label_hint"));
            foreach (var key in new[] { "presets.iso_label", "error.iso_label", "presets.ask_iso_label_hint",
                "presets.iso_label_joliet_hint", "presets.iso_label_udf_hint", "error.iso_label_length", "error.iso_label_characters" })
                Assert.False(string.IsNullOrWhiteSpace(strings[key]), language.Code + ": " + key);
        }
    }
}
