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
using Filee.Core.Redaction;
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
            Write(folder, "sign.webp", SignPdf);
            Write(folder, "raw.webp", DevelopRaw);
            Write(folder, "clean.webp", CleanPicture);
            Write(folder, "slides.webp", EditableSlides);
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
    /// Sign PDF (#2290): a rental agreement, a signature drawn on the pad with the pointer, placed on the page, dragged
    /// to the line at the bottom, and Save.
    /// </summary>
    private static Clip SignPdf()
    {
        var clip = new Clip { Quality = 76 };
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-sign-").FullName;
        PdfSignWindow? window = null;
        try
        {
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.PdfSignId);
            preset.Output.Location = OutputLocation.CustomFolder;
            preset.Output.CustomFolder = folder;
            var store = new UserDataStore(Path.Combine(folder, "data"));
            store.Load();
            var vm = new PdfSignViewModel(Agreement(folder), preset, AppHost.Get<ILocalizer>(), store);
            window = new PdfSignWindow { DataContext = vm, Width = 1120, Height = 630 };
            window.Show();
            WaitFor(() => vm.PagePreview is not null);
            Pump();
            var scene = new Scene(window, clip) { FrameLength = 1 / 12.0 };
            var pad = window.Pad;
            Avalonia.Point OnPad(double x, double y) =>
                pad.TranslatePoint(new Avalonia.Point(pad.Bounds.Width * x, pad.Bounds.Height * y), window)!.Value;
            void Stroke(int frames, Func<double, (double X, double Y)> path)
            {
                var (x, y) = path(0);
                scene.MoveTo(OnPad(x, y), 0.25);
                scene.Press();
                // More points than frames, so the line is as smooth as a hand's.
                for (var f = 1; f <= frames; f++)
                {
                    for (var i = 1; i <= 6; i++)
                    {
                        (x, y) = path((f - 1 + i / 6.0) / frames);
                        window.MouseMove(OnPad(x, y), RawInputModifiers.LeftMouseButton);
                    }
                    scene.Place(OnPad(x, y));
                    scene.Tick();
                }
                scene.Release();
                scene.Tick();
            }

            scene.Place(Middle(window, pad) + new Avalonia.Vector(-160, 90));
            scene.Hold(1.0);
            Stroke(16, t => (0.12 + 0.55 * t + 0.05 * Math.Sin(t * Math.PI * 8), 0.55 - 0.18 * Math.Sin(t * Math.PI * 4) * (1 - t * 0.6)));
            Stroke(5, t => (0.6 + 0.3 * t, 0.62 - 0.12 * t * t));
            scene.Hold(0.3);
            Click(scene, window, window.PlaceButton, new Avalonia.Point(0.5, 0.5));
            var placed = Assert.Single(vm.Placements);
            scene.Hold(0.3);

            // The signature dragged onto the line.
            var start = placed.Bounds;
            var line = start with { X = 0.57, Y = 0.765 };
            var page = window.PageView;
            Avalonia.Point OnPage(Filee.Engines.Pdf.Signing.RectD at) =>
                page.TranslatePoint(page.PageArea.Position + new Avalonia.Vector((at.X + at.Width / 2) * page.PageArea.Width,
                    (at.Y + at.Height / 2) * page.PageArea.Height), window)!.Value;
            scene.MoveTo(OnPage(start), 0.6);
            scene.Press();
            scene.Tick();
            scene.MoveTo(OnPage(line), 1.0);
            scene.Release();
            Assert.InRange(placed.Bounds.Y, 0.7, 0.82);
            scene.Hold(0.9);
            // Shown with reduced motion: the signature on its line.
            clip.MarkPoster();
            // Not a real click: saving closes the window.
            scene.MoveTo(Middle(window, window.SaveButton) + new Avalonia.Vector(2, 3), 0.5);
            scene.Hold(0.15);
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

    /// <summary>A one-page agreement with a line to sign on at the bottom right.</summary>
    private static string Agreement(string folder)
    {
        var path = Path.Combine(folder, "Rental agreement.pdf");
        using var document = new PdfSharp.Pdf.PdfDocument();
        var page = document.AddPage();
        page.Width = PdfSharp.Drawing.XUnit.FromPoint(595);
        page.Height = PdfSharp.Drawing.XUnit.FromPoint(842);
        using (var graphics = PdfSharp.Drawing.XGraphics.FromPdfPage(page))
        {
            var dark = new PdfSharp.Drawing.XSolidBrush(PdfSharp.Drawing.XColor.FromArgb(52, 50, 60));
            var grey = new PdfSharp.Drawing.XSolidBrush(PdfSharp.Drawing.XColor.FromArgb(196, 194, 204));
            graphics.DrawRectangle(dark, 60, 70, 300, 24);
            graphics.DrawRectangle(grey, 60, 106, 180, 10);
            for (var line = 0; line < 15; line++)
                graphics.DrawRectangle(grey, 60, 160 + line * 30, line % 5 == 4 ? 260 : 475, 10);
            graphics.DrawRectangle(dark, 330, 720, 205, 1.5);
            graphics.DrawRectangle(grey, 330, 732, 90, 8);
        }
        document.Save(path);
        return path;
    }

    /// <summary>
    /// Develop RAW (#1551): an underexposed camera RAW (a painted lake, as linear camera values), split into before and
    /// after; Exposure, Contrast and Temperature go up, the split moves over, and Save.
    /// </summary>
    private static Clip DevelopRaw()
    {
        var clip = new Clip { Quality = 70 };
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-raw-").FullName;
        RawDevelopWindow? window = null;
        try
        {
            var raw = Path.Combine(folder, "DSC_0412.dng");
            File.WriteAllBytes(raw, LakeDng(900, 600));
            var preset = new Preset { Id = "whatsnew-raw", Name = "RAW to JPG", TargetFormat = "jpg", Image = new ImageOptions { AdjustEachRaw = true } };
            var saved = new List<string>();
            var vm = new RawDevelopViewModel([raw], preset, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), (path, _) => saved.Add(path));
            window = new RawDevelopWindow { DataContext = vm, Width = 1120, Height = 630 };
            window.Show();
            WaitFor(() => !vm.IsReading && vm.AfterImage is not null);
            Pump();
            var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Extent.Height > s.Viewport.Height + 100);
            Slider SliderOf(string key) => window.GetVisualDescendants().OfType<Slider>().Single(s => s.DataContext == vm.Slider(key));
            // The sliders that matter in view from the first frame.
            scroller.Offset = new Avalonia.Vector(0, SliderOf("raw.temperature").TranslatePoint(default, (Avalonia.Visual)scroller.Content!)!.Value.Y - 60);
            Pump();
            var scene = new Scene(window, clip) { FrameLength = 1 / 10.0 };

            // The thumb under the pointer, its value set as it goes; each picture waits for the preview it belongs to.
            void Drag(string key, double to, int frames)
            {
                var model = vm.Slider(key);
                var slider = SliderOf(key);
                Avalonia.Point Thumb() => Middle(window, slider.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Thumb>().First());
                scene.MoveTo(Thumb() + new Avalonia.Vector(2, 3), 0.5);
                scene.Grab(true);
                var start = model.Value;
                for (var f = 1; f <= frames; f++)
                {
                    model.Value = start + (to - start) * Scene.EaseInOut(f / (double)frames);
                    WaitFor(() => !vm.IsReading);
                    scene.Tick(() => Thumb() + new Avalonia.Vector(2, 3));
                }
                scene.Grab(false);
                scene.Hold(0.3);
            }

            scene.Place(Middle(window, SliderOf("raw.exposure")) + new Avalonia.Vector(-190, 40));
            scene.Hold(1.0);
            Drag("raw.exposure", 0.9, 8);
            Drag("raw.contrast", 18, 6);
            Drag("raw.temperature", 14, 6);
            var handle = Named<Border>(window, "SplitHandle");
            scene.MoveTo(Middle(window, handle), 0.6);
            scene.Press();
            scene.Tick();
            scene.MoveTo(Middle(window, handle) + new Avalonia.Vector(-190, 0), 0.9);
            scene.Hold(0.2);
            // Shown with reduced motion: the picture before and after.
            clip.MarkPoster();
            scene.MoveTo(scene.Pointer + new Avalonia.Vector(150, 0), 0.9);
            scene.Release();
            scene.Hold(0.6);
            var save = window.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.SaveCommand);
            scene.MoveTo(Middle(window, save) + new Avalonia.Vector(2, 3), 0.7);
            scene.Hold(0.15);
            Press(scene);
            clip.Hold(1300);
        }
        finally
        {
            window?.Close();
            DeleteFolder(folder);
        }
        return clip;
    }

    /// <summary>
    /// A lake at dusk as a linear DNG, too dark but for the sun: the bright sun keeps LibRaw's automatic brightness from
    /// lifting the rest.
    /// </summary>
    private static byte[] LakeDng(int width, int height)
    {
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(width, height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
        var canvas = surface.Canvas;
        var horizon = height * 0.58f;
        using (var paint = new SkiaSharp.SKPaint { IsAntialias = true })
        {
            paint.Shader = SkiaSharp.SKShader.CreateLinearGradient(new(0, 0), new(0, horizon),
                [new(96, 128, 190), new(214, 176, 178), new(255, 212, 150)], [0, 0.7f, 1], SkiaSharp.SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, width, horizon, paint);
            paint.Shader = SkiaSharp.SKShader.CreateLinearGradient(new(0, horizon), new(0, height),
                [new(236, 190, 150), new(112, 128, 172), new(52, 66, 104)], [0, 0.45f, 1], SkiaSharp.SKShaderTileMode.Clamp);
            canvas.DrawRect(0, horizon, width, height - horizon, paint);
            paint.Shader = null;
            paint.Color = new(255, 240, 206);
            canvas.DrawCircle(width * 0.6f, horizon - height * 0.36f, height * 0.085f, paint);
            void Ridge(SkiaSharp.SKColor colour, float rise, float wave, float shift)
            {
                using var path = new SkiaSharp.SKPath();
                path.MoveTo(0, horizon);
                for (var x = 0; x <= width; x += 4)
                {
                    var t = x / (float)width;
                    var y = rise * (0.55f + 0.3f * MathF.Sin(t * wave + shift) + 0.15f * MathF.Sin(t * wave * 2.7f + shift * 2));
                    path.LineTo(x, horizon - height * Math.Max(0, y));
                }
                path.LineTo(width, horizon);
                path.Close();
                paint.Color = colour;
                canvas.DrawPath(path, paint);
                // Its reflection, flat and faint.
                canvas.Save();
                canvas.Scale(1, -0.45f, 0, horizon);
                paint.Color = colour.WithAlpha(90);
                canvas.DrawPath(path, paint);
                canvas.Restore();
            }
            Ridge(new(140, 138, 172), 0.34f, 7, 0.6f);
            Ridge(new(88, 96, 130), 0.23f, 9, 2.4f);
            Ridge(new(46, 62, 74), 0.1f, 21, 1.1f);
            paint.Color = new(255, 236, 200, 120);
            for (var i = 0; i < 9; i++)
                canvas.DrawRoundRect(width * 0.6f - 46 + i * 4, horizon + 12 + i * 15, 92 - i * 8, 3, 2, 2, paint);
            // A jetty in the foreground.
            paint.Color = new(58, 46, 44);
            using var jetty = new SkiaSharp.SKPath();
            jetty.MoveTo(width * 0.08f, height);
            jetty.LineTo(width * 0.25f, horizon + height * 0.14f);
            jetty.LineTo(width * 0.30f, horizon + height * 0.14f);
            jetty.LineTo(width * 0.36f, height);
            jetty.Close();
            canvas.DrawPath(jetty, paint);
        }
        using var picture = surface.Snapshot();
        using var pixels = picture.PeekPixels();
        var dng = Filee.Engines.Tests.GraphicsBuilders.LinearDng(width, height, 1);
        // The picture's 16-bit linear samples are the last thing in the file.
        var at = dng.Length - width * height * 6;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var colour = pixels.GetPixelColor(x, y);
                var sun = Math.Pow(x - width * 0.6, 2) + Math.Pow(y - (height * 0.58 - height * 0.36), 2) < Math.Pow(height * 0.085, 2);
                foreach (var channel in new[] { colour.Red, colour.Green, colour.Blue })
                {
                    var linear = Math.Pow(channel / 255.0, 2.2) * (sun ? 0.9 : 0.3);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dng.AsSpan(at), (ushort)(linear * 65535));
                    at += 2;
                }
            }
        return dng;
    }

    /// <summary>
    /// Clean (#2123): a screenshot of a support chat, the e-mail address, phone number and card number on it covered as
    /// soon as the picture is read; the phone number left in view after all, then covered again, and Save. The text's
    /// places are known, so no recognizer has to be installed.
    /// </summary>
    private static Clip CleanPicture()
    {
        var clip = new Clip { Quality = 76 };
        var folder = Directory.CreateTempSubdirectory("filee-whatsnew-clean-").FullName;
        HideWindow? window = null;
        try
        {
            var picture = Path.Combine(folder, "Support chat.png");
            var ocr = new ChatText(picture);
            var tool = BuiltInData.CleanPresets().Single();
            tool.Clean!.Mode = CleanMode.Auto;
            var saved = new List<string>();
            var clean = new CleanContext(ocr, Filee.Core.Shrink.SizePresets.BuiltIn,
                (_, areas, bytes) => CleanTool.ConversionOf(tool, "png", new Filee.Core.Conversion.RoutePlanner([]), areas, bytes));
            var vm = new HideWindowViewModel([picture], tool, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), _ => BuiltInData.SameAsSource,
                (path, _) => saved.Add(path), clean: clean);
            window = new HideWindow
            {
                DataContext = vm,
                Width = 1120,
                Height = 630,
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(Page)),
            };
            window.Show();
            WaitFor(() => vm.PreviewImage is not null && vm.IsFinding);
            Pump();
            var scene = new Scene(window, clip) { FrameLength = 1 / 12.0 };
            scene.Place(new Avalonia.Point(window.Bounds.Width * 0.6, window.Bounds.Height * 0.62));
            scene.Hold(1.1);
            ocr.Read.SetResult();
            WaitFor(() => !vm.IsFinding && !vm.IsBusy);
            Assert.Equal(3, vm.Findings.Count);
            scene.Hold(1.5);
            // Shown with reduced motion: everything found, covered.
            clip.MarkPoster();
            CheckBox Found(int index) => window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.DataContext == vm.Findings[index]);
            Click(scene, window, Found(1), new Avalonia.Point(10, 0.5));
            Assert.Equal(2, vm.Areas.Count);
            scene.Hold(0.9);
            Click(scene, window, Found(1), new Avalonia.Point(10, 0.5));
            Assert.Equal(3, vm.Areas.Count);
            scene.Hold(0.7);
            scene.MoveTo(Middle(window, Named<Button>(window, "PrimaryButton")) + new Avalonia.Vector(2, 3), 0.8);
            scene.Hold(0.15);
            Press(scene);
            clip.Hold(1400);
        }
        finally
        {
            window?.Close();
            DeleteFolder(folder);
        }
        return clip;
    }

    /// <summary>Paints the chat, and reads back the words it painted once <see cref="Read"/> is done.</summary>
    private sealed class ChatText : IOcrProvider
    {
        private const int Width = 1600, Height = 1000;
        private readonly List<TextLine> _lines = [];

        public ChatText(string path)
        {
            using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(Width, Height));
            var canvas = surface.Canvas;
            canvas.Clear(new SkiaSharp.SKColor(242, 244, 248));
            using var face = SkiaSharp.SKTypeface.FromFile(Path.Combine(RepositoryRoot, "src", "Filee.App", "Assets", "Fonts", "NotoSans-Regular.ttf"))
                             ?? SkiaSharp.SKTypeface.Default;
            using var font = new SkiaSharp.SKFont(face, 34);
            using var paint = new SkiaSharp.SKPaint { IsAntialias = true };
            void Bubble(float x, float y, float width, bool mine, params string[] lines)
            {
                paint.Color = mine ? new(215, 211, 250) : SkiaSharp.SKColors.White;
                canvas.DrawRoundRect(x, y, width, 40 + lines.Length * 52, 26, 26, paint);
                paint.Color = new(38, 36, 46);
                for (var i = 0; i < lines.Length; i++)
                {
                    var left = x + 32;
                    var baseline = y + 62 + i * 52;
                    var words = new List<TextWord>();
                    foreach (var word in lines[i].Split(' '))
                    {
                        var wide = font.MeasureText(word);
                        canvas.DrawText(word, left, baseline, font, paint);
                        words.Add(new TextWord(word, new Filee.Core.Redaction.TextBox(left, baseline - 32, wide, 42)));
                        left += wide + font.MeasureText(" ");
                    }
                    _lines.Add(new TextLine(words));
                }
            }
            Bubble(70, 60, 800, false, "Hi! Which address is your order under?");
            Bubble(330, 190, 700, true, "It's jane.miller@example.com", "or call +1 202-555-0147");
            Bubble(70, 390, 760, false, "Thanks, Jane. And the card you paid with?");
            Bubble(330, 520, 700, true, "4111 1111 1111 1111");
            Bubble(70, 650, 720, false, "Found it: your parcel arrives on Friday.");
            using var image = surface.Snapshot();
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        public TaskCompletionSource Read { get; } = new();
        public string Id => "whatsnew";
        public bool IsAvailable => true;

        public async Task<RecognizedPage> RecognizeAsync(string imagePath, CancellationToken ct)
        {
            await Read.Task.WaitAsync(ct);
            return new RecognizedPage(Width, Height, _lines);
        }
    }

    /// <summary>The donut for a PDF, PPTX picked: editable slides (#1150).</summary>
    private static Clip EditableSlides() => Donuts([([@"C:\Work\Quarterly report.pdf"], "pptx")]);

    /// <summary>The donut opening for one new format of this release after another, with every field on.</summary>
    private static Clip NewFormats() => Donuts(
    [
        // A donut with all its slots first, for reduced motion.
        ([@"C:\Work\Product ideas.xmind"], null),
        ([@"C:\Work\Network.drawio"], null),
        ([@"C:\Work\Invoice.xps"], null),
        ([@"C:\Maps\Hiking trails.gpkg"], null),
        ([@"C:\Office\Inventory.mdb"], null),
        ([@"C:\Sewing\Flower.pes"], null),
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
                // Only PDF to HWP waits for an optional engine here. A format that fills no slice of its donut until a
                // preset is added (MIDI, Outlook mailboxes) must not look as if it did.
                Assert.All(vm.Items, i => Assert.True(i.IsEnabled || i.Label == "HWP", $"{files[0]}: {i.Label} doesn't work"));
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
