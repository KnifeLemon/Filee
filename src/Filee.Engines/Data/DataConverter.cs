// Structured data between JSON, JSON Lines, YAML, TOML and XML (and CSV for tables), plus vCard contacts and iCalendar ↔ CSV,
// and NEXUS, FASTA and PHYLIP biological sequence alignments ↔ each other, in-process. Every tree format is read into
// one tree (DataTree) and written from it, so structure and types carry over as far as the target can hold them; see the
// format files for what each one loses (TOML has no null, XML no types, CSV only tables). Output is UTF-8 without BOM
// (CSV: with BOM, like the spreadsheet engine), indented by two spaces. Spreadsheets reach JSON and the others through
// CSV (XLSX → CSV → JSON), contacts and calendars through CSV as well. HAR network logs are read as JSON, and become a
// table of their requests (HarData). Property lists (.plist, XML or binary) are read by PlistData and reach the same
// targets, and plain text as the YAML listing of their tree. Sequence alignments are read and written by SequenceAlignment.
// Access Jet 4 databases (.mdb) are read by JetDatabase and exported to one JSON file keyed by table name.
// Sogou Pinyin dictionaries (.scel) are read by SogouScel and written as a word list (TXT) or a Rime dictionary (YAML).
// SnapGene DNA files (.dna) are read by SnapGeneDna and written as FASTA (sequence only) or GenBank (.gb, with features).
// RIS and BibTeX reference lists (.ris, .bib) are read by RisReferences and BibReferences and written as a CSV table, one
// row per reference.
// Electronic invoices (UBL and CII XML) are read by EInvoice and written as a CSV table, one row per line of the invoice.

using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Data;

/// <summary>JSON, JSON Lines, YAML, TOML, XML and CSV into each other; vCard and iCalendar ↔ CSV; RIS and BibTeX references → CSV; electronic invoices (UBL, CII) → CSV; HAR and property lists → all of them; Access Jet 4 (.mdb) → JSON; Sogou dictionaries (.scel) → TXT and Rime; NEXUS, FASTA and PHYLIP alignments ↔ each other; SnapGene DNA (.dna) → FASTA and GenBank.</summary>
public sealed class DataConverter : IConverter, IInvoiceCheck
{
    private static readonly string[] Trees = ["json", "jsonl", "yaml", "toml", "xml"];
    private static readonly string[] Alignments = ["nex", "fasta", "phy"];

    public string Id => "data";
    public string DisplayName => "Data (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. Trees.SelectMany(from => Trees.Where(to => to != from).Select(to => new ConversionEdge(from, to))),
        .. Trees.Select(from => new ConversionEdge(from, "csv")),
        .. Trees.Select(to => new ConversionEdge("csv", to)),
        new("vcf", "csv"),
        new("csv", "vcf"),
        .. Trees.Append("csv").Select(to => new ConversionEdge("har", to)),
        .. Trees.Append("csv").Append("txt").Select(to => new ConversionEdge("plist", to)),
        new("mdb", "json"),
        // Text dumps of a word list, not documents: never a hop on the way to another format.
        new("scel", "txt", DirectOnly: true),
        new("scel", "yaml", DirectOnly: true),
        new("ics", "csv"),
        new("csv", "ics"),
        new("ris", "csv"),
        new("bib", "csv"),
        new("txt", "csv", DirectOnly: true),
        // VBA modules become a table of their source lines (#2704): CSV and the data formats written from a table.
        .. Trees.Append("csv").Select(to => new ConversionEdge("vba", to, DirectOnly: true)),
        .. Alignments.SelectMany(from => Alignments.Where(to => to != from).Select(to => new ConversionEdge(from, to))),
        // SnapGene DNA sequences: sequence-only FASTA or annotated GenBank, direct steps only.
        new("dna", "fasta", DirectOnly: true),
        new("dna", "gb", DirectOnly: true),
    ];

    public EngineStatus GetStatus() =>
        EngineStatus.Available("JSON, JSON Lines, YAML, TOML, XML, CSV ↔ each other; vCard and iCalendar ↔ CSV; RIS and BibTeX references → CSV; electronic invoices (UBL, CII) → CSV; property lists → each of them and TXT; Access Jet 4 (.mdb) → JSON; Sogou dictionaries (.scel) → TXT and Rime YAML; NEXUS, FASTA and PHYLIP alignments ↔ each other; SnapGene DNA (.dna) → FASTA and GenBank",
            $"{EngineVersions.BuiltIn} · {EngineVersions.Library("YamlDotNet", typeof(YamlDotNet.RepresentationModel.YamlStream))}"
            + $" · {EngineVersions.Library("Tomlyn", typeof(Tomlyn.TomlSerializer))}");

    public bool IsInvoice(string path, string format) => format == "xml" && EInvoice.IsInvoice(path);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            progress?.Report(0.1);
            if (step.From == "mdb")
            {
                if (step.Output.Allocate("json") is not { } jsonPath)
                    return [];
                JetDatabase.ExportToJson(step.InputPath, jsonPath, progress, cancellationToken: cancellationToken);
                progress?.Report(1);
                return [jsonPath];
            }
            if (step.From == "scel")
            {
                var dictionary = SogouScel.Read(step.InputPath, cancellationToken);
                progress?.Report(0.6);
                if (step.Output.Allocate(step.To) is not { } scelOutput)
                    return [];
                if (step.To == "yaml")
                    SogouScel.WriteRime(dictionary.Entries, SogouScel.RimeName(scelOutput),
                        Path.GetFileName(step.OriginalSourcePath ?? step.InputPath), scelOutput, cancellationToken);
                else
                    SogouScel.WriteWordList(dictionary.Entries, scelOutput, cancellationToken);
                progress?.Report(1);
                return [scelOutput];
            }
            if (step.From == "dna")
            {
                var record = SnapGeneDna.Read(step.InputPath, cancellationToken);
                progress?.Report(0.6);
                var name = Path.GetFileNameWithoutExtension(step.OriginalSourcePath ?? step.InputPath);
                if (step.Output.Allocate(step.To) is not { } dnaOutput)
                    return [];
                if (step.To == "gb")
                    SnapGeneDna.WriteGenBank(record, name, dnaOutput, cancellationToken);
                else
                    SnapGeneDna.WriteFasta(record, name, dnaOutput, cancellationToken);
                progress?.Report(1);
                return [dnaOutput];
            }
            if (step.From is "nex" or "fasta" or "phy")
            {
                var source = HwpxConverter.DecodeText(File.ReadAllBytes(step.InputPath));
                var alignment = SequenceAlignment.Read(source, step.From, cancellationToken);
                progress?.Report(0.6);
                var rendered = SequenceAlignment.Write(alignment, step.To, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate(step.To) is not { } outputPath)
                    return [];
                WriteAtomically(outputPath, rendered, cancellationToken);
                progress?.Report(1);
                return [outputPath];
            }
            if (step.From == "txt" && step.To == "csv")
            {
                var source = HwpxConverter.DecodeText(File.ReadAllBytes(step.InputPath));
                var table = FreeMasterText.Read(source);
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate("csv") is not { } csv)
                    return [];
                CsvFormat.WriteRows(table, csv);
                progress?.Report(1);
                return [csv];
            }
            if (step.From == "vba")
            {
                var source = HwpxConverter.DecodeText(File.ReadAllBytes(step.InputPath));
                cancellationToken.ThrowIfCancellationRequested();
                if (step.To == "csv")
                {
                    if (step.Output.Allocate("csv") is not { } csv)
                        return [];
                    CsvFormat.WriteRows(VbaSourceText.Rows(source), csv);
                    progress?.Report(1);
                    return [csv];
                }
                var vbaTree = VbaSourceText.Tree(source);
                var vbaText = step.To switch
                {
                    "json" => JsonData.Write(vbaTree),
                    "jsonl" => JsonData.WriteLines(vbaTree),
                    "yaml" => YamlData.Write(vbaTree),
                    "toml" => TomlData.Write(vbaTree),
                    "xml" => XmlData.Write(vbaTree),
                    _ => throw new NotSupportedException($"VBA module → {step.To} is not supported."),
                };
                if (step.Output.Allocate(step.To) is not { } vbaOutput)
                    return [];
                File.WriteAllText(vbaOutput, vbaText, Utf8);
                progress?.Report(1);
                return [vbaOutput];
            }
            if (step.From == "vcf")
            {
                var contacts = VCard.Read(File.ReadAllBytes(step.InputPath));
                if (contacts.Count == 0)
                    throw new InvalidDataException("The file has no vCard contacts.");
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate("csv") is not { } csv)
                    return [];
                CsvFormat.WriteRows(VCard.ToRows(contacts), csv);
                progress?.Report(1);
                return [csv];
            }
            if (step.To == "vcf")
            {
                var contacts = VCard.FromRows(CsvData.ReadRows(step.InputPath));
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate("vcf") is not { } vcf)
                    return [];
                File.WriteAllText(vcf, VCard.Write(contacts), Utf8);
                progress?.Report(1);
                return [vcf];
            }
            if (step.From is "ris" or "bib")
            {
                var source = HwpxConverter.DecodeText(File.ReadAllBytes(step.InputPath));
                var references = (step.From == "ris" ? RisReferences.ToRows(RisReferences.Read(source)) : BibReferences.ToRows(BibReferences.Read(source))).ToList();
                if (references.Count == 1)
                    throw new InvalidDataException($"The file has no {(step.From == "ris" ? "RIS" : "BibTeX")} references.");
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate("csv") is not { } csv)
                    return [];
                CsvFormat.WriteRows(references, csv);
                progress?.Report(1);
                return [csv];
            }
            if (step is { From: "xml", To: "csv" } && EInvoice.IsInvoice(step.InputPath))
            {
                var table = EInvoice.Load(step.InputPath).Table();
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate("csv") is not { } csv)
                    return [];
                CsvFormat.WriteRows(table, csv);
                progress?.Report(1);
                return [csv];
            }
            if (step.From == "ics")
            {
                var components = ICalendar.Read(File.ReadAllBytes(step.InputPath));
                if (components.Count == 0)
                    throw new InvalidDataException("The file has no iCalendar events or to-dos.");
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate("csv") is not { } csv)
                    return [];
                CsvFormat.WriteRows(ICalendar.ToRows(components), csv);
                progress?.Report(1);
                return [csv];
            }
            if (step.To == "ics")
            {
                var components = ICalendar.FromRows(CsvData.ReadRows(step.InputPath));
                if (components.Count == 0)
                    throw new InvalidDataException("The table has no iCalendar events or to-dos.");
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Output.Allocate("ics") is not { } ics)
                    return [];
                File.WriteAllText(ics, ICalendar.Write(components), Utf8);
                progress?.Report(1);
                return [ics];
            }

            var tree = Read(step.InputPath, step.From);
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0.6);
            if (step.To == "txt")
            {
                // A property list as text to read: the indented key: value listing of YAML, UTF-8 with a BOM like other TXT files.
                var listing = YamlData.Write(tree);
                if (step.Output.Allocate("txt") is not { } txt)
                    return [];
                File.WriteAllText(txt, listing, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                progress?.Report(1);
                return [txt];
            }
            // Built before a path is taken, so a tree the target can't hold leaves no empty file behind.
            var text = step.To switch
            {
                "csv" => null,
                "json" => JsonData.Write(tree),
                "jsonl" => JsonData.WriteLines(tree),
                "yaml" => YamlData.Write(tree),
                "toml" => TomlData.Write(tree),
                "xml" => XmlData.Write(tree),
                _ => throw new NotSupportedException($"Data → {step.To} is not supported."),
            };
            var rows = step.To != "csv" ? null : step.From == "har" ? HarData.Table(tree) : CsvData.Table(tree);
            if (step.Output.Allocate(step.To) is not { } output)
                return [];
            if (rows is not null)
                CsvFormat.WriteRows(rows, output);
            else
                File.WriteAllText(output, text, Utf8);
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    /// <summary>Reads a data file of a format id this engine accepts into the common tree.</summary>
    internal static object? Read(string path, string format) => format switch
    {
        "xml" => XmlData.Read(path),
        "csv" => CsvData.Read(path),
        "plist" => PlistData.Read(path),
        _ => ReadText(HwpxConverter.DecodeText(File.ReadAllBytes(path)), format),
    };

    private static void WriteAtomically(string outputPath, string text, CancellationToken cancellationToken)
    {
        var temp = outputPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(temp, text, Utf8);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, outputPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }

    private static object? ReadText(string text, string format) => format switch
    {
        "json" or "har" => JsonData.Read(text),
        "jsonl" => JsonData.ReadLines(text),
        "yaml" => YamlData.Read(text),
        "toml" => TomlData.Read(text),
        _ => throw new NotSupportedException($"{format} → data is not supported."),
    };
}
