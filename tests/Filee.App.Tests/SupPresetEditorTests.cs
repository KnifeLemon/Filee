// Preset editor OCR language picker for Blu-ray picture subtitles (.sup) into subtitle formats and TXT (#1872).

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;

namespace Filee.App.Tests;

public class SupPresetEditorTests
{
    [AvaloniaFact]
    public void Txt_preset_shows_subtitle_ocr_language_picker_without_enabling_document_ocr()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = new Preset { Name = "TXT", TargetFormat = "txt" };
        var vm = new PresetEditorViewModel(preset, loc);

        Assert.True(vm.ShowOcr);
        Assert.False(vm.Ocr);
        Assert.True(vm.ShowSubtitleOcrLanguage);
        Assert.False(vm.ShowSubtitleOcrHeading);
        Assert.True(vm.ShowSubtitleOcrHint);
        Assert.True(vm.ShowOcrLanguage);
        Assert.True(vm.ShowOcrSection);

        var window = new PresetEditorWindow { DataContext = vm, Height = 1200 };
        window.Show();
        for (var i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        try
        {
            var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "OcrCard");
            Assert.True(card.IsVisible);
        }
        finally
        {
            window.Close();
        }

        // Turning on document OCR hides the subtitle-only hint while keeping the language picker visible.
        vm.Ocr = true;
        Assert.False(vm.ShowSubtitleOcrHint);
        Assert.True(vm.ShowOcrLanguage);

        // Turning it back off saves the chosen language without turning document OCR on.
        vm.Ocr = false;
        Assert.True(vm.ShowSubtitleOcrHint);
        vm.OcrLanguage = vm.OcrLanguageChoices.Single(l => l.Value == "jpn");
        Assert.True(vm.Apply());
        Assert.False(preset.Pdf.Ocr);
        Assert.Equal("jpn", preset.Pdf.OcrLanguage);
    }

    [AvaloniaFact]
    public void Subtitle_and_non_subtitle_targets_toggle_ocr_language_picker_appropriately()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();

        var srt = new PresetEditorViewModel(new Preset { Name = "SRT", TargetFormat = "srt" }, loc);
        Assert.False(srt.ShowOcr);
        Assert.True(srt.ShowSubtitleOcrLanguage);
        Assert.True(srt.ShowSubtitleOcrHeading);
        Assert.True(srt.ShowSubtitleOcrHint);
        Assert.True(srt.ShowOcrLanguage);
        Assert.True(srt.ShowOcrSection);

        var pdf = new PresetEditorViewModel(new Preset { Name = "PDF", TargetFormat = "pdf" }, loc);
        Assert.True(pdf.ShowOcr);
        Assert.False(pdf.ShowSubtitleOcrLanguage);
        Assert.False(pdf.ShowSubtitleOcrHeading);
        Assert.False(pdf.ShowSubtitleOcrHint);
        Assert.False(pdf.ShowOcrLanguage);
        Assert.True(pdf.ShowOcrSection);
    }
}
