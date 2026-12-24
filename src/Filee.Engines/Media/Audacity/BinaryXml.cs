// The "binary XML" an Audacity project keeps its layout in: a `dict` blob that gives every element and attribute name a
// 2-byte id, and a `doc` blob, a little-endian stream of tokens. Read into a small element tree.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Media.Audacity;

/// <summary>One element of the document. Attribute values are strings, longs, bools or doubles.</summary>
internal sealed class XmlNode(string name)
{
    public string Name { get; } = name;
    public Dictionary<string, object> Attributes { get; } = new(StringComparer.Ordinal);
    public List<XmlNode> Children { get; } = [];

    public IEnumerable<XmlNode> Elements(string name) => Children.Where(c => c.Name == name);

    /// <summary>A finite number; anything else in the attribute is damage.</summary>
    public double Number(string name, double fallback)
    {
        if (!Attributes.TryGetValue(name, out var value))
            return fallback;
        var number = value switch
        {
            double d => d,
            long l => l,
            bool b => b ? 1 : 0,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => double.NaN,
        };
        return double.IsFinite(number) ? number : throw BinaryXml.Damaged($"{Name} {name}");
    }

    /// <summary>A whole number.</summary>
    public long Integer(string name, long fallback)
    {
        if (Attributes.TryGetValue(name, out var value) && value is long exact)
            return exact;
        var number = Number(name, fallback);
        return number == Math.Floor(number) && Math.Abs(number) < 1e15 ? (long)number : throw BinaryXml.Damaged($"{Name} {name}");
    }

    public bool Flag(string name, bool fallback) =>
        Attributes.TryGetValue(name, out var value) && value is string text && bool.TryParse(text, out var parsed)
            ? parsed
            : Number(name, fallback ? 1 : 0) != 0;
}

/// <summary>Reads the <c>dict</c> and <c>doc</c> blobs into the document's root element.</summary>
internal static class BinaryXml
{
    private const int MaxDepth = 64;
    private const int MaxNames = 4096;
    private const int MaxNameBytes = 512;
    private const int MaxAttributes = 256;
    private const int MaxElements = 600_000;

    private enum Token : byte
    {
        CharSize, StartTag, EndTag, String, Int, Bool, Long, LongLong, SizeT, Float, Double, Data, Raw, Push, Pop, Name,
        Blob,
    }

    internal static ConversionRefusedException Damaged(string detail) => new("error.audacity_damaged", detail);

    internal static ConversionRefusedException Unsupported(string detail) => new("error.audacity_unsupported", detail);

    internal static ConversionRefusedException TooLarge(string detail) => new("error.document_too_large", detail);

    public static XmlNode Read(byte[] dict, byte[] doc, CancellationToken cancellationToken)
    {
        var state = new State();
        state.Read(dict, cancellationToken);
        state.Read(doc, cancellationToken);
        return state.Root is { } root && state.Open.Count == 0 ? root : throw Damaged("the document is cut short");
    }

    private sealed class State
    {
        private Dictionary<ushort, string> _names = [];
        private readonly Stack<Dictionary<ushort, string>> _saved = [];
        private Encoding? _encoding;
        private int _charSize;
        private int _elements;
        private int _nameCount;

        public XmlNode? Root { get; private set; }
        public Stack<XmlNode> Open { get; } = [];

        public void Read(byte[] bytes, CancellationToken cancellationToken)
        {
            var at = 0;
            var tokens = 0;

            ReadOnlySpan<byte> Take(int count)
            {
                if (count < 0 || count > bytes.Length - at)
                    throw Damaged("a token runs past the end");
                var taken = bytes.AsSpan(at, count);
                at += count;
                return taken;
            }

            byte Byte() => Take(1)[0];
            ushort UShort() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
            string Name() => _names.TryGetValue(UShort(), out var name) ? name : throw Damaged("unknown name id");

            void Attribute(string name, object value)
            {
                if (!Open.TryPeek(out var node))
                    throw Damaged("an attribute outside an element");
                node.Attributes[name] = value;
                if (node.Attributes.Count > MaxAttributes)
                    throw TooLarge($"more than {MaxAttributes} attributes");
            }

            while (at < bytes.Length)
            {
                if ((tokens++ & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var token = (Token)Byte();
                switch (token)
                {
                    case Token.CharSize:
                        _charSize = Byte();
                        _encoding = _charSize switch
                        {
                            1 => Encoding.UTF8,
                            2 => Encoding.Unicode,
                            4 => Encoding.UTF32,
                            _ => throw Unsupported($"character size {_charSize}"),
                        };
                        break;
                    case Token.Name:
                        {
                            var id = UShort();
                            var length = UShort();
                            if (length > MaxNameBytes || ++_nameCount > MaxNames)
                                throw TooLarge("too many or too long names");
                            _names[id] = Text(Take(length));
                            break;
                        }
                    case Token.StartTag:
                        {
                            var node = new XmlNode(Name());
                            if (++_elements > MaxElements || Open.Count >= MaxDepth)
                                throw TooLarge("too many or too deeply nested elements");
                            if (Open.TryPeek(out var parent))
                                parent.Children.Add(node);
                            else if (Root is null)
                                Root = node;
                            else
                                throw Damaged("two root elements");
                            Open.Push(node);
                            break;
                        }
                    case Token.EndTag:
                        {
                            var name = Name();
                            if (!Open.TryPop(out var node) || node.Name != name)
                                throw Damaged($"unexpected end of {name}");
                            break;
                        }
                    case Token.String:
                        {
                            var name = Name();
                            Attribute(name, Text(Take(Int32())));
                            break;
                        }
                    case Token.Int or Token.Long:
                        {
                            var name = Name();
                            Attribute(name, (long)Int32());
                            break;
                        }
                    case Token.Bool:
                        {
                            var name = Name();
                            Attribute(name, Byte() != 0);
                            break;
                        }
                    case Token.LongLong:
                        {
                            var name = Name();
                            Attribute(name, BinaryPrimitives.ReadInt64LittleEndian(Take(8)));
                            break;
                        }
                    case Token.SizeT:
                        {
                            var name = Name();
                            Attribute(name, (long)(uint)Int32());
                            break;
                        }
                    case Token.Float:
                        {
                            var name = Name();
                            Attribute(name, (double)BinaryPrimitives.ReadSingleLittleEndian(Take(4)));
                            _ = Int32(); // digits to print
                            break;
                        }
                    case Token.Double:
                        {
                            var name = Name();
                            Attribute(name, BinaryPrimitives.ReadDoubleLittleEndian(Take(8)));
                            _ = Int32();
                            break;
                        }
                    case Token.Data or Token.Raw: // text content and the XML declaration: nothing the mix needs
                        _ = Take(Int32());
                        break;
                    case Token.Blob: // Audacity 4 only; nothing the mix needs
                        _ = Name();
                        _ = Take(Int32());
                        break;
                    case Token.Push:
                        if (_saved.Count >= MaxDepth)
                            throw TooLarge("too many saved name tables");
                        _saved.Push(_names);
                        _names = [];
                        break;
                    case Token.Pop:
                        if (!_saved.TryPop(out var names))
                            throw Damaged("no saved name table");
                        _names = names;
                        break;
                    default:
                        throw Unsupported($"token {(byte)token}");
                }
            }
        }

        private string Text(ReadOnlySpan<byte> bytes)
        {
            if (_encoding is null)
                throw Unsupported("no character size");
            return bytes.Length % _charSize == 0 ? _encoding.GetString(bytes) : throw Damaged("text length");
        }
    }
}
