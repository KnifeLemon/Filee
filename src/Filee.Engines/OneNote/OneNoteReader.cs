// Entry point that reads a Microsoft OneNote .one section into Filee's document model.

using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.OneNote;

/// <summary>Reads a Microsoft OneNote .one section into Filee's document model.</summary>
internal static class OneNoteDocumentReader
{
    public static HDocument Read(string path, string mediaFolder)
    {
        var store = OneNoteStore.Open(File.ReadAllBytes(path), path);
        var section = new OneNoteSectionReader(store, path).Read();
        return OneNoteDocumentBuilder.Build(section, mediaFolder);
    }
}
