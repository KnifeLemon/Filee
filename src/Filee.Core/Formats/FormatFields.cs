// Who makes each format (its fields) and how widely it is made today (its grade), issue #844.
// The field switches of #806 ask IsShown; FormatCategory stays as it is, so engines, routes and the CLI don't see this.
// Adding a format: put its id in one grade list below and, if people outside its category's field commonly make it or it
// belongs to a field that can be turned off, give it an Overlaps row. A new output format graded specialist or legacy
// belongs only to fields that can be turned off and are off by default.

using Filee.Core.Presets;

namespace Filee.Core.Formats;

/// <summary>
/// How widely files in a format are made today, whether or not Filee can write it. Check legacy first, then everyday,
/// then specialist; anything else is general.
/// </summary>
public enum FormatGrade
{
    /// <summary>Made by mainstream consumer setups by default (stock OS and phone apps, major web services, a
    /// country's de facto office suite).</summary>
    Everyday,

    /// <summary>Made across fields, but not a mainstream default.</summary>
    General,

    /// <summary>The common ways of making it are in one or more specialist fields.</summary>
    Specialist,

    /// <summary>Replaced by a successor, and hardly anyone makes new files in it.</summary>
    Legacy,
}

/// <summary>A group of people who make formats. Fields that can be turned off hide the formats only they make.</summary>
/// <param name="Id">Lower-case id: a category name (<c>image</c>, <c>model3d</c>) or one of the extra fields.</param>
/// <param name="CanTurnOff">Whether a user can turn the field off.</param>
/// <param name="OnByDefault">Whether the field is on in a new install.</param>
public sealed record FormatField(string Id, bool CanTurnOff, bool OnByDefault);

/// <summary>Fields and grades of every format, and whether a format is shown with some fields turned off.</summary>
public static class FormatFields
{
    private static readonly HashSet<string> TurnOffCategories = new(["cad", "model3d", "geo", "font"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Every field: one per category (named after it), then the fields that aren't categories.</summary>
    public static IReadOnlyList<FormatField> All { get; } =
    [
        .. Enum.GetValues<FormatCategory>().Select(category => category.ToString().ToLowerInvariant())
            .Select(id => TurnOffCategories.Contains(id) ? new FormatField(id, true, false) : new FormatField(id, false, true)),
        new("game", true, false),
        new("design", true, false),
        new("science", true, false),
        // On: off would hide TAR, GZ, YAML, ... in new installs (decided in #846's review, docs/FORMAT-RULES.md).
        new("developer", true, true),
        new("writing", true, false),
        new("video-pro", true, false),
        new("audio-pro", true, false),
        new("legacy", true, false),
    ];

    private static readonly Dictionary<string, FormatField> FieldsById = All.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, FormatGrade> Grades = BuildGrades(
    [
        (FormatGrade.Everyday,
        [
            "png", "jpg", "webp", "gif", "heic", "pdf", "docx", "hwpx", "hwp", "xlsx", "csv", "pptx", "txt", "mp4",
            "mov", "mp3", "m4a", "wav", "zip"
        ]),
        (FormatGrade.General,
        [
            "tiff", "bmp", "ico", "avif", "jxl", "tga", "apng", "jxr", "livp", "exe", "svg", "svgz", "emf", "vsd", "odg", "canvas", "excalidraw", "xmind", "drawio",
            "docm", "dotx", "dotm", "doc", "wbk", "odt", "ott", "rtf", "wps", "ofd", "xps", "oxps", "abw", "pages", "pub", "eml", "msg", "pst",
            "p7m", "bak", "xlsm", "xltx", "xls", "xlsb", "ods", "ots", "tsv", "et", "numbers", "pptm", "potx", "potm", "ppsx", "ppsm", "ppt",
            "odp", "otp", "key", "dps", "md", "html", "mhtml", "opml", "json", "xml", "vcf", "ics", "epub", "kepub",
            "azw3", "fb2", "cbz", "cbr", "cb7", "cbt", "cbc", "m4v", "mkv", "webm", "avi", "wmv", "mpg", "ts",
            "m2ts", "ogv", "m4b", "m4r", "aac", "flac", "ogg", "opus", "wma", "aiff", "weba", "mka", "qta", "7z", "rar",
            "dmg", "iso", "img", "alz", "egg", "split", "dxf", "srt", "vtt", "smi", "lrc",
            "krc", "sbv"
        ]),
        (FormatGrade.Specialist,
        [
            "jp2", "psd", "psb", "ppm", "icns", "qoi", "dds", "cur", "xpm", "xbm", "pam", "pfm", "miff", "dcm",
            "aseprite", "exr", "hdr", "dpx", "fits", "hgt", "xcf", "kra", "ora", "pdn", "pal", "gpl", "act", "raw", "eps", "ps", "ai", "cdr", "cgm", "plt", "dst", "jef", "pes", "fodg",
            "10o", "101", "a100", "bro", "csd", "emb-dat", "dsb", "dsz", "emd", "exp", "exy", "fxy", "gt", "hus", "inb", "iqp",
            "emb-jefplus", "emb-jpx", "ksm", "m3", "max", "mit", "new", "emb-pcd", "pcq", "pcm", "pcs", "pec", "phb", "phc",
            "pmu", "pum", "sew", "sef", "shv", "emb-spx", "sst", "stc", "stx", "emb-tap", "tbf", "u01", "vip", "vp3", "vp4",
            "xxx", "z01", "zhs", "zxy",
            "fodt", "fods", "fodp", "omv", "rst", "tex", "org", "adoc", "typ", "mediawiki", "dbk", "ipynb", "textile", "man",
            "jsonl", "yaml", "toml", "har", "plist", "mdb", "scel", "ris", "bib", "nex", "fasta", "phy", "dna", "gb", "fcpxml", "fcp7xml", "mol", "htmlz", "txtz", "chm", "dv", "mxf", "y4m", "ivf", "nut", "cavs", "usm", "m4s", "m3u8", "dav", "nov", "bik",
            "h265", "h264", "ac3", "caf", "mp2", "dss", "wv", "tta", "w64", "eac3", "ape", "tak", "dsf", "dff",
            "dts", "tar", "tgz", "tbz2", "txz", "tar7z", "tlz", "tzst", "gz", "bz2", "xz", "lz", "lzma", "zst", "jar", "zxp", "nupkg", "apks",
            "aab", "msix", "msi", "mcpack", "mcaddon", "mcworld", "mctemplate", "mrpack", "cab", "gerber",
            "cpio", "deb", "rpm", "dwg", "dwfx", "ttf", "otf", "ttc", "woff", "woff2", "ass", "ssa", "ttml", "scc", "sup", "idx", "glb", "gltf",
            "stl", "obj", "3mf", "ply", "fbx", "3ds", "step", "gcode", "geojson", "kml", "kmz", "gpx", "shp", "fit", "osm", "gpkg", "rtz", "xm", "it", "mid", "musicxml", "mxl", "aup4", "ani", "vtf", "blp", "gma", "vpk", "bsp", "rbxl", "rbxlx", "rbxm", "rbxmx", "mdl", "smd", "cue"
        ]),
        (FormatGrade.Legacy,
        [
            "mng", "pcx", "wbmp", "sgi", "ras", "pcd", "cal", "ilbm", "wmf", "dot", "wpd", "lwp", "sdw", "cwk", "mcw", "602", "psw",
            "xlt", "sdc", "sda", "mobi", "azw", "azw4", "prc", "lit", "lrf", "pdb", "pml", "rb", "snb", "tcr", "oeb",
            "flv", "3gp", "3g2", "vob", "ifo", "mod", "rm", "swf", "wtv", "flc", "amr", "gsm", "au", "voc", "mpc", "spx", "tz", "z",
            "lha", "arj", "eot", "fon", "sub", "s3m"
        ]),
    ]);

    // Formats whose fields differ from their category's. A row replaces the category's field, it doesn't add to it.
    private static readonly Dictionary<string, FormatField[]> Overlaps = BuildOverlaps(
    [
        // Layout, print, photo post-production, signs and embroidery.
        (["psd", "psb", "exr", "hdr", "dpx", "xcf", "kra", "ora", "pdn", "raw", "eps", "ps", "ai", "cdr", "plt", "dst", "jef", "pes",
          "10o", "101", "a100", "bro", "csd", "emb-dat", "dsb", "dsz", "emd", "exp", "exy", "fxy", "gt", "hus", "inb", "iqp",
          "emb-jefplus", "emb-jpx", "ksm", "m3", "max", "mit", "new", "emb-pcd", "pcq", "pcm", "pcs", "pec", "phb", "phc",
          "pmu", "pum", "sew", "sef", "shv", "emb-spx", "sst", "stc", "stx", "emb-tap", "tbf", "u01", "vip", "vp3", "vp4",
          "xxx", "z01", "zhs", "zxy"], ["design"]),
        // Colour palettes: GIMP's and Photoshop's for design work; .pal also from retro games and their mods.
        (["gpl", "act"], ["design"]),
        (["pal"], ["design", "game"]),
        // Game textures and cutscenes, Minecraft packs and modpacks, emulator disc images.
        (["dds", "vtf", "blp", "usm", "bik", "mcpack", "mcaddon", "mcworld", "mctemplate", "mrpack", "gma", "vpk", "bsp", "mdl", "smd", "cue"], ["game"]),
        // Roblox places and models hold game scripts made by game developers and developers in general (#2267).
        (["rbxl", "rbxlx", "rbxm", "rbxmx"], ["game", "developer"]),
        // Aseprite and LibreSprite sprites (#2351): pixel art for games and design work.
        (["aseprite"], ["game", "design"]),
        // Medical imaging and astronomy.
        (["dcm", "fits"], ["science"]),
        // SRTM elevation tiles: read as images/GeoTIFFs, made for maps and GIS.
        (["hgt"], ["geo"]),
        // Sequence alignments and DNA sequences: phylogenetics and bioinformatics.
        (["nex", "fasta", "phy", "dna", "gb"], ["science"]),
        // jamovi statistical data sets (statistics).
        (["omv"], ["science"]),
        // Chemical structure files (MDL MOL V2000).
        (["mol"], ["science"]),
        // Software work: raw image formats of graphics tools, app icons and cursors, config and data files, flat XML
        // ODF for version control, man pages, streaming playlists and segments, packages and compressed archives.
        ([
            "ppm", "icns", "qoi", "cur", "ani", "xpm", "xbm", "pam", "pfm", "miff", "fodg", "fodt", "fods", "fodp", "man",
            "jsonl", "yaml", "toml", "har", "plist", "mdb", "m4s", "m3u8", "tar", "tgz", "tbz2", "txz", "tar7z", "tlz", "tzst", "gz", "bz2", "xz",
            "lz", "lzma", "zst", "jar", "zxp", "nupkg", "apks", "aab", "msix", "msi", "cab", "cpio", "deb", "rpm"
        ], ["developer"]),
        // Markup sources, papers and outlines, maintenance-doc drawings (CGM), Calibre's ebook formats.
        (["cgm", "rst", "tex", "org", "adoc", "typ", "mediawiki", "dbk", "textile", "htmlz", "txtz"], ["writing"]),
        // Sogou Pinyin cell dictionaries: word lists for Chinese input, made by people who write in Chinese.
        (["scel"], ["writing"]),
        // Lists of references: collected for papers, by researchers.
        (["ris", "bib"], ["writing", "science"]),
        // Broadcast and editing masters, editing timelines, broadcast audio and captions, fansub and delivery subtitles,
        // CCTV and raw streams.
        ([
            "dv", "mxf", "y4m", "ivf", "nut", "cavs", "dav", "nov", "h265", "h264", "fcpxml", "fcp7xml", "ac3", "mp2", "eac3", "dts", "ass", "ssa", "ttml", "scc", "sup", "idx"
        ], ["video-pro"]),
        // Lossless archiving, recorders, music notation (MIDI, MusicXML, MXL) and Audacity projects.
        (["dss", "wv", "tta", "w64", "ape", "tak", "dsf", "dff", "mid", "musicxml", "mxl", "aup4"], ["audio-pro"]),
        // 3D printing exports from CAD designs (STL, 3MF) and CAD models handed to renderers (OBJ).
        (["stl", "obj", "3mf"], ["model3d", "cad"]),
        // G-code: what slicers make for 3D printers and CAM programs for CNC machines.
        (["gcode", "step"], ["model3d", "cad"]),
        // JPEG 2000: digital cinema, archives and medical imaging.
        (["jp2"], ["design", "science"]),
        // Jupyter notebooks: development and data science.
        (["ipynb"], ["developer", "science"]),
        // Core Audio: app sound assets, and Apple Loops made by musicians.
        (["caf"], ["developer", "audio-pro"]),
        // Compiled help files for programs.
        (["chm"], ["writing", "developer"]),
        // Replaced by a successor and hardly made any more.
        ([
            "mng", "pcx", "wbmp", "sgi", "ras", "wmf", "dot", "wpd", "lwp", "sdw", "cwk", "mcw", "602", "psw", "xlt",
            "sdc", "sda", "mobi", "azw", "azw4", "prc", "lit", "lrf", "pdb", "pml", "rb", "snb", "tcr", "oeb", "flv",
            "3gp", "3g2", "vob", "ifo", "mod", "rm", "swf", "wtv", "amr", "gsm", "au", "voc", "spx", "tz", "z", "lha", "arj",
            "sub"
        ], ["legacy"]),
        // Kodak Photo CD.
        (["pcd"], ["legacy", "design"]),
        // CALS raster (MIL-PRF-28002): archival black-and-white scans of engineering and defence drawings.
        (["cal"], ["legacy", "cad"]),
        // FLIC: Autodesk Animator's animations, also the cutscenes of DOS games.
        (["flc"], ["legacy", "game"]),
        // IFF ILBM / PBM: Deluxe Paint pictures on Amiga and MS-DOS, also retro game art.
        (["ilbm"], ["legacy", "game"]),
        // Musepack, and Scream Tracker 3 modules, which Impulse Tracker's IT replaced.
        (["mpc", "s3m"], ["legacy", "audio-pro"]),
        // Tracker modules: made in trackers (MilkyTracker, OpenMPT) by musicians, also for game soundtracks.
        (["xm", "it"], ["audio-pro", "game"]),
        // EOT gave way to WOFF, FON to TrueType.
        (["eot", "fon"], ["legacy", "font"]),
        // Alpha-channel image sequences in video and motion graphics, as well as game textures.
        (["tga"], ["image", "game"]),
        // Vector tools make it for laser cutting, plotters and CNC, not only CAD.
        (["dxf"], ["cad", "vector"]),
        // Autodesk sheets: a CAD field, so turning CAD off hides it; its pages still land on the office donut.
        (["dwfx"], ["cad"]),
        // The video and audio donuts make it (subtitle extraction, AI captions).
        (["srt"], ["subtitle", "video", "audio"]),
    ]);

    /// <summary>The fields a format belongs to: its Overlaps row, or else its category's field.</summary>
    public static IReadOnlyList<FormatField> Of(FileFormat format) =>
        Overlaps.TryGetValue(format.Id, out var fields) ? fields : [FieldsById[format.Category.ToString()]];

    /// <summary>The grade of a format. The <see cref="FormatRegistry.Folder"/> target is not a format and has none.</summary>
    public static FormatGrade GradeOf(FileFormat format) =>
        Grades.TryGetValue(format.Id, out var grade) ? grade : throw new KeyNotFoundException($"Format '{format.Id}' has no grade.");

    /// <summary>
    /// Whether a format is shown when the given fields are turned off: hidden only when every field it belongs to can be
    /// turned off and is off. Ids that aren't formats (<c>*</c> for "same as source") and the folder target are always
    /// shown; turned-off ids of fields that can't be turned off, or don't exist, are ignored. Ids ignore case.
    /// </summary>
    public static bool IsShown(string formatId, IReadOnlySet<string> turnedOff)
    {
        // The folder target belongs to the archive field, which can't be turned off today; this keeps "Extract" if it can.
        if (FormatRegistry.FindById(formatId) is not { } format || format.Id == FormatRegistry.Folder)
            return true;
        return Of(format).Any(field => !field.CanTurnOff || !turnedOff.Contains(field.Id, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether a preset is shown when the given fields are turned off: both its target format and any extra field its
    /// options tie it to (<see cref="Preset.FieldId"/>) must be shown.
    /// </summary>
    /// <remarks>A preset that needs AI isn't shown while the administrator policy turns AI off (#1592).</remarks>
    public static bool IsShown(Preset preset, IReadOnlySet<string> turnedOff)
    {
        if (preset.UsesAi && Platform.AiPolicy.DisablesAi)
            return false;
        if (!IsShown(preset.TargetFormat, turnedOff))
            return false;
        if (preset.FieldId is { } fieldId && FieldsById.TryGetValue(fieldId, out var field))
            return !field.CanTurnOff || !turnedOff.Contains(field.Id, StringComparer.OrdinalIgnoreCase);
        return true;
    }

    private static Dictionary<string, FormatGrade> BuildGrades((FormatGrade Grade, string[] Ids)[] lists)
    {
        var grades = new Dictionary<string, FormatGrade>(StringComparer.OrdinalIgnoreCase);
        foreach (var (grade, ids) in lists)
            foreach (var id in ids)
                grades.Add(FormatRegistry.Get(id).Id, grade);
        return grades;
    }

    private static Dictionary<string, FormatField[]> BuildOverlaps((string[] Ids, string[] Fields)[] rows)
    {
        var overlaps = new Dictionary<string, FormatField[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ids, fields) in rows)
            foreach (var id in ids)
                overlaps.Add(FormatRegistry.Get(id).Id, [.. fields.Select(f => FieldsById[f])]);
        return overlaps;
    }
}
