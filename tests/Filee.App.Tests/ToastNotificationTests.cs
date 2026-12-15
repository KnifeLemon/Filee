// Long diagnostics stay readable, copyable and reachable within a screen-sized progress stack (#1240).

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

[CollectionDefinition("Toast notification environment", DisableParallelization = true)]
public sealed class ToastNotificationEnvironment;

[Collection("Toast notification environment")]
public sealed class ToastNotificationTests
{
    [AvaloniaTheory]
    [InlineData("en", true)]
    [InlineData("en", false)]
    [InlineData("ar", true)]
    [InlineData("ja", true)]
    public void Complete_errors_are_selectable_and_scroll_in_a_six_line_area(string language, bool dark)
    {
        using var fixture = new ToastFixture(language, dark);
        var job = fixture.AddFailure();
        var scroller = fixture.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "ErrorScroller");
        var text = Assert.IsType<SelectableTextBlock>(scroller.Content);
        Assert.Equal(job.ErrorDetails, text.Text);
        Assert.Contains("END OF ERROR", text.Text);
        Assert.Equal(0, text.MaxLines);
        foreach (var button in fixture.Window.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "CopyNotification" || b.Command == job.DismissCommand))
        {
            var right = button.TranslatePoint(new Point(button.Bounds.Width, 0), fixture.Window)!.Value.X;
            Assert.True(right >= 0 && right <= fixture.Window.ClientSize.Width,
                $"button right {right}; " + string.Join("; ", button.GetVisualAncestors().OfType<Control>().Select(c => $"{c.GetType().Name} {c.Bounds} desired {c.DesiredSize} margin {c.Margin}")));
        }
        Assert.InRange(scroller.Bounds.Height, 1, 96);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        scroller.ScrollToEnd();
        Pump();
        Assert.True(scroller.Offset.Y > 0);
        Assert.InRange(Math.Abs(scroller.Offset.Y + scroller.Viewport.Height - scroller.Extent.Height), 0, 1);
        RenderTests.Save(fixture.Window, $"toast-error-{language}-{dark}.png");
    }

    [AvaloniaTheory]
    [InlineData(0, 0, 1366, 720, 1.5)]
    [InlineData(-1920, 40, 1920, 1000, 1)]
    [InlineData(1920, -1080, 1920, 1040, 2)]
    [InlineData(0, 0, 600, 800, 2)]
    public void Bursts_stay_inside_the_work_area_and_all_cards_remain_reachable(int x, int y, int width, int height, double scaling)
    {
        using var fixture = new ToastFixture("en");
        for (var i = 0; i < 8; i++) fixture.AddFailure();
        var area = new PixelRect(x, y, width, height);
        fixture.Window.FitTo(area, scaling);
        Pump();
        Assert.InRange(fixture.Window.ClientSize.Height * scaling, 1, area.Height);
        Assert.InRange(fixture.Window.ClientSize.Width * scaling, 1, area.Width);
        Assert.InRange(fixture.Window.Position.X, area.X, area.Right);
        Assert.InRange(fixture.Window.Position.Y, area.Y, area.Bottom);
        Assert.True(fixture.Window.Position.Y + fixture.Window.ClientSize.Height * scaling <= area.Bottom + 1);
        var stack = fixture.Window.FindControl<ScrollViewer>("StackScroller")!;
        Assert.True(stack.Extent.Height <= stack.Viewport.Height + 1);
        var panel = Assert.IsType<ToastStackPanel>(fixture.Window.FindControl<ItemsControl>("Jobs")!.ItemsPanelRoot);
        Assert.InRange(panel.VisibleCount, 1, 7);
        Assert.Equal(8 - panel.VisibleCount, panel.PendingCount);
        Assert.Equal($"{panel.PendingCount} more", fixture.Window.FindControl<TextBlock>("QueueCount")!.Text);
        var lastCopy = panel.Children[panel.VisibleCount - 1].GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyNotification");
        var point = lastCopy.TranslatePoint(new Point(0, lastCopy.Bounds.Height), fixture.Window)!.Value;
        Assert.InRange(point.Y, 0, fixture.Window.ClientSize.Height);
        Assert.Equal(8, fixture.Window.FindControl<ItemsControl>("Jobs")!.ItemCount);
        RenderTests.Save(fixture.Window, $"toast-stack-{x}-{y}-{scaling}.png");
    }

    [AvaloniaFact]
    public void Waiting_cards_advance_in_arrival_order_and_a_larger_screen_promotes_them()
    {
        using var fixture = new ToastFixture("en");
        for (var i = 0; i < 5; i++) fixture.AddFailure();
        fixture.Window.FitTo(new PixelRect(0, 0, 800, 300), 1);
        Pump();
        var jobs = fixture.Window.FindControl<ItemsControl>("Jobs")!;
        var panel = Assert.IsType<ToastStackPanel>(jobs.ItemsPanelRoot);
        Assert.Equal(1, panel.VisibleCount);
        Assert.Equal(fixture.Jobs[0], jobs.Items[0]);
        fixture.Jobs[0].DismissCommand.Execute(null);
        Pump();
        Assert.Equal(fixture.Jobs[1], jobs.Items[0]);
        Assert.Equal(3, panel.PendingCount);
        fixture.Window.FitTo(new PixelRect(0, 0, 1920, 1400), 1);
        Pump();
        Assert.Equal(4, panel.VisibleCount);
        Assert.Equal(0, panel.PendingCount);
        // The line stays for its fold button, without a waiting count.
        Assert.True(fixture.Window.FindControl<Border>("QueueFooter")!.IsVisible);
        Assert.False(fixture.Window.FindControl<TextBlock>("QueueCount")!.IsVisible);
        Assert.Equal(fixture.Jobs.Skip(1).ToArray(), jobs.Items.Cast<JobViewModel>().ToArray());
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("ar")]
    [InlineData("ja")]
    public void Waiting_count_is_localized_and_keeps_its_own_space(string language)
    {
        using var fixture = new ToastFixture(language);
        for (var i = 0; i < 6; i++) fixture.AddFailure();
        fixture.Window.FitTo(new PixelRect(0, 0, 800, 480), 1);
        Pump();
        var panel = Assert.IsType<ToastStackPanel>(fixture.Window.FindControl<ItemsControl>("Jobs")!.ItemsPanelRoot);
        var footer = fixture.Window.FindControl<Border>("QueueFooter")!;
        Assert.True(footer.IsVisible);
        Assert.True(panel.PendingCount > 0);
        Assert.Equal(AppHost.Get<ILocalizer>().Format("toast.more", panel.PendingCount), fixture.Window.FindControl<TextBlock>("QueueCount")!.Text);
        var point = footer.TranslatePoint(new Point(0, footer.Bounds.Height), fixture.Window)!.Value;
        Assert.InRange(point.Y, 0, fixture.Window.ClientSize.Height);
        RenderTests.Save(fixture.Window, $"toast-queue-{language}.png");
    }

    [AvaloniaFact]
    public async Task Copy_button_copies_the_full_header_and_message_and_briefly_confirms_it()
    {
        using var fixture = new ToastFixture("en");
        var job = fixture.AddFailure();
        var button = fixture.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyNotification");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.NotNull(fixture.Window.Clipboard);
        Assert.Equal(job.NotificationText, await fixture.Window.Clipboard.TryGetTextAsync());
        Assert.Contains(job.Title, job.NotificationText);
        Assert.Contains("END OF ERROR", job.NotificationText);
        Assert.Equal("Copied", AutomationProperties.GetName(button));
        await Task.Delay(1700);
        Pump();
        Assert.Equal("Copy details", AutomationProperties.GetName(button));
        Assert.True(button.IsEnabled);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keyboard_reaches_copy_close_and_job_actions_without_activating_the_toast_on_show(bool running)
    {
        using var fixture = new ToastFixture("en");
        fixture.AddFailure(running);
        Assert.False(fixture.Window.ShowActivated);
        fixture.Window.Activate();
        var reached = new HashSet<string>();
        var reachedAction = false;
        for (var i = 0; i < 12; i++)
        {
            fixture.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Pump();
            if (fixture.Window.FocusManager?.GetFocusedElement() is Button button)
            {
                reached.Add(AutomationProperties.GetName(button) ?? button.Content?.ToString() ?? "");
                reachedAction |= button.Command == (running ? fixture.Jobs[0].CancelCommand : fixture.Jobs[0].RetryCommand);
            }
        }
        Assert.Contains("Copy details", reached);
        Assert.Contains("Close", reached);
        Assert.True(reachedAction);
    }

    [AvaloniaFact]
    public void Copy_payload_includes_complete_notices_and_missing_font_warnings()
    {
        TestServices.EnsureInitialized("en");
        var conversion = new ConversionJob(["/tmp/document.pdf"], new Preset { TargetFormat = "pdf" }, "Copy / move");
        conversion.Files[0].State = FileState.Done;
        conversion.Files[0].NoticeKey = "notice.pdf_not_smaller";
        conversion.Files[0].MissingFonts = ["A missing font", "Another missing font"];
        var job = new JobViewModel(conversion, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(), _ => { });
        Assert.Contains(job.Title, job.NotificationText);
        Assert.Contains(job.Status, job.NotificationText);
        Assert.Contains(job.Notices!, job.NotificationText);
        Assert.Contains(job.MissingFontsText!, job.NotificationText);
        Assert.DoesNotContain(Environment.NewLine + Environment.NewLine, job.NotificationText);
    }

    [AvaloniaFact]
    public void Fold_button_shows_from_two_cards_and_shares_the_line_with_the_waiting_count()
    {
        using var fixture = new ToastFixture("en");
        var footer = fixture.Window.FindControl<Border>("QueueFooter")!;
        var button = FoldButton(fixture.Window);
        var more = fixture.Window.FindControl<TextBlock>("QueueCount")!;
        fixture.AddFailure();
        Assert.False(footer.IsVisible);
        fixture.AddFailure();
        Assert.True(button.IsEffectivelyVisible);
        Assert.False(more.IsVisible);
        Assert.Equal("Fold progress cards", AutomationProperties.GetName(button));
        Assert.Equal("Fold progress cards", ToolTip.GetTip(button));
        for (var i = 0; i < 4; i++) fixture.AddFailure();
        fixture.Window.FitTo(new PixelRect(0, 0, 800, 480), 1);
        Pump();
        var panel = Assert.IsType<ToastStackPanel>(fixture.Window.FindControl<ItemsControl>("Jobs")!.ItemsPanelRoot);
        Assert.True(panel.PendingCount > 0);
        Assert.True(more.IsVisible);
        Assert.Equal($"{panel.PendingCount} more", more.Text);
        Assert.True(button.IsEffectivelyVisible);
        // The button fits the line the stack reserves room for.
        Assert.Equal(ToastStackPanel.FooterHeight, footer.Bounds.Height + footer.Margin.Bottom, 0.5);

        Fold(fixture.Window);
        Assert.Equal("Show progress cards", AutomationProperties.GetName(button));
        Assert.Equal("Show progress cards", ToolTip.GetTip(button));
        Assert.False(more.IsVisible);
        Assert.All(panel.Children, card => Assert.False(card.IsEffectivelyVisible));

        Fold(fixture.Window);
        Assert.Equal("Fold progress cards", AutomationProperties.GetName(button));
        Assert.True(more.IsVisible);
        Assert.Contains(panel.Children, card => card.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Keyboard_reaches_the_fold_button_and_no_folded_card()
    {
        using var fixture = new ToastFixture("en");
        fixture.AddFailure();
        fixture.AddFailure();
        var button = FoldButton(fixture.Window);
        fixture.Window.Activate();
        Assert.Contains(button, TabThrough(fixture.Window));
        Fold(fixture.Window);
        var focused = TabThrough(fixture.Window);
        Assert.Contains(button, focused);
        Assert.All(focused, element => Assert.Same(button, element));
    }

    [AvaloniaFact]
    public void Folded_line_counts_running_and_failed_jobs_then_says_done_or_cancelled()
    {
        using var fixture = new ToastFixture("en");
        var first = fixture.Add(JobState.Running, FileState.Running);
        var second = fixture.Add(JobState.Running, FileState.Running);
        var third = fixture.Add(JobState.Running, FileState.Running);
        Fold(fixture.Window);
        Assert.Equal(["3 running"], FoldedLine(fixture.Window));

        ToastFixture.Finish(first, JobState.Failed, FileState.Failed);
        Assert.Equal(["2 running", "1 failed"], FoldedLine(fixture.Window));
        Assert.True(fixture.Window.TryFindResource("DangerBrush", fixture.Window.ActualThemeVariant, out var danger));
        Assert.Same(danger, fixture.Window.FindControl<TextBlock>("FailedCount")!.Foreground);

        ToastFixture.Finish(second, JobState.Completed, FileState.Done);
        ToastFixture.Finish(third, JobState.Completed, FileState.Done);
        Assert.Equal(["1 failed"], FoldedLine(fixture.Window));

        first.DismissCommand.Execute(null);
        Pump();
        Assert.Equal(["Done"], FoldedLine(fixture.Window));

        // Done while one job finished; Cancelled only when every job left was cancelled.
        var cancelled = fixture.Add(JobState.Cancelled, FileState.Pending);
        Assert.Equal(["Done"], FoldedLine(fixture.Window));
        second.DismissCommand.Execute(null);
        third.DismissCommand.Execute(null);
        Pump();
        Assert.Equal(["Cancelled"], FoldedLine(fixture.Window));
        Assert.Equal([cancelled], fixture.Window.FindControl<ItemsControl>("Jobs")!.Items.Cast<JobViewModel>());
        Assert.True(FoldButton(fixture.Window).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void A_job_arriving_while_folded_only_raises_the_count()
    {
        using var fixture = new ToastFixture("en");
        fixture.Add(JobState.Running, FileState.Running);
        fixture.Add(JobState.Running, FileState.Running);
        Fold(fixture.Window);
        fixture.Add(JobState.Queued, FileState.Pending);
        Assert.False(fixture.Window.FindControl<ScrollViewer>("StackScroller")!.IsVisible);
        Assert.Equal(["3 running"], FoldedLine(fixture.Window));
        Assert.Equal("Show progress cards", AutomationProperties.GetName(FoldButton(fixture.Window)));
    }

    [AvaloniaTheory]
    [InlineData(0, 0, 1366, 720, 1.5)]
    [InlineData(-1920, 40, 1920, 1000, 1)]
    [InlineData(0, 0, 600, 800, 2)]
    public void Folding_and_unfolding_keep_the_window_anchored_inside_the_work_area(int x, int y, int width, int height, double scaling)
    {
        using var fixture = new ToastFixture("en");
        for (var i = 0; i < 4; i++) fixture.AddFailure();
        var area = new PixelRect(x, y, width, height);
        fixture.Window.FitTo(area, scaling);
        Pump();
        AssertAnchored(fixture.Window, area, scaling);
        var unfolded = fixture.Window.ClientSize.Height;
        Fold(fixture.Window);
        AssertAnchored(fixture.Window, area, scaling);
        Assert.True(fixture.Window.ClientSize.Height < unfolded / 2, $"folded {fixture.Window.ClientSize.Height}, unfolded {unfolded}");
        Fold(fixture.Window);
        AssertAnchored(fixture.Window, area, scaling);
        Assert.Equal(unfolded, fixture.Window.ClientSize.Height, 0.5);
    }

    [AvaloniaTheory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("ar", true)]
    [InlineData("fa", true)]
    public void Folded_and_unfolded_stacks_render_their_counts_in_reading_order(string language, bool dark)
    {
        using var fixture = new ToastFixture(language, dark);
        fixture.Add(JobState.Running, FileState.Running);
        fixture.Add(JobState.Running, FileState.Running);
        fixture.AddFailure();
        fixture.Window.FitTo(new PixelRect(0, 0, 1366, 720), 1);
        Pump();
        var theme = dark ? "dark" : "light";
        RenderTests.Save(fixture.Window, $"toast-unfolded-{language}-{theme}.png");
        Fold(fixture.Window);
        var loc = AppHost.Get<ILocalizer>();
        Assert.Equal([loc.Format("toast.running", 2), loc.Format("toast.failed_count", 1)], FoldedLine(fixture.Window));
        // Separate texts, so each count keeps its own number and the line follows the reading direction.
        var running = fixture.Window.FindControl<TextBlock>("RunningCount")!.TranslatePoint(default, fixture.Window)!.Value.X;
        var failed = fixture.Window.FindControl<TextBlock>("FailedCount")!.TranslatePoint(default, fixture.Window)!.Value.X;
        Assert.Equal(language is "ar" or "fa", running > failed);
        RenderTests.Save(fixture.Window, $"toast-folded-{language}-{theme}.png");
    }

    [AvaloniaFact]
    public void Space_on_the_focused_fold_button_folds_and_unfolds_and_keeps_the_focus()
    {
        using var fixture = new ToastFixture("en");
        fixture.AddFailure();
        fixture.AddFailure();
        var button = FoldButton(fixture.Window);
        var scroller = fixture.Window.FindControl<ScrollViewer>("StackScroller")!;
        fixture.Window.Activate();
        Assert.True(button.Focus(NavigationMethod.Tab));
        PressSpace(fixture.Window);
        Assert.False(scroller.IsVisible);
        Assert.Same(button, fixture.Window.FocusManager?.GetFocusedElement());
        PressSpace(fixture.Window);
        Assert.True(scroller.IsVisible);
        Assert.Same(button, fixture.Window.FocusManager?.GetFocusedElement());
    }

    [AvaloniaFact]
    public void The_counts_follow_a_language_change()
    {
        using var fixture = new ToastFixture("en");
        var localization = AppHost.Get<LocalizationService>();
        try
        {
            for (var i = 0; i < 6; i++) fixture.AddFailure();
            fixture.Window.FitTo(new PixelRect(0, 0, 800, 480), 1);
            Pump();
            var panel = Assert.IsType<ToastStackPanel>(fixture.Window.FindControl<ItemsControl>("Jobs")!.ItemsPanelRoot);
            Assert.True(panel.PendingCount > 0);
            localization.SetLanguage("de");
            Pump();
            Assert.Equal([localization.Format("toast.more", panel.PendingCount)], FoldedLine(fixture.Window));

            Fold(fixture.Window);
            Assert.Equal([localization.Format("toast.failed_count", 6)], FoldedLine(fixture.Window));
            localization.SetLanguage("en");
            Pump();
            Assert.Equal(["6 failed"], FoldedLine(fixture.Window));
        }
        finally { localization.SetLanguage("en"); }
    }

    [AvaloniaTheory]
    [InlineData("ru")]
    [InlineData("ar")]
    public void Long_counts_trim_clear_of_the_fold_button(string language)
    {
        using var fixture = new ToastFixture(language);
        fixture.Add(JobState.Running, FileState.Running);
        fixture.AddFailure();
        fixture.Window.FitTo(new PixelRect(0, 0, 300, 800), 2);
        Pump();
        Fold(fixture.Window);
        for (var i = 0; i < 9; i++)
        {
            fixture.Add(JobState.Running, FileState.Running);
            fixture.AddFailure();
        }
        var loc = AppHost.Get<ILocalizer>();
        Assert.Equal([loc.Format("toast.running", 10), loc.Format("toast.failed_count", 10)], FoldedLine(fixture.Window));
        var (buttonLeft, buttonRight) = HorizontalEdges(FoldButton(fixture.Window), fixture.Window);
        foreach (var text in fixture.Window.FindControl<Border>("QueueFooter")!.GetVisualDescendants().OfType<TextBlock>()
                     .Where(text => text.IsEffectivelyVisible))
        {
            var (left, right) = HorizontalEdges(text, fixture.Window);
            Assert.True(right <= buttonLeft + 0.5 || left >= buttonRight - 0.5,
                $"{text.Name} spans {left}..{right}, the button {buttonLeft}..{buttonRight}");
            Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
        }
        // The failed count keeps its whole width, or all the room beside the button when even that is short; the
        // running count gives way first.
        var failed = fixture.Window.FindControl<TextBlock>("FailedCount")!;
        var running = fixture.Window.FindControl<TextBlock>("RunningCount")!;
        var room = fixture.Window.FindControl<Panel>("CountRoom")!.Bounds.Width;
        var need = NaturalWidth(failed);
        if (need <= room) Assert.True(failed.Bounds.Width >= need - 0.5, $"{failed.Text} is {failed.Bounds.Width} wide, needs {need}");
        else
        {
            Assert.Equal(0, running.Bounds.Width);
            Assert.True(failed.Bounds.Width > 0, $"{failed.Text} is hidden");
            var cell = ((Grid)failed.Parent!).ColumnDefinitions[1].ActualWidth;
            Assert.True(cell >= room - failed.FontSize, $"{failed.Text} has {cell} of {room}"); // trimmed at a whole character
        }
        Assert.True(running.Bounds.Width < NaturalWidth(running) - 0.5, $"{running.Text} was not the text that trimmed");
        RenderTests.Save(fixture.Window, $"toast-folded-narrow-{language}.png");
    }

    public static TheoryData<string> Languages => new(LocalizationService.Languages.Select(l => l.Code));

    /// <summary>The narrow test above is an extreme; at the usual 360 px both counts fit whole in every language.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public void Two_digit_counts_fit_whole_at_the_usual_width(string language)
    {
        using var fixture = new ToastFixture(language);
        fixture.Add(JobState.Running, FileState.Running);
        fixture.AddFailure();
        fixture.Window.FitTo(new PixelRect(0, 0, 1920, 1080), 1);
        Pump();
        Fold(fixture.Window);
        // One pump for all 196 jobs, not one each.
        for (var i = 0; i < 98; i++)
        {
            fixture.Add(JobState.Running, FileState.Running, pump: false);
            fixture.Add(JobState.Failed, FileState.Failed, pump: false);
        }
        Pump();
        Assert.Equal(360, fixture.Window.Width);
        var footer = fixture.Window.FindControl<Border>("QueueFooter")!;
        var footerBottom = footer.TranslatePoint(new Point(0, footer.Bounds.Height), fixture.Window)!.Value.Y;
        foreach (var name in new[] { "RunningCount", "FailedCount" })
        {
            var text = fixture.Window.FindControl<TextBlock>(name)!;
            Assert.Contains("99", text.Text);
            Assert.True(text.Bounds.Width >= NaturalWidth(text) - 0.5, $"{text.Text} is {text.Bounds.Width} wide, needs {NaturalWidth(text)}");
            // The 16 px line is shorter than some scripts' marks below the baseline (Arabic, Persian, Devanagari...):
            // they are drawn past the text's box, unclipped, and still inside the footer.
            Assert.False(text.ClipToBounds);
            var inkBottom = text.TranslatePoint(new Point(0, text.TextLayout.Height + Math.Max(0, text.TextLayout.OverhangAfter)), fixture.Window)!.Value.Y;
            Assert.True(inkBottom <= footerBottom + 0.5, $"{text.Text} reaches {inkBottom}, the footer ends at {footerBottom}");
        }
    }

    /// <summary>How wide <paramref name="text"/> would be untrimmed, in its own font.</summary>
    private static double NaturalWidth(TextBlock text)
    {
        var copy = new TextBlock
        {
            Text = text.Text,
            FontFamily = text.FontFamily,
            FontSize = text.FontSize,
            FontWeight = text.FontWeight,
            FontStyle = text.FontStyle,
            LetterSpacing = text.LetterSpacing,
            FlowDirection = text.FlowDirection,
        };
        copy.Measure(Size.Infinity);
        return copy.DesiredSize.Width;
    }

    /// <summary>Where <paramref name="control"/> starts and ends across <paramref name="window"/>, mirrored or not.</summary>
    private static (double Left, double Right) HorizontalEdges(Control control, Window window)
    {
        var start = control.TranslatePoint(default, window)!.Value.X;
        var end = control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
        return (Math.Min(start, end), Math.Max(start, end));
    }

    private static void PressSpace(Window window)
    {
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Pump();
    }

    internal static Button FoldButton(Window window) => window.FindControl<Button>("FoldButton")!;

    /// <summary>Clicks the fold button, as a pointer or the keyboard would.</summary>
    internal static void Fold(Window window)
    {
        FoldButton(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    /// <summary>The texts the footer line shows, in visual-tree order.</summary>
    internal static string[] FoldedLine(Window window) =>
        window.FindControl<Border>("QueueFooter")!.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)).Select(text => text.Text!).ToArray();

    private static List<IInputElement?> TabThrough(Window window)
    {
        var focused = new List<IInputElement?>();
        for (var i = 0; i < 12; i++)
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Pump();
            focused.Add(window.FocusManager?.GetFocusedElement());
        }
        return focused;
    }

    private static void AssertAnchored(Window window, PixelRect area, double scaling)
    {
        var bottom = window.Position.Y + window.ClientSize.Height * scaling;
        Assert.InRange(window.Position.Y, area.Y, area.Bottom);
        Assert.InRange(bottom, area.Bottom - 12 * scaling - 1, area.Bottom - 12 * scaling + 1);
        Assert.InRange(window.Position.X + window.ClientSize.Width * scaling, area.Right - 12 * scaling - 1, area.Right - 12 * scaling + 1);
    }

    private sealed class ToastFixture : IDisposable
    {
        private readonly ConversionService _service;
        private readonly bool _motion;
        private readonly string _language;
        internal ToastWindow Window { get; }
        internal List<JobViewModel> Jobs { get; } = [];

        internal ToastFixture(string language, bool dark = true)
        {
            TestServices.EnsureInitialized(language);
            _language = language;
            _motion = Motion.Enabled;
            AppHost.Get<ThemeService>().Apply(new ThemeSettings { Mode = dark ? ThemeMode.Dark : ThemeMode.Light, ReduceMotion = true }, language);
            _service = AppHost.Get<ConversionService>();
            _service.ToastJobs.Clear();
            Window = new ToastWindow { DataContext = _service };
        }

        internal JobViewModel AddFailure(bool running = false) => Add(running ? JobState.Running : JobState.Failed, FileState.Failed);

        /// <summary>Shows a job in <paramref name="state"/> whose one file is <paramref name="file"/>.</summary>
        /// <param name="pump">Whether to run the UI work it posts now; adding many, pump once after.</param>
        internal JobViewModel Add(JobState state, FileState file, bool pump = true)
        {
            var conversion = new ConversionJob(["/tmp/a-long-filename.txt"], new Preset { TargetFormat = "iso" }, "ISO image");
            SetState(conversion, state, file);
            var job = new JobViewModel(conversion, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(),
                dismissed => { _service.ToastJobs.Remove(dismissed); _service.Jobs.Remove(dismissed); }, _ => { });
            Jobs.Add(job);
            _service.Jobs.Insert(0, job);
            _service.ShowInToast(job);
            if (pump) Pump();
            return job;
        }

        /// <summary>Ends <paramref name="job"/> the way the queue does: state first, then one Refresh.</summary>
        internal static void Finish(JobViewModel job, JobState state, FileState file)
        {
            SetState(job.Job, state, file);
            job.Refresh();
            Pump();
        }

        private static void SetState(ConversionJob conversion, JobState state, FileState file)
        {
            typeof(ConversionJob).GetProperty(nameof(ConversionJob.State))!.SetValue(conversion, state);
            conversion.Files[0].State = file;
            if (file != FileState.Failed) return;
            conversion.Files[0].ErrorKey = "error.conversion_failed";
            conversion.Files[0].ErrorDetail = string.Concat(Enumerable.Repeat("Long diagnostic /folder/" + new string('a', 80) + ".txt\n", 20)) + "END OF ERROR";
        }

        public void Dispose()
        {
            _service.ToastJobs.Clear();
            foreach (var job in Jobs) _service.Jobs.Remove(job);
            Window.Close();
            AppHost.Get<ThemeService>().Apply(new ThemeSettings(), _language);
            Motion.Set(_motion);
        }
    }

    private static void Pump()
    {
        for (var i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
}
