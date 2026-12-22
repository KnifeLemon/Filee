// Word backup copies (.wbk, #1840): the backup Word writes when "Always create backup copy" is on. Inside is either an
// ordinary DOCX (a ZIP containing word/document.xml) or, when the original was a .doc, an OLE compound file holding a
// Word 97–2003 document. Filee checks the first bytes (IEnvelopeOpener) and passes the unchanged copy on under the
// format inside, so every existing DOCX and DOC route applies.

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Office;

/// <summary>Word backup copies (.wbk) → the DOCX or DOC inside them.</summary>
public sealed class WordBackupConverter : IConverter, IEnvelopeOpener
{
    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    public string Id => "word-backup";
    public string DisplayName => "Word backups (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("wbk", "docx"),
        new("wbk", "doc"),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available("WBK → DOCX, DOC", EngineVersions.BuiltIn);

    public bool Opens(string format) => format == "wbk";

    public string InnerFormat(string path, string format) =>
        DetectKind(path) ?? throw new ConversionRefusedException("error.wbk_not_word");

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (DetectKind(step.InputPath) != step.To)
            throw new ConversionRefusedException("error.wbk_not_word");
        progress?.Report(0.1);

        var output = step.Output.Allocate(step.To);
        if (output is null)
            return [];

        var temp = $"{output}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var source = new FileStream(step.InputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
            await using (var destination = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                await source.CopyToAsync(destination, cancellationToken);
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }

        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// The Word format stored in <paramref name="path"/>: <c>"docx"</c> for an OOXML ZIP with
    /// <c>word/document.xml</c>, <c>"doc"</c> for an OLE compound file, or null for anything else.
    /// </summary>
    internal static string? DetectKind(string path)
    {
        Span<byte> head = stackalloc byte[8];
        int read;
        using (var stream = File.OpenRead(path))
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        if (read >= OleSignature.Length && head.SequenceEqual(OleSignature))
            return "doc";
        if (read >= 4 && head[..4].SequenceEqual("PK\x03\x04"u8))
            return HasWordDocument(path) ? "docx" : null;
        return null;
    }

    private static bool HasWordDocument(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.GetEntry("word/document.xml") is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
