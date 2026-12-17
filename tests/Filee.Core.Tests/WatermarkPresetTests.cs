// The logo watermark of a picture preset (#2093): its settings are saved in the preset and read leniently, it is
// drawn once on a route (by the first engine that applies picture options), a route that can't draw it refuses the
// file, "only if smaller" never copies the original back over it, the logo is a copy in Filee's own folder named by
// its content, and it never leaves in an export, a shared preset or the gallery.

using System.Text.Json;
using System.Text.Json.Nodes;
using Filee.Core.Conversion;
using Filee.Core.Gallery;
using Filee.Core.History;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class WatermarkPresetTests
{
    private static Preset Picture(WatermarkOptions? watermark = null) => new()
    {
        Id = "brand",
        Name = "Brand",
        TargetFormat = "jpg",
        Image = { Watermark = watermark ?? new WatermarkOptions { Logo = WatermarkLogos.NameFor("logo.png", [1, 2, 3]), LogoName = "logo.png" } },
    };

    private static string Json(Preset preset) => JsonSerializer.Serialize(new List<Preset> { preset }, FileeJsonContext.Default.ListPreset);

    private static Preset Read(string json) => JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!.Single();

    [Fact]
    public void A_new_watermark_has_the_issue_s_defaults()
    {
        var watermark = new WatermarkOptions();
        Assert.Equal((WatermarkPosition.BottomRight, 25, 4, 85, WatermarkColour.Automatic),
            (watermark.Position, watermark.Size, watermark.Margin, watermark.Opacity, watermark.Colour));
    }

    [Fact]
    public void Only_a_preset_with_a_watermark_draws_one_and_it_is_drawn_like_the_other_picture_reworks()
    {
        Assert.False(new ImageOptions().HasWatermark);
        Assert.False(new ImageOptions().ReworksPixels);
        var image = Picture().Image;
        Assert.True(image.HasWatermark);
        Assert.True(image.ReworksPixels);
    }

    [Fact]
    public void A_preset_without_a_watermark_writes_no_watermark_field()
    {
        // An export writes every field it has, and the gallery counts a field as soon as it is written: a preset
        // without a watermark must not ask for the Filee that first reads one.
        Assert.DoesNotContain("watermark", Json(new Preset { Id = "plain", TargetFormat = "jpg" }).Replace("\"watermark\": \"\"", ""),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_watermark_is_saved_with_the_preset_and_read_back()
    {
        var preset = Picture(new WatermarkOptions
        {
            Logo = WatermarkLogos.NameFor("mark.png", [9]),
            LogoName = "mark.svg",
            Position = WatermarkPosition.Top,
            Size = 40,
            Margin = 0,
            Opacity = 100,
            Colour = WatermarkColour.Black,
        });

        var json = Json(preset);
        Assert.Contains("\"position\": \"Top\"", json);
        Assert.Contains("\"colour\": \"Black\"", json);
        var read = Read(json).Image.Watermark!;

        Assert.Equal((preset.Image.Watermark!.Logo, "mark.svg", WatermarkPosition.Top, 40, 0, 100, WatermarkColour.Black),
            (read.Logo, read.LogoName, read.Position, read.Size, read.Margin, read.Opacity, read.Colour));
    }

    [Theory]
    [InlineData("\"position\": \"BottomRight\"", "\"position\": \"Diagonal\"")]
    [InlineData("\"position\": \"BottomRight\"", "\"position\": 42")]
    [InlineData("\"colour\": \"Automatic\"", "\"colour\": \"Rainbow\"")]
    public void A_position_or_colour_from_a_newer_Filee_reads_as_the_default(string written, string edited)
    {
        var json = Json(Picture());
        Assert.Contains(written, json);

        var read = Read(json.Replace(written, edited, StringComparison.Ordinal)).Image.Watermark!;

        Assert.Equal((WatermarkPosition.BottomRight, WatermarkColour.Automatic), (read.Position, read.Colour));
    }

    [Theory]
    [InlineData(-5, -1, -9, 1, 0, 5)]
    [InlineData(0, 0, 0, 2, 0, 5)]
    [InlineData(1000, 99, 300, 60, 20, 100)]
    public void Sizes_edited_by_hand_are_used_within_their_ranges(int size, int margin, int opacity, int usedSize, int usedMargin, int usedOpacity)
    {
        var clamped = new WatermarkOptions { Size = size, Margin = margin, Opacity = opacity }.Clamped();
        Assert.Equal((usedSize == 1 ? WatermarkOptions.MinSize : usedSize, usedMargin, usedOpacity), (clamped.Size, clamped.Margin, clamped.Opacity));
    }

    [Fact]
    public void A_copy_of_the_preset_has_its_own_watermark()
    {
        var preset = Picture();
        var copy = preset.Clone();
        copy.Image.Watermark!.Size = 50;
        Assert.Equal(25, preset.Image.Watermark!.Size);
    }

    [Fact]
    public void A_shared_preset_keeps_the_watermark_s_settings_but_never_the_logo_or_its_name()
    {
        var preset = Picture();

        var shared = preset.ForSharing();

        Assert.NotNull(shared.Image.Watermark);
        Assert.Null(shared.Image.Watermark!.Logo);
        Assert.Null(shared.Image.Watermark.LogoName);
        Assert.Equal(25, shared.Image.Watermark.Size);
        // Ours is kept.
        Assert.NotNull(preset.Image.Watermark!.Logo);
        Assert.Equal("logo.png", preset.Image.Watermark.LogoName);
    }

    [Fact]
    public void The_logo_never_leaves_in_an_export_and_never_comes_in_with_an_import()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var preset = Picture();
        store.Presets.Add(preset);
        var bundle = Path.Combine(dir.Path, "bundle.json");

        store.Export(bundle);

        var text = File.ReadAllText(bundle);
        Assert.DoesNotContain(preset.Image.Watermark!.Logo!, text);
        Assert.DoesNotContain("logo.png", text);
        Assert.Contains("\"watermark\"", text);

        // Someone else's bundle that names a logo: the name is dropped on the way in.
        File.WriteAllText(bundle, text.Replace("\"position\":", "\"logo\": \"0123456789abcdef0123456789abcdef.png\", \"logoName\": \"theirs.png\", \"position\":", StringComparison.Ordinal));
        store.Import(bundle);
        var imported = store.FindPreset("brand")!.Image.Watermark!;
        Assert.Null(imported.Logo);
        Assert.Null(imported.LogoName);
    }

    [Fact]
    public void A_logo_is_copied_into_Filee_s_folder_under_a_name_made_from_its_content()
    {
        using var dir = new TempDir();
        var folder = Path.Combine(dir.Path, "watermarks");
        var original = dir.File("Studio North.PNG", "logo bytes");

        var name = WatermarkLogos.Import(original, folder);

        Assert.Matches("^[0-9a-f]{32}\\.png$", name);
        Assert.Equal("logo bytes", File.ReadAllText(Path.Combine(folder, name)));
        // The same logo again is the same copy; another logo another.
        Assert.Equal(name, WatermarkLogos.Import(original, folder));
        Assert.Single(Directory.GetFiles(folder));
        Assert.NotEqual(name, WatermarkLogos.Import(dir.File("other.png", "other bytes"), folder));
        // Moving or deleting the original doesn't touch the copy.
        File.Delete(original);
        Assert.Equal("logo bytes", File.ReadAllText(WatermarkLogos.PathOf(name, folder)!));
    }

    [Theory]
    [InlineData("logo.jpg")]
    [InlineData("logo")]
    [InlineData("logo.png.exe")]
    [InlineData("logo.svg")]     // drawn into a PNG first, by the engines: a copy is never an SVG
    public void Only_a_PNG_or_WebP_is_kept_as_a_copy(string file)
    {
        using var dir = new TempDir();
        var folder = Path.Combine(dir.Path, "watermarks");
        Assert.Throws<ArgumentException>(() => WatermarkLogos.Import(dir.File(file), folder));
        Assert.Throws<ArgumentException>(() => WatermarkLogos.Import(file, "<svg/>"u8.ToArray(), folder));
        Assert.False(Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../settings.json")]
    [InlineData("..\\settings.json")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\logo.png")]
    [InlineData("0123456789abcdef0123456789abcdef.exe")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF.png")]
    [InlineData("sub/0123456789abcdef0123456789abcdef.png")]
    [InlineData("0123456789abcdef0123456789abcdef.png\n")]
    [InlineData("0123456789abcdef0123456789abcdef.svg")]   // an SVG is kept as the picture drawn from it
    public void A_logo_name_that_isn_t_one_of_Filee_s_copies_names_no_file(string? name)
    {
        Assert.Null(WatermarkLogos.PathOf(name, "/data/watermarks"));
    }

    [Fact]
    public void A_logo_name_of_Filee_s_copies_names_its_file_in_the_folder()
    {
        Assert.Equal(Path.Combine("/data/watermarks", "0123456789abcdef0123456789abcdef.webp"),
            WatermarkLogos.PathOf("0123456789abcdef0123456789abcdef.webp", "/data/watermarks"));
    }

    [Fact]
    public void Copies_no_preset_or_history_entry_uses_are_removed_and_the_rest_kept()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var folder = store.WatermarkFolder;
        var used = WatermarkLogos.Import(dir.File("used.png", "used"), folder);
        var inHistory = WatermarkLogos.Import(dir.File("old.png", "old"), folder);
        var unused = WatermarkLogos.Import(dir.File("unused.png", "unused"), folder);
        var notOurs = Path.Combine(folder, "readme.txt");
        File.WriteAllText(notOurs, "keep");
        store.Presets.Add(Picture(new WatermarkOptions { Logo = used }));
        store.History.Add(new HistoryEntry { Preset = Picture(new WatermarkOptions { Logo = inHistory }) });
        foreach (var name in new[] { used, inHistory, unused })
            Unused(Path.Combine(folder, name));

        store.RemoveUnusedWatermarkLogos();

        Assert.True(File.Exists(Path.Combine(folder, used)));
        Assert.True(File.Exists(Path.Combine(folder, inHistory)));
        Assert.False(File.Exists(Path.Combine(folder, unused)));
        Assert.True(File.Exists(notOurs));
    }

    /// <summary>Marks <paramref name="copy"/> as last used 31 days ago.</summary>
    private static void Unused(string copy) => File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddDays(-31));

    [Fact]
    public void A_copy_used_in_the_last_30_days_is_kept_though_nothing_names_it()
    {
        // A command-line watch started before the logo was replaced still uses the old copy: it marks it each time.
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var recent = WatermarkLogos.Import(dir.File("recent.png", "recent"), store.WatermarkFolder);
        var old = WatermarkLogos.Import(dir.File("old.png", "old"), store.WatermarkFolder);
        Unused(Path.Combine(store.WatermarkFolder, old));
        var part = Path.Combine(store.WatermarkFolder, old + ".1a2b3c4d.part");   // a copy a crash cut short
        File.WriteAllText(part, "half");
        Unused(part);

        store.RemoveUnusedWatermarkLogos();

        Assert.True(File.Exists(Path.Combine(store.WatermarkFolder, recent)));
        Assert.False(File.Exists(Path.Combine(store.WatermarkFolder, old)));
        Assert.False(File.Exists(part));
    }

    [Theory]
    [InlineData("presets.json")]
    [InlineData("history.json")]
    public void No_copy_is_removed_when_the_presets_or_history_can_t_be_read(string file)
    {
        // Read as the defaults, they name none of the copies: removing them would lose logos the file names once
        // restored.
        using var dir = new TempDir();
        var first = new UserDataStore(dir.Path);
        first.Load();
        var logo = WatermarkLogos.Import(dir.File("logo.png", "logo"), first.WatermarkFolder);
        // Only the file that breaks names it.
        if (file == "presets.json")
            first.Presets.Add(Picture(new WatermarkOptions { Logo = logo }));
        else
            first.History.Add(new HistoryEntry { Preset = Picture(new WatermarkOptions { Logo = logo }) });
        first.SaveLibrary();
        first.SaveHistory();
        Unused(Path.Combine(first.WatermarkFolder, logo));
        File.WriteAllText(Path.Combine(dir.Path, file), "{ broken");

        var store = new UserDataStore(dir.Path);
        store.Load();
        store.RemoveUnusedWatermarkLogos();

        Assert.True(File.Exists(Path.Combine(store.WatermarkFolder, logo)));
    }

    [Fact]
    public void Removing_unused_copies_without_a_folder_does_nothing()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.RemoveUnusedWatermarkLogos();
        Assert.False(Directory.Exists(store.WatermarkFolder));
    }

    [Fact]
    public async Task The_watermark_is_drawn_once_by_the_first_engine_that_applies_picture_options()
    {
        // EPS → TIFF (Ghostscript) → JPG (ImageMagick): drawn in the first step; a second would draw it again.
        using var dir = new TempDir();
        var art = dir.File("art.eps");
        var reader = new WatermarkRecorder("ghostscript", transforms: true, new ConversionEdge("eps", "tiff"));
        var writer = new WatermarkRecorder("magick", transforms: true, new ConversionEdge("tiff", "jpg"));
        await using var queue = new JobQueue(new ConverterCatalog([reader, writer]));

        var job = new ConversionJob([art], Picture(), "Test");
        await queue.RunAsync(job);

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal([true], reader.Watermarks);
        Assert.Equal([false], writer.Watermarks);
    }

    [Fact]
    public async Task A_route_without_an_engine_that_draws_it_fails_instead_of_writing_the_file_without_it()
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.png");
        var copier = new WatermarkRecorder("copier", transforms: false, new ConversionEdge("png", "jpg"));
        await using var queue = new JobQueue(new ConverterCatalog([copier]));

        var job = new ConversionJob([clip], Picture(), "Test");
        await queue.RunAsync(job);

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.images_only", file.ErrorKey);
        Assert.Empty(copier.Watermarks);
        Assert.Empty(job.Outputs);
    }

    [Fact]
    public async Task Only_if_smaller_never_copies_the_original_back_over_a_watermarked_picture()
    {
        // A watermark makes a picture bigger more often than not: "only if smaller" would hand back the original
        // without it.
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg", new string('x', 10));
        var engine = new WatermarkRecorder("magick", transforms: true, new ConversionEdge("jpg", "jpg")) { OutputContent = new string('y', 500) };
        await using var queue = new JobQueue(new ConverterCatalog([engine]));
        var preset = Picture();
        preset.Output.OnlyIfSmaller = true;
        preset.Output.Location = OutputLocation.Subfolder;

        var job = new ConversionJob([photo], preset, "Test");
        await queue.RunAsync(job);

        var output = Assert.Single(job.Outputs);
        Assert.Equal(new string('y', 500), File.ReadAllText(output));
        Assert.Null(job.Files[0].NoticeKey);
    }

    [Fact]
    public void A_failed_conversion_with_a_watermark_can_be_retried_from_history()
    {
        // Unlike the one-off marks of Annotate, the watermark is a saved setting every Filee that has it reads.
        var job = new ConversionJob(["shot.png"], Picture(), "Brand");
        job.Files[0].State = FileState.Failed;
        Assert.NotNull(HistoryEntry.From(job).Preset);
    }

    [Fact]
    public void A_shared_preset_with_a_watermark_passes_the_gallery_check_needs_the_next_Filee_and_says_the_logo_is_yours_to_choose()
    {
        var shared = GalleryFiles.Photo();
        shared.Image.Watermark = Picture().Image.Watermark;

        var result = SharedBundleCheck.Check(GalleryFiles.Bundle(shared));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(SharedPresetVersions.Next, result.Derived!.MinVersion);
        Assert.Contains("watermark_logo", result.Derived.Warnings.Select(w => w.Code));
        Assert.Equal(SharedPresetWarnings.Medium, SharedPresetWarnings.SeverityOf("watermark_logo"));
    }

    [Theory]
    [InlineData("logo", "\"0123456789abcdef0123456789abcdef.png\"")]
    [InlineData("logoName", "\"brand.png\"")]
    [InlineData("size", "61")]
    [InlineData("margin", "-1")]
    [InlineData("opacity", "4")]
    [InlineData("position", "\"Diagonal\"")]
    public void A_preset_json_with_a_logo_or_a_watermark_out_of_range_fails_the_gallery_check(string field, string value)
    {
        var shared = GalleryFiles.Photo();
        shared.Image.Watermark = Picture().Image.Watermark;

        var result = SharedBundleCheck.Check(GalleryFiles.With(p => p["image"]!["watermark"]![field] = JsonNode.Parse(value), shared));

        Assert.False(result.Ok);
    }

    [Fact]
    public void A_preset_from_the_gallery_comes_in_without_a_logo()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var shared = GalleryFiles.Photo();
        shared.Image.Watermark = new WatermarkOptions { Size = 30 };
        var json = GalleryFiles.Bundle(shared);

        var result = GalleryInstaller.Install(store, json, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json)),
            p => p.Name, p => p.Name);

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        var watermark = Assert.Single(result.Presets).Image.Watermark!;
        Assert.Equal((null, null, 30), (watermark.Logo, watermark.LogoName, watermark.Size));
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("tool")]          // a tool keeps the picture as it is: no image options
    [InlineData("bands")]         // GeoTIFF bands split into single-band files
    [InlineData("live")]          // a video made a Live Photo
    public void A_shared_preset_whose_editor_has_no_watermark_card_comes_in_without_its_watermark(string kind)
    {
        // The editor keeps a watermark only where its card shows: anywhere else it would fail pictures dropped on the
        // preset for want of a logo, with no card to choose one or turn it off.
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var shared = GalleryFiles.Photo();
        switch (kind)
        {
            case "pdf": shared.TargetFormat = "pdf"; break;
            case "tool": shared.Kind = PresetKind.Tool; shared.Tool = Preset.CropTool; shared.TargetFormat = "png"; break;
            case "bands": shared.TargetFormat = "tiff"; shared.Image.RasterBands = RasterBands.Split; break;
            case "live": shared.TargetFormat = "jpg"; shared.Media.LivePhoto = LivePhotoKind.Apple; break;
        }
        var target = shared.TargetFormat;
        shared.Image.Watermark = new WatermarkOptions { Size = 30 };
        var json = GalleryFiles.Bundle(shared);

        var result = GalleryInstaller.Install(store, json, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json)),
            p => p.Name, p => p.Name);

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Null(Assert.Single(result.Presets).Image.Watermark);
        // Nor does the gallery say there is a logo to choose.
        var check = SharedBundleCheck.Check(json);
        Assert.DoesNotContain("watermark_logo", check.Derived!.Warnings.Select(w => w.Code));

        var bundle = Path.Combine(dir.Path, "bundle.json");
        File.WriteAllBytes(bundle, json);
        store.Import(bundle);
        var imported = store.Presets.Where(p => p.Name == shared.Name && p.TargetFormat == target).ToList();
        Assert.NotEmpty(imported);
        Assert.All(imported, p => Assert.Null(p.Image.Watermark));
    }

    /// <summary>A converter that notes whether each step it ran was asked to draw a watermark.</summary>
    private sealed class WatermarkRecorder(string id, bool transforms, params ConversionEdge[] edges) : IConverter, IImageTransformer
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public List<bool> Watermarks { get; } = [];
        public string OutputContent { get; init; } = "converted";

        public bool Transforms(string from, string to) => transforms;

        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            lock (Watermarks)
                Watermarks.Add(step.Preset.Image.HasWatermark);
            var path = step.Output.Allocate(step.To);
            if (path is null)
                return Task.FromResult<IReadOnlyList<string>>([]);
            File.WriteAllText(path, OutputContent);
            return Task.FromResult<IReadOnlyList<string>>([path]);
        }
    }
}
