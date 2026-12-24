// Krita's own file (.kra, issue #903) is a ZIP of the layers, the document's XML and, at its top, mergedimage.png: the
// whole picture as Krita shows it, written for other programs (the OpenRaster convention). Filee reads only that picture,
// in memory; the entry's name is never used as a path.

namespace Filee.Engines.Magick;

internal static class Krita
{
    /// <summary>The PNG bytes of the picture as Krita shows it.</summary>
    /// <exception cref="InvalidDataException">The file has no merged picture, or it is empty or too large.</exception>
    public static byte[] ReadMerged(string path) =>
        MergedPicture.Read(path, "Krita", "Open it in Krita and save it again, or export it as PNG.");
}
