// STEP to GLB through the optional Mayo command line program. The built-in model converter handles the other targets.

using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Models3D;

/// <summary>Meshes a single STEP file with Mayo.</summary>
public sealed class MayoConverter : IConverter
{
    private const string Program = "mayo-conv.exe";
    private const string InputName = "input.step";
    private const int HeaderProbeSize = 2048;
    private const int ScanBlockSize = 64 * 1024;
    private const long OutputLimit = 512L * 1024 * 1024;
    private const long MemoryLimit = 4L * 1024 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);
    private static readonly Version MinimumVersion = new(0, 10);

    /// <inheritdoc/>
    public string Id => "mayo";

    /// <inheritdoc/>
    public string DisplayName => "Mayo";

    /// <summary>Meshing a large assembly takes substantial memory, so run one at a time.</summary>
    public int MaxParallelism => 1;

    /// <inheritdoc/>
    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("step", "glb")];

    /// <inheritdoc/>
    public EngineStatus GetStatus()
    {
        var own = EngineEnvironment.OwnProgram(Id, Program);
        if (own is not null)
            return EngineStatus.Available(own);
        var bundled = EngineEnvironment.BundledProgram(Id, Program);
        return bundled is not null
            ? EngineStatus.Available(bundled, EngineVersions.Component(Id))
            : EngineStatus.Unavailable(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()
                ? "engine.reason.not_installed" : "engine.reason.unsupported_platform");
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var work = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(step.WorkDirectory), "mayo-" + Guid.NewGuid().ToString("N"))).FullName;
        await CopyStepAsync(step.InputPath, Path.Combine(work, InputName), cancellationToken);

        var own = EngineEnvironment.OwnProgram(Id, Program);
        if (own is not null && CopyVersions.Installed(Id, Path.GetDirectoryName(own)!) is { } version && version < MinimumVersion)
            throw new ConversionRefusedException("error.mayo_version");
        var executable = own ?? EngineEnvironment.BundledProgram(Id, Program)
            ?? throw new InvalidOperationException("Mayo is not installed.");

        var temp = Path.Combine(work, "output.glb");
        await File.WriteAllTextAsync(Path.Combine(work, "settings.ini"), Settings(step.Preset.Model.MeshQuality), cancellationToken);
        var result = await ProcessRunner.RunWithOutputAsync(executable, Arguments(work),
            (output, ct) => output.CopyToAsync(Stream.Null, ct).GetAwaiter().GetResult(),
            Timeout, cancellationToken, workingDirectory: work, memoryLimit: MemoryLimit);
        if (result.StoppedForMemory)
            throw new ConversionRefusedException("error.mayo_memory_limit");
        if (result.ExitCode != 0 || !File.Exists(temp))
        {
            var detail = LastLogLine(Path.Combine(work, "log.txt"));
            if (detail.Length == 0)
                detail = LastDiagnosticLine(result.StandardError.Split('\r', '\n'));
            throw new InvalidOperationException($"Mayo failed (exit {result.ExitCode}). {detail}");
        }
        if (new FileInfo(temp).Length > OutputLimit)
            throw new ConversionRefusedException("error.mayo_output_limit");

        // Mayo succeeds even when there is no mesh. Check both final and intermediate GLBs.
        if (!HasBinaryChunk(temp))
            throw new ConversionRefusedException("error.step_no_mesh");
        if (step.WritesOutput)
            ModelConverter.Read(temp, "glb", null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (step.Output.Allocate("glb") is not { } output)
            return [];
        // Moving across volumes can copy bytes. Stage beside the destination so a failed copy never leaves a partial GLB.
        var staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".filee-mayo-{Guid.NewGuid():N}");
        try
        {
            File.Move(temp, staging);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staging, output, overwrite: true);
        }
        finally
        {
            ArchiveFiles.TryDeleteFile(staging);
        }
        progress?.Report(1);
        return [output];
    }

    /// <summary>Pass explicit settings so conversion does not use the user's Mayo preferences.</summary>
    internal static string Settings(MeshQuality quality)
    {
        var meshing = quality switch
        {
            MeshQuality.Coarse => "Coarse",
            MeshQuality.Fine => "Precise",
            _ => "Normal",
        };
        return $"[meshing]\nmeshingQuality={meshing}\n[export]\nGLTF\\inputCoordinateSystem=posYfwd_posZup\nGLTF\\mergeFaces=true\n";
    }

    /// <summary>Use local job files for the input, settings, log and output.</summary>
    internal static string[] Arguments(string work) =>
        ["--no-progress", "--log-file", Path.Combine(work, "log.txt"), "-u", Path.Combine(work, "settings.ini"),
            "-e", Path.Combine(work, "output.glb"), Path.Combine(work, InputName)];

    private static async Task CopyStepAsync(string input, string copy, CancellationToken cancellationToken)
    {
        var overlap = "PRODUCT_DEFINITION_WITH_ASSOCIATED_DOCUMENTS"u8.Length - 1;
        var buffer = new byte[ScanBlockSize + overlap];
        await using var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read, ScanBlockSize, useAsync: true);
        var read = await source.ReadAtLeastAsync(buffer.AsMemory(0, ScanBlockSize), HeaderProbeSize, throwOnEndOfStream: false, cancellationToken);
        // Mayo chooses the reader from the first bytes. Match its STEP probe using only C-locale whitespace.
        var header = Encoding.Latin1.GetString(buffer, 0, Math.Min(read, HeaderProbeSize));
        if (!Regex.IsMatch(header, @"^[ \t\n\v\f\r]*ISO-10303-21[ \t\n\v\f\r]*;[ \t\n\v\f\r]*HEADER"))
            throw new ConversionRefusedException("error.step_invalid_header");

        await using var destination = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None, ScanBlockSize, useAsync: true);
        var carry = 0;
        while (read != 0)
        {
            await destination.WriteAsync(buffer.AsMemory(carry, read), cancellationToken);
            var bytes = buffer.AsSpan(0, carry + read);
            // Mayo follows external STEP references, including absolute and network paths.
            if (bytes.IndexOf("PRODUCT_DEFINITION_WITH_ASSOCIATED_DOCUMENTS"u8) >= 0
                || bytes.IndexOf("PDWAD"u8) >= 0
                || bytes.IndexOf("APPLIED_DOCUMENT_REFERENCE"u8) >= 0
                || bytes.IndexOf("APDCRF"u8) >= 0)
                throw new ConversionRefusedException("error.step_external_references");
            // Keep enough bytes to detect a name split across two or more reads.
            carry = Math.Min(overlap, bytes.Length);
            bytes[^carry..].CopyTo(buffer);
            read = await source.ReadAsync(buffer.AsMemory(carry, ScanBlockSize), cancellationToken);
        }
    }

    private static bool HasBinaryChunk(string path)
    {
        using var glb = new BinaryReader(File.OpenRead(path));
        if (glb.BaseStream.Length < 20)
            return false;
        glb.BaseStream.Position = 12;
        glb.BaseStream.Position = 20L + glb.ReadUInt32();
        return glb.BaseStream.Length - glb.BaseStream.Position >= 8 && glb.ReadUInt32() != 0;
    }

    /// <summary>Include Mayo's last non-empty diagnostic, with a bound on how much of it reaches the conversion error.</summary>
    internal static string LastLogLine(string path) =>
        File.Exists(path) ? LastDiagnosticLine(File.ReadLines(path)) : "";

    private static string LastDiagnosticLine(IEnumerable<string> lines)
    {
        var last = lines.Select(line => line.TrimEnd('\0').Trim()).LastOrDefault(line => line.Length > 0) ?? "";
        return last[..Math.Min(last.Length, 512)];
    }
}
