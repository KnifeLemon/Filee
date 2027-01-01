// Factory defaults: presets and toolbar profiles created on first run or "Reset to defaults".

using Filee.Core.Formats;
using Filee.Core.Profiles;

namespace Filee.Core.Presets;

/// <summary>Built-in presets and profiles.</summary>
public static class BuiltInData
{
    /// <summary>Special target format meaning "same format as the source file" (e.g. resize only).</summary>
    public const string SameAsSource = "*";

    /// <summary>
    /// Special target format for a video (#1490): its sound track copied out as it is, into the audio format that holds
    /// its codec (AAC → M4A, Opus → OPUS, AC-3 or DTS → MKA, …), never encoded.
    /// </summary>
    public const string SameAsAudio = "*audio";

    /// <summary>The "iPhone ringtone" preset (#1291): an M4R of at most 40 seconds, from where its Start field says.</summary>
    public const string RingtoneId = "iphone-ringtone";

    /// <summary>The "PDF/A" preset (#1367): any PDF Filee writes, PDF → PDF too, made PDF/A-2b for archiving.</summary>
    public const string PdfAId = "pdf-a";

    /// <summary>The "Flatten PDF" preset (#2140): annotations and form fields drawn into the pages.</summary>
    public const string FlattenPdfId = "flatten-pdf";

    /// <summary>The "Rasterize PDF" preset (#2417): every page rendered into a picture, an image-only PDF.</summary>
    public const string RasterizePdfId = "rasterize-pdf";

    /// <summary>The "Clean up PDF" preset (#2091): a PDF without what isn't drawn on its pages, checked before it is written.</summary>
    public const string CleanUpPdfId = "clean-up-pdf";

    /// <summary>The "Frames to video" preset (#2033): numbered image sequences into one video per sequence.</summary>
    public const string FramesToVideoId = "frames-to-video";

    /// <summary>The "Picture + audio to video" preset (#2562): one picture and one audio file into one video.</summary>
    public const string PictureAudioVideoId = "picture-audio-video";

    /// <summary>The "Sign PDF" tool (#2290): drawn, typed or photographed signatures put on a copy of a PDF.</summary>
    public const string PdfSignId = "tool-pdf-sign";

    /// <summary>Whether a conversion target accepts a folder directly.</summary>
    public static bool SupportsFolderTarget(string target) => target is "iso" or "zip" or "7z" or "tar" or "tgz" or "tbz2" or "txz";

    /// <summary>Whether a preset accepts folders without converting their individual files.</summary>
    public static bool AcceptsFolders(Preset preset) => !preset.IsGroup
        && (preset.IsCopyToFolder || SupportsFolderTarget(preset.TargetFormat));

    /// <summary>The preset that makes Valve textures (.vtf).</summary>
    public const string VtfId = "to-vtf";

    /// <summary>The preset that writes an IEC 61174 ECDIS route (.rtz).</summary>
    public const string RtzId = "to-rtz";

    /// <summary>Creates the default preset list.</summary>
    public static List<Preset> CreatePresets() =>
    [
        new() { Id = "to-png", Name = "PNG", TargetFormat = "png" },
        new() { Id = "to-jpg", Name = "JPG", TargetFormat = "jpg", Image = { Quality = 90 } },
        new()
        {
            Id = "jpg-70", Name = "JPG 70%", TargetFormat = "jpg",
            Image = { Quality = 70 }, Output = { FileNamePattern = "{name}_70" },
        },
        new() { Id = "to-webp", Name = "WEBP", TargetFormat = "webp", Image = { Quality = 85 } },
        new() { Id = "to-tiff", Name = "TIFF", TargetFormat = "tiff" },
        new() { Id = "to-bmp", Name = "BMP", TargetFormat = "bmp" },
        new() { Id = "to-ico", Name = "ICO", TargetFormat = "ico" },
        new() { Id = "to-gif", Name = "GIF", TargetFormat = "gif" },
        new() { Id = "to-avif", Name = "AVIF", TargetFormat = "avif", Image = { Quality = 60 } },
        new() { Id = "to-heic", Name = "HEIC", TargetFormat = "heic", Image = { Quality = 80 } },
        // Valve textures for Garry's Mod and other Source games (#1478, added to the library in settings schema 98): in
        // the palette only, in the Games field (off in a new install).
        new() { Id = VtfId, Name = "VTF", TargetFormat = "vtf" },
        new()
        {
            Id = "half-size", NameKey = "preset.half_size", TargetFormat = SameAsSource,
            Image = { Resize = ResizeMode.Percent, ResizePercent = 50 }, Output = { FileNamePattern = "{name}_50" },
        },
        // Mirror of "Half size" (#2143, added to existing libraries in settings schema 123): on no donut, in the palette only.
        new()
        {
            Id = "double-size", NameKey = "preset.double_size", TargetFormat = SameAsSource,
            Image = { Resize = ResizeMode.Percent, ResizePercent = 200 }, Output = { FileNamePattern = "{name}_200" },
        },
        new()
        {
            Id = "grayscale", NameKey = "preset.grayscale", TargetFormat = SameAsSource,
            Image = { Grayscale = true }, Output = { FileNamePattern = "{name}_gray" },
        },
        new()
        {
            Id = "remove-background", NameKey = "preset.remove_background", TargetFormat = "png",
            Image = { RemoveBackground = true }, Output = { FileNamePattern = "{name}_transparent" },
        },
        .. TrimPresets(),
        new()
        {
            Id = "translate",
            NameKey = "preset.translate",
            TargetFormat = SameAsSource,
            Translate = new TranslateOptions { Enabled = true, TargetLanguage = "en" },
            Output = { FileNamePattern = "{name}_translated" },
        },
        new()
        {
            Id = "tool-crop", NameKey = "preset.crop", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Output = { FileNamePattern = "{name}_cropped" },
        },
        .. ImageEditPresets(),
        .. HidePresets(),
        .. CleanPresets(),
        .. AnnotatePresets(),
        .. BackgroundPresets(),
        .. MetadataPresets(),
        .. UpscalePresets(),
        .. ShiftDatesPresets(),
        .. CoverArtPresets(),
        new()
        {
            Id = "tool-sheet-studio", NameKey = "preset.sheet_studio", TargetFormat = "pdf",
            Kind = PresetKind.Tool, Output = { FileNamePattern = "{name}_prepared" },
        },
        new()
        {
            Id = "tool-pdf-crop", NameKey = "preset.pdf_crop", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Output = { FileNamePattern = "{name}_cropped" },
        },
        new()
        {
            Id = "tool-pdf-pages", NameKey = "preset.pdf_pages", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Output = { FileNamePattern = "{name}_edited" },
        },
        new()
        {
            Id = "tool-pdf-add", NameKey = "preset.pdf_add", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Output = { FileNamePattern = "{name}_merged" },
        },
        // "Sign PDF" (#2290): in the library, on no donut. Its output never replaces the original.
        new()
        {
            Id = PdfSignId, NameKey = "preset.pdf_sign", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Output = { FileNamePattern = "{name}_signed" },
        },
        new()
        {
            Id = "pdf-rotate-left", NameKey = "preset.rotate_left", TargetFormat = "pdf",
            Pdf = { Rotation = PdfRotation.Left90 }, Output = { FileNamePattern = "{name}_left" },
        },
        new()
        {
            Id = "pdf-rotate-right", NameKey = "preset.rotate_right", TargetFormat = "pdf",
            Pdf = { Rotation = PdfRotation.Right90 }, Output = { FileNamePattern = "{name}_right" },
        },
        new()
        {
            Id = "pdf-edit", NameKey = "preset.group_pdf_edit", TargetFormat = Preset.GroupTarget,
            Kind = PresetKind.Group,
            SubPresetIds = ["tool-pdf-crop", "pdf-rotate-left", "pdf-rotate-right", "tool-pdf-pages", "pdf-split", "tool-pdf-add"],
        },
        .. PdfSheetPresets(),
        .. ImageToolPresets(),
        new()
        {
            Id = "tiff-300", Name = "TIFF 300dpi", TargetFormat = "tiff",
            Image = { Dpi = 300 }, Pdf = { RenderDpi = 300 }, Output = { FileNamePattern = "{name}_300dpi" },
        },
        new() { Id = "to-pdf", Name = "PDF", TargetFormat = "pdf" },
        new()
        {
            Id = "merge-pdf", NameKey = "preset.merge_pdf", TargetFormat = "pdf",
            Pdf = { MergeIntoSingle = true }, Output = { FileNamePattern = "{name}_merged" },
        },
        new()
        {
            Id = "pdf-long-image", NameKey = "preset.long_image", TargetFormat = "png",
            Pdf = { CombinePages = true }, Output = { FileNamePattern = "{name}_long" },
        },
        // Asks for the pages on each drop (#981): in a new install only; an existing library keeps its Split PDF as it is.
        new()
        {
            Id = "pdf-split", NameKey = "preset.split_pdf", TargetFormat = "pdf",
            Pdf = { SplitPages = true, AskPageRange = true }, Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}" },
        },
        .. PdfCompressionPresets(),
        .. OcrPresets(),
        .. PdfAPresets(),
        .. CleanScanPresets(),
        .. FlattenPdfPresets(),
        .. RasterizePdfPresets(),
        .. CleanUpPdfPresets(),
        .. PdfSlidesPresets(),
        .. FramePresets(),
        .. MotionPhotoPresets(),
        .. LivePhotoPresets(),
        .. ClipPresets(),
        .. CropVideoPresets(),
        .. MediaToolPresets(),
        .. FrameSequencePresets(),
        .. PictureAudioVideoPresets(),
        .. MergeImagesPresets(),
        new() { Id = "to-docx", Name = "DOCX", TargetFormat = "docx" },
        new() { Id = "to-hwpx", Name = "HWPX", TargetFormat = "hwpx" },
        .. HwpPresets(),
        new() { Id = "to-odt", Name = "ODT", TargetFormat = "odt" },
        new() { Id = "to-rtf", Name = "RTF", TargetFormat = "rtf" },
        new() { Id = "to-txt", Name = "TXT", TargetFormat = "txt" },
        new() { Id = "to-md", Name = "Markdown", TargetFormat = "md" },
        new() { Id = "to-html", Name = "HTML", TargetFormat = "html" },
        .. SpreadsheetPresets(),
        .. CatalogPresets(),
        .. EmbroideryPresets(),
        .. EmbroideryFolderPresets(),
        .. DataPresets(),
        .. SequenceAlignmentPresets(),
        // GenBank target from SnapGene .dna (#2259, added in settings schema 142): in the palette only, in the
        // Science & medical field (off in a new install).
        new() { Id = "to-gb", Name = "GenBank", TargetFormat = "gb" },
        .. TimelinePresets(),
        .. CodecAndSubtitlePresets(),
        .. ModelPresets(),
        .. SourceModelPresets(),
        .. GeoPresets(),
        .. GeoRasterPresets(),
        // ECDIS route exchange XML (IEC 61174, #1998, added to the library in settings schema 131): in the palette
        // only, in the Maps field (off in a new install).
        new() { Id = RtzId, Name = "RTZ", TargetFormat = "rtz" },
        .. TracePresets(),
        // "Save as it is" (#1617): keeps a file as it is in the browser downloads folder. In the library only, on no donut, and
        // only for new installs: no settings step adds it to an existing library.
        new()
        {
            Id = "save-browser", NameKey = "preset.save_browser", TargetFormat = Preset.CopyTarget, Kind = PresetKind.CopyToFolder,
            Output = { Location = OutputLocation.CustomFolder, BrowserSaveFolder = true },
        },
        .. ImageSlicesPresets(),
    ];

    /// <summary>The default embroidery folder on the donut: the most used machine formats.</summary>
    public const string EmbroideryGroupId = "embroidery-formats";

    /// <summary>Embroidery targets of a new install; DST, JEF and PES are also added to older libraries by v143.</summary>
    public static List<Preset> EmbroideryPresets() =>
    [
        new() { Id = "to-dst", Name = "DST", TargetFormat = "dst" },
        new() { Id = "to-jef", Name = "JEF", TargetFormat = "jef" },
        new() { Id = "to-pes", Name = "PES", TargetFormat = "pes" },
    ];

    /// <summary>The Embroidery folder and its six popular machine formats, in new libraries only.</summary>
    public static List<Preset> EmbroideryFolderPresets() =>
    [
        new() { Id = "to-exp", Name = "EXP", TargetFormat = "exp" },
        new() { Id = "to-vp3", Name = "VP3", TargetFormat = "vp3" },
        new() { Id = "to-hus", Name = "HUS", TargetFormat = "hus" },
        new() { Id = "to-pec", Name = "PEC", TargetFormat = "pec" },
        new() { Id = "to-xxx", Name = "XXX", TargetFormat = "xxx" },
        new() { Id = "to-sew", Name = "SEW", TargetFormat = "sew" },
        new()
        {
            Id = EmbroideryGroupId,
            Name = "Embroidery",
            Kind = PresetKind.Group,
            TargetFormat = Preset.GroupTarget,
            SubPresetIds = ["to-exp", "to-vp3", "to-hus", "to-pec", "to-xxx", "to-sew"],
        },
    ];

    /// <summary>
    /// Ready-made presets for where a file is sent (#553), offered only by Settings → Presets → Add: not in the library
    /// of a new install, on no donut, and with no settings migration. Each Add makes a new copy.
    /// Email: 18 MB, since an attachment grows by a third on the way and most providers stop at 25 MB.
    /// </summary>
    public static List<Preset> PlacePresets() =>
    [
        new()
        {
            Id = "for-email", NameKey = "preset.for_email", TargetFormat = "mp4",
            Media = { MaxSizeMb = 18 }, Output = { FileNamePattern = "{name}_email" },
        },
        new()
        {
            Id = "for-discord", NameKey = "preset.for_discord", TargetFormat = "mp4",
            Media = { MaxSizeMb = 20 }, Output = { FileNamePattern = "{name}_discord" },
        },
        new()
        {
            Id = "for-whatsapp", NameKey = "preset.for_whatsapp", TargetFormat = "mp4",
            Media = { MaxHeight = 720, MaxSizeMb = 16 }, Output = { FileNamePattern = "{name}_whatsapp" },
        },
        new()
        {
            Id = "for-instagram", NameKey = "preset.for_instagram", TargetFormat = "jpg",
            Image = { Resize = ResizeMode.Width, Width = 1080 }, Output = { FileNamePattern = "{name}_instagram" },
        },
    ];

    /// <summary>
    /// The video of a Live / Motion Photo as MP4 (added in settings schema 29), on no donut: the images donut is full,
    /// so users add it in Settings → Toolbar.
    /// </summary>
    public static List<Preset> MotionPhotoPresets() =>
    [
        new() { Id = "extract-motion", NameKey = "preset.extract_motion", TargetFormat = "mp4", Media = { ExtractMotionPhoto = true } },
    ];

    /// <summary>
    /// A clip of a video as an iPhone Live Photo (a JPG and a MOV) or an Android Motion Photo (added in settings schema
    /// 31), on the back of the video donut after "Extract frames".
    /// </summary>
    public static List<Preset> LivePhotoPresets() =>
    [
        new() { Id = "live-photo-iphone", NameKey = "preset.live_photo_iphone", TargetFormat = "jpg", Media = { LivePhoto = LivePhotoKind.Apple } },
        new() { Id = "motion-photo-android", NameKey = "preset.motion_photo_android", TargetFormat = "jpg", Media = { LivePhoto = LivePhotoKind.Android } },
    ];

    /// <summary>
    /// "Cut a clip" (added in settings schema 45): a part of a video, chosen on a timeline, as a file of its own. First on
    /// the back of the video donut, as "Crop" is on the images donut.
    /// </summary>
    public static List<Preset> ClipPresets() =>
    [
        new()
        {
            Id = "tool-clip", NameKey = "preset.clip", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.ClipTool, Output = { FileNamePattern = "{name}_clip" },
        },
    ];

    /// <summary>
    /// Minecraft packs and Modrinth modpacks (#824, #898, added to the library in settings schema 62) and Garry's Mod
    /// addons (#1526, schema 97): in the palette only, after "TAR", in the Games field (off in a new install).
    /// </summary>
    public static List<Preset> GamePackPresets() =>
    [
        new() { Id = "to-mcpack", Name = "MCPACK", TargetFormat = "mcpack" },
        new() { Id = "to-mcaddon", Name = "MCADDON", TargetFormat = "mcaddon" },
        new() { Id = "to-mcworld", Name = "MCWORLD", TargetFormat = "mcworld" },
        new() { Id = "to-mctemplate", Name = "MCTEMPLATE", TargetFormat = "mctemplate" },
        new() { Id = "to-mrpack", Name = "MRPACK", TargetFormat = "mrpack" },
        new() { Id = "to-gma", Name = "GMA", TargetFormat = "gma" },
    ];

    /// <summary>
    /// "Crop video" (#830, added to the library in settings schema 59): a group of the frame cut to the picture inside
    /// its black bars or to a ratio, centred. On the back of the video donut after "Cut a clip" for new installs (in
    /// place of "Extract audio", which stays in the library; MP3 on the front takes the sound out too).
    /// </summary>
    public static List<Preset> CropVideoPresets() =>
    [
        CropVideo("crop-video-auto", "preset.crop_video_auto", VideoCrop.Auto),
        CropVideo("crop-video-16-9", "preset.crop_video_16_9", "16:9"),
        CropVideo("crop-video-9-16", "preset.crop_video_9_16", "9:16"),
        CropVideo("crop-video-4-3", "preset.crop_video_4_3", "4:3"),
        CropVideo("crop-video-1-1", "preset.crop_video_1_1", "1:1"),
        CropVideo("crop-video-21-9", "preset.crop_video_21_9", "21:9"),
        new()
        {
            Id = "crop-video", NameKey = "preset.group_crop_video", TargetFormat = Preset.GroupTarget, Kind = PresetKind.Group,
            SubPresetIds = ["crop-video-auto", "crop-video-16-9", "crop-video-9-16", "crop-video-4-3", "crop-video-1-1", "crop-video-21-9"],
        },
    ];

    /// <summary>
    /// "Pages per sheet" (#737, added in settings schema 63): 2, 4, 6, 8 or 9 PDF pages on each sheet, and their group
    /// after "Edit". In the palette only: no donut gets a slot.
    /// </summary>
    public static List<Preset> PdfSheetPresets() =>
    [
        .. PdfOptions.SheetLayouts.Select(n => new Preset
        {
            Id = $"pdf-nup-{n}",
            NameKey = $"preset.pdf_nup_{n}",
            TargetFormat = "pdf",
            Pdf = { PagesPerSheet = n },
            Output = { FileNamePattern = $"{{name}}_{n}up" },
        }),
        new()
        {
            Id = "pdf-nup", NameKey = "preset.group_pdf_nup", TargetFormat = Preset.GroupTarget, Kind = PresetKind.Group,
            SubPresetIds = [.. PdfOptions.SheetLayouts.Select(n => $"pdf-nup-{n}")],
        },
    ];

    private static Preset CropVideo(string id, string nameKey, string frame) => new()
    {
        Id = id,
        NameKey = nameKey,
        TargetFormat = SameAsSource,
        Media = { CropFrame = frame },
        Output = { FileNamePattern = "{name}_cropped" },
    };

    /// <summary>
    /// "Edit pictures" (#584, added in settings schema 51): size, format, turn and colour chosen in a window each time, on
    /// the front of the images donut after "Half size".
    /// </summary>
    public static List<Preset> ImageEditPresets() =>
    [
        new()
        {
            Id = "tool-image-edit", NameKey = "preset.image_edit", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.ImageEditTool, Output = { FileNamePattern = "{name}_edited" },
        },
    ];

    /// <summary>
    /// "Pixelate / blur" (added in settings schema 52): parts of a picture (names, faces, numbers) covered before it is
    /// shared. On the front of the images donut after "Edit pictures".
    /// </summary>
    public static List<Preset> HidePresets() =>
    [
        new()
        {
            Id = "tool-hide", NameKey = "preset.hide", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.HideTool, Output = { FileNamePattern = "{name}_hidden" },
        },
    ];

    /// <summary>Id of the built-in "Clean" tool (settings schema 139).</summary>
    public const string CleanId = "tool-clean";

    /// <summary>
    /// "Clean" (settings schema 139): personal and secret information covered, metadata removed and the file shrunk to
    /// a size, before a picture or a PDF is shared. In the palette, on no donut (the faces of #806 are full); it opens
    /// from its own keyboard shortcut and the file manager's "Clean with Filee" as well.
    /// </summary>
    public static List<Preset> CleanPresets() =>
    [
        new()
        {
            Id = CleanId, NameKey = "preset.clean", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.CleanTool, Output = { FileNamePattern = CleanTool.FileNamePattern }, Clean = new(),
        },
    ];

    /// <summary>Id of the built-in "Annotate" tool (settings schema 60): in the palette, on no donut.</summary>
    public const string AnnotateId = "tool-annotate";

    /// <summary>
    /// "Annotate" (settings schema 60): pen, arrows, boxes, highlights, text and numbers drawn on pictures, saved as
    /// "{name} Annotated". In the palette only: the picture donuts are full.
    /// </summary>
    public static List<Preset> AnnotatePresets() =>
    [
        new()
        {
            Id = AnnotateId, NameKey = "preset.annotate", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.AnnotateTool, Output = { FileNamePattern = "{name} Annotated" },
        },
    ];

    /// <summary>Id of the built-in "Add background" tool (settings schema 64): in the palette, on no donut.</summary>
    public const string BackgroundId = "tool-background";

    /// <summary>
    /// "Add background" (settings schema 64): a picture set on a gradient, a colour or a picture of one's own, saved as
    /// "{name} With Background.png". In the palette only: the picture donuts are full.
    /// </summary>
    public static List<Preset> BackgroundPresets() =>
    [
        new()
        {
            Id = BackgroundId, NameKey = "preset.background", TargetFormat = BackgroundTool.Target,
            Kind = PresetKind.Tool, Tool = Preset.BackgroundTool, Output = { FileNamePattern = "{name} With Background" },
        },
    ];

    /// <summary>Id of the built-in "Metadata" tool (settings schema 72): in the palette, on no donut.</summary>
    public const string MetadataId = "tool-metadata";

    /// <summary>
    /// "Metadata" (settings schema 72): every field of a picture, PDF, video or sound file, edited or removed with
    /// ExifTool, the file's content untouched. In the palette only: the donuts it suits are full.
    /// </summary>
    public static List<Preset> MetadataPresets() =>
    [
        new()
        {
            Id = MetadataId, NameKey = "preset.metadata", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.MetadataTool, Output = { FileNamePattern = "{name}_metadata" },
        },
    ];

    /// <summary>Id of the built-in "Upscale" tool (settings schema 73): in the palette, on no donut.</summary>
    public const string UpscaleId = "tool-upscale";

    /// <summary>
    /// "Upscale Quality" (settings schema 73): upscale images using local AI models (Real-ESRGAN / NCNN).
    /// In the palette only: the picture donuts are full.
    /// </summary>
    public static List<Preset> UpscalePresets() =>
    [
        new()
        {
            Id = UpscaleId, NameKey = "preset.upscale", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.UpscaleTool, Output = { FileNamePattern = "{name}_upscaled" },
        },
    ];

    /// <summary>Id of the built-in "Shift dates" tool (settings schema 149): in the palette, on no donut.</summary>
    public const string ShiftDatesId = "tool-shift-dates";

    /// <summary>
    /// "Shift dates" (settings schema 149, #2094): the dates of many photos moved at once, set from the first photo's
    /// time or told in another time zone, written with ExifTool, the picture untouched. In the palette only, after
    /// Upscale.
    /// </summary>
    public static List<Preset> ShiftDatesPresets() =>
    [
        new()
        {
            Id = ShiftDatesId, NameKey = "preset.shift_dates", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.ShiftDatesTool, Output = { FileNamePattern = "{name}_shifted" },
        },
    ];

    /// <summary>Id of the built-in "Cover art" tool (settings schema 165): on the back of the audio donut.</summary>
    public const string CoverArtId = "tool-cover-art";

    /// <summary>The "Web page slices" group (#1701): six aspect ratios of PNG tiles from a saved page or tall picture.</summary>
    public const string ImageSlicesGroupId = "group-image-slices";

    /// <summary>
    /// "Cover art" (settings schema 165, #2260): replaces or removes the cover picture of MP3, M4A and FLAC files
    /// without touching the rest of the file. After Shift dates in the library, and on the back of the audio donut
    /// after "Merge audio".
    /// </summary>
    public static List<Preset> CoverArtPresets() =>
    [
        new()
        {
            Id = CoverArtId, NameKey = "preset.cover_art", TargetFormat = SameAsSource,
            Kind = PresetKind.Tool, Tool = Preset.CoverArtTool, Output = { FileNamePattern = "{name}_cover" },
        },
    ];

    /// <summary>
    /// "Trim transparent borders" (issue #332, added in settings schema 33): a copy cropped to the visible pixels, in the
    /// same format. On the images donut's back face after "Remove background".
    /// </summary>
    public static List<Preset> TrimPresets() =>
    [
        new()
        {
            Id = "trim-transparent", NameKey = "preset.trim_transparent", TargetFormat = SameAsSource,
            Image = { TrimTransparent = true }, Output = { FileNamePattern = "{name}_trimmed" },
        },
    ];

    /// <summary>
    /// Everyday tools (added in settings schema 37): smaller copies of images, videos and audio, a video of photos,
    /// a video's sound as M4A, videos or audio files joined into one, and a copy without metadata. On the back faces
    /// of the images, PDF, video and audio donuts where they have room.
    /// </summary>
    public static List<Preset> MediaToolPresets() =>
    [
        new()
        {
            // Quality 75 like most photo apps' "smaller"; a JPEG saved below it stays at its own quality. The four
            // "Compress" presets ask for the level on each drop (#1353): in a new install only, an existing library
            // keeps them as they are.
            Id = "compress-image", NameKey = "preset.compress_image", TargetFormat = SameAsSource, AskCompression = true,
            Image = { Quality = 75, MaxCompression = true, TiffCompression = TiffCompression.Zip },
            Output = { FileNamePattern = "{name}_compressed", OnlyIfSmaller = true },
        },
        new()
        {
            // H.264 at the Small quality, at most 1080p: plays everywhere, a fraction of a phone video's size.
            Id = "compress-video", NameKey = "preset.compress_video", TargetFormat = "mp4", AskCompression = true,
            Media = { Quality = MediaQuality.Small, MaxHeight = 1080 }, Output = { FileNamePattern = "{name}_compressed", OnlyIfSmaller = true },
        },
        new()
        {
            Id = "video-from-images", NameKey = "preset.video_from_images", TargetFormat = "mp4",
            Media = { Slideshow = true }, Output = { FileNamePattern = "{name}_video" },
        },
        new()
        {
            Id = "extract-audio", NameKey = "preset.extract_audio", TargetFormat = "m4a",
            Media = { CopyAudioWhenPossible = true },
        },
        new()
        {
            Id = "merge-videos", NameKey = "preset.merge_videos", TargetFormat = "mp4",
            Media = { JoinIntoOne = true }, Output = { FileNamePattern = "{name}_merged" },
        },
        new()
        {
            // AAC at the Small quality: 128 kbit/s for stereo.
            Id = "compress-audio", NameKey = "preset.compress_audio", TargetFormat = "m4a", AskCompression = true,
            Media = { Quality = MediaQuality.Small }, Output = { FileNamePattern = "{name}_compressed", OnlyIfSmaller = true },
        },
        new()
        {
            Id = "merge-audio", NameKey = "preset.merge_audio", TargetFormat = "m4a",
            Media = { JoinIntoOne = true }, Output = { FileNamePattern = "{name}_merged" },
        },
        new()
        {
            // Everything goes, the colour profile too; the preset editor can keep it. File dates are new ones.
            Id = "remove-metadata", NameKey = "preset.remove_metadata", TargetFormat = SameAsSource,
            Image = { Quality = 90, KeepMetadata = false, KeepColorProfile = false, KeepSourceQuality = true },
            Pdf = { RemoveMetadata = true }, Media = { RemoveMetadata = true },
            Output = { FileNamePattern = "{name}_clean" },
        },
    ];

    /// <summary>
    /// "Frames to video" (#2033, added in settings schema 118): numbered image sequences grouped by folder, prefix and
    /// extension, sorted numerically and encoded at a fixed frame rate (25 fps by default). On no donut, in the palette.
    /// </summary>
    public static List<Preset> FrameSequencePresets() =>
    [
        new()
        {
            Id = FramesToVideoId, NameKey = "preset.frames_to_video", TargetFormat = "mp4",
            Media = { FrameSequence = true },
        },
    ];

    /// <summary>
    /// "Picture + audio to video" (#2562, added in settings schema 166): one picture and one audio file combined into
    /// one MP4 video matching the audio's length. On the front of the mixed donut for new installs; existing libraries
    /// receive it in the palette only.
    /// </summary>
    public static List<Preset> PictureAudioVideoPresets() =>
    [
        new()
        {
            Id = PictureAudioVideoId, NameKey = "preset.picture_audio_video", TargetFormat = "mp4",
            Media = { PictureAudioVideo = true },
        },
    ];

    /// <summary>
    /// "Merge images" (issue #645, added in settings schema 53): the dropped pictures, in the order set in the merge
    /// order window, as one image, one under another or side by side, in the first picture's format. Quality 90 as the
    /// JPG preset. On the back of the images donut next to "Merge PDF", where it took the slot of "GIF".
    /// </summary>
    public static List<Preset> MergeImagesPresets() =>
    [
        new()
        {
            Id = "merge-images", NameKey = "preset.merge_images", TargetFormat = SameAsSource,
            Image = { JoinIntoOne = true, Quality = 90 }, Output = { FileNamePattern = "{name}_merged" },
        },
    ];

    /// <summary>
    /// "Compress PDF": pictures at 150 dpi, the rest compressed losslessly (added in settings schema 20). On no default
    /// donut, the PDF donut is full: users add it in Settings → Toolbar.
    /// </summary>
    public static List<Preset> PdfCompressionPresets() =>
    [
        new()
        {
            Id = "compress-pdf", NameKey = "preset.compress_pdf", TargetFormat = "pdf", AskCompression = true,
            Pdf = { Compression = PdfCompression.Ebook }, Output = { FileNamePattern = "{name}_compressed" },
        },
    ];

    /// <summary>
    /// "Searchable PDF": scans and pictures with their text recognized by Tesseract (added in settings schema 40). On no
    /// donut, like "Compress PDF".
    /// </summary>
    public static List<Preset> OcrPresets() =>
    [
        new()
        {
            Id = "searchable-pdf", NameKey = "preset.searchable_pdf", TargetFormat = "pdf",
            Pdf = { Ocr = true }, Output = { FileNamePattern = "{name}_searchable" },
        },
    ];

    /// <summary>
    /// "Clean scan" (#1512, added in settings schema 116): photos of paper pages straightened, trimmed and evened out,
    /// in grey, merged into one PDF like "Merge PDF". A4 at 200 dpi at most, JPEG 80, on A4 pages (each its own way up)
    /// rather than at the photo's own 72 or 96 dpi. On no donut, after "PDF/A".
    /// </summary>
    public static List<Preset> CleanScanPresets() =>
    [
        new()
        {
            Id = "clean-scan", NameKey = "preset.clean_scan", TargetFormat = "pdf",
            Image = { CleanScan = CleanScanMode.Grey, Resize = ResizeMode.LongEdge, LongEdge = 2339, Quality = 80, Dpi = 200 },
            Pdf = { MergeIntoSingle = true, PageSize = PdfPageSize.A4 }, Output = { FileNamePattern = "{name}_scan" },
        },
    ];

    /// <summary>
    /// "Flatten PDF" (#2140, added in settings schema 138): the annotations and form fields a PDF shows drawn into its
    /// pages. On no donut, after "Clean scan".
    /// </summary>
    public static List<Preset> FlattenPdfPresets() =>
    [
        new()
        {
            Id = FlattenPdfId, NameKey = "preset.flatten_pdf", TargetFormat = "pdf",
            Pdf = { Flatten = true }, Output = { FileNamePattern = "{name}_flat" },
        },
    ];

    /// <summary>
    /// "Rasterize PDF" (#2417, added in settings schema 147): every page drawn into one picture and the pictures
    /// written into a new PDF, so the text layer, the annotations and the form fields aren't there any more. On no
    /// donut, like "Flatten PDF".
    /// </summary>
    public static List<Preset> RasterizePdfPresets() =>
    [
        new()
        {
            Id = RasterizePdfId, NameKey = "preset.rasterize_pdf", TargetFormat = "pdf",
            Pdf = { Rasterize = true }, Output = { FileNamePattern = "{name}_raster" },
        },
    ];

    /// <summary>
    /// "Clean up PDF" (#2091, added in settings schema 148): the document information, XMP, attachments, scripts and
    /// actions, links, comments, form values and earlier saved versions of a PDF taken out, and the copy checked before
    /// it is written. On no donut, after "Flatten PDF".
    /// </summary>
    public static List<Preset> CleanUpPdfPresets() =>
    [
        new()
        {
            Id = CleanUpPdfId, NameKey = "preset.clean_up_pdf", TargetFormat = "pdf",
            Pdf = { CleanUp = true }, Output = { FileNamePattern = "{name}_clean" },
        },
    ];

    /// <summary>
    /// "PDF/A": a PDF, or a document converted to PDF, as PDF/A-2b (added in settings schema 80). LibreOffice writes it
    /// itself; any other PDF is rewritten by Ghostscript. On no donut, like "Compress PDF".
    /// </summary>
    public static List<Preset> PdfAPresets() =>
    [
        new()
        {
            Id = PdfAId, NameKey = "preset.pdf_a", TargetFormat = "pdf",
            Document = { PdfA = true }, Output = { FileNamePattern = "{name}_pdfa" },
        },
    ];

    /// <summary>
    /// PDF → PowerPoint with a picture of each page on its own slide (added in settings schema 18). JPEG at 90 like the
    /// JPG preset; the render DPI is the PDF default (150), which the converter never goes below.
    /// </summary>
    public static List<Preset> PdfSlidesPresets() =>
    [
        new() { Id = "pdf-slides", NameKey = "preset.pdf_slides", TargetFormat = "pptx", Image = { Quality = 90 } },
    ];

    /// <summary>
    /// Every frame of a video as PNG or JPG pictures in a folder (added in settings schema 19), on no donut: a long
    /// video gives thousands of files, so users add them in Settings → Toolbar.
    /// </summary>
    public static List<Preset> FramePresets() =>
    [
        new() { Id = "extract-frames-png", NameKey = "preset.extract_frames_png", TargetFormat = "png", Media = { SaveEveryFrame = true } },
        new() { Id = "extract-frames-jpg", NameKey = "preset.extract_frames_jpg", TargetFormat = "jpg", Media = { SaveEveryFrame = true } },
    ];

    /// <summary>Raster → SVG tracing, in colour and as black line art (added in settings schema 16).</summary>
    public static List<Preset> TracePresets() =>
    [
        new() { Id = "trace-svg", NameKey = "preset.trace_svg", TargetFormat = "svg" },
        new()
        {
            Id = "trace-line-art", NameKey = "preset.trace_line_art", TargetFormat = "svg",
            Trace = { Mode = TracingMode.BlackAndWhite },
        },
    ];

    /// <summary>
    /// HEVC / AV1 video, ALAC and the subtitle targets (added in settings schema 11, see SettingsMigrations).
    /// </summary>
    public static List<Preset> CodecAndSubtitlePresets() =>
    [
        // Video codecs and lossless audio
        new()
        {
            Id = "mp4-hevc", Name = "MP4 HEVC", TargetFormat = "mp4",
            Media = { VideoCodec = VideoCodec.Hevc }, Output = { FileNamePattern = "{name}_hevc" },
        },
        new()
        {
            Id = "mp4-av1", Name = "MP4 AV1", TargetFormat = "mp4",
            Media = { VideoCodec = VideoCodec.Av1 }, Output = { FileNamePattern = "{name}_av1" },
        },
        new() { Id = "to-alac", Name = "ALAC", TargetFormat = "m4a", Media = { AudioCodec = AudioCodec.Alac } },

        // Subtitles; on the video donut, SRT takes the first text subtitle track out of the video.
        new() { Id = "extract-subtitles", NameKey = "preset.extract_subtitles", TargetFormat = "srt" },
        // AI Captions: transcribes speech in video and audio to SRT subtitles using Whisper AI.
        new()
        {
            Id = "caption-video", NameKey = "preset.caption_video", TargetFormat = "srt",
            Media = { Caption = true },
        },
        new() { Id = "to-srt", Name = "SRT", TargetFormat = "srt" },
        new() { Id = "to-vtt", Name = "WebVTT", TargetFormat = "vtt" },
        new() { Id = "to-ass", Name = "ASS", TargetFormat = "ass" },
        new() { Id = "to-smi", Name = "SAMI", TargetFormat = "smi" },
        new() { Id = "to-lrc", Name = "LRC", TargetFormat = "lrc" },
        new() { Id = "to-ttml", Name = "TTML", TargetFormat = "ttml" },
    ];

    /// <summary>HWP as a target, through HWPX (added in settings schema 7, see SettingsMigrations).</summary>
    public static List<Preset> HwpPresets() =>
    [
        new() { Id = "to-hwp", Name = "HWP", TargetFormat = "hwp" },
    ];

    /// <summary>Spreadsheet targets (added in settings schema 5, see SettingsMigrations).</summary>
    public static List<Preset> SpreadsheetPresets() =>
    [
        new() { Id = "to-xlsx", Name = "XLSX", TargetFormat = "xlsx" },
        new() { Id = "to-csv", Name = "CSV", TargetFormat = "csv" },
    ];

    /// <summary>3D model targets (added in settings schema 15, see SettingsMigrations). glTF is on no donut: GLB is the same in one file.</summary>
    public static List<Preset> ModelPresets() =>
    [
        new() { Id = "to-glb", Name = "GLB", TargetFormat = "glb" },
        new() { Id = "to-stl", Name = "STL", TargetFormat = "stl" },
        new() { Id = "to-obj", Name = "OBJ", TargetFormat = "obj" },
        new() { Id = "to-3mf", Name = "3MF", TargetFormat = "3mf" },
        new() { Id = "to-ply", Name = "PLY", TargetFormat = "ply" },
        new() { Id = "to-gltf", Name = "glTF", TargetFormat = "gltf" },
    ];

    /// <summary>
    /// Studiomdl data for Source engine models (#1526, added to the library in settings schema 100): in the palette only,
    /// after glTF, in the Games field (off in a new install). "QC + SMD" decompiles a model into the folder studiomdl
    /// builds it from (settings schema 101); only a .mdl can take it.
    /// </summary>
    public static List<Preset> SourceModelPresets() =>
    [
        new() { Id = "to-smd", Name = "SMD", TargetFormat = "smd" },
        new() { Id = DecompileModelId, Name = "QC + SMD", TargetFormat = FormatRegistry.Folder },
    ];

    /// <summary>The preset that decompiles a Source engine model (.mdl) into its QC and SMDs.</summary>
    public const string DecompileModelId = "decompile-mdl";

    /// <summary>
    /// Geospatial vector targets (added in settings schema 25, see SettingsMigrations). CSV, the sixth slice of the
    /// donut, is the spreadsheet preset. KMZ is a KML in a ZIP and is on no donut.
    /// </summary>
    public static List<Preset> GeoPresets() =>
    [
        new() { Id = "to-geojson", Name = "GeoJSON", TargetFormat = "geojson" },
        new() { Id = "to-shp", Name = "Shapefile", TargetFormat = "shp" },
        new() { Id = "to-kml", Name = "KML", TargetFormat = "kml" },
        new() { Id = "to-gpx", Name = "GPX", TargetFormat = "gpx" },
        new() { Id = "to-kmz", Name = "KMZ", TargetFormat = "kmz" },
    ];

    /// <summary>
    /// Geospatial raster presets (#155): colour-mapped PNG previews (added in settings schema 107) and GeoTIFF band
    /// splitting / stacking (added in settings schema 115). In the palette only, after the geospatial vector presets,
    /// in the Maps field (off in a new install).
    /// </summary>
    public static List<Preset> GeoRasterPresets() =>
    [
        new()
        {
            Id = "geo-colours-terrain", NameKey = "preset.geo_colours_terrain", TargetFormat = "png",
            Image = { RasterColours = RasterColours.Terrain }, Output = { FileNamePattern = "{name}_colours" },
        },
        new()
        {
            Id = "geo-colours-viridis", NameKey = "preset.geo_colours_viridis", TargetFormat = "png",
            Image = { RasterColours = RasterColours.Viridis }, Output = { FileNamePattern = "{name}_colours" },
        },
        new()
        {
            Id = "geo-split-bands", NameKey = "preset.geo_split_bands", TargetFormat = "tiff",
            Image = { RasterBands = RasterBands.Split }, Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}" },
        },
        new()
        {
            Id = "geo-stack-bands", NameKey = "preset.geo_stack_bands", TargetFormat = "tiff",
            Image = { RasterBands = RasterBands.Stack }, Output = { FileNamePattern = "{name}_stacked" },
        },
    ];

    /// <summary>
    /// Targets of the formats added in settings schema 6: images, vector, office, e-books, video, audio, archives,
    /// CAD and fonts (see SettingsMigrations).
    /// </summary>
    public static List<Preset> CatalogPresets() =>
    [
        // Images and vector graphics
        new() { Id = "to-jxl", Name = "JPEG XL", TargetFormat = "jxl", Image = { Quality = 85 } },
        new() { Id = "to-psd", Name = "PSD", TargetFormat = "psd" },
        new() { Id = "to-tga", Name = "TGA", TargetFormat = "tga" },
        new() { Id = "to-icns", Name = "ICNS", TargetFormat = "icns" },
        new() { Id = "to-svg", Name = "SVG", TargetFormat = "svg" },
        new() { Id = "to-eps", Name = "EPS", TargetFormat = "eps" },

        // Office and text
        new() { Id = "to-ods", Name = "ODS", TargetFormat = "ods" },
        new() { Id = "to-pptx", Name = "PPTX", TargetFormat = "pptx" },
        new() { Id = "to-odp", Name = "ODP", TargetFormat = "odp" },

        // E-books
        new() { Id = "to-epub", Name = "EPUB", TargetFormat = "epub" },
        new() { Id = "to-mobi", Name = "MOBI", TargetFormat = "mobi" },
        new() { Id = "to-azw3", Name = "AZW3", TargetFormat = "azw3" },
        new() { Id = "to-kepub", Name = "KEPUB", TargetFormat = "kepub" },
        new() { Id = "to-fb2", Name = "FB2", TargetFormat = "fb2" },
        new() { Id = "to-cbz", Name = "CBZ", TargetFormat = "cbz" },
        // A RAR of pictures copied as a CBR (#1482, added to the library in settings schema 106); in the palette only.
        new() { Id = "to-cbr", Name = "CBR", TargetFormat = "cbr" },

        // Video
        new() { Id = "to-mp4", Name = "MP4", TargetFormat = "mp4" },
        new()
        {
            Id = "mp4-720", Name = "MP4 720p", TargetFormat = "mp4",
            Media = { MaxHeight = 720, Quality = MediaQuality.Small }, Output = { FileNamePattern = "{name}_720p" },
        },
        new() { Id = "to-webm", Name = "WEBM", TargetFormat = "webm" },
        new() { Id = "to-mov", Name = "MOV", TargetFormat = "mov" },
        new() { Id = "to-mkv", Name = "MKV", TargetFormat = "mkv" },
        new() { Id = "to-avi", Name = "AVI", TargetFormat = "avi" },

        // Audio
        new() { Id = "to-mp3", Name = "MP3", TargetFormat = "mp3" },
        new()
        {
            Id = "mp3-128", Name = "MP3 128k", TargetFormat = "mp3",
            Media = { AudioBitrateKbps = 128 }, Output = { FileNamePattern = "{name}_128k" },
        },
        new() { Id = "to-m4a", Name = "M4A", TargetFormat = "m4a" },
        new() { Id = "to-wav", Name = "WAV", TargetFormat = "wav" },
        new() { Id = "to-flac", Name = "FLAC", TargetFormat = "flac" },
        new() { Id = "to-ogg", Name = "OGG", TargetFormat = "ogg" },
        new() { Id = "to-opus", Name = "OPUS", TargetFormat = "opus" },
        new() { Id = "to-aac", Name = "AAC", TargetFormat = "aac" },
        new()
        {
            Id = RingtoneId, NameKey = "preset.iphone_ringtone", TargetFormat = "m4r",
            Media = { RingtoneStart = 0, RingtoneLength = MediaOptions.DefaultRingtoneLength, AskRingtonePart = true },
        },
        // Sheet music notation from MIDI (#382, added to the library in settings schema 136): in the palette only, in
        // the Pro audio field (off in a new install).
        new() { Id = "to-musicxml", Name = "MusicXML", TargetFormat = "musicxml" },
        // MIDI from MusicXML or compressed MXL (#2236): palette only, in the Pro audio field.
        new() { Id = "to-mid", Name = "MIDI", TargetFormat = "mid" },

        // Archives
        new() { Id = "to-iso", NameKey = "preset.iso_image", TargetFormat = "iso" },
        new() { Id = "to-zip", Name = "ZIP", TargetFormat = "zip" },
        new() { Id = "to-7z", Name = "7Z", TargetFormat = "7z" },
        new() { Id = "to-tgz", Name = "TAR.GZ", TargetFormat = "tgz" },
        new() { Id = "to-tar", Name = "TAR", TargetFormat = "tar" },
        .. GamePackPresets(),
        new() { Id = "extract", NameKey = "preset.extract", TargetFormat = FormatRegistry.Folder },
        new()
        {
            Id = "zip-all", NameKey = "preset.zip_all", TargetFormat = "zip",
            Archive = { CombineIntoOne = true }, Output = { FileNamePattern = "{name}_files" },
        },

        // CAD
        new() { Id = "to-dxf", Name = "DXF", TargetFormat = "dxf" },
        new() { Id = "to-dwg", Name = "DWG", TargetFormat = "dwg" },

        // Fonts
        new() { Id = "to-ttf", Name = "TTF", TargetFormat = "ttf" },
        new() { Id = "to-otf", Name = "OTF", TargetFormat = "otf" },
        new() { Id = "to-woff", Name = "WOFF", TargetFormat = "woff" },
        new() { Id = "to-woff2", Name = "WOFF2", TargetFormat = "woff2" },
        new() { Id = "to-eot", Name = "EOT", TargetFormat = "eot" },
    ];

    /// <summary>
    /// "Web page slices" (#1701, settings schema 168): six PNG presets that cut a saved web page or tall picture into
    /// same-ratio tiles, padding the last with white, plus the group that fans them out on a donut. All six keep their
    /// own options per preset, so each ratio keeps its own background, limit, overlap and scale. In the palette only on
    /// existing libraries; a new install can place the group on any donut (web pages, images, PDF).
    /// </summary>
    public static List<Preset> ImageSlicesPresets() =>
    [
        .. ImageSlicesOptions.Ratios.Select(ratio =>
        {
            var id = ratio.Replace('.', '-').Replace(':', '-');
            return new Preset
            {
                Id = $"slice-{id}",
                NameKey = $"preset.slice_{id.Replace('-', '_')}",
                ShortName = ratio,
                Icon = "filmstrip",
                TargetFormat = "png",
                Image = { Slices = new ImageSlicesOptions { Ratio = ratio } },
                Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}_slices" },
            };
        }),
        new()
        {
            Id = ImageSlicesGroupId, NameKey = "preset.group_image_slices", TargetFormat = Preset.GroupTarget,
            Kind = PresetKind.Group, Icon = "filmstrip",
            SubPresetIds = ImageSlicesOptions.Ratios.Select(ratio => $"slice-{ratio.Replace('.', '-').Replace(':', '-')}").ToList(),
        },
    ];

    /// <summary>
    /// Rotate and flip presets, and the two groups that fan them out on the donut (added in settings schema 17). On no
    /// default donut: users add "Rotate" / "Flip" (or single presets) in Settings → Toolbar.
    /// </summary>
    public static List<Preset> ImageToolPresets() =>
    [
        Tool("rotate-left", "preset.rotate_left", "{name}_left", i => i.Rotation = ImageRotation.Left90),
        Tool("rotate-right", "preset.rotate_right", "{name}_right", i => i.Rotation = ImageRotation.Right90),
        Tool("rotate-180", "preset.rotate_180", "{name}_180", i => i.Rotation = ImageRotation.Rotate180),
        Tool("flip-horizontal", "preset.flip_horizontal", "{name}_mirrored", i => i.Flip = ImageFlip.Horizontal),
        Tool("flip-vertical", "preset.flip_vertical", "{name}_flipped", i => i.Flip = ImageFlip.Vertical),
        new()
        {
            Id = "rotate", NameKey = "preset.group_rotate", TargetFormat = Preset.GroupTarget, Kind = PresetKind.Group,
            SubPresetIds = ["rotate-left", "rotate-right", "rotate-180"],
        },
        new()
        {
            Id = "flip", NameKey = "preset.group_flip", TargetFormat = Preset.GroupTarget, Kind = PresetKind.Group,
            SubPresetIds = ["flip-horizontal", "flip-vertical"],
        },
    ];

    /// <summary>
    /// A rotate / flip preset. A JPG (or WEBP, AVIF) is encoded again when it turns: at 95 rather than the usual 90, so
    /// turning a good photo doesn't visibly cost it quality.
    /// </summary>
    private static Preset Tool(string id, string nameKey, string pattern, Action<ImageOptions> set)
    {
        var preset = new Preset
        {
            Id = id,
            NameKey = nameKey,
            TargetFormat = SameAsSource,
            Image = { Quality = 95 },
            Output = { FileNamePattern = pattern },
        };
        set(preset.Image);
        return preset;
    }

    /// <summary>
    /// Structured data and contacts targets (added in settings schema 14, see SettingsMigrations). EML is for Outlook
    /// MSG files; vCard and iCalendar are on the back of the spreadsheets donut.
    /// </summary>
    public static List<Preset> DataPresets() =>
    [
        new() { Id = "to-json", Name = "JSON", TargetFormat = "json" },
        new() { Id = "to-yaml", Name = "YAML", TargetFormat = "yaml" },
        new() { Id = "to-toml", Name = "TOML", TargetFormat = "toml" },
        new() { Id = "to-xml", Name = "XML", TargetFormat = "xml" },
        new() { Id = "to-eml", Name = "EML", TargetFormat = "eml" },
        new() { Id = "to-vcf", Name = "vCard", TargetFormat = "vcf" },
        new() { Id = "to-ics", Name = "iCalendar", TargetFormat = "ics" },
    ];

    /// <summary>
    /// Sequence alignment targets (#1798): in the palette only, after the data presets, in the Science & medical field
    /// (off in a new install). No donut slice converts from an alignment, so these are the way from one to another.
    /// </summary>
    public static List<Preset> SequenceAlignmentPresets() =>
    [
        new() { Id = "to-fasta", Name = "FASTA", TargetFormat = "fasta" },
        new() { Id = "to-phy", Name = "PHYLIP", TargetFormat = "phy" },
        new() { Id = "to-nex", Name = "NEXUS", TargetFormat = "nex" },
    ];

    /// <summary>
    /// Final Cut Pro 7 XML target (#588, added in settings schema 135): in the palette only, in the Video production &amp;
    /// broadcast field (off in a new install). Turns FCPXML timelines into the .xml Premiere Pro and DaVinci Resolve import.
    /// </summary>
    public static List<Preset> TimelinePresets() =>
    [
        new() { Id = "to-fcp7xml", Name = "FCP7 XML", TargetFormat = "fcp7xml" },
    ];

    /// <summary>
    /// Creates the defaults for new libraries and explicit resets: conversions on the front, tools first on the
    /// back, then less common conversions when there is room. Each face holds at most eight slices. Every donut of
    /// <see cref="ProfilesSchema58"/> needs its layout here; a donut added later is added in this method, not to
    /// <see cref="ProfilesSchema58"/>.
    /// </summary>
    public static List<ToolbarProfile> CreateProfiles()
    {
        var profiles = ProfilesSchema58();
        foreach (var profile in profiles)
        {
            (List<string> Front, List<string> Back) layout = profile.Id switch
            {
                "images" => (["to-png", "to-jpg", "to-webp", "to-gif", "to-pdf", "merge-pdf", "trace-svg"],
                    ["tool-crop", "rotate", "remove-background", "merge-images", "compress-image", "half-size", "tool-image-edit", "zip-all"]),
                "pdf" => (["to-png", "to-jpg", "to-docx", "to-xlsx", "pdf-slides", "to-txt", "to-hwpx", "to-hwp"],
                    ["pdf-edit", "pdf-split", "merge-pdf", "compress-pdf", "remove-metadata", "to-tiff", "to-html", "zip-all"]),
                "office" => (["to-pdf", "to-hwpx", "to-hwp", "to-docx", "to-txt", "to-png", "merge-pdf"],
                    ["translate", "to-md", "pdf-long-image", "zip-all"]),
                "spreadsheets" => (["to-pdf", "to-xlsx", "to-csv", "to-hwpx", "to-hwp", "merge-pdf"],
                    ["tool-sheet-studio", "to-docx", "to-vcf", "to-ics", "zip-all"]),
                "presentations" => (["to-pdf", "to-png", "to-jpg", "to-pptx", "to-hwpx", "to-hwp", "merge-pdf"],
                    ["to-odp", "pdf-long-image", "to-docx", "zip-all"]),
                "hwp" => (["to-pdf", "to-docx", "to-hwpx", "to-hwp", "to-png", "to-txt", "merge-pdf"],
                    ["to-html", "to-odt", "pdf-long-image", "zip-all"]),
                "text" => (["to-pdf", "to-hwpx", "to-hwp", "to-docx", "to-html", "to-txt"],
                    ["translate", "to-md", "to-odt", "merge-pdf", "zip-all"]),
                "ebooks" => (["to-pdf", "to-epub", "to-docx", "to-txt", "to-azw3", "to-kepub"], ["translate", "to-md", "zip-all"]),
                // Every frame as pictures stays behind a flip: a missed front slice must not create thousands of files.
                "video" => (["to-mp4", "mp4-720", "to-mov", "to-gif", "to-mp3", "caption-video"],
                    ["tool-clip", "crop-video", "compress-video", "merge-videos", "remove-metadata", "mp4-av1", "extract-frames-png", "zip-all"]),
                "audio" => (["to-mp3", "mp3-128", "to-m4a", "to-wav", "caption-video"],
                    ["compress-audio", "merge-audio", CoverArtId, "remove-metadata", "to-alac", "zip-all"]),
                "subtitles" => (["to-srt", "to-vtt"], ["zip-all"]),
                "vector" => (["to-png", "to-pdf", "to-svg", "to-jpg", "to-webp"], ["to-tiff", "to-ico", "to-icns", "to-dxf", "zip-all"]),
                "archives" => (["extract", "zip-all", "to-zip", "to-7z"], []),
                "cad" => (["to-pdf", "to-png", "to-svg", "to-dxf", "to-dwg"], ["to-jpg", "merge-pdf", "zip-all"]),
                "fonts" => (["to-woff2", "to-woff", "to-ttf", "to-otf"], ["zip-all"]),
                "data" => (["to-json", "to-yaml", "to-xml", "to-csv", "to-xlsx"], ["to-ods", "to-html", "to-md", "zip-all"]),
                "models" => (["to-glb", "to-stl", "to-obj", "to-3mf", "to-png"], ["zip-all"]),
                "geo" => (["to-geojson", "to-shp", "to-kml", "to-csv", "to-gpx"], ["zip-all"]),
                "mixed" => (["to-pdf", "merge-pdf", "zip-all", "to-png", "to-txt", PictureAudioVideoId], ["to-jpg", "to-docx"]),
                _ => throw new InvalidOperationException(
                    $"The donut \"{profile.Id}\" of ProfilesSchema58() has no new-install layout here. " +
                    "A donut added later goes into CreateProfiles(), not into ProfilesSchema58()."),
            };
            (profile.PresetIds, profile.BackPresetIds) = layout;
        }
        // Embroidery designs get their own donut, before the vector one, which gives up their extensions to it.
        var embroidery = new ToolbarProfile
        {
            Id = "embroidery",
            NameKey = "profile.embroidery",
            Extensions =
            [
                "dst", "jef", "pes", "10o", "101", "a100", "100", "bro", "csd", "dsb", "dsz",
                "emd", "exp", "exy", "e00", "e01", "e02", "fxy", "f00", "f01", "f02", "gt",
                "hus", "inb", "iqp", "jef+", "ksm", "m3", "max", "mit", "new", "pcq", "pcm",
                "pcs", "pec", "phb", "phc", "pmu", "pum", "sew", "sef", "shv", "sst", "stc",
                "stx", "tbf", "u01", "u00", "u02", "vip", "vp3", "vp4", "xxx", "z01",
                "zhs", "zxy", "z00", "z02",
            ],
            PresetIds = ["to-dst", "to-jef", "to-pes", EmbroideryGroupId, "to-png", "to-pdf", "to-svg"],
            BackPresetIds = ["to-jpg", "to-webp", "to-tiff", "to-dxf", "zip-all"],
        };
        var vectorAt = profiles.FindIndex(p => p.Id == "vector");
        profiles[vectorAt].Extensions.RemoveAll(e => embroidery.Extensions.Contains(e, StringComparer.OrdinalIgnoreCase));
        profiles.Insert(vectorAt, embroidery);
        var folders = new ToolbarProfile
        {
            Id = "folders",
            NameKey = "profile.folders",
            Extensions = [],
            PresetIds = ["to-iso", "to-zip", "zip-all"],
            BackPresetIds = [],
        };
        profiles.Insert(profiles.FindIndex(p => p.Id == "archives") + 1, folders);
        return profiles;
    }

    /// <summary>
    /// The schema 58 layout before the default-slot cleanup. Migrations and old bundles keep these faces, including
    /// the individual profile factories below; changing new-install defaults must not change an existing library.
    /// </summary>
    public static List<ToolbarProfile> ProfilesSchema58() =>
    [
        new()
        {
            Id = "images", NameKey = "profile.images",
            Extensions = ExtensionsOf(FormatCategory.Image),
            PresetIds = ["to-png", "to-jpg", "to-webp", "to-pdf", "trace-svg", "trace-line-art", "to-tiff", "to-bmp", "to-ico", "half-size",
                "tool-image-edit", "tool-hide"],
            // Full (ToolbarProfile.MaxSlices): "Extract Live Photo video" stays in the library, on no donut, and "GIF"
            // since "Merge images" took its slot (settings schema 53): a still picture as GIF is the least wanted here.
            BackPresetIds = ["tool-crop", "rotate", "flip", "remove-background", "trim-transparent", "grayscale", "to-avif", "merge-images",
                "merge-pdf", "compress-image", "remove-metadata", "zip-all"],
        },
        new()
        {
            Id = "pdf", NameKey = "profile.pdf",
            Extensions = ["pdf"],
            PresetIds = [.. PdfDonut],
            BackPresetIds = ["pdf-edit", "compress-pdf", "to-webp", "to-tiff", "to-html", "to-odt", "to-rtf", "to-azw3", "to-cbz", "remove-metadata", "zip-all"],
        },
        new()
        {
            Id = "office", NameKey = "profile.office",
            Extensions = ExtensionsOf(FormatCategory.Document),
            PresetIds = ["to-pdf", "to-hwpx", "to-hwp", "to-docx", "to-odt", "to-txt", "to-html", "to-epub", "to-png", "merge-pdf"],
            BackPresetIds = ["translate", "to-md", "to-rtf", "to-jpg", "pdf-long-image", "to-azw3", "to-kepub", "zip-all"],
        },
        SpreadsheetProfile(),
        PresentationProfile(),
        new()
        {
            Id = "hwp", NameKey = "profile.hwp",
            Extensions = ["hwp", "hwpx"],
            PresetIds = ["to-pdf", "to-docx", "to-hwpx", "to-hwp", "to-png", "to-jpg", "to-txt", "to-md", "to-epub", "merge-pdf"],
            BackPresetIds = ["to-html", "to-odt", "to-rtf", "pdf-long-image", "to-azw3", "zip-all"],
        },
        TextProfile(),
        .. WithSubtitleProfile(CatalogProfiles()),
        DataProfile(),
        ModelProfile(),
        GeoProfile(),
        new()
        {
            Id = "mixed", NameKey = "profile.mixed", IsFallback = true,
            PresetIds = ["to-pdf", "merge-pdf", "zip-all", "to-png", "to-txt"],
            BackPresetIds = ["to-jpg", "to-webp", "to-docx", "to-md", "to-html", "compress-pdf"],
        },
    ];

    /// <summary>
    /// The PDF donut. Settings schema 18 put "PPTX (slides)" after DOCX in place of TIFF (a donut holds 12 slices); TIFF
    /// stays a preset to add in Settings → Toolbar.
    /// </summary>
    public static readonly IReadOnlyList<string> PdfDonut =
        ["to-png", "to-jpg", "pdf-long-image", "to-docx", "pdf-slides", "to-txt", "to-md", "to-epub", "to-hwpx", "to-hwp", "pdf-split", "merge-pdf"];

    /// <summary>The PDF donut of settings schema 9 to 17, which schema 18 replaces when the user never changed it.</summary>
    public static readonly IReadOnlyList<string> PdfDonutBefore18 =
        ["to-png", "to-jpg", "pdf-long-image", "to-docx", "to-txt", "to-md", "to-epub", "to-hwpx", "to-hwp", "to-tiff", "pdf-split", "merge-pdf"];

    /// <summary>Excel, OpenDocument, CSV and jamovi OMV sheets (split from "office" in settings schema 5; OMV in schema 112; XLSB in schema 119).</summary>
    public static ToolbarProfile SpreadsheetProfile() => new()
    {
        Id = "spreadsheets",
        NameKey = "profile.spreadsheets",
        Extensions = ExtensionsOf(FormatCategory.Spreadsheet),
        PresetIds = ["to-pdf", "to-xlsx", "to-csv", "to-json", "to-ods", "to-hwpx", "to-hwp", "to-html", "merge-pdf"],
        BackPresetIds = ["tool-sheet-studio", "to-docx", "to-md", "to-txt", "to-yaml", "to-xml", "to-vcf", "to-ics", "to-png", "zip-all"],
    };

    /// <summary>PowerPoint and OpenDocument slides (split from "office" in settings schema 5).</summary>
    public static ToolbarProfile PresentationProfile() => new()
    {
        Id = "presentations",
        NameKey = "profile.presentations",
        Extensions = ExtensionsOf(FormatCategory.Presentation),
        PresetIds = ["to-pdf", "to-png", "to-jpg", "to-pptx", "to-hwpx", "to-hwp", "merge-pdf"],
        BackPresetIds = ["to-odp", "to-webp", "pdf-long-image", "to-docx", "to-txt", "to-md", "to-html", "zip-all"],
    };

    /// <summary>Markdown, plain text and HTML (added in settings schema 4, see SettingsMigrations); MHTML (schema 23).</summary>
    public static ToolbarProfile TextProfile() => new()
    {
        Id = "text",
        NameKey = "profile.text",
        Extensions = ExtensionsOf(FormatCategory.Text),
        PresetIds = ["to-pdf", "to-hwpx", "to-hwp", "to-docx", "to-html", "to-txt", "to-epub"],
        BackPresetIds = ["translate", "to-md", "to-odt", "to-rtf", "to-kepub", "merge-pdf", "zip-all"],
    };

    /// <summary>Donuts of the categories added in settings schema 6, in the order they follow "text".</summary>
    public static List<ToolbarProfile> CatalogProfiles() =>
    [
        new()
        {
            Id = "ebooks", NameKey = "profile.ebooks",
            Extensions = ExtensionsOf(FormatCategory.Ebook),
            PresetIds = ["to-pdf", "to-epub", "to-docx", "to-txt", "to-azw3", "to-mobi", "to-kepub", "to-hwpx", "to-hwp", "to-html"],
            BackPresetIds = ["translate", "to-fb2", "to-md", "to-rtf", "to-odt", "merge-pdf", "zip-all"],
        },
        new()
        {
            Id = "video", NameKey = "profile.video",
            Extensions = ExtensionsOf(FormatCategory.Video),
            PresetIds = ["to-mp4", "mp4-720", "mp4-hevc", "to-webm", "to-mov", "to-gif", "to-mp3", "extract-subtitles", "caption-video", "to-mkv", "to-avi"],
            // Every frame as pictures is on no front (a long video gives thousands of files): behind a flip, a drop that
            // misses its slice doesn't start it. Live / Motion Photos of a clip are there too, and "Cut a clip" first
            // (in place of FLAC, which stays in the library).
            BackPresetIds = ["tool-clip", "mp4-av1", "to-webp", "extract-frames-png", "extract-frames-jpg", "live-photo-iphone", "motion-photo-android",
                "extract-audio", "to-wav", "compress-video", "merge-videos", "zip-all"],
        },
        new()
        {
            Id = "audio", NameKey = "profile.audio",
            Extensions = ExtensionsOf(FormatCategory.Audio),
            PresetIds = ["to-mp3", "mp3-128", "to-m4a", "to-wav", "to-flac", "to-ogg", "to-opus", "to-aac", "caption-video"],
            BackPresetIds = ["to-alac", "compress-audio", "merge-audio", "remove-metadata", "zip-all"],
        },
        new()
        {
            Id = "vector", NameKey = "profile.vector",
            Extensions = ExtensionsOf(FormatCategory.Vector),
            PresetIds = ["to-png", "to-pdf", "to-svg", "to-jpg", "to-webp", "to-eps"],
            BackPresetIds = ["to-tiff", "to-ico", "to-icns", "to-avif", "to-dxf", "merge-pdf", "zip-all"],
        },
        new()
        {
            Id = "archives", NameKey = "profile.archives",
            Extensions = ExtensionsOf(FormatCategory.Archive),
            // "One ZIP" since settings schema 28.
            PresetIds = ["extract", "zip-all", "to-zip", "to-7z", "to-tgz", "to-tar"],
            // Nothing else converts archives: no back face, Tab does nothing.
            BackPresetIds = [],
        },
        new()
        {
            Id = "cad", NameKey = "profile.cad",
            Extensions = ExtensionsOf(FormatCategory.Cad),
            PresetIds = ["to-pdf", "to-png", "to-svg", "to-dxf", "to-dwg"],
            BackPresetIds = ["to-jpg", "to-webp", "to-tiff", "merge-pdf", "zip-all"],
        },
        new()
        {
            Id = "fonts", NameKey = "profile.fonts",
            Extensions = ExtensionsOf(FormatCategory.Font),
            PresetIds = ["to-woff2", "to-woff", "to-ttf", "to-otf", "to-eot"],
            BackPresetIds = ["zip-all"],
        },
    ];

    /// <summary>JSON, YAML, TOML, XML, vCard and iCalendar files (added in settings schema 14, after "fonts").</summary>
    public static ToolbarProfile DataProfile() => new()
    {
        Id = "data",
        NameKey = "profile.data",
        Extensions = ExtensionsOf(FormatCategory.Data),
        PresetIds = ["to-json", "to-yaml", "to-toml", "to-xml", "to-csv", "to-xlsx"],
        BackPresetIds = ["to-ods", "to-html", "to-md", "zip-all"],
    };

    /// <summary>Text subtitles: SRT, ASS, WebVTT, SAMI, LRC, ... (added in settings schema 11, after "audio").</summary>
    public static ToolbarProfile SubtitleProfile() => new()
    {
        Id = "subtitles",
        NameKey = "profile.subtitles",
        Extensions = ExtensionsOf(FormatCategory.Subtitle),
        PresetIds = ["to-srt", "to-vtt", "to-ass", "to-smi", "to-lrc", "to-ttml"],
        BackPresetIds = ["zip-all"],
    };

    /// <summary><paramref name="profiles"/> with the subtitle donut after the audio donut.</summary>
    private static List<ToolbarProfile> WithSubtitleProfile(List<ToolbarProfile> profiles)
    {
        profiles.Insert(profiles.FindIndex(p => p.Id == "audio") + 1, SubtitleProfile());
        return profiles;
    }

    /// <summary>3D models: GLB, glTF, STL, OBJ, 3MF, PLY (added in settings schema 15, after "data"), FBX (schema 22), 3DS (schema 109).</summary>
    public static ToolbarProfile ModelProfile() => new()
    {
        Id = "models",
        NameKey = "profile.models",
        Extensions = ExtensionsOf(FormatCategory.Model3D),
        PresetIds = ["to-glb", "to-stl", "to-obj", "to-3mf", "to-ply", "to-png"],
        BackPresetIds = ["to-gltf", "to-jpg", "to-webp", "zip-all"],
    };

    /// <summary>Geospatial vector data: Shapefile, GeoJSON, KML, KMZ, GPX (added in settings schema 25, after "models").</summary>
    public static ToolbarProfile GeoProfile() => new()
    {
        Id = "geo",
        NameKey = "profile.geo",
        Extensions = ExtensionsOf(FormatCategory.Geo),
        PresetIds = ["to-geojson", "to-shp", "to-kml", "to-csv", "to-gpx", "to-kmz"],
        // A shapefile is several files: one ZIP keeps them together.
        BackPresetIds = ["zip-all"],
    };

    /// <summary>Every file extension of the readable formats in <paramref name="category"/>.</summary>
    public static List<string> ExtensionsOf(FormatCategory category) =>
        FormatRegistry.Known.Where(f => f.Category == category && f.Readable)
            .SelectMany(f => f.Extensions)
            .Where(e => e.Length > 0)
            .ToList();
}
