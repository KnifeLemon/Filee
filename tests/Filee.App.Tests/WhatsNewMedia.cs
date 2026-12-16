// Renders the demo animations of the "What's new" slides (src/Filee.App/Assets/WhatsNew/latest/*.webp) with the
// headless app: real windows, real donut animations, frame by frame, encoded as compact animated WebP by Magick.NET.
// The files it writes are product assets; run it again when the UI they show changes. It is explicit, so a normal test
// run skips it:
//
//   dotnet build tests/Filee.App.Tests
//   tests/Filee.App.Tests/bin/Debug/net10.0/Filee.App.Tests.exe -method "Filee.App.Tests.WhatsNewMedia.*" -explicit only
// Generate_latest renders the newest deck only: each release replaces its scenes and the version in slides.json. Older decks are
// not kept (nothing shows them, see CONTRIBUTING.md, "Releasing"), so their generators are gone too.
//
// Each clip is drawn on a 768 × 432 canvas (16:9, shown at 496 × 279 in the window, sharp up to 150 % scaling) in the
// light theme. The first frame of each clip is what reduced motion shows, so every clip starts on a meaningful picture;
// a clip that marks a better one writes it into slides.json as the slide's "poster".

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.App.Views.Pages;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Media;
using ImageMagick;
using ImageMagick.Drawing;
using static Avalonia.VisualExtensions;

namespace Filee.App.Tests;

[Collection("Motion")]
public class WhatsNewMedia
{
    internal const int CanvasWidth = 768;
    internal const int CanvasHeight = 432;
    private const double Frame = 1 / 25.0;

    /// <summary>The light theme's PageBrush: the canvas behind every clip.</summary>
    private const string Page = "#F6F5F1";

    /// <summary>Where the slides of the newest deck live in the repository (its version is in slides.json).</summary>
    private const string LatestFolder = "latest";

    /// <summary>Where the slides in the folder called <paramref name="name"/> live in the repository.</summary>
    internal static string Folder(string name) =>
        Path.Combine(RepositoryRoot, "src", "Filee.App", "Assets", "WhatsNew", name);

    internal static string RepositoryRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Filee.slnx")))
                dir = dir.Parent;
            return dir!.FullName;
        }
    }

    /// <summary>Renders the clips of the newest deck. A new release replaces the scenes below.</summary>
    [AvaloniaFact(Explicit = true)]
    public void Generate_latest()
    {
        TestServices.EnsureInitialized("en");
        var folder = Folder(LatestFolder);
        var theme = AppHost.Get<ThemeService>();
        Motion.Set(true);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        try
        {
            theme.Apply(new ThemeSettings { ReduceMotion = false, Mode = ThemeMode.Light }, "en");
            Write(folder, "password.webp", ArchivePassword);
            Write(folder, "dvd.webp", DvdTitles);
            Write(folder, "captions.webp", TranslatedCaptions);
            Write(folder, "frames.webp", MarkedFrameList);
            Write(folder, "updates.webp", UpdateCard);
            Write(folder, "formats.webp", NewFormats);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
            theme.Apply(new ThemeSettings(), "en");
            TestServices.EnsureInitialized("en");
        }
    }

    // ───────────────────────── Scenes of the newest deck ─────────────────────────

    /// <summary>The version the clips of this deck show in the sidebar (they are made before the version is bumped).</summary>
    private const string DeckVersion = "2.6.0";

    /// <summary>
    /// Password-protected archives (#1791): the password window for a ZIP, a password typed and Unpack, the window again
    /// saying the password is wrong, the right one, and the Home page's card for the folder it unpacked to. Unpack is
    /// pressed on the window itself; the archive isn't opened, so the windows are shown one after the other.
    /// </summary>
    private static Clip ArchivePassword()
    {
        var clip = new Clip { Quality = 78 };
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-password-").FullName;
        var zip = Path.Combine(folder, "Tax papers 2025.zip");
        store.ClearHistory();
        var main = new MainWindowViewModel(AppHost.Services, loc, AppHost.Get<UpdateService>(), store);
        MainWindow? home = null;
        try
        {
            foreach (var (wrong, typed) in new[] { (false, "summer2025"), (true, "Summer2025!") })
            {
                var window = new AskArchivePasswordWindow(zip, wrong);
                try
                {
                    window.Show();
                    Pump();
                    var box = Named<TextBox>(window, "PasswordBox");
                    // The caret blinks on a wall-clock timer: it would come and go at random in the clip.
                    box.CaretBlinkInterval = TimeSpan.FromHours(1);
                    if (!box.IsFocused)
                        box.Focus();
                    Pump();
                    var unpack = Named<Button>(window, "UnpackButton");
                    var scene = new Scene(window, clip) { FrameLength = 1 / 15.0 };
                    scene.Place(Middle(window, unpack) + new Avalonia.Vector(-150, -70));
                    scene.Hold(wrong ? 1.6 : 1.0);
                    // Shown with reduced motion: the window asking again after a wrong password.
                    if (wrong)
                        clip.MarkPoster();
                    foreach (var letter in typed)
                    {
                        window.KeyTextInput(letter.ToString());
                        scene.Tick();
                        scene.Tick();
                    }
                    Assert.Equal(typed, box.Text);
                    scene.Hold(0.4);
                    scene.MoveTo(Middle(window, unpack) + new Avalonia.Vector(2, 3), 0.6);
                    scene.Hold(0.12);
                    scene.Press();
                    scene.Tick();
                    scene.Tick();
                    // Released: Unpack closes the window with the password.
                    scene.Release();
                    Assert.Equal(typed, window.Result);
                }
                finally
                {
                    window.Close();
                }
            }

            // Unpacked: the folder on the Home page.
            var output = Path.Combine(folder, "Tax papers 2025");
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, "Receipts.pdf"), [0]);
            store.AddHistory(new HistoryEntry
            {
                FinishedAt = DateTime.Now,
                PresetName = loc["preset.extract"],
                State = Filee.Core.Conversion.JobState.Completed,
                Sources = [zip],
                Outputs = [output],
            });
            main.Navigate("home");
            home = new MainWindow { DataContext = main, Width = 1120, Height = 630 };
            home.Show();
            var page = (HomePageViewModel)main.CurrentPage!;
            Assert.True(page.ThumbnailsLoaded.Wait(TimeSpan.FromSeconds(20)));
            Pump();
            clip.Add(Capture(home, DeckVersion), 2600);
        }
        finally
        {
            home?.Close();
            main.Dispose();
            store.ClearHistory();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException) { }
        }
        return clip;
    }

    /// <summary>
    /// DVD disc images to video (#1606): "Choose the DVD title" for an ISO dropped on MKV, the film chosen with every
    /// track, a commentary and two subtitles left out, and Start. The titles and tracks are given as ffprobe reads them.
    /// </summary>
    private static Clip DvdTitles()
    {
        var clip = new Clip { Quality = 80 };
        var loc = AppHost.Get<ILocalizer>();
        DvdVideoIso.Title[] titles =
        [
            new(1, 1, TimeSpan.FromSeconds(24), 1),
            new(2, 2, new TimeSpan(1, 47, 32), 28),
            new(3, 3, new TimeSpan(0, 18, 5), 6),
            new(4, 1, new TimeSpan(0, 2, 10), 1),
        ];
        static Task<DvdVideoIso.Tracks> Tracks(int title, CancellationToken _) => Task.FromResult(title == 2
            ? new DvdVideoIso.Tracks(
                [new(0, "eng", "ac3", 6), new(1, "ger", "ac3", 6), new(2, "fre", "ac3", 6), new(3, "eng", "ac3", 2)],
                [new(5, "eng", "dvd_subtitle"), new(6, "ger", "dvd_subtitle"), new(7, "fre", "dvd_subtitle"),
                    new(8, "spa", "dvd_subtitle"), new(9, "dut", "dvd_subtitle")])
            : new DvdVideoIso.Tracks([new(0, "eng", "ac3", 2)], []));
        using var vm = new AskDvdViewModel(@"D:\Discs\Summer 2009.iso", titles, Tracks, loc, "mkv");
        var window = new AskDvdWindow { DataContext = vm };
        window.StartDvd.Content = loc.DisplayName(BuiltInData.CreatePresets().Single(p => p.Id == "to-mkv"));
        try
        {
            window.Show();
            WaitFor(() => !vm.IsReading);
            // The title box has the focus: its text not selected, and its caret not blinking (on a wall-clock timer, it
            // would come and go at random in the clip).
            var titleText = Named<ComboBox>(window, "TitleBox").GetVisualDescendants().OfType<TextBox>().First();
            titleText.ClearSelection();
            titleText.CaretBlinkInterval = TimeSpan.FromHours(1);
            Pump();
            CheckBox Track(string label, int skip = 0) => window.GetVisualDescendants().OfType<CheckBox>()
                .Where(c => c.DataContext is DvdTrackChoice t && t.Label == label).ElementAt(skip);
            var scene = new Scene(window, clip) { FrameLength = 1 / 15.0 };
            // Frame 0: the film chosen, every track ticked.
            scene.Place(Middle(window, Named<Control>(window, "TitleBox")) + new Avalonia.Vector(140, 30));
            scene.Hold(1.6);
            Click(scene, window, Track("English · AC-3 2.0"), new Avalonia.Point(10, 0.5));
            scene.Hold(0.3);
            Click(scene, window, Track("Español"), new Avalonia.Point(10, 0.5));
            Click(scene, window, Track("Nederlands"), new Avalonia.Point(10, 0.5));
            scene.Hold(0.8);
            var choice = vm.Result()!;
            Assert.Equal(2, choice.Title);
            Assert.Equal([0, 1, 2], choice.AudioTracks);
            Assert.Equal([5, 6, 7], choice.SubtitleTracks);
            scene.MoveTo(Middle(window, window.StartDvd) + new Avalonia.Vector(2, 3), 0.6);
            scene.Hold(0.15);
            scene.Press();
            scene.Tick();
            scene.Tick();
            clip.Hold(1200);
            scene.Release();
        }
        finally
        {
            window.Close();
        }
        return clip;
    }

    /// <summary>
    /// Translated subtitles (#1743): a preset with "Generate subtitles (Whisper)" on the Presets page, "Translate the
    /// subtitles" ticked, its language (set in the preset: the list would open a pop-up the clip can't show), "Also keep
    /// the subtitles in the spoken language", and Save.
    /// </summary>
    private static Clip TranslatedCaptions()
    {
        var clip = new Clip { Quality = 74 };
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var preset = new Preset
        {
            Id = "whatsnew-captions",
            Name = "Lecture subtitles",
            TargetFormat = "srt",
            Media = { Caption = true, SpokenLanguage = "en" },
            Translate = { TargetLanguage = "es" },
        };
        store.Presets.Insert(0, preset);
        var main = new MainWindowViewModel(AppHost.Services, loc, AppHost.Get<UpdateService>(), store);
        MainWindow? window = null;
        try
        {
            main.Navigate("presets");
            var presets = (PresetsPageViewModel)main.CurrentPage!;
            presets.SelectedPreset = presets.VisiblePresets.First(p => p.Preset == preset);
            window = new MainWindow { DataContext = main, Width = 1120, Height = 630 };
            window.Show();
            Pump();
            CheckBox Box(string key) => window.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, loc[key]));
            var scroller = Named<Control>(window, "PresetEditor").FindAncestorOfType<ScrollViewer>()!;
            var scene = new Scene(window, clip, DeckVersion) { FrameLength = 1 / 12.0 };

            // Scrolls the editor until <control> is <share> of the way down, in <frames> frames.
            void ScrollTo(Control control, double share, int frames)
            {
                window.UpdateLayout();
                var at = control.TranslatePoint(default, (Avalonia.Visual)scroller.Content!)!.Value.Y;
                var target = Math.Clamp(at - scroller.Viewport.Height * share, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));
                var start = scroller.Offset.Y;
                for (var f = 1; f <= frames; f++)
                {
                    scroller.Offset = new Avalonia.Vector(0, start + (target - start) * Scene.EaseInOut(f / (double)frames));
                    scene.Tick();
                }
            }

            // Frame 0: the preset, its subtitles further down.
            scene.Place(Middle(window, scroller) + new Avalonia.Vector(80, 40));
            scene.Hold(1.0);
            ScrollTo(Box("presets.caption_video"), 0.12, 8);
            scene.Hold(0.4);
            Click(scene, window, Box("presets.translate_captions"), new Avalonia.Point(10, 0.5));
            scene.Hold(0.3);
            ScrollTo(Box("presets.keep_original_captions"), 0.75, 4);
            scene.Hold(0.4);
            Click(scene, window, Box("presets.keep_original_captions"), new Avalonia.Point(10, 0.5));
            scene.Hold(1.2);
            // Shown with reduced motion: the subtitles translated into Spanish, the English ones kept too.
            clip.MarkPoster();
            Click(scene, window, Named<Button>(window, "SavePresetButton"), new Avalonia.Point(0.5, 0.5));
            Assert.Equal(SaveResult.Succeeded, presets.SaveResult);
            var saved = store.Presets.Single(p => p.Id == preset.Id);
            Assert.True(saved.Media.TranslateCaptions);
            Assert.True(saved.Media.KeepOriginalCaptions);
            scene.Hold(1.6);
        }
        finally
        {
            window?.Close();
            main.Dispose();
            store.Presets.RemoveAll(p => p.Id == preset.Id);
            store.SaveLibrary();
        }
        return clip;
    }

    /// <summary>
    /// Marked frames in Cut a clip (#1205): a video with three marked frames and their notes, the list opened from
    /// "Marked frames", and Export: a folder of PNGs or one PDF. The frames come from ClipWindowTests' stand-in for
    /// FFmpeg, and the export goes nowhere.
    /// </summary>
    private static Clip MarkedFrameList()
    {
        var clip = new Clip { Quality = 74 };
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var asPdf = store.Settings.FrameExportAsPdf;
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-frames-").FullName;
        var video = Path.Combine(folder, "Site walk.mp4");
        File.WriteAllBytes(video, [0]);
        const double length = 312.4;
        var frames = new ClipWindowTests.PaintedFrames(length);
        var marks = new MarkedFrames(Path.Combine(folder, "work"));
        var exported = new List<IReadOnlyList<string>>();
        var vm = new ClipWindowViewModel([video], BuiltInData.CreatePresets().Single(p => p.Id == "tool-clip"), loc, store, frames,
            _ => "mp4", (_, _) => { }, marks: marks, annotate: (_, _) => { }, exportFrames: (copies, _) => exported.Add(copies));
        ClipWindow? window = null;
        try
        {
            foreach (var (seconds, note) in new[] { (41.633, "Loose cable at the door"), (124.7, "Crack above the window"), (247.267, "Fire exit blocked by boxes") })
                MarkedCopy(video, frames, length, seconds, note);
            store.Settings.FrameExportAsPdf = true;
            // Its smallest size, 16:9. The headless platform has no transparent windows: the page colour in the corners.
            window = new ClipWindow
            {
                DataContext = vm,
                Width = 1209,
                Height = 680,
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(Page)),
            };
            window.Show();
            WaitFor(() => !vm.IsLoading && vm.Thumbnails.All(t => t is not null) && vm.DetailThumbnails.Count == ClipWindowViewModel.DetailCount);
            var reading = vm.ReloadMarkedFramesAsync();
            WaitFor(() => reading.IsCompleted && vm.MarkedCount == 3);
            Pump();

            var scene = new Scene(window, clip) { FrameLength = 1 / 12.0 };
            var button = Named<Button>(window, "MarkedFramesButton");
            scene.Place(Middle(window, button) + new Avalonia.Vector(170, -110));
            scene.Hold(1.0);
            Click(scene, window, button, new Avalonia.Point(0.5, 0.5));
            Assert.True(vm.IsTrayOpen);
            scene.Hold(1.4);
            // Shown with reduced motion: the marked frames with their notes, and Export.
            clip.MarkPoster();
            scene.MoveTo(Middle(window, Named<Border>(window, "MarkedFramesList")) + new Avalonia.Vector(30, 6), 0.6);
            scene.Hold(0.8);
            Click(scene, window, Named<Button>(window, "ExportFramesButton"), new Avalonia.Point(0.5, 0.5));
            Assert.True(vm.IsExporting);
            scene.Hold(0.9);
            Click(scene, window, Named<RadioButton>(window, "ExportPngsChoice"), new Avalonia.Point(12, 0.5));
            scene.Hold(0.9);
            Click(scene, window, Named<RadioButton>(window, "ExportPdfChoice"), new Avalonia.Point(12, 0.5));
            scene.Hold(0.6);
            Click(scene, window, Named<Button>(window, "ExportButton"), new Avalonia.Point(0.5, 0.5));
            WaitFor(() => exported.Count == 1);
            Assert.Equal(3, exported[0].Count);
            Pump();
            scene.Hold(1.6);
        }
        finally
        {
            store.Settings.FrameExportAsPdf = asPdf;
            window?.Close();
            marks.Dispose();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException) { }
        }
        return clip;
    }

    /// <summary>
    /// A marked copy of <paramref name="video"/>'s frame at <paramref name="seconds"/> with its note, next to it, as
    /// Annotate saves one: the stand-in's picture of that time, with the facts the list reads.
    /// </summary>
    private static void MarkedCopy(string video, IVideoFrameSource frames, double length, double seconds, string note)
    {
        var path = Path.Combine(Path.GetDirectoryName(video)!,
            MarkedFrames.NameFor(video, seconds).Replace(".png", " Annotated.png", StringComparison.Ordinal));
        var picture = Path.Combine(Path.GetTempPath(), $"filee-whatsnew-frame-{Guid.NewGuid():N}.jpg");
        try
        {
            Assert.True(frames.WriteFrameAsync(video, seconds, picture, 216, CancellationToken.None).GetAwaiter().GetResult());
            using var image = new MagickImage(picture);
            image.SetAttribute(FrameTags.Key, FrameTags.ToText(new FrameFacts(Path.GetFileName(video), length, new FileInfo(video).Length,
                seconds, (long)(seconds * 30), note)));
            image.Write(path, MagickFormat.Png);
        }
        finally
        {
            File.Delete(picture);
        }
    }

    /// <summary>
    /// The update card (#1897, #1903) over the Home page, with this release's own summary from CHANGELOG.md: Later,
    /// then Skip this version, which closes it while the sidebar's button stays. The card is drawn on the main window
    /// where it would sit in the screen's corner.
    /// </summary>
    private static Clip UpdateCard()
    {
        var clip = new Clip { Quality = 78 };
        var updates = AppHost.Get<UpdateService>();
        var loc = AppHost.Get<ILocalizer>();
        var store = AppHost.Get<UserDataStore>();
        var changelog = File.ReadAllText(Path.Combine(RepositoryRoot, "CHANGELOG.md"));
        updates.Notes = [ReleaseNotes.Parse(DeckVersion, changelog[changelog.IndexOf("## Unreleased", StringComparison.Ordinal)..])];
        Assert.NotEmpty(updates.Notes[0].In("en"));
        updates.LatestVersion = DeckVersion;
        var main = new MainWindowViewModel(AppHost.Services, loc, updates, store);
        MainWindow? window = null;
        UpdateNoticeWindow? notice = null;
        try
        {
            main.Navigate("home");
            window = new MainWindow { DataContext = main, Width = 1120, Height = 630 };
            window.Show();
            Pump();
            notice = new UpdateNoticeWindow(updates, loc, loc.Format("update.notice_title", DeckVersion));
            // As a copy that updates itself sees it (installed, or portable on Windows since this release): the test
            // host is neither, and its card would offer the download page instead.
            notice.DownloadText.Text = loc["update.install"];
            notice.CaptionText.Text = loc["update.notice_text"];
            notice.Show();
            Pump();
            var corner = new Avalonia.Point(window.Bounds.Width - notice.Bounds.Width, window.Bounds.Height - notice.Bounds.Height);
            var scene = new Scene(notice, clip) { FrameLength = 1 / 12.0, Direct = true, Backdrop = (window, corner) };
            var later = notice.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, loc["update.later"]));
            var skip = Named<Button>(notice, "SkipButton");
            // Frame 0: the card in the corner, with Later and Skip this version.
            scene.Place(Middle(notice, later) + new Avalonia.Vector(-170, -60));
            scene.Hold(1.4);
            scene.MoveTo(Middle(notice, later) + new Avalonia.Vector(2, 3), 0.6);
            scene.Hold(1.0);
            scene.MoveTo(Middle(notice, skip) + new Avalonia.Vector(2, 3), 0.5);
            scene.Hold(0.5);
            scene.Press();
            scene.Tick();
            scene.Tick();
            var pointer = scene.Pointer + corner;
            scene.Release(); // Skip this version: the card closes

            var after = new Scene(window, clip, "2.5.0") { FrameLength = 1 / 12.0 };
            after.Place(pointer);
            after.Hold(0.6);
            after.MoveTo(Middle(window, Named<Button>(window, "UpdateButton")) + new Avalonia.Vector(30, 4), 1.0);
            after.Hold(1.8);
        }
        finally
        {
            notice?.Close();
            window?.Close();
            main.Dispose();
            updates.LatestVersion = null;
            updates.Notes = [];
        }
        return clip;
    }

    /// <summary>The donut opening for one new format of this release after another, with every field on.</summary>
    private static Clip NewFormats()
    {
        var clip = new Clip { Quality = 80 };
        var store = AppHost.Get<UserDataStore>();
        var turnedOff = store.Settings.TurnedOffFields.ToList();
        store.Settings.TurnedOffFields = [];
        string[][] sets =
        [
            // A donut with all its slots first, for reduced motion: the subtitles have two.
            [@"C:\Models\teapot.3ds"],
            [@"C:\Movies\Extras\Commentary.sup"],
            [@"C:\Downloads\tools-setup.msi"],
            [@"C:\Research\survey-2026.omv"],
            [@"C:\Games\textures\stone_wall.blp"],
            [@"C:\Embroidery\rose.jef"],
        ];
        try
        {
            foreach (var files in sets)
            {
                var (window, vm) = OpenDonut(files, clickMode: true);
                // As someone with the optional engines sees it, not greyed out for a missing engine.
                vm.Items = vm.Items.Select(Enabled).ToList();
                Assert.NotEmpty(vm.Items);
                try
                {
                    var donut = window.DonutControl;
                    if (clip.Count == 0)
                    {
                        // Frame 0: the first donut open, for reduced motion.
                        donut.FinishAnimations();
                        Highlight(window, vm, 0);
                        clip.Add(Capture(window), 900);
                        donut.SetExternalHighlight(-1);
                    }
                    donut.PlayOpenAnimation();
                    Run(clip, window, 0.4);
                    Highlight(window, vm, 0);
                    clip.Add(Capture(window), 1100);
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            store.Settings.TurnedOffFields = turnedOff;
        }
        return clip;
    }

    private static T Named<T>(TopLevel window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static Avalonia.Point Middle(TopLevel window, Control control) =>
        control.TranslatePoint(new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    /// <summary>
    /// The pointer goes to <paramref name="control"/> and clicks it, at <paramref name="at"/>: a part of its width and
    /// height (0 to 1), or pixels from its left edge when X is more than 1.
    /// </summary>
    private static void Click(Scene scene, TopLevel window, Control control, Avalonia.Point at)
    {
        var x = at.X > 1 ? at.X : control.Bounds.Width * at.X;
        var point = control.TranslatePoint(new Avalonia.Point(x, control.Bounds.Height * at.Y), window)!.Value;
        scene.MoveTo(point + new Avalonia.Vector(2, 3), 0.5);
        scene.Hold(0.12);
        scene.Click();
        scene.Hold(0.15);
    }

    /// <summary>A press shown without input, for a button whose real click the clip can't let happen.</summary>
    private static void Press(Scene scene)
    {
        scene.Grab(true);
        scene.Tick();
        scene.Grab(false);
        scene.Tick();
    }

    // ───────────────────────── Helpers ─────────────────────────

    /// <summary>
    /// A window played frame by frame with a pointer: real pointer input (hover, press, drag) and a picture of the
    /// pointer on every frame. <see cref="Steps"/> run before each frame with its length, for what the clip times itself.
    /// </summary>
    private sealed class Scene(TopLevel window, Clip clip, string? version = null)
    {
        private bool _grabbed;
        private readonly Glide _key = new(0, 0.12, t => t);
        private (string Label, bool Down, bool Shown) _keyCap;

        public Avalonia.Point Pointer { get; private set; }
        public bool Pressed { get; private set; }
        public List<Action<double>> Steps { get; } = [];

        /// <summary>Seconds per frame.</summary>
        public double FrameLength { get; init; } = Frame;

        /// <summary>The part of the window the clip shows (in the window), or null for all of it.</summary>
        public Avalonia.Rect? Region { get; set; }

        /// <summary>
        /// False for a window whose animations the clip steps itself (the donut): the render timer would also run its
        /// frame loop, on wall-clock time.
        /// </summary>
        public bool RunsRenderTimer { get; init; } = true;

        /// <summary>
        /// The window drawn straight from its state (<see cref="Snapshot"/>): a window resized from its XAML size can
        /// keep rendering frames of that size headless.
        /// </summary>
        public bool Direct { get; init; }

        /// <summary>
        /// A window drawn behind this one, with this one's top left at <c>At</c> in it: a card that sits in the screen's
        /// corner, over Filee. The pointer is in this window, as its input is.
        /// </summary>
        public (TopLevel Window, Avalonia.Point At)? Backdrop { get; init; }

        /// <summary>Puts the pointer somewhere at once (before the first frame).</summary>
        public void Place(Avalonia.Point at)
        {
            // Tooltips open on a wall-clock delay: they would come and go at random in the clip.
            ToolTip.SetServiceEnabled(window, false);
            Pointer = at;
            window.MouseMove(at);
        }

        /// <summary>One frame; <paramref name="pointer"/>, if given, places the pointer once the frame is laid out.</summary>
        public void Tick(Func<Avalonia.Point>? pointer = null)
        {
            foreach (var step in Steps)
                step(FrameLength);
            // A few rounds are enough: the capture renders the frame itself.
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                if (RunsRenderTimer)
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            if (pointer is not null)
                Pointer = pointer();
            var frame = Capture(window, version, Region, Pointer, Pressed || _grabbed, Direct, Backdrop);
            var shown = _key.Step(_keyCap.Shown ? 1 : 0, FrameLength);
            if (shown > 0.01)
                DrawKeyCap(frame, _keyCap.Label, shown, _keyCap.Down);
            clip.Add(frame, (int)Math.Round(FrameLength * 1000));
        }

        /// <summary>A keycap at the bottom left, as the demo videos show the keys held.</summary>
        public void ShowKey(string label, bool down) => _keyCap = (label, down, true);

        public void HideKey() => _keyCap = _keyCap with { Shown = false };

        /// <summary>A key pressed: shown down, and <paramref name="press"/> sends it.</summary>
        public void Key(string label, Action press)
        {
            ShowKey(label, down: true);
            press();
            Tick();
        }

        public void Hold(double seconds)
        {
            for (var i = (int)Math.Round(seconds / FrameLength); i > 0; i--)
                Tick();
        }

        /// <summary>Moves the pointer to <paramref name="to"/> along a slight curve, easing in and out (a drag while pressed).</summary>
        public void MoveTo(Avalonia.Point to, double seconds)
        {
            var from = Pointer;
            var normal = new Avalonia.Vector(from.Y - to.Y, to.X - from.X) * 0.06;
            var frames = Math.Max(1, (int)Math.Round(seconds / FrameLength));
            for (var i = 1; i <= frames; i++)
            {
                var u = EaseInOut(i / (double)frames);
                Pointer = new Avalonia.Point(from.X + (to.X - from.X) * u, from.Y + (to.Y - from.Y) * u) + normal * Math.Sin(Math.PI * u);
                window.MouseMove(Pointer, Pressed ? RawInputModifiers.LeftMouseButton : RawInputModifiers.None);
                Tick();
            }
        }

        public void Press()
        {
            window.MouseDown(Pointer, MouseButton.Left);
            Pressed = true;
        }

        public void Release()
        {
            window.MouseUp(Pointer, MouseButton.Left);
            Pressed = false;
        }

        /// <summary>A click, the button shown pressed for a frame.</summary>
        public void Click()
        {
            Press();
            Tick();
            Release();
        }

        /// <summary>The pointer drawn pressed without input: for a control the clip moves through its settings.</summary>
        public void Grab(bool grabbed) => _grabbed = grabbed;

        public static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }

    /// <summary>A value easing to where the styles put it, as their transition would: a new target starts from where it is.</summary>
    private sealed class Glide(double value, double seconds, Func<double, double> easing)
    {
        private double _from = value, _to = value;
        private double _age = double.PositiveInfinity; // at rest
        private double _value = value;

        public double Step(double target, double dt)
        {
            if (target != _to)
                (_from, _to, _age) = (_value, target, 0);
            _age += dt;
            _value = _from + (_to - _from) * easing(Math.Clamp(_age / seconds, 0, 1));
            return _value;
        }
    }

    private static (RadialWindow Window, RadialViewModel Vm) OpenDonut(IReadOnlyList<string> files, bool clickMode, bool backFace = false)
    {
        var vm = AppHost.Get<RadialViewModel>();
        if (!clickMode)
            vm.ResetForDrag();
        vm.Load(files, clickMode, backFace);
        vm.FitToThisDonut();
        // The headless platform has no transparent windows: the page colour instead of black around the donut.
        var window = new RadialWindow { DataContext = vm, Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(Page)) };
        window.Show();
        Pump();
        return (window, vm);
    }

    private static DonutItem Enabled(DonutItem item) => new()
    {
        Id = item.Id,
        Label = item.Label,
        Caption = item.Caption,
        Children = item.Children?.Select(Enabled).ToList(),
    };

    private static void Highlight(RadialWindow window, RadialViewModel vm, int index)
    {
        window.DonutControl.SetExternalHighlight(index);
        vm.ShowHint(index, -1, centerHot: false);
        Settle(window.DonutControl);
    }

    /// <summary>Lets the donut's springs (highlight, hub) come to rest, and draws it.</summary>
    private static void Settle(DonutMenu donut)
    {
        for (var i = 0; i < 90; i++)
            donut.Advance(1 / 60.0);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>One frame: the donut's clock moves on by <see cref="Frame"/>.</summary>
    private static void Step(DonutMenu donut)
    {
        KeepFramesComing(donut);
        donut.Advance(Frame);
        Dispatcher.UIThread.RunJobs();
        KeepFramesComing(donut);
    }

    /// <summary>Runs the donut's animations <paramref name="seconds"/> (or until <paramref name="until"/>), a frame every <see cref="Frame"/>.</summary>
    private static void Run(Clip clip, RadialWindow window, double seconds, Func<bool>? until = null)
    {
        for (var t = 0.0; t < seconds && until?.Invoke() != true; t += Frame)
        {
            Step(window.DonutControl);
            clip.Add(Capture(window), (int)(Frame * 1000));
        }
    }

    private static void Pump()
    {
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
        Assert.True(condition());
    }

    /// <summary>
    /// A rendered frame of <paramref name="window"/> centred on the page-coloured canvas, scaled down to fit. With
    /// <paramref name="version"/>, the sidebar shows that version instead of the one being built (the clips are made
    /// before the version is bumped). With <paramref name="pointer"/> (in the window), a mouse pointer is drawn there.
    /// </summary>
    private static MagickImage Capture(TopLevel window, string? version = null, Avalonia.Rect? region = null,
        Avalonia.Point? pointer = null, bool pressed = false, bool direct = false, (TopLevel Window, Avalonia.Point At)? backdrop = null)
    {
        if (window is RadialWindow radial)
            KeepFramesComing(radial.DonutControl);
        try
        {
            return CaptureCore(window, version, region, pointer, pressed, direct, backdrop);
        }
        finally
        {
            if (window is RadialWindow after)
                KeepFramesComing(after.DonutControl);
        }
    }

    private static readonly System.Reflection.FieldInfo LastFrameTick =
        typeof(DonutMenu).GetField("_lastTick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("DonutMenu._lastTick is gone: update WhatsNewMedia.KeepFramesComing");

    /// <summary>
    /// Taking a frame (PNG, compare) takes longer than the donut's stalled-frames watchdog waits (StalledLoopMs), which
    /// would then jump every animation to its end. The clips step the clock themselves, so the watchdog is told that
    /// frames are coming.
    /// </summary>
    private static void KeepFramesComing(DonutMenu donut) => LastFrameTick.SetValue(donut, Environment.TickCount64);

    /// <summary>
    /// The window as it is drawn now, at its own size. <paramref name="direct"/> draws it from its state, as the donut
    /// always is, without a frame of the render timer.
    /// </summary>
    private static MagickImage Snapshot(TopLevel window, bool direct = false)
    {
        using var png = new MemoryStream();
        if (direct || window is RadialWindow)
        {
            // The donut is drawn straight from its state: the clips step its clock themselves, and the render timer
            // would run its own frame loop as well.
            window.UpdateLayout();
            using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(
                new Avalonia.PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height)));
            bitmap.Render(window);
            bitmap.Save(png, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        else
        {
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(png, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        png.Position = 0;
        return new MagickImage(png);
    }

    private static MagickImage CaptureCore(TopLevel window, string? version, Avalonia.Rect? region, Avalonia.Point? pointer, bool pressed,
        bool direct, (TopLevel Window, Avalonia.Point At)? backdrop = null)
    {
        if (version is not null)
        {
            foreach (var text in window.GetVisualDescendants().OfType<TextBlock>())
                if (text.Text?.Contains(UpdateService.CurrentVersion, StringComparison.Ordinal) == true)
                    text.Text = text.Text.Replace(UpdateService.CurrentVersion, version, StringComparison.Ordinal);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        using var shot = backdrop is { } behind ? Over(behind.Window, window, behind.At, direct) : Snapshot(window, direct);
        // Where the window's top left is drawn; the pointer is in the window.
        var corner = backdrop is { } b ? new Avalonia.Point(-b.At.X, -b.At.Y) : new Avalonia.Point(0, 0);
        if (region is { } r)
        {
            var x = (int)Math.Clamp(r.X, 0, Math.Max(0, shot.Width - r.Width));
            var y = (int)Math.Clamp(r.Y, 0, Math.Max(0, shot.Height - r.Height));
            shot.Crop(new MagickGeometry(x, y, (uint)r.Width, (uint)r.Height));
            shot.ResetPage();
            corner = new Avalonia.Point(x, y);
        }
        var canvas = new MagickImage(new MagickColor(Page), CanvasWidth, CanvasHeight);
        var scale = Math.Min(1, Math.Min((double)CanvasWidth / shot.Width, (double)CanvasHeight / shot.Height));
        if (scale < 1)
        {
            shot.FilterType = FilterType.Lanczos;
            shot.Resize((uint)Math.Round(shot.Width * scale), (uint)Math.Round(shot.Height * scale));
        }
        canvas.Composite(shot, Gravity.Center, CompositeOperator.Over);
        if (pointer is { } p)
        {
            var left = (CanvasWidth - (int)shot.Width) / 2;
            var top = (CanvasHeight - (int)shot.Height) / 2;
            DrawPointer(canvas, new PointD(left + (p.X - corner.X) * scale, top + (p.Y - corner.Y) * scale), pressed);
        }
        return canvas;
    }

    /// <summary><paramref name="window"/> drawn over <paramref name="backdrop"/>, its top left at <paramref name="at"/>.</summary>
    private static MagickImage Over(TopLevel backdrop, TopLevel window, Avalonia.Point at, bool direct)
    {
        var behind = Snapshot(backdrop);
        using var front = Snapshot(window, direct);
        behind.Composite(front, (int)Math.Round(at.X), (int)Math.Round(at.Y), CompositeOperator.Over);
        return behind;
    }

    /// <summary>A keyboard key at the bottom left of the canvas, <paramref name="opacity"/> 0 to 1, pressed or not.</summary>
    private static void DrawKeyCap(MagickImage canvas, string label, double opacity, bool down)
    {
        var font = Path.Combine(RepositoryRoot, "src", "Filee.App", "Assets", "Fonts", "NotoSans-Bold.ttf");
        var width = Math.Max(46, 22 + 11 * label.Length);
        var (x, y) = (40.0, CanvasHeight - 70.0 + (down ? 2 : 0));
        var alpha = (byte)Math.Round(255 * opacity);
        MagickColor Colour(string hex, double share = 1)
        {
            var c = new MagickColor(hex);
            return new MagickColor(c.R, c.G, c.B, (byte)Math.Round(alpha * share));
        }
        var drawing = new Drawables()
            .StrokeColor(Colour("#000000", 0)).FillColor(Colour("#000000", 0.14)).RoundRectangle(x, y + 4, x + width, y + 38, 9, 9)
            .FillColor(Colour("#FFFFFF")).StrokeColor(Colour(down ? "#7F77DD" : "#D6D3CB")).StrokeWidth(down ? 1.6 : 1)
            .RoundRectangle(x, y, x + width, y + 34, 9, 9);
        if (File.Exists(font))
            drawing.Font(font);
        drawing.FontPointSize(15).StrokeColor(Colour("#000000", 0)).FillColor(Colour("#1F1E1D"))
            .TextAlignment(TextAlignment.Center).Text(x + width / 2.0, y + 23, label)
            .Draw(canvas);
    }

    /// <summary>An arrow pointer with its tip at <paramref name="tip"/>, a little smaller while pressed.</summary>
    private static void DrawPointer(MagickImage canvas, PointD tip, bool pressed)
    {
        var size = pressed ? 1.06 : 1.15;
        PointD[] shape = [new(0, 0), new(0, 17.5), new(4.2, 13.6), new(7.1, 20.3), new(10.1, 19), new(7.3, 12.5), new(12.8, 12.5)];
        PointD[] At(double dx, double dy) => [.. shape.Select(q => new PointD(tip.X + q.X * size + dx, tip.Y + q.Y * size + dy))];
        new Drawables()
            .StrokeLineJoin(LineJoin.Round)
            .FillColor(new MagickColor("#00000038")).StrokeColor(new MagickColor("#0000001F")).StrokeWidth(2.4).Polygon(At(0.6, 1.6))
            .FillColor(MagickColors.White).StrokeColor(new MagickColor("#1F1E1D")).StrokeWidth(1.15).Polygon(At(0, 0))
            .Draw(canvas);
    }

    /// <summary>
    /// Renders and writes one clip. FILEE_WHATSNEW_ONLY (names without extension, comma-separated) limits a run to some
    /// clips, e.g. <c>FILEE_WHATSNEW_ONLY=password,dvd</c>; <paramref name="onRequestOnly"/> clips (made elsewhere) are
    /// written only when named there.
    /// </summary>
    private static void Write(string folder, string name, Func<Clip> render, bool onRequestOnly = false)
    {
        var only = Environment.GetEnvironmentVariable("FILEE_WHATSNEW_ONLY");
        var named = !string.IsNullOrWhiteSpace(only)
                    && only.Split(',', StringSplitOptions.TrimEntries).Contains(Path.GetFileNameWithoutExtension(name), StringComparer.OrdinalIgnoreCase);
        if (onRequestOnly ? !named : !string.IsNullOrWhiteSpace(only) && !named)
            return;
        var language = AppHost.Get<ILocalizer>().Language;
        Console.WriteLine($"Rendering {language}: {name}");
        using (var clip = render())
        {
            var path = Path.Combine(folder, name);
            clip.WriteWebP(path);
            // The first frame next to the screenshots, for review.
            clip.SaveFirstFrame(TestServices.ScreenshotPath($"whatsnew-{language}-" + Path.ChangeExtension(name, ".png")));
            Assert.InRange(new FileInfo(path).Length, 1, 400 * 1024);
            if (language != "en" || clip.Poster is not null)
                SetPoster(folder, name, clip.PosterIn(path));
        }
    }

    /// <summary>Writes the frame a clip marked as its <c>poster</c> into the slide of slides.json that shows it.</summary>
    private static void SetPoster(string folder, string media, int frame)
    {
        var language = AppHost.Get<ILocalizer>().Language;
        if (language != "en")
        {
            var manifest = Path.Combine(Path.GetDirectoryName(folder)!, "slides.json");
            var root = JsonNode.Parse(File.ReadAllText(manifest))!;
            var item = root["slides"]!.AsArray().Single(s => s!["media"]!.GetValue<string>() == media)!;
            item["localizedMedia"] ??= new JsonObject();
            item["localizedMedia"]![language] = new JsonObject { ["media"] = $"{language}/{media}", ["poster"] = frame };
            File.WriteAllText(manifest, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n");
            return;
        }
        var path = Path.Combine(folder, "slides.json");
        var text = File.ReadAllText(path);
        var slide = Regex.Match(text, $$"""\{[^{}]*"media": "{{Regex.Escape(media)}}"[^{}]*\}""");
        Assert.True(slide.Success, $"slides.json has no slide showing {media}");
        var updated = Regex.Replace(slide.Value, """ "poster": \d+,""", "")
            .Replace($"\"media\": \"{media}\",", $"\"media\": \"{media}\", \"poster\": {frame},", StringComparison.Ordinal);
        File.WriteAllText(path, text.Replace(slide.Value, updated, StringComparison.Ordinal));
    }

    /// <summary>Frames with how long each shows; a frame identical to the one before only lengthens it.</summary>
    private sealed class Clip : IDisposable
    {
        private readonly List<(MagickImage Image, int Milliseconds)> _frames = [];

        public int Count => _frames.Count;

        /// <summary>WebP quality of the frames: lower for a long clip with much movement, to stay within the budget.</summary>
        public uint Quality { get; init; } = 82;

        /// <summary>The frame reduced motion shows instead of the first (<see cref="MarkPoster"/>).</summary>
        public int? Poster { get; private set; }

        /// <summary>The frame added last is the clip's poster.</summary>
        public void MarkPoster() => Poster = _frames.Count - 1;

        /// <summary>Shows the last frame <paramref name="milliseconds"/> longer.</summary>
        public void Hold(int milliseconds) => _frames[^1] = (_frames[^1].Image, _frames[^1].Milliseconds + milliseconds);

        public void Add(MagickImage image, int milliseconds)
        {
            if (_frames.Count > 0 && _frames[^1].Image.Compare(image, ErrorMetric.Absolute) == 0)
            {
                _frames[^1] = (_frames[^1].Image, _frames[^1].Milliseconds + milliseconds);
                image.Dispose();
                return;
            }
            _frames.Add((image, milliseconds));
        }

        public void WriteWebP(string path)
        {
            using var collection = new MagickImageCollection();
            foreach (var (image, milliseconds) in _frames)
            {
                var copy = image.Clone();
                // Delays are in 1/100 s; at least 2 so viewers don't speed the frame up.
                copy.AnimationDelay = (uint)Math.Max(2, Math.Round(milliseconds / 10.0));
                copy.AnimationTicksPerSecond = 100;
                copy.Quality = Quality;
                collection.Add(copy);
            }
            var defines = new ImageMagick.Formats.WebPWriteDefines { Method = 6, Lossless = false, ThreadLevel = true };
            if (_frames.Count > 1)
                collection[0].Settings.SetDefine(MagickFormat.WebP, "mixed", "true");
            collection.Write(path, defines);
        }

        public void SaveFirstFrame(string path) => _frames[0].Image.Write(path, MagickFormat.Png);

        /// <summary>
        /// The poster's frame in the file written to <paramref name="path"/> (0 without a poster): the encoder can merge
        /// a frame into the one before when they come out the same, which moves the frames after it.
        /// </summary>
        public int PosterIn(string path)
        {
            if (Poster is not { } poster)
                return 0;
            using var written = new MagickImageCollection(path);
            if (written.Count == _frames.Count)
                return poster;
            written.Coalesce();
            var wanted = _frames[poster].Image;
            return Enumerable.Range(0, written.Count).MinBy(i => wanted.Compare(written[i], ErrorMetric.RootMeanSquared));
        }

        public void Dispose()
        {
            foreach (var (image, _) in _frames)
                image.Dispose();
            _frames.Clear();
        }
    }
}
