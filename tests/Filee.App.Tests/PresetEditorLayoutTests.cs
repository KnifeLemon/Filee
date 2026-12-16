// The preset editor's layout on the Presets page (wide) and in the preset dialog (narrow): fields that need room have
// it, and Tab goes through the header fields in the order they show in.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;

namespace Filee.App.Tests;

public class PresetEditorLayoutTests
{
    private static (Window Window, PresetEditorView View, PresetEditorViewModel Model) Open(string presetId, double width)
    {
        TestServices.EnsureInitialized("en");
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == presetId);
        var vm = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());
        var view = new PresetEditorView { DataContext = vm };
        var window = new Window { Content = view, Width = width, Height = 1400 };
        window.Show();
        RenderTests.Pump();
        return (window, view, vm);
    }

    /// <summary>"Several pages per file" shows a number and a list side by side: each gets half the card, not half a cell.</summary>
    [AvaloniaTheory]
    [InlineData(440.0)]
    [InlineData(900.0)]
    public void The_number_of_pages_per_file_has_room(double width)
    {
        var (window, view, vm) = Open("pdf-split", width);
        try
        {
            vm.PageOutput = vm.PageOutputChoices.Single(c => c.Value == PageOutput.Groups);
            RenderTests.Pump();
            var number = view.FindControl<NumericUpDown>("GroupSize")!;
            var kind = view.FindControl<ComboBox>("GroupKind")!;
            Assert.True(number.IsEffectivelyVisible);
            Assert.True(number.Bounds.Width > width * 0.4, $"the number is {number.Bounds.Width} px wide");
            Assert.True(kind.Bounds.Width > width * 0.4, $"the kind is {kind.Bounds.Width} px wide");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The PDF card's fields that apply follow each other from the start of the row, whatever is hidden between them.</summary>
    [AvaloniaTheory]
    [InlineData("to-jpg", 440.0, 2)]
    [InlineData("to-jpg", 900.0, 3)]
    [InlineData("to-pdf", 440.0, 2)]
    [InlineData("to-pdf", 900.0, 3)]
    public void Hidden_PDF_fields_leave_no_gap(string presetId, double width, int columns)
    {
        var (window, view, _) = Open(presetId, width);
        try
        {
            var shown = view.FindControl<WrapPanel>("PdfFields")!.Children.Where(c => c.IsVisible).ToList();
            Assert.True(shown.Count > 1);
            var lefts = shown.Take(columns).Select(c => Math.Round(c.Bounds.X)).Distinct().Order().ToList();
            for (var i = 0; i < shown.Count; i++)
                Assert.Equal(lefts[i % columns], Math.Round(shown[i].Bounds.X));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_header_fields_are_in_the_order_they_show_in()
    {
        var (window, view, _) = Open("to-png", 900);
        try
        {
            var fields = view.GetVisualDescendants().OfType<SliceLabelFieldsView>().Single();
            var grid = fields.FindControl<Grid>("Fields")!;
            void InOrder(string first)
            {
                Assert.Equal(first, grid.Children[0].Name);
                Assert.Equal(6, grid.Children.Count);
                Assert.Equal(grid.Children.OrderBy(c => Grid.GetRow(c)).ThenBy(c => Grid.GetColumn(c)).Select(c => c.Name), grid.Children.Select(c => c.Name));
            }
            InOrder("IconCell");

            // Tab goes from the name to the short name beside it, not over to Convert to and back.
            var name = view.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "NameField")
                .GetVisualDescendants().OfType<TextBox>().Single();
            Assert.True(name.Focus());
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            RenderTests.Pump();
            Assert.Same(fields.FindControl<TextBox>("ShortNameBox"), window.FocusManager!.GetFocusedElement());

            // The dialog's two columns keep their order, also when the window's width changes while it is open.
            window.Width = 440;
            RenderTests.Pump();
            InOrder("NameSlot");
            window.Width = 900;
            RenderTests.Pump();
            InOrder("IconCell");
        }
        finally
        {
            window.Close();
        }
    }
}
