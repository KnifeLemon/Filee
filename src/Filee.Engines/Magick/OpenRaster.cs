// OpenRaster layered art (.ora, #2057), written by Krita, MyPaint and GIMP: a ZIP of the layers, the stack's XML and,
// at its top, mergedimage.png: the whole picture as its editor shows it, for other programs. Filee reads only that
// picture, in memory; the entry's name is never used as a path.

namespace Filee.Engines.Magick;

internal static class OpenRaster
{
    /// <summary>The PNG bytes of the picture as its editor shows it.</summary>
    /// <exception cref="InvalidDataException">The file has no merged picture, or it is empty or too large.</exception>
    public static byte[] ReadMerged(string path) =>
        MergedPicture.Read(path, "OpenRaster",
            "Open it in Krita, MyPaint or GIMP and save it again, or export it as PNG.");
}
