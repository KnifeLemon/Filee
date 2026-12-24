// The merged picture at the top of a layered picture package (Krita's .kra, OpenRaster's .ora): mergedimage.png, the
// whole picture as the editor shows it, written for other programs. Filee reads only that picture, in memory; the
// entry's name is never used as a path.

using System.IO.Compression;

namespace Filee.Engines.Magick;

internal static class MergedPicture
{
    /// <summary>The merged picture of a large canvas is a big PNG; much more than this is not one.</summary>
    private const long MaxImageBytes = 256L * 1024 * 1024;

    private const string Merged = "mergedimage.png";

    /// <summary>The PNG bytes of the merged picture in <paramref name="path"/>.</summary>
    /// <param name="name">The editor's name for the file, as the error messages call it ("Krita", "OpenRaster").</param>
    /// <param name="hint">What to tell the user to do when the merged picture is missing.</param>
    /// <exception cref="InvalidDataException">The file has no merged picture, or it is empty or too large.</exception>
    public static byte[] Read(string path, string name, string hint)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry(Merged)
                    ?? throw new InvalidDataException($"This {name} file has no merged picture ({Merged}). {hint}");
        if (entry.Length <= 0 || entry.Length > MaxImageBytes)
            throw new InvalidDataException($"The {name} file's merged picture is empty or too large.");
        var data = new byte[entry.Length];
        using (var stream = entry.Open())
            stream.ReadExactly(data);
        return data;
    }
}
