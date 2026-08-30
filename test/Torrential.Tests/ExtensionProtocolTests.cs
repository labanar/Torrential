using Torrential.Peers;

namespace Torrential.Tests;

public class ExtensionProtocolTests
{
    [Fact]
    public void Handshake_advertises_extension_protocol_in_reserved_bytes()
    {
        Span<byte> infoHash = stackalloc byte[20];
        Span<byte> peerId = stackalloc byte[20];
        infoHash.Fill(0xAA);
        peerId.Fill(0xBB);

        HandshakeData handshake = HandshakeData.Create(infoHash, peerId);
        Span<byte> data = handshake;

        //BEP 10: support is advertised via (reserved_byte[5] & 0x10); reserved bytes sit at offset 20..27
        Assert.Equal(0x10, data[25]);

        //No other reserved bits are claimed
        Assert.Equal(0, data[20]);
        Assert.Equal(0, data[21]);
        Assert.Equal(0, data[22]);
        Assert.Equal(0, data[23]);
        Assert.Equal(0, data[24]);
        Assert.Equal(0, data[26]);
        Assert.Equal(0, data[27]);
    }

    [Fact]
    public void Extended_handshake_packet_carries_m_dictionary_as_bencoded_id20_message()
    {
        //BEP 9 example: {'m': {'ut_metadata': 3}} advertised with our locally-chosen id
        using var pak = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 3 });
        var span = pak.AsSpan();

        var expectedPayload = "d1:md11:ut_metadatai3eee"u8;
        Assert.Equal(4 + 2 + expectedPayload.Length, span.Length);
        Assert.Equal(2 + expectedPayload.Length, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(span));
        Assert.Equal(20, span[4]); //bt message id: extended
        Assert.Equal(0, span[5]);  //extended message id: handshake
        Assert.True(span[6..].SequenceEqual(expectedPayload));
    }

    [Fact]
    public void Extended_handshake_packet_includes_metadata_size_when_provided()
    {
        using var pak = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 3 }, metadataSize: 31235);
        var span = pak.AsSpan();

        //BEP 9's example handshake payload
        var expectedPayload = "d1:md11:ut_metadatai3ee13:metadata_sizei31235ee"u8;
        Assert.True(span[6..].SequenceEqual(expectedPayload));
    }

    [Fact]
    public void Extended_handshake_parses_message_ids_and_metadata_size()
    {
        var payload = new System.Buffers.ReadOnlySequence<byte>("d1:md11:ut_metadatai3ee13:metadata_sizei31235ee"u8.ToArray());

        Assert.True(ExtendedHandshake.TryParse(payload, out var parsed));
        Assert.Equal((byte)3, parsed.MessageIds["ut_metadata"]);
        Assert.Equal(31235, parsed.MetadataSize);
    }

    [Fact]
    public void Extended_handshake_ignores_unknown_keys_and_extensions()
    {
        var payload = new System.Buffers.ReadOnlySequence<byte>("d1:md11:ut_metadatai3e6:ut_pexi1ee1:pi6881e1:v4:Test6:custom3:abce"u8.ToArray());

        Assert.True(ExtendedHandshake.TryParse(payload, out var parsed));
        Assert.Equal((byte)3, parsed.MessageIds["ut_metadata"]);
        Assert.Equal((byte)1, parsed.MessageIds["ut_pex"]);
        Assert.Null(parsed.MetadataSize);
    }

    [Fact]
    public void Extended_handshake_rejects_malformed_payload()
    {
        var payload = new System.Buffers.ReadOnlySequence<byte>("not bencode"u8.ToArray());
        Assert.False(ExtendedHandshake.TryParse(payload, out _));
    }

    [Fact]
    public void Extension_state_tracks_peer_ids_and_treats_zero_as_disabled()
    {
        var state = new ExtensionProtocolState();
        Assert.False(state.HandshakeReceived);
        Assert.False(state.TryGetPeerMessageId("ut_metadata", out _));

        ExtendedHandshake.TryParse(new System.Buffers.ReadOnlySequence<byte>("d1:md11:ut_metadatai3ee13:metadata_sizei31235ee"u8.ToArray()), out var first);
        state.ApplyHandshake(first);

        Assert.True(state.HandshakeReceived);
        Assert.True(state.TryGetPeerMessageId("ut_metadata", out var id));
        Assert.Equal((byte)3, id);
        Assert.Equal(31235, state.MetadataSize);

        //BEP 10: a re-sent handshake merges; setting an id to zero disables the extension
        ExtendedHandshake.TryParse(new System.Buffers.ReadOnlySequence<byte>("d1:md11:ut_metadatai0e6:ut_pexi2eee"u8.ToArray()), out var second);
        state.ApplyHandshake(second);

        Assert.False(state.TryGetPeerMessageId("ut_metadata", out _));
        Assert.True(state.TryGetPeerMessageId("ut_pex", out var pexId));
        Assert.Equal((byte)2, pexId);
        Assert.Equal(31235, state.MetadataSize); //unchanged when the re-handshake omits it
    }

    [Fact]
    public void PeerExtensions_reports_extension_protocol_support_from_reserved_byte_5()
    {
        var supported = new PeerExtensions(0, 0, 0, 0, 0, 0x10, 0, 0);
        var unsupported = PeerExtensions.None;
        var otherBits = new PeerExtensions(0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xEF, 0xFF, 0xFF);

        Assert.True(supported.SupportsExtensionProtocol);
        Assert.False(unsupported.SupportsExtensionProtocol);
        Assert.False(otherBits.SupportsExtensionProtocol);
    }
}
