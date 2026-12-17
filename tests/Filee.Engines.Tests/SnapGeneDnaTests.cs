// SnapGene DNA sequence files (.dna, issue #2259): read into sequence, topology, optional notes and features, written
// as FASTA or GenBank (.gb), and refused when invalid, truncated or over limits. Inputs are built byte by byte with
// SnapGeneDnaTestFile.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Data;
using static Filee.Engines.Tests.SnapGeneDnaTestFile;

namespace Filee.Engines.Tests;

public class SnapGeneDnaTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    // 68 bases: wraps into 2 FASTA lines (60 + 8) and 2 GenBank ORIGIN lines (1..60 and 61..68).
    private const string SampleSequence = "ATGCGTACGTTAGCTAGCTAGGCTAATGCGATCGATCGTTAACCGGAATTCCGGAATTCCGGATCAGT";

    private const string SampleFeaturesXml = """
        <Features>
          <Feature name="AmpR" type="CDS" directionality="1">
            <Segment range="1-30" type="standard"/>
            <Q name="note"><V text="&lt;html&gt;&lt;body&gt;Ampicillin &lt;b&gt;resistance&lt;/b&gt; &amp;amp; &quot;marker&quot; gene with a very long description that wraps cleanly across seventy nine columns&lt;/body&gt;&lt;/html&gt;"/></Q>
            <Q name="codon_start"><V int="1"/></Q>
            <Q name="translation"><V predef="MRTLAS"/></Q>
          </Feature>
          <Feature name="lac promoter" type="promoter region" directionality="2">
            <Segment range="35-45" type="standard"/>
            <Segment range="50-65" type="standard"/>
          </Feature>
        </Features>
        """;

    private string SaveSample(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private static ConversionRefusedException Refused(
        byte[] bytes,
        long maxFileBytes = SnapGeneDna.MaxFileBytes,
        int maxSequenceLength = SnapGeneDna.MaxSequenceLength,
        int maxFeaturesBytes = SnapGeneDna.MaxFeaturesBytes,
        int maxFeatures = SnapGeneDna.MaxFeatures,
        int maxSegmentsPerFeature = SnapGeneDna.MaxSegmentsPerFeature,
        int maxQualifierTextLength = SnapGeneDna.MaxQualifierTextLength) =>
        Assert.Throws<ConversionRefusedException>(() => SnapGeneDna.Read(
            bytes, TestContext.Current.CancellationToken,
            maxFileBytes, maxSequenceLength, maxFeaturesBytes, maxFeatures, maxSegmentsPerFeature, maxQualifierTextLength));

    // ───────────────────────── FASTA & GenBank output ─────────────────────────

    [Fact]
    public async Task Linear_sequence_with_two_features_writes_exact_fasta()
    {
        var input = SaveSample("pTest1.dna", Build(SampleSequence, circular: false, SampleFeaturesXml));

        var output = await ConvertAsync(input, "fasta");

        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.EndsWith(".fasta", output);
        Assert.Equal(
            ">pTest1\n"
            + "ATGCGTACGTTAGCTAGCTAGGCTAATGCGATCGATCGTTAACCGGAATTCCGGAATTCC\n"
            + "GGATCAGT\n",
            new UTF8Encoding(false, true).GetString(bytes));
    }

    [Fact]
    public void Linear_sequence_with_two_features_writes_exact_genbank()
    {
        var record = SnapGeneDna.Read(Build(SampleSequence, circular: false, SampleFeaturesXml), TestContext.Current.CancellationToken);
        using var writer = new StringWriter { NewLine = "\n" };
        SnapGeneDna.WriteGenBank(record, "pTest1", writer, TestContext.Current.CancellationToken, new DateOnly(2026, 12, 16));
        var actual = writer.ToString();

        var expected =
            "LOCUS       pTest1                    68 bp    DNA     linear   UNA 16-DEC-2026\n"
            + "DEFINITION  .\n"
            + "ACCESSION   .\n"
            + "VERSION     .\n"
            + "KEYWORDS    .\n"
            + "SOURCE      .\n"
            + "  ORGANISM  .\n"
            + "FEATURES             Location/Qualifiers\n"
            + "     CDS             1..30\n"
            + "                     /label=\"AmpR\"\n"
            + "                     /note=\"Ampicillin resistance & \"\"marker\"\" gene with a very\n"
            + "                     long description that wraps cleanly across seventy nine\n"
            + "                     columns\"\n"
            + "                     /codon_start=1\n"
            + "                     /translation=\"MRTLAS\"\n"
            + "     promoter_region complement(join(35..45,50..65))\n"
            + "                     /label=\"lac promoter\"\n"
            + "ORIGIN\n"
            + "        1 atgcgtacgt tagctagcta ggctaatgcg atcgatcgtt aaccggaatt ccggaattcc\n"
            + "       61 ggatcagt\n"
            + "//\n";

        Assert.Equal(expected, actual);
        // Every GenBank line stays within 79 columns.
        Assert.All(actual.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => Assert.True(line.Length <= 79, $"Line too long ({line.Length}): {line}"));
    }

    [Fact]
    public async Task GenBank_conversion_writes_gb_file_without_bom()
    {
        var input = SaveSample("vector.dna", Build(SampleSequence, circular: true, SampleFeaturesXml));

        var output = await ConvertAsync(input, "gb");

        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.EndsWith(".gb", output);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        Assert.DoesNotContain("\r", text);
        Assert.Contains("LOCUS       vector                    68 bp    DNA     circular UNA ", text);
        Assert.Contains("     promoter_region complement(join(35..45,50..65))\n", text);
        Assert.Contains("       61 ggatcagt\n//\n", text);
    }

    [Fact]
    public void Circular_topology_writes_circular_in_locus_and_ignores_other_flag_bits()
    {
        var bytes = Build("ATGCATGC", circular: true, extraPackets: []);
        // Set strandedness/methylation bits alongside bit 0.
        var record = SnapGeneDna.Read([.. Cookie(), .. DnaPacket("ATGCATGC", circular: true, extraFlags: 0x06)], TestContext.Current.CancellationToken);
        Assert.True(record.IsCircular);

        using var writer = new StringWriter { NewLine = "\n" };
        SnapGeneDna.WriteGenBank(record, "very_long_plasmid_name_12345", writer, TestContext.Current.CancellationToken, new DateOnly(2026, 5, 1));
        var firstLine = writer.ToString().Split('\n')[0];

        Assert.Equal("LOCUS       very_long_plasmi           8 bp    DNA     circular UNA 01-MAY-2026", firstLine);
        Assert.Equal(79, firstLine.Length);
    }

    [Fact]
    public void Missing_features_packet_produces_valid_genbank_with_empty_features_table()
    {
        var record = SnapGeneDna.Read(Build("ATGCATGC"), TestContext.Current.CancellationToken);
        Assert.Empty(record.Features);

        using var writer = new StringWriter { NewLine = "\n" };
        SnapGeneDna.WriteGenBank(record, "bare", writer, TestContext.Current.CancellationToken, new DateOnly(2026, 1, 2));

        Assert.Equal(
            "LOCUS       bare                       8 bp    DNA     linear   UNA 02-JAN-2026\n"
            + "DEFINITION  .\n"
            + "ACCESSION   .\n"
            + "VERSION     .\n"
            + "KEYWORDS    .\n"
            + "SOURCE      .\n"
            + "  ORGANISM  .\n"
            + "FEATURES             Location/Qualifiers\n"
            + "ORIGIN\n"
            + "        1 atgcatgc\n"
            + "//\n",
            writer.ToString());
    }

    [Fact]
    public void Notes_description_fills_definition_and_primers_and_unknown_packets_are_skipped()
    {
        var notes = "<Notes><Description>&lt;html&gt;&lt;body&gt;Synthetic &lt;i&gt;cloning&lt;/i&gt; vector&lt;/body&gt;&lt;/html&gt;</Description></Notes>";
        var features = """
            <Features>
              <Feature name="site" type="" directionality="0">
                <Segment range="4-4"/>
                <Q name="label"><V text="CustomLabel"/></Q>
              </Feature>
              <Feature name="both" type="misc_bind" directionality="3">
                <Segment range="1-3"/>
              </Feature>
            </Features>
            """;
        var bytes = Build("ATGCATGC", false, features, notes,
            Packet(0x05, "primer-data"u8),
            Packet(0x11, [1, 2, 3, 4]));

        var record = SnapGeneDna.Read(bytes, TestContext.Current.CancellationToken);
        Assert.Equal("Synthetic cloning vector", record.Description);
        Assert.Equal(2, record.Features.Count);

        using var writer = new StringWriter { NewLine = "\n" };
        SnapGeneDna.WriteGenBank(record, "notes_test", writer, TestContext.Current.CancellationToken, new DateOnly(2026, 3, 4));
        var text = writer.ToString();
        Assert.Contains("DEFINITION  Synthetic cloning vector\n", text);
        // Empty type falls back to misc_feature; single base writes bare "4"; existing label qualifier is not duplicated.
        Assert.Contains("     misc_feature    4\n                     /label=\"CustomLabel\"\n", text);
        Assert.DoesNotContain("/label=\"site\"", text);
        // Directionality 3 (both) is treated as forward.
        Assert.Contains("     misc_bind       1..3\n                     /label=\"both\"\n", text);
    }

    [Fact]
    public void Feature_ranges_past_the_sequence_end_are_clamped_or_dropped_without_exception()
    {
        var features = """
            <Features>
              <Feature name="clamped" type="CDS" directionality="1">
                <Segment range="5-500"/>
              </Feature>
              <Feature name="outside" type="CDS" directionality="1">
                <Segment range="100-200"/>
              </Feature>
              <Feature name="inverted" type="CDS" directionality="1">
                <Segment range="8-2"/>
              </Feature>
            </Features>
            """;
        var record = SnapGeneDna.Read(Build("ATGCATGCAT", false, features), TestContext.Current.CancellationToken);

        var feature = Assert.Single(record.Features);
        Assert.Equal("clamped", feature.Name);
        Assert.Equal([new SnapGeneSegment(5, 10)], feature.Segments);
    }

    [Fact]
    public void A_feature_across_the_origin_of_a_circular_sequence_is_joined()
    {
        var features = """
            <Features>
              <Feature name="ori" type="rep_origin" directionality="1">
                <Segment range="8-2"/>
              </Feature>
              <Feature name="back" type="CDS" directionality="2">
                <Segment range="9-3"/>
                <Q name="codon_start"><V int="1"/></Q>
                <Q name="transl_table"><V int="11"/></Q>
                <Q name="product"><V text="1"/></Q>
              </Feature>
            </Features>
            """;
        var record = SnapGeneDna.Read(Build("ATGCATGCAT", true, features), TestContext.Current.CancellationToken);

        using var writer = new StringWriter();
        SnapGeneDna.WriteGenBank(record, "plasmid", writer, TestContext.Current.CancellationToken);
        var text = writer.ToString();
        Assert.Contains("     rep_origin      join(8..10,1..2)\n", text);
        Assert.Contains("     CDS             complement(join(9..10,1..3))\n", text);
        // Numbers the feature table writes bare stay bare; any other value is quoted, a number too.
        Assert.Contains("/codon_start=1\n", text);
        Assert.Contains("/transl_table=11\n", text);
        Assert.Contains("/product=\"1\"\n", text);
    }

    // ───────────────────────── Invalid, truncated, and oversize files ─────────────────────────

    [Fact]
    public void Non_snapgene_files_and_wrong_cookie_are_refused_as_invalid()
    {
        byte[][] badInputs =
        [
            [],
            [0x09, 0, 0],
            Encoding.ASCII.GetBytes("not a snapgene file at all"),
            [.. Packet(0x00, [0, (byte)'A', (byte)'T']), .. Cookie()],
            [.. Cookie(magic: "SnapGeno"), .. DnaPacket("ATGC")],
            [.. Cookie(fileType: 2), .. DnaPacket("ATGC")],
            [.. Packet(0x09, "SnapGene"u8), .. DnaPacket("ATGC")],
            // File starting with 0x09 followed by huge random bytes must still be dna_invalid, not too_large.
            [0x09, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o'],
        ];

        Assert.All(badInputs, bytes => Assert.Equal("error.dna_invalid", Refused(bytes).ErrorKey));
    }

    [Fact]
    public void Truncated_packets_and_missing_sequence_are_refused_as_invalid()
    {
        var valid = Build("ATGCATGC", false, SampleFeaturesXml, extraPackets: [Packet(0x05, "primers"u8)]);

        // Truncated cookie, truncated packet header, truncated DNA payload, truncated skipped packet, no DNA packet.
        byte[][] broken =
        [
            Cookie()[..10],
            [.. Cookie(), 0x00, 0x00, 0x00],
            [.. Cookie(), .. RawHeader(0x00, 10, [0, (byte)'A', (byte)'T'])],
            [.. Cookie(), .. DnaPacket("ATGC"), .. RawHeader(0x05, 50, [1, 2, 3])],
            [.. Cookie(), .. FeaturesPacket("<Features/>")],
            [.. Cookie(), .. DnaPacket("")],
            [.. Cookie(), .. Packet(0x00, [])],
            valid[..^2],
        ];

        Assert.All(broken, bytes => Assert.Equal("error.dna_invalid", Refused(bytes).ErrorKey));
    }

    [Fact]
    public void Malformed_or_dtd_features_xml_is_refused_as_invalid()
    {
        var malformed = Build("ATGC", false, "<Features><Feature");
        var dtd = Build("ATGC", false, "<!DOCTYPE Features [<!ENTITY x \"boom\">]><Features/>");

        Assert.Equal("error.dna_invalid", Refused(malformed).ErrorKey);
        Assert.Equal("error.dna_invalid", Refused(dtd).ErrorKey);
    }

    [Fact]
    public void Oversize_packet_lengths_and_feature_caps_are_refused_as_too_large()
    {
        // Huge declared lengths without allocating huge buffers.
        var hugeSeq = (byte[])[.. Cookie(), .. RawHeader(0x00, (uint)SnapGeneDna.MaxSequenceLength + 2)];
        var hugeFeatures = (byte[])[.. Cookie(), .. RawHeader(0x0A, (uint)SnapGeneDna.MaxFeaturesBytes + 1)];
        var hugeSkip = (byte[])[.. Cookie(), .. RawHeader(0x05, (uint)SnapGeneDna.MaxFileBytes)];

        Assert.Equal("error.document_too_large", Refused(hugeSeq).ErrorKey);
        Assert.Equal("error.document_too_large", Refused(hugeFeatures).ErrorKey);
        Assert.Equal("error.document_too_large", Refused(hugeSkip).ErrorKey);

        // Tighter test caps on features, segments and qualifier text.
        var twoFeatures = Build(SampleSequence, false, SampleFeaturesXml);
        Assert.Equal("error.document_too_large", Refused(twoFeatures, maxFeatures: 1).ErrorKey);
        Assert.Equal("error.document_too_large", Refused(twoFeatures, maxSegmentsPerFeature: 1).ErrorKey);
        Assert.Equal("error.document_too_large", Refused(twoFeatures, maxQualifierTextLength: 10).ErrorKey);
    }

    [Fact]
    public async Task Failed_conversion_leaves_an_existing_output_file_intact()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "broken.dna");
        var existingGb = Path.Combine(folder, "broken.gb");
        await File.WriteAllBytesAsync(input, Encoding.UTF8.GetBytes("not snapgene"), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(existingGb, "keep-me", TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "gb", Output = { Conflict = ConflictPolicy.Overwrite } });

        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("error.dna_invalid", Assert.Single(job.Files).ErrorKey);
        Assert.Equal("keep-me", await File.ReadAllTextAsync(existingGb, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancelled_write_preserves_existing_output_and_leaves_no_temp_file(bool genBank)
    {
        var folder = fx.NewFolder();
        var output = Path.Combine(folder, genBank ? "out.gb" : "out.fasta");
        File.WriteAllText(output, "precious");
        var record = SnapGeneDna.Read(Build(SampleSequence, false, SampleFeaturesXml), TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        if (genBank)
            Assert.Throws<OperationCanceledException>(() => SnapGeneDna.WriteGenBank(record, "out", output, cts.Token));
        else
            Assert.Throws<OperationCanceledException>(() => SnapGeneDna.WriteFasta(record, "out", output, cts.Token));

        Assert.Equal("precious", File.ReadAllText(output));
        Assert.Equal([output], Directory.GetFiles(folder));
    }

    // ───────────────────────── Routing ─────────────────────────

    [Fact]
    public void SnapGene_dna_reaches_fasta_and_genbank_directly_and_does_not_chain()
    {
        var planner = fx.Catalog.CreatePlanner();

        Assert.Equal("data", Assert.Single(planner.Plan("dna", "fasta")!.Steps).Converter.Id);
        Assert.Equal("data", Assert.Single(planner.Plan("dna", "gb")!.Steps).Converter.Id);
        Assert.Null(planner.Plan("fasta", "dna"));
        Assert.Null(planner.Plan("gb", "fasta"));
        // DirectOnly edges prevent chaining dna -> fasta -> nex / phy.
        Assert.Null(planner.Plan("dna", "nex"));
        Assert.Null(planner.Plan("dna", "phy"));
        Assert.Null(planner.Plan("dna", "json"));
    }
}
