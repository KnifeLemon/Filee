// MDL MOL V2000 reader and 2D depiction tests (#954): benzene, ethanol, amine, charged ions, isotopes,
// wedge/hash/either stereo, triple & aromatic bonds, refusals (V3000, garbage, out-of-range indices, caps),
// pixel verification and preserving existing outputs on failed conversions.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Vector.Chemistry;
using SkiaSharp;

namespace Filee.Engines.Tests;

public class MolTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>KingDraw-style benzene ring exported as MDL MOL V2000 (regular hexagon, radius 1.4 Å).</summary>
    private static string MakeBenzeneV2000() =>
        """
        Benzene
          KingDraw  01012612002D

          6  6  0  0  0  0  0  0  0  0999 V2000
            1.4000    0.0000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            0.7000    1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
           -0.7000    1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
           -1.4000    0.0000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
           -0.7000   -1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            0.7000   -1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
          1  2  2  0  0  0  0
          2  3  1  0  0  0  0
          3  4  2  0  0  0  0
          4  5  1  0  0  0  0
          5  6  2  0  0  0  0
          6  1  1  0  0  0  0
        M  END
        """;

    /// <summary>Ethanol (CH3-CH2-OH): two skeleton carbons and one terminal oxygen (implicit H → "OH").</summary>
    private static string MakeEthanolV2000() =>
        """
        Ethanol
          FileeTest 01012612002D

          3  2  0  0  0  0  0  0  0  0999 V2000
           -1.2990   -0.2500    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            0.0000    0.5000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            1.2990   -0.2500    0.0000 O   0  0  0  0  0  0  0  0  0  0  0  0
          1  2  1  0  0  0  0
          2  3  1  0  0  0  0
        M  END
        """;

    /// <summary>Methylammonium (CH3-NH3+) with M  CHG overriding atom-block charges, plus 13C via M  ISO.</summary>
    private static string MakeChargedIsotopeV2000() =>
        """
        Methylammonium
          FileeTest 01012612002D

          2  1  0  0  0  0  0  0  0  0999 V2000
            0.0000    0.0000    0.0000 C   0  5  0  0  0  0  0  0  0  0  0  0
            1.5000    0.0000    0.0000 N   0  0  0  0  0  0  0  0  0  0  0  0
          1  2  1  0  0  0  0
        M  CHG  1   2   1
        M  ISO  1   1  13
        M  END
        """;

    /// <summary>Methylamine (CH3-NH2) and an isolated divalent sulfide ion (S2-) to verify NH2 and 2- labels.</summary>
    private static string MakeAmineAndDianionV2000() =>
        """
        AmineAndSulfide
          FileeTest 01012612002D

          3  1  0  0  0  0  0  0  0  0999 V2000
            0.0000    0.0000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            1.5000    0.0000    0.0000 N   0  0  0  0  0  0  0  0  0  0  0  0
            3.5000    0.0000    0.0000 S   0  6  0  0  0  0  0  0  0  0  0  0
          1  2  1  0  0  0  0
        M  END
        """;

    /// <summary>Chiral centre with wedge (stereo 1), hash (stereo 6), either (stereo 4) and a triple bond (type 3).</summary>
    private static string MakeStereoAndTripleV2000() =>
        """
        StereoTriple
          FileeTest 01012612002D

          6  5  0  0  0  0  0  0  0  0999 V2000
            0.0000    0.0000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            0.0000    1.5000    0.0000 F   0  0  0  0  0  0  0  0  0  0  0  0
           -1.2990   -0.7500    0.0000 Cl  0  0  0  0  0  0  0  0  0  0  0  0
            1.2990   -0.7500    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            2.5980   -1.5000    0.0000 N   0  0  0  0  0  0  0  0  0  0  0  0
           -1.2990    0.7500    0.0000 Br  0  0  0  0  0  0  0  0  0  0  0  0
          1  2  1  1  0  0  0
          1  3  1  6  0  0  0
          1  4  1  0  0  0  0
          4  5  3  0  0  0  0
          1  6  1  4  0  0  0
        M  END
        """;

    /// <summary>Aromatic benzene using bond type 4 (solid outer + dashed inner ring lines).</summary>
    private static string MakeAromaticBenzeneV2000() =>
        """
        AromaticBenzene
          FileeTest 01012612002D

          6  6  0  0  0  0  0  0  0  0999 V2000
            1.4000    0.0000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            0.7000    1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
           -0.7000    1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
           -1.4000    0.0000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
           -0.7000   -1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
            0.7000   -1.2124    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
          1  2  4  0  0  0  0
          2  3  4  0  0  0  0
          3  4  4  0  0  0  0
          4  5  4  0  0  0  0
          5  6  4  0  0  0  0
          6  1  4  0  0  0  0
        M  END
        """;

    private static string MakeV3000() =>
        """
        BenzeneV3000
          FileeTest 01012612002D

          0  0  0     0  0            999 V3000
        M  V30 BEGIN CTAB
        M  V30 COUNTS 1 0 0 0 0
        M  V30 BEGIN ATOM
        M  V30 1 C 0 0 0 0
        M  V30 END ATOM
        M  V30 END CTAB
        M  END
        """;

    [Fact]
    public void Parses_benzene_v2000_atoms_and_bonds()
    {
        var mol = MolFile.Parse(MakeBenzeneV2000(), Ct);
        Assert.Equal("Benzene", mol.Title);
        Assert.Equal(6, mol.Atoms.Count);
        Assert.Equal(6, mol.Bonds.Count);
        Assert.All(mol.Atoms, a => Assert.Equal("C", a.Symbol));
        Assert.Equal(3, mol.Bonds.Count(b => b.Type == MolBondType.Double));
        Assert.Equal(3, mol.Bonds.Count(b => b.Type == MolBondType.Single));
    }

    [Fact]
    public void Parses_ethanol_and_computes_oh_label()
    {
        var mol = MolFile.Parse(MakeEthanolV2000(), Ct);
        var layout = MolDepiction.BuildLayout(mol, Ct);

        // Carbon skeleton atoms stay unlabelled; oxygen gets "O" + "H".
        Assert.Null(layout.Labels[0]);
        Assert.Null(layout.Labels[1]);
        Assert.NotNull(layout.Labels[2]);
        Assert.Equal("OH", string.Concat(layout.Labels[2]!.Pieces.Select(p => p.Text)));
    }

    [Fact]
    public void Parses_m_chg_and_m_iso_overriding_atom_block()
    {
        var mol = MolFile.Parse(MakeChargedIsotopeV2000(), Ct);
        // Atom 1 had charge code 5 (-1) in the atom block, which M  CHG must reset to 0.
        Assert.Equal(0, mol.Atoms[0].Charge);
        Assert.Equal(13, mol.Atoms[0].Isotope);
        Assert.Equal(1, mol.Atoms[1].Charge);

        var layout = MolDepiction.BuildLayout(mol, Ct);
        Assert.NotNull(layout.Labels[0]);
        Assert.Equal("13CH3", string.Concat(layout.Labels[0]!.Pieces.Select(p => p.Text)));
        Assert.True(layout.Labels[0]!.Pieces[0].X < layout.Labels[0]!.Pieces[1].X);
        Assert.NotNull(layout.Labels[1]);
        Assert.Equal("NH3+", string.Concat(layout.Labels[1]!.Pieces.Select(p => p.Text)));
    }

    [Fact]
    public void Computes_nh2_and_divalent_negative_charge_from_atom_block()
    {
        var mol = MolFile.Parse(MakeAmineAndDianionV2000(), Ct);
        Assert.Equal(-2, mol.Atoms[2].Charge);

        var layout = MolDepiction.BuildLayout(mol, Ct);
        Assert.Null(layout.Labels[0]);
        Assert.NotNull(layout.Labels[1]);
        Assert.Equal("NH2", string.Concat(layout.Labels[1]!.Pieces.Select(p => p.Text)));
        Assert.NotNull(layout.Labels[2]);
        var sulfide = string.Concat(layout.Labels[2]!.Pieces.Select(p => p.Text)).Replace('\u2212', '-');
        Assert.Equal("S2-", sulfide);
    }

    [Fact]
    public void Parses_single_record_sdf_stopping_at_m_end()
    {
        var sdf = MakeEthanolV2000() + "\n> <FORMULA>\nC2H6O\n\n$$$$\n";
        var mol = MolFile.Parse(sdf, Ct);
        Assert.Equal(3, mol.Atoms.Count);
        Assert.Equal(2, mol.Bonds.Count);
    }

    [Fact]
    public void Refuses_v3000_with_variant_unsupported_key()
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => MolFile.Parse(MakeV3000(), Ct));
        Assert.Equal("error.mol_v3000_unsupported", ex.ErrorKey);
    }

    [Theory]
    [InlineData("hello world\nthis is not a mol file\njust plain text\nwith four lines\n")]
    [InlineData("short")]
    [InlineData("")]
    public void Refuses_garbage_text_as_not_mol(string text)
    {
        var ex = Assert.Throws<ConversionRefusedException>(() => MolFile.Parse(text, Ct));
        Assert.Equal("error.mol_not_mol", ex.ErrorKey);
    }

    [Fact]
    public void Refuses_out_of_range_bond_index()
    {
        var bad = """
            BadBond
              FileeTest 01012612002D

              2  1  0  0  0  0  0  0  0  0999 V2000
                0.0000    0.0000    0.0000 C   0  0  0  0  0  0  0  0  0  0  0  0
                1.5000    0.0000    0.0000 O   0  0  0  0  0  0  0  0  0  0  0  0
              1  9  1  0  0  0  0
            M  END
            """;
        var ex = Assert.Throws<ConversionRefusedException>(() => MolFile.Parse(bad, Ct));
        Assert.Equal("error.mol_not_mol", ex.ErrorKey);
    }

    [Fact]
    public void Refuses_too_many_atoms_and_oversized_lines()
    {
        var tooManyAtoms = """
            Huge
              FileeTest 01012612002D

            10001 0  0  0  0  0  0  0  0  0999 V2000
            M  END
            """;
        var exAtoms = Assert.Throws<ConversionRefusedException>(() => MolFile.Parse(tooManyAtoms, Ct));
        Assert.Equal("error.mol_too_large", exAtoms.ErrorKey);

        var longLine = new string('A', MolFile.MaxLineLength + 10) + "\n\n\n  1  0  0  0  0  0  0  0  0  0999 V2000\n";
        var exLine = Assert.Throws<ConversionRefusedException>(() => MolFile.Parse(longLine, Ct));
        Assert.Equal("error.mol_too_large", exLine.ErrorKey);
    }

    [Fact]
    public void Refuses_empty_v2000_structure()
    {
        var empty = """
            Empty
              FileeTest 01012612002D

              0  0  0  0  0  0  0  0  0  0999 V2000
            M  END
            """;
        var ex = Assert.Throws<ConversionRefusedException>(() => MolFile.Parse(empty, Ct));
        Assert.Equal("error.mol_empty", ex.ErrorKey);
    }

    [Fact]
    public async Task Benzene_converts_to_valid_png_with_dark_bonds_and_light_ring_centre()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "benzene.mol");
        await File.WriteAllTextAsync(input, MakeBenzeneV2000(), Ct);

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "png" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.EndsWith(".png", output, StringComparison.OrdinalIgnoreCase);

        var bytes = await File.ReadAllBytesAsync(output, Ct);
        // PNG magic bytes.
        Assert.True(bytes.Length > 200);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, bytes[..8]);

        using var bitmap = SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.InRange(bitmap.Width, MolDepiction.MinSidePx, MolDepiction.MaxSidePx);
        Assert.InRange(bitmap.Height, MolDepiction.MinSidePx, MolDepiction.MaxSidePx);

        var mol = MolFile.Parse(MakeBenzeneV2000(), Ct);
        var layout = MolDepiction.BuildLayout(mol, Ct);

        // Ring centre should be white/light.
        var center = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        Assert.True(IsLight(center), $"Expected light pixel at ring centre, got {center}");

        // Every bond midpoint should have a dark pixel nearby (within 2 px for antialiasing/rounding).
        foreach (var bond in mol.Bonds)
        {
            var p1 = layout.Positions[bond.Atom1];
            var p2 = layout.Positions[bond.Atom2];
            var mx = (int)MathF.Round((p1.X + p2.X) * 0.5f);
            var my = (int)MathF.Round((p1.Y + p2.Y) * 0.5f);
            Assert.True(HasDarkPixelInBox(bitmap, mx, my, radius: 2),
                $"Expected dark bond pixel near midpoint ({mx}, {my}) for bond {bond.Atom1}-{bond.Atom2}");
        }
    }

    [Fact]
    public async Task Ethanol_png_draws_dark_pixels_in_oxygen_label_region()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "ethanol.mol");
        await File.WriteAllTextAsync(input, MakeEthanolV2000(), Ct);

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "png" });
        Assert.Equal(JobState.Completed, job.State);

        using var bitmap = SKBitmap.Decode(job.Outputs.Single());
        Assert.NotNull(bitmap);

        var mol = MolFile.Parse(MakeEthanolV2000(), Ct);
        var layout = MolDepiction.BuildLayout(mol, Ct);
        var oPos = layout.Positions[2];
        Assert.True(HasDarkPixelInBox(bitmap, (int)MathF.Round(oPos.X), (int)MathF.Round(oPos.Y), radius: 12),
            "Expected dark glyph pixels in the OH label region around the oxygen atom.");
    }

    [Theory]
    [InlineData("charged")]
    [InlineData("stereo_triple")]
    [InlineData("aromatic")]
    public async Task Special_bond_and_label_structures_render_cleanly_to_png(string kind)
    {
        var molText = kind switch
        {
            "charged" => MakeChargedIsotopeV2000(),
            "stereo_triple" => MakeStereoAndTripleV2000(),
            _ => MakeAromaticBenzeneV2000(),
        };
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, $"{kind}.mol");
        await File.WriteAllTextAsync(input, molText, Ct);

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "png" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));

        using var bitmap = SKBitmap.Decode(job.Outputs.Single());
        Assert.NotNull(bitmap);
        Assert.InRange(bitmap.Width, MolDepiction.MinSidePx, MolDepiction.MaxSidePx);
        Assert.InRange(bitmap.Height, MolDepiction.MinSidePx, MolDepiction.MaxSidePx);
        Assert.True(CountDarkPixels(bitmap) > 50, $"Expected visible ink in {kind} PNG.");
    }

    [Fact]
    public async Task Benzene_also_converts_to_svg_and_pdf()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "benzene.mol");
        await File.WriteAllTextAsync(input, MakeBenzeneV2000(), Ct);

        var svgJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "svg" });
        Assert.Equal(JobState.Completed, svgJob.State);
        var svgText = await File.ReadAllTextAsync(svgJob.Outputs.Single(), Ct);
        Assert.Contains("<svg", svgText, StringComparison.OrdinalIgnoreCase);

        var pdfJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "pdf" });
        Assert.Equal(JobState.Completed, pdfJob.State);
        var pdfBytes = await File.ReadAllBytesAsync(pdfJob.Outputs.Single(), Ct);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, Math.Min(8, pdfBytes.Length)));
    }

    [Fact]
    public async Task Existing_output_survives_a_failed_conversion()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "sample.mol");
        var existingOutput = Path.Combine(folder, "sample.png");
        var sentinel = "KEEP-EXISTING-PNG"u8.ToArray();
        await File.WriteAllBytesAsync(existingOutput, sentinel, Ct);
        await File.WriteAllTextAsync(input, MakeV3000(), Ct);

        var preset = new Preset
        {
            TargetFormat = "png",
            Output = { Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([input], preset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.mol_v3000_unsupported", job.Files.Single().ErrorKey);
        Assert.True(File.Exists(existingOutput));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(existingOutput, Ct));
    }

    private static bool IsLight(SKColor color) => color.Red > 240 && color.Green > 240 && color.Blue > 240;

    private static bool IsDark(SKColor color) => color.Red < 120 && color.Green < 120 && color.Blue < 120;

    private static bool HasDarkPixelInBox(SKBitmap bitmap, int cx, int cy, int radius)
    {
        var minX = Math.Max(0, cx - radius);
        var maxX = Math.Min(bitmap.Width - 1, cx + radius);
        var minY = Math.Max(0, cy - radius);
        var maxY = Math.Min(bitmap.Height - 1, cy + radius);
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                if (IsDark(bitmap.GetPixel(x, y)))
                    return true;
            }
        }
        return false;
    }

    private static int CountDarkPixels(SKBitmap bitmap)
    {
        var dark = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (IsDark(bitmap.GetPixel(x, y)))
                    dark++;
            }
        }
        return dark;
    }
}
