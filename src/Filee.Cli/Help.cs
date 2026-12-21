// Usage text of the "verto" command.

using System.Reflection;
using Filee.Core.Watching;

namespace Filee.Cli;

internal static class Help
{
    public static string Version =>
        typeof(Help).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    public static string Text(string? command) => command?.ToLowerInvariant() switch
    {
        "convert" => Convert,
        "watch" => Watch,
        "formats" => "Usage: verto formats [<format>] [--json]\n\nLists every format, or what one format converts to.\n" +
                     "With --json, prints the same as JSON (for scripts and other programs). For one format, \"targets\" are\n" +
                     "what it converts to now, \"withEngines\" what it converts to once an optional engine is installed, and\n" +
                     "\"needsEngines\" the engines each of those needs, keyed by target (install them with 'verto engines').\n",
        "presets" => Presets,
        "engines" => Engines,
        _ => General,
    };

    private static string General => $"""
        Verto: convert files offline from the command line.

        Usage:
          verto convert <files or folders...> --to <format> [options]
          verto convert <files or folders...> --preset <preset> [options]
          verto watch <folder> --to <format> [options]
          verto formats [<format>] [--json]
          verto presets [--json]
          verto presets check <folder> [--json]
          verto engines [--json]
          verto engines (install | remove) <engine> [--json]
          verto engines download <engine> -o <folder> [--json]
          verto help [<command>]
          verto version

        Examples:
          verto convert folder --to pdf
          verto convert photo.heic --to jpg
          verto convert *.png --to webp --quality 80 -o converted
          verto convert {ExampleFolder("Scans")} --recursive --preset to-pdf
          verto watch {ExampleFolder("Inbox")} --to pdf --move-originals
          verto engines install rhwp

        Presets and engines are the ones in the Verto app. Exit codes: 0 nothing failed (skipped
        files included), 1 some failed or were cancelled, 2 wrong arguments or a missing input, 3 nothing to
        convert.

        With --json, an error goes to stdout as one JSON document with "error" (the message) and "errorKey":
        cli.usage, cli.not_found (with "paths", the inputs that don't exist), cli.no_files, cli.unknown_format,
        cli.unknown_preset, cli.unknown_engine or cli.watch_failed. The exit code is the same as without --json.

        """;

    private static string ExampleFolder(string name) => OperatingSystem.IsWindows() ? $@"D:\{name}" : $"~/{name}";

    private const string Presets = """
        Usage: verto presets [--json]
               verto presets check <folder> [--json] [--quiet]

        Lists the presets saved in Verto (built-in and your own). With --json, prints the same as JSON (for scripts
        and other programs).

        'check' checks a shared preset for the preset gallery: a folder with preset.json (what Settings → General →
        Export writes, with at most 20 presets and one donut), meta.json (optional) and 1 to 4 pictures in images/
        (1.png … 4.webp; PNG, JPEG or WebP, 640 to 2,560 pixels on the long edge, at most 2 MB, not animated).
        Only fields on the gallery's list may be in preset.json, and nothing that runs a program or carries a folder
        of one's own, a password, a path, a link or personal metadata (names, places, copyright owners). Settings that
        touch the installer's files (replacing or moving originals, overwriting, metadata) pass with a warning. It reads
        nothing else and changes nothing.
        Exit codes: 0 the preset may be shared, 1 it has problems, 2 the folder doesn't exist.

        Options:
              --json             Print the result as JSON: "ok", "errors" (each with "code", "file", "path" and
                                 "message") and "derived" (what the preset is: "kinds", "formats" with "from" and
                                 "to", "minVersion", the number of "presets" and "profiles", the "sha256" of
                                 preset.json and "warnings", each with "code", "severity" (high, medium or info),
                                 "message" and the "presets" that have it)
              --quiet            Print nothing when the preset passes

        """;

    private const string Engines = """
        Usage: verto engines [--json]
               verto engines install <engine> [--from <file or folder>...] [--json] [--quiet]
               verto engines download <engine> -o <folder> [--json] [--quiet]
               verto engines remove <engine> [--json] [--quiet]

        Lists the optional engines of Settings → Engines, or installs or removes
        one with the same download and checks as the app. 'remove' only removes what Verto downloaded; your own copy
        and one found on this computer are left alone.

        Without internet: 'download' saves an engine's files in a folder on a computer with internet, and
        'install --from' installs them from that folder (or from the files downloaded by hand). The files have to be
        the ones this version of Verto downloads: each is checked against its SHA-256 before anything is installed.

        In the JSON of the list, "version" is the version Verto downloads, also for an engine whose status is
        "owncopy" (your own copy or one found on this computer).

        Options:
              --from <path>      Take the engine's files from this file or folder instead of downloading them
                                 (can be given more than once)
          -o, --output <folder>  Where 'download' saves the files
              --json             Print the result as JSON; progress goes to stderr, one JSON object per line
              --quiet            Print nothing but errors

        """;

    private const string Convert = """
        Usage: verto convert <files or folders...> (--to <format> | --preset <preset>) [options]

        Files can be wildcards (*.heic). Folders convert the files in them that Verto knows.

        Options:
          -t, --to <format>      Target format, e.g. jpg, png, pdf, docx (see 'verto formats')
          -p, --preset <preset>  A preset from the app, by id or name (see 'verto presets')
          -o, --output <folder>  Save there instead of next to the sources
          -r, --recursive        Include sub folders
              --sort <order>     The order files merge in: name, name-desc, modified, modified-desc, created or
                                 created-desc (default: as given; a folder or wildcard as the file system lists it).
                                 By name, each folder's files stay together, sub folders first. Where a file has
                                 no creation date (some Linux file systems), created uses its change or modified date
          -q, --quality <1-100>  Image quality for JPG, WebP, AVIF, …
              --merged-cells <smart|keep|fill>
                                 PDF, DOCX or HTML tables to XLSX, ODS or CSV: smart keeps the header's merges and
                                 numbers, fills text spanning the body's rows; keep merges as drawn; fill repeats
                                 each value
              --pages <range>    The pages of PDFs, e.g. 13-55 or 1-3,8,12-15 (default: the preset's).
                                 Also odd, even (1-10 odd) and reverse (last page first, PDF to PDF)
              --split-every <n>  PDF to PDF: a file for every n pages, named _p1-50, _p51-100, … (1: one per page)
              --split-parts <n>  PDF to PDF: n files of the same length, e.g. 2 for halves
              --overwrite        Replace existing output files (default: add a number)
              --skip             Leave existing output files alone
              --keep-dates       Give converted files the created and modified dates of the originals
              --zip              Save the result of each file as one ZIP (a Shapefile's files together)
              --json             Print the result as JSON (for scripts and other programs); events go to stderr
              --quiet            Print nothing but errors

        With --json, stdout gets one JSON document when the job is done. While it runs, stderr gets one JSON object per
        line: {"event":"progress","source":…,"fraction":…} (0 to 1, about every 150 ms while it changes) and
        {"event":"file",…} as each file is done, with the fields of its entry in "files".

        """;

    private static string Watch => FormattableString.Invariant($$"""
        Usage: verto watch <folder> (--to <format> | --preset <preset>) [options]

        Converts files that land in the folder until Ctrl+C. Files are converted once they are complete (no
        longer growing or open in another program). Output goes to a "converted" folder inside it unless -o is given.

        Options:
          -t, --to <format>      Target format
          -p, --preset <preset>  A preset from the app, by id or name
          -o, --output <folder>  Where converted files go (default: <folder>{{Path.DirectorySeparatorChar}}converted)
          -r, --recursive        Also watch sub folders (their files keep the sub folder in the output)
              --move-originals   Move converted sources to <folder>{{Path.DirectorySeparatorChar}}originals; files already waiting are
                                 converted at start
              --settle <seconds> How long a file must stay unchanged (default {{FolderWatcher.DefaultSettleTime.TotalSeconds}})
              --keep-dates       Give converted files the created and modified dates of the originals
              --zip              Save the result of each file as one ZIP (a Shapefile's files together)
              --json             Print events as JSON instead, one object per line (for scripts and other programs)
              --quiet            Print nothing but errors

        With --json, stdout gets nothing but events: {"event":"started",…} with the folder, preset, target and output
        folder, {"event":"file",…} as each file is done (the fields of 'verto convert --json'), and
        {"event":"stopped"} on Ctrl+C. An error is {"event":"error","error":…,"errorKey":…} instead, as in 'verto help'.

        """);
}
