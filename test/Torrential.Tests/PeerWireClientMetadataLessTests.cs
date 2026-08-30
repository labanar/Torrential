using Torrential.Peers;
using Torrential.Torrents;

namespace Torrential.Tests;

/// <summary>
/// A magnet-added torrent has no metadata yet, so its PeerWireClient runs with a zero-piece
/// stub. Real peers still send their (correctly sized) bitfield and have messages right after
/// the handshake; neither may kill the read loop, or metadata exchange can never happen.
/// </summary>
public class PeerWireClientMetadataLessTests
{
    private const string Magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=pending";

    private static TorrentMetadata StubMeta()
    {
        Assert.True(MagnetLink.TryParse(Magnet, out var link, out _));
        return link!.CreateStubMetadata();
    }

    [Fact]
    public void Stub_metadata_carries_the_magnet_identity()
    {
        var meta = StubMeta();
        Assert.Equal(InfoHash.FromHexString("0123456789abcdef0123456789abcdef01234567"), meta.InfoHash);
        Assert.Equal("pending", meta.Name);
        Assert.Equal(0, meta.NumberOfPieces);
        Assert.Empty(meta.Files);
    }

    [Fact]
    public async Task Peer_bitfield_is_sized_from_the_wire_when_piece_count_is_unknown()
    {
        await using var harness = PeerWireClientHarness.Create(StubMeta());
        harness.StartProcessing();

        using var bitfield = new Bitfield(new byte[] { 0xFF, 0xFF, 0xF0 }.AsSpan());
        using var packet = PreparedPacket.FromPeerPacket(new BitfieldMessage(bitfield));
        await harness.FeedFromPeer(packet);

        await WaitUntil(() => harness.Client.State.PeerBitfield != null);
        Assert.Equal(24, harness.Client.State.PeerBitfield!.NumberOfPieces);
        Assert.True(harness.Client.State.PeerBitfield.HasPiece(0));
    }

    [Fact]
    public async Task Bitfield_then_extended_handshake_still_reaches_extension_state()
    {
        await using var harness = PeerWireClientHarness.Create(StubMeta());
        harness.StartProcessing();

        using var bitfield = new Bitfield(new byte[64].AsSpan());
        using var packet = PreparedPacket.FromPeerPacket(new BitfieldMessage(bitfield));
        await harness.FeedFromPeer(packet);

        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 3 }, metadataSize: 12345);
        await harness.FeedFromPeer(handshake);

        await WaitUntil(() => harness.Client.PeerExtensionProtocol.HandshakeReceived);
        Assert.Equal(12345, harness.Client.PeerExtensionProtocol.MetadataSize);
    }

    [Fact]
    public async Task Out_of_range_have_is_ignored_without_dropping_the_connection()
    {
        await using var harness = PeerWireClientHarness.Create(StubMeta());
        harness.StartProcessing();

        using var have = PreparedPacket.FromPeerPacket(new HaveMessage(1_000));
        await harness.FeedFromPeer(have);

        //The read loop survives: a later extended handshake still lands
        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 3 });
        await harness.FeedFromPeer(handshake);

        await WaitUntil(() => harness.Client.PeerExtensionProtocol.HandshakeReceived);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var started = DateTimeOffset.UtcNow;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(5))
                Assert.Fail("Timed out waiting for condition");
            await Task.Delay(20);
        }
    }
}
