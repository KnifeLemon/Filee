// What a spreadsheet file can hold and Filee doesn't carry over to another one, so that the notice can name it
// (SpreadsheetConverter.NotKept): links to other workbooks, data connections, scenarios and custom views, the history of
// shared workbooks, and sheets that aren't worksheets. The values the cells show stay in every case.
//
// XLSX and XLSB name most of it in the relationships of the workbook's part, by types that end alike in both.

using System.Xml.Linq;
using Filee.Engines.Office.Ooxml;

namespace Filee.Engines.Office.Sheets;

internal static class SheetLosses
{
    /// <summary>Links to other workbooks, and to other programs (DDE and OLE).</summary>
    public const string ExternalPart = "external";

    /// <summary>Queries of databases, text files and web pages, and the data model.</summary>
    public const string ConnectionsPart = "connections";

    /// <summary>Scenarios of a sheet, and views each user of a workbook has of their own.</summary>
    public const string ScenariosPart = "scenarios";

    /// <summary>The changes a shared workbook remembers.</summary>
    public const string HistoryPart = "history";

    /// <summary>The title, subject, keywords and comments of a workbook, and properties of its own; the author alone isn't counted, whom nearly every workbook has.</summary>
    public const string PropertiesPart = "properties";

    /// <summary>The readings shown above Chinese and Japanese characters.</summary>
    public const string PhoneticPart = "phonetic";

    /// <summary>Dialog sheets, and sheets whose part is missing or damaged.</summary>
    public const string SheetsPart = "sheets";

    private static readonly (string Type, string Part)[] Relationships =
    [
        ("/externalLink", ExternalPart),
        ("/connections", ConnectionsPart),
        ("/powerPivotData", ConnectionsPart),
        ("/queryTable", ConnectionsPart),
        ("/revisionHeaders", HistoryPart),
    ];

    /// <summary>Counts what the relationships of a workbook's or a sheet's part point to.</summary>
    public static void Of(Workbook book, IEnumerable<OpcRelationship> relationships)
    {
        foreach (var relationship in relationships)
        {
            foreach (var (type, part) in Relationships)
            {
                if (relationship.Type.EndsWith(type, StringComparison.OrdinalIgnoreCase))
                    book.LeaveOut(part);
            }
        }
    }

    /// <summary>Counts the document properties of an XLSX or XLSB file.</summary>
    public static void Properties(Workbook book, OpcPackage package)
    {
        foreach (var relationship in package.Relationships("").Values.Where(r => !r.External))
        {
            if (relationship.Type.EndsWith("/core-properties", StringComparison.Ordinal))
                Properties(book, package.Part(relationship.Target)?.Root);
            else if (relationship.Type.EndsWith("/custom-properties", StringComparison.Ordinal) && package.Part(relationship.Target)?.Root?.HasElements == true)
                book.LeaveOut(PropertiesPart);
        }
    }

    /// <summary>Counts the document properties in the Dublin Core elements of XLSX, XLSB and ODS.</summary>
    public static void Properties(Workbook book, XElement? properties)
    {
        if (properties?.Elements().Any(e => e.Name.LocalName is "title" or "subject" or "description" or "keywords" or "keyword" or "category" or "user-defined"
            && !string.IsNullOrWhiteSpace(e.Value)) == true)
            book.LeaveOut(PropertiesPart);
    }
}
