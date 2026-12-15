// "Sign PDF" window (#2290): where new signatures go, that they stay on the page, that the copy never replaces the
// original whatever the output rule says, and the window itself in English and Spanish.

using Avalonia.Headless.XUnit;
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
    public async Task Window_shows_the_page_the_signature_and_the_notice(string language)
    {
        TestServices.EnsureInitialized(language);
        var folder = Directory.CreateTempSubdirectory("filee-pdf-sign-window-").FullName;
        try
        {
            var source = MakePdf(folder, "Rental agreement.pdf", 3);
            var vm = new PdfSignViewModel(source, Tool(), AppHost.Get<ILocalizer>(), Store(folder));
            var window = new PdfSignWindow { DataContext = vm };
            window.Show();
            for (var i = 0; i < 200 && vm.PagePreview is null; i++)
            {
                RenderTests.Pump();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            var placed = vm.Place(Name("Ana López"));
            vm.Move(placed, placed.Bounds with { X = 0.56, Y = 0.76 });
            RenderTests.Pump();
            RenderTests.Save(window, $"pdf-sign-{language}.png");

            Assert.NotNull(vm.PagePreview);
            Assert.True(window.Notice.IsVisible);
            Assert.True(window.PageView.Bounds.Width > 300);
            Assert.Same(placed, window.PageView.Selected);
            Assert.True(window.SaveButton.IsEnabled);
            window.Close();
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
