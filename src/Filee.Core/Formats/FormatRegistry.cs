// Central list of supported formats and extension lookup.
// To add a new format: add one line to Known and give at least one converter an edge for it. Then give it a grade, and
// any fields beyond its category's, in FormatFields.

namespace Filee.Core.Formats;

/// <summary>Lookup table of every format Filee knows about.</summary>
public static class FormatRegistry
{
    /// <summary>Pseudo format id folders are classified with at input handling; not a known format and never a target in Juanvert.</summary>
    public const string Folder = "folder";

    /// <summary>
    /// Windows programs and libraries (.exe, .dll), read as the icon Explorer shows for them (#1188). They are never run.
    /// </summary>
    public const string Program = "exe";

    /// <summary>All known formats. Order is the order shown in format pickers.</summary>
    public static IReadOnlyList<FileFormat> Known { get; } =
    [
        // Raster images
        new("png", "PNG", FormatCategory.Image, ["png", "png_large"]),
        // Insta360 .insp photos (#711) are JPEGs of both fisheye circles; stitching them needs Insta360's lens data.
        new("jpg", "JPG", FormatCategory.Image, ["jpg", "jpeg", "jpe", "jfif", "jif", "insp", "jpg_large"]),
        new("webp", "WEBP", FormatCategory.Image, ["webp"]),
        new("tiff", "TIFF", FormatCategory.Image, ["tiff", "tif"]),
        new("bmp", "BMP", FormatCategory.Image, ["bmp", "dib"]),
        new("gif", "GIF", FormatCategory.Image, ["gif"]),
        new("ico", "ICO", FormatCategory.Image, ["ico"]),
        new("avif", "AVIF", FormatCategory.Image, ["avif"]),
        // Input only in Juanvert: HEIC is read (Magick/WIC) but never written, so it is not offered as a target.
        new("heic", "HEIC", FormatCategory.Image, ["heic", "heif", "hif"], Writable: false),
        new("jxl", "JPEG XL", FormatCategory.Image, ["jxl"]),
        new("jp2", "JPEG 2000", FormatCategory.Image, ["jp2", "j2k", "jpf", "jpx"]),
        new("psd", "PSD", FormatCategory.Image, ["psd"]),
        new("psb", "PSB", FormatCategory.Image, ["psb"]),
        new("tga", "TGA", FormatCategory.Image, ["tga", "icb", "vda", "vst"]),
        new("ppm", "PPM", FormatCategory.Image, ["ppm", "pgm", "pbm", "pnm"]),
        new("icns", "ICNS", FormatCategory.Image, ["icns"]),
        new("apng", "APNG", FormatCategory.Image, ["apng"]),
        new("mng", "MNG", FormatCategory.Image, ["mng"]),
        new("qoi", "QOI", FormatCategory.Image, ["qoi"]),
        new("dds", "DDS", FormatCategory.Image, ["dds"]),
        new("pcx", "PCX", FormatCategory.Image, ["pcx"]),
        new("cur", "CUR", FormatCategory.Image, ["cur"]),
        // Windows animated cursor (#1365), read by Filee: every step with its time, or the first one as a picture.
        new("ani", "Animated cursor (ANI)", FormatCategory.Image, ["ani"], Writable: false),
        new("xpm", "XPM", FormatCategory.Image, ["xpm"]),
        new("xbm", "XBM", FormatCategory.Image, ["xbm"]),
        new("wbmp", "WBMP", FormatCategory.Image, ["wbmp"]),
        new("pam", "PAM", FormatCategory.Image, ["pam"]),
        new("pfm", "PFM", FormatCategory.Image, ["pfm"]),
        new("sgi", "SGI", FormatCategory.Image, ["sgi", "rgb", "rgba", "bw"]),
        new("ras", "Sun Raster", FormatCategory.Image, ["ras", "sun"]),
        new("miff", "MIFF", FormatCategory.Image, ["miff"]),
        new("dcm", "DICOM", FormatCategory.Image, ["dcm", "dicom"], Writable: false),
        new("pcd", "Photo CD", FormatCategory.Image, ["pcd"], Writable: false),
        new("exr", "OpenEXR", FormatCategory.Image, ["exr"], Writable: false),
        new("hdr", "Radiance HDR", FormatCategory.Image, ["hdr"], Writable: false),
        // Astronomy pictures from telescope cameras and stacking software, read by Filee itself (issue #460). ".fit" is
        // left to Garmin's FIT activity files (issue #451).
        new("fits", "FITS", FormatCategory.Image, ["fits", "fts"], Writable: false),
        // NASA SRTM / DEM elevation tiles (#1793): headerless square grids of big-endian signed 16-bit metres, read by
        // Filee itself into signed 16-bit GeoTIFFs or stretched grayscale pictures.
        new("hgt", "SRTM elevation tile", FormatCategory.Image, ["hgt"], Writable: false),
        // CALS Type 1 raster drawings (MIL-PRF-28002, #2175): 2048-byte ASCII header over CCITT Group 4 black-and-white
        // image data, read by Filee itself into PDF (embedded directly) or TIFF and other picture formats.
        new("cal", "CALS raster", FormatCategory.Image, ["cal", "cals"], Writable: false),
        // Read on Windows only, with its own codec (HDR screenshots of Windows are JPEG XR).
        new("jxr", "JPEG XR", FormatCategory.Image, ["jxr", "wdp", "hdp"], Writable: false),
        // GIMP's own file, read and written by Filee: layers merged for other pictures, kept between XCF, PDN and PSD.
        new("xcf", "GIMP (XCF)", FormatCategory.Image, ["xcf"]),
        // Krita's own file (#903): a ZIP whose merged picture (mergedimage.png) is read, as Krita shows it. ".kra~" is the
        // backup Krita keeps of the previous save, the same file under another name (#1077).
        new("kra", "Krita (KRA)", FormatCategory.Image, ["kra", "kra~"], Writable: false),
        // Paint.NET's own file, read and written by Filee: layers merged for other pictures, kept between PDN and PSD.
        new("pdn", "Paint.NET (PDN)", FormatCategory.Image, ["pdn"]),
        // Valve's texture for the Source engine (Garry's Mod, Counter-Strike: Source, Team Fortress 2), read and written by
        // Filee: DXT1 or DXT5 with every mipmap, the frames of an animated texture.
        new("vtf", "Valve Texture (VTF)", FormatCategory.Image, ["vtf"]),
        // Blizzard's texture for Warcraft III and World of Warcraft, read by Filee: JPEG, palette and DXT.
        new("blp", "Blizzard Texture (BLP)", FormatCategory.Image, ["blp"], Writable: false),
        // Deluxe Paint pictures (Amiga IFF-ILBM and MS-DOS PBM, #2264), read by Filee itself.
        new("ilbm", "IFF ILBM (Deluxe Paint)", FormatCategory.Image, ["lbm", "ilbm", "iff"], Writable: false),
        // iPhone Live Photo as one ZIP (iCloud downloads): the photo is read; its video is out of scope.
        new("livp", "Live Photo (LIVP)", FormatCategory.Image, ["livp"], Writable: false),
        // A Windows program or library (#1188), read as its icon: the picture Explorer shows for the file.
        new(Program, "Windows program icon (EXE, DLL)", FormatCategory.Image, ["exe", "dll"], Writable: false),
        new("raw", "RAW", FormatCategory.Image,
            ["dng", "cr2", "cr3", "crw", "nef", "nrw", "arw", "srf", "sr2", "orf", "rw2", "raf", "pef", "dcr", "kdc",
             "erf", "mos", "mrw", "x3f", "3fr", "fff", "iiq", "mef", "rwl", "srw", "raw"], Writable: false),

        // Vector graphics
        new("svg", "SVG", FormatCategory.Vector, ["svg"]),
        new("svgz", "SVGZ", FormatCategory.Vector, ["svgz"]),
        new("eps", "EPS", FormatCategory.Vector, ["eps", "epsf", "epsi"]),
        new("ps", "PS", FormatCategory.Vector, ["ps"]),
        // Illustrator templates (.ait, #1726) have the same PDF/PostScript structure as .ai.
        new("ai", "AI", FormatCategory.Vector, ["ai", "ait"], Writable: false),
        new("emf", "EMF", FormatCategory.Vector, ["emf"]),
        new("wmf", "WMF", FormatCategory.Vector, ["wmf"]),
        new("cdr", "CDR", FormatCategory.Vector, ["cdr"], Writable: false),
        new("cgm", "CGM", FormatCategory.Vector, ["cgm"], Writable: false),
        new("vsd", "VSD", FormatCategory.Vector, ["vsd", "vsdx"], Writable: false),
        new("odg", "ODG", FormatCategory.Vector, ["odg"]),
        new("fodg", "FODG", FormatCategory.Vector, ["fodg"], Writable: false),

        // PDF
        new("pdf", "PDF", FormatCategory.Pdf, ["pdf"]),

        // Word processing
        new("docx", "DOCX", FormatCategory.Document, ["docx"]),
        new("docm", "DOCM", FormatCategory.Document, ["docm"]),
        new("dotx", "DOTX", FormatCategory.Document, ["dotx"]),
        new("dotm", "DOTM", FormatCategory.Document, ["dotm"]),
        new("doc", "DOC", FormatCategory.Document, ["doc"]),
        new("dot", "DOT", FormatCategory.Document, ["dot"], Writable: false),
        // Word backup copy ("Always create backup copy", #1840): either a DOCX (ZIP) or a Word 97–2003 DOC (OLE),
        // opened as whichever format is inside (IEnvelopeOpener).
        new("wbk", "WBK", FormatCategory.Document, ["wbk"], Writable: false),
        new("odt", "ODT", FormatCategory.Document, ["odt"]),
        new("fodt", "FODT", FormatCategory.Document, ["fodt"]),
        new("ott", "OTT", FormatCategory.Document, ["ott"]),
        new("rtf", "RTF", FormatCategory.Document, ["rtf"]),
        new("wps", "WPS", FormatCategory.Document, ["wps"], Writable: false),
        // The Chinese fixed-layout standard (GB/T 33190): e-invoices, official documents; read by the built-in OFD reader.
        new("ofd", "OFD", FormatCategory.Document, ["ofd"], Writable: false),
        // Windows' print-to-file page formats (ECMA-388); read by the built-in XPS reader (#613).
        new("xps", "XPS", FormatCategory.Document, ["xps"], Writable: false),
        new("oxps", "OpenXPS", FormatCategory.Document, ["oxps"], Writable: false),
        new("wpd", "WPD", FormatCategory.Document, ["wpd"], Writable: false),
        new("lwp", "LWP", FormatCategory.Document, ["lwp"], Writable: false),
        new("abw", "ABW", FormatCategory.Document, ["abw", "zabw"], Writable: false),
        new("pages", "Pages", FormatCategory.Document, ["pages"], Writable: false),
        new("sdw", "SDW", FormatCategory.Document, ["sdw"], Writable: false),
        new("cwk", "ClarisWorks", FormatCategory.Document, ["cwk"], Writable: false),
        new("mcw", "MacWrite", FormatCategory.Document, ["mcw"], Writable: false),
        new("602", "T602", FormatCategory.Document, ["602"], Writable: false),
        new("psw", "Pocket Word", FormatCategory.Document, ["psw"], Writable: false),
        new("pub", "PUB", FormatCategory.Document, ["pub"], Writable: false),
        new("eml", "EML", FormatCategory.Document, ["eml"]),
        new("msg", "MSG", FormatCategory.Document, ["msg"], Writable: false),
        // Outlook mailbox (.pst, #1056): exported as one .eml per message in its PST folder tree (ZIP or folder).
        new("pst", "PST", FormatCategory.Document, ["pst"], Writable: false),
        // A signed envelope (CMS / PKCS #7, CAdES; #1010): Italian e-invoices (invoice.xml.p7m) and signed PDFs. It is
        // converted as the file inside it (IEnvelopeOpener), and named after it: invoice.pdf.p7m → invoice.pdf.
        new("p7m", "P7M", FormatCategory.Document, ["p7m"], Writable: false),
        // Generic backup copy (#1085): converted as the format recognised from its first bytes (IEnvelopeOpener), and
        // named after the file inside: report.pdf.bak → report.pdf, photo.bak → photo.png.
        new("bak", "BAK", FormatCategory.Document, ["bak"], Writable: false),

        // Korean word processor (Hancom)
        new("hwpx", "HWPX", FormatCategory.Hwp, ["hwpx"]),
        new("hwp", "HWP", FormatCategory.Hwp, ["hwp"]),

        // Spreadsheets
        new("xlsx", "XLSX", FormatCategory.Spreadsheet, ["xlsx"]),
        new("xlsm", "XLSM", FormatCategory.Spreadsheet, ["xlsm"]),
        new("xltx", "XLTX", FormatCategory.Spreadsheet, ["xltx"]),
        new("xls", "XLS", FormatCategory.Spreadsheet, ["xls"]),
        new("xlt", "XLT", FormatCategory.Spreadsheet, ["xlt"]),
        new("xlsb", "XLSB", FormatCategory.Spreadsheet, ["xlsb"], Writable: false),
        new("ods", "ODS", FormatCategory.Spreadsheet, ["ods"]),
        new("ots", "OTS", FormatCategory.Spreadsheet, ["ots"]),
        new("fods", "FODS", FormatCategory.Spreadsheet, ["fods"], Writable: false),
        new("csv", "CSV", FormatCategory.Spreadsheet, ["csv"]),
        new("tsv", "TSV", FormatCategory.Spreadsheet, ["tsv", "tab"]),
        new("et", "ET", FormatCategory.Spreadsheet, ["et"], Writable: false),
        new("numbers", "Numbers", FormatCategory.Spreadsheet, ["numbers"], Writable: false),
        new("sdc", "SDC", FormatCategory.Spreadsheet, ["sdc"], Writable: false),
        // jamovi statistical data sets (#1818): data columns read in-process; analyses and results are ignored.
        new("omv", "OMV", FormatCategory.Spreadsheet, ["omv"], Writable: false),

        // Presentations
        new("pptx", "PPTX", FormatCategory.Presentation, ["pptx"]),
        new("pptm", "PPTM", FormatCategory.Presentation, ["pptm"]),
        new("potx", "POTX", FormatCategory.Presentation, ["potx"]),
        new("potm", "POTM", FormatCategory.Presentation, ["potm"]),
        new("ppsx", "PPSX", FormatCategory.Presentation, ["ppsx"]),
        new("ppsm", "PPSM", FormatCategory.Presentation, ["ppsm"]),
        new("ppt", "PPT", FormatCategory.Presentation, ["ppt", "pps", "pot"]),
        new("odp", "ODP", FormatCategory.Presentation, ["odp"]),
        new("otp", "OTP", FormatCategory.Presentation, ["otp"]),
        new("fodp", "FODP", FormatCategory.Presentation, ["fodp"], Writable: false),
        new("key", "Keynote", FormatCategory.Presentation, ["key"], Writable: false),
        new("dps", "DPS", FormatCategory.Presentation, ["dps"], Writable: false),
        new("sda", "SDA", FormatCategory.Presentation, ["sda", "sdd"], Writable: false),

        // Plain text / markup
        // Text logs (CrossOver's .cxlog too), source code (Arduino and Processing sketches, JavaServer Pages templates,
        // React components in JavaScript and TypeScript), database schemas (DBML), proxy scripts, style sheets and
        // settings files are read as plain text, never executed, compiled or translated (issues #273, #284, #254, #388, #368, #607, #536, #630, #661,
        // #660, #864, #828, #980, #997, #854, #1176, #1383, #1789, #2233).
        new("txt", "TXT", FormatCategory.Text,
            ["txt", "log", "cxlog", "py", "pac", "bat", "cmd", "command", "lua", "css", "ps1", "sql", "ahk", "ini", "rsc",
             "c", "h", "cpp", "cc", "cxx", "hpp", "hh", "hxx", "cs", "dart", "hql", "dbml", "java", "ino", "pde", "jsp",
             "jsx", "tsx"]),
        new("md", "Markdown", FormatCategory.Text, ["md", "markdown"]),
        new("html", "HTML", FormatCategory.Text, ["html", "htm", "xhtml"]),
        // A web page saved with its pictures in one MIME file (Chrome, Edge, Word); read as the page it holds.
        new("mhtml", "MHTML", FormatCategory.Text, ["mhtml", "mht"], Writable: false),
        new("rst", "reStructuredText", FormatCategory.Text, ["rst"]),
        new("tex", "LaTeX", FormatCategory.Text, ["tex", "latex"]),
        // Man pages claim only ".man": the section numbers (.1 … .9) are also the
        // extensions of rotated logs ("app.log.1"). DocBook claims ".dbk", not every ".xml".
        new("org", "Org", FormatCategory.Text, ["org"]),
        new("adoc", "AsciiDoc", FormatCategory.Text, ["adoc", "asciidoc"]),
        new("typ", "Typst", FormatCategory.Text, ["typ"]),
        new("mediawiki", "MediaWiki", FormatCategory.Text, ["mediawiki", "wiki"]),
        new("dbk", "DocBook", FormatCategory.Text, ["dbk", "docbook"]),
        new("ipynb", "Jupyter", FormatCategory.Text, ["ipynb"]),
        new("textile", "Textile", FormatCategory.Text, ["textile"]),
        new("man", "Man page", FormatCategory.Text, ["man"]),
        new("opml", "OPML", FormatCategory.Text, ["opml"]),


        // Pseudo-format for a folder source; grouped with documents only so pickers have a family for it.
        new(Folder, "Folder", FormatCategory.Document, [""], Writable: false),


    ];

    private static readonly Dictionary<string, FileFormat> ById =
        Known.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, FileFormat> ByExtension =
        Known.Where(f => f.Readable)
             .SelectMany(f => f.Extensions.Where(e => e.Length > 0).Select(e => (e, f)))
             .ToDictionary(x => x.e, x => x.f, StringComparer.OrdinalIgnoreCase);

    /// <summary>Extensions made of two parts, checked before the last part alone.</summary>
    private static readonly string[] CompoundExtensions =
        ByExtension.Keys.Where(e => e.Contains('.')).OrderByDescending(e => e.Length).ToArray();

    /// <summary>Returns the format with the given id, or <c>null</c>.</summary>
    public static FileFormat? FindById(string id) => ById.GetValueOrDefault(id);

    /// <summary>Returns the format with the given id or throws if it is unknown.</summary>
    public static FileFormat Get(string id) =>
        FindById(id) ?? throw new KeyNotFoundException($"Unknown format id '{id}'.");

    /// <summary>Returns the format for an extension (with or without the leading dot), or <c>null</c>.</summary>
    public static FileFormat? FindByExtension(string extension) =>
        extension.TrimStart('.') is { Length: > 0 } ext ? ByExtension.GetValueOrDefault(ext) : null;

    /// <summary>Detects the format of a file from its extension, or <c>null</c> if it is not supported.</summary>
    public static FileFormat? Detect(string path) => FindByExtension(ExtensionOf(path));


    /// <summary>
    /// True for a Windows program or library (<see cref="Program"/>). Filee reads its icon when the file is dropped or
    /// named, but never opens one (it would start the program) and never takes one from a folder by itself.
    /// </summary>
    public static bool IsProgram(string path) => Detect(path)?.Id == Program;

    /// <summary>
    /// The extension of <paramref name="path"/> without the dot, including known two-part extensions
    /// ("photo.jpg" → "jpg").
    /// </summary>
    public static string ExtensionOf(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var compound in CompoundExtensions)
        {
            if (name.Length > compound.Length + 1
                && name.EndsWith("." + compound, StringComparison.OrdinalIgnoreCase))
                return name[^compound.Length..];
        }
        return Path.GetExtension(name).TrimStart('.');
    }

    /// <summary>
    /// The file name without its (possibly two-part) extension: "backup.tar.gz" → "backup". An envelope's name loses
    /// the extension of the file inside too, when it has one Filee knows: "invoice.pdf.p7m" → "invoice",
    /// "report.pdf.bak" → "report".
    /// </summary>
    public static string NameWithoutExtension(string path)
    {
        var name = Path.GetFileName(path);
        var extension = ExtensionOf(name);
        if (extension.Length == 0)
            return name;
        var stem = name[..^(extension.Length + 1)];
        return Envelopes.Contains(extension) && Detect(stem) is not null ? NameWithoutExtension(stem) : stem;
    }

    /// <summary>
    /// Whether a format is an envelope named after the file inside ("invoice.pdf.p7m", "report.pdf.bak").
    /// </summary>
    public static bool IsNamedEnvelope(string formatId) => Envelopes.Contains(formatId);

    /// <summary>Extensions of envelopes, which are named after the file inside (<see cref="NameWithoutExtension"/>).</summary>
    private static readonly HashSet<string> Envelopes = new(["p7m", "bak"], StringComparer.OrdinalIgnoreCase);
}
