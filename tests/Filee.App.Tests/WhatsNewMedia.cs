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
            Write(folder, "shift.webp", ShiftDates);
            Write(folder, "circle.webp", CropCircle);
            Write(folder, "pdf.webp", CleanUpPdf);
            Write(folder, "embroidery.webp", Embroidery);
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

    /// <summary>
    /// Shift dates (#2094): photos of a trip from a camera still on the time of home, nine hours behind: 9 typed into
    /// the hours, and every photo's date after it changes in the list. ExifTool is a stand-in here.
    /// </summary>
    private static Clip ShiftDates()
    {
        var clip = new Clip { Quality = 78 };
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-shift-").FullName;
        ShiftDatesWindow? window = null;
        try
        {
            string[] taken = ["2026:10:04 22:12:40", "2026:10:04 22:47:03", "2026:10:05 00:31:18", "2026:10:05 01:05:52", "2026:10:05 03:20:09", "2026:10:05 04:44:31"];
            var dates = new Dictionary<string, IReadOnlyDictionary<string, string>>();
            for (var i = 0; i < taken.Length; i++)
            {
                var path = Path.Combine(folder, $"Kyoto {i + 1:00}.jpg");
                File.WriteAllText(path, "x");
                dates[path] = new Dictionary<string, string> { ["ExifIFD:DateTimeOriginal"] = taken[i], ["ExifIFD:CreateDate"] = taken[i] };
            }
            var engines = new ShiftDatesEngines
            {
                Locate = () => "exiftool",
                NeedsPerl = _ => false,
                Read = (_, paths, _, _) => Task.FromResult<IReadOnlyDictionary<string, (IReadOnlyDictionary<string, string>? Fields, string? Error)>>(
                    paths.ToDictionary(p => p, p => ((IReadOnlyDictionary<string, string>?)dates[p], (string?)null))),
            };
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);
            var store = new UserDataStore(Path.Combine(folder, "data"));
            store.Load();
            var vm = new ShiftDatesViewModel([.. dates.Keys], preset, AppHost.Get<ILocalizer>(), store, engines, (_, _) => { });
            window = new ShiftDatesWindow { DataContext = vm, Width = 1160, Height = 652 };
            window.Show();
            WaitFor(() => !vm.IsReading);
            Pump();
            var scene = new Scene(window, clip) { FrameLength = 1 / 12.0 };
            var hours = window.GetVisualDescendants().OfType<NumericUpDown>().Where(n => n.Classes.Contains("amount")).ElementAt(1);
            var box = hours.GetVisualDescendants().OfType<TextBox>().First();
            scene.Place(Middle(window, hours) + new Avalonia.Vector(220, 150));
            scene.Hold(1.1);
            scene.MoveTo(Middle(window, box), 0.6);
            scene.Hold(0.1);
            scene.Click();
            box.SelectAll();
            scene.Hold(0.35);
            window.KeyTextInput("9");
            Pump();
            Assert.Equal(9, (int)vm.Hours!);
            scene.Hold(0.8);
            // Shown with reduced motion: each photo with its date now and after.
            clip.MarkPoster();
            scene.MoveTo(Middle(window, Named<Button>(window, "ShiftButton")) + new Avalonia.Vector(2, 3), 0.8);
            scene.Hold(0.5);
            // Not a real click: it closes the window.
            Press(scene);
            clip.Hold(1500);
        }
        finally
        {
            window?.Close();
            DeleteFolder(folder);
        }
        return clip;
    }

    /// <summary>
    /// Crop to a circle (#2262): Circle in the crop bar, the circle dragged over the balloon, a handle pulled, and Save.
    /// </summary>
    private static Clip CropCircle()
    {
        var clip = new Clip { Quality = 76 };
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-circle-").FullName;
        var clock = System.Diagnostics.Stopwatch.GetTimestamp();
        CropCanvas.Clock = () => clock;
        CropOverlayWindow? window = null;
        try
        {
            var picture = Path.Combine(folder, "balloon.png");
            DrawBalloon(picture);
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == "tool-crop");
            var vm = new CropOverlayViewModel([picture], preset, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>());
            window = new CropOverlayWindow
            {
                DataContext = vm,
                Width = 889, // 16:9 at the window's least height
                Height = 500,
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(Page)),
            };
            window.Show();
            WaitFor(() => vm.PreviewImage is not null && !vm.IsBusy);
            window.Classes.Set("reduced-motion", true);
            Pump();
            var scene = new Scene(window, clip) { FrameLength = 1 / 16.0 };
            scene.Steps.Add(dt => clock += (long)(System.Diagnostics.Stopwatch.Frequency * dt));
            var canvas = window.CropCanvas;
            var origin = (Avalonia.Vector)canvas.TranslatePoint(default, window)!.Value;
            var image = canvas.CalculateImageBounds().Translate(origin);
            Avalonia.Point OnPicture(double x, double y) => new(image.X + image.Width * x, image.Y + image.Height * y);

            scene.Place(OnPicture(0.75, 0.7));
            scene.Hold(0.8);
            scene.MoveTo(Middle(window, Named<Avalonia.Controls.Primitives.ToggleButton>(window, "CircleButton")), 0.7);
            scene.Hold(0.15);
            scene.Click();
            Assert.True(vm.IsCircleOn);
            scene.Hold(0.6);

            Avalonia.Rect Frame() => canvas.GetScreenCropRect(canvas.CalculateImageBounds()).Translate(origin);
            // The handle on its right pulled in, then the circle moved onto the balloon.
            scene.MoveTo(new(Frame().Right, Frame().Center.Y), 0.6);
            scene.Press();
            scene.Tick();
            scene.MoveTo(new(Frame().X + image.Height * 0.64, Frame().Center.Y), 0.8);
            scene.Release();
            scene.Hold(0.2);
            scene.MoveTo(Frame().Center, 0.4);
            scene.Press();
            scene.Tick();
            scene.MoveTo(OnPicture(BalloonX, BalloonY), 0.9);
            scene.Release();
            scene.Hold(0.5);
            // Shown with reduced motion: the circle round the balloon.
            clip.MarkPoster();
            scene.MoveTo(Middle(window, Named<Button>(window, "PrimaryButton")) + new Avalonia.Vector(2, 3), 0.7);
            scene.Hold(0.15);
            Press(scene);
            clip.Hold(1400);
        }
        finally
        {
            window?.Close();
            CropCanvas.Clock = System.Diagnostics.Stopwatch.GetTimestamp;
            DeleteFolder(folder);
        }
        return clip;
    }

    private const double BalloonX = 0.62, BalloonY = 0.4;

    /// <summary>A striped hot-air balloon over hills.</summary>
    private static void DrawBalloon(string path)
    {
        const int width = 1600, height = 1000;
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(width, height));
        var canvas = surface.Canvas;
        using var paint = new SkiaSharp.SKPaint { IsAntialias = true };
        paint.Shader = SkiaSharp.SKShader.CreateLinearGradient(new(0, 0), new(0, height),
            [new(126, 182, 232), new(250, 226, 196)], [0, 0.85f], SkiaSharp.SKShaderTileMode.Clamp);
        canvas.DrawRect(0, 0, width, height, paint);
        paint.Shader = null;
        void Hill(SkiaSharp.SKColor colour, float top, float wave, float shift)
        {
            using var line = new SkiaSharp.SKPath();
            line.MoveTo(0, height);
            for (var x = 0; x <= width; x += 20)
                line.LineTo(x, top + wave * MathF.Sin(x / 260f + shift));
            line.LineTo(width, height);
            line.Close();
            paint.Color = colour;
            canvas.DrawPath(line, paint);
        }
        Hill(new(142, 178, 160), 760, 46, 0.4f);
        Hill(new(92, 142, 112), 840, 38, 2.2f);

        var (cx, cy, r) = ((float)(BalloonX * width), (float)(BalloonY * height) - 82, 190f);
        using (var envelope = new SkiaSharp.SKPath())
        {
            envelope.MoveTo(cx - 34, cy + r * 1.42f);
            envelope.CubicTo(cx - 70, cy + r * 1.05f, cx - r, cy + r * 0.7f, cx - r, cy);
            envelope.ArcTo(new SkiaSharp.SKRect(cx - r, cy - r, cx + r, cy + r), 180, 180, false);
            envelope.CubicTo(cx + r, cy + r * 0.7f, cx + 70, cy + r * 1.05f, cx + 34, cy + r * 1.42f);
            envelope.Close();
            canvas.Save();
            canvas.ClipPath(envelope, antialias: true);
            SkiaSharp.SKColor[] stripes = [new(226, 84, 74), new(250, 196, 92), new(240, 240, 232), new(74, 128, 190)];
            for (var i = 0; i < 8; i++)
            {
                paint.Color = stripes[i % stripes.Length];
                canvas.DrawRect(cx - r + i * r / 4, cy - r, r / 4 + 1, r * 2.6f, paint);
            }
            canvas.Restore();
        }
        paint.Color = new(92, 66, 48);
        paint.StrokeWidth = 4;
        canvas.DrawLine(cx - 30, cy + r * 1.4f, cx - 24, cy + r * 1.62f, paint);
        canvas.DrawLine(cx + 30, cy + r * 1.4f, cx + 24, cy + r * 1.62f, paint);
        canvas.DrawRoundRect(cx - 32, cy + r * 1.6f, 64, 48, 8, 8, paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    /// <summary>
    /// Clean up PDF and Rasterize PDF (#2091, #2417) are on no donut: the palette of the toolbar editor searched for
    /// the first one, and its chip dragged onto the PDF donut.
    /// </summary>
    private static Clip CleanUpPdf()
    {
        var clip = new Clip { Quality = 76 };
        var store = AppHost.Get<UserDataStore>();
        var pdf = store.Profiles.Single(p => p.Id == "pdf");
        var (front, back) = (pdf.PresetIds.ToList(), pdf.BackPresetIds?.ToList());
        MainWindow? window = null;
        MainWindowViewModel? vm = null;
        try
        {
            vm = new MainWindowViewModel(AppHost.Services, AppHost.Get<ILocalizer>(), AppHost.Get<UpdateService>(), store);
            window = new MainWindow { DataContext = vm, Width = 1280, Height = 720 };
            window.Show();
            vm.Navigate("toolbar");
            var page = (ToolbarPageViewModel)vm.CurrentPage!;
            page.SelectedProfile = page.Profiles.Single(p => p.Profile.Id == "pdf");
            Pump();
            // The donut and the palette, without the rest of the window.
            var scene = new Scene(window, clip) { FrameLength = 1 / 12.0, Region = new Avalonia.Rect(480, 90, 800, 450) };
            var search = Named<TextBox>(window, "PaletteSearchBox");
            scene.Place(Middle(window, search) + new Avalonia.Vector(-120, 160));
            scene.Hold(0.9);
            scene.MoveTo(Middle(window, search), 0.6);
            scene.Click();
            foreach (var letter in "up pdf")
            {
                window.KeyTextInput(letter.ToString());
                scene.Hold(0.12);
            }
            scene.Hold(0.4);
            var chip = window.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Classes.Contains("chip") && b.DataContext is PaletteChip { PresetId: BuiltInData.CleanUpPdfId } && b.IsEffectivelyVisible);
            var donut = Named<DonutMenu>(window, "Donut");
            var centre = new Avalonia.Point(donut.Bounds.Width / 2, donut.Bounds.Height / 2);
            scene.MoveTo(Middle(window, chip), 0.6);
            scene.Press();
            scene.Tick();
            scene.MoveTo(donut.TranslatePoint(DonutGeometry.PointAt(centre, donut.OuterRadius * (1 + donut.HoleRatio) / 2,
                DonutGeometry.MidAngle(1, donut.Items!.Count)), window)!.Value, 1.1);
            scene.Hold(0.3);
            scene.Release();
            Pump();
            Assert.Contains(BuiltInData.CleanUpPdfId, page.SelectedProfile!.Profile.PresetIds);
            scene.Hold(0.5);
            // Shown with reduced motion: the preset on the PDF donut.
            clip.MarkPoster();
            clip.Hold(1800);
        }
        finally
        {
            window?.Close();
            vm?.Dispose();
            (pdf.PresetIds, pdf.BackPresetIds) = (front, back);
        }
        return clip;
    }

    /// <summary>The donut of embroidery designs (#397): a PES to JEF, and a DST to PES.</summary>
    private static Clip Embroidery() => Donuts([([@"C:\Sewing\Flower.pes"], "jef"), ([@"C:\Sewing\Team logo.dst"], "pes")]);

    /// <summary>The donut opening for one new format of this release after another, with every field on.</summary>
    private static Clip NewFormats() => Donuts(
    [
        // A donut with all its slots first, for reduced motion.
        ([@"C:\Pixel art\Walking cat.aseprite"], null),
        ([@"C:\Amiga\Sunset.iff"], null),
        ([@"C:\Work\Floor plan.dwfx"], null),
        ([@"C:\Fonts\Collection.ttc"], null),
    ]);

    /// <summary>The donut opening for each set of files, on its first slice or the one that makes <c>Target</c>.</summary>
    private static Clip Donuts((string[] Files, string? Target)[] sets)
    {
        var clip = new Clip { Quality = 80 };
        var store = AppHost.Get<UserDataStore>();
        var turnedOff = store.Settings.TurnedOffFields.ToList();
        store.Settings.TurnedOffFields = [];
        try
        {
            foreach (var (files, target) in sets)
            {
                var (window, vm) = OpenDonut(files, clickMode: true);
                // Only PDF to HWP waits for an optional engine here, and an embroidery design is in its own format already.
                // A format that fills no slice of its donut until a preset is added (SnapGene, Outlook mailboxes) must not
                // look as if it did.
                Assert.All(vm.Items, i => Assert.True(i.IsEnabled || i.Label is "HWP" or "PES" or "DST", $"{files[0]}: {i.Label} doesn't work"));
                vm.Items = vm.Items.Select(Enabled).ToList();
                Assert.NotEmpty(vm.Items);
                var index = target is null ? 0 : vm.Items.ToList().FindIndex(i => store.FindPreset(i.Id)?.TargetFormat == target);
                Assert.True(index >= 0, $"no slice makes {target}");
                try
                {
                    var donut = window.DonutControl;
                    if (clip.Count == 0)
                    {
                        // Frame 0: the first donut open, for reduced motion.
                        donut.FinishAnimations();
                        Highlight(window, vm, index);
                        clip.Add(Capture(window), 900);
                        donut.SetExternalHighlight(-1);
                    }
                    donut.PlayOpenAnimation();
                    Run(clip, window, 0.4);
                    Highlight(window, vm, index);
                    clip.Add(Capture(window), sets.Length == 1 ? 2600 : 1100);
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

    private static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException) { }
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
    /// clips, e.g. <c>FILEE_WHATSNEW_ONLY=sign,raw</c>; <paramref name="onRequestOnly"/> clips (made elsewhere) are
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
