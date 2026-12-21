// The Engines page: dragging a card changes the engine priority. Juanvert offers no downloadable engine
// packages (EngineDownloads.Packages is empty), so the package-card tests went with that feature.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.App.Views.Pages;
using Filee.Core.Localization;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;

namespace Filee.App.Tests;

[Collection("Motion")]
public class EnginesPageTests
{
    private static void Pump()
    {
        for (var i = 0; i < 40; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static Point Middle(Control card, Visual to) => card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), to)!.Value;


    [AvaloniaFact]
    public void Another_Filee_installing_the_package_is_said_in_the_users_language()
    {
        // #963: the card showed EngineBusyException's English message.
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<LocalizationService>();
        try
        {
            loc.SetLanguage("ko");
            var text = EngineDownloadService.ErrorText(loc, new Filee.Engines.Infrastructure.EngineBusyException("libreoffice"));
            Assert.Equal(loc["error.engine_busy"], text);
            Assert.NotEqual("error.engine_busy", text);
            Assert.DoesNotContain("being installed by another Filee", text);
        }
        finally
        {
            loc.SetLanguage("en");
        }
    }

    [AvaloniaFact]
    public void Dragging_a_card_below_the_next_one_moves_it_there_and_saves_the_order()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var saved = store.Settings.EnginePriority.ToList();
        var motion = Motion.Enabled;
        var vm = new MainWindowViewModel(AppHost.Services, AppHost.Get<ILocalizer>(), AppHost.Get<UpdateService>(), AppHost.Get<UserDataStore>());
        vm.Navigate("engines");
        var window = new MainWindow { DataContext = vm, Width = 1080, Height = 820 };
        window.Show();
        Pump();
        try
        {
            // No animation: the card is a card again as soon as the button is released (the animation runs on a timer
            // that headless tests can't rely on). The test is in the "Motion" collection so no other test switches it back.
            Motion.Set(false);
            var page = window.GetVisualDescendants().OfType<EnginesPage>().Single();
            var engines = ((EnginesPageViewModel)page.DataContext!).Engines;
            var (first, second, third) = (engines[0], engines[1], engines[2]);
            var list = page.FindControl<ItemsControl>("EngineList")!;
            // The first card a little below the top of the page, away from the edges that scroll the page while dragging.
            var scroller = page.FindAncestorOfType<ScrollViewer>()!;
            var top = list.ContainerFromIndex(0)!.TranslatePoint(default, scroller)!.Value.Y;
            scroller.Offset = scroller.Offset.WithY(scroller.Offset.Y + top - 150);
            Pump();

            // Only the handle has a cursor of its own: not the card, and not its arrow buttons.
            var firstCard = list.ContainerFromIndex(0)!;
            Assert.Null(firstCard.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("engine")).Cursor);
            Assert.All(firstCard.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("icon")), b => Assert.Null(b.Cursor));
            Assert.Null(list.Cursor);

            // Grab the first card and move past the middle of the second one: it moves there while dragging.
            var from = Middle(list.ContainerFromIndex(0)!, window);
            var past = Middle(list.ContainerFromIndex(1)!, window) + new Point(0, 12);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Point(0, 8));
            Assert.True(first.IsDragging);
            Assert.NotNull(list.Cursor); // the move cursor stays for the whole drag, even outside the list
            window.MouseMove(past);
            Pump();
            Assert.Equal([second, first, third], engines.Take(3));
            Assert.Equal(saved, store.Settings.EnginePriority); // saved on release

            window.MouseUp(past, MouseButton.Left);
            Pump();
            Assert.False(first.IsDragging);
            Assert.Null(list.Cursor);
            Assert.Equal(engines.Select(e => e.Converter.Id), store.Settings.EnginePriority);

            // A click without moving changes nothing.
            var order = engines.ToList();
            var at = Middle(list.ContainerFromIndex(2)!, window);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Pump();
            Assert.Equal(order, engines);
        }
        finally
        {
            window.Close();
            Motion.Set(motion);
            store.Settings.EnginePriority = saved;
            store.SaveSettings();
        }
    }





}
