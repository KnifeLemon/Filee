// Minimal test-only writer of SnapGene .dna binary packet files used by SnapGeneDnaTests: cookie (0x09), DNA sequence
// (0x00), features XML (0x0A), notes XML (0x06), and arbitrary extra packets for skipping or damage tests.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Tests;

internal static class SnapGeneDnaTestFile
{
    public static byte[] Packet(byte type, ReadOnlySpan<byte> payload)
    {
        var packet = new byte[5 + payload.Length];
        packet[0] = type;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1, 4), (uint)payload.Length);
        payload.CopyTo(packet.AsSpan(5));
        return packet;
    }

    public static byte[] RawHeader(byte type, uint declaredLength, ReadOnlySpan<byte> partialPayload = default)
    {
        var packet = new byte[5 + partialPayload.Length];
        packet[0] = type;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1, 4), declaredLength);
        partialPayload.CopyTo(packet.AsSpan(5));
        return packet;
    }

    public static byte[] Cookie(ushort fileType = 1, ushort exportVersion = 14, ushort importVersion = 14, string magic = "SnapGene")
    {
        var magicBytes = Encoding.ASCII.GetBytes(magic);
        var payload = new byte[magicBytes.Length + 6];
        magicBytes.CopyTo(payload, 0);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(magicBytes.Length, 2), fileType);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(magicBytes.Length + 2, 2), exportVersion);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(magicBytes.Length + 4, 2), importVersion);
        return Packet(0x09, payload);
    }

    public static byte[] DnaPacket(string sequence, bool circular = false, byte extraFlags = 0)
    {
        var seqBytes = Encoding.ASCII.GetBytes(sequence);
        var payload = new byte[1 + seqBytes.Length];
        payload[0] = (byte)((circular ? 0x01 : 0x00) | (extraFlags & ~0x01));
        seqBytes.CopyTo(payload, 1);
        return Packet(0x00, payload);
    }

    public static byte[] FeaturesPacket(string xml) => Packet(0x0A, Encoding.UTF8.GetBytes(xml));

    public static byte[] NotesPacket(string xml) => Packet(0x06, Encoding.UTF8.GetBytes(xml));

    public static byte[] Build(
        string sequence,
        bool circular = false,
        string? featuresXml = null,
        string? notesXml = null,
        params byte[][] extraPackets)
    {
        using var stream = new MemoryStream();
        stream.Write(Cookie());
        stream.Write(DnaPacket(sequence, circular));
        if (featuresXml is not null)
            stream.Write(FeaturesPacket(featuresXml));
        if (notesXml is not null)
            stream.Write(NotesPacket(notesXml));
        foreach (var packet in extraPackets)
            stream.Write(packet);
        return stream.ToArray();
    }
}
