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
            // The gallery clips read the published presets from a copy of the gallery's repository (LoadGallery).
            Write(folder, "gallery.webp", PresetGallery);
            Write(folder, "share.webp", ShareForGallery);
            Write(folder, "trash.webp", TrashOriginal);
            Write(folder, "formats.webp", NewFormats);
            Write(folder, "mongolian.webp", Mongolian);
            Write(folder, "more.webp", AndMore);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
            theme.Apply(new ThemeSettings(), "en");
            TestServices.EnsureInitialized("en");
        }
    }

    // ───────────────────────── Scenes of the newest deck ─────────────────────────

    /// <summary>
    /// The preset gallery (#1530): "Preset gallery" on the Presets page, then the gallery window with the presets
    /// published on filee.sh (<see cref="LocalGallery"/>): "Only in my language" ticked, the cards scrolled, one chosen,
    /// its second picture, the warning it comes with, and Install. The gallery's own window opened by the button would
    /// go to filee.sh, so the press is only shown and this window is opened on the local copy instead.
    /// </summary>
    private static Clip PresetGallery()
    {
        var clip = new Clip { Quality = 68 };
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var (presets, profiles) = (store.Presets.ToList(), store.Profiles.ToList());
        var (vm, client) = LoadGallery();
        var main = new MainWindowViewModel(AppHost.Services, loc, AppHost.Get<UpdateService>(), store);
        MainWindow? page = null;
        PresetGalleryWindow? window = null;
        try
        {
            // Frame 0: the Presets page, the pointer on its way to "Preset gallery".
            main.Navigate("presets");
            page = new MainWindow { DataContext = main, Width = 1120, Height = 630 };
            page.Show();
            Pump();
            var scene = new Scene(page, clip, "2.5.0") { FrameLength = 1 / 15.0 };
            var button = Named<Button>(page, "GalleryButton");
            scene.Place(Middle(page, button) + new Avalonia.Vector(150, 170));
            scene.Hold(0.7);
            scene.MoveTo(Middle(page, button) + new Avalonia.Vector(2, 3), 0.6);
            scene.Hold(0.15);
            Press(scene);
            page.Close();

            window = new PresetGalleryWindow { DataContext = vm, Width = 960, Height = 540 };
            ShowGallery(window);
            scene = new Scene(window, clip) { FrameLength = 1 / 12.0, Direct = true };
            var list = Named<ListBox>(window, "CardList");
            scene.Place(Middle(window, list) + new Avalonia.Vector(40, 30));
            scene.Hold(1.0);

            // Only the presets written in the app's language.
            Click(scene, window, Named<CheckBox>(window, "OnlyMyLanguage"), new Avalonia.Point(10, 0.5));
            scene.Hold(0.5);

            // Down the cards to one, and its pictures and what it does.
            var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var item = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(i => i.DataContext is PresetGalleryCardViewModel { Entry.Id: "photos-for-social-media" });
            scene.MoveTo(Middle(window, list) + new Avalonia.Vector(60, 60), 0.4);
            var top = Math.Clamp(item.Bounds.Y - 14, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));
            for (var f = 1; f <= 5; f++)
            {
                scroller.Offset = new Avalonia.Vector(0, top * Scene.EaseInOut(f / 5.0));
                scene.Tick();
            }
            scene.Hold(0.3);
            Click(scene, window, item, new Avalonia.Point(0.5, 0.35));
            WaitFor(() => vm.Detail is { Installable: true } d && d.Images.All(i => i.Bitmap is not null));
            Pump();
            scene.Hold(1.0);
            // Shown with reduced motion: the chosen preset beside the cards.
            clip.MarkPoster();
            scene.Hold(0.4);

            var second = window.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is PresetGalleryImageViewModel).ElementAt(1);
            Click(scene, window, second, new Avalonia.Point(0.5, 0.5));
            scene.Hold(1.0);
            Assert.True(vm.Detail!.HasWarnings);

            Click(scene, window, Named<Button>(window, "InstallButton"), new Avalonia.Point(0.5, 0.5));
            WaitFor(() => vm.Detail!.InstallState != GalleryInstallState.Installing);
            Assert.Equal(GalleryInstallState.Installed, vm.Detail!.InstallState);
            Pump();
            scene.Hold(2.2);
        }
        finally
        {
            page?.Close();
            window?.Close();
            main.Dispose();
            vm.Dispose();
            client.Dispose();
            store.Presets.Clear();
            store.Presets.AddRange(presets);
            store.Profiles.Clear();
            store.Profiles.AddRange(profiles);
            store.SaveLibrary();
        }
        return clip;
    }

    /// <summary>
    /// "Export for the gallery…" (#1530): a preset of one's own ticked and found ready to share with the warning the
    /// gallery will show, a second one that saves into a folder of its own ticked and listed as what can't be shared,
    /// left out again, and preset.json saved.
    /// </summary>
    private static Clip ShareForGallery()
    {
        var clip = new Clip { Quality = 78 };
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-share-").FullName;
        var blog = new Preset
        {
            Id = "whatsnew-blog",
            Name = "Blog photos",
            TargetFormat = "webp",
            Image = { Quality = 80, Resize = ResizeMode.LongEdge, LongEdge = 1600, KeepMetadata = false },
            Output = { FileNamePattern = "{name}_blog" },
        };
        var handOff = new Preset
        {
            Id = "whatsnew-hand-off",
            Name = "Client hand-off PDF",
            TargetFormat = "pdf",
            Output = { Location = OutputLocation.CustomFolder, CustomFolder = @"D:\Clients\Out" },
        };
        store.Presets.InsertRange(0, [blog, handOff]);
        var vm = new GalleryExportViewModel(store, loc, blog, _ => Task.CompletedTask, () => Task.FromResult<string?>(Path.Combine(folder, "preset.json")));
        var window = new GalleryExportWindow { DataContext = vm, Width = 818, Height = 460 };
        try
        {
            window.Show();
            Pump();
            CheckBox Box(Preset preset) => window.GetVisualDescendants().OfType<CheckBox>()
                .Single(c => c.DataContext is GalleryExportChoice choice && choice.Preset == preset);
            var scene = new Scene(window, clip) { FrameLength = 1 / 15.0 };
            // Frame 0: one preset ticked, ready to share, with its warning.
            Assert.True(vm.CanSave);
            Assert.True(vm.HasWarnings);
            scene.Place(Middle(window, Box(blog)) + new Avalonia.Vector(90, 60));
            scene.Hold(1.5);

            Click(scene, window, Box(handOff), new Avalonia.Point(10, 0.5));
            Assert.True(vm.HasProblems);
            scene.Hold(2.0);
            Click(scene, window, Box(handOff), new Avalonia.Point(10, 0.5));
            Assert.True(vm.CanSave);
            scene.Hold(0.7);

            Click(scene, window, Named<Button>(window, "SaveButton"), new Avalonia.Point(0.5, 0.5));
            WaitFor(() => vm.Status == loc["gallery.export_saved"]);
            Pump();
            scene.Hold(2.0);
        }
        finally
        {
            window.Close();
            store.Presets.Remove(blog);
            store.Presets.Remove(handOff);
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException) { }
        }
        return clip;
    }

    /// <summary>
    /// "Move the original to the Recycle Bin / Trash after converting" (#1387): ticked in a Word to PDF preset on the
    /// Presets page and saved (the Save button's tick, #1505), then the Home page's card for such a conversion, whose
    /// Undo says the original is in the Recycle Bin / Trash too. Undo would move a file, so the press is only shown.
    /// </summary>
    private static Clip TrashOriginal()
    {
        var clip = new Clip { Quality = 72 };
        var store = AppHost.Get<UserDataStore>();
        var loc = AppHost.Get<ILocalizer>();
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-trash-").FullName;
        var word = new Preset { Id = "whatsnew-word-pdf", Name = "Word to PDF", TargetFormat = "pdf" };
        store.Presets.Insert(0, word);
        store.ClearHistory();
        var main = new MainWindowViewModel(AppHost.Services, loc, AppHost.Get<UpdateService>(), store);
        MainWindow? window = null;
        try
        {
            main.Navigate("presets");
            var presets = (PresetsPageViewModel)main.CurrentPage!;
            presets.SelectedPreset = presets.VisiblePresets.First(p => p.Preset == word);
            // Wide enough for the whole editor and its Save button.
            window = new MainWindow { DataContext = main, Width = 1120, Height = 630 };
            window.Show();
            Pump();
            var scene = new Scene(window, clip, "2.5.0") { FrameLength = 1 / 12.0 };
            var box = window.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, loc["presets.trash_original"]));
            var scroller = Named<Control>(window, "PresetEditor").FindAncestorOfType<ScrollViewer>()!;
            // Frame 0: the preset, the option further down its Output card.
            scene.Place(Middle(window, scroller) + new Avalonia.Vector(80, 40));
            scene.Hold(1.0);
            var at = box.TranslatePoint(default, (Avalonia.Visual)scroller.Content!)!.Value.Y;
            var target = Math.Clamp(at - scroller.Viewport.Height * 0.3, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));
            var start = scroller.Offset.Y;
            for (var f = 1; f <= 8; f++)
            {
                scroller.Offset = new Avalonia.Vector(0, start + (target - start) * Scene.EaseInOut(f / 8.0));
                scene.Tick();
            }
            scene.Hold(0.3);
            Click(scene, window, box, new Avalonia.Point(10, 0.5));
            // The note under it comes in: down to the end of the card.
            scene.Hold(0.2);
            window.UpdateLayout();
            start = scroller.Offset.Y;
            var end = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            for (var f = 1; f <= 4; f++)
            {
                scroller.Offset = new Avalonia.Vector(0, start + (end - start) * Scene.EaseInOut(f / 4.0));
                scene.Tick();
            }
            scene.Hold(1.2);
            // Shown with reduced motion: the option ticked, and what it does.
            clip.MarkPoster();
            Click(scene, window, Named<Button>(window, "SavePresetButton"), new Avalonia.Point(0.5, 0.5));
            Assert.Equal(SaveResult.Succeeded, presets.SaveResult);
            Assert.True(store.Presets.Single(p => p.Id == word.Id).Output.TrashOriginalAfterConvert);
            scene.Hold(1.4);

            // The conversion on the Home page: the PDF, and Undo.
            var pdf = Path.Combine(folder, "Quarterly report.pdf");
            File.WriteAllBytes(pdf, [0]);
            var photo = Path.Combine(folder, "harbour.jpg");
            DrawLandscape(photo);
            var info = new FileInfo(pdf);
            store.AddHistory(new HistoryEntry
            {
                FinishedAt = DateTime.Now.AddMinutes(-40),
                PresetName = "JPG",
                State = Filee.Core.Conversion.JobState.Completed,
                Sources = [Path.Combine(folder, "harbour.heic")],
                Outputs = [photo],
            });
            var entry = new HistoryEntry
            {
                FinishedAt = DateTime.Now,
                PresetName = word.Name,
                State = Filee.Core.Conversion.JobState.Completed,
                Sources = [Path.Combine(folder, "Quarterly report.docx")],
                Outputs = [pdf],
                Undoable = [new HistoryOutput { Path = pdf, Length = info.Length, WrittenUtc = info.LastWriteTimeUtc }],
                OriginalsInTrash = true,
            };
            store.AddHistory(entry);
            main.Navigate("home");
            var home = (HomePageViewModel)main.CurrentPage!;
            Assert.True(home.ThumbnailsLoaded.Wait(TimeSpan.FromSeconds(20)));
            Pump();
            Assert.True(home.History[0].CanUndo);
            var undo = window.GetVisualDescendants().OfType<Button>().First(b => b.Command == home.History[0].UndoCommand);
            scene.Place(Middle(window, undo) + new Avalonia.Vector(-160, 90));
            scene.Hold(0.8);
            scene.MoveTo(Middle(window, undo) + new Avalonia.Vector(2, 3), 0.6);
            scene.Hold(0.2);
            var undoAt = Middle(window, undo);
            Press(scene);
            entry.Undone = true;
            store.SaveHistory();
            WaitFor(() => home.History.Count > 0 && home.History[0].IsUndone);
            Pump();
            scene.MoveTo(undoAt + new Avalonia.Vector(60, 50), 0.4);
            scene.Hold(2.2);
        }
        finally
        {
            window?.Close();
            main.Dispose();
            store.ClearHistory();
            store.Presets.RemoveAll(p => p.Id == word.Id);
            store.SaveLibrary();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException) { }
        }
        return clip;
    }

    /// <summary>The donut opening for one new format of 2.5.0 after another, with every field on.</summary>
    private static Clip NewFormats()
    {
        var clip = new Clip { Quality = 80 };
        var store = AppHost.Get<UserDataStore>();
        var turnedOff = store.Settings.TurnedOffFields.ToList();
        store.Settings.TurnedOffFields = [];
        string[][] sets =
        [
            [@"C:\Games\materials\crate.vtf"],
            [@"C:\Boards\sensor\top_copper.gbr"],
            [@"C:\Notes\project-map.canvas"],
            [@"C:\Printer\bracket.gcode"],
            [@"C:\CCTV\entrance.nov"],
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

    /// <summary>Mongolian (#1471): the Home page, and the preset gallery with the presets' Mongolian titles and pictures.</summary>
    private static Clip Mongolian()
    {
        var clip = new Clip { Quality = 80 };
        var theme = AppHost.Get<ThemeService>();
        try
        {
            TestServices.EnsureInitialized("mn");
            theme.Apply(new ThemeSettings { ReduceMotion = false, Mode = ThemeMode.Light }, "mn");
            var main = new MainWindowViewModel(AppHost.Services, AppHost.Get<ILocalizer>(), AppHost.Get<UpdateService>(), AppHost.Get<UserDataStore>());
            main.Navigate("home");
            var home = new MainWindow { DataContext = main, Width = 960, Height = 540 };
            home.Show();
            Pump();
            clip.Add(Capture(home, "2.5.0"), 2000);
            home.Close();
            main.Dispose();

            var (vm, client) = LoadGallery();
            using (client)
            using (vm)
            {
                vm.Selected = vm.Cards[0];
                WaitFor(() => vm.Detail is { Installable: true } d && d.Images.All(i => i.Bitmap is not null));
                var window = new PresetGalleryWindow { DataContext = vm, Width = 960, Height = 540 };
                ShowGallery(window);
                clip.Add(Capture(window, direct: true), 2400);
                window.Close();
            }
        }
        finally
        {
            TestServices.EnsureInitialized("en");
            theme.Apply(new ThemeSettings { ReduceMotion = false, Mode = ThemeMode.Light }, "en");
        }
        return clip;
    }

    /// <summary>
    /// "And more": the ISO preset with UDF 2.01 (#1443), a merged PDF fitted to one paper size (#1451), and Merge PDF
    /// on the pictures donut (#1413).
    /// </summary>
    private static Clip AndMore()
    {
        var clip = new Clip { Quality = 80 };
        var loc = AppHost.Get<ILocalizer>();

        var iso = new Preset { Name = "ISO image", TargetFormat = "iso", Archive = { IsoFileSystem = IsoFileSystem.Udf201 } };
        Editor(iso, window =>
        {
            var vm = (PresetEditorViewModel)window.DataContext!;
            return window.GetVisualDescendants().OfType<ComboBox>().First(c => ReferenceEquals(c.ItemsSource, vm.IsoFileSystems));
        });

        var merge = new Preset { Name = "Merge PDF", TargetFormat = "pdf" };
        merge.Pdf.MergeIntoSingle = true;
        merge.Pdf.NormalizeMergePaper = true;
        merge.Pdf.MergePaper = PdfSheetPaper.A4;
        Editor(merge, window => Named<Control>(window, "MergePaperSettings"));

        var (donut, vm) = OpenDonut([@"C:\Scans\page-1.jpg", @"C:\Scans\page-2.jpg", @"C:\Scans\page-3.jpg"], clickMode: true);
        try
        {
            donut.DonutControl.PlayOpenAnimation();
            Run(clip, donut, 0.4);
            Highlight(donut, vm, vm.Items.ToList().FindIndex(i => i.Id == "merge-pdf"));
            clip.Add(Capture(donut), 1800);
        }
        finally
        {
            donut.Close();
        }
        return clip;

        // The preset editor scrolled to <shown>, the part of it around that control.
        void Editor(Preset preset, Func<PresetEditorWindow, Control> shown)
        {
            var window = new PresetEditorWindow { DataContext = new PresetEditorViewModel(preset, loc), Width = 560, Height = 680 };
            try
            {
                window.Show();
                Pump();
                var control = shown(window);
                control.BringIntoView();
                Pump();
                var card = (Control?)control.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("card")) ?? control;
                var bounds = new Avalonia.Rect(card.TranslatePoint(default, window)!.Value, card.Bounds.Size);
                var around = new Avalonia.Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
                var width = Math.Min(window.Bounds.Width, bounds.Width + 24);
                var height = Math.Min(window.Bounds.Height, width * CanvasHeight / CanvasWidth);
                var region = new Avalonia.Rect(bounds.Center.X - width / 2, around.Center.Y - height / 2, width, height);
                clip.Add(Capture(window, region: region), 1800);
            }
            finally
            {
                window.Close();
            }
        }
    }

    /// <summary>
    /// The presets published in the gallery, read from a copy of its repository (KnifeLemon/Filee-Presets) next to this
    /// one, or where FILEE_WHATSNEW_PRESETS says: the clips show the real presets, pictures and texts without a network.
    /// </summary>
    private static (PresetGalleryViewModel Vm, PresetGalleryClient Client) LoadGallery()
    {
        var copy = Environment.GetEnvironmentVariable("FILEE_WHATSNEW_PRESETS") ?? Path.Combine(RepositoryRoot, "..", "Filee-Presets");
        Assert.True(File.Exists(Path.Combine(copy, "index.json")),
            $"No gallery at {copy}: clone https://github.com/KnifeLemon/Filee-Presets there or set FILEE_WHATSNEW_PRESETS");
        var client = new PresetGalleryClient(new LocalGallery(copy), cacheFolder: "");
        var vm = new PresetGalleryViewModel(client, AppHost.Get<UserDataStore>(), AppHost.Get<ILocalizer>(), new Version(2, 5, 0), _ => Task.CompletedTask);
        _ = vm.LoadAsync();
        WaitFor(() => vm.State != GalleryState.Loading);
        Assert.Equal(GalleryState.Ready, vm.State);
        WaitFor(() => vm.Cards.All(c => c.Thumb is not null));
        return (vm, client);
    }

    /// <summary>
    /// filee.sh answered from a copy of the gallery's repository: its index.json as the site serves it (the paths under
    /// files/, the counted download link), the pictures and each preset.json. Nothing else is answered.
    /// </summary>
    private sealed class LocalGallery(string root) : HttpMessageHandler
    {
        private readonly string _root = Path.GetFullPath(root);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            var data = uri.Host != "filee.sh" ? null
                : path == "/presets/index.json" ? SiteIndex()
                : path.StartsWith("/presets/files/", StringComparison.Ordinal) ? Read(path["/presets/files/".Length..])
                : path.StartsWith("/presets/download/", StringComparison.Ordinal) ? Read($"presets/{path["/presets/download/".Length..]}/preset.json")
                : null;
            return Task.FromResult(data is null
                ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { RequestMessage = request }
                : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data), RequestMessage = request });
        }

        private byte[]? Read(string relative)
        {
            var file = Path.GetFullPath(Path.Combine(_root, relative));
            return file.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(file)
                ? File.ReadAllBytes(file)
                : null;
        }

        private byte[] SiteIndex()
        {
            static JsonNode Files(JsonNode? path) => "files/" + path!.GetValue<string>();
            var index = JsonNode.Parse(File.ReadAllBytes(Path.Combine(_root, "index.json")))!;
            foreach (var entry in index["presets"]!.AsArray().Select(e => e!.AsObject()))
            {
                entry["images"] = new JsonArray([.. entry["images"]!.AsArray().Select(Files)]);
                entry["thumb"] = Files(entry["thumb"]);
                entry["preset"] = Files(entry["preset"]);
                entry["download"] = "https://filee.sh/presets/download/" + entry["id"]!.GetValue<string>();
                if (entry["imagesByLang"] is JsonObject images)
                    foreach (var (language, list) in images.ToList())
                        images[language] = new JsonArray([.. list!.AsArray().Select(Files)]);
                if (entry["thumbByLang"] is JsonObject thumbs)
                    foreach (var (language, thumb) in thumbs.ToList())
                        thumbs[language] = Files(thumb);
            }
            return System.Text.Encoding.UTF8.GetBytes(index.ToJsonString());
        }
    }

    /// <summary>
    /// Shows the gallery with its cards from the top (a chosen card scrolls into view), without the focus in the search
    /// box, whose caret would blink through the clip. Its frames are drawn directly (<see cref="Scene.Direct"/>).
    /// </summary>
    private static void ShowGallery(PresetGalleryWindow window)
    {
        window.Show();
        var search = Named<TextBox>(window, "SearchBox");
        for (var i = 0; i < 10 && !search.IsFocused; i++)
            Pump(); // the window puts the focus there once it is open
        window.Focus();
        Named<ListBox>(window, "CardList").GetVisualDescendants().OfType<ScrollViewer>().First().Offset = default;
        Pump();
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
            var frame = Capture(window, version, Region, Pointer, Pressed || _grabbed, Direct);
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
        Avalonia.Point? pointer = null, bool pressed = false, bool direct = false)
    {
        if (window is RadialWindow radial)
            KeepFramesComing(radial.DonutControl);
        try
        {
            return CaptureCore(window, version, region, pointer, pressed, direct);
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
        bool direct)
    {
        if (version is not null)
        {
            foreach (var text in window.GetVisualDescendants().OfType<TextBlock>())
                if (text.Text?.Contains(UpdateService.CurrentVersion, StringComparison.Ordinal) == true)
                    text.Text = text.Text.Replace(UpdateService.CurrentVersion, version, StringComparison.Ordinal);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        using var shot = Snapshot(window, direct);
        var corner = new Avalonia.Point(0, 0);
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
    /// A made-up photo to crop (1600 × 1000): a harbour (sky, sun, sea, hills, a sail), a meadow at noon or dunes at
    /// dusk. Generated, so no picture is kept in the repository.
    /// </summary>
    private static void DrawLandscape(string path, int variant = 0)
    {
        var (sky, sun, ground, near, far) = variant switch
        {
            1 => ("gradient:#9FD3F2-#E9F6E4", "#FFF7D6", "#7DB65A", "#4E8F3C", "#A5CC7A"),
            2 => ("gradient:#F6B98A-#FCE3C4", "#FFF1D0", "#D9925A", "#B86E3E", "#E7B07A"),
            _ => ("gradient:#8EC5FC-#F8D2A6", "#FFF2C2", "#4F7CAC", "#3F6E4A", "#6C9A5B"),
        };
        using var image = new MagickImage(sky, 1600, 1000);
        var drawing = new Drawables()
            .FillColor(new MagickColor(sun)).Circle(1080, 360, 1080, 460)
            .FillColor(new MagickColor(ground)).Rectangle(0, 640, 1600, 1000)
            .FillColor(new MagickColor(far)).Polygon(new PointD(0, 700), new PointD(380, 470), new PointD(760, 690), new PointD(0, 760))
            .FillColor(new MagickColor(near)).Polygon(new PointD(600, 700), new PointD(1000, 520), new PointD(1600, 700), new PointD(1600, 760), new PointD(600, 760));
        if (variant == 0)
            drawing
                .FillColor(new MagickColor("#F2F2F2")).Polygon(new PointD(1180, 760), new PointD(1260, 600), new PointD(1260, 760))
                .FillColor(new MagickColor("#7A4E2D")).Rectangle(1150, 760, 1300, 790);
        drawing.Draw(image);
        image.Quality = 92;
        image.Write(path, MagickFormat.Jpeg);
    }

    /// <summary>
    /// Renders and writes one clip. FILEE_WHATSNEW_ONLY (names without extension, comma-separated) limits a run to some
    /// clips, e.g. <c>FILEE_WHATSNEW_ONLY=gallery,share</c>; <paramref name="onRequestOnly"/> clips (made elsewhere) are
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
