// "Remove location" and "Remove everything" of the Metadata tool in Filee's own code, for the pictures it knows from end
// to end: JPEG, PNG and animated PNG, WebP, GIF, HEIC and AVIF. The picture itself is never decoded: its bytes are the
// same in the copy, which is read again and checked before it takes its name. Written from the formats' public
// specifications (each planner names its own).
//
// The file is told by its first bytes, not its name. One Filee can't read to its end is refused, never half cleaned, and
// a place it finds is out of the copy or there is no copy. What can still say a place, and is left as it is:
// - a camera's maker notes, a C2PA manifest and other data only its maker can read (Remove everything takes them);
// - free text, as a title or a comment that names a town (Remove everything takes it);
// - the video of a Motion Photo, a second picture that can't be read and other data after the picture: both actions
//   leave them, as they can be the file's content;
// - bytes in an EXIF block that no directory points at, and the EXIF or XMP inside a thumbnail or inside a picture kept
//   as text in XMP (Remove everything takes them).
// The Metadata window says so for the kinds that can be told (MetadataLook).

using Filee.Core.Presets;

namespace Filee.Engines.Metadata;

/// <summary>What the Metadata window says of a file before anything is taken out, and what a copy still holds.</summary>
/// <param name="HasPlace">It says where it was made, in a field Remove location takes.</param>
/// <param name="HoldsMore">
/// It holds a video or another picture, with metadata of its own: Remove everything would leave that.
/// </param>
/// <param name="HoldsUnseen">It holds data that can say a place and that Filee can't look into.</param>
public sealed record MetadataLook(bool HasPlace, bool HoldsMore, bool HoldsUnseen);

public static class MetadataCleaner
{
    /// <summary>The formats whose location and metadata Filee takes out itself.</summary>
    public static IReadOnlyList<string> Formats { get; } = ["jpg", "png", "apng", "webp", "gif", "heic", "avif"];

    public static bool Handles(string? formatId) => formatId is not null && Formats.Contains(formatId);

    /// <summary>
    /// What the file at <paramref name="path"/> holds. Of one whose metadata can't be read, but can be taken out whole,
    /// only that there is some. Throws <see cref="IOException"/> when neither can be done.
    /// </summary>
    public static Task<MetadataLook> LookAsync(string path, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var file = File.OpenRead(path);
        try
        {
            var plan = Planned(file, RemovalMode.Location, cancellationToken);
            return new MetadataLook(plan.FoundPlace, plan.HoldsMore, plan.HoldsUnseen);
        }
        catch (MetadataRefusedException)
        {
            return new MetadataLook(false, Planned(file, RemovalMode.Everything, cancellationToken).HoldsMore, true);
        }
    }, cancellationToken);

    /// <summary>
    /// Writes a copy of <paramref name="source"/> to <paramref name="target"/>, in place of any file there, without its
    /// location or, with <paramref name="everything"/>, without its metadata but the orientation, the colour profile and
    /// how a PNG's colours are read. Throws <see cref="MetadataRefusedException"/> when that can't be done whole; then
    /// no copy is left behind.
    /// </summary>
    /// <returns>What the copy still holds.</returns>
    public static Task<MetadataLook> CleanAsync(string source, string target, bool everything, CancellationToken cancellationToken = default,
        IProgress<double>? progress = null) =>
        Task.Run(() => InWorkFolder(source, target, (from, copy, _) => Clean(from, copy, everything, progress, cancellationToken)), cancellationToken);

    /// <summary>
    /// Lets <paramref name="write"/> make the copy of <paramref name="source"/> (its path, the copy's, the folder for
    /// whatever else it needs) and puts it at <paramref name="target"/>, or leaves nothing when it throws.
    /// </summary>
    internal static T InWorkFolder<T>(string source, string target, Func<string, string, string, T> write)
    {
        (source, target) = (Path.GetFullPath(source), Path.GetFullPath(target));
        // Beside the target, on its disk: the finished copy is only moved. The watchers pass over such a folder.
        var work = Path.Combine(Path.GetDirectoryName(target)!, FolderCopy.WorkName("metadata"));
        // Private from the start: the copy in it gets the original's mode only when it is done.
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(work);
        else
            Directory.CreateDirectory(work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var copy = Path.Combine(work, "copy" + Path.GetExtension(target));
            var result = write(source, copy, work);
            // Private stays private: a copy made here gets the folder's defaults.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(copy, File.GetUnixFileMode(source));
            File.Move(copy, target, overwrite: true);
            return result;
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Writes the cleaned copy to <paramref name="copy"/> and checks it.</summary>
    internal static MetadataLook Clean(string source, string copy, bool everything, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var mode = everything ? RemovalMode.Everything : RemovalMode.Location;
        using var file = File.OpenRead(source);
        var plan = Planned(file, mode, cancellationToken);
        using (var output = File.Create(copy))
            plan.WriteTo(output, progress is null ? null : new Writing(progress));
        return Checked(plan, copy, mode, cancellationToken);
    }

    /// <summary>
    /// Reads the copy again: it must hold nothing more to take out, no place, the same picture and the same orientation.
    /// </summary>
    private static MetadataLook Checked(CleanPlan written, string copy, RemovalMode mode, CancellationToken cancellationToken)
    {
        using var file = File.OpenRead(copy);
        var again = Planned(file, mode, cancellationToken);
        if (!again.ChangesNothing())
            throw new MetadataRefusedException("Some of the metadata doesn't come out of the file.");
        if (!written.SamePictureAs(again))
            throw new MetadataRefusedException("The picture wouldn't be the same.");
        if (written.Orientation is not null && written.Orientation != again.Orientation || written.XmpOrientation != again.XmpOrientation)
            throw new MetadataRefusedException("The orientation wouldn't be the same.");
        var left = mode == RemovalMode.Location ? again : Planned(file, RemovalMode.Location, cancellationToken);
        if (left.FoundPlace)
            throw new MetadataRefusedException("The place doesn't come out of the file.");
        return new MetadataLook(false, left.HoldsMore, left.HoldsUnseen);
    }

    /// <summary>The copy of <paramref name="file"/> to write, or a refusal.</summary>
    internal static CleanPlan Planned(Stream file, RemovalMode mode, CancellationToken cancellationToken)
    {
        var plan = new CleanPlan(ByteWindow.Whole(file), mode, cancellationToken);
        var start = new byte[(int)Math.Min(256, file.Length)];
        plan.Fill(0, start);
        if (JpegClean.Is(start))
            JpegClean.Plan(plan);
        else if (PngClean.Is(start))
            PngClean.Plan(plan);
        else if (WebpClean.Is(start))
            WebpClean.Plan(plan);
        else if (GifClean.Is(start))
            GifClean.Plan(plan);
        else if (HeifClean.Is(start))
            HeifClean.Plan(plan);
        else
            throw new MetadataRefusedException("The file isn't a kind of picture Filee can clean.");
        plan.Finish();
        return plan;
    }

    /// <summary>The writing's share of the work; the rest is the check.</summary>
    private sealed class Writing(IProgress<double> whole) : IProgress<double>
    {
        public void Report(double value) => whole.Report(value * 0.7);
    }
}
