// Seals on OFD pages: a signature (Signs/Sign_n/Signature.xml) says where its stamp goes (StampAnnot: page, boundary
// and, for a seal split over the edges of several pages, the part of it this page shows), and carries the seal's
// picture in its signed value or in the seal file it names (GM/T 0031, OfdReader.SealPicture). A seal that is an OFD
// of its own is drawn from its objects, so it stays sharp; a picture is drawn over the stamp's boundary. The signature
// is not checked: what is drawn is the picture the file carries, not a verified seal.

using System.Xml.Linq;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

internal sealed partial class OfdDocument
{
    /// <summary>Signatures read per document; stamps per signature (one a page, for seals across the page edges).</summary>
    private const int MaxSignatures = 64, MaxStamps = 4096;

    /// <summary>Largest signed value or seal file read (one with its certificates is a few KB).</summary>
    private const long MaxSealBytes = 16L * 1024 * 1024;

    /// <summary>What a seal's own OFD may unpack to.</summary>
    private const long MaxSealPackageBytes = 32L * 1024 * 1024;

    /// <summary>A stamp on a page: the seal, its box (mm) and the part of the box shown (null: all).</summary>
    private sealed record Stamp(Seal Seal, SKRect Box, SKRect? Clip);

    /// <summary>A signature's seal, read when a page shows it.</summary>
    private sealed class Seal(params string[] parts)
    {
        /// <summary>The parts that may hold its picture, best first.</summary>
        public string[] Parts { get; } = parts;

        public bool Read { get; set; }

        /// <summary>The seal's own OFD; it is disposed with the document.</summary>
        public OfdDocument? Document { get; set; }

        public SKImage? Picture { get; set; }
    }

    private void ReadStamps(XElement docBody, Body body)
    {
        var listPart = OfdPackage.Resolve("", OfdReader.Child(docBody, "Signatures")?.Value);
        foreach (var signature in OfdReader.Children(Optional(listPart), "Signature").Take(MaxSignatures))
        {
            var part = OfdPackage.Resolve(OfdPackage.DirName(listPart!), OfdReader.Attr(signature, "BaseLoc"));
            if (Optional(part) is not { } root)
                continue;
            var folder = OfdPackage.DirName(part!);
            var info = OfdReader.Child(root, "SignedInfo");
            // The signed value holds the seal; some writers leave it to the seal file beside it.
            string?[] files =
            [
                OfdPackage.Resolve(folder, OfdReader.Child(root, "SignedValue")?.Value),
                OfdPackage.Resolve(folder, OfdReader.Child(OfdReader.Child(info, "Seal"), "BaseLoc")?.Value),
            ];
            var seal = new Seal([.. files.OfType<string>()]);
            foreach (var stamp in OfdReader.Children(info, "StampAnnot").Take(MaxStamps))
            {
                if (OfdReader.Attr(stamp, "PageRef") is not { } page || OfdReader.Box(OfdReader.Attr(stamp, "Boundary")) is not { Width: > 0, Height: > 0 } box)
                    continue;
                if (!body.Stamps.TryGetValue(page, out var stamps))
                    body.Stamps[page] = stamps = [];
                var clip = OfdReader.Box(OfdReader.Attr(stamp, "Clip")) is { Width: > 0, Height: > 0 } c
                    ? SKRect.Create((float)(box.X + c.X), (float)(box.Y + c.Y), (float)c.Width, (float)c.Height)
                    : (SKRect?)null;
                stamps.Add(new Stamp(seal, SKRect.Create((float)box.X, (float)box.Y, (float)box.Width, (float)box.Height), clip));
            }
        }
    }

    private void DrawStamps(List<Stamp> stamps, OfdPageReader reader, XpsCanvas root)
    {
        foreach (var (seal, box, clip) in stamps)
        {
            if (!seal.Read)
                Read(seal);
            XpsNode? node = null;
            if (seal.Document is { } own)
            {
                XpsCanvas canvas;
                SKSize size;
                try
                {
                    (canvas, size) = own.ReadPage(own._pages[0], reader.For(own));
                }
                catch (InvalidDataException)
                {
                    Session.PicturesLeftOut++;
                    continue; // a damaged seal is left out; the page is still drawn
                }
                canvas.Transform = SKMatrix.CreateTranslation(box.Left, box.Top).PreConcat(SKMatrix.CreateScale(box.Width / size.Width, box.Height / size.Height));
                node = canvas;
            }
            else if (seal.Picture is { } picture)
            {
                node = reader.Square(picture, SKMatrix.CreateTranslation(box.Left, box.Top).PreConcat(SKMatrix.CreateScale(box.Width, box.Height)));
            }
            if (node is not null)
                root.Children.Add(reader.Cut(node, clip ?? box));
        }
    }

    /// <summary>Reads a seal's picture or OFD; one that has none Filee can draw counts as a picture left out.</summary>
    private void Read(Seal seal)
    {
        seal.Read = true;
        foreach (var part in seal.Parts)
        {
            if (_package.Read(part, MaxSealBytes) is not { } value || OfdReader.SealPicture(value) is not { } data)
                continue;
            if (data is not [0x50, 0x4B, ..])
            {
                if (OfdPictures.Decode(data, null, Budget.Limits.Document.MaxPicturePixels) is not { } image)
                    continue;
                seal.Picture = OfdPictures.Ink(Track(image));
                if (!ReferenceEquals(seal.Picture, image))
                    Track(seal.Picture);
                return;
            }
            try
            {
                seal.Document = Track(OpenSeal(data, Session));
                return;
            }
            catch (InvalidDataException)
            {
                // A damaged seal is left out; the page is still drawn.
            }
        }
        Session.PicturesLeftOut++;
    }

    /// <summary>The OFD package a seal is made of.</summary>
    internal static OfdDocument OpenSeal(byte[] package, OfdSession session) =>
        Open(new OfdPackage(package, MaxSealPackageBytes), session, 1, CancellationToken.None);
}
