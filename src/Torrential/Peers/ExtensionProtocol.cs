using BencodeNET.Objects;
using BencodeNET.Parsing;
using System.Buffers;

namespace Torrential.Peers;

/// <summary>
/// Handler for a single BEP 10 extension (e.g. ut_metadata). Registered on a PeerWireClient,
/// which assigns it a local message id and advertises it in the extended handshake's m dictionary.
/// </summary>
public interface IExtensionMessageHandler
{
    string Name { get; }
    ValueTask HandleAsync(PeerWireClient client, ReadOnlySequence<byte> payload);
}

/// <summary>
/// The peer's side of the BEP 10 negotiation: which extensions it supports, under which
/// message ids (the ids WE must use when sending to it), and its advertised metadata_size.
/// </summary>
public sealed class ExtensionProtocolState
{
    private readonly Dictionary<string, byte> _peerMessageIds = [];

    public bool HandshakeReceived { get; private set; }
    public long? MetadataSize { get; private set; }

    public bool TryGetPeerMessageId(string extensionName, out byte messageId)
    {
        //BEP 10: an id of zero means the extension is disabled
        return _peerMessageIds.TryGetValue(extensionName, out messageId) && messageId != 0;
    }

    public void ApplyHandshake(ExtendedHandshakePayload payload)
    {
        HandshakeReceived = true;

        //BEP 10: a re-sent handshake carries only changes to m; merge rather than replace
        foreach (var (name, id) in payload.MessageIds)
            _peerMessageIds[name] = id;

        if (payload.MetadataSize.HasValue)
            MetadataSize = payload.MetadataSize;
    }
}

public sealed class ExtendedHandshakePayload
{
    public required IReadOnlyDictionary<string, byte> MessageIds { get; init; }
    public long? MetadataSize { get; init; }
}

public static class ExtendedHandshake
{
    public const byte MessageId = 0;

    public static PreparedPacket CreatePacket(IReadOnlyDictionary<string, byte> messageIds, long? metadataSize = null)
    {
        var m = new BDictionary();
        foreach (var (name, id) in messageIds)
            m[name] = new BNumber(id);

        var dict = new BDictionary { ["m"] = m };
        if (metadataSize.HasValue)
            dict["metadata_size"] = new BNumber(metadataSize.Value);

        return PreparedExtendedMessage.Create(MessageId, dict.EncodeAsBytes());
    }

    public static bool TryParse(ReadOnlySequence<byte> payload, out ExtendedHandshakePayload parsed)
    {
        parsed = default!;
        BDictionary dict;
        try
        {
            dict = new BencodeParser().Parse<BDictionary>(payload.ToArray());
        }
        catch
        {
            return false;
        }

        if (dict is null)
            return false;

        var messageIds = new Dictionary<string, byte>();
        if (dict.Get<BDictionary>("m") is { } m)
        {
            foreach (var (key, value) in m)
            {
                if (value is BNumber id && id.Value >= 0 && id.Value <= byte.MaxValue)
                    messageIds[key.ToString()] = (byte)id.Value;
            }
        }

        long? metadataSize = dict.Get<BNumber>("metadata_size")?.Value;

        parsed = new ExtendedHandshakePayload
        {
            MessageIds = messageIds,
            MetadataSize = metadataSize
        };
        return true;
    }
}

public static class PreparedExtendedMessage
{
    public static PreparedPacket Create(byte extendedMessageId, ReadOnlySpan<byte> payload)
    {
        var pak = new PreparedPacket(6 + payload.Length);
        var buffer = pak.AsSpan();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(buffer, 2 + payload.Length);
        buffer[4] = (byte)PeerWireMessageId.Extended;
        buffer[5] = extendedMessageId;
        payload.CopyTo(buffer[6..]);
        return pak;
    }
}
