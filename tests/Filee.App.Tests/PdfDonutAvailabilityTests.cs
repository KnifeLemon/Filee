// Smarter PDF donut (#2712): page-only presets follow the pages actually selected, while every other PDF tool stays.

using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Security;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class PdfDonutAvailabilityTests
{
    private static string Pdf(string folder, string name, int pages, bool password = false)
    {
        var path = Path.Combine(folder, name);
        using var document = new PdfDocument();
        if (password)
        {
            document.SecuritySettings.UserPassword = "secret";
            document.SecuritySettings.OwnerPassword = "owner";
        }
        for (var i = 0; i < pages; i++)
            document.AddPage();
        document.Save(path);
        return path;
    }

    private sealed class Fixture : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("filee-pdf-donut-").FullName;
        public UserDataStore Store { get; }
        public ILocalizer Loc { get; }
        public PresetAvailability Availability { get; }
        public RadialViewModel Vm { get; }
        private readonly List<string> _back;
        private readonly List<Preset> _presets;

        public Fixture()
        {
            TestServices.EnsureInitialized("en");
            Store = AppHost.Get<UserDataStore>();
            Loc = AppHost.Get<ILocalizer>();
            Availability = AppHost.Get<PresetAvailability>();
            _back = [.. Store.Profiles.Single(p => p.Id == "pdf").BackPresetIds!];
            _presets = [.. Store.Presets];
            Vm = new RadialViewModel(Store, Loc, Availability);
        }

        public void LoadBack(params string[] files)
        {
            Vm.Load(files, clickMode: true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Vm.ToggleFace(), "the PDF back face should be usable");
        }

        public DonutItem Slice(string id) => Vm.Items.Single(item => item.Id == id);

        public DonutItem Child(string group, string id) =>
            Vm.Items.Single(item => item.Id == group).Children!.Single(child => child.Id == id);

        public Preset Preset(string id) => Store.FindPreset(id)!;

        public void Dispose()
        {
            Store.Profiles.Single(p => p.Id == "pdf").BackPresetIds = _back;
            Store.Presets.Clear();
            Store.Presets.AddRange(_presets);
            try { Directory.Delete(Folder, recursive: true); }
            catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void Single_page_pdf_disables_split_and_page_organiser_but_keeps_merge_and_edit()
    {
        using var f = new Fixture();
        var single = Pdf(f.Folder, "one.pdf", 1);

        f.LoadBack(single);

        var reason = f.Loc["error.pdf_needs_pages"];
        Assert.True(f.Slice("merge-pdf").IsEnabled);
        Assert.True(f.Slice("pdf-edit").IsEnabled);
        Assert.Equal(reason, f.Slice("pdf-split").DisabledReason);
        Assert.False(f.Slice("pdf-split").IsEnabled);
        Assert.True(f.Child("pdf-edit", "tool-pdf-crop").IsEnabled);
        Assert.True(f.Child("pdf-edit", "pdf-rotate-left").IsEnabled);
        Assert.True(f.Child("pdf-edit", "pdf-rotate-right").IsEnabled);
        Assert.True(f.Child("pdf-edit", "tool-pdf-add").IsEnabled);
        Assert.Equal(reason, f.Child("pdf-edit", "pdf-split").DisabledReason);
        Assert.False(f.Child("pdf-edit", "pdf-split").IsEnabled);
        Assert.Equal(reason, f.Child("pdf-edit", "tool-pdf-pages").DisabledReason);
        Assert.False(f.Child("pdf-edit", "tool-pdf-pages").IsEnabled);
        // The preview's format-only check stays permissive, so the settings palette and the front face don't change.
        Assert.Null(f.Availability.Check(f.Preset("pdf-split"), [FormatRegistry.Get("pdf")]));
        Assert.Null(f.Availability.Check(f.Preset("tool-pdf-pages"), [FormatRegistry.Get("pdf")]));
    }

    [AvaloniaFact]
    public void Multi_page_pdf_keeps_split_and_page_organiser_usable()
    {
        using var f = new Fixture();
        var multi = Pdf(f.Folder, "two.pdf", 3);

        f.LoadBack(multi);

        Assert.True(f.Slice("pdf-split").IsEnabled);
        Assert.True(f.Child("pdf-edit", "pdf-split").IsEnabled);
        Assert.True(f.Child("pdf-edit", "tool-pdf-pages").IsEnabled);
        Assert.True(f.Slice("merge-pdf").IsEnabled);
    }

    [AvaloniaFact]
    public void Two_single_page_pdfs_keep_pages_organiser_and_merge_but_disable_split()
    {
        using var f = new Fixture();
        var first = Pdf(f.Folder, "a.pdf", 1);
        var second = Pdf(f.Folder, "b.pdf", 1);

        f.LoadBack(first, second);

        var reason = f.Loc["error.pdf_needs_pages"];
        Assert.Equal(reason, f.Slice("pdf-split").DisabledReason);
        Assert.Equal(reason, f.Child("pdf-edit", "pdf-split").DisabledReason);
        // Two pages from two files can be rearranged or combined in the page organiser.
        Assert.True(f.Child("pdf-edit", "tool-pdf-pages").IsEnabled);
        Assert.True(f.Slice("merge-pdf").IsEnabled);
    }

    [AvaloniaFact]
    public void Mixed_selection_follows_the_pdf_pages()
    {
        using var f = new Fixture();
        var single = Pdf(f.Folder, "one.pdf", 1);
        var picture = Path.Combine(f.Folder, "photo.png");
        File.WriteAllBytes(picture, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var reason = f.Loc["error.pdf_needs_pages"];
        IReadOnlyList<FileFormat> formats = [FormatRegistry.Get("pdf"), FormatRegistry.Get("png")];
        Assert.Equal(reason, f.Availability.Check(f.Preset("pdf-split"), formats, [single, picture]));
        Assert.Equal(reason, f.Availability.Check(f.Preset("tool-pdf-pages"), formats, [single, picture]));

        var multi = Pdf(f.Folder, "many.pdf", 4);
        Assert.Null(f.Availability.Check(f.Preset("pdf-split"), formats, [multi, picture]));
        Assert.NotEqual(reason, f.Availability.Check(f.Preset("tool-pdf-pages"), formats, [multi, picture]));
    }

    [AvaloniaFact]
    public void Unreadable_missing_and_password_pdfs_never_hide_a_slice_on_a_guess()
    {
        using var f = new Fixture();
        var broken = Path.Combine(f.Folder, "broken.pdf");
        File.WriteAllText(broken, "not a pdf at all");
        var missing = Path.Combine(f.Folder, "gone.pdf");
        var placeholder = Path.Combine(f.Folder, "web-placeholder.pdf");
        File.WriteAllText(placeholder, "<html>still downloading</html>");
        var locked = Pdf(f.Folder, "locked.pdf", 1, password: true);

        foreach (var path in new[] { broken, missing, placeholder, locked })
        {
            f.LoadBack(path);
            Assert.NotEqual(f.Loc["error.pdf_needs_pages"], f.Slice("pdf-split").DisabledReason);
            Assert.NotEqual(f.Loc["error.pdf_needs_pages"], f.Child("pdf-edit", "tool-pdf-pages").DisabledReason);
        }

        // An unreadable file beside a readable single-page PDF also keeps both slices.
        var single = Pdf(f.Folder, "one.pdf", 1);
        f.LoadBack(single, broken);
        Assert.NotEqual(f.Loc["error.pdf_needs_pages"], f.Slice("pdf-split").DisabledReason);
        Assert.NotEqual(f.Loc["error.pdf_needs_pages"], f.Child("pdf-edit", "tool-pdf-pages").DisabledReason);
    }

    [AvaloniaFact]
    public void Page_count_cache_follows_a_changed_pdf()
    {
        using var f = new Fixture();
        var pdf = Pdf(f.Folder, "changing.pdf", 1);
        var reason = f.Loc["error.pdf_needs_pages"];

        f.LoadBack(pdf);
        Assert.Equal(reason, f.Slice("pdf-split").DisabledReason);

        using (var document = new PdfDocument())
        {
            document.AddPage();
            document.AddPage();
            document.Save(pdf);
        }
        File.SetLastWriteTimeUtc(pdf, DateTime.UtcNow.AddSeconds(5));

        f.LoadBack(pdf);
        Assert.True(f.Slice("pdf-split").IsEnabled);
        Assert.True(f.Child("pdf-edit", "tool-pdf-pages").IsEnabled);
    }

    [AvaloniaFact]
    public void Custom_layout_is_not_rewritten_by_the_page_check()
    {
        using var f = new Fixture();
        var single = Pdf(f.Folder, "one.pdf", 1);
        var custom = new List<string> { "merge-pdf", "pdf-split", "tool-pdf-pages", "compress-pdf" };
        f.Store.Profiles.Single(p => p.Id == "pdf").BackPresetIds = custom;

        f.LoadBack(single);

        Assert.Equal(custom, f.Vm.Presets.Select(p => p.Id));
        Assert.Equal(custom, f.Store.Profiles.Single(p => p.Id == "pdf").BackPresetIds);
        Assert.True(f.Slice("merge-pdf").IsEnabled);
        Assert.False(f.Slice("pdf-split").IsEnabled);
        Assert.False(f.Slice("tool-pdf-pages").IsEnabled);
    }

    [AvaloniaFact]
    public void Pages_from_a_password_protected_pdf_are_counted_when_it_opens()
    {
        using var f = new Fixture();
        var locked = Pdf(f.Folder, "locked-many.pdf", 2, password: true);

        f.LoadBack(locked);

        // Either PDFsharp reads it (then the pages are visible) or it can't be counted (then nothing is hidden).
        Assert.NotEqual(f.Loc["error.pdf_needs_pages"], f.Slice("pdf-split").DisabledReason);
    }
}
