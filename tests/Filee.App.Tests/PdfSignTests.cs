// "Sign PDF" window (#2290): where new signatures go, that they stay on the page, that the copy never replaces the
// original whatever the output rule says, and the window itself in English and Spanish.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Filee.App.Controls.Signing;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Pdf.Signing;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Filee.App.Tests;

public class PdfSignTests
{
    private static string MakePdf(string folder, string name, int pages = 2)
    {
        var path = Path.Combine(folder, name);
        using var document = new PdfDocument();
        for (var index = 0; index < pages; index++)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(595);
            page.Height = XUnit.FromPoint(842);
            using var graphics = XGraphics.FromPdfPage(page);
            var ink = new XSolidBrush(XColor.FromArgb(90, 96, 110));
            graphics.DrawRectangle(ink, 60, 70, 300, 22);
            for (var line = 0; line < 14; line++)
                graphics.DrawRectangle(ink, 60, 130 + line * 30, line % 4 == 3 ? 260 : 470, 9);
            graphics.DrawRectangle(ink, 330, 690, 200, 1.5);
        }
        document.Save(path);
        return path;
    }

    private static VectorSignature Name(string text = "Ana López") =>
        TypedSignature.Create(text, SKTypeface.Default, InkColor.Blue)!;

    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.PdfSignId);

    private static UserDataStore Store(string folder)
    {
        var store = new UserDataStore(Path.Combine(folder, "data"));
        store.Load();
        return store;
    }

    [Fact]
    public void A_new_signature_is_centred_and_keeps_its_shape()
    {
        var art = new VectorSignature("M0 0L1 1Z", "#000000", 400, 100);
        var bounds = PdfSignViewModel.NewBounds(art, 595.0 / 842);

        Assert.Equal(PdfSignViewModel.NewWidth, bounds.Width, 6);
        // 4:1 on the page: the height in page heights is the width in page widths / 4 × the page's width / height.
        Assert.Equal(bounds.Width / 4 * 595 / 842, bounds.Height, 6);
        Assert.Equal(0.5, bounds.Center.X, 6);
        Assert.Equal(0.5, bounds.Center.Y, 6);

        // A tall signature is limited by its height instead.
        var tall = PdfSignViewModel.NewBounds(new VectorSignature("M0 0L1 1Z", "#000000", 100, 200), 595.0 / 842);
        Assert.Equal(PdfSignViewModel.NewMaxHeight, tall.Height, 6);
        Assert.Equal(tall.Height / 2 * 842 / 595, tall.Width, 6);
    }

    [Fact]
    public void A_signature_cannot_leave_its_page_or_vanish()
    {
        Assert.Equal(new RectD(0.8, 0, 0.2, 0.1), PdfSignViewModel.Fit(new RectD(0.95, -0.3, 0.2, 0.1)));
        Assert.Equal(new RectD(0, 0, 1, 1), PdfSignViewModel.Fit(new RectD(-1, -1, 3, 3)));
        var tiny = PdfSignViewModel.Fit(new RectD(0.5, 0.5, 0, -1));
        Assert.Equal(PdfSignViewModel.MinSize, tiny.Width);
        Assert.Equal(PdfSignViewModel.MinSize, tiny.Height);
    }

    [Fact]
    public void The_copy_never_replaces_the_original_whatever_the_output_rule_says()
    {
        var folder = Directory.CreateTempSubdirectory("filee-pdf-sign-out-").FullName;
        try
        {
            var source = Path.Combine(folder, "contract.pdf");
            File.WriteAllText(source, "%PDF-1.4");
            var preset = Tool();
            preset.Output.Location = OutputLocation.SameFolder;
            preset.Output.FileNamePattern = "{name}";
            preset.Output.Conflict = ConflictPolicy.Overwrite;
            preset.Output.ReplaceOriginal = true;
            preset.Output.TrashOriginalAfterConvert = true;
            preset.Output.MoveInsteadOfCopy = true;

            var output = PdfSignViewModel.ResolveOutput(preset, source, "Sign PDF", File.Exists);

            Assert.NotNull(output);
            Assert.NotEqual(Path.GetFullPath(source), Path.GetFullPath(output), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(folder, Path.GetDirectoryName(output));
            Assert.Equal(".pdf", Path.GetExtension(output));
            // The preset itself is left as it was.
            Assert.True(preset.Output.ReplaceOriginal);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void The_built_in_tool_names_its_copy_signed_and_is_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        Assert.Equal("{name}_signed", Tool().Output.FileNamePattern);
        Assert.DoesNotContain(presets, p => p.SubPresetIds.Contains(BuiltInData.PdfSignId));
        Assert.DoesNotContain(BuiltInData.CreateProfiles(), profile => profile.PresetIds.Contains(BuiltInData.PdfSignId)
            || profile.BackPresetIds?.Contains(BuiltInData.PdfSignId) == true);
    }

    [AvaloniaFact]
    public async Task Saving_writes_a_signed_copy_and_leaves_the_original_alone()
    {
        TestServices.EnsureInitialized("en");
        var folder = Directory.CreateTempSubdirectory("filee-pdf-sign-").FullName;
        try
        {
            var source = MakePdf(folder, "contract.pdf");
            var before = await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken);
            var store = Store(folder);
            var preset = Tool();
            preset.Output.Location = OutputLocation.CustomFolder;
            preset.Output.CustomFolder = folder;
            using var vm = new PdfSignViewModel(source, preset, AppHost.Get<ILocalizer>(), store);

            await vm.LoadAsync();
            Assert.Equal(2, vm.PageCount);
            Assert.False(vm.CanSave);
            Assert.False(await vm.SaveAsync()); // nothing placed yet

            vm.NextPageCommand.Execute(null);
            var placed = vm.Place(Name());
            Assert.Same(placed, vm.Selected);
            Assert.Equal(1, placed.PageIndex);
            Assert.Single(vm.PagePlacements);
            vm.Move(placed, placed.Bounds with { X = 0.55, Y = 0.8 });
            vm.IsBlackInk = true;
            Assert.Equal(InkColor.Black.ToHex(), ((VectorSignature)placed.Art).Ink);
            vm.PreviousPageCommand.Execute(null);
            Assert.Empty(vm.PagePlacements);
            Assert.True(vm.CanSave);

            Assert.True(await vm.SaveAsync());

            var output = Path.Combine(folder, "contract_signed.pdf");
            Assert.True(File.Exists(output));
            Assert.Equal(before, await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
            using (var signed = PdfReader.Open(output, PdfDocumentOpenMode.Import))
                Assert.Equal(2, signed.PageCount);
            var entry = Assert.Single(store.History, h => h.Outputs.Contains(output));
            Assert.Equal([source], entry.Sources);
            Assert.Equal(BuiltInData.PdfSignId, entry.PresetId);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("es")]
    public async Task Window_draws_types_and_reads_a_photo_and_places_the_signature(string language)
    {
        TestServices.EnsureInitialized(language);
        var folder = Directory.CreateTempSubdirectory("filee-pdf-sign-window-").FullName;
        try
        {
            var source = MakePdf(folder, "Rental agreement.pdf", 3);
            var preset = Tool();
            preset.Output.Location = OutputLocation.CustomFolder;
            preset.Output.CustomFolder = folder;
            var vm = new PdfSignViewModel(source, preset, AppHost.Get<ILocalizer>(), Store(folder));
            var window = new PdfSignWindow { DataContext = vm };
            window.Show();
            for (var i = 0; i < 200 && vm.PagePreview is null; i++)
            {
                RenderTests.Pump();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            Assert.NotNull(vm.PagePreview);
            Assert.True(window.Notice.IsVisible);
            Assert.False(window.PlaceButton.IsEnabled);

            // Draw: a signature signed on the pad with the mouse, then placed above the line at the bottom.
            Sign(window);
            Assert.True(window.PlaceButton.IsEnabled);
            window.PlaceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var placed = Assert.Single(vm.Placements);
            Assert.IsType<VectorSignature>(placed.Art);
            vm.Move(placed, placed.Bounds with { X = 0.56, Y = 0.76 });
            RenderTests.Pump();
            RenderTests.Save(window, $"pdf-sign-{language}.png");
            Assert.True(window.PageView.Bounds.Width > 300);
            Assert.Same(placed, window.PageView.Selected);
            Assert.True(window.SaveButton.IsEnabled);
            if (language == "en")
            {
                Assert.True(await vm.SaveAsync());
                SaveCloseUp(Path.Combine(folder, "Rental agreement_signed.pdf"), placed.Bounds, "pdf-sign-result.png");
            }

            // Type: the name in an installed handwriting font, as curves.
            window.TypeMode.IsChecked = true;
            window.NameBox.Text = "Ana López";
            RenderTests.Pump();
            Assert.IsType<VectorSignature>(window.TypedPreview.Art);
            Assert.True(window.PlaceButton.IsEnabled);
            RenderTests.Save(window, $"pdf-sign-type-{language}.png");

            // Photo: only the ink of a signature photographed on paper is kept.
            window.PhotoMode.IsChecked = true;
            await window.LoadPhotoAsync(PhotoOfSignature());
            for (var i = 0; i < 200 && window.PhotoPreview.Art is null; i++)
            {
                RenderTests.Pump();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            Assert.IsType<RasterSignature>(window.PhotoPreview.Art);
            RenderTests.Pump();
            RenderTests.Save(window, $"pdf-sign-photo-{language}.png");
            window.Close();
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stroke_undone_or_cleared_while_it_is_drawn_is_gone(bool clear)
    {
        TestServices.EnsureInitialized("en");
        var pad = new SignatureInkPad { Width = 300, Height = 200 };
        var window = new Window { Content = pad, Width = 300, Height = 200 };
        window.Show();
        RenderTests.Pump();
        window.MouseDown(new Point(50, 50), MouseButton.Left);
        window.MouseMove(new Point(90, 70));
        Assert.False(pad.IsBlank);

        if (clear)
            pad.Clear();
        else
            pad.UndoStroke();
        window.MouseMove(new Point(120, 90));
        window.MouseUp(new Point(120, 90), MouseButton.Left);

        Assert.True(pad.IsBlank);
        Assert.Null(pad.ToSignature());
        window.Close();
    }

    /// <summary>
    /// Arabic and Persian mirror the window. The page and the signature must not be: a signature drawn on a mirrored
    /// pad looks right on it, and is saved mirrored in the PDF.
    /// </summary>
    [AvaloniaFact]
    public void A_right_to_left_ui_does_not_mirror_the_page_or_the_signature()
    {
        TestServices.EnsureInitialized();
        var folder = Directory.CreateTempSubdirectory("filee-pdf-sign-rtl-").FullName;
        try
        {
            var window = new PdfSignWindow
            {
                DataContext = new PdfSignViewModel(MakePdf(folder, "a.pdf", 1), Tool(), AppHost.Get<ILocalizer>(), Store(folder)),
                FlowDirection = Avalonia.Media.FlowDirection.RightToLeft,
            };
            window.Show();
            RenderTests.Pump();

            foreach (var control in new Control[] { window.PageView, window.Pad, window.TypedPreview, window.Cropper, window.PhotoPreview })
                Assert.True(control.FlowDirection == Avalonia.Media.FlowDirection.LeftToRight, control.Name);
            window.Close();
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Zoom_stays_within_its_limits_and_a_settled_zoom_renders_the_page_sharper()
    {
        TestServices.EnsureInitialized("en");
        var folder = Directory.CreateTempSubdirectory("filee-pdf-sign-zoom-vm-").FullName;
        try
        {
            using var vm = new PdfSignViewModel(MakePdf(folder, "form.pdf"), Tool(), AppHost.Get<ILocalizer>(), Store(folder));
            await vm.LoadAsync();
            Assert.Equal(PdfSignViewModel.MinZoom, vm.Zoom);
            Assert.Equal("100%", vm.ZoomText);
            Assert.False(vm.ZoomOutCommand.CanExecute(null));
            Assert.False(vm.ZoomFitCommand.CanExecute(null));

            for (var i = 0; i < 20; i++)
                vm.ZoomInCommand.Execute(null);
            Assert.Equal(PdfSignViewModel.MaxZoom, vm.Zoom);
            Assert.Equal("400%", vm.ZoomText);
            Assert.False(vm.ZoomInCommand.CanExecute(null));
            vm.ZoomTo(double.NaN);
            Assert.Equal(PdfSignViewModel.MinZoom, vm.Zoom);
            vm.ZoomTo(2);
            vm.ZoomFitCommand.Execute(null);
            Assert.Equal(PdfSignViewModel.MinZoom, vm.Zoom);

            // Shown larger, the page is rendered larger, up to the limit and no further.
            var fitted = vm.PagePreview!.PixelSize.Height;
            await vm.RenderForAsync(20_000);
            Assert.Equal(PdfSignViewModel.MaxPreviewSize, vm.RenderedSize);
            Assert.InRange(vm.PagePreview!.PixelSize.Height, 4000, PdfSignViewModel.MaxPreviewSize);
            Assert.False(vm.IsPageLoading);
            // A little larger is not worth rendering again; back to fitting the window lets go of the large picture.
            await vm.RenderForAsync(4000);
            Assert.Equal(PdfSignViewModel.MaxPreviewSize, vm.RenderedSize);
            await vm.RenderForAsync(900);
            Assert.Equal(PdfSignViewModel.PreviewSize, vm.RenderedSize);
            Assert.Equal(fitted, vm.PagePreview!.PixelSize.Height);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Zooming_keeps_the_page_under_the_pointer_and_moves_nothing_placed()
    {
        TestServices.EnsureInitialized("en");
        var folder = Directory.CreateTempSubdirectory("filee-pdf-sign-zoom-").FullName;
        try
        {
            var source = MakePdf(folder, "Rental agreement.pdf");
            var preset = Tool();
            preset.Output.Location = OutputLocation.CustomFolder;
            preset.Output.CustomFolder = folder;
            var vm = new PdfSignViewModel(source, preset, AppHost.Get<ILocalizer>(), Store(folder));
            var window = new PdfSignWindow { DataContext = vm, Height = 900 };
            window.Show();
            for (var i = 0; i < 200 && vm.PagePreview is null; i++)
            {
                RenderTests.Pump();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            var page = window.PageView;
            var placed = vm.Place(Name());
            vm.Move(placed, placed.Bounds with { X = 0.56, Y = 0.76 });
            RenderTests.Pump();
            var bounds = placed.Bounds;
            var widthOnScreen = page.AreaOf(bounds).Width;
            Point Middle() => page.TranslatePoint(page.AreaOf(placed.Bounds).Center, window)!.Value;

            // Ctrl + wheel over the signature zooms towards it: it stays under the pointer, three notches larger.
            var at = Middle(); // within 2 px: the scroll offset snaps to whole pixels
            window.MouseWheel(at, new Vector(0, 3), RawInputModifiers.Control);
            RenderTests.Pump();
            Assert.Equal(Math.Pow(1.2, 3), vm.Zoom, 6);
            Assert.True(Distance(at, Middle()) < 2, $"{at} -> {Middle()}");
            Assert.Equal(bounds, placed.Bounds);
            // As large as the zoom on screen (a little more, as the margin around the page doesn't grow).
            Assert.InRange(page.AreaOf(placed.Bounds).Width / widthOnScreen, vm.Zoom, vm.Zoom * 1.1);
            RenderTests.Save(window, "pdf-sign-zoom.png");

            // The plain wheel scrolls the larger page instead of zooming.
            var offset = window.PageScroller.Offset;
            window.MouseWheel(at, new Vector(0, -1));
            RenderTests.Pump();
            Assert.Equal(Math.Pow(1.2, 3), vm.Zoom, 6);
            Assert.True(window.PageScroller.Offset.Y > offset.Y);

            // Dragging the signature moves it by as much of the page as the pointer travels at this size.
            var from = Middle();
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Point(40, 0));
            window.MouseUp(from + new Point(40, 0), MouseButton.Left);
            RenderTests.Pump();
            Assert.Equal(bounds.X + 40 / page.PageArea.Width, placed.Bounds.X, 4);
            Assert.Equal(bounds.Y, placed.Bounds.Y, 6);

            // Dragging an empty part of the page scrolls it, and selects nothing.
            var empty = window.PageScroller.TranslatePoint(new Point(30, 30), window)!.Value;
            offset = window.PageScroller.Offset;
            window.MouseDown(empty, MouseButton.Left);
            window.MouseMove(empty - new Point(25, 0));
            window.MouseUp(empty - new Point(25, 0), MouseButton.Left);
            RenderTests.Pump();
            Assert.Equal(offset.X + 25, window.PageScroller.Offset.X, 1);
            Assert.Null(vm.Selected);

            // Ctrl + 0 fits the page again, Ctrl + plus is one step.
            window.KeyPress(Key.D0, RawInputModifiers.Control, PhysicalKey.None, null);
            Assert.Equal(PdfSignViewModel.MinZoom, vm.Zoom);
            window.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.None, null);
            Assert.Equal(PdfSignViewModel.ZoomStep, vm.Zoom, 6);
            window.ZoomInButton.Command!.Execute(null);
            Assert.Equal(PdfSignViewModel.ZoomStep * PdfSignViewModel.ZoomStep, vm.Zoom, 6);

            // Once it settles the page is rendered for its size on screen (at 156 % the usual picture is still sharp
            // enough), and saving puts the signature where it is.
            window.RenderSharper();
            RenderTests.Pump();
            Assert.Equal(PdfSignViewModel.PreviewSize, vm.RenderedSize);
            window.ZoomAt(PdfSignViewModel.MaxZoom, null);
            window.RenderSharper();
            for (var i = 0; i < 200 && vm.RenderedSize == PdfSignViewModel.PreviewSize; i++)
            {
                RenderTests.Pump();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            Assert.True(vm.RenderedSize > PdfSignViewModel.PreviewSize, $"{window.PageView.PageArea} at {vm.Zoom}");
            var moved = placed.Bounds;
            Assert.True(await vm.SaveAsync());
            Assert.Equal(moved, placed.Bounds);
            Assert.True(File.Exists(Path.Combine(folder, "Rental agreement_signed.pdf")));
            window.Close();
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // The signed page rendered large around the signature, as a PDF viewer shows it zoomed in.
    private static void SaveCloseUp(string pdf, RectD bounds, string name)
    {
        var page = Filee.Engines.Pdf.PdfPageTools.Preview(pdf, 0, 5000);
        using var full = SKBitmap.Decode(page.Png);
        var area = SKRectI.Create(
            (int)(full.Width * Math.Max(0, bounds.X - 0.25)), (int)(full.Height * Math.Max(0, bounds.Y - 0.05)),
            (int)(full.Width * Math.Min(bounds.Width + 0.27, 1 - Math.Max(0, bounds.X - 0.25))),
            (int)(full.Height * Math.Min(bounds.Height + 0.1, 1 - Math.Max(0, bounds.Y - 0.05))));
        using var part = new SKBitmap();
        Assert.True(full.ExtractSubset(part, area));
        using var image = SKImage.FromBitmap(part);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(TestServices.ScreenshotPath(name), data.ToArray());
    }

    // Signs the pad with three mouse strokes: loops, a long tail and a dot-like flick.
    private static void Sign(PdfSignWindow window)
    {
        var pad = window.Pad;
        Point At(double x, double y) =>
            pad.TranslatePoint(new Point(pad.Bounds.Width * x, pad.Bounds.Height * y), window)!.Value;
        void Stroke(IEnumerable<(double X, double Y)> points)
        {
            var list = points.ToList();
            window.MouseMove(At(list[0].X, list[0].Y));
            window.MouseDown(At(list[0].X, list[0].Y), MouseButton.Left);
            foreach (var (x, y) in list.Skip(1))
                window.MouseMove(At(x, y));
            window.MouseUp(At(list[^1].X, list[^1].Y), MouseButton.Left);
            RenderTests.Pump();
        }
        Stroke(Enumerable.Range(0, 120).Select(i =>
        {
            var t = i / 119.0;
            return (0.12 + 0.55 * t + 0.05 * Math.Sin(t * Math.PI * 8), 0.55 - 0.18 * Math.Sin(t * Math.PI * 4) * (1 - t * 0.6));
        }));
        Stroke(Enumerable.Range(0, 40).Select(i =>
        {
            var t = i / 39.0;
            return (0.6 + 0.3 * t, 0.62 - 0.12 * t * t);
        }));
        Stroke(Enumerable.Range(0, 12).Select(i => (0.3 + 0.01 * i, 0.3 - 0.004 * i)));
    }

    // A photo of a signature in blue ballpoint on slightly grey, unevenly lit paper.
    private static byte[] PhotoOfSignature()
    {
        using var surface = SKSurface.Create(new SKImageInfo(1200, 700));
        var canvas = surface.Canvas;
        using (var paper = new SKPaint())
        {
            paper.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(1200, 700),
                [new SKColor(236, 233, 226), new SKColor(214, 210, 202)], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, 1200, 700, paper);
        }
        using var pen = new SKPaint
        {
            Color = new SKColor(28, 40, 110),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 7,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
        };
        using var path = new SKPath();
        path.MoveTo(220, 420);
        for (var i = 1; i <= 160; i++)
        {
            var t = i / 160.0;
            path.LineTo((float)(220 + 640 * t + 60 * Math.Sin(t * Math.PI * 9)), (float)(420 - 150 * Math.Sin(t * Math.PI * 5) * (1 - t * 0.5)));
        }
        path.MoveTo(780, 440);
        path.CubicTo(860, 470, 960, 400, 1010, 330);
        canvas.DrawPath(path, pen);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }
}
