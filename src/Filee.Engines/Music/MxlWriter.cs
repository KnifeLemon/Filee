// Compressed MusicXML (.mxl) package writer and atomic byte-file writer.
//
// Writes a standard ZIP package with META-INF/container.xml selecting a single uncompressed MusicXML rootfile.
// Output is written beside the target and moved into place, so a failed or cancelled write leaves an existing
// file untouched.

using System.IO.Compression;
using System.Text;

namespace Filee.Engines.Music;

internal static class MxlWriter
{
    public const string RootfilePath = "score.xml";

    private const string ContainerXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<container>\n" +
        "  <rootfiles>\n" +
        "    <rootfile full-path=\"score.xml\" media-type=\"application/vnd.recordare.musicxml+xml\"/>\n" +
        "  </rootfiles>\n" +
        "</container>\n";

    /// <summary>Writes a serialized MusicXML score into a new MXL package atomically.</summary>
    public static void WriteAtomically(Score score, string outputPath, CancellationToken ct = default) =>
        WritePackageAtomically(outputPath, entry => MusicXmlWriter.Write(score, entry, ct), ct);

    /// <summary>Writes existing MusicXML bytes into a new MXL package atomically.</summary>
    public static void WriteAtomically(byte[] musicXml, string outputPath, CancellationToken ct = default) =>
        WritePackageAtomically(outputPath, entry => entry.Write(musicXml), ct);

    /// <summary>Writes bytes to a temporary file beside the target and moves it into place.</summary>
    public static void WriteBytesAtomically(byte[] bytes, string outputPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ct.ThrowIfCancellationRequested();
                stream.Write(bytes);
                stream.Flush();
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (IOException)
            {
                // Best-effort cleanup of the scratch file.
            }
            throw;
        }
    }

    private static void WritePackageAtomically(string outputPath, Action<Stream> writeRootfile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false))
            {
                ct.ThrowIfCancellationRequested();
                var container = archive.CreateEntry("META-INF/container.xml", CompressionLevel.Optimal);
                using (var stream = container.Open())
                    stream.Write(Encoding.UTF8.GetBytes(ContainerXml));

                ct.ThrowIfCancellationRequested();
                var root = archive.CreateEntry(RootfilePath, CompressionLevel.Optimal);
                using (var stream = root.Open())
                    writeRootfile(stream);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (IOException)
            {
                // Best-effort cleanup of the scratch file.
            }
            throw;
        }
    }
}
