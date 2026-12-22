// XML from files Filee did not write: no DTDs, no resolver (so nothing outside the file is ever read and no entity
// expands into gigabytes), and limits on depth, element count and size. The tree is built here from the reader rather
// than by XDocument.Load, which takes time quadratic in the depth (a 1.4 MB file nested 100,000 deep kept it busy for
// 48 seconds; the reader alone needs a quarter of a second) and so must never see such a file. Shared by the
// geospatial formats (KML, GPX) and the document readers (HWPX, DOCX, OFD).

using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Filee.Engines.Infrastructure;

/// <summary>What <see cref="SafeXml.Load(Stream, XmlLimits, Func{string, Exception}?, Func{string, Exception}?)"/> accepts.</summary>
/// <param name="MaxDepth">Levels of elements (the root is level 1).</param>
/// <param name="MaxElements">Elements in the file.</param>
/// <param name="MaxCharacters">Characters in the file.</param>
/// <param name="PreserveWhitespace">Keep white space between elements (like <see cref="LoadOptions.PreserveWhitespace"/>).</param>
/// <param name="KeepNamespaceDeclarations">Keep xmlns attributes, so prefixes can be looked up as after XDocument.Load.</param>
/// <param name="CheckCharacters">Refuse characters XML 1.0 does not allow.</param>
/// <param name="ElementsBefore">Elements read before this file that count against <paramref name="MaxElements"/> (other parts of one package).</param>
/// <param name="SkipTooDeep">Leave out the elements deeper than <paramref name="MaxDepth"/> (and what they hold) instead of refusing the file.</param>
/// <param name="IgnoreDtd">
/// Pass over a DTD instead of refusing the file, for formats that always have one (StarOffice XML): nothing in it is
/// read, so an entity it declares is an error where it is used.
/// </param>
internal readonly record struct XmlLimits(
    int MaxDepth,
    int MaxElements,
    long MaxCharacters,
    bool PreserveWhitespace = true,
    bool KeepNamespaceDeclarations = true,
    bool CheckCharacters = true,
    int ElementsBefore = 0,
    bool SkipTooDeep = false,
    bool IgnoreDtd = false);

/// <summary>Parses untrusted XML into an <see cref="XDocument"/> within <see cref="XmlLimits"/>.</summary>
internal static class SafeXml
{
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    /// <summary>
    /// The document in <paramref name="stream"/>. Comments and processing instructions are left out. Throws
    /// <see cref="XmlException"/> for XML that is not well formed or has a DTD (unless <see cref="XmlLimits.IgnoreDtd"/>).
    /// </summary>
    /// <param name="limitExceeded">Makes the exception for a limit of the structure that was passed (depth, elements)
    /// from a message saying which (<see cref="InvalidDataException"/> when null).</param>
    /// <param name="sizeExceeded">The same for the size (characters); <paramref name="limitExceeded"/> when null.</param>
    public static XDocument Load(Stream stream, XmlLimits limits, Func<string, Exception>? limitExceeded = null,
        Func<string, Exception>? sizeExceeded = null) =>
        Load(stream, limits, limitExceeded, out _, sizeExceeded);

    /// <param name="elements">The number of elements read.</param>
    public static XDocument Load(Stream stream, XmlLimits limits, Func<string, Exception>? limitExceeded, out int elements,
        Func<string, Exception>? sizeExceeded = null)
    {
        limitExceeded ??= message => new InvalidDataException(message);
        sizeExceeded ??= limitExceeded;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = limits.IgnoreDtd ? DtdProcessing.Ignore : DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = limits.MaxCharacters,
            CheckCharacters = limits.CheckCharacters,
            IgnoreWhitespace = !limits.PreserveWhitespace,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        // An XML declaration naming EUC-KR is read as CP949, as browsers do (DeclaredEncoding).
        using var reader = DeclaredEncoding.CreateXmlReader(stream, settings);
        var document = new XDocument();
        XContainer current = document;
        var depth = 0;
        elements = 0;
        // Text the reader hands over in pieces (it splits text around a skipped comment or processing instruction) is
        // gathered here until the next element, end tag or CDATA, so text in a million pieces costs no more to join
        // than text in one.
        var text = new StringBuilder();
        try
        {
            // After a skipped element the reader already stands on the node that follows it.
            var skipped = false;
            while (skipped || reader.Read())
            {
                skipped = false;
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element when limits.SkipTooDeep && depth >= limits.MaxDepth:
                        // Read to its end without keeping it (XmlReader.Skip loops; it doesn't recurse).
                        reader.Skip();
                        skipped = true;
                        break;
                    case XmlNodeType.Element:
                        AddText();
                        if (++depth > limits.MaxDepth)
                            throw limitExceeded($"The file nests elements more than {limits.MaxDepth} levels deep.");
                        if (++elements > limits.MaxElements - limits.ElementsBefore)
                        {
                            throw limitExceeded((limits.ElementsBefore > 0 ? "The package has more than " : "The file has more than ")
                                                + limits.MaxElements.ToString("N0", CultureInfo.InvariantCulture) + " elements.");
                        }
                        var element = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
                        var empty = reader.IsEmptyElement;
                        if (reader.HasAttributes)
                        {
                            while (reader.MoveToNextAttribute())
                            {
                                if (reader.NamespaceURI == XmlnsNamespace)
                                {
                                    if (limits.KeepNamespaceDeclarations)
                                        element.Add(new XAttribute(reader.Prefix.Length == 0 ? XName.Get("xmlns") : XNamespace.Xmlns + reader.LocalName, reader.Value));
                                }
                                else
                                {
                                    element.SetAttributeValue(XName.Get(reader.LocalName, reader.NamespaceURI), reader.Value);
                                }
                            }
                            reader.MoveToElement();
                        }
                        current.Add(element);
                        if (empty)
                            depth--;
                        else
                            current = element;
                        break;
                    case XmlNodeType.EndElement:
                        AddText();
                        current = current.Parent ?? (XContainer)document;
                        depth--;
                        break;
                    case XmlNodeType.CDATA:
                        AddText();
                        if (current is XElement)
                            current.Add(new XCData(reader.Value));
                        break;
                    case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace:
                        // Text outside the root element (white space between declarations) is no content. Text next
                        // to text becomes one node, as XDocument.Load makes it.
                        if (current is XElement)
                            text.Append(reader.Value);
                        break;
                }
            }
            AddText();
        }
        catch (XmlException ex) when (ex.Message.Contains("MaxCharactersInDocument", StringComparison.Ordinal))
        {
            throw sizeExceeded("The file has more than " + limits.MaxCharacters.ToString("N0", CultureInfo.InvariantCulture) + " characters.");
        }
        return document;

        void AddText()
        {
            if (text.Length == 0)
                return;
            current.Add(new XText(text.ToString()));
            text.Clear();
        }
    }
}
