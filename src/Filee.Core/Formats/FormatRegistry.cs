// Central list of supported formats and extension lookup.
// To add a new format: add one line to Known and give at least one converter an edge for it. Then give it a grade, and
// any fields beyond its category's, in FormatFields.

namespace Filee.Core.Formats;

/// <summary>Lookup table of every format Filee knows about.</summary>
public static class FormatRegistry
{
    /// <summary>Pseudo format for archive extraction outputs and folders explicitly classified at input handling.</summary>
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
        new("heic", "HEIC", FormatCategory.Image, ["heic", "heif", "hif"]),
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
        new("dpx", "DPX", FormatCategory.Image, ["dpx"]),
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
        // OpenRaster's layered art (.ora, #2057), written by Krita, MyPaint and GIMP: a ZIP whose merged picture
        // (mergedimage.png) is read, as the editor shows it.
        new("ora", "OpenRaster", FormatCategory.Image, ["ora"], Writable: false),
        // Paint.NET's own file, read and written by Filee: layers merged for other pictures, kept between PDN and PSD.
        new("pdn", "Paint.NET (PDN)", FormatCategory.Image, ["pdn"]),
        // Valve's texture for the Source engine (Garry's Mod, Counter-Strike: Source, Team Fortress 2), read and written by
        // Filee: DXT1 or DXT5 with every mipmap, the frames of an animated texture.
        new("vtf", "Valve Texture (VTF)", FormatCategory.Image, ["vtf"]),
        // Blizzard's texture for Warcraft III and World of Warcraft, read by Filee: JPEG, palette and DXT.
        new("blp", "Blizzard Texture (BLP)", FormatCategory.Image, ["blp"], Writable: false),
        // Deluxe Paint pictures (Amiga IFF-ILBM and MS-DOS PBM, #2264), read by Filee itself.
        new("ilbm", "IFF ILBM (Deluxe Paint)", FormatCategory.Image, ["lbm", "ilbm", "iff"], Writable: false),
        // Aseprite and LibreSprite sprites (#2351), read only by Filee itself: layers, blend modes, frame times.
        new("aseprite", "Aseprite", FormatCategory.Image, ["aseprite"], Writable: false),
        // iPhone Live Photo as one ZIP (iCloud downloads): the photo, or its video with FFmpeg.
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
        new("plt", "PLT", FormatCategory.Vector, ["plt", "hpgl", "hpg", "hgl"], Writable: false),
        new("vsd", "VSD", FormatCategory.Vector, ["vsd", "vsdx"], Writable: false),
        // Tajima embroidery designs: read as stitches drawn as lines (issue #397), written from other designs.
        new("dst", "DST", FormatCategory.Vector, ["dst"]),
        // Janome embroidery designs, read and written in their thread colours (issue #1716).
        new("jef", "JEF", FormatCategory.Vector, ["jef"]),
        // Brother embroidery designs, read and written in their PEC thread colours (issue #2116).
        new("pes", "PES", FormatCategory.Vector, ["pes"]),
        // Machine embroidery formats shared by the built-in stitch codecs.
        new("10o", "Toyota 10o", FormatCategory.Vector, ["10o"]),
        new("101", "Mitsubishi HD", FormatCategory.Vector, ["101"]),
        new("a100", "Toyota A100", FormatCategory.Vector, ["a100", "100"]),
        new("bro", "Brother BRO", FormatCategory.Vector, ["bro"]),
        new("csd", "Singer CSD", FormatCategory.Vector, ["csd"]),
        new("dsb", "Barudan DSB", FormatCategory.Vector, ["dsb"]),
        new("dsz", "ZSK DSZ", FormatCategory.Vector, ["dsz"]),
        new("emd", "Elna EMD", FormatCategory.Vector, ["emd"]),
        new("exp", "Melco EXP", FormatCategory.Vector, ["exp"]),
        new("exy", "EXY", FormatCategory.Vector, ["exy", "e00", "e01", "e02"]),
        new("fxy", "Fortron FXY", FormatCategory.Vector, ["fxy", "f00", "f01", "f02"]),
        new("gt", "Gold Thread GT", FormatCategory.Vector, ["gt"]),
        new("hus", "Husqvarna Viking HUS", FormatCategory.Vector, ["hus"]),
        new("inb", "INB", FormatCategory.Vector, ["inb"]),
        new("iqp", "Intelliquilter IQP", FormatCategory.Vector, ["iqp"]),
        new("emb-jefplus", "Janome JEF+", FormatCategory.Vector, ["jef+"]),
        new("ksm", "Pfaff KSM", FormatCategory.Vector, ["ksm"]),
        new("m3", "Juki AMS M3", FormatCategory.Vector, ["m3"]),
        new("max", "Pfaff MAX", FormatCategory.Vector, ["max"]),
        new("mit", "Mitsubishi MIT", FormatCategory.Vector, ["mit"]),
        new("new", "NEW", FormatCategory.Vector, ["new"]),
        new("pcq", "Pfaff PCQ", FormatCategory.Vector, ["pcq"]),
        new("pcs", "Pfaff PCS", FormatCategory.Vector, ["pcs"]),
        new("pcm", "Pfaff PCM", FormatCategory.Vector, ["pcm"]),
        new("pec", "Brother PEC", FormatCategory.Vector, ["pec"]),
        new("phb", "Brother PHB", FormatCategory.Vector, ["phb"]),
        new("phc", "Brother PHC", FormatCategory.Vector, ["phc"]),
        new("pmu", "Proel ProWin PMU", FormatCategory.Vector, ["pmu"]),
        new("pum", "Proel ProFlex PUM", FormatCategory.Vector, ["pum"]),
        new("sew", "Janome SEW", FormatCategory.Vector, ["sew"]),
        new("sef", "Wings SEF", FormatCategory.Vector, ["sef"]),
        new("shv", "Husqvarna Viking SHV", FormatCategory.Vector, ["shv"]),
        new("sst", "Sunstar SST", FormatCategory.Vector, ["sst"]),
        new("stc", "Sunstar STC", FormatCategory.Vector, ["stc"]),
        new("stx", "Sunstar STX", FormatCategory.Vector, ["stx"]),
        new("emb-tap", "Happy TAP", FormatCategory.Vector, ["tap"], Readable: false),
        new("tbf", "Tajima TBF", FormatCategory.Vector, ["tbf"]),
        new("u01", "Barudan U01", FormatCategory.Vector, ["u01", "u00", "u02"]),
        new("vip", "Pfaff VIP", FormatCategory.Vector, ["vip"]),
        new("vp3", "Pfaff VP3", FormatCategory.Vector, ["vp3"]),
        new("vp4", "Pfaff VP4", FormatCategory.Vector, ["vp4"]),
        new("xxx", "Singer XXX", FormatCategory.Vector, ["xxx"]),
        new("z01", "ZSK TC Z01", FormatCategory.Vector, ["z01"]),
        new("zhs", "Zangs ZHS", FormatCategory.Vector, ["zhs"]),
        new("zxy", "Zangs ZXY", FormatCategory.Vector, ["zxy", "z00", "z02"]),
        // Extensions shared with image, video and audio formats keep their original readers;
        // the embroidery codecs remain available as output targets under distinct ids.
        new("emb-dat", "Barudan DAT (Embroidery)", FormatCategory.Vector, ["dat"], Readable: false),
        new("emb-jpx", "Janome JPX (Embroidery)", FormatCategory.Vector, ["jpx"], Readable: false),
        new("emb-pcd", "Pfaff PCD (Embroidery)", FormatCategory.Vector, ["pcd"], Readable: false),
        new("emb-spx", "Singer SPX (Embroidery)", FormatCategory.Vector, ["spx"], Readable: false),
        new("odg", "ODG", FormatCategory.Vector, ["odg"]),
        // Obsidian's visual boards (JSON Canvas 1.0): cards, groups and the lines between them, read by Filee itself and
        // drawn as SVG (then PDF and pictures), or their text as Markdown. A .canvas that isn't one is refused.
        new("canvas", "Obsidian Canvas", FormatCategory.Vector, ["canvas"], Writable: false),
        // Excalidraw drawings (.excalidraw, #2480): read by Filee itself and drawn as SVG (then PDF, PNG and other images).
        new("excalidraw", "Excalidraw", FormatCategory.Vector, ["excalidraw"], Writable: false),
        // MDL MOL V2000 chemical structures (#954): 2D connection tables read by Filee itself and drawn as PNG / SVG.
        new("mol", "MOL", FormatCategory.Vector, ["mol"], Writable: false),
        // XMind mind maps (.xmind, #1004), both XMind Zen/2020+ (content.json) and XMind 8 (content.xml): read and
        // laid out by Filee itself as SVG (then PDF, PNG and other images from there).
        new("xmind", "XMind", FormatCategory.Vector, ["xmind"], Writable: false),
        // draw.io (diagrams.net) XML diagrams (#1220), plain or deflate-compressed: read by Filee itself and drawn as
        // SVG (then PNG, PDF and other images from there).
        new("drawio", "draw.io diagram", FormatCategory.Vector, ["drawio", "dio"], Writable: false),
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
        // Autodesk's drawing sheets, an XPS package whose 2D sheets are XPS pages (#999); old binary DWF isn't read.
        new("dwfx", "DWFx", FormatCategory.Document, ["dwfx"], Writable: false),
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
        // React components in JavaScript and TypeScript), database schemas (DBML), proxy scripts, style sheets,
        // settings files and Tekla Structures reports (.xsr) are read as plain text, never executed, compiled or
        // translated (issues #273, #284, #254, #388, #368, #607, #536, #630, #661,
        // #660, #864, #828, #980, #997, #854, #1176, #1383, #1789, #2233, #2500, #2510, #2603).
        new("txt", "TXT", FormatCategory.Text,
            ["txt", "log", "cxlog", "py", "pac", "bat", "cmd", "command", "lua", "css", "ps1", "sql", "ahk", "ini", "rsc",
             "c", "h", "cpp", "cc", "cxx", "hpp", "hh", "hxx", "cs", "dart", "hql", "dbml", "java", "ino", "pde", "jsp",
             "jsx", "tsx", "vbs", "patch", "diff", "xsr"]),
        // VBA class modules and standard modules (#2704): exported by the VBE of Excel, Access and Visual Basic 6, read
        // as plain source text and never run or compiled. A .cls that is a LaTeX class file (ClassModuleSniff) is
        // detected as LaTeX instead.
        new("vba", "VBA module", FormatCategory.Text, ["cls", "bas"], Writable: false),
        // Output targets that save text as a VBA standard module or class module (.bas, .cls).
        new("bas", "BAS (VBA module)", FormatCategory.Text, ["bas"], Writable: true, Readable: false),
        new("cls", "CLS (VBA class module)", FormatCategory.Text, ["cls"], Writable: true, Readable: false),
        new("md", "Markdown", FormatCategory.Text, ["md", "markdown"]),
        new("html", "HTML", FormatCategory.Text, ["html", "htm", "xhtml"]),
        // A web page saved with its pictures in one MIME file (Chrome, Edge, Word); read as the page it holds.
        new("mhtml", "MHTML", FormatCategory.Text, ["mhtml", "mht"], Writable: false),
        new("rst", "reStructuredText", FormatCategory.Text, ["rst"]),
        new("tex", "LaTeX", FormatCategory.Text, ["tex", "latex"]),
        // Read and written by Pandoc. Man pages claim only ".man": the section numbers (.1 … .9) are also the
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

        // Structured data. CSV stays a spreadsheet (its donut and routes); the data engine adds CSV ↔ JSON / YAML /
        // TOML / XML edges. ".xml" means a data document here: XML-based formats Filee converts have their own
        // extensions (.svg, .fb2, .dbk, ...).
        new("json", "JSON", FormatCategory.Data, ["json"]),
        new("jsonl", "JSON Lines", FormatCategory.Data, ["jsonl", "ndjson"]),
        new("yaml", "YAML", FormatCategory.Data, ["yaml", "yml"]),
        new("toml", "TOML", FormatCategory.Data, ["toml"]),
        // Colour palettes (#1615), see PaletteConverter: lists of colours, not pictures (a swatch is drawn as SVG). A
        // .pal is read in its documented layouts (raw 768 bytes, JASC-PAL, RIFF PAL) but never written, since which of
        // them a program wants is anyone's guess.
        new("pal", "PAL (color palette)", FormatCategory.Data, ["pal"], Writable: false),
        new("gpl", "GPL (GIMP palette)", FormatCategory.Data, ["gpl"]),
        new("act", "ACT (Adobe Color Table)", FormatCategory.Data, ["act"]),
        new("xml", "XML", FormatCategory.Data, ["xml"]),
        new("vcf", "vCard", FormatCategory.Data, ["vcf", "vcard"]),
        // A browser's recorded network requests (HTTP Archive): JSON, read as one table row per request (issue #328).
        new("har", "HAR", FormatCategory.Data, ["har"], Writable: false),
        new("ics", "iCalendar", FormatCategory.Data, ["ics", "ical"]),
        // The settings and data files of macOS and iOS apps, XML or binary, read into the data tree (issue #1256).
        new("plist", "Property list", FormatCategory.Data, ["plist"], Writable: false),
        // Microsoft Access Jet 4 databases (Access 2000–2003, issue #1467): user tables read into one JSON file.
        new("mdb", "Access database (Jet 4)", FormatCategory.Data, ["mdb"], Writable: false),
        // Sogou Pinyin input-method cell dictionaries, read into a word list (issue #2211).
        new("scel", "Sogou dictionary", FormatCategory.Data, ["scel"], Writable: false),
        // Reference lists of Zotero, EndNote and journal sites, read into a table (issues #2386, #2560).
        new("ris", "RIS references", FormatCategory.Data, ["ris"], Writable: false),
        new("bib", "BibTeX references", FormatCategory.Data, ["bib", "bibtex"], Writable: false),
        // Sequence alignments for phylogenetics and bioinformatics (issue #1798).
        new("nex", "NEXUS", FormatCategory.Data, ["nex", "nxs", "nexus"]),
        new("fasta", "FASTA", FormatCategory.Data, ["fasta", "fa", "fas", "fna", "faa"]),
        new("phy", "PHYLIP", FormatCategory.Data, ["phy", "phylip"]),
        // SnapGene DNA sequences (.dna, issue #2259): read into FASTA (sequence) or GenBank (.gb, sequence and features).
        // GenBank is output-only since Filee doesn't read GenBank files.
        new("dna", "SnapGene DNA", FormatCategory.Data, ["dna"], Writable: false),
        new("gb", "GenBank", FormatCategory.Data, ["gb", "gbk", "genbank"], Writable: true, Readable: false),
        // Final Cut Pro X timelines (.fcpxml, #588) converted to Final Cut Pro 7 XML (.xml) for Premiere Pro and DaVinci
        // Resolve. FCP7 XML is output-only so dropping a plain .xml file still opens as generic XML.
        new("fcpxml", "Final Cut Pro XML", FormatCategory.Data, ["fcpxml"], Writable: false),
        new("fcp7xml", "Final Cut Pro 7 XML (Premiere)", FormatCategory.Data, ["xml"], Writable: true, Readable: false),

        // E-books
        new("epub", "EPUB", FormatCategory.Ebook, ["epub"]),
        new("kepub", "KEPUB", FormatCategory.Ebook, ["kepub.epub", "kepub"]),
        new("mobi", "MOBI", FormatCategory.Ebook, ["mobi"]),
        new("azw3", "AZW3", FormatCategory.Ebook, ["azw3"]),
        new("azw", "AZW", FormatCategory.Ebook, ["azw"], Writable: false),
        new("azw4", "AZW4", FormatCategory.Ebook, ["azw4"], Writable: false),
        new("prc", "PRC", FormatCategory.Ebook, ["prc"], Writable: false),
        new("fb2", "FB2", FormatCategory.Ebook, ["fb2"]),
        new("cbz", "CBZ", FormatCategory.Ebook, ["cbz"]),
        // Filee never writes RAR: a CBR comes only from a RAR of pictures, copied as it is under the comic name (#1482).
        new("cbr", "CBR", FormatCategory.Ebook, ["cbr"]),
        new("cb7", "CB7", FormatCategory.Ebook, ["cb7"], Writable: false),
        new("cbt", "CBT", FormatCategory.Ebook, ["cbt"], Writable: false),
        new("cbc", "CBC", FormatCategory.Ebook, ["cbc"], Writable: false),
        new("htmlz", "HTMLZ", FormatCategory.Ebook, ["htmlz"]),
        new("txtz", "TXTZ", FormatCategory.Ebook, ["txtz"]),
        new("chm", "CHM", FormatCategory.Ebook, ["chm"], Writable: false),
        new("lit", "LIT", FormatCategory.Ebook, ["lit"]),
        new("lrf", "LRF", FormatCategory.Ebook, ["lrf"]),
        new("pdb", "PDB", FormatCategory.Ebook, ["pdb"]),
        new("pml", "PML", FormatCategory.Ebook, ["pml"]),
        new("rb", "RB", FormatCategory.Ebook, ["rb"]),
        new("snb", "SNB", FormatCategory.Ebook, ["snb"]),
        new("tcr", "TCR", FormatCategory.Ebook, ["tcr"]),
        new("oeb", "OEB", FormatCategory.Ebook, ["oeb", "opf"], Writable: false),

        // Video
        // Some Instagram downloads are saved as ".mpg4" (#1397); MP4 stays the extension Filee writes.
        // GoPro and Insta360 cameras save a small preview of each recording as ".lrv" (#2570), an MP4 inside.
        new("mp4", "MP4", FormatCategory.Video, ["mp4", "mpg4", "lrv"]),
        new("m4v", "M4V", FormatCategory.Video, ["m4v"]),
        // Some downloaders name video/quicktime files ".quicktime" (#1283); MOV stays the extension Filee writes.
        new("mov", "MOV", FormatCategory.Video, ["mov", "qt", "quicktime"]),
        new("mkv", "MKV", FormatCategory.Video, ["mkv"]),
        new("webm", "WEBM", FormatCategory.Video, ["webm"]),
        new("avi", "AVI", FormatCategory.Video, ["avi", "divx"]),
        new("wmv", "WMV", FormatCategory.Video, ["wmv", "asf"]),
        new("flv", "FLV", FormatCategory.Video, ["flv", "f4v"]),
        // Video CD streams use .dat (issue #292). FFmpeg probes the contents; unrelated DAT data is rejected.
        new("mpg", "MPEG", FormatCategory.Video, ["mpg", "mpeg", "mpe", "m1v", "m2v", "dat"]),
        // Satellite receivers record MPEG transport streams as .trp (#1649); FFmpeg reads them like .ts.
        new("ts", "TS", FormatCategory.Video, ["ts", "trp"]),
        new("m2ts", "M2TS", FormatCategory.Video, ["m2ts", "mts", "m2t"]),
        new("3gp", "3GP", FormatCategory.Video, ["3gp", "3gpp"]),
        new("3g2", "3G2", FormatCategory.Video, ["3g2"]),
        new("ogv", "OGV", FormatCategory.Video, ["ogv"]),
        new("vob", "VOB", FormatCategory.Video, ["vob"]),
        // DVD-Video folder index (VIDEO_TS.IFO, VTS_nn_0.IFO; #2173): opens the disc's VIDEO_TS folder like an ISO.
        new("ifo", "DVD-Video folder (IFO)", FormatCategory.Video, ["ifo"], Writable: false),
        new("mod", "MOD", FormatCategory.Video, ["mod", "tod"], Writable: false),
        new("dv", "DV", FormatCategory.Video, ["dv", "dif"]),
        new("mxf", "MXF", FormatCategory.Video, ["mxf"]),
        new("y4m", "YUV4MPEG2", FormatCategory.Video, ["y4m"]),
        new("ivf", "IVF", FormatCategory.Video, ["ivf"]),
        new("nut", "NUT", FormatCategory.Video, ["nut"]),
        new("rm", "RM", FormatCategory.Video, ["rm", "rmvb"], Writable: false),
        new("swf", "SWF", FormatCategory.Video, ["swf"], Writable: false),
        new("wtv", "WTV", FormatCategory.Video, ["wtv", "dvr-ms", "dvr"], Writable: false),
        new("cavs", "CAVS", FormatCategory.Video, ["cavs"], Writable: false),
        // CRI Middleware's video for game cutscenes (#485): FFmpeg's usm demuxer reads unencrypted ones.
        new("usm", "USM", FormatCategory.Video, ["usm"], Writable: false),
        // Fragmented MP4 (#354): an .m4s with its own moov (ftyp + moov, then styp / sidx / moof / mdat) is read by FFmpeg;
        // a DASH media segment that needs a separate init segment is refused (DashSegment).
        new("m4s", "M4S", FormatCategory.Video, ["m4s"], Writable: false),
        // Local HLS playlists (.m3u8, #689): joined from unencrypted MPEG-TS or fragmented MP4 segments in the same
        // folder (IEnvelopeOpener) and converted on as TS or MP4. Online URLs and encrypted playlists are refused.
        new("m3u8", "M3U8", FormatCategory.Video, ["m3u8"], Writable: false),
        // Dahua and similar DVR / NVR recordings (#594): FFmpeg's dhav demuxer reads them (H.264 / H.265 video, often
        // with G.711 or AAC sound).
        new("dav", "DAV", FormatCategory.Video, ["dav"], Writable: false),
        // Wisenet WAVE / Nx Witness exports: a layout file whose camera recordings are Matroska streams, read by FFmpeg
        // from inside the file (NovExport). Password-protected exports are encrypted and refused.
        new("nov", "NOV", FormatCategory.Video, ["nov"], Writable: false),
        // Bink Video, the game cutscene format of RAD Game Tools (#751): FFmpeg's bink demuxer reads it. Never a target.
        new("bik", "BIK", FormatCategory.Video, ["bik"], Writable: false),
        // FLIC, the animations of Autodesk Animator (.fli) and Animator Pro (.flc), also in DOS games and pixel-art tools
        // (#940): FFmpeg's flic demuxer reads them. FFmpeg has no FLIC encoder, so never a target.
        new("flc", "FLIC", FormatCategory.Video, ["flc", "fli"], Writable: false),
        // Raw H.265 / H.264 streams with no container, as security cameras and VMS software export them (issue #301).
        new("h265", "H.265", FormatCategory.Video, ["h265", "265", "hevc"], Writable: false),
        new("h264", "H.264", FormatCategory.Video, ["h264", "264"], Writable: false),

        // Audio
        new("mp3", "MP3", FormatCategory.Audio, ["mp3"]),
        new("m4a", "M4A", FormatCategory.Audio, ["m4a"]),
        new("m4b", "M4B", FormatCategory.Audio, ["m4b"]),
        // iPhone ringtones (#1291): AAC in the same container as M4A, which iOS takes as a ringtone by its .m4r extension.
        new("m4r", "M4R", FormatCategory.Audio, ["m4r"]),
        new("aac", "AAC", FormatCategory.Audio, ["aac"]),
        new("wav", "WAV", FormatCategory.Audio, ["wav", "wave"]),
        new("flac", "FLAC", FormatCategory.Audio, ["flac"]),
        new("ogg", "OGG", FormatCategory.Audio, ["ogg", "oga"]),
        new("opus", "OPUS", FormatCategory.Audio, ["opus"]),
        new("wma", "WMA", FormatCategory.Audio, ["wma"]),
        new("aiff", "AIFF", FormatCategory.Audio, ["aiff", "aif", "aifc"]),
        new("ac3", "AC3", FormatCategory.Audio, ["ac3"]),
        new("amr", "AMR", FormatCategory.Audio, ["amr"]),
        // Raw GSM 06.10 recordings (#2595): call center and VoIP exports, 33-byte frames of 8 kHz mono speech, read by
        // FFmpeg's gsm demuxer. FFmpeg has no encoder for it.
        new("gsm", "GSM", FormatCategory.Audio, ["gsm"], Writable: false),
        new("au", "AU", FormatCategory.Audio, ["au", "snd"]),
        new("caf", "CAF", FormatCategory.Audio, ["caf"]),
        new("weba", "WEBA", FormatCategory.Audio, ["weba"]),
        new("mka", "MKA", FormatCategory.Audio, ["mka"]),
        new("mp2", "MP2", FormatCategory.Audio, ["mp2", "mpa"]),
        new("dss", "DSS", FormatCategory.Audio, ["dss"], Writable: false),
        new("voc", "VOC", FormatCategory.Audio, ["voc"]),
        new("wv", "WavPack", FormatCategory.Audio, ["wv"]),
        new("tta", "TTA", FormatCategory.Audio, ["tta"]),
        new("w64", "W64", FormatCategory.Audio, ["w64"]),
        new("eac3", "E-AC3", FormatCategory.Audio, ["eac3", "ec3"]),
        new("ape", "APE", FormatCategory.Audio, ["ape"], Writable: false),
        new("mpc", "Musepack", FormatCategory.Audio, ["mpc", "mpp", "mp+"], Writable: false),
        new("tak", "TAK", FormatCategory.Audio, ["tak"], Writable: false),
        new("dsf", "DSF", FormatCategory.Audio, ["dsf"], Writable: false),
        new("dff", "DFF", FormatCategory.Audio, ["dff"], Writable: false),
        new("dts", "DTS", FormatCategory.Audio, ["dts"], Writable: false),
        new("spx", "Speex", FormatCategory.Audio, ["spx"], Writable: false),
        // Apple Voice Memos recordings (#646): QuickTime audio, read by FFmpeg's mov demuxer.
        new("qta", "QTA", FormatCategory.Audio, ["qta"], Writable: false),
        // Tracker modules (#1376): FastTracker 2, Impulse Tracker and Scream Tracker 3 songs, stored as note patterns and
        // samples. FFmpeg reads them only when built with libopenmpt or libmodplug (FfmpegConverter checks).
        // Amiga .mod is left out: that extension is the camcorder video above.
        new("xm", "XM (FastTracker 2 module)", FormatCategory.Audio, ["xm"], Writable: false),
        new("it", "IT (Impulse Tracker module)", FormatCategory.Audio, ["it"], Writable: false),
        new("s3m", "S3M (Scream Tracker 3 module)", FormatCategory.Audio, ["s3m"], Writable: false),
        // Standard MIDI files (#382, #2236): note events read and written by Filee itself as notation, no audio synthesis.
        new("mid", "MIDI", FormatCategory.Audio, ["mid", "midi"], Sound: false),
        // MusicXML 4.0 partwise sheet music (#382, #2236), read to MIDI and written from MIDI by Filee itself.
        new("musicxml", "MusicXML", FormatCategory.Audio, ["musicxml"], Sound: false),
        // Compressed MusicXML (.mxl, #2236), read only: the ZIP container's selected rootfile is read as MusicXML.
        new("mxl", "MXL (compressed MusicXML)", FormatCategory.Audio, ["mxl"], Writable: false, Sound: false),
        // Audacity 3 and 4 projects (#1767): SQLite databases that Filee reads itself and mixes down to WAV. Not a sound
        // stream, so FFmpeg and the other audio tools never open one.
        new("aup4", "Audacity project", FormatCategory.Audio, ["aup4", "aup3"], Writable: false, Sound: false),

        // Archives
        // ANSYS Workbench project archives (#294) and AI agent skill packages (#2014) use the ZIP container.
        new("zip", "ZIP", FormatCategory.Archive, ["zip", "wbpz", "skill"]),
        new("7z", "7Z", FormatCategory.Archive, ["7z"]),
        new("rar", "RAR", FormatCategory.Archive, ["rar"], Writable: false),
        new("tar", "TAR", FormatCategory.Archive, ["tar"]),
        new("tgz", "TAR.GZ", FormatCategory.Archive, ["tar.gz", "tgz", "taz"]),
        new("tbz2", "TAR.BZ2", FormatCategory.Archive, ["tar.bz2", "tbz2", "tar.bz", "tbz"]),
        new("txz", "TAR.XZ", FormatCategory.Archive, ["tar.xz", "txz"]),
        new("tar7z", "TAR.7Z", FormatCategory.Archive, ["tar.7z"], Writable: false),
        new("tlz", "TAR.LZ", FormatCategory.Archive, ["tar.lz", "tlz"], Writable: false),
        new("tz", "TAR.Z", FormatCategory.Archive, ["tar.z", "tz"], Writable: false),
        // Zstandard (#1646): Arch Linux packages, release tarballs, backups. Read by the bundled 7-Zip.
        new("tzst", "TAR.ZST", FormatCategory.Archive, ["tar.zst", "tzst"], Writable: false),
        new("gz", "GZ", FormatCategory.Archive, ["gz"]),
        new("bz2", "BZ2", FormatCategory.Archive, ["bz2", "bz"]),
        new("xz", "XZ", FormatCategory.Archive, ["xz"]),
        new("lz", "LZ", FormatCategory.Archive, ["lz"], Writable: false),
        new("lzma", "LZMA", FormatCategory.Archive, ["lzma"], Writable: false),
        new("z", "Z", FormatCategory.Archive, ["z"], Writable: false),
        new("zst", "ZST", FormatCategory.Archive, ["zst"], Writable: false),
        new("jar", "JAR", FormatCategory.Archive, ["jar"], Writable: false),
        // Adobe extension packages for After Effects, Premiere Pro, Photoshop … (#1382): signed ZIPs. Never a target,
        // since installing one needs the signature its developer makes with Adobe's ZXPSignCmd.
        new("zxp", "ZXP (Adobe extension)", FormatCategory.Archive, ["zxp"], Writable: false),
        // NuGet packages and their symbol packages (#1465), split-APK containers from bundletool, SAI, APKMirror and
        // APKPure, and Android App Bundles (#1464): all ZIPs. Never a target, since NuGet, Android and the stores need
        // a package signed (and laid out) by its developer's tools.
        new("nupkg", "NUPKG (NuGet package)", FormatCategory.Archive, ["nupkg", "snupkg"], Writable: false),
        new("apks", "APKS (Android split APKs)", FormatCategory.Archive, ["apks", "xapk", "apkm"], Writable: false),
        new("aab", "AAB (Android App Bundle)", FormatCategory.Archive, ["aab"], Writable: false),
        // Windows app packages and bundles are ZIP-based; signed installers are never written by Filee (#1521).
        new("msix", "MSIX / AppX (Windows app package)", FormatCategory.Archive, ["msix", "appx", "msixbundle", "appxbundle"], Writable: false),
        // Windows Installer packages (#1960): OLE compound file whose database names the files inside its CABs; never run.
        new("msi", "MSI (Windows Installer)", FormatCategory.Archive, ["msi"], Writable: false),
        // Minecraft Bedrock packs, add-ons, worlds and world templates, and Modrinth modpacks (#824, #898): ZIP archives
        // under their own extensions, written with their marker file (manifest.json, level.dat, modrinth.index.json) at
        // the top.
        new("mcpack", "Minecraft pack", FormatCategory.Archive, ["mcpack"]),
        new("mcaddon", "Minecraft add-on", FormatCategory.Archive, ["mcaddon"]),
        new("mcworld", "Minecraft world", FormatCategory.Archive, ["mcworld"]),
        new("mctemplate", "Minecraft world template", FormatCategory.Archive, ["mctemplate"]),
        new("mrpack", "Modrinth modpack", FormatCategory.Archive, ["mrpack"]),
        // Garry's Mod addons (Steam Workshop), read and written by Filee as gmad does: addon.json gives the title, type,
        // tags and ignores, and only the files Garry's Mod loads go in.
        new("gma", "Garry's Mod addon (GMA)", FormatCategory.Archive, ["gma"]),
        // Valve paks (Source engine games' files, "pak01_dir.vpk" with its "pak01_000.vpk" … parts), read by Filee; a PS
        // Vita package under the same extension is a ZIP and goes to 7-Zip.
        new("vpk", "Valve pak (VPK)", FormatCategory.Archive, ["vpk"], Writable: false),
        // Source engine maps: the files packed into a map (its pakfile lump, a ZIP) unpack like an archive.
        new("bsp", "Source map (BSP)", FormatCategory.Archive, ["bsp"], Writable: false),
        new("cab", "CAB", FormatCategory.Archive, ["cab"], Writable: false),
        new("cpio", "CPIO", FormatCategory.Archive, ["cpio"], Writable: false),
        new("deb", "DEB", FormatCategory.Archive, ["deb"], Writable: false),
        new("rpm", "RPM", FormatCategory.Archive, ["rpm"], Writable: false),
        new("dmg", "DMG", FormatCategory.Archive, ["dmg"], Writable: false),
        new("iso", "ISO", FormatCategory.Archive, ["iso"]),
        new("img", "IMG", FormatCategory.Archive, ["img"], Writable: false),
        new("cue", "CUE (BIN/CUE disc image)", FormatCategory.Archive, ["cue"], Writable: false),
        new("lha", "LHA", FormatCategory.Archive, ["lha", "lzh"], Writable: false),
        new("arj", "ARJ", FormatCategory.Archive, ["arj"], Writable: false),
        new("alz", "ALZ", FormatCategory.Archive, ["alz"], Writable: false),
        new("egg", "EGG", FormatCategory.Archive, ["egg"], Writable: false),
        new("split", "Split Archive", FormatCategory.Archive, ["001", "7z.001", "zip.001", "tar.001"], Writable: false),
        new(Folder, "Folder", FormatCategory.Archive, [""]),

        // CAD
        new("dwg", "DWG", FormatCategory.Cad, ["dwg"]),
        new("dxf", "DXF", FormatCategory.Cad, ["dxf"]),
        // PCB layers (RS-274X / Gerber X2): generic, Protel-style per-layer and board-outline extensions. GIMP brushes
        // also use .gbr; the reader tells them apart and says so.
        new("gerber", "Gerber", FormatCategory.Cad,
            ["gbr", "ger", "gtl", "gbl", "gto", "gbo", "gts", "gbs", "gtp", "gbp", "gko", "gm1"], Writable: false),
        // Toolpaths of 3D printers (slicers) and CNC machines, read only and drawn as a picture. ".nc" stays out (also
        // NetCDF, #562, #244), and so do ".tap" (also cassette images) and ".g" (also ANTLR and GAP; RepRapFirmware's
        // macros seldom have a toolpath).
        new("gcode", "G-code", FormatCategory.Cad, ["gcode", "gco", "ngc"], Writable: false),

        // Fonts
        new("ttf", "TTF", FormatCategory.Font, ["ttf"]),
        new("otf", "OTF", FormatCategory.Font, ["otf"]),
        new("woff", "WOFF", FormatCategory.Font, ["woff"]),
        new("woff2", "WOFF2", FormatCategory.Font, ["woff2"]),
        new("eot", "EOT", FormatCategory.Font, ["eot"]),
        new("fon", "FON", FormatCategory.Font, ["fon"], Writable: false),
        // Font collections: several fonts in one file, TrueType (.ttc) or CFF (.otc) outlines. Each font becomes a file.
        new("ttc", "TTC", FormatCategory.Font, ["ttc", "otc"], Writable: false),

        // Subtitles (text)
        new("srt", "SRT", FormatCategory.Subtitle, ["srt"]),
        new("sbv", "YouTube captions (SBV)", FormatCategory.Subtitle, ["sbv"], Writable: false),
        new("ass", "ASS", FormatCategory.Subtitle, ["ass"]),
        new("ssa", "SSA", FormatCategory.Subtitle, ["ssa"], Writable: false),
        new("vtt", "WebVTT", FormatCategory.Subtitle, ["vtt"]),
        new("smi", "SAMI", FormatCategory.Subtitle, ["smi", "sami"]),
        new("lrc", "LRC", FormatCategory.Subtitle, ["lrc"]),
        new("krc", "KRC", FormatCategory.Subtitle, ["krc"], Writable: false),
        new("ttml", "TTML", FormatCategory.Subtitle, ["ttml", "dfxp"]),
        new("sub", "MicroDVD", FormatCategory.Subtitle, ["sub"]),
        new("scc", "SCC", FormatCategory.Subtitle, ["scc"], Writable: false),
        // Blu-ray picture subtitles (PGS, #1872): read by Filee, text recognized with Tesseract or Apple Vision.
        new("sup", "Blu-ray subtitles (SUP)", FormatCategory.Subtitle, ["sup"], Writable: false),
        // DVD picture subtitles of a rip (VobSub, #2057): the index, whose pictures are in the .sub next to it.
        new("idx", "DVD subtitles (IDX)", FormatCategory.Subtitle, ["idx"], Writable: false),

        // 3D models
        new("glb", "GLB", FormatCategory.Model3D, ["glb"]),
        new("gltf", "glTF", FormatCategory.Model3D, ["gltf"]),
        new("stl", "STL", FormatCategory.Model3D, ["stl"]),
        new("obj", "OBJ", FormatCategory.Model3D, ["obj"]),
        new("3mf", "3MF", FormatCategory.Model3D, ["3mf"]),
        new("ply", "PLY", FormatCategory.Model3D, ["ply"]),
        new("fbx", "FBX", FormatCategory.Model3D, ["fbx"], Writable: false),
        new("3ds", "3DS", FormatCategory.Model3D, ["3ds"], Writable: false),
        new("step", "STEP", FormatCategory.Model3D, ["step", "stp"], Writable: false),
        // Source engine models (Garry's Mod and other Source games), read with the .vvd and .vtx beside them and their
        // textures from the "materials" folder above them.
        new("mdl", "Source model (MDL)", FormatCategory.Model3D, ["mdl"], Writable: false),
        // Studiomdl data, the text the Source engine's model compiler reads (from an MDL with its bones and weights).
        new("smd", "Studiomdl data (SMD)", FormatCategory.Model3D, ["smd"]),

        // Geospatial vector data (CSV with coordinates is a Data format and reaches these through the geo engine)
        new("geojson", "GeoJSON", FormatCategory.Geo, ["geojson"]),
        new("kml", "KML", FormatCategory.Geo, ["kml"]),
        new("kmz", "KMZ", FormatCategory.Geo, ["kmz"]),
        new("gpx", "GPX", FormatCategory.Geo, ["gpx"]),
        new("shp", "Shapefile", FormatCategory.Geo, ["shp"]),
        // Activity files read by the geo engine (issue #451); .fits/.fts stay FITS.
        new("fit", "Garmin FIT", FormatCategory.Geo, ["fit"], Writable: false),
        // OpenStreetMap XML exports read by the geo engine (issue #713); the binary .osm.pbf is not read.
        new("osm", "OpenStreetMap", FormatCategory.Geo, ["osm"], Writable: false),
        // OGC GeoPackage vector tables (.gpkg, issue #1007) read by Filee's own SQLite/WKB reader; raster tiles aren't read.
        new("gpkg", "GeoPackage", FormatCategory.Geo, ["gpkg"], Writable: false),
        // ECDIS route exchange XML (IEC 61174, issue #1998).
        new("rtz", "RTZ", FormatCategory.Geo, ["rtz"]),
    ];

    private static readonly Dictionary<string, FileFormat> ById =
        Known.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, FileFormat> ByExtension =
        Known.Where(f => f.Readable)
             .SelectMany(f => f.Extensions.Where(e => e.Length > 0).Select(e => (e, f)))
             .ToDictionary(x => x.e, x => x.f, StringComparer.OrdinalIgnoreCase);

    /// <summary>Extensions made of two parts ("tar.gz"), checked before the last part alone.</summary>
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

    /// <summary>Every embroidery design format Filee reads and writes.</summary>
    public static readonly IReadOnlySet<string> EmbroideryFormats = new HashSet<string>(
        [
            "101", "10o", "a100", "bro", "csd", "dst", "dsb", "dsz", "emb-dat", "emb-jefplus",
            "emb-jpx", "emb-pcd", "emb-spx", "emb-tap", "emd", "exp", "exy", "fxy", "gt", "hus",
            "inb", "iqp", "jef", "ksm", "m3", "max", "mit", "new", "pcm", "pcq", "pcs",
            "pec", "pes", "phb", "phc", "pmu", "pum", "sef", "sew", "shv", "sst", "stc", "stx",
            "tbf", "u01", "vip", "vp3", "vp4", "xxx", "z01", "zhs", "zxy",
        ], StringComparer.OrdinalIgnoreCase);

    /// <summary>True for one of the 52 built-in embroidery design formats.</summary>
    public static bool IsEmbroidery(string id) => EmbroideryFormats.Contains(id);

    /// <summary>
    /// Detects the format of a file from its extension. Extensions shared with other file types are checked
    /// against the file's header first, so embroidery designs reach the embroidery readers.
    /// </summary>
    public static FileFormat? Detect(string path)
    {
        var extension = ExtensionOf(path);
        // .cls is shared by VBA class modules and LaTeX class files: the content decides (#2704).
        if (string.Equals(extension, "cls", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length is > 0 and <= 32 * 1024 * 1024)
                {
                    var head = new byte[Math.Min(info.Length, 64 * 1024)];
                    using var stream = File.OpenRead(path);
                    stream.ReadExactly(head, 0, head.Length);
                    if (ClassModuleSniff.IsLatexClass(head))
                        return ById.GetValueOrDefault("tex");
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (EmbroiderySniff.IsSharedExtension(extension))
        {
            if (File.Exists(path))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length is > 4 and <= 32 * 1024 * 1024)
                    {
                        var head = new byte[Math.Min(info.Length, 64 * 1024)];
                        using var stream = File.OpenRead(path);
                        stream.ReadExactly(head, 0, head.Length);
                        if (EmbroiderySniff.DetectId(head, info.Length, extension) is { } id)
                            return ById.GetValueOrDefault(id);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            // A shared extension never resolves to an embroidery format by name alone.
            var fallback = FindByExtension(extension);
            return fallback is not null && IsEmbroidery(fallback.Id) ? null : fallback;
        }
        return FindByExtension(extension);
    }

    /// <summary>
    /// True when <paramref name="format"/> is a waveform / audio-stream format (<see cref="FileFormat.IsSound"/>),
    /// excluding symbolic music notation such as MIDI and MusicXML.
    /// </summary>
    public static bool IsSound(FileFormat? format) => format?.IsSound == true;

    /// <inheritdoc cref="IsSound(FileFormat?)"/>
    public static bool IsSound(string formatId) => FindById(formatId)?.IsSound == true;

    /// <summary>
    /// True for a Windows program or library (<see cref="Program"/>). Filee reads its icon when the file is dropped or
    /// named, but never opens one (it would start the program) and never takes one from a folder by itself.
    /// </summary>
    public static bool IsProgram(string path) => Detect(path)?.Id == Program;

    /// <summary>
    /// The extension of <paramref name="path"/> without the dot, including known two-part extensions
    /// ("archive.tar.gz" → "tar.gz", "photo.jpg" → "jpg").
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
