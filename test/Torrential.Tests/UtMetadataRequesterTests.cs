using System.Buffers;
using System.Text;
using Torrential.Peers;
using Torrential.Torrents;

namespace Torrential.Tests;

public class UtMetadataRequesterTests
{
    private const string Fixture = "./debian-12.0.0-amd64-netinst.iso.torrent";

    [Fact]
    public async Task Fetches_and_validates_metadata_from_a_serving_peer()
    {
        var infoDict = UtMetadataCodecTests.ExtractInfoDictionary(Fixture);
        var expected = TorrentMetadataParser.FromFile(Fixture).InfoHash;

        await using var harness = PeerWireClientHarness.Create();
        var requester = new UtMetadataRequester();
        harness.Client.RegisterExtensionHandler(requester);
        harness.StartProcessing();

        await AdvertiseUtMetadata(harness, peerId: 7, metadataSize: infoDict.Length);
        var serving = ServePieces(harness, peerMessageId: 7, infoDict);

        var fetched = await requester.TryFetchInfoDictionaryAsync(harness.Client, expected);

        Assert.NotNull(fetched);
        Assert.Equal(infoDict, fetched);
        await serving;
    }

    [Fact]
    public async Task Returns_null_when_the_peer_has_not_advertised_metadata_size()
    {
        await using var harness = PeerWireClientHarness.Create();
        var requester = new UtMetadataRequester();
        harness.Client.RegisterExtensionHandler(requester);
        harness.StartProcessing();

        //ut_metadata advertised, but no metadata_size: BEP 9 says we cannot size the piece space
        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 7 });
        await harness.FeedFromPeer(handshake);

        Assert.Null(await requester.TryFetchInfoDictionaryAsync(harness.Client, default));
    }

    [Fact]
    public async Task Returns_null_when_metadata_size_exceeds_the_sanity_cap()
    {
        await using var harness = PeerWireClientHarness.Create();
        var requester = new UtMetadataRequester();
        harness.Client.RegisterExtensionHandler(requester);
        harness.StartProcessing();

        await AdvertiseUtMetadata(harness, peerId: 7, metadataSize: UtMetadata.MaxMetadataSize + 1);

        Assert.Null(await requester.TryFetchInfoDictionaryAsync(harness.Client, default));
    }

    [Fact]
    public async Task Returns_null_when_the_peer_rejects_the_request()
    {
        await using var harness = PeerWireClientHarness.Create();
        var requester = new UtMetadataRequester();
        harness.Client.RegisterExtensionHandler(requester);
        harness.StartProcessing();

        await AdvertiseUtMetadata(harness, peerId: 7, metadataSize: 100_000);

        var responding = Task.Run(async () =>
        {
            await harness.ReadMessageSentToPeer();
            await FeedUtMetadataPayload(harness, "d8:msg_typei2e5:piecei0ee"u8.ToArray());
        });

        Assert.Null(await requester.TryFetchInfoDictionaryAsync(harness.Client, default));
        await responding;
    }

    [Fact]
    public async Task Returns_null_when_the_peer_stalls_past_the_piece_timeout()
    {
        await using var harness = PeerWireClientHarness.Create();
        var requester = new UtMetadataRequester(pieceTimeout: TimeSpan.FromMilliseconds(250));
        harness.Client.RegisterExtensionHandler(requester);
        harness.StartProcessing();

        await AdvertiseUtMetadata(harness, peerId: 7, metadataSize: 100_000);

        //No response at all: the fetch must give up rather than hang
        Assert.Null(await requester.TryFetchInfoDictionaryAsync(harness.Client, default));
    }

    [Fact]
    public async Task Returns_null_when_a_non_final_piece_is_not_a_full_block()
    {
        await using var harness = PeerWireClientHarness.Create();
        var requester = new UtMetadataRequester();
        harness.Client.RegisterExtensionHandler(requester);
        harness.StartProcessing();

        await AdvertiseUtMetadata(harness, peerId: 7, metadataSize: 100_000);

        var responding = Task.Run(async () =>
        {
            await harness.ReadMessageSentToPeer();
            //piece 0 of a 100000-byte metadata MUST be 16KiB; serve a runt
            await FeedDataMessage(harness, piece: 0, totalSize: 100_000, new byte[10]);
        });

        Assert.Null(await requester.TryFetchInfoDictionaryAsync(harness.Client, default));
        await responding;
    }

    [Fact]
    public async Task Returns_null_when_the_assembled_bytes_fail_info_hash_validation()
    {
        var infoDict = UtMetadataCodecTests.ExtractInfoDictionary(Fixture);
        var expected = TorrentMetadataParser.FromFile(Fixture).InfoHash;
        var corrupted = (byte[])infoDict.Clone();
        corrupted[^1] ^= 0xFF;

        await using var harness = PeerWireClientHarness.Create();
        var requester = new UtMetadataRequester();
        harness.Client.RegisterExtensionHandler(requester);
        harness.StartProcessing();

        await AdvertiseUtMetadata(harness, peerId: 7, metadataSize: corrupted.Length);
        var serving = ServePieces(harness, peerMessageId: 7, corrupted);

        Assert.Null(await requester.TryFetchInfoDictionaryAsync(harness.Client, expected));
        await serving;
    }

    [Fact]
    public async Task Moves_to_the_next_peer_when_the_first_fails()
    {
        var infoDict = UtMetadataCodecTests.ExtractInfoDictionary(Fixture);
        var expected = TorrentMetadataParser.FromFile(Fixture).InfoHash;

        await using var rejecting = PeerWireClientHarness.Create();
        var rejectingRequester = new UtMetadataRequester();
        rejecting.Client.RegisterExtensionHandler(rejectingRequester);
        rejecting.StartProcessing();
        await AdvertiseUtMetadata(rejecting, peerId: 5, metadataSize: infoDict.Length);
        var rejectingTask = Task.Run(async () =>
        {
            await rejecting.ReadMessageSentToPeer();
            await FeedUtMetadataPayload(rejecting, "d8:msg_typei2e5:piecei0ee"u8.ToArray());
        });

        await using var serving = PeerWireClientHarness.Create();
        var servingRequester = new UtMetadataRequester();
        serving.Client.RegisterExtensionHandler(servingRequester);
        serving.StartProcessing();
        await AdvertiseUtMetadata(serving, peerId: 7, metadataSize: infoDict.Length);
        var servingTask = ServePieces(serving, peerMessageId: 7, infoDict);

        var metadata = await MetadataExchange.TryFetchFromPeersAsync(expected,
        [
            (rejecting.Client, rejectingRequester),
            (serving.Client, servingRequester)
        ]);

        Assert.NotNull(metadata);
        Assert.Equal(expected, metadata.InfoHash);
        await rejectingTask;
        await servingTask;
    }

    private static async Task AdvertiseUtMetadata(PeerWireClientHarness harness, byte peerId, long metadataSize)
    {
        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = peerId }, metadataSize);
        await harness.FeedFromPeer(handshake);

        var started = DateTimeOffset.UtcNow;
        while (!harness.Client.PeerExtensionProtocol.HandshakeReceived)
        {
            if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(5))
                Assert.Fail("Timed out waiting for extended handshake to apply");
            await Task.Delay(10);
        }
    }

    /// <summary>Fake peer: answers each ut_metadata request with the matching 16KiB piece of <paramref name="infoDict"/>.</summary>
    private static Task ServePieces(PeerWireClientHarness harness, byte peerMessageId, byte[] infoDict) => Task.Run(async () =>
    {
        var pieceCount = (infoDict.Length + UtMetadata.BlockSize - 1) / UtMetadata.BlockSize;
        for (var served = 0; served < pieceCount; served++)
        {
            var message = await harness.ReadMessageSentToPeer();
            Assert.Equal((byte)PeerWireMessageId.Extended, message[0]);
            Assert.Equal(peerMessageId, message[1]); //requests carry the id the fake peer advertised

            Assert.True(UtMetadata.TryParse(new ReadOnlySequence<byte>(message[2..]), out var request));
            Assert.Equal(UtMetadataMessageType.Request, request.Type);

            var offset = request.Piece * UtMetadata.BlockSize;
            var piece = infoDict[offset..Math.Min(offset + UtMetadata.BlockSize, infoDict.Length)];
            await FeedDataMessage(harness, request.Piece, infoDict.Length, piece);
        }
    });

    private static async Task FeedDataMessage(PeerWireClientHarness harness, int piece, long totalSize, byte[] pieceBytes)
    {
        var header = Encoding.ASCII.GetBytes($"d8:msg_typei1e5:piecei{piece}e10:total_sizei{totalSize}ee");
        await FeedUtMetadataPayload(harness, [.. header, .. pieceBytes]);
    }

    private static async Task FeedUtMetadataPayload(PeerWireClientHarness harness, byte[] payload)
    {
        //Incoming extension messages carry the id WE advertised; the first registered handler gets 1
        using var packet = PreparedExtendedMessage.Create(1, payload);
        await harness.FeedFromPeer(packet);
    }
}
