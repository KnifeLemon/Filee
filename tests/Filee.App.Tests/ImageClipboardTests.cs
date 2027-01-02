// The "Copy image" donut action (#1597): real decoded pictures on a mock platform clipboard, transparency,
// dimensions, ICC colour profiles, EXIF orientation, layered / animated first frame, multiple files and error cases.

using System.Buffers.Binary;
using Avalonia.Headless.XUnit;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Web;
using ImageMagick;

namespace Filee.App.Tests;

public sealed class ImageClipboardTests
{
    private sealed class RecordingPlatform : IPlatformServices
    {
        public ClipboardPicture? Written { get; private set; }
        public bool Accept { get; set; } = true;

        public bool CopyPictureToClipboard(ClipboardPicture picture)
        {
            Written = picture;
            return Accept;
        }

        public int SystemDragThreshold => 4;
        public bool PrefersReducedMotion => false;
        public bool IsFileManagerAt(int x, int y) => false;
        public string? ProcessNameAt(int x, int y) => null;
        public IReadOnlyList<string> GetFileManagerSelection() => [];
        public void SetStartWithSystem(bool enabled, string executablePath) { }
        public void SetContextMenu(bool enabled, string executablePath, string label) { }
        public ModernContextMenuState GetModernContextMenuState(string executablePath) => ModernContextMenuState.Unsupported;
        public Task<ModernContextMenuResult> SetModernContextMenuAsync(bool enabled, string executablePath) =>
            Task.FromResult(new ModernContextMenuResult(false));
        public void RaiseTopmost(nint windowHandle) { }
        public void RevealInFileManager(string path) { }
        public void OpenFile(string path) { }
    }

    private static string NewDir() => Directory.CreateTempSubdirectory("filee-copy-image-").FullName;

    private static string Png(string dir, string name, int width, int height, byte[]? pixel = null)
    {
        using var image = new MagickImage(pixel is null ? MagickColors.Transparent : new MagickColor(pixel[0], pixel[1], pixel[2], pixel[3]),
            (uint)width, (uint)height);
        var path = Path.Combine(dir, name);
        image.Write(path, MagickFormat.Png);
        return path;
    }

    private static byte[] Rgba(IPixelCollection<byte> pixels, int x, int y)
    {
        var colour = pixels.GetPixel(x, y).ToColor()!;
        return [colour.R, colour.G, colour.B, colour.A];
    }

    [AvaloniaFact]
    public void A_transparent_png_keeps_its_dimensions_pixels_and_profile_in_every_clipboard_format()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var dir = NewDir();
        try
        {
            using var image = new MagickImage(MagickColors.Transparent, 13, 9)
            {
                Density = new Density(300, 150, DensityUnit.PixelsPerInch),
            };
            // A real RGB profile distinct from sRGB, so ImageMagick writes an iCCP chunk instead of a short sRGB chunk.
            var icc = ColorProfiles.AdobeRGB1998.ToByteArray();
            image.SetProfile(ColorProfiles.AdobeRGB1998);
            Assert.NotNull(image.GetColorProfile());
            using (var pixels = image.GetPixels())
                pixels.SetPixel(3, 4, [200, 100, 50, 128]);
            var path = Path.Combine(dir, "transparent.png");
            image.Write(path, MagickFormat.Png);

            var service = new ImageClipboardService();
            var prep = service.Prepare([path]);
            Assert.Null(prep.FailureKey);
            Assert.Equal("transparent.png", prep.FileName);
            Assert.Equal(1, prep.ImageCount);
            var picture = Assert.IsType<ClipboardPicture>(prep.Picture);
            Assert.Equal((13, 9, true), (picture.Width, picture.Height, picture.HasAlpha));

            // PNG: lossless RGBA with the same pixels and the ICC profile.
            using (var pasted = new MagickImage(picture.Png))
            {
                Assert.Equal(13u, pasted.Width);
                Assert.Equal(9u, pasted.Height);
                var profile = Assert.IsType<ColorProfile>(pasted.GetColorProfile());
                Assert.Equal(icc, profile.ToByteArray());
                using var p = pasted.GetPixels();
                Assert.Equal(new byte[] { 200, 100, 50, 128 }, Rgba(p, 3, 4));
                Assert.Equal(new byte[] { 0, 0, 0, 0 }, Rgba(p, 0, 0));
            }

            // Windows CF_DIBV5: 32-bit BGRA bottom-up with an alpha mask, embedded profile and DPI.
            Assert.NotNull(picture.DibV5);
            Assert.Equal(124u, BinaryPrimitives.ReadUInt32LittleEndian(picture.DibV5));
            Assert.Equal(0xFF000000u, BinaryPrimitives.ReadUInt32LittleEndian(picture.DibV5.AsSpan(52)));
            Assert.Equal(0x4D424544u, BinaryPrimitives.ReadUInt32LittleEndian(picture.DibV5.AsSpan(56)));
            Assert.InRange(BinaryPrimitives.ReadInt32LittleEndian(picture.DibV5.AsSpan(24)), 11810, 11812); // 300 dpi
            Assert.InRange(BinaryPrimitives.ReadInt32LittleEndian(picture.DibV5.AsSpan(28)), 5904, 5907);   // 150 dpi
            Assert.Equal(128, picture.DibV5[124 + ((9 - 1 - 4) * 13 + 3) * 4 + 3]);

            // Windows CF_DIB and macOS TIFF hold the same alpha and dimensions.
            Assert.NotNull(picture.Dib);
            Assert.Equal(40u, BinaryPrimitives.ReadUInt32LittleEndian(picture.Dib));
            Assert.NotNull(picture.Tiff);
            using (var tiff = new MagickImage(picture.Tiff))
            {
                Assert.Equal(13u, tiff.Width);
                Assert.Equal(9u, tiff.Height);
                using var p = tiff.GetPixels();
                using var compare = new MagickImage(picture.Png);
                using var pastedPixels = compare.GetPixels();
                Assert.Equal(8u, tiff.Depth);
                Assert.Equal(pastedPixels.ToByteArray(PixelMapping.RGBA), p.ToByteArray(PixelMapping.RGBA));
            }

            var platform = new RecordingPlatform();
            Assert.True(platform.CopyPictureToClipboard(picture));
            Assert.Equal(picture, platform.Written);
            var result = ImageClipboardService.Result(prep, true, loc);
            Assert.False(result.IsError);
            Assert.Equal("Copied transparent.png to the clipboard", result.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Exif_orientation_is_applied_so_the_pasted_pixels_are_upright()
    {
        TestServices.EnsureInitialized("en");
        var dir = NewDir();
        try
        {
            using var image = new MagickImage(MagickColors.Coral, 40, 20) { Orientation = Orientation.RightTop };
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)Orientation.RightTop);
            image.SetProfile(exif);
            var path = Path.Combine(dir, "turned.jpg");
            image.Write(path, MagickFormat.Jpeg);

            var prep = new ImageClipboardService().Prepare([path]);
            var picture = Assert.IsType<ClipboardPicture>(prep.Picture);
            Assert.Equal((20, 40), (picture.Width, picture.Height));
            Assert.False(picture.HasAlpha);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Animated_and_layered_formats_copy_the_first_frame_and_icons_the_largest_size()
    {
        TestServices.EnsureInitialized("en");
        var dir = NewDir();
        try
        {
            static MagickImage Frame(int width, int height, MagickColor colour) => new(colour, (uint)width, (uint)height);

            using (var frames = new MagickImageCollection())
            {
                frames.Add(Frame(32, 16, MagickColors.Red));
                frames.Add(Frame(64, 32, MagickColors.Blue));
                var gif = Path.Combine(dir, "anim.gif");
                using (var stream = File.Create(gif))
                    frames.Write(stream, MagickFormat.Gif);
                var gifPicture = Assert.IsType<ClipboardPicture>(new ImageClipboardService().Prepare([gif]).Picture);
                Assert.Equal((32, 16), (gifPicture.Width, gifPicture.Height));
            }

            using (var frames = new MagickImageCollection())
            {
                frames.Add(Frame(25, 12, MagickColors.Green));
                frames.Add(Frame(50, 24, MagickColors.Yellow));
                var tiff = Path.Combine(dir, "pages.tiff");
                using (var stream = File.Create(tiff))
                    frames.Write(stream, MagickFormat.Tiff);
                var tiffPicture = Assert.IsType<ClipboardPicture>(new ImageClipboardService().Prepare([tiff]).Picture);
                Assert.Equal((25, 12), (tiffPicture.Width, tiffPicture.Height));
            }

            using (var frames = new MagickImageCollection())
            {
                frames.Add(Frame(16, 16, MagickColors.Red));
                frames.Add(Frame(32, 32, MagickColors.Blue));
                var ico = Path.Combine(dir, "sizes.ico");
                using (var stream = File.Create(ico))
                    frames.Write(stream, MagickFormat.Icon);
                Assert.True(File.Exists(ico), string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName)));
                var icoPrep = new ImageClipboardService().Prepare([ico]);
                Assert.Null(icoPrep.FailureKey);
                var icoPicture = Assert.IsType<ClipboardPicture>(icoPrep.Picture);
                Assert.Equal((32, 32), (icoPicture.Width, icoPicture.Height));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Many_formats_filee_reads_are_decoded_without_writing_any_output_file()
    {
        TestServices.EnsureInitialized("en");
        var dir = NewDir();
        try
        {
            var formats = new (string Name, MagickFormat Format)[]
            {
                ("a.png", MagickFormat.Png), ("a.jpg", MagickFormat.Jpeg), ("a.webp", MagickFormat.WebP),
                ("a.bmp", MagickFormat.Bmp), ("a.gif", MagickFormat.Gif), ("a.tiff", MagickFormat.Tiff),
                ("a.ico", MagickFormat.Icon), ("a.tga", MagickFormat.Tga), ("a.ppm", MagickFormat.Ppm),
                ("a.qoi", MagickFormat.Qoi), ("a.pcx", MagickFormat.Pcx), ("a.pam", MagickFormat.Pam),
                ("a.pfm", MagickFormat.Pfm), ("a.xbm", MagickFormat.Xbm), ("a.xpm", MagickFormat.Xpm),
                ("a.wbmp", MagickFormat.Wbmp), ("a.jp2", MagickFormat.Jp2),
            };
            var service = new ImageClipboardService();
            foreach (var (name, format) in formats)
            {
                using var image = new MagickImage(MagickColors.Teal, 11, 7);
                try
                {
                    image.Write(Path.Combine(dir, name), format);
                }
                catch (MagickException)
                {
                    continue; // an optional coder isn't built into this ImageMagick
                }
                var prep = service.Prepare([Path.Combine(dir, name)]);
                var picture = Assert.IsType<ClipboardPicture>(prep.Picture);
                Assert.Equal((11, 7), (picture.Width, picture.Height));
            }
            Assert.Equal(17, Directory.GetFiles(dir).Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Multiple_pictures_copy_the_first_and_say_so_non_pictures_are_skipped()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var dir = NewDir();
        try
        {
            var first = Png(dir, "first.png", 12, 8);
            var text = Path.Combine(dir, "notes.txt");
            File.WriteAllText(text, "hello");
            var second = Png(dir, "second.png", 30, 20);
            var third = Png(dir, "third.png", 6, 6);

            var prep = new ImageClipboardService().Prepare([text, first, second, third]);
            Assert.Null(prep.FailureKey);
            Assert.Equal("first.png", prep.FileName);
            Assert.Equal(3, prep.ImageCount);
            Assert.Equal(1, prep.ChosenIndex);
            Assert.Equal((12, 8), (prep.Picture!.Width, prep.Picture.Height));
            Assert.Equal("Copied first.png to the clipboard (first of 3 pictures)",
                ImageClipboardService.Result(prep, true, loc).Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void Missing_empty_corrupt_remote_and_huge_inputs_give_clear_errors()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var dir = NewDir();
        try
        {
            var service = new ImageClipboardService();
            Assert.Equal("clipboard_image.missing", service.Prepare([Path.Combine(dir, "gone.png")]).FailureKey);
            Assert.Equal("clipboard_image.no_images", service.Prepare([Path.Combine(dir, "notes.txt")]).FailureKey);
            Assert.Equal("clipboard_image.remote", service.Prepare(["https://example.com/photo.png"]).FailureKey);
            Assert.True(WebDrop.IsPlaceholder(Path.Combine(WebDrop.DefaultWorkRoot, "job", "drop", "one", "a.png")));
            Assert.Equal("clipboard_image.remote",
                service.Prepare([Path.Combine(WebDrop.DefaultWorkRoot, "job", "drop", "one", "a.png")]).FailureKey);

            var empty = Path.Combine(dir, "empty.png");
            File.WriteAllBytes(empty, []);
            Assert.Equal("clipboard_image.empty", service.Prepare([empty]).FailureKey);

            var corrupt = Path.Combine(dir, "corrupt.png");
            File.WriteAllBytes(corrupt, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
            Assert.Equal("clipboard_image.decode_failed", service.Prepare([corrupt]).FailureKey);

            // When the first picture is corrupt, the next good one is copied.
            var good = Png(dir, "good.png", 4, 4);
            var recovered = service.Prepare([corrupt, good]);
            Assert.Equal("good.png", recovered.FileName);
            Assert.NotNull(recovered.Picture);

            var unavailable = ImageClipboardService.Result(recovered, false, loc);
            Assert.True(unavailable.IsError);
            Assert.Equal("Copying pictures to the clipboard isn't available here", unavailable.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void The_action_is_available_for_images_in_the_palette_and_greyed_for_other_files()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var availability = AppHost.Get<PresetAvailability>();
        var action = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CopyImageId);

        Assert.Equal("content-copy", SliceIcons.For(action));
        Assert.Equal("Clipboard", loc["clipboard_image.caption"]);
        Assert.Null(availability.Check(action, [FormatRegistry.Get("png")]));
        Assert.Null(availability.Check(action, [FormatRegistry.Get("psd"), FormatRegistry.Get("gif")]));
        Assert.Equal(loc["error.images_only"], availability.Check(action, [FormatRegistry.Get("pdf")]));
        Assert.Equal(loc["error.images_only"], availability.Check(action, [FormatRegistry.Get(FormatRegistry.Folder)]));

        var editor = new PresetEditorViewModel(action, loc, new HashSet<string>(), null);
        Assert.True(editor.IsAction);
        Assert.False(editor.ShowConversionOutput);
        Assert.True(editor.IsValid);

        Assert.Equal("Copy image", GallerySummaries.Describe(action, BuiltInData.CreatePresets(), loc).What);
        Assert.Equal(loc["clipboard_image.tip"],
            PresetFormatTip.Build(action, availability, AppHost.Get<Filee.Core.Conversion.ConverterCatalog>().CreatePlanner(), loc).MakesBefore);
    }

    [AvaloniaFact]
    public void The_action_can_be_placed_on_either_face_and_still_shows_its_caption()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var store = AppHost.Get<UserDataStore>();
        var image = store.Profiles.Single(p => p.Id == "images");
        var action = BuiltInData.CopyImageId;
        var savedFront = image.PresetIds.ToList();
        var savedBack = image.BackPresetIds?.ToList();
        var dir = NewDir();
        try
        {
            var png = Png(dir, "picture.png", 8, 8);
            image.PresetIds.Add(action);
            image.BackPresetIds ??= [];
            image.BackPresetIds.Add(action);
            Assert.Equal(PaletteTab.Edit, ToolbarPageViewModel.TabOf(store.FindPreset(action)!));

            var vm = AppHost.Get<RadialViewModel>();
            vm.Load([png], clickMode: true);
            Assert.Contains(vm.Items, item => item.Id == action && item.Caption == "Clipboard"
                && item.IconKey == "content-copy" && item.IsEnabled);
            Assert.Equal("Copy image", loc["preset.copy_image"]);
            Assert.True(vm.ToggleFace());
            Assert.Contains(vm.Items, item => item.Id == action && item.Caption == "Clipboard" && item.IsEnabled);
        }
        finally
        {
            image.PresetIds.Clear();
            image.PresetIds.AddRange(savedFront);
            if (savedBack is not null)
            {
                image.BackPresetIds ??= [];
                image.BackPresetIds.Clear();
                image.BackPresetIds.AddRange(savedBack);
            }
            Directory.Delete(dir, true);
        }
    }
}
