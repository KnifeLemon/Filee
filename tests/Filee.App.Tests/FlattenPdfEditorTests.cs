// "Flatten" (#2140) in the preset editor: shown for a PDF target without text recognition or merging, saved
// only there.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;

namespace Filee.App.Tests;

public class FlattenPdfEditorTests
{
    [AvaloniaFact]
    public void The_box_saves_reopens_and_shows_only_for_a_pdf_target()
    {
        TestServices.EnsureInitialized();
        var preset = new Preset { Id = "test-flatten", Name = "Flatten", TargetFormat = "pdf" };

        var window = Open(preset);
        try
        {
            Assert.True(Checkbox(window).IsEffectivelyVisible);
            Assert.False(Checkbox(window).IsChecked);
            Editor(window).FlattenPdf = true;
            Save(window);
            Assert.True(preset.Pdf.Flatten);
        }
        finally { window.Close(); }

        window = Open(preset);
        try
        {
            Assert.True(Checkbox(window).IsChecked);
            var vm = Editor(window);
            vm.Target = vm.Targets.Single(choice => choice.Value == "jpg");
            RenderTests.Pump();
            Assert.False(Checkbox(window).IsEffectivelyVisible);
            Save(window);
            Assert.False(preset.Pdf.Flatten);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Text_recognition_hides_and_clears_it()
    {
        TestServices.EnsureInitialized();
        var preset = new Preset { Id = "test-flatten-ocr", Name = "Flatten", TargetFormat = "pdf", Pdf = { Flatten = true } };

        var window = Open(preset);
        try
        {
            var vm = Editor(window);
            vm.Ocr = true;
            RenderTests.Pump();
            Assert.False(Checkbox(window).IsEffectivelyVisible);
            Save(window);
            Assert.False(preset.Pdf.Flatten);
        }
        finally { window.Close(); }
    }

    /// <summary>PDFs that are merged into one are taken as they are, so the box would promise what doesn't happen.</summary>
    [AvaloniaFact]
    public void Merging_into_one_pdf_hides_and_clears_it()
    {
        TestServices.EnsureInitialized();
        var preset = new Preset { Id = "test-flatten-merge", Name = "Flatten", TargetFormat = "pdf", Pdf = { Flatten = true } };

        var window = Open(preset);
        try
        {
            var vm = Editor(window);
            Assert.True(Checkbox(window).IsEffectivelyVisible);
            vm.Merge = true;
            RenderTests.Pump();
            Assert.False(Checkbox(window).IsEffectivelyVisible);
            vm.Merge = false;
            RenderTests.Pump();
            Assert.True(Checkbox(window).IsEffectivelyVisible);
            vm.Merge = true;
            Save(window);
            Assert.False(preset.Pdf.Flatten);
        }
        finally { window.Close(); }
    }

    private static PresetEditorWindow Open(Preset preset)
    {
        var window = new PresetEditorWindow { DataContext = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()), Width = 560 };
        window.Show();
        RenderTests.Pump();
        return window;
    }

    private static PresetEditorViewModel Editor(PresetEditorWindow window) => Assert.IsType<PresetEditorViewModel>(window.DataContext);

    private static CheckBox Checkbox(PresetEditorWindow window) =>
        window.GetVisualDescendants().OfType<CheckBox>().Single(checkbox => checkbox.Name == "FlattenPdf");

    private static void Save(PresetEditorWindow window)
    {
        window.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, AppHost.Get<ILocalizer>()["common.save"]))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RenderTests.Pump();
        Assert.True(window.Saved);
    }
}
