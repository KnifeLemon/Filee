// A preset is one slice of the donut toolbar: "convert to <TargetFormat> with these options".

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Filee.Core.Presets;

/// <summary>What a preset is: a conversion, or a group of conversions fanned out on the donut.</summary>
public enum PresetKind
{
    /// <summary>Converts files.</summary>
    Convert,

    /// <summary>
    /// Converts nothing itself: its donut slice fans out <see cref="Preset.SubPresetIds"/>. Never offered where a
    /// conversion is picked (preset list, watch folders, <c>filee --preset</c>).
    /// </summary>
    Group,

    /// <summary>
    /// Opens its own window on the dropped files instead of converting them (the interactive Crop, Cut a clip; see
    /// <see cref="Preset.Tool"/>). Like a group, never offered where a conversion is picked.
    /// </summary>
    Tool,

    /// <summary>Copies files and folders byte for byte to a chosen destination.</summary>
    CopyToFolder,

    /// <summary>
    /// Runs the user's own program on the dropped files ("Run a program", the preset of issue #966). The job queue
    /// runs it: timeout, cancelling and the usual output rules apply. A kind an older Filee reads as a group, so it
    /// greys out instead of running anything.
    /// </summary>
    RunProgram,
}

/// <summary>
/// Reads an enum by name. A value this version doesn't know (a newer Filee's, or a number outside the enum) becomes
/// <see cref="Unknown"/>, the first value unless a subclass says otherwise: the preset still loads, instead of the
/// whole preset file failing to read (which resets every preset to the defaults).
/// </summary>
public class LenientEnumJsonConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
{
    protected virtual TEnum Unknown => default;

    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            // A name, matched whole: Enum.TryParse would also take "Left90, Rotate180" (the flags OR'd into another
            // value) or "2".
            var text = reader.GetString();
            return Enum.GetNames<TEnum>().FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase)) is { } name
                ? Enum.Parse<TEnum>(name)
                : Unknown;
        }
        return reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) &&
            Enum.IsDefined((TEnum)Enum.ToObject(typeof(TEnum), number))
                ? (TEnum)Enum.ToObject(typeof(TEnum), number)
                : Unknown;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>
/// An unknown mark kind (a newer Filee's) is read as <see cref="AnnotationKind.Unknown"/>: never drawn.
/// </summary>
public sealed class AnnotationKindJsonConverter : LenientEnumJsonConverter<AnnotationKind>
{
    protected override AnnotationKind Unknown => AnnotationKind.Unknown;
}

/// <summary>An unknown kind is read as a group: never run as a conversion.</summary>
public sealed class PresetKindJsonConverter : LenientEnumJsonConverter<PresetKind>
{
    protected override PresetKind Unknown => PresetKind.Group;
}

/// <summary>
/// Reads like the lenient converter and, when writing, never emits <see cref="ResizeMode.Custom"/> or
/// <see cref="ResizeMode.MinShortEdge"/> (editor-only choices): a preset with custom sizing stores Resize None plus
/// CustomSize, one with a minimum short edge Resize None plus MinShortEdge, so a version without the mode keeps
/// reading presets.json instead of rejecting it as broken and overwriting the user's presets with the built-in
/// ones (issues #576, #652).
/// </summary>
public sealed class ResizeModeJsonConverter : LenientEnumJsonConverter<ResizeMode>
{
    public override void Write(Utf8JsonWriter writer, ResizeMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue((value is ResizeMode.Custom or ResizeMode.MinShortEdge ? ResizeMode.None : value).ToString());
}

/// <summary>
/// A named conversion recipe. The donut toolbar shows presets; dropping files on one runs it.
/// </summary>
/// <remarks>
/// Presets are plain mutable objects so they serialize to JSON directly and the editor can bind to them.
/// Use <see cref="Clone"/> before editing so that "Cancel" can discard changes.
/// </remarks>
public sealed class Preset
{
    /// <summary>Stable identifier referenced by toolbar profiles. Never shown to users.</summary>
    public string Id { get; set; } = NewId();

    /// <summary>User-defined name. When empty, <see cref="NameKey"/> is localized and shown instead.</summary>
    public string Name { get; set; } = "";

    /// <summary>Localization key for built-in presets (e.g. <c>preset.merge_pdf</c>). Ignored when <see cref="Name"/> is set.</summary>
    public string? NameKey { get; set; }

    /// <summary>Id of the output format (see <see cref="Formats.FormatRegistry"/>).</summary>
    public string TargetFormat { get; set; } = "png";

    /// <summary>Options used when the output is a raster image.</summary>
    public ImageOptions Image { get; set; } = new();

    /// <summary>Options used when the input or output is a PDF.</summary>
    public PdfOptions Pdf { get; set; } = new();

    /// <summary>Options used for office / HWP documents.</summary>
    public DocumentOptions Document { get; set; } = new();

    /// <summary>Options used for video and audio.</summary>
    public MediaOptions Media { get; set; } = new();

    /// <summary>Options used for archives (ZIP, 7Z, TAR ...).</summary>
    public ArchiveOptions Archive { get; set; } = new();

    /// <summary>Options used when a raster image is traced into vector shapes (PNG → SVG, DXF ...).</summary>
    public TracingOptions Trace { get; set; } = new();

    /// <summary>Options used when a DWG or DXF is written or drawn.</summary>
    public CadOptions Cad { get; set; } = new();

    /// <summary>Options used when a G-code toolpath becomes a PDF, SVG or picture.</summary>
    public GcodeOptions Gcode { get; set; } = new();

    /// <summary>Mesh options for importing solid models from STEP.</summary>
    public ModelOptions Model { get; set; } = new();

    /// <summary>Options used for offline AI translation.</summary>
    public TranslateOptions Translate { get; set; } = new();

    /// <summary>Options used when the user's own program is run (<see cref="PresetKind.RunProgram"/>).</summary>
    public ProgramOptions Program { get; set; } = new();

    /// <summary>Options used for local AI image upscaling.</summary>
    public UpscaleOptions Upscale { get; set; } = new();

    /// <summary>
    /// "Clean" (<see cref="CleanTool"/>): how the window opens (auto or manual), how hits are covered, the detectors
    /// turned off and the size to shrink to. Kept in the tool, so the window opens with the last choice; null on every
    /// other preset, so it is never written for them (a shared preset without it installs on a Filee from before Clean).
    /// Read it through <see cref="CleanTool.OptionsOf"/>.
    /// </summary>
    public CleanOptions? Clean { get; set; }

    /// <summary>
    /// "Metadata": the fields its window changes, on the conversion it starts (<see cref="MetadataTool"/>); null for
    /// every other preset. Only an engine that writes metadata and nothing else applies it
    /// (<see cref="Conversion.ConversionEdge.Metadata"/>).
    /// </summary>
    public MetadataEdits? Metadata { get; set; }

    /// <summary>The conversion changes the file's metadata (<see cref="Metadata"/>).</summary>
    [JsonIgnore]
    public bool EditsMetadata => Metadata is { IsEmpty: false };

    /// <summary>Where and how output files are written.</summary>
    public OutputRule Output { get; set; } = new();

    /// <summary>
    /// "Ask every time" for the compression (#1353): files dropped on the donut open a small window first, where the
    /// picture quality, the video quality, the audio bitrate or the PDF level is chosen with the size it will roughly
    /// come to (<see cref="AskedCompression"/>). Off by default; watch folders and the command line use the preset's
    /// own values.
    /// </summary>
    public bool AskCompression { get; set; }

    /// <summary>
    /// The icon its donut slice shows: the key of one of the app's slice icons, <see cref="NoIcon"/> for none, or null
    /// for the default (a built-in preset's own icon; none for plain format conversions and the user's presets).
    /// </summary>
    public string? Icon { get; set; }

    /// <summary><see cref="Icon"/> meaning "no icon", even where there would be a default.</summary>
    public const string NoIcon = "none";

    /// <summary>
    /// A shorter name shown on its donut slice instead of the usual one. Null or blank: the usual name.
    /// </summary>
    public string? ShortName { get; set; }

    /// <summary>
    /// What its donut slice shows. Null: whatever its donut says (<see cref="Profiles.ToolbarProfile.LabelShow"/>).
    /// </summary>
    [JsonConverter(typeof(LabelShowJsonConverter))]
    public LabelShow? Show { get; set; }

    /// <summary>
    /// Which way its donut slice's name runs. Null: whichever reads best there (<see cref="LabelDirection.Auto"/>).
    /// </summary>
    [JsonConverter(typeof(LabelDirectionJsonConverter))]
    public LabelDirection? Direction { get; set; }

    /// <summary>
    /// The preset gallery entry (its id on filee.sh) this preset was installed from, so the editor can say so; null for
    /// every other preset. Never shared (<see cref="ForSharing"/>).
    /// </summary>
    public string? Gallery { get; set; }

    /// <summary>A conversion or a group. A kind this version doesn't know (from a newer Filee) is read as a group.</summary>
    [JsonConverter(typeof(PresetKindJsonConverter))]
    public PresetKind Kind { get; set; } = PresetKind.Convert;

    /// <summary>Most presets one group fans out: more slices would get too narrow to hit.</summary>
    public const int MaxSubPresets = 6;

    /// <summary>
    /// <see cref="TargetFormat"/> of a group: no format at all. A Filee from before groups reads a group as a
    /// conversion; with this it finds no route and greys the slice out instead of re-encoding files "as the same format".
    /// </summary>
    public const string GroupTarget = "group";

    /// <summary>
    /// <see cref="PresetKind.Group"/>: the presets (by <see cref="Id"/>) its donut slice fans out in a small ring
    /// outside it, e.g. "Rotate" → left 90° / right 90° / 180°. At most <see cref="MaxSubPresets"/>, never groups.
    /// Ignored for a conversion.
    /// </summary>
    public List<string> SubPresetIds { get; set; } = [];

    /// <summary>True for a <see cref="PresetKind.Group"/>.</summary>
    [JsonIgnore]
    public bool IsGroup => Kind == PresetKind.Group;

    /// <summary>
    /// Extra field (<see cref="Formats.FormatFields"/>) a preset's options tie it to beyond its target format, or
    /// <c>null</c>. Presets with <see cref="ImageOptions.RasterColours"/> or <see cref="ImageOptions.RasterBands"/>
    /// follow the Maps (<c>geo</c>) field even though their target is PNG or TIFF.
    /// </summary>
    [JsonIgnore]
    public string? FieldId => Image.RasterColours != RasterColours.Off || Image.RasterBands != RasterBands.Off ? "geo" : null;

    /// <summary>True for "Compress into one archive": files and folders go into one archive as they are.</summary>
    [JsonIgnore]
    public bool PacksIntoOneArchive =>
        Archive.CombineIntoOne
        && Formats.FormatRegistry.FindById(TargetFormat) is { Category: Formats.FormatCategory.Archive } archive
        && archive.Id != Formats.FormatRegistry.Folder && archive.Id != "iso";

    /// <summary>Formats the translator can directly read from (documents, e-books, text and SRT / WebVTT subtitles).</summary>
    public static readonly string[] TranslatorSourceFormats =
    [
        "docx", "hwpx", "epub", "kepub", "mobi", "azw3", "azw", "prc", "fb2", "htmlz", "txtz", "md", "txt", "html", "srt", "vtt"
    ];

    /// <summary>True if converting a document, e-book, text file or subtitle using local AI translation.</summary>
    public bool TranslatesDocument(string sourceFormat) =>
        Translate.Enabled && TranslatorSourceFormats.Contains(sourceFormat.ToLowerInvariant());

    /// <summary>
    /// True if converting a <paramref name="sourceFormat"/> file saves every frame as a picture
    /// (<see cref="MediaOptions.SaveEveryFrame"/>): the file is a video and the target one of
    /// <see cref="MediaOptions.FrameTargets"/>. Other files, and other targets, convert as usual.
    /// </summary>
    public bool SavesFramesOf(string sourceFormat) =>
        Media.SaveEveryFrame
        && !MakesLivePhotoOf(sourceFormat)
        && MediaOptions.FrameTargets.Contains(TargetFormat)
        && Formats.FormatRegistry.FindById(sourceFormat)?.Category == Formats.FormatCategory.Video;

    /// <summary>
    /// True if converting a <paramref name="sourceFormat"/> file takes the video of a Live / Motion Photo instead of a
    /// video of the still picture: the target is one of <see cref="MediaOptions.MotionPhotoTargets"/> and the source one
    /// of <see cref="MediaOptions.MotionPhotoSources"/>, with <see cref="MediaOptions.ExtractMotionPhoto"/> on. A LIVP
    /// (an iPhone photo and its MOV in one ZIP) always gives its video. Other pictures (GIF, PNG, …) convert as usual.
    /// </summary>
    public bool ExtractsMotionOf(string sourceFormat) =>
        MediaOptions.MotionPhotoTargets.Contains(TargetFormat)
        && MediaOptions.MotionPhotoSources.Contains(sourceFormat)
        && (Media.ExtractMotionPhoto || sourceFormat == "livp");

    /// <summary>
    /// True if converting a <paramref name="sourceFormat"/> file makes a Live / Motion Photo of a short clip
    /// (<see cref="MediaOptions.LivePhoto"/>): the file is a video and the target one the kind is written as
    /// (<see cref="MediaOptions.LivePhotoTargets"/>). Other files, and other targets, convert as usual.
    /// </summary>
    public bool MakesLivePhotoOf(string sourceFormat) =>
        MediaOptions.LivePhotoTargets(Media.LivePhoto).Contains(TargetFormat)
        && Formats.FormatRegistry.FindById(sourceFormat)?.Category == Formats.FormatCategory.Video;

    /// <summary>
    /// True if converting a <paramref name="sourceFormat"/> file transcribes speech into captions
    /// (<see cref="MediaOptions.Caption"/>): the file is a video or audio and the target one of
    /// <see cref="MediaOptions.CaptionTargets"/>. A disc image counts too, though no engine transcribes one: it is then
    /// refused, not turned into the DVD's own subtitles read with OCR, which isn't what the preset is for. A DVD folder's
    /// <c>.ifo</c> is a video, so it is refused the same way.
    /// </summary>
    public bool CaptionsVideo(string sourceFormat) =>
        Media.Caption && MediaOptions.CaptionTargets.Contains(TargetFormat)
        && (sourceFormat == "iso"
            || Formats.FormatRegistry.FindById(sourceFormat) is { Category: Formats.FormatCategory.Video } or { IsSound: true });




    /// <summary>
    /// True if converting a <paramref name="sourceFormat"/> file recognizes its text first (<see cref="PdfOptions.Ocr"/>):
    /// the file is a PDF or a picture and the target one of <see cref="PdfOptions.OcrTargets"/>.
    /// </summary>
    public bool RecognizesTextOf(string sourceFormat) =>
        Pdf.Ocr
        && PdfOptions.OcrTargets.Contains(TargetFormat)
        && (sourceFormat == "pdf" || Formats.FormatRegistry.FindById(sourceFormat)?.Category == Formats.FormatCategory.Image);

    /// <summary>
    /// True for "Merge videos", "Merge audio" and "Video from images": every dropped file goes, in order, into one
    /// video or audio file (<see cref="MediaOptions.JoinIntoOne"/>, <see cref="MediaOptions.Slideshow"/>).
    /// </summary>
    [JsonIgnore]
    public bool JoinsIntoOneMedia =>
        (Media.JoinIntoOne || Media.Slideshow) && MediaOptions.JoinTargets.Contains(TargetFormat);

    /// <summary>
    /// True for "Frames to video" (#2033): dropped numbered image files are grouped into sequences by folder, prefix
    /// and extension, sorted numerically, and encoded into one video per sequence (<see cref="MediaOptions.FrameSequence"/>).
    /// </summary>
    [JsonIgnore]
    public bool EncodesFrameSequence =>
        Media.FrameSequence && MediaOptions.FrameSequenceTargets.Contains(TargetFormat);

    /// <summary>
    /// True for "Picture + audio to video" (#2562): exactly one picture and one audio file combined into one video
    /// as long as the audio (<see cref="MediaOptions.PictureAudioVideo"/>).
    /// </summary>
    [JsonIgnore]
    public bool CombinesPictureAndAudio =>
        Media.PictureAudioVideo && MediaOptions.PictureAudioVideoTargets.Contains(TargetFormat);

    /// <summary>
    /// True for "Merge images": every dropped picture goes, in order, into one image (<see cref="ImageOptions.JoinIntoOne"/>)
    /// of a picture format, or of the first picture's format for <see cref="BuiltInData.SameAsSource"/>.
    /// </summary>
    [JsonIgnore]
    public bool JoinsImages => Image.JoinIntoOne && MakesPictures;

    /// <summary>
    /// True when the original is kept in place of a result that isn't smaller (<see cref="OutputRule.OnlyIfSmaller"/>).
    /// Never with hidden areas, which the original would show again, nor with a watermark (#2093), which the original
    /// doesn't have: then the result is written whatever its size.
    /// </summary>
    [JsonIgnore]
    public bool KeepsSmallerOriginal => Output.OnlyIfSmaller && !Image.HidesAreas && !Image.HasWatermark;

    /// <summary>The target is a picture format, or the source's own (a picture's, for a picture).</summary>
    private bool MakesPictures =>
        TargetFormat == BuiltInData.SameAsSource || Formats.FormatRegistry.FindById(TargetFormat)?.Category == Formats.FormatCategory.Image;

    /// <summary>
    /// A camera RAW dropped on the preset is developed with its Camera RAW settings (#1551): a conversion into a
    /// picture format, where the Camera RAW card shows. A tool or any other target (PDF, video, vector, 3D) decodes a
    /// RAW as before; "same as source" would keep a RAW a RAW, which nothing writes. Nor does a TIFF preset that splits
    /// or stacks a GeoTIFF's bands (<see cref="ImageOptions.RasterBands"/>): a RAW has none.
    /// </summary>
    [JsonIgnore]
    public bool DevelopsRaw =>
        !IsTool && !(Image.RasterBands != RasterBands.Off && TargetFormat == "tiff")
        && Formats.FormatRegistry.FindById(TargetFormat)?.Category == Formats.FormatCategory.Image;

    /// <summary>
    /// The Camera RAW settings a RAW source is developed with: the preset's where it <see cref="DevelopsRaw"/>,
    /// otherwise the neutral ones.
    /// </summary>
    [JsonIgnore]
    public RawDevelopOptions RawDevelopment => DevelopsRaw ? Image.RawSettings : new RawDevelopOptions();

    /// <summary>
    /// True for "Stack bands": two or more GeoTIFFs go, in order, into one multi-band GeoTIFF
    /// (<see cref="ImageOptions.RasterBands"/>).
    /// </summary>
    [JsonIgnore]
    public bool StacksBands => Image.RasterBands == RasterBands.Stack && TargetFormat == "tiff";

    /// <summary>True for a <see cref="PresetKind.Tool"/>.</summary>
    [JsonIgnore]
    public bool IsTool => Kind is PresetKind.Tool or PresetKind.CopyToFolder;

    [JsonIgnore]
    public bool IsCopyToFolder => Kind == PresetKind.CopyToFolder;

    /// <summary>True for a <see cref="PresetKind.RunProgram"/> preset ("Run a program").</summary>
    [JsonIgnore]
    public bool IsRunProgram => Kind == PresetKind.RunProgram;

    public const string CopyTarget = "copy-to-folder";

    /// <summary><see cref="Tool"/> of the interactive crop (also a tool saved without one, from before clips).</summary>
    public const string CropTool = "crop";

    /// <summary><see cref="Tool"/> of "Cut a clip": a part of a video, chosen on a timeline.</summary>
    public const string ClipTool = "clip";

    /// <summary>
    /// <see cref="Tool"/> of "Edit pictures": the size, format, turn and colour of pictures, chosen in a small window each
    /// time (#584).
    /// </summary>
    public const string ImageEditTool = "image-edit";

    /// <summary>
    /// <see cref="Tool"/> of "Pixelate / blur": parts of a picture covered before it is shared (names, faces, numbers).
    /// </summary>
    public const string HideTool = "hide";

    /// <summary>
    /// <see cref="Tool"/> of "Annotate" (settings schema 60): pen, arrows, boxes, highlights, text and numbers drawn on
    /// a picture (<see cref="ImageOptions.Annotations"/>).
    /// </summary>
    public const string AnnotateTool = "annotate";

    /// <summary>
    /// <see cref="Tool"/> of "Add background" (settings schema 64): a picture on a gradient, a colour or a picture of
    /// one's own, with padding, rounded corners and a shadow (<see cref="ImageOptions.Backdrop"/>).
    /// </summary>
    public const string BackgroundTool = "background";

    /// <summary>
    /// <see cref="Tool"/> of "Metadata" (settings schema 72): every metadata field of a file shown, edited or removed
    /// with ExifTool, the picture or document itself untouched.
    /// </summary>
    public const string MetadataTool = "metadata";

    /// <summary>
    /// <see cref="Tool"/> of "Upscale" (settings schema 73): enhance image quality and resolution using local AI models.
    /// </summary>
    public const string UpscaleTool = "upscale";

    /// <summary>
    /// <see cref="Tool"/> of "Clean": personal and secret information covered (found by text recognition, or drawn),
    /// metadata removed and, optionally, the file shrunk to a size, before it is shared (<see cref="Clean"/>).
    /// </summary>
    public const string CleanTool = "clean";

    /// <summary>
    /// <see cref="Tool"/> of "Shift dates" (settings schema 149, #2094): the dates of many photos moved at once and
    /// written with ExifTool, each photo's own (<see cref="MetadataEdits.PerFile"/>).
    /// </summary>
    public const string ShiftDatesTool = "shift-dates";

    /// <summary>
    /// <see cref="Tool"/> of "Cover art" (settings schema 165, #2260): replaces or removes the cover picture of MP3,
    /// M4A and FLAC files without touching the rest of the file (<see cref="CoverEdit"/>).
    /// </summary>
    public const string CoverArtTool = "cover-art";

    /// <summary>
    /// <see cref="PresetKind.Tool"/>: which window it opens, <see cref="CropTool"/> (or null, as saved before there
    /// were other tools), <see cref="ClipTool"/>, <see cref="ImageEditTool"/>, <see cref="HideTool"/>,
    /// <see cref="AnnotateTool"/>, <see cref="BackgroundTool"/>, <see cref="MetadataTool"/>, <see cref="UpscaleTool"/>,
    /// <see cref="CleanTool"/>, <see cref="ShiftDatesTool"/> or <see cref="CoverArtTool"/>. A tool this version doesn't
    /// know (from a newer Filee) opens nothing. Ignored for other kinds.
    /// </summary>
    public string? Tool { get; set; }

    /// <summary>True for the interactive crop.</summary>
    [JsonIgnore]
    public bool IsCropTool => Kind == PresetKind.Tool && Tool is null or CropTool;

    /// <summary>True for "Cut a clip".</summary>
    [JsonIgnore]
    public bool IsClipTool => IsTool && Tool == ClipTool;

    /// <summary>True for "Edit pictures".</summary>
    [JsonIgnore]
    public bool IsImageEditTool => IsTool && Tool == ImageEditTool;

    /// <summary>True for "Pixelate / blur".</summary>
    [JsonIgnore]
    public bool IsHideTool => IsTool && Tool == HideTool;

    /// <summary>True for "Annotate".</summary>
    [JsonIgnore]
    public bool IsAnnotateTool => IsTool && Tool == AnnotateTool;
    /// <summary>True for "Add background".</summary>
    [JsonIgnore]
    public bool IsBackgroundTool => IsTool && Tool == BackgroundTool;

    /// <summary>True for "Metadata".</summary>
    [JsonIgnore]
    public bool IsMetadataTool => IsTool && Tool == MetadataTool;

    /// <summary>True for "Upscale".</summary>
    [JsonIgnore]
    public bool IsUpscaleTool => IsTool && Tool == UpscaleTool;

    /// <summary>True for "Clean".</summary>
    [JsonIgnore]
    public bool IsCleanTool => IsTool && Tool == CleanTool;

    /// <summary>
    /// True when the preset needs an AI engine: Whisper captions, upscaling or translation. Hidden while the
    /// administrator policy turns AI off (<see cref="Platform.AiPolicy"/>).
    /// </summary>
    [JsonIgnore]
    public bool UsesAi => Media.Caption || Upscale.Enabled || IsUpscaleTool || Translate.Enabled;


    /// <summary>True for "Shift dates".</summary>
    [JsonIgnore]
    public bool IsShiftDatesTool => IsTool && Tool == ShiftDatesTool;

    /// <summary>True for "Cover art".</summary>
    [JsonIgnore]
    public bool IsCoverArtTool => IsTool && Tool == CoverArtTool;

    /// <summary>Transient cover edit carried by one conversion job.</summary>
    [JsonIgnore]
    public CoverEdit? CoverEdit { get; set; }

    /// <summary>True when this conversion changes an audio cover.</summary>
    [JsonIgnore]
    public bool EditsCover => CoverEdit is not null;

    /// <summary>
    /// True if converting a <paramref name="sourceFormat"/> file cuts a clip of it (<see cref="MediaOptions.Clip"/>,
    /// set by the clip window on the conversion it starts): the file is a video or a sound. Other files convert as usual.
    /// </summary>
    public bool CutsClipOf(string sourceFormat) =>
        Media.Clip is { Parts.Count: > 0 }
        && Formats.FormatRegistry.FindById(sourceFormat) is { Category: Formats.FormatCategory.Video } or { IsSound: true };

    /// <summary>
    /// True if converting a <paramref name="sourceFormat"/> file splits it into parts by stream copy
    /// (<see cref="MediaOptions.SplitEverySeconds"/>, <see cref="MediaOptions.SplitParts"/>): the file is a video and the
    /// target a video format. A clip, a crop, a join or a photo of a video does what it does instead.
    /// </summary>
    public bool SplitsVideoOf(string sourceFormat) =>
        Media.Splits && !CutsClipOf(sourceFormat) && !CropsVideo && !JoinsIntoOneMedia && !EncodesFrameSequence && !CombinesPictureAndAudio
        && Formats.FormatRegistry.FindById(TargetFormat)?.Category == Formats.FormatCategory.Video
        && Formats.FormatRegistry.FindById(sourceFormat)?.Category == Formats.FormatCategory.Video;

    /// <summary>True for "Crop video" (<see cref="MediaOptions.CropFrame"/>): it works on videos only.</summary>
    [JsonIgnore]
    public bool CropsVideo => VideoCrop.Crops(Media.CropFrame);

    /// <summary>Creates a new random preset id.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>Deep copy, used by editors so changes can be cancelled.</summary>
    /// <summary>
    /// This preset without its PDF password, for copies that leave the library (history, an export).
    /// <paramref name="mark"/> records that it was taken out (<see cref="PdfOptions.PasswordLeftOut"/>).
    /// </summary>
    public Preset WithoutPassword(bool mark)
    {
        if (Pdf.Password.Length == 0)
            return this;
        var copy = Clone();
        copy.Pdf.Password = "";
        copy.Pdf.PasswordLeftOut = mark;
        return copy;
    }

    /// <summary>
    /// For a preset from another computer (an import, the gallery): leaves out its watermark's logo
    /// (<see cref="ImageOptions.ForgetWatermarkLogo"/>), and the whole watermark where the editor would drop it on
    /// saving: where the card that chooses a logo or turns it off doesn't show.
    /// </summary>
    public void ForgetWatermarkLogo()
    {
        if (ShowsWatermarkCard)
            Image.ForgetWatermarkLogo();
        else
            Image.Watermark = null;
    }

    /// <summary>
    /// The editor shows the image options, the Watermark card among them: a picture target, not a tool, not GeoTIFF
    /// bands split and not a video made a Live / Motion Photo (as the editor's <c>ShowImage</c>).
    /// </summary>
    internal bool ShowsWatermarkCard =>
        MakesPictures && !IsTool && !(Image.RasterBands != RasterBands.Off && TargetFormat == "tiff")
        && !MediaOptions.LivePhotoTargets(Media.LivePhoto).Contains(TargetFormat);

    /// <summary>
    /// A copy fit to leave this computer (an exported bundle): no PDF password, no path to a file of one's own
    /// (Add background's picture, which would tell where one's files are), no watermark logo (a copy in this
    /// computer's Filee folder), and without "Move the original to the Recycle Bin / Trash", which is on only where its
    /// owner ticked it on their own PC (#1387).
    /// </summary>
    public Preset ForSharing()
    {
        var copy = WithoutPassword(mark: false);
        if (copy.Gallery is not null || copy.Output.TrashOriginalAfterConvert || copy.Image.Watermark is { Logo: not null } or { LogoName: not null })
        {
            copy = ReferenceEquals(copy, this) ? Clone() : copy;
            copy.Gallery = null;
            copy.Output.TrashOriginalAfterConvert = false;
            copy.Image.ForgetWatermarkLogo();
        }
        if (copy.Image.Backdrop?.Picture is null && copy.Image.BackdropLook?.Picture is null)
            return copy;
        copy = ReferenceEquals(copy, this) ? Clone() : copy;
        copy.Image.ForgetBackdropPictures();
        return copy;
    }

    public Preset Clone() => new()
    {
        Id = Id,
        Name = Name,
        NameKey = NameKey,
        TargetFormat = TargetFormat,
        Image = Image.Clone(),
        Pdf = Pdf.Clone(),
        Document = Document.Clone(),
        Media = Media.Clone(),
        Archive = Archive.Clone(),
        Trace = Trace.Clone(),
        Cad = Cad.Clone(),
        Gcode = Gcode.Clone(),
        Model = Model.Clone(),
        Translate = Translate.Clone(),
        Program = Program.Clone(),
        Upscale = Upscale.Clone(),
        Clean = Clean?.Clone(),
        Metadata = Metadata?.Clone(),
        CoverEdit = CoverEdit,
        Output = Output.Clone(),
        Icon = Icon,
        ShortName = ShortName,
        Show = Show,
        Direction = Direction,
        AskCompression = AskCompression,
        Kind = Kind,
        Gallery = Gallery,
        Tool = Tool,
        SubPresetIds = [.. SubPresetIds],
    };
}

/// <summary>How an image is resized before it is encoded.</summary>
public enum ResizeMode
{
    /// <summary>Keep the original pixel size.</summary>
    None,
    /// <summary>Scale by <see cref="ImageOptions.ResizePercent"/>.</summary>
    Percent,
    /// <summary>Scale so the longer edge equals <see cref="ImageOptions.LongEdge"/> (never upscales).</summary>
    LongEdge,
    /// <summary>Scale to <see cref="ImageOptions.Width"/> pixels wide, height in proportion (never upscales).</summary>
    Width,
    /// <summary>
    /// Scale to the free width x height in <see cref="ImageOptions.CustomSize"/>: stretched to exactly that size, or
    /// with the aspect kept, scaled (up or down) to the largest size that fits inside (issue #576). An editor choice
    /// only: a preset with custom sizing stores <see cref="ImageOptions.Resize"/> None plus
    /// <see cref="ImageOptions.CustomSize"/>, so a version without the mode still reads the file.
    /// </summary>
    Custom,
    /// <summary>
    /// Scale up so the shorter edge is at least <see cref="ImageOptions.MinShortEdge"/>, in proportion; a picture
    /// that already reaches it is left as it is (never shrinks; issue #652). An editor choice only, stored like
    /// <see cref="Custom"/>: <see cref="ImageOptions.Resize"/> None plus <see cref="ImageOptions.MinShortEdge"/>.
    /// </summary>
    MinShortEdge,
}

/// <summary>
/// The resampling filter a resize uses (issue #1601). <see cref="Auto"/> leaves it to ImageMagick: Mitchell when
/// enlarging or for pictures with alpha or a palette, Lanczos when shrinking.
/// </summary>
public enum ResizeFilter
{
    Auto,
    Lanczos,
    Mitchell,
    /// <summary>Catmull-Rom, the sharp bicubic most apps call "Bicubic".</summary>
    CatmullRom,
    /// <summary>Bilinear (ImageMagick's Triangle).</summary>
    Bilinear,
    Box,
    /// <summary>Nearest neighbour (ImageMagick's Point): hard pixel edges, for pixel art.</summary>
    Nearest,
}

/// <summary>How an image is turned, after its EXIF orientation is applied.</summary>
public enum ImageRotation
{
    None,
    /// <summary>90° clockwise.</summary>
    Right90,
    /// <summary>90° counter-clockwise.</summary>
    Left90,
    Rotate180,
}

/// <summary>How an image is mirrored, after it is turned.</summary>
public enum ImageFlip
{
    None,
    /// <summary>Left ↔ right.</summary>
    Horizontal,
    /// <summary>Top ↔ bottom.</summary>
    Vertical,
}

/// <summary>Which way merged pictures follow each other (<see cref="ImageOptions.JoinIntoOne"/>).</summary>
public enum ImageJoinDirection
{
    /// <summary>One under another, the first at the top.</summary>
    Vertical,
    /// <summary>Side by side, the first on the left.</summary>
    Horizontal,
}

/// <summary>How merged pictures of different sizes line up (<see cref="ImageOptions.JoinIntoOne"/>).</summary>
public enum ImageJoinFit
{
    /// <summary>Scaled to the widest picture (one under another) or the tallest (side by side), so the edges line up.</summary>
    SameSize,
    /// <summary>Each at its own size, centred.</summary>
    Original,
}

/// <summary>TIFF compression schemes.</summary>
public enum TiffCompression
{
    None,
    Lzw,
    Zip,
}

/// <summary>What a FITS astronomy picture becomes in a TIFF (<see cref="ImageOptions.FitsTiff"/>).</summary>
public enum FitsTiffMode
{
    /// <summary>The data as it is, at the file's own bit depth: for further processing.</summary>
    Linear,
    /// <summary>Automatically stretched like a capture program's preview, at the file's own bit depth.</summary>
    Stretched,
}

/// <summary>Colour ramp applied to single-band elevation or index rasters as PNG (<see cref="ImageOptions.RasterColours"/>).</summary>
public enum RasterColours
{
    /// <summary>Off: convert as a normal picture.</summary>
    Off,
    /// <summary>Hypsometric elevation colours: dark green, green, sand, brown, white.</summary>
    Terrain,
    /// <summary>Perceptually uniform viridis ramp for general scalar/index values.</summary>
    Viridis,
}

/// <summary>Multi-band GeoTIFF band operation (<see cref="ImageOptions.RasterBands"/>).</summary>
public enum RasterBands
{
    /// <summary>Off: convert as a normal picture.</summary>
    Off,
    /// <summary>Split a multi-band GeoTIFF into one single-band GeoTIFF per band.</summary>
    Split,
    /// <summary>Stack two or more GeoTIFFs, in order, into one multi-band GeoTIFF.</summary>
    Stack,
}

/// <summary>
/// "Clean scan" (#1512, <see cref="ImageOptions.CleanScan"/>): a photo of a paper page made to look scanned. Every mode
/// straightens the page and trims the border around it first, then evens out the light.
/// </summary>
public enum CleanScanMode
{
    /// <summary>Off: the picture as it is.</summary>
    Off,
    /// <summary>The light evened out, the colours kept (stamps, blue ink); JPEG in a PDF.</summary>
    Colour,
    /// <summary>The light evened out, then grey; JPEG in a PDF.</summary>
    Grey,
    /// <summary>The light evened out, then one global (Otsu) threshold; 1 bit in a PDF. Coloured stamps turn black.</summary>
    BlackAndWhite,
}

/// <summary>How "Pixelate / blur" covers the parts of a picture it hides (<see cref="ImageOptions.HideStyle"/>).</summary>
public enum HideStyle
{
    /// <summary>Squares of the average colour of what is under them.</summary>
    Pixelate,
    /// <summary>A strong blur.</summary>
    Blur,
    /// <summary>
    /// Solid, opaque black: nothing of what was there is left. An older Filee reads it as <see cref="Pixelate"/>.
    /// </summary>
    Box,
}

/// <summary>
/// A part of a picture to hide, in parts of the picture as it is seen (EXIF orientation applied): 0 to 1 from its left
/// and top edges.
/// </summary>
public sealed class HiddenArea
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>How this part is covered; null for the preset's <see cref="ImageOptions.HideStyle"/>.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<HideStyle>))]
    public HideStyle? Style { get; set; }

    public HiddenArea Clone() => (HiddenArea)MemberwiseClone();
}

/// <summary>What an "Annotate" mark is (<see cref="Annotation.Kind"/>).</summary>
public enum AnnotationKind
{
    /// <summary>A kind from a newer Filee: not drawn, rather than drawn as something it isn't.</summary>
    Unknown = -1,
    /// <summary>A freehand line through <see cref="Annotation.Points"/>.</summary>
    Pen,
    /// <summary>An arrow from its first point (the tail) to its second (the tip).</summary>
    Arrow,
    /// <summary>A frame from one corner to the other.</summary>
    Box,
    /// <summary>A see-through marker from one corner to the other.</summary>
    Highlight,
    /// <summary><see cref="Annotation.Text"/> on a tag in the colour, at its point.</summary>
    Text,
    /// <summary><see cref="Annotation.Number"/> in a circle in the colour, at its point.</summary>
    Number,
}

/// <summary>How thick a mark is drawn: lines, text and numbers alike.</summary>
public enum AnnotationWidth
{
    Thin,
    Medium,
    Thick,
}

/// <summary>A point on the picture as it is seen, in parts of it: 0 to 1 from its left and top edges.</summary>
public sealed class AnnotationPoint
{
    public double X { get; set; }
    public double Y { get; set; }

    public AnnotationPoint Clone() => (AnnotationPoint)MemberwiseClone();
}

/// <summary>
/// A mark "Annotate" draws on a picture. Its points are parts of the picture, and its sizes parts of the picture's
/// shorter side, so a mark looks the same at any size.
/// </summary>
public sealed class Annotation
{
    [JsonConverter(typeof(AnnotationKindJsonConverter))]
    public AnnotationKind Kind { get; set; }

    /// <summary>"#RRGGBB".</summary>
    public string Color { get; set; } = "#E5484D";

    [JsonConverter(typeof(LenientEnumJsonConverter<AnnotationWidth>))]
    public AnnotationWidth Width { get; set; } = AnnotationWidth.Medium;

    /// <summary>
    /// The pen's line; the two corners of a box or highlight; an arrow's tail and tip; a text's or number's place.
    /// </summary>
    public List<AnnotationPoint> Points
    {
        get => _points;
        // Read leniently: no list, or empty places in it, are no points.
        set => _points = value is null ? [] : [.. value.Where(point => point is not null)];
    }

    private List<AnnotationPoint> _points = [];

    /// <summary>What a <see cref="AnnotationKind.Text"/> says.</summary>
    public string? Text { get; set; }

    /// <summary>The number a <see cref="AnnotationKind.Number"/> shows.</summary>
    public int Number { get; set; }

    public Annotation Clone()
    {
        var copy = (Annotation)MemberwiseClone();
        copy.Points = [.. Points.Select(p => p.Clone())];
        return copy;
    }
}

/// <summary>What "Add background" sets a picture on (<see cref="BackdropOptions.Kind"/>).</summary>
public enum BackdropKind
{
    /// <summary>
    /// A diagonal gradient from <see cref="BackdropOptions.From"/> to <see cref="BackdropOptions.To"/>.
    /// </summary>
    Gradient,
    /// <summary>One colour, <see cref="BackdropOptions.Color"/>.</summary>
    Color,
    /// <summary>A picture of one's own (<see cref="BackdropOptions.Picture"/>), covering the canvas.</summary>
    Picture,
}

/// <summary>The shape of the canvas "Add background" makes (<see cref="BackdropOptions.Canvas"/>).</summary>
public enum BackdropCanvas
{
    /// <summary>The picture and its padding, nothing more.</summary>
    Auto,
    Square,
    /// <summary>16:9, wider than tall.</summary>
    Landscape,
    /// <summary>4:5, taller than wide.</summary>
    Portrait,
}

/// <summary>
/// How "Add background" sets a picture on a background: what is behind it, the space around it, its corners and its
/// shadow, and the canvas's shape. Sizes are parts of the picture, so a look suits a screenshot and a photo alike.
/// </summary>
public sealed class BackdropOptions
{
    public const int MaxPadding = 40, MaxCorners = 20, MaxShadow = 100;

    [JsonConverter(typeof(LenientEnumJsonConverter<BackdropKind>))]
    public BackdropKind Kind { get; set; }

    /// <summary>The gradient's first colour (top left), "#RRGGBB".</summary>
    public string From { get; set; } = "#8EC5FC";

    /// <summary>The gradient's last colour (bottom right).</summary>
    public string To { get; set; } = "#E0C3FC";

    public string Color { get; set; } = "#FFFFFF";

    /// <summary>
    /// The picture behind, for <see cref="BackdropKind.Picture"/>. While it is missing or can't be read, the window
    /// shows the gradient and won't save, and a conversion is refused.
    /// </summary>
    public string? Picture { get; set; }

    /// <summary>
    /// When <see cref="Picture"/>'s file was last written, as the window showed it (on the conversion it starts only):
    /// a file changed since (by its time or length, before it is read and after) is refused rather than written with a
    /// picture behind the window didn't show.
    /// </summary>
    public DateTime? PictureWritten { get; set; }

    /// <summary>
    /// How long <see cref="Picture"/>'s file was, as the window showed it (with <see cref="PictureWritten"/>).
    /// </summary>
    public long? PictureLength { get; set; }

    /// <summary>Space round the picture, in percent of its longer side (0–<see cref="MaxPadding"/>).</summary>
    public int Padding { get; set; } = 12;

    /// <summary>Corner radius, in percent of the picture's shorter side (0–<see cref="MaxCorners"/>).</summary>
    public int Corners { get; set; } = 3;

    /// <summary>How strong the shadow is, 0 (none) to <see cref="MaxShadow"/>.</summary>
    public int Shadow { get; set; } = 45;

    [JsonConverter(typeof(LenientEnumJsonConverter<BackdropCanvas>))]
    public BackdropCanvas Canvas { get; set; }

    public BackdropOptions Clone() => (BackdropOptions)MemberwiseClone();

    /// <summary>
    /// Every number within its range and every colour "#RRGGBB", the default's where it isn't one (a hand-edited file
    /// can hold anything, a colour left out included).
    /// </summary>
    public BackdropOptions Clamped()
    {
        var copy = Clone();
        var defaults = new BackdropOptions();
        copy.From = HexOr(From, defaults.From);
        copy.To = HexOr(To, defaults.To);
        copy.Color = HexOr(Color, defaults.Color);
        copy.Padding = Math.Clamp(Padding, 0, MaxPadding);
        copy.Corners = Math.Clamp(Corners, 0, MaxCorners);
        copy.Shadow = Math.Clamp(Shadow, 0, MaxShadow);
        return copy;
    }

    /// <summary>
    /// <paramref name="text"/> as "#RRGGBB" when it is a colour that way (or "#RGB"), else <paramref name="fallback"/>.
    /// </summary>
    private static string HexOr(string? text, string fallback)
    {
        var hex = text?.Trim().TrimStart('#') ?? "";
        if (hex.Length == 3)
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        return hex.Length == 6 && hex.All(Uri.IsHexDigit) ? "#" + hex.ToUpperInvariant() : fallback;
    }
}

/// <summary>Where a watermark goes on a picture (<see cref="WatermarkOptions.Position"/>), in reading order.</summary>
public enum WatermarkPosition
{
    TopLeft,
    Top,
    TopRight,
    Left,
    Centre,
    Right,
    BottomLeft,
    Bottom,
    BottomRight,
}

/// <summary>A position a newer Filee knows reads as the default, the bottom right corner.</summary>
public sealed class WatermarkPositionJsonConverter : LenientEnumJsonConverter<WatermarkPosition>
{
    protected override WatermarkPosition Unknown => WatermarkPosition.BottomRight;
}

/// <summary>The colour a watermark's logo is drawn in (<see cref="WatermarkOptions.Colour"/>).</summary>
public enum WatermarkColour
{
    /// <summary>
    /// A white, grey or black logo becomes white or black, whichever stands out more against the picture under it; a
    /// logo in colour stays as it is.
    /// </summary>
    Automatic,
    /// <summary>The logo's shape in white.</summary>
    White,
    /// <summary>The logo's shape in black.</summary>
    Black,
}

/// <summary>
/// The logo watermark of a picture preset (#2093): a logo of one's own on every picture the preset writes, at one of
/// nine places. Its size and margin are parts of each picture's shorter side, so it looks the same on tall, wide and
/// panorama pictures.
/// </summary>
public sealed class WatermarkOptions
{
    public const int MinSize = 2, MaxSize = 60, DefaultSize = 25, MaxMargin = 20, MinOpacity = 5, MaxOpacity = 100;

    /// <summary>
    /// The logo: the name of Filee's copy of it (<see cref="WatermarkLogos"/>), never a path. Null while none is
    /// chosen, and in a shared preset; a picture is then refused rather than written without it.
    /// </summary>
    public string? Logo { get; set; }

    /// <summary>The name of the file the logo was copied from, to show in the editor; never shared.</summary>
    public string? LogoName { get; set; }

    [JsonConverter(typeof(WatermarkPositionJsonConverter))]
    public WatermarkPosition Position { get; set; } = WatermarkPosition.BottomRight;

    /// <summary>
    /// The logo's longer side, in percent of the picture's shorter side (<see cref="MinSize"/>–<see cref="MaxSize"/>).
    /// </summary>
    public int Size { get; set; } = DefaultSize;

    /// <summary>
    /// Space between the logo and the picture's edges, in percent of its shorter side (0–<see cref="MaxMargin"/>).
    /// </summary>
    public int Margin { get; set; } = 4;

    /// <summary>How opaque the logo is, in percent (<see cref="MinOpacity"/>–<see cref="MaxOpacity"/>).</summary>
    public int Opacity { get; set; } = 85;

    [JsonConverter(typeof(LenientEnumJsonConverter<WatermarkColour>))]
    public WatermarkColour Colour { get; set; }

    public WatermarkOptions Clone() => (WatermarkOptions)MemberwiseClone();

    /// <summary>Every number within its range (a hand-edited file can hold anything).</summary>
    public WatermarkOptions Clamped()
    {
        var copy = Clone();
        copy.Size = Math.Clamp(Size, MinSize, MaxSize);
        copy.Margin = Math.Clamp(Margin, 0, MaxMargin);
        copy.Opacity = Math.Clamp(Opacity, MinOpacity, MaxOpacity);
        return copy;
    }
}

/// <summary>Raster image encoding options.</summary>
public sealed class ImageOptions
{
    /// <summary>Lossy quality 1-100 (JPG, WEBP, AVIF, HEIC, JPEG XL; 100 is lossless for JPEG XL).</summary>
    public int Quality { get; set; } = 90;

    /// <summary>
    /// Keep each picture under this many MB of 1,000,000 bytes; 0 = no limit. A larger one is saved again at a lower
    /// quality, then smaller (down to a long edge of 640 px), until it fits (#553); with
    /// <see cref="MaxSizeKeepsPixels"/> only at a lower quality.
    /// </summary>
    public double MaxSizeMb { get; set; }

    /// <summary>
    /// With <see cref="MaxSizeMb"/>: the picture keeps the size it has after resizing, and only the quality goes down,
    /// further than it otherwise would; one that still doesn't fit is refused instead of made smaller (#1270). A field
    /// of its own, so an older version skips it and fits the picture as it always did.
    /// </summary>
    public bool MaxSizeKeepsPixels { get; set; }

    /// <summary>
    /// Keep each picture at least this many MB of 1,000,000 bytes; 0 = no minimum. A smaller one in a lossy format is
    /// saved again at a higher quality (never padded or enlarged); one that stays under it is kept, with a notice (#662).
    /// </summary>
    public double MinSizeMb { get; set; }

    /// <summary>
    /// How the picture is scaled. A preset with <see cref="CustomSize"/> or <see cref="MinShortEdge"/> set stores None
    /// here (that sizing wins), so a version without it simply does not resize instead of rejecting a name it does
    /// not know. The lenient converter also reads a name a future version might add as None, and the writer maps
    /// Custom and MinShortEdge down to None (see <see cref="ResizeModeJsonConverter"/>).
    /// </summary>
    [JsonConverter(typeof(ResizeModeJsonConverter))]
    public ResizeMode Resize { get; set; } = ResizeMode.None;

    /// <summary>Turns the image (after its EXIF orientation is applied).</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<ImageRotation>))]
    public ImageRotation Rotation { get; set; }

    /// <summary>Mirrors the image (after <see cref="Rotation"/>).</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<ImageFlip>))]
    public ImageFlip Flip { get; set; }

    /// <summary>Turns or mirrors the image: only engines that do (<see cref="Conversion.IImageTransformer"/>) can run it.</summary>
    [JsonIgnore]
    public bool TurnsOrMirrors => Rotation != ImageRotation.None || Flip != ImageFlip.None;

    /// <summary>
    /// Turns, mirrors, covers parts of, draws on, sets the image on a background or puts a watermark on it: done once,
    /// in the first step of a route whose engine applies image options (<see cref="Conversion.IImageTransformer"/>); a
    /// file is never passed on as it is.
    /// </summary>
    [JsonIgnore]
    public bool ReworksPixels => TurnsOrMirrors || HidesAreas || HasAnnotations || AddsBackdrop || HasFrame || FrameCaption is not null || HasWatermark;

    /// <summary>
    /// The logo watermark put on every picture (#2093); null for none. Not written when null, so a preset without one
    /// installs on a Filee from before watermarks.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WatermarkOptions? Watermark { get; set; }

    /// <summary>The picture gets a watermark (<see cref="Watermark"/>).</summary>
    [JsonIgnore]
    public bool HasWatermark => Watermark is not null;

    /// <summary>
    /// Leaves out the watermark's logo and the name of its file: they are this computer's, and a name from another one
    /// is not one of ours to open. The watermark's other settings stay; a picture is refused until a logo is chosen.
    /// </summary>
    public void ForgetWatermarkLogo()
    {
        if (Watermark is null)
            return;
        Watermark.Logo = null;
        Watermark.LogoName = null;
    }

    /// <summary>
    /// A marked video frame's copy (#1205): the facts it is written with, as PNG text (<see cref="FrameTags"/>), set
    /// after any metadata is dropped; null for every other preset. A frame saved with no marks is written all the same.
    /// </summary>
    public FrameFacts? Frame { get; set; }

    /// <summary>
    /// The export of marked video frames (#1205): a marked frame's copy gets a white strip below the picture with its
    /// time and number and its note, read from its own <see cref="FrameTags"/> text; this is the translated word for a
    /// frame and its number, with <c>{0}</c> for the number ("frame {0}"). Null for every other preset.
    /// </summary>
    public string? FrameCaption { get; set; }

    /// <summary>
    /// The export of marked video frames to PDF (#1205): the video's file name, drawn at the foot of each page. Set by
    /// the export, which knows the video, as a copy saved with metadata removal on doesn't name it
    /// (<see cref="FrameTags.WithoutVideo"/>). Null for every other preset.
    /// </summary>
    public string? FrameVideo { get; set; }

    /// <summary>The picture is a marked video frame's copy (<see cref="Frame"/>).</summary>
    [JsonIgnore]
    public bool HasFrame => Frame is not null;

    /// <summary>"Annotate": the marks drawn on the picture as it is seen; null for every other preset.</summary>
    public List<Annotation>? Annotations
    {
        get => _annotations;
        // Read leniently: an empty place in the list (a preset edited by hand) is no mark.
        set => _annotations = value?.Where(mark => mark is not null).ToList();
    }

    private List<Annotation>? _annotations;

    /// <summary>The picture gets marks drawn on it (<see cref="Annotations"/>).</summary>
    [JsonIgnore]
    public bool HasAnnotations => Annotations is { Count: > 0 };

    /// <summary>"Annotate": the colour picked last, "#RRGGBB", kept in the tool for the next time.</summary>
    public string? AnnotationColor { get; set; }

    /// <summary>"Annotate": the width picked last, kept in the tool for the next time.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<AnnotationWidth>))]
    public AnnotationWidth AnnotationWidth { get; set; } = AnnotationWidth.Medium;

    /// <summary>
    /// "Add background": the picture set on a background (<see cref="BackdropOptions"/>), on the conversion the window
    /// starts; null for every other preset.
    /// </summary>
    public BackdropOptions? Backdrop { get; set; }

    /// <summary>The picture is set on a background (<see cref="Backdrop"/>).</summary>
    [JsonIgnore]
    public bool AddsBackdrop => Backdrop is not null;

    /// <summary>"Add background": the look used last, kept in the tool for the next time.</summary>
    public BackdropOptions? BackdropLook { get; set; }

    /// <summary>
    /// Leaves out the pictures of one's own that <see cref="Backdrop"/> and <see cref="BackdropLook"/> name: their
    /// paths tell where one's files are, and a path from another computer is not one of ours to open.
    /// </summary>
    public void ForgetBackdropPictures()
    {
        foreach (var look in new[] { Backdrop, BackdropLook })
        {
            if (look is null)
                continue;
            look.Picture = null;
            look.PictureWritten = null;
            look.PictureLength = null;
        }
    }

    /// <summary>Whether the preset edits picture content, size, or playback speed.</summary>
    [JsonIgnore]
    public bool EditsPicture => Resize != ResizeMode.None || Grayscale || CleanScan != CleanScanMode.Off || TrimTransparent || RemoveBackground || MaxCompression || ChangesSpeed || CustomSize is not null || MinShortEdge is not null;

    /// <summary>Scale in percent when <see cref="Resize"/> is <see cref="ResizeMode.Percent"/>.</summary>
    public int ResizePercent { get; set; } = 50;

    /// <summary>Target long-edge length in pixels when <see cref="Resize"/> is <see cref="ResizeMode.LongEdge"/>.</summary>
    public int LongEdge { get; set; } = 1920;

    /// <summary>Target width in pixels when <see cref="Resize"/> is <see cref="ResizeMode.Width"/>.</summary>
    public int Width { get; set; } = 1200;

    /// <summary>The filter every resize of the picture uses, the format size caps included (issue #1601).</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<ResizeFilter>))]
    public ResizeFilter ResizeFilter { get; set; } = ResizeFilter.Auto;

    /// <summary>
    /// Free width x height resizing (issue #576): stretched to exactly that size, or with
    /// <see cref="CustomImageSize.LockAspect"/> scaled (up or down, or with <see cref="CustomImageSize.ShrinkOnly"/> only
    /// down) to the largest size that fits inside. When set it
    /// wins over <see cref="Resize"/>; null leaves <see cref="Resize"/> in charge. Stored as one object so a
    /// presets.json written by this version never carries a resize name an older version rejects: older versions skip
    /// the unknown property and simply do not resize.
    /// </summary>
    public CustomImageSize? CustomSize { get; set; }

    /// <summary>
    /// The shortest the shorter edge may be, in pixels (issue #652): a smaller picture is scaled up in proportion
    /// until its shorter edge reaches this, a picture that already does is left as it is. When set it wins over
    /// <see cref="Resize"/> (only <see cref="CustomSize"/> comes first); null leaves <see cref="Resize"/> in charge.
    /// A separate field for the same reason as <see cref="CustomSize"/>: older versions skip it and do not resize.
    /// </summary>
    public int? MinShortEdge { get; set; }

    /// <summary>
    /// <see cref="MinShortEdge"/> as it is used: within the editor's range (<see cref="CustomImageSize.MinSide"/> to
    /// <see cref="CustomImageSize.MaxSide"/>), or null when it is unset or, from a hand-edited file, 0 or below.
    /// </summary>
    [JsonIgnore]
    public int? ClampedMinShortEdge => MinShortEdge is > 0 and var edge
        ? Math.Clamp(edge, CustomImageSize.MinSide, CustomImageSize.MaxSide)
        : null;

    /// <summary>Output DPI written into the file. <c>null</c> keeps the source value.</summary>
    public int? Dpi { get; set; }

    /// <summary>Keep EXIF / XMP / ICC metadata.</summary>
    public bool KeepMetadata { get; set; } = true;

    /// <summary>
    /// When metadata is removed, still keep the ICC colour profile: without it, wide-gamut photos (Display P3 from
    /// phones) look washed out. Has no effect while <see cref="KeepMetadata"/> is on (everything is kept then).
    /// </summary>
    public bool KeepColorProfile { get; set; } = true;

    /// <summary>
    /// "Compress image": PNG with zlib's best compression, and a JPEG never saved above the quality it had (a photo
    /// saved at 75 would otherwise come back at the preset's quality, bigger and no better).
    /// </summary>
    public bool MaxCompression { get; set; }

    /// <summary>
    /// JPEG → JPEG at the quality the photo had (ImageMagick's estimate), not at <see cref="Quality"/>: "Remove
    /// metadata" re-encodes the picture as little as it can. Other targets use <see cref="Quality"/>.
    /// </summary>
    public bool KeepSourceQuality { get; set; }

    /// <summary>Convert to grayscale.</summary>
    public bool Grayscale { get; set; }

    /// <summary>
    /// "Clean up as a scan" (#1512): straighten, trim and even out the light of a photo of a page. A field of its own,
    /// so an older version skips it and converts the picture as it is; a mode from a newer one reads as Off.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<CleanScanMode>))]
    public CleanScanMode CleanScan { get; set; }

    /// <summary>
    /// Crop away the fully transparent padding around a picture's visible pixels (PNGs exported with a margin, sprites,
    /// icons). Pictures without transparency, and animations, stay as they are.
    /// </summary>
    public bool TrimTransparent { get; set; }

    /// <summary>
    /// Make a plain background (paper behind a signature or stamp, the backdrop of a logo) transparent. Targets without
    /// an alpha channel get <see cref="Background"/> instead, so this also replaces the backdrop colour.
    /// </summary>
    public bool RemoveBackground { get; set; }

    /// <summary>0-100: how different from the backdrop a pixel may be and still be removed (<see cref="RemoveBackground"/>).</summary>
    public int BackgroundTolerance { get; set; } = 25;

    /// <summary>
    /// With <see cref="RemoveBackground"/>: only remove the backdrop connected to the image edge, keeping enclosed
    /// areas such as the white inside a logo. Off by default: it also keeps the paper inside handwritten loops.
    /// </summary>
    public bool KeepEnclosedBackground { get; set; }

    /// <summary>Fill colour for transparent pixels when the target has no alpha channel (e.g. JPG).</summary>
    public string Background { get; set; } = "#FFFFFF";

    public TiffCompression TiffCompression { get; set; } = TiffCompression.Lzw;

    /// <summary>
    /// TIFF target: every file becomes pages of one multi-page TIFF (one page per image, per PDF page and per page of
    /// a multi-page TIFF), like scanned documents and faxes, instead of one TIFF per file.
    /// </summary>
    public bool MultiPageTiff { get; set; }

    /// <summary>Use lossless WEBP encoding.</summary>
    public bool WebpLossless { get; set; }

    /// <summary>
    /// "Merge images": every dropped picture goes, in order, into one image named after the first (<see cref="Preset.JoinsImages"/>),
    /// one under another or side by side (<see cref="JoinDirection"/>). Each picture is turned as its EXIF and
    /// <see cref="Rotation"/> say first; the other options (resize, grayscale, quality …) apply to the merged image.
    /// </summary>
    public bool JoinIntoOne { get; set; }

    /// <summary>With <see cref="JoinIntoOne"/>: one under another or side by side. A direction from a newer Filee reads as vertical.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<ImageJoinDirection>))]
    public ImageJoinDirection JoinDirection { get; set; }

    /// <summary>With <see cref="JoinIntoOne"/>: pictures of different sizes scaled to line up, or kept as they are, centred.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<ImageJoinFit>))]
    public ImageJoinFit JoinFit { get; set; }

    /// <summary>Largest <see cref="JoinGap"/>.</summary>
    public const int MaxJoinGap = 1000;

    /// <summary>With <see cref="JoinIntoOne"/>: pixels of <see cref="JoinBackground"/> between two pictures (0 to <see cref="MaxJoinGap"/>).</summary>
    public int JoinGap { get; set; }

    /// <summary><see cref="JoinBackground"/> for a see-through background (in a format that holds one).</summary>
    public const string TransparentJoin = "transparent";

    /// <summary>
    /// With <see cref="JoinIntoOne"/>: the colour of the gaps and of the room around smaller pictures, <c>#RRGGBB</c>, or
    /// <see cref="TransparentJoin"/>. A format without transparency (JPG) gets <see cref="Background"/> there instead.
    /// </summary>
    public string JoinBackground { get; set; } = "#FFFFFF";

    /// <summary><see cref="JoinGap"/> within its limits (a hand-edited preset file may hold anything).</summary>
    [JsonIgnore]
    public int JoinSpacing => Math.Clamp(JoinGap, 0, MaxJoinGap);

    /// <summary>
    /// FITS → TIFF: the data as it is (the default) or stretched. Either way the TIFF follows the file's BITPIX: 8 and
    /// 16 bits stay so, 32-bit integer and floating-point data become 32-bit floating point.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<FitsTiffMode>))]
    public FitsTiffMode FitsTiff { get; set; }

    /// <summary>
    /// FITS → any other picture (stretched automatically): a raw frame of a colour camera becomes colour with the Bayer
    /// pattern in its header. Off keeps it mono. Mono cameras and three-plane colour files are not affected.
    /// </summary>
    public bool FitsDebayer { get; set; } = true;

    /// <summary>
    /// Camera RAW sources: the Camera RAW card's settings (#1551). Null, as in a preset saved before them, decodes as
    /// before; read them through <see cref="RawSettings"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RawDevelopOptions? Raw { get; set; }

    /// <summary>
    /// "Adjust each picture before converting" (#1551): camera RAW files dropped on the preset open "Develop RAW", one
    /// at a time, instead of converting at once (<see cref="AskedRaw"/>). Changes no pixel; watch folders and the
    /// command line convert at once either way.
    /// </summary>
    public bool AdjustEachRaw { get; set; }

    /// <summary><see cref="Raw"/> within its ranges, or the neutral settings when there are none.</summary>
    [JsonIgnore]
    public RawDevelopOptions RawSettings => Raw?.Clamped() ?? new RawDevelopOptions();

    /// <summary>
    /// PNG target on a single-band GeoTIFF or SRTM <c>.hgt</c>: stretches valid values onto a colour ramp with
    /// no-data/NaN pixels transparent. Off leaves conversions unchanged; ignored when <see cref="RasterBands"/> is set.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<RasterColours>))]
    public RasterColours RasterColours { get; set; }

    /// <summary>
    /// TIFF target on GeoTIFF rasters: splits a multi-band GeoTIFF into one single-band GeoTIFF per band, or stacks
    /// two or more GeoTIFFs into one multi-band GeoTIFF (<see cref="Preset.StacksBands"/>). Off leaves conversions
    /// unchanged.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<RasterBands>))]
    public RasterBands RasterBands { get; set; }

    /// <summary>Icon sizes embedded in an ICO file.</summary>
    public List<int> IcoSizes { get; set; } = [256, 128, 64, 48, 32, 16];

    /// <summary>
    /// "Pixelate / blur": how <see cref="HiddenAreas"/> without a <see cref="HiddenArea.Style"/> of their own are
    /// covered. Kept in the tool as the last style picked, so its window opens with it. A field of its own (not a value
    /// added to another option), read leniently: an older Filee skips it.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<HideStyle>))]
    public HideStyle HideStyle { get; set; }

    /// <summary>
    /// How large the squares or how wide the blur over <see cref="HiddenAreas"/> is, <see cref="HideTool.MinStrength"/>
    /// to <see cref="HideTool.MaxStrength"/> (see <see cref="HideTool.EffectSize"/>). Kept in the tool, as
    /// <see cref="HideStyle"/>.
    /// </summary>
    public int HideStrength { get; set; } = HideTool.DefaultStrength;

    /// <summary>
    /// The parts of the picture "Pixelate / blur" covers. Set by its window on the conversion it starts, never on a
    /// saved preset.
    /// </summary>
    public List<HiddenArea>? HiddenAreas { get; set; }

    /// <summary>The picture gets parts of it covered (<see cref="HiddenAreas"/>).</summary>
    [JsonIgnore]
    public bool HidesAreas => HiddenAreas is { Count: > 0 };

    /// <summary>
    /// "Clean" → shrink: the picture is fitted under this many bytes as for <see cref="MaxSizeMb"/> (quality, then
    /// pixels), aiming for 90–100 % of it; null = no target (and nothing written, so other presets don't carry it).
    /// Unlike a size limit it never refuses: when the target can't be met, the smallest result is kept and the file gets
    /// a notice. Set by the Clean window for one run, never shared.
    /// </summary>
    public long? TargetSizeBytes { get; set; }

    /// <summary>The playback speeds the preset editor offers (<see cref="AnimationSpeed"/>).</summary>
    public static readonly double[] AnimationSpeeds = [0.25, 0.5, 0.75, 1, 1.5, 2, 4];

    /// <summary>
    /// Plays an animation (GIF, WebP, APNG, MNG, AVIF; video → GIF or APNG) this many times as fast: 2 halves every frame
    /// delay, 0.5 doubles it. 1 (the default, also for presets saved before the option) leaves the timing as it is.
    /// </summary>
    public double AnimationSpeed { get; set; } = 1;

    /// <summary>
    /// <see cref="AnimationSpeed"/> as the engines use it: between 0.1 and 10, and 1 for a value that makes no sense
    /// (zero, negative; a hand-edited preset file).
    /// </summary>
    [JsonIgnore]
    public double PlaybackSpeed => double.IsFinite(AnimationSpeed) && AnimationSpeed > 0 ? Math.Clamp(AnimationSpeed, 0.1, 10) : 1;

    /// <summary>True when animations are played faster or slower than they were made (<see cref="PlaybackSpeed"/>).</summary>
    [JsonIgnore]
    public bool ChangesSpeed => PlaybackSpeed != 1;

    public ImageOptions Clone()
    {
        var copy = (ImageOptions)MemberwiseClone();
        copy.IcoSizes = [.. IcoSizes];
        copy.HiddenAreas = HiddenAreas?.Select(area => area.Clone()).ToList();
        copy.Annotations = Annotations?.Select(mark => mark.Clone()).ToList();
        copy.Backdrop = Backdrop?.Clone();
        copy.Watermark = Watermark?.Clone();
        copy.Raw = Raw?.Clone();
        copy.BackdropLook = BackdropLook?.Clone();
        copy.CustomSize = CustomSize is { } size
            ? new CustomImageSize { Width = size.Width, Height = size.Height, LockAspect = size.LockAspect, ShrinkOnly = size.ShrinkOnly, Unit = size.Unit, Dpi = size.Dpi }
            : null;
        return copy;
    }
}

/// <summary>The free width x height a preset resizes to: <see cref="ImageOptions.CustomSize"/> (issue #576). The
/// editor keeps both sides within <see cref="MinSide"/>-<see cref="MaxSide"/>; a size read from a hand-edited file
/// with a side of 0 or below is ignored where it is used, so the picture keeps the preset's own resize behavior
/// instead, and any other side is brought into that range (<see cref="ClampedWidth"/>, <see cref="ClampedHeight"/>).</summary>
public sealed class CustomImageSize
{
    /// <summary>The smallest side the editor offers.</summary>
    public const int MinSide = 16;

    /// <summary>The largest side the editor offers.</summary>
    public const int MaxSide = 16384;

    /// <summary>Target width in pixels.</summary>
    public int Width { get; set; } = 1920;

    /// <summary>Target height in pixels.</summary>
    public int Height { get; set; } = 1080;

    /// <summary>
    /// Keep each file's own shape and scale it to the largest size that fits inside Width x Height, instead of
    /// stretching it to exactly that size.
    /// </summary>
    public bool LockAspect { get; set; }

    /// <summary>
    /// With <see cref="LockAspect"/>: the box is a maximum (#1270). A picture larger than it is scaled down to fit, one
    /// that already fits stays as it is. Without the lock the picture is stretched to the exact size, so this has no
    /// effect there. An older version skips the field and scales smaller pictures up, as it always did.
    /// </summary>
    public bool ShrinkOnly { get; set; }

    /// <summary>
    /// The side the editors store for a width or height left empty with <see cref="LockAspect"/> (#1270): the largest
    /// one, so the other side is what limits the picture (the free side still never goes past the largest side the
    /// editors offer). Stored as a real size rather than 0: an older version ignores a box with a side of 0, and its
    /// editors show and save that side as the smallest one, which would shrink every picture to a sliver.
    /// </summary>
    public const int FreeSide = MaxSide;

    /// <summary>
    /// The one scale that fits a width x height picture inside the box with <see cref="LockAspect"/>: up or down, and
    /// with <see cref="ShrinkOnly"/> never above 1.
    /// </summary>
    public double FitScale(double width, double height)
    {
        var scale = Math.Min(ClampedWidth / width, ClampedHeight / height);
        return ShrinkOnly ? Math.Min(1, scale) : scale;
    }

    /// <summary>
    /// The unit the Edit pictures window shows the size in (#725). <see cref="Width"/> and <see cref="Height"/> stay in
    /// pixels whatever it is; a size in cm, mm or inches was turned into pixels at <see cref="Dpi"/>.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<SizeUnit>))]
    public SizeUnit Unit { get; set; }

    /// <summary>The resolution a size in cm, mm or inches is turned into pixels at, and written into the picture.</summary>
    public int Dpi { get; set; } = 300;

    /// <summary><see cref="Width"/> within the editor's range, so a hand-edited 200000 cannot ask for a picture no
    /// machine can hold.</summary>
    [JsonIgnore]
    public int ClampedWidth => Math.Clamp(Width, MinSide, MaxSide);

    /// <summary><see cref="Height"/> within the editor's range (see <see cref="ClampedWidth"/>).</summary>
    [JsonIgnore]
    public int ClampedHeight => Math.Clamp(Height, MinSide, MaxSide);

    /// <summary>The resolutions a size in cm, mm or inches may be turned into pixels at.</summary>
    public const int MinDpi = 1, MaxDpi = 9600;

    /// <summary>How many <paramref name="unit"/> make an inch; 0 for pixels.</summary>
    public static double PerInch(SizeUnit unit) => unit switch
    {
        SizeUnit.Centimetres => 2.54,
        SizeUnit.Millimetres => 25.4,
        SizeUnit.Inches => 1,
        _ => 0,
    };

    /// <summary>A length of <paramref name="value"/> <paramref name="unit"/> in pixels at <paramref name="dpi"/>.</summary>
    public static int ToPixels(double value, SizeUnit unit, int dpi) =>
        (int)Math.Round(unit == SizeUnit.Pixels ? value : value / PerInch(unit) * dpi, MidpointRounding.AwayFromZero);

    /// <summary>
    /// <paramref name="pixels"/> in <paramref name="unit"/> at <paramref name="dpi"/>, rounded as the window shows it:
    /// two decimals for cm and inches, one for mm.
    /// </summary>
    public static double FromPixels(int pixels, SizeUnit unit, int dpi) =>
        unit == SizeUnit.Pixels ? pixels : Math.Round(pixels * PerInch(unit) / dpi, unit == SizeUnit.Millimetres ? 1 : 2);
}

/// <summary>The unit a <see cref="CustomImageSize"/> is entered in.</summary>
public enum SizeUnit
{
    Pixels,
    Centimetres,
    Millimetres,
    Inches,
}

/// <summary>Page size used when images are placed into a PDF.</summary>
public enum PdfPageSize
{
    /// <summary>Each page has the size of its image.</summary>
    FitImage,
    A4,
    Letter,
}

/// <summary>
/// How hard a PDF → PDF conversion shrinks the file: pictures are scaled down to the level's resolution and saved as
/// JPEG at its quality, the rest is compressed losslessly. Text, fonts and drawings stay as they are, except at
/// <see cref="Pages"/>.
/// </summary>
public enum PdfCompression
{
    /// <summary>Pages are copied as they are.</summary>
    None,
    /// <summary>Smallest: pictures at 72 dpi (reading on screen).</summary>
    Screen,
    /// <summary>Balanced: pictures at 150 dpi (e-mail, uploads).</summary>
    Ebook,
    /// <summary>High quality: pictures at 300 dpi (printing).</summary>
    Print,
    /// <summary>Each page becomes one JPEG picture at 100 dpi, so its text can't be selected or searched (#2405).</summary>
    Pages,
}

/// <summary>A lossless turn applied to every page of a PDF.</summary>
public enum PdfRotation
{
    None,
    Left90,
    Right90,
    Rotate180,
}

/// <summary>The paper for "Pages per sheet" or for fitting merged pages to one size.</summary>
public enum PdfSheetPaper
{
    A4,
    Letter,
    A3,
    /// <summary>The size of the first page.</summary>
    SameAsFirstPage,
}

/// <summary>Which way a sheet of "Pages per sheet" or a merged PDF stands.</summary>
public enum PdfSheetOrientation
{
    /// <summary>Whichever fits the first page larger.</summary>
    Auto,
    Portrait,
    Landscape,
}

/// <summary>The order the pages fill a sheet of "Pages per sheet" in.</summary>
public enum PdfSheetOrder
{
    /// <summary>Left to right, then the next row.</summary>
    AcrossFirst,
    /// <summary>Top to bottom, then the next column.</summary>
    DownFirst,
    /// <summary>
    /// Two pages side by side in the order of a folded booklet (#2298): printed on both sides and folded in the middle,
    /// the pages follow each other. Always 2 per sheet, landscape.
    /// </summary>
    Booklet,
}

/// <summary>PDF related options.</summary>
public sealed class PdfOptions
{
    /// <summary>Combine all dropped files into one PDF instead of one PDF per file.</summary>
    public bool MergeIntoSingle { get; set; }

    /// <summary>Add a bookmark for each original source file when merging several files into one PDF.</summary>
    public bool SourceBookmarks { get; set; }

    /// <summary>Insert a blank page between each source file when merging several files into one PDF.</summary>
    public bool InsertBlankPageBetweenFiles { get; set; }

    /// <summary>
    /// The merged files are the two passes of a one-sided scanner (#2298): the fronts, then the backs with the last sheet
    /// first. Their pages take turns. Exactly two files with as many pages; no source bookmarks or blank pages between.
    /// </summary>
    public bool InterleaveBacks { get; set; }

    /// <summary>Fit every merged page to one paper size after input conversions and before PDF finishing.</summary>
    public bool NormalizeMergePaper { get; set; }

    /// <summary>With <see cref="NormalizeMergePaper"/>: the paper, independent of image and N-up page settings.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<PdfSheetPaper>))]
    public PdfSheetPaper MergePaper { get; set; } = PdfSheetPaper.A4;

    /// <summary>With <see cref="NormalizeMergePaper"/>: the orientation, chosen once from the first imported page.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<PdfSheetOrientation>))]
    public PdfSheetOrientation MergeOrientation { get; set; } = PdfSheetOrientation.Auto;

    public PdfPageSize PageSize { get; set; } = PdfPageSize.FitImage;

    /// <summary>
    /// Pictures wider than this many pixels go into a PDF as high-quality JPEG rather than lossless (the export of
    /// marked video frames, #1205); null for every other preset.
    /// </summary>
    public int? JpegAboveWidth { get; set; }

    /// <summary>Page margin in millimetres (ignored for <see cref="PdfPageSize.FitImage"/>).</summary>
    public double MarginMm { get; set; }

    /// <summary>Resolution used when PDF pages are rendered to images.</summary>
    public int RenderDpi { get; set; } = 150;

    /// <summary>Pages to process, e.g. <c>"1-3,5"</c>. Empty means all pages.</summary>
    public string PageRange { get; set; } = "";

    /// <summary>
    /// "Ask every time" for the pages (#981): a PDF dropped on the donut opens a small window that shows its page
    /// count and takes the range, and for a PDF target whether it becomes one PDF or one file per page
    /// (<see cref="AskedPages"/>). <see cref="PageRange"/> is what the window starts with, and what applies where
    /// nothing can ask (watch folders, the command line). Off by default, so a preset saved before it reads unchanged
    /// and a Filee from before it ignores it; on for "Split PDF" in a new install.
    /// </summary>
    public bool AskPageRange { get; set; }

    /// <summary>
    /// For PDF → PDF: write the pages into several files, every page as its own file unless <see cref="SplitEvery"/>,
    /// <see cref="SplitParts"/> or <see cref="SplitRanges"/> groups them (<see cref="Conversion.PageGroups"/>).
    /// </summary>
    public bool SplitPages { get; set; }

    /// <summary>
    /// With <see cref="SplitPages"/>: this many pages to a file, the last file taking what is left (#1259). 0 or 1 is
    /// one page per file, so a preset saved before it reads unchanged; a Filee from before it makes one file per page.
    /// </summary>
    public int SplitEvery { get; set; }

    /// <summary>
    /// With <see cref="SplitPages"/>: the pages in this many files of the same length, give or take a page (halves,
    /// thirds, #1259). Over <see cref="SplitEvery"/>; 0 or 1 is off.
    /// </summary>
    public int SplitParts { get; set; }

    /// <summary>
    /// With <see cref="SplitPages"/>: a file for each part of <see cref="PageRange"/> between commas, in the order typed,
    /// so <c>1-3,4-10</c> makes two files and a page in two parts goes into both (#1832). Over <see cref="SplitParts"/>
    /// and <see cref="SplitEvery"/>. Off by default, so a preset saved before it reads unchanged.
    /// </summary>
    public bool SplitRanges { get; set; }

    /// <summary>For PDF → PDF: rotate every selected page without rendering it.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<PdfRotation>))]
    public PdfRotation Rotation { get; set; }

    /// <summary>
    /// For PDF → PDF: put this many pages on each sheet ("Pages per sheet", N-up, #737), one of
    /// <see cref="SheetLayouts"/>; 0 keeps one page per sheet.
    /// </summary>
    public int PagesPerSheet { get; set; }

    /// <summary>The numbers of pages per sheet offered.</summary>
    public static readonly IReadOnlyList<int> SheetLayouts = [2, 4, 6, 8, 9];

    /// <summary>With <see cref="PagesPerSheet"/>: the paper.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<PdfSheetPaper>))]
    public PdfSheetPaper SheetPaper { get; set; }

    /// <summary>With <see cref="PagesPerSheet"/>: which way the sheet stands.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<PdfSheetOrientation>))]
    public PdfSheetOrientation SheetOrientation { get; set; }

    /// <summary>With <see cref="PagesPerSheet"/>: the order the pages fill a sheet in.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<PdfSheetOrder>))]
    public PdfSheetOrder SheetOrder { get; set; }

    /// <summary>With <see cref="PagesPerSheet"/>: the space around the edge of each sheet, in millimetres.</summary>
    public double SheetMarginMm { get; set; } = 10;

    /// <summary>With <see cref="PagesPerSheet"/>: the space between the pages, in millimetres.</summary>
    public double SheetGapMm { get; set; } = 5;

    /// <summary>With <see cref="PagesPerSheet"/>: a thin line around each page.</summary>
    public bool SheetBorders { get; set; }

    /// <summary>True when PDF pages are put several to a sheet (<see cref="PagesPerSheet"/>).</summary>
    [JsonIgnore]
    public bool MakesSheets => PagesPerSheet > 1;

    /// <summary>For PDF → image: stack the pages into one tall image instead of one image per page.</summary>
    public bool CombinePages { get; set; }

    /// <summary>
    /// With <see cref="CombinePages"/>: cut the blank space above and below each page's content (a small margin stays),
    /// so the pages follow each other without wide white gaps.
    /// </summary>
    public bool TrimPageMargins { get; set; }

    /// <summary>
    /// With <see cref="CombinePages"/>: when the stack is taller than the format stores (JPG 65,500 px, WebP 16,383 px),
    /// write several images split between pages instead of scaling the stack down.
    /// </summary>
    public bool SplitTallImage { get; set; }

    /// <summary>
    /// For PDF → PDF: make the file smaller (also with a page range or one file per page). A level from a newer Filee
    /// reads as <see cref="PdfCompression.None"/>.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<PdfCompression>))]
    public PdfCompression Compression { get; set; }

    /// <summary>
    /// For PDF → PDF: drop the document information (title, author, dates, creator) and every XMP packet. Pages,
    /// links, bookmarks and form fields stay as they are.
    /// </summary>
    public bool RemoveMetadata { get; set; }

    /// <summary>
    /// With <see cref="Compression"/>: also let Ghostscript rewrite the PDF when it is installed, and keep whichever
    /// result is smaller. Off by default: it rewrites the whole file (fonts, structure), not only the pictures.
    /// </summary>
    public bool CompressWithGhostscript { get; set; }

    /// <summary>
    /// For PDF → PDF (#2140): draw the annotations and form fields the PDF shows into its pages, so they can't be moved,
    /// edited or filled in any more. Hidden annotations, popups and links go: the page keeps none.
    /// </summary>
    public bool Flatten { get; set; }

    /// <summary>
    /// "Rasterize PDF" (#2417): every page rendered into a picture and the pictures written into a new PDF. The text
    /// layer, the annotations and the form fields aren't carried over; annotations and form fields are drawn into the
    /// pictures as the page shows them.
    /// </summary>
    public bool Rasterize { get; set; }

    /// <summary>
    /// "Clean up PDF" (#2091): every PDF this preset writes loses what isn't drawn on its pages: the document information
    /// and XMP, attachments, JavaScript and other actions (jumps inside the document stay), links, comments, form values
    /// (the fields stay, empty) and earlier saved versions. The file is read back before it is handed over and refused
    /// when any of it is left. A signed PDF is refused unless <see cref="RemoveSignatures"/> says otherwise.
    /// </summary>
    public bool CleanUp { get; set; }

    /// <summary>
    /// With <see cref="CleanUp"/>: the user agreed, for this conversion only, that a signed PDF loses its signatures
    /// (cleaning changes the file, which breaks them). Never saved: watch folders and the command line can't ask, so a
    /// signed PDF is refused there.
    /// </summary>
    [JsonIgnore]
    public bool RemoveSignatures { get; set; }

    /// <summary>Text written large and faint across every page of a PDF ("DRAFT", "CONFIDENTIAL"); empty for none.</summary>
    public string Watermark { get; set; } = "";

    /// <summary>"1 / 5" at the bottom of every page of a PDF.</summary>
    public bool PageNumbers { get; set; }

    /// <summary>The most characters of each header and footer text.</summary>
    public const int MaxMarginText = 100;

    /// <summary>
    /// Small text at the top and bottom of every page of a PDF (#2298); empty for none. <c>{page}</c>, <c>{pages}</c>,
    /// <c>{date}</c> and <c>{file}</c> are filled in.
    /// </summary>
    public string HeaderLeft { get; set; } = "";
    public string HeaderCenter { get; set; } = "";
    public string HeaderRight { get; set; } = "";
    public string FooterLeft { get; set; } = "";
    public string FooterCenter { get; set; } = "";
    public string FooterRight { get; set; } = "";

    /// <summary>A header or footer text is set.</summary>
    [JsonIgnore]
    public bool HasMarginText =>
        !string.IsNullOrWhiteSpace(HeaderLeft + HeaderCenter + HeaderRight + FooterLeft + FooterCenter + FooterRight);

    /// <summary>
    /// A password the PDF opens with (AES-256); empty for none. Saved with the preset in the settings file, like the
    /// rest of it.
    /// </summary>
    public string Password { get; set; } = "";

    /// <summary>
    /// The <see cref="Password"/> was left out of this copy (the one history keeps to convert failed files again): a
    /// retry takes it from the preset again, and fails rather than write a PDF without it.
    /// </summary>
    public bool PasswordLeftOut { get; set; }

    /// <summary>
    /// A PDF this preset writes is cleaned up, or gets a watermark, page numbers, a header, a footer or a password
    /// (<see cref="Conversion.IPdfFinisher"/>).
    /// </summary>
    [JsonIgnore]
    public bool FinishesPdf => CleanUp || !string.IsNullOrWhiteSpace(Watermark) || PageNumbers || HasMarginText || Password.Length > 0 || PasswordLeftOut;

    /// <summary>Formats text read from scans can go into (<see cref="Ocr"/>): those Filee writes from a PDF's text itself.</summary>
    public static readonly IReadOnlyList<string> OcrTargets = ["pdf", "docx", "txt", "md", "hwpx"];

    /// <summary>
    /// Recognize the text of scanned pages and pictures with Tesseract (<see cref="Preset.RecognizesTextOf"/>): a PDF
    /// gets a searchable text layer, a DOCX, TXT, Markdown or HWPX gets the text. Pages that already have text stay as
    /// they are.
    /// </summary>
    public bool Ocr { get; set; }

    /// <summary>
    /// With <see cref="Ocr"/>: the language of the text as a Tesseract code (<c>eng</c>, <c>deu</c>, <c>chi_sim</c>); text
    /// that mixes languages has several, the main one first, joined with <c>+</c> as Tesseract takes them (<c>chi_sim+eng</c>).
    /// </summary>
    public string OcrLanguage { get; set; } = "eng";

    /// <summary>
    /// For PDF → PPTX: the text of each page becomes text boxes and its pictures pictures of their own, over the rest
    /// of the page (lines, shapes, backgrounds) as one picture, so the slides can be edited (#1150). Off: each page
    /// is one picture, which looks exactly like the PDF. On in new presets; PPTX presets
    /// made or changed before it keep their picture slides (settings schema 140).
    /// </summary>
    public bool EditableSlides { get; set; } = true;

    public PdfOptions Clone() => (PdfOptions)MemberwiseClone();
}

/// <summary>Options for office and HWP documents.</summary>
public sealed class DocumentOptions : IJsonOnDeserializing
{
    /// <summary>Export PDF/A (archival) when producing PDF from documents.</summary>
    public bool PdfA { get; set; }

    /// <summary>
    /// Markdown output: the text only, without the document's pictures (no "&lt;name&gt;_files" folder next to it).
    /// </summary>
    public bool LeaveOutPictures { get; set; }

    /// <summary>
    /// Spreadsheets made from the tables of a PDF, a Word document or a web page: which of the table's merged cells
    /// stay merged. A new preset (the editor's, a built-in one, the command line's --to) starts as
    /// <see cref="MergedCells.Smart"/>; a saved preset without the field, made before it existed, reads as
    /// <see cref="MergedCells.Keep"/>, so it converts as it always did (see OnDeserializing below). Read leniently: a
    /// value this version doesn't know (from a newer Filee or a shared preset) reads as Smart instead of failing the
    /// whole preset file.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<MergedCells>))]
    public MergedCells MergedCells { get; set; } = MergedCells.Smart;

    /// <summary>
    /// Before a saved preset's fields are read: a field the file doesn't have keeps this value, so a preset saved
    /// before <see cref="MergedCells"/> existed keeps its tables' merged cells as they were. No migration rewrites it.
    /// </summary>
    void IJsonOnDeserializing.OnDeserializing() => MergedCells = MergedCells.Keep;

    public DocumentOptions Clone() => (DocumentOptions)MemberwiseClone();
}

/// <summary>What happens to a table's merged cells when it becomes a spreadsheet (PDF, DOCX, HTML → XLSX, ODS, CSV).</summary>
public enum MergedCells
{
    /// <summary>
    /// Merged where it helps reading, filled where it would get in the way of working: header rows, cells that span
    /// columns and numbers stay merged; text spanning rows below the header (a category beside its items) is unmerged
    /// and written into every row, so each row reads whole for filters and pivot tables. A column's total doesn't
    /// change. A new preset's choice, and the first value, so a value this version doesn't know reads as Smart.
    /// </summary>
    Smart,

    /// <summary>
    /// Every merged cell stays merged, as the document draws it: what a preset saved before the choice existed does.
    /// </summary>
    Keep,

    /// <summary>
    /// No merged cells: each merged cell's value is written into every cell it covered (unless that would repeat more
    /// text than a sheet should hold, as for <see cref="Smart"/>).
    /// </summary>
    Fill,
}

/// <summary>Trade-off between quality and file size for video and lossy audio.</summary>
public enum MediaQuality
{
    /// <summary>Visually lossless, large files.</summary>
    High,
    /// <summary>Good quality at a reasonable size (default).</summary>
    Balanced,
    /// <summary>Small files for sharing, visible compression.</summary>
    Small,
}

/// <summary>Video and audio options.</summary>
public sealed class MediaOptions
{
    public MediaQuality Quality { get; set; } = MediaQuality.Balanced;

    /// <summary>Smallest and largest custom <see cref="MaxHeight"/> in pixels (16 to 8640, i.e. 16K).</summary>
    public const int MinHeightLimit = 16, MaxHeightLimit = 8640;

    /// <summary>Largest output height in pixels (e.g. 720); 0 keeps the source size. Never upscales.</summary>
    public int MaxHeight { get; set; }

    /// <summary>
    /// Keep each video under this many MB of 1,000,000 bytes (WhatsApp 16, Discord 20, email 18 …); 0 = no limit. Its
    /// bitrate is capped at what its length allows, and it is encoded once more if it still misses (#553).
    /// </summary>
    public double MaxSizeMb { get; set; }

    /// <summary>
    /// Keep each video under this percentage (1–99) of the original file's size (#680); 0 = off. One of
    /// <see cref="MaxSizeMb"/> and this is in use at a time.
    /// </summary>
    public int MaxSizePercent { get; set; }

    /// <summary>Audio bitrate in kbit/s for lossy audio; 0 uses a good default for the format.</summary>
    public int AudioBitrateKbps { get; set; }

    /// <summary>Drop the audio track of a video.</summary>
    public bool RemoveAudio { get; set; }

    /// <summary>
    /// "Crop video" (#830): the frame cut to a "width:height" ratio, centred, or to <see cref="VideoCrop.Auto"/> (the
    /// picture inside black bars); empty keeps the whole frame. The video is encoded again, the sound copied.
    /// </summary>
    public string CropFrame { get; set; } = "";

    /// <summary>
    /// Where a ratio <see cref="CropFrame"/> keeps its box, the same for every video of a batch (#1602): one of
    /// <see cref="VideoCrop.Positions"/>, empty for the centre. Only the axis with room to spare moves; an unknown value
    /// is the centre. It does nothing for "auto".
    /// </summary>
    public string CropPosition { get; set; } = "";

    /// <summary>Audio channels of an audio file: 0 keeps the source's, 1 mono, 2 stereo.</summary>
    public int AudioChannels { get; set; }

    /// <summary>Sample rate in Hz of a WAV file (8000 … 48000); 0 keeps the source's.</summary>
    public int AudioSampleRate { get; set; }

    /// <summary>How a WAV (or W64) file stores its samples.</summary>
    public WavSampleFormat WavFormat { get; set; } = WavSampleFormat.Pcm16;

    /// <summary>
    /// Video codec for targets that can hold several (<see cref="MediaCodecs.VideoCodecsFor"/>); targets that can't
    /// hold the chosen one use their usual codec.
    /// </summary>
    public VideoCodec VideoCodec { get; set; } = VideoCodec.Default;

    /// <summary>Audio codec for targets that can hold several (<see cref="MediaCodecs.AudioCodecsFor"/>).</summary>
    public AudioCodec AudioCodec { get; set; } = AudioCodec.Default;

    /// <summary>
    /// Encode H.264, HEVC and AV1 video with the graphics chip's encoder (NVENC, Quick Sync, AMF, VideoToolbox or VA-API;
    /// AV1 only on recent chips and not on a Mac) when one works on this computer, else with x264 / x265 / SVT-AV1 as
    /// usual. Much faster and lighter on power, a little larger at the same quality. Off by default (and for presets
    /// saved before it existed), so results never change without the user asking for it.
    /// </summary>
    public bool HardwareEncoding { get; set; }

    /// <summary>
    /// Encode the video at this many kbit/s instead of at <see cref="Quality"/> (#1616); 0 = off. The video is always
    /// encoded then (never copied as it is), in software. A size limit that needs less wins.
    /// </summary>
    public int VideoBitrateKbps { get; set; }

    /// <summary>
    /// With <see cref="VideoBitrateKbps"/>: a constant bitrate (CBR) instead of an average one, for H.264 and HEVC.
    /// Other codecs keep the average.
    /// </summary>
    public bool ConstantBitrate { get; set; }

    /// <summary>
    /// Encode a video saved with a rotation note (phones record portrait video this way) again so its picture itself
    /// stands upright and plays upright on TVs and players that ignore the note (#1586), at High quality and, with the
    /// default codec, in HEVC for an HEVC video (MediaEncoding.UprightOptions). Videos without a rotation note are
    /// still copied as usual. Off by default (and for presets saved before it existed), so
    /// results never change without the user asking for it.
    /// </summary>
    public bool TurnUpright { get; set; }

    /// <summary>
    /// MP4, MOV and WebM, which can't hold Blu-ray or DVD subtitles (pictures): read them with OCR after the video is
    /// converted and add them as text tracks (#2320), which takes longer. Off, they are left out, as before. On by default,
    /// and for presets saved before it existed.
    /// </summary>
    public bool ReadPictureSubtitles { get; set; } = true;

    /// <summary>
    /// What an HDR video (a phone's HLG or Dolby Vision, HDR10) becomes in a video target (#2090). Automatic for
    /// presets saved before it existed: written as H.264 or VP9, HDR looked grey and pale.
    /// </summary>
    public HdrVideo HdrVideo { get; set; }

    /// <summary>Picture formats a video's frames can be saved as (<see cref="SaveEveryFrame"/>).</summary>
    public static readonly IReadOnlyList<string> FrameTargets = ["png", "jpg"];

    /// <summary>
    /// Video → PNG or JPG: save every frame as a picture, in a folder, instead of one still frame. Only for video
    /// sources and a target in <see cref="FrameTargets"/> (<see cref="Preset.SavesFramesOf"/>).
    /// </summary>
    public bool SaveEveryFrame { get; set; }

    /// <summary>Formats a Live / Motion Photo video can be taken into (<see cref="ExtractMotionPhoto"/>).</summary>
    public static readonly IReadOnlyList<string> MotionPhotoTargets = ["mp4", "mov"];

    /// <summary>
    /// Photos that can hold a video (<see cref="ExtractMotionPhoto"/>): Android Motion Photos (JPEG with the video
    /// appended, HEIC / AVIF with an <c>mpvd</c> box), iPhone Live Photos (a JPEG or HEIC with its MOV next to it) and
    /// LIVP packages.
    /// </summary>
    public static readonly IReadOnlyList<string> MotionPhotoSources = ["jpg", "heic", "avif", "livp"];

    /// <summary>
    /// MP4 / MOV: a Live / Motion Photo becomes its video (with sound) instead of a video of the still picture. Only
    /// for sources in <see cref="MotionPhotoSources"/> (<see cref="Preset.ExtractsMotionOf"/>); a photo without a video
    /// fails with <c>error.no_motion_photo</c>.
    /// </summary>
    public bool ExtractMotionPhoto { get; set; }

    /// <summary>Formats speech can be transcribed into (<see cref="Caption"/>): SRT subtitles, or the text alone (#1274).</summary>
    public static readonly IReadOnlyList<string> CaptionTargets = ["srt", "txt"];

    /// <summary>
    /// Transcribes speech using Whisper AI to an SRT subtitle file, or to plain text without times for TXT. Only for a
    /// target in <see cref="CaptionTargets"/> (<see cref="Preset.CaptionsVideo"/>).
    /// </summary>
    public bool Caption { get; set; }

    /// <summary>
    /// Spoken language code for transcription (e.g. "auto", "en", "hi", "es", "fr", "de", "ja", "zh").
    /// Passed to whisper.cpp (-l). Defaults to "auto".
    /// </summary>
    public string SpokenLanguage { get; set; } = "auto";

    /// <summary>
    /// With <see cref="Caption"/>: the subtitles (or text) are then translated into <see cref="Preset.Translate"/>'s
    /// target language by the local AI, cue text only, so the times stay (#1743). A field of its own, not
    /// <see cref="TranslateOptions.Enabled"/>: a Filee without this option makes the plain subtitles instead of failing.
    /// </summary>
    public bool TranslateCaptions { get; set; }

    /// <summary>With <see cref="TranslateCaptions"/>: the subtitles in the spoken language are saved too.</summary>
    public bool KeepOriginalCaptions { get; set; }

    /// <summary>
    /// Video → JPG (or HEIC for an iPhone): a Live / Motion Photo of a short clip instead of one still frame. Only for
    /// video sources and a target in <see cref="LivePhotoTargets"/> (<see cref="Preset.MakesLivePhotoOf"/>).
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<LivePhotoKind>))]
    public LivePhotoKind LivePhoto { get; set; }

    /// <summary>The photo formats a <paramref name="kind"/> of Live / Motion Photo is written as.</summary>
    public static IReadOnlyList<string> LivePhotoTargets(LivePhotoKind kind) => kind switch
    {
        LivePhotoKind.Apple => ["jpg", "heic"],
        LivePhotoKind.Android => ["jpg"],
        _ => [],
    };

    /// <summary>Shortest and longest clip of a Live / Motion Photo, in seconds (phones record about 3).</summary>
    public const double MinLivePhotoLength = 0.5, MaxLivePhotoLength = 5;

    /// <summary>With <see cref="LivePhoto"/>: where the clip starts in the video, in seconds.</summary>
    public double LivePhotoStart { get; set; }

    /// <summary>
    /// With <see cref="LivePhoto"/>: how long the clip is, in seconds (<see cref="MinLivePhotoLength"/> to
    /// <see cref="MaxLivePhotoLength"/>); shorter when the video ends sooner.
    /// </summary>
    public double LivePhotoLength { get; set; } = 3;

    /// <summary>
    /// With <see cref="LivePhoto"/>: the frame that becomes the photo, in seconds from the start of the clip (the
    /// middle, as a phone takes it, by default); the clip's last frame when the clip is shorter.
    /// </summary>
    public double LivePhotoCover { get; set; } = 1.5;

    /// <summary>With <see cref="SaveEveryFrame"/>: extract every Nth frame (1 = every frame).</summary>
    public int FrameInterval { get; set; } = 1;

    /// <summary>Shortest, usual and longest iPhone ringtone, in seconds: iOS only takes a ringtone of at most 40 s (#1291).</summary>
    public const double MinRingtoneLength = 1, DefaultRingtoneLength = 30, MaxRingtoneLength = 40;

    /// <summary>M4R (iPhone ringtone): where the ringtone starts in the sound, in seconds.</summary>
    public double RingtoneStart { get; set; }

    /// <summary>
    /// M4R (iPhone ringtone): how long the ringtone is, in seconds (<see cref="MinRingtoneLength"/> to
    /// <see cref="MaxRingtoneLength"/>), shorter when the sound ends sooner.
    /// </summary>
    public double RingtoneLength { get; set; } = DefaultRingtoneLength;

    /// <summary>
    /// M4R (iPhone ringtone): ask for the part of each sound every time, in the "Cut a clip" window (#1291), instead
    /// of using <see cref="RingtoneStart"/> and <see cref="RingtoneLength"/>.
    /// </summary>
    public bool AskRingtonePart { get; set; }

    /// <summary>
    /// The part of a sound of <paramref name="sourceSeconds"/> (null when unknown) that becomes the ringtone: where it
    /// starts and how long it is. A hand-edited preset file may hold anything, so both are brought within their limits:
    /// the length to 1–40 s and, when the sound's length is known, the window to the sound: a start past its end moves
    /// back so that the ringtone keeps the length asked for and ends where the sound ends, and a length that goes past
    /// the end is cut there.
    /// </summary>
    public (double Start, double Length) RingtoneWindow(double? sourceSeconds)
    {
        var length = double.IsFinite(RingtoneLength) ? Math.Clamp(RingtoneLength, MinRingtoneLength, MaxRingtoneLength) : DefaultRingtoneLength;
        var start = double.IsFinite(RingtoneStart) ? Math.Max(0, RingtoneStart) : 0;
        if (sourceSeconds is { } total && total > 0)
        {
            if (start >= total)
                start = Math.Max(0, total - length);
            length = Math.Min(length, total - start);
        }
        return (start, length);
    }

    /// <summary>
    /// "Cut a clip": cut exactly at the chosen frames by encoding the clip again (with <see cref="Quality"/>,
    /// <see cref="MaxHeight"/>, <see cref="VideoCodec"/>, …). Off by default: the streams are copied as they are, which
    /// takes a moment and loses nothing, but the clip starts at the key frame before the chosen start.
    /// </summary>
    public bool ExactCut { get; set; }

    /// <summary>
    /// Video → video: a part for every this many seconds of the video (#1259), copied as it is (<see cref="Preset.SplitsVideoOf"/>).
    /// A copy can only break at a key frame, so each part ends at the first one from there on. 0 is off, so presets
    /// saved before it read unchanged.
    /// </summary>
    public int SplitEverySeconds { get; set; }

    /// <summary>
    /// Video → video: the video in this many parts of about the same length (halves, thirds, #1259), copied as it is.
    /// Over <see cref="SplitEverySeconds"/>; 0 or 1 is off.
    /// </summary>
    public int SplitParts { get; set; }

    /// <summary>
    /// Most parts one video is split into (<see cref="SplitEverySeconds"/>, <see cref="SplitParts"/>): a two-hour film
    /// every 10 seconds, already more files than anyone wants in a folder.
    /// </summary>
    public const int MaxSplitParts = 1000;

    /// <summary>True when <see cref="SplitEverySeconds"/> or <see cref="SplitParts"/> asks for parts.</summary>
    [JsonIgnore]
    public bool Splits => SplitParts > 1 || SplitEverySeconds > 0;

    /// <summary>
    /// A clip of a video (<see cref="Preset.CutsClipOf"/>): its parts, their volume and speed, and its fades. Set by the
    /// clip window on the conversion it starts, never on a saved preset.
    /// </summary>
    public ClipEdit? Clip { get; set; }

    /// <summary>
    /// Most pictures one video may become (<see cref="SaveEveryFrame"/>): about an hour at 30 fps, already more than
    /// anyone looks through. A longer video needs a larger <see cref="FrameInterval"/>.
    /// </summary>
    public const long MaxFrames = 100_000;

    /// <summary>Targets the dropped files can be joined into (<see cref="JoinIntoOne"/>, <see cref="Slideshow"/>).</summary>
    public static readonly IReadOnlyList<string> JoinTargets = ["mp4", "m4a"];

    /// <summary>Video targets a numbered image sequence can be encoded into (<see cref="FrameSequence"/>).</summary>
    public static readonly IReadOnlyList<string> FrameSequenceTargets = ["mp4", "mov", "mkv", "webm"];

    /// <summary>Video targets a picture + audio pair can be encoded into (<see cref="PictureAudioVideo"/>).</summary>
    public static readonly IReadOnlyList<string> PictureAudioVideoTargets = ["mp4", "mov", "mkv", "webm"];

    /// <summary>
    /// Video target (<see cref="PictureAudioVideoTargets"/>): exactly one picture and one audio file are combined
    /// into one video matching the audio's length (#2562).
    /// </summary>
    public bool PictureAudioVideo { get; set; }

    /// <summary>
    /// Video target (<see cref="FrameSequenceTargets"/>): dropped numbered images are grouped into sequences by folder,
    /// prefix and extension, sorted numerically, and encoded into one video per sequence at
    /// <see cref="SequenceFrameRate"/> frames per second (#2033).
    /// </summary>
    public bool FrameSequence { get; set; }

    /// <summary>Most frames one <see cref="FrameSequence"/> accepts.</summary>
    public const int MaxSequenceFrames = 100_000;

    /// <summary>Default, lowest and highest frame rates of a <see cref="FrameSequence"/>, in frames per second.</summary>
    public const int DefaultSequenceFrameRate = 25, MinSequenceFrameRate = 1, MaxSequenceFrameRate = 120;

    /// <summary>With <see cref="FrameSequence"/>: output video frame rate in frames per second (1..120, default 25).</summary>
    public int SequenceFrameRate { get; set; } = DefaultSequenceFrameRate;

    /// <summary><see cref="SequenceFrameRate"/> within its limits (a hand-edited preset file may hold anything).</summary>
    [JsonIgnore]
    public int EffectiveSequenceFrameRate => SequenceFrameRate > 0
        ? Math.Clamp(SequenceFrameRate, MinSequenceFrameRate, MaxSequenceFrameRate)
        : DefaultSequenceFrameRate;

    /// <summary>
    /// MP4 or M4A: every dropped video (or audio file) goes, in order and without gaps, into one file named after the
    /// first. Clips that share codecs and picture size are copied; others are encoded to match the first. Audio files
    /// dropped with videos into MP4 become music under them (<see cref="LoopMusic"/>).
    /// </summary>
    public bool JoinIntoOne { get; set; }

    /// <summary>
    /// With <see cref="JoinIntoOne"/> into MP4 (#1402): the audio files among the videos are music, played one after
    /// another under them; this repeats that music from the start until the videos end, where it fades out. Off: the
    /// music stops when the last song ends. The music never plays past the videos either way.
    /// </summary>
    public bool LoopMusic { get; set; }

    /// <summary>
    /// MP4: the dropped pictures become one 1080p video, each shown for <see cref="SlideSeconds"/>, fitted in with
    /// black bars.
    /// </summary>
    public bool Slideshow { get; set; }

    /// <summary>
    /// Most pictures one <see cref="Slideshow"/> takes: every picture is an FFmpeg input, held while the video is encoded.
    /// </summary>
    public const int MaxSlides = 300;

    /// <summary>Shortest and longest time one picture of a <see cref="Slideshow"/> is shown, in seconds.</summary>
    public const double MinSlideSeconds = 0.5, MaxSlideSeconds = 60;

    /// <summary>With <see cref="Slideshow"/>: how long each picture is shown, in seconds.</summary>
    public double SlideSeconds { get; set; } = 3;

    /// <summary>With <see cref="Slideshow"/>: fade from one picture into the next instead of cutting.</summary>
    public bool Crossfade { get; set; } = true;

    /// <summary>With <see cref="Crossfade"/>: how long a fade takes, in seconds (at most half a picture's time).</summary>
    public const double CrossfadeSeconds = 1;

    /// <summary>
    /// Audio target: copy the sound as it is when the target takes its codec (AAC from a phone video into M4A), with
    /// no bitrate, channel or Small quality asking for an encode. Off: always encoded, as before the option existed.
    /// </summary>
    public bool CopyAudioWhenPossible { get; set; }

    /// <summary>
    /// Video and audio: drop the tags (title, artist, dates, location, camera, encoder) and chapters, copying the
    /// streams as they are. Only when the file keeps its format.
    /// </summary>
    public bool RemoveMetadata { get; set; }

    /// <summary>
    /// A DVD-Video disc image's title and tracks, chosen in the "Choose the DVD title" window for one drop; null converts
    /// the longest title with every audio and subtitle track. Set on a copy for that drop only, never on a saved preset; a
    /// retry from history converts the same title and tracks.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DvdChoice? Dvd { get; set; }

    /// <summary><see cref="SlideSeconds"/> within its limits (a hand-edited preset file may hold anything).</summary>
    [JsonIgnore]
    public double SlideDuration => double.IsFinite(SlideSeconds) ? Math.Clamp(SlideSeconds, MinSlideSeconds, MaxSlideSeconds) : 3;

    /// <summary>The fade between two pictures in seconds: 0 without <see cref="Crossfade"/>, never over half a picture's time.</summary>
    [JsonIgnore]
    public double FadeDuration => Crossfade ? Math.Min(CrossfadeSeconds, SlideDuration / 2) : 0;

    /// <summary>
    /// True when any video or audio option asks FFmpeg to re-encode, scale, crop, split, mute, or strip metadata from
    /// a video already in <paramref name="target"/> format (such as a fragmented MP4 HLS playlist converted to MP4 with
    /// "Compress video"). When false, opening an envelope whose inner format is already <paramref name="target"/> is
    /// enough without running FFmpeg.
    /// </summary>
    public bool ReprocessesVideo(string target) =>
        Quality == MediaQuality.Small
        || MaxHeight > 0
        || MaxSizeMb > 0
        || MaxSizePercent > 0
        || VideoBitrateKbps > 0
        || AudioBitrateKbps > 0
        || AudioChannels is 1 or 2
        || RemoveAudio
        || VideoCrop.Crops(CropFrame)
        || MediaCodecs.Effective(target.ToLowerInvariant(), VideoCodec) != VideoCodec.Default
        || TurnUpright
        || HdrVideo == HdrVideo.AlwaysSdr
        || RemoveMetadata
        || Splits
        || Clip is { Parts.Count: > 0 };

    public MediaOptions Clone()
    {
        var copy = (MediaOptions)MemberwiseClone();
        copy.Clip = Clip?.Clone();
        return copy;
    }
}

/// <summary>The title of a DVD-Video disc image to convert and the tracks it keeps (<see cref="MediaOptions.Dvd"/>).</summary>
/// <param name="Title">The title, numbered from 1 as the disc's title table (and FFmpeg's <c>-title</c>) counts them.</param>
/// <param name="AudioTracks">The audio tracks kept, by their number among the title's audio tracks (from 0).</param>
/// <param name="SubtitleTracks">The subtitle tracks kept, by their stream index in the title.</param>
public sealed record DvdChoice(int Title, IReadOnlyList<int> AudioTracks, IReadOnlyList<int> SubtitleTracks);

/// <summary>The kind of moving photo a video becomes (<see cref="MediaOptions.LivePhoto"/>).</summary>
public enum LivePhotoKind
{
    /// <summary>One still frame, as usual.</summary>
    None,
    /// <summary>An iPhone Live Photo: a JPG or HEIC and a MOV with the same name and content identifier.</summary>
    Apple,
    /// <summary>An Android Motion Photo: one JPG with the clip (MP4) appended, described in its XMP.</summary>
    Android,
}

/// <summary>Video codec of a video target. <see cref="Default"/> is the target's usual codec (H.264, VP9 for WebM, ...).</summary>
public enum VideoCodec
{
    Default,
    /// <summary>H.265 / HEVC (x265): about half the size of H.264 at the same quality.</summary>
    Hevc,
    /// <summary>AV1 (SVT-AV1, or libaom): smaller still, slower to encode.</summary>
    Av1,
    /// <summary>HAP (DXT1, MOV): GPU-decoded live-visuals codec, smallest HAP flavour, opaque.</summary>
    Hap,
    /// <summary>HAP Alpha (DXT5, MOV): HAP with an alpha channel for transparency.</summary>
    HapAlpha,
    /// <summary>HAP Q (DXT5-YCoCg, MOV): higher picture quality than HAP, larger files.</summary>
    HapQ,
}

/// <summary>What an HDR video becomes in a video target (<see cref="MediaOptions.HdrVideo"/>).</summary>
public enum HdrVideo
{
    /// <summary>
    /// SDR where the video is encoded in any codec but HEVC and AV1, the two Filee writes HDR in, and in these too for
    /// a join of clips that don't all have the same HDR.
    /// </summary>
    Automatic,
    /// <summary>SDR everywhere, also where the video could have been copied.</summary>
    AlwaysSdr,
    /// <summary>The colours as they are, however they are written.</summary>
    KeepHdr,
}

/// <summary>Audio codec of an audio target. <see cref="Default"/> is the target's usual codec (AAC for M4A, ...).</summary>
public enum AudioCodec
{
    Default,
    /// <summary>Apple Lossless in M4A / M4B.</summary>
    Alac,
}

/// <summary>Which targets take which codecs besides their default one.</summary>
public static class MediaCodecs
{
    /// <summary>The video codecs <paramref name="target"/> can be written with; only Default for most targets.</summary>
    public static IReadOnlyList<VideoCodec> VideoCodecsFor(string target) => target switch
    {
        // AV1 in MP4 plays in browsers, Android and Windows; QuickTime (MOV) has no AV1 mapping.
        "mp4" or "m4v" or "mkv" => [VideoCodec.Default, VideoCodec.Hevc, VideoCodec.Av1],
        "mov" => [VideoCodec.Default, VideoCodec.Hevc, VideoCodec.Hap, VideoCodec.HapAlpha, VideoCodec.HapQ],
        // The WebM specification allows VP8, VP9 and AV1.
        "webm" => [VideoCodec.Default, VideoCodec.Av1],
        _ => [VideoCodec.Default],
    };

    /// <summary>The audio codecs <paramref name="target"/> can be written with; only Default for most targets.</summary>
    public static IReadOnlyList<AudioCodec> AudioCodecsFor(string target) => target switch
    {
        "m4a" or "m4b" => [AudioCodec.Default, AudioCodec.Alac],
        _ => [AudioCodec.Default],
    };

    /// <summary>The codec <paramref name="target"/> is written with: the chosen one if the target takes it, else Default.</summary>
    public static VideoCodec Effective(string target, VideoCodec codec) =>
        VideoCodecsFor(target).Contains(codec) ? codec : VideoCodec.Default;

    /// <summary>True when <paramref name="codec"/> is one of the three HAP flavours.</summary>
    public static bool IsHap(VideoCodec codec) => codec is VideoCodec.Hap or VideoCodec.HapAlpha or VideoCodec.HapQ;

    /// <summary>True when <paramref name="target"/> with <paramref name="codec"/> is written as one of the HAP flavours.</summary>
    public static bool IsHap(string target, VideoCodec codec) => IsHap(Effective(target, codec));

    /// <summary>Video targets whose usual codec is H.264 (the others have their container's own: VP9, MPEG-2, …).</summary>
    public static IReadOnlySet<string> H264Targets { get; } = new HashSet<string> { "mp4", "m4v", "mov", "mkv", "flv", "ts", "m2ts", "3gp", "3g2" };

    /// <summary>
    /// True when <paramref name="target"/> with <paramref name="codec"/> is written as H.264, HEVC or AV1, the codecs
    /// <see cref="MediaOptions.HardwareEncoding"/> applies to.
    /// </summary>
    public static bool TakesHardwareEncoding(string target, VideoCodec codec) => Effective(target, codec) switch
    {
        VideoCodec.Hevc or VideoCodec.Av1 => true,
        VideoCodec.Default => H264Targets.Contains(target),
        _ => false,
    };

    /// <summary>The codec <paramref name="target"/> is written with: the chosen one if the target takes it, else Default.</summary>
    public static AudioCodec Effective(string target, AudioCodec codec) =>
        AudioCodecsFor(target).Contains(codec) ? codec : AudioCodec.Default;
}

/// <summary>Sample format of a WAV file. 16-bit PCM is what every player reads (and was the only one before 1.6).</summary>
public enum WavSampleFormat
{
    Pcm16,
    Pcm8,
    Pcm24,
    Pcm32,
    Float32,
}

/// <summary>How hard archives are compressed.</summary>
public enum ArchiveLevel
{
    /// <summary>No compression (fast, for already compressed files).</summary>
    Store,
    Fast,
    Normal,
    Maximum,
}

/// <summary>Archive options.</summary>
public sealed class ArchiveOptions
{
    /// <summary>Filesystem used for ISO creation; absent values retain Joliet.</summary>
    public IsoFileSystem IsoFileSystem { get; set; }
    /// <summary>Custom ISO volume label; empty uses the input name.</summary>
    public string IsoVolumeLabel { get; set; } = "";
    public bool AskIsoVolumeLabel { get; set; }
    /// <summary>Put all dropped files into one archive instead of one archive per file.</summary>
    public bool CombineIntoOne { get; set; }

    public ArchiveLevel Level { get; set; } = ArchiveLevel.Normal;

    public ArchiveOptions Clone() => (ArchiveOptions)MemberwiseClone();
}

/// <summary>Filesystems available when creating a disc image.</summary>
public enum IsoFileSystem
{
    /// <summary>ISO 9660 with Joliet, the existing default.</summary>
    Joliet,
    /// <summary>Universal Disk Format revision 2.01.</summary>
    Udf201,
}

/// <summary>How a raster image is traced.</summary>
public enum TracingMode
{
    /// <summary>The image is reduced to <see cref="TracingOptions.Colors"/> colours, each traced as stacked shapes.</summary>
    Color,
    /// <summary>Dark pixels become black shapes on a transparent background (logos, signatures, scans).</summary>
    BlackAndWhite,
}

/// <summary>Raster → vector tracing options.</summary>
public sealed class TracingOptions
{
    /// <summary>Smallest and largest <see cref="Colors"/>.</summary>
    public const int MinColors = 2, MaxColors = 64;

    public TracingMode Mode { get; set; } = TracingMode.Color;

    /// <summary>Number of colours in <see cref="TracingMode.Color"/> mode (2–64).</summary>
    public int Colors { get; set; } = 16;

    /// <summary>
    /// 0–100: low values smooth the outlines and drop specks, high values follow the pixels more closely and keep
    /// small details.
    /// </summary>
    public int Detail { get; set; } = 50;

    /// <summary>
    /// Keep the SVG's path commands under what laser software takes (#1917): a picture that gives more is traced again
    /// with less detail. Off by default, so an SVG for anything else keeps its detail.
    /// </summary>
    public bool LimitPathCommands { get; set; }

    public TracingOptions Clone() => (TracingOptions)MemberwiseClone();
}

/// <summary>The AutoCAD version a DWG or DXF is written in (#489).</summary>
public enum CadVersion
{
    /// <summary>AutoCAD 2018 (AC1032): still current in AutoCAD 2026.</summary>
    AutoCad2018,
    AutoCad2013,
    AutoCad2010,
    /// <summary>A DWG is written as 2004, which AutoCAD 2007 opens: ACadSharp can't write a 2007 DWG.</summary>
    AutoCad2007,
    AutoCad2004,
    AutoCad2000,
    /// <summary>The version of the drawing converted, within what can be written (2000–2018).</summary>
    SameAsSource,
}

/// <summary>How a DWG or DXF drawn to PDF, SVG or a picture is coloured (#411), like a plot style in AutoCAD.</summary>
public enum CadColors
{
    /// <summary>The drawing's own colours; only white lines turn black on the white page.</summary>
    AsDrawn,
    /// <summary>
    /// Lines, text and arrowheads in black like monochrome.ctb; filled hatches in the gray of their brightness, so a
    /// light fill doesn't become a black block.
    /// </summary>
    BlackAndWhite,
    /// <summary>Every colour as the gray of its brightness, lines and text kept dark enough to read.</summary>
    Grayscale,
}

/// <summary>Options for DWG and DXF: the version they are written in and the colours they are drawn in.</summary>
public sealed class CadOptions
{
    /// <summary>A version from a newer Filee reads as <see cref="CadVersion.AutoCad2018"/>.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<CadVersion>))]
    public CadVersion Version { get; set; }

    /// <summary>
    /// Colours of a drawing rendered to PDF, SVG or a picture. Filee 2.1.0 skips the property it doesn't know, and
    /// a choice from a newer Filee reads as <see cref="CadColors.AsDrawn"/>.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<CadColors>))]
    public CadColors Colors { get; set; }

    public CadOptions Clone() => (CadOptions)MemberwiseClone();
}

/// <summary>What a G-code file (3D printer or CNC) shows when it becomes a picture, an SVG or a PDF.</summary>
public enum GcodeView
{
    /// <summary>The toolpath seen from above.</summary>
    Top,
    /// <summary>The toolpath seen from the front left corner, above the bed, so the height of the print shows.</summary>
    Isometric,
    /// <summary>
    /// The preview the slicer saved in the file (PrusaSlicer, Cura, OrcaSlicer, Bambu Studio …), for pictures; the
    /// toolpath from above for SVG and PDF, and for a file without one.
    /// </summary>
    Thumbnail,
}

/// <summary>Options for G-code files drawn into a PDF, SVG or picture.</summary>
public sealed class GcodeOptions
{
    /// <summary>A choice from a newer Filee reads as <see cref="GcodeView.Top"/>.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<GcodeView>))]
    public GcodeView View { get; set; }

    public GcodeOptions Clone() => (GcodeOptions)MemberwiseClone();
}

/// <summary>
/// Options of a <see cref="PresetKind.RunProgram"/> preset: the user's own program, how it is called, and how long it
/// may take. Nothing ships with such a preset and none is downloaded; one only exists once the user made it.
/// </summary>
public sealed class ProgramOptions
{
    /// <summary>Absolute path of the program to start, picked with a file dialog.</summary>
    public string Executable { get; set; } = "";

    /// <summary>
    /// The command line, with <see cref="ProgramTool"/> placeholders (<c>{input}</c>, <c>{inputs}</c>, <c>{name}</c>,
    /// <c>{ext}</c>, <c>{dir}</c>, <c>{output}</c>, <c>{outputDir}</c>) expanded into single arguments, except
    /// <c>{inputs}</c>, which becomes one argument per path. Never a shell.
    /// </summary>
    public string Arguments { get; set; } = "";

    /// <summary>Run once with all dropped files (<c>{inputs}</c>) instead of once per file (<c>{input}</c>).</summary>
    public bool AllFiles { get; set; }

    /// <summary>How long the program may run before it is killed; 0 for the default of ten minutes.</summary>
    public int TimeoutSeconds { get; set; }

    /// <summary>
    /// Canonical format ids the preset takes (<see cref="Formats.FormatRegistry"/>), e.g. <c>xlsx</c>; empty for all of
    /// them. <see cref="Formats.FormatRegistry.Folder"/> makes a dropped folder pass as its own path instead of being
    /// expanded into its files — the program then walks it (issue #966).
    /// </summary>
    public List<string> Accepts { get; set; } = [];

    /// <summary>True if a dropped folder is passed as its path (its formats include <see cref="Formats.FormatRegistry.Folder"/>).</summary>
    [JsonIgnore]
    public bool AcceptsFolders => Accepts.Any(a => string.Equals(a, Formats.FormatRegistry.Folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>True if the preset takes any format at all (no list: every file, no folder).</summary>
    [JsonIgnore]
    public bool AcceptsEverything => Accepts.Count == 0;

    public ProgramOptions Clone() => new()
    {
        Executable = Executable,
        Arguments = Arguments,
        AllFiles = AllFiles,
        TimeoutSeconds = TimeoutSeconds,
        Accepts = [.. Accepts],
    };
}

/// <summary>Options for offline AI document translation.</summary>
public sealed class TranslateOptions
{
    public bool Enabled { get; set; }
    public string TargetLanguage { get; set; } = "en";
    public string SourceLanguage { get; set; } = "auto";
    public string? Model { get; set; }

    public TranslateOptions Clone() => (TranslateOptions)MemberwiseClone();
}

/// <summary>Options for local AI image upscaling (Real-ESRGAN / NCNN).</summary>
public sealed class UpscaleOptions
{
    /// <summary>Tile sizes offered in the UI, in pixels (0 = automatic, let the upscaler pick).</summary>
    public static readonly IReadOnlyList<int> TileSizes = [0, 512, 256, 128, 64, 32];

    /// <summary>True for a name a model id can have, the shared-preset rule; a custom model's name is checked with it (#1869).</summary>
    public static bool IsModelId(string id) => Gallery.SharedText.ModelId(id) is null;

    public bool Enabled { get; set; }
    public string? Model { get; set; }
    public int Scale { get; set; } = 4;

    /// <summary>
    /// Tile size in pixels passed to <c>upscayl-bin</c> via <c>-t</c>. <c>0</c> (the default) lets the upscaler pick
    /// automatically; smaller tiles use less GPU memory at the cost of speed.
    /// </summary>
    public int TileSize { get; set; }

    /// <summary>
    /// Returns <paramref name="tileSize"/> when it is one of <see cref="TileSizes"/>, otherwise <c>0</c> (automatic).
    /// </summary>
    public static int EffectiveTileSize(int tileSize) => TileSizes.Contains(tileSize) ? tileSize : 0;

    public UpscaleOptions Clone() => (UpscaleOptions)MemberwiseClone();
}
