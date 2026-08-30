using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Torrential.Peers;

[InlineArray(68)]
public struct HandshakeData
{
    private byte _element0;

    private static ReadOnlySpan<byte> PROTOCOL_BYTES => "BitTorrent protocol"u8;

    public static HandshakeData Create(ReadOnlySpan<byte> infoHash, ReadOnlySpan<byte> peerId)
    {
        Span<byte> data = stackalloc byte[68];
        data[0] = 19;
        PROTOCOL_BYTES.Slice(0, 19).CopyTo(data.Slice(1, 19));
        data.Slice(20, 8).Clear();
        data[25] |= 0x10; //BEP 10: advertise extension protocol support (reserved_byte[5] & 0x10)
        infoHash.CopyTo(data.Slice(28, 20));
        peerId.CopyTo(data.Slice(48, 20));
        var handshakeData = new HandshakeData();
        data.CopyTo(handshakeData);
        return handshakeData;
    }
}

public readonly ref struct BitfieldMessage : IPeerPacket<BitfieldMessage>
{
    private readonly ReadOnlySpan<byte> _data;

    public static PeerWireMessageId MessageId => PeerWireMessageId.Bitfield;

    public int MessageSize => 1 + _data.Length;

    public BitfieldMessage(ReadOnlySpan<byte> data) { _data = data; }
    public BitfieldMessage(IBitfield bitfield) : this(bitfield.Bytes) { }

    public static void WritePacket(Span<byte> buffer, BitfieldMessage message)
    {
        BinaryPrimitives.WriteInt32BigEndian(buffer, 1 + message._data.Length);
        buffer[4] = (byte)MessageId;
        message._data.CopyTo(buffer[5..]);
    }
}

public readonly ref struct ChokeMessage : IPeerActionPacket<ChokeMessage>
{
    public int MessageSize => 1;
    public static PeerWireMessageId MessageId => PeerWireMessageId.Choke;
}

public readonly ref struct UnchokeMessage : IPeerActionPacket<UnchokeMessage>
{
    public int MessageSize => 1;
    public static PeerWireMessageId MessageId => PeerWireMessageId.Unchoke;
}

public readonly ref struct InterestedMessage : IPeerActionPacket<InterestedMessage>
{
    public int MessageSize => 1;
    public static PeerWireMessageId MessageId => PeerWireMessageId.Interested;
}

public readonly ref struct NotInterestedMessage : IPeerActionPacket<NotInterestedMessage>
{
    public int MessageSize => 1;
    public static PeerWireMessageId MessageId => PeerWireMessageId.NotInterested;
}

public readonly ref struct HaveMessage(int index) : IPeerPacket<HaveMessage>
{
    public readonly int Index => index;
    public int MessageSize => 5;
    public static PeerWireMessageId MessageId => PeerWireMessageId.Have;

    public static void WritePacket(Span<byte> buffer, HaveMessage pak)
    {
        BinaryPrimitives.WriteInt32BigEndian(buffer, 5);
        buffer[4] = (byte)MessageId;
        BinaryPrimitives.WriteInt32BigEndian(buffer[5..], pak.Index);
    }
}

public readonly struct PieceRequestMessage : IPeerPacket<PieceRequestMessage>
{
    public static PeerWireMessageId MessageId => PeerWireMessageId.Request;
    public int Index { get; }
    public int Begin { get; }
    public int Length { get; }
    public int MessageSize => 13;

    public PieceRequestMessage(int index, int begin, int length)
    {
        Index = index;
        Begin = begin;
        Length = length;
    }

    public static PieceRequestMessage FromReadOnlySequence(ReadOnlySequence<byte> payload)
    {
        var reader = new SequenceReader<byte>(payload);
        if (!reader.TryReadBigEndian(out int pieceIndex))
            throw new InvalidDataException("Could not read piece index");
        if (!reader.TryReadBigEndian(out int begin))
            throw new InvalidDataException("Could not read begin index");
        if (!reader.TryReadBigEndian(out int length))
            throw new InvalidDataException("Could not read length");

        return new PieceRequestMessage(pieceIndex, begin, length);
    }

    public static void WritePacket(Span<byte> buffer, PieceRequestMessage message)
    {
        BinaryPrimitives.WriteInt32BigEndian(buffer, 13);
        buffer[4] = (byte)MessageId;
        BinaryPrimitives.WriteInt32BigEndian(buffer[5..], message.Index);
        BinaryPrimitives.WriteInt32BigEndian(buffer[9..], message.Begin);
        BinaryPrimitives.WriteInt32BigEndian(buffer[13..], message.Length);
    }
}

public readonly ref struct CancelMessage : IPeerPacket<CancelMessage>
{
    public static PeerWireMessageId MessageId => PeerWireMessageId.Cancel;
    public int Index { get; }
    public int Begin { get; }
    public int Length { get; }
    public int MessageSize => 13;

    public CancelMessage(int index, int begin, int length)
    {
        Index = index;
        Begin = begin;
        Length = length;
    }

    public static void WritePacket(Span<byte> buffer, CancelMessage message)
    {
        BinaryPrimitives.WriteInt32BigEndian(buffer, 13);
        buffer[4] = (byte)MessageId;
        BinaryPrimitives.WriteInt32BigEndian(buffer[5..], message.Index);
        BinaryPrimitives.WriteInt32BigEndian(buffer[9..], message.Begin);
        BinaryPrimitives.WriteInt32BigEndian(buffer[13..], message.Length);
    }
}

public static class PreparedPieceMessage
{
    public static PreparedPacket Create(int index, int begin, ReadOnlySpan<byte> data)
    {
        var pak = new PreparedPacket(13 + data.Length);
        var buffer = pak.AsSpan();
        BinaryPrimitives.WriteInt32BigEndian(buffer, 9 + data.Length);
        buffer[4] = (byte)PeerWireMessageId.Piece;
        BinaryPrimitives.WriteInt32BigEndian(buffer[5..], index);
        BinaryPrimitives.WriteInt32BigEndian(buffer[9..], begin);
        data.CopyTo(buffer[13..]);
        return pak;
    }

    public static PreparedPacket Create(ArrayPool<byte> pool, int index, int begin, ReadOnlySpan<byte> data)
    {
        var pak = new PreparedPacket(pool, 13 + data.Length);
        var buffer = pak.AsSpan();
        BinaryPrimitives.WriteInt32BigEndian(buffer, 9 + data.Length);
        buffer[4] = (byte)PeerWireMessageId.Piece;
        BinaryPrimitives.WriteInt32BigEndian(buffer[5..], index);
        BinaryPrimitives.WriteInt32BigEndian(buffer[9..], begin);
        data.CopyTo(buffer[13..]);
        return pak;
    }
}
