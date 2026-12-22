using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.App.Views.Pages;
using Filee.Core.Localization;
using Filee.Core.Settings;
using Xunit;

namespace Filee.App.Tests;

/// <summary>The rows of fields on the Shortcuts page: as many columns as fit, and nothing where every field is hidden.</summary>
public sealed class ColumnsPanelTests
{
    [AvaloniaTheory]
    [InlineData(700, 3)]
    [InlineData(500, 2)]
    [InlineData(230, 1)]
    public void As_many_columns_as_fit(double width, int columns)
    {
        var panel = Panel(visible: 4);
        var window = new Window { Content = panel, Width = width, Height = 400 };
        window.Show();
        RenderTests.Pump();

        var firstRow = panel.Children.Where(c => c.Bounds.Y == 10).ToList();
        Assert.Equal(columns, firstRow.Count);
        Assert.Equal((width - 12 * (columns - 1)) / columns, firstRow[0].Bounds.Width, 1.0);
        window.Close();
    }

    [AvaloniaFact]
    public void Hidden_fields_leave_no_gap()
    {
        var panel = Panel(visible: 0);
        var window = new Window { Content = new StackPanel { Children = { panel } }, Width = 700, Height = 400 };
        window.Show();
        RenderTests.Pump();
        Assert.Equal(0, panel.Bounds.Height);

        panel.Children[2].IsVisible = true;
        RenderTests.Pump();
        Assert.Equal(30, panel.Bounds.Height);
        Assert.Equal(0, panel.Children[2].Bounds.X);
        window.Close();
    }

    /// <summary>The drag distance and hold time sliders stay long enough to use beside long translations.</summary>
    [AvaloniaTheory]
    [InlineData("es")]
    [InlineData("it")]
    [InlineData("ru")]
    public void The_sliders_keep_their_length(string language)
    {
        TestServices.EnsureInitialized(language);
        var store = AppHost.Get<UserDataStore>();
        var before = store.Settings.Triggers.Select(t => t.Clone()).ToList();
        Window? window = null;
        try
        {
            store.Settings.Triggers.Clear();
            store.Settings.Triggers.Add(new TriggerGesture { Kind = TriggerKind.Drag });
            store.Settings.Triggers.Add(new TriggerGesture { Kind = TriggerKind.Hold });
            var vm = new TriggersPageViewModel(store, AppHost.Get<ILocalizer>());
            window = new Window { Content = new TriggersPage { DataContext = vm }, Width = 800, Height = 1200 };
            window.Show();
            RenderTests.Pump();

            var sliders = window.GetVisualDescendants().OfType<Slider>().Where(s => s.IsEffectivelyVisible).ToList();
            Assert.Equal(2, sliders.Count);
            RenderTests.Save(window, $"triggers-sliders-{language}.png");
            Assert.All(sliders, s => Assert.True(s.Bounds.Width > 250, $"{s.Bounds.Width}"));
        }
        finally
        {
            window?.Close();
            store.Settings.Triggers.Clear();
            store.Settings.Triggers.AddRange(before);
        }
    }

    private static ColumnsPanel Panel(int visible)
    {
        var panel = new ColumnsPanel { MinColumnWidth = 220, MaxColumns = 3, ColumnSpacing = 12, TopGap = 10 };
        for (var i = 0; i < 4; i++)
            panel.Children.Add(new Border { Height = 20, IsVisible = i < visible });
        return panel;
    }
}
