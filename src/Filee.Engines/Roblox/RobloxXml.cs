// Roblox XML model format version 4 (.rbxlx places, .rbxmx models): a <roblox> root holding nested <Item> elements,
// each with one <Properties> block. Name is a <string name="Name"> and a script's Source is a
// <ProtectedString name="Source"> (CDATA or escaped text). DTDs, external resources and deep nesting are refused.

using System.Text;
using System.Xml;

namespace Filee.Engines.Roblox;

/// <summary>Reads an XML Roblox place or model into its instance tree.</summary>
internal static class RobloxXml
{
    public static RobloxDocument Read(string path, RobloxLimits limits, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        if (info.Length > limits.MaxFileSizeBytes)
            throw RobloxErrors.TooLarge($"{info.Length / (1024 * 1024)} MB");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var settings = new XmlReaderSettings
        {
            Async = false,
            CloseInput = false,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = false,
        };
        var document = new RobloxDocument();
        long sourceBytes = 0;
        var scriptCount = 0;
        try
        {
            using var reader = XmlReader.Create(stream, settings);
            reader.MoveToContent();
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "roblox")
                throw RobloxErrors.Invalid("xml root");
            if (reader.GetAttribute("version") != "4")
                throw RobloxErrors.Invalid("xml version");
            var rootDepth = reader.Depth;
            if (!reader.IsEmptyElement)
            {
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == rootDepth && reader.LocalName == "roblox")
                        break;
                    if (reader.NodeType != XmlNodeType.Element || reader.Depth != rootDepth + 1)
                        continue;
                    if (reader.LocalName == "Item")
                        ReadItem(reader, -1, 1, document, limits, ref sourceBytes, ref scriptCount, cancellationToken);
                    else
                        SkipElement(reader);
                }
            }
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element)
                    throw RobloxErrors.Invalid("xml trailing");
        }
        catch (XmlException)
        {
            throw RobloxErrors.Invalid("xml");
        }
        document.Validate(limits, cancellationToken);
        return document;
    }

    private static void ReadItem(XmlReader reader, int parent, int depth, RobloxDocument document, RobloxLimits limits,
        ref long sourceBytes, ref int scriptCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var className = reader.GetAttribute("class");
        var referent = reader.GetAttribute("referent");
        if (string.IsNullOrEmpty(className) || string.IsNullOrEmpty(referent) || referent == "null")
            throw RobloxErrors.Invalid("xml item");
        if (depth > limits.MaxTreeDepth)
            throw RobloxErrors.TooLarge($"tree depth > {limits.MaxTreeDepth}");
        if (document.Instances.Count >= limits.MaxInstances)
            throw RobloxErrors.TooLarge($"instances > {limits.MaxInstances}");
        var script = RobloxScripts.IsScript(className);
        if (script)
        {
            if (scriptCount >= limits.MaxScripts)
                throw RobloxErrors.TooLarge($"scripts > {limits.MaxScripts}");
            scriptCount++;
        }
        var index = document.Instances.Count;
        var node = new RobloxInstance { ClassName = className, Parent = parent };
        document.Instances.Add(node);
        document.AddChild(parent, index);
        var itemDepth = reader.Depth;
        if (reader.IsEmptyElement)
            return;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == itemDepth && reader.LocalName == "Item")
                break;
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != itemDepth + 1)
                continue;
            if (reader.LocalName == "Properties")
                ReadProperties(reader, node, limits, ref sourceBytes, cancellationToken);
            else if (reader.LocalName == "Item")
                ReadItem(reader, index, depth + 1, document, limits, ref sourceBytes, ref scriptCount, cancellationToken);
            else
                SkipElement(reader);
        }
    }

    private static void ReadProperties(XmlReader reader, RobloxInstance node, RobloxLimits limits, ref long sourceBytes,
        CancellationToken cancellationToken)
    {
        var depth = reader.Depth;
        if (reader.IsEmptyElement)
            return;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth && reader.LocalName == "Properties")
                break;
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != depth + 1)
                continue;
            var local = reader.LocalName;
            var name = reader.GetAttribute("name");
            if (local == "ProtectedString" && name == "Source" && RobloxScripts.IsScript(node.ClassName))
            {
                var value = ReadElementText(reader, limits.MaxScriptBytes, "script source");
                var bytes = Encoding.UTF8.GetByteCount(value);
                if (bytes > limits.MaxScriptBytes)
                    throw RobloxErrors.TooLarge($"script > {limits.MaxScriptBytes / (1024 * 1024)} MB");
                if (sourceBytes > limits.MaxTotalSourceBytes - bytes)
                    throw RobloxErrors.TooLarge("scripts");
                sourceBytes += bytes;
                node.Source = value;
            }
            else if (local == "string" && name == "Name")
            {
                node.Name = ReadElementText(reader, limits.MaxNameChars, "name");
            }
            else
            {
                SkipElement(reader);
            }
        }
    }

    private static string ReadElementText(XmlReader reader, int maxChars, string detail)
    {
        if (reader.IsEmptyElement)
            return "";
        var depth = reader.Depth;
        var text = new StringBuilder();
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                break;
            switch (reader.NodeType)
            {
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    if ((long)text.Length + reader.Value.Length > maxChars)
                        throw RobloxErrors.TooLarge(detail);
                    text.Append(reader.Value);
                    break;
                case XmlNodeType.Element:
                    throw RobloxErrors.Invalid("xml property markup");
            }
        }
        return text.ToString();
    }

    private static void SkipElement(XmlReader reader)
    {
        if (reader.IsEmptyElement)
            return;
        var depth = reader.Depth;
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                return;
    }
}
