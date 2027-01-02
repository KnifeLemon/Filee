// Builds small Roblox binary and XML place/model fixtures in code for RobloxTests: a tree of instances with names and
// script sources becomes INST/PROP/PRNT/END chunks (raw, LZ4 literal blocks or Zstandard frames) or XML <Item> nesting.

using System.Buffers.Binary;
using System.Text;
using SharpCompress.Compressors.ZStandard;

namespace Filee.Engines.Tests;

internal sealed class RobloxNode(string className, string? name = null, string? source = null)
{
    public string ClassName { get; } = className;
    public string? Name { get; set; } = name;
    public string? Source { get; set; } = source;
    public List<RobloxNode> Children { get; } = [];

    public RobloxNode Add(params RobloxNode[] children)
    {
        Children.AddRange(children);
        return this;
    }
}

public enum RobloxCompression
{
    None,
    Zstd,
    Lz4,
}

internal sealed class RobloxBinaryBuilder
{
    public List<RobloxNode> Roots { get; } = [];
    public RobloxCompression Compression { get; set; } = RobloxCompression.None;
    public bool IncludeParents { get; set; } = true;
    public bool IncludeEnd { get; set; } = true;
    public Func<string, byte[], byte[]>? TransformChunk { get; set; }
    public Action<byte[]>? MutateFile { get; set; }

    private readonly Dictionary<RobloxNode, int> _referents = [];
    private readonly Dictionary<string, int> _classIds = [];
    private readonly List<RobloxNode> _preOrder = [];
    private readonly List<RobloxNode> _postOrder = [];
    private readonly Dictionary<RobloxNode, RobloxNode?> _parents = [];

    public byte[] Build()
    {
        Collect(Roots, null);
        var classCount = _classIds.Count;
        var instanceCount = _preOrder.Count;
        using var file = new MemoryStream();
        var header = new byte[32];
        Encoding.ASCII.GetBytes("<roblox!").CopyTo(header, 0);
        new byte[] { 0x89, 0xFF, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(header, 8);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16, 4), classCount);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20, 4), instanceCount);
        file.Write(header);

        var byClass = _preOrder.GroupBy(node => node.ClassName)
            .ToDictionary(group => group.Key, group => group.ToList());
        foreach (var (className, classNodes) in byClass)
        {
            var classId = _classIds[className];
            using var inst = new MemoryStream();
            WriteUInt32(inst, (uint)classId);
            WriteString(inst, className);
            var service = className.EndsWith("Service", StringComparison.Ordinal);
            inst.WriteByte(service ? (byte)1 : (byte)0);
            WriteUInt32(inst, (uint)classNodes.Count);
            inst.Write(EncodeReferents(classNodes.Select(node => _referents[node]).ToArray()));
            if (service)
                for (var i = 0; i < classNodes.Count; i++)
                    inst.WriteByte(1);
            WriteChunk(file, "INST", inst.ToArray());

            using var name = new MemoryStream();
            WriteUInt32(name, (uint)classId);
            WriteString(name, "Name");
            name.WriteByte(1);
            foreach (var node in classNodes)
                WriteString(name, node.Name ?? "");
            WriteChunk(file, "PROP", name.ToArray());

            if (classNodes[0].ClassName is "Script" or "LocalScript" or "ModuleScript")
            {
                using var source = new MemoryStream();
                WriteUInt32(source, (uint)classId);
                WriteString(source, "Source");
                source.WriteByte(1);
                foreach (var node in classNodes)
                    WriteString(source, node.Source ?? "");
                WriteChunk(file, "PROP", source.ToArray());
            }

            using var other = new MemoryStream();
            WriteUInt32(other, (uint)classId);
            WriteString(other, "CFrame");
            other.WriteByte(0x10);
            other.Write(new byte[12]);
            WriteChunk(file, "PROP", other.ToArray());
        }

        if (IncludeParents)
        {
            var children = new List<int>();
            var parents = new List<int>();
            foreach (var node in _postOrder)
            {
                children.Add(_referents[node]);
                parents.Add(_parents[node] is { } parent ? _referents[parent] : -1);
            }
            using var prnt = new MemoryStream();
            prnt.WriteByte(0);
            WriteUInt32(prnt, (uint)_preOrder.Count);
            prnt.Write(EncodeReferents(children.ToArray()));
            prnt.Write(EncodeReferents(parents.ToArray()));
            WriteChunk(file, "PRNT", prnt.ToArray());
        }

        if (IncludeEnd)
            WriteChunk(file, "END", "</roblox>"u8.ToArray(), forceRaw: true);
        var bytes = file.ToArray();
        MutateFile?.Invoke(bytes);
        return bytes;
    }

    private void Collect(IEnumerable<RobloxNode> nodes, RobloxNode? parent)
    {
        foreach (var node in nodes)
        {
            if (!_classIds.ContainsKey(node.ClassName))
                _classIds[node.ClassName] = _classIds.Count;
            _referents[node] = _preOrder.Count;
            _parents[node] = parent;
            _preOrder.Add(node);
            Collect(node.Children, node);
            _postOrder.Add(node);
        }
    }

    private void WriteChunk(Stream file, string name, byte[] body, bool forceRaw = false)
    {
        if (TransformChunk is not null && (name is "INST" or "PROP" or "PRNT"))
            body = TransformChunk(name, body);
        var compressed = forceRaw || Compression == RobloxCompression.None && name == "END" ? body : Compress(body);
        var chunk = new byte[16];
        Encoding.ASCII.GetBytes(name).CopyTo(chunk, 0);
        var isCompressed = !ReferenceEquals(compressed, body) && !compressed.AsSpan().SequenceEqual(body);
        if (isCompressed)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4, 4), (uint)compressed.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(8, 4), (uint)body.Length);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(8, 4), (uint)body.Length);
        }
        file.Write(chunk);
        file.Write(compressed);
    }

    private byte[] Compress(byte[] body)
    {
        if (Compression == RobloxCompression.None)
            return body;
        if (Compression == RobloxCompression.Zstd)
        {
            using var output = new MemoryStream();
            using (var zstd = new CompressionStream(output, 3))
                zstd.Write(body);
            return output.ToArray();
        }
        return Lz4Literals(body);
    }

    private static byte[] Lz4Literals(byte[] body)
    {
        using var output = new MemoryStream();
        output.WriteByte((byte)(Math.Min(body.Length, 15) << 4));
        if (body.Length >= 15)
        {
            var extra = body.Length - 15;
            while (extra >= 255)
            {
                output.WriteByte(255);
                extra -= 255;
            }
            output.WriteByte((byte)extra);
        }
        output.Write(body);
        return output.ToArray();
    }

    private static byte[] EncodeReferents(int[] values)
    {
        var bytes = new byte[values.Length * 4];
        var previous = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var delta = unchecked(values[i] - previous);
            previous = values[i];
            var zigzag = (uint)((delta << 1) ^ (delta >> 31));
            bytes[i] = (byte)(zigzag >> 24);
            bytes[values.Length + i] = (byte)(zigzag >> 16);
            bytes[2 * values.Length + i] = (byte)(zigzag >> 8);
            bytes[3 * values.Length + i] = (byte)zigzag;
        }
        return bytes;
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt32(stream, (uint)bytes.Length);
        stream.Write(bytes);
    }
}

internal static class RobloxXmlBuilder
{
    public static byte[] Build(IEnumerable<RobloxNode> roots, string? version = "4", bool useCdata = true)
    {
        var text = new StringBuilder();
        text.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        text.Append("<roblox version=\"").Append(version ?? "").AppendLine("\">");
        var next = 0;
        foreach (var root in roots)
            WriteItem(text, root, ref next, useCdata);
        text.AppendLine("</roblox>");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static void WriteItem(StringBuilder text, RobloxNode node, ref int next, bool useCdata)
    {
        var referent = "RBX" + (next++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        text.Append("<Item class=\"").Append(Escape(node.ClassName)).Append("\" referent=\"").Append(referent).AppendLine("\">");
        text.AppendLine("<Properties>");
        if (node.Name is not null)
            text.Append("<string name=\"Name\">").Append(Escape(node.Name)).AppendLine("</string>");
        if (node.Source is not null && (node.ClassName is "Script" or "LocalScript" or "ModuleScript"))
        {
            if (useCdata)
            {
                text.Append("<ProtectedString name=\"Source\"><![CDATA[")
                    .Append(node.Source.Replace("]]>", "]]]]><![CDATA[>", StringComparison.Ordinal))
                    .AppendLine("]]></ProtectedString>");
            }
            else
            {
                text.Append("<ProtectedString name=\"Source\">").Append(Escape(node.Source)).AppendLine("</ProtectedString>");
            }
        }
        text.AppendLine("<bool name=\"Enabled\">true</bool>");
        text.AppendLine("</Properties>");
        foreach (var child in node.Children)
            WriteItem(text, child, ref next, useCdata);
        text.AppendLine("</Item>");
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
}
