using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Torrential.Peers;
using Torrential.Torrents;

namespace Torrential.Tests;

public class UtMetadataServingTests
{
    private const string Fixture = "./debian-12.0.0-amd64-netinst.iso.torrent";

    [Fact]
    public void Data_payload_matches_bep9_layout()
    {
        var pieceBytes = new byte[] { 0xCA, 0xFE };
        var payload = UtMetadata.CreateData(piece: 0, totalSize: 31235, pieceBytes);

        //BEP 9: bencoded header dict, then the raw piece bytes outside the bencoding
        Assert.Equal([.. "d8:msg_typei1e5:piecei0e10:total_sizei31235ee"u8, .. pieceBytes], payload);
    }

    [Fact]
    public void Reject_payload_matches_bep9_example()
    {
        Assert.Equal("d8:msg_typei2e5:piecei0ee"u8.ToArray(), UtMetadata.CreateReject(0));
    }

    [Fact]
    public void Torrent_file_parse_captures_the_raw_info_dictionary()
    {
        var meta = TorrentMetadataParser.FromFile(Fixture);

        Assert.NotNull(meta.InfoDictionary);
        Assert.Equal(meta.InfoHash, InfoHash.FromSpan(SHA1.HashData(meta.InfoDictionary)));
    }

    [Fact]
    public void Wire_fetched_metadata_keeps_the_exact_received_bytes()
    {
        var infoDict = UtMetadataCodecTests.ExtractInfoDictionary(Fixture);
        var meta = TorrentMetadataParser.FromInfoDictionary(infoDict);

        Assert.Equal(infoDict, meta.InfoDictionary);
    }

    [Fact]
    public void Info_dictionary_survives_the_json_metadata_roundtrip()
    {
        var meta = TorrentMetadataParser.FromFile(Fixture);

        var roundTripped = JsonSerializer.Deserialize<TorrentMetadata>(JsonSerializer.Serialize(meta));

        Assert.NotNull(roundTripped);
        Assert.Equal(meta.InfoDictionary, roundTripped.InfoDictionary);
    }

    [Fact]
    public void Server_requires_a_validated_info_dictionary()
    {
        var meta = TorrentMetadataParser.FromFile(Fixture);
        Assert.True(UtMetadataServer.TryCreate(meta, out var server));
        Assert.Equal(meta.InfoDictionary!.Length, server!.MetadataSize);

        //Legacy .metadata files carry no raw info dict — nothing to serve
        meta.InfoDictionary = null;
        Assert.False(UtMetadataServer.TryCreate(meta, out _));

        //Bytes that don't hash to the info-hash must never be served
        var corrupt = TorrentMetadataParser.FromFile(Fixture);
        corrupt.InfoDictionary![^1] ^= 0xFF;
        Assert.False(UtMetadataServer.TryCreate(corrupt, out _));
    }

    [Fact]
    public async Task Server_answers_requests_with_the_matching_piece()
    {
        var meta = TorrentMetadataParser.FromFile(Fixture);
        var infoDict = meta.InfoDictionary!;
        var lastPiece = (infoDict.Length - 1) / UtMetadata.BlockSize;
        Assert.True(lastPiece > 0); //fixture info dict spans multiple pieces

        await using var harness = await CreateServingHarness(meta);

        //First piece: a full 16KiB block
        await RequestPiece(harness, 0);
        var first = await ReadUtMetadataResponse(harness);
        Assert.Equal(UtMetadataMessageType.Data, first.Type);
        Assert.Equal(0, first.Piece);
        Assert.Equal(infoDict.Length, first.TotalSize);
        Assert.Equal(infoDict[..UtMetadata.BlockSize], first.Data);

        //Last piece: the remainder
        await RequestPiece(harness, lastPiece);
        var last = await ReadUtMetadataResponse(harness);
        Assert.Equal(UtMetadataMessageType.Data, last.Type);
        Assert.Equal(lastPiece, last.Piece);
        Assert.Equal(infoDict[(lastPiece * UtMetadata.BlockSize)..], last.Data);
    }

    [Fact]
    public async Task Server_rejects_out_of_range_piece_requests()
    {
        var meta = TorrentMetadataParser.FromFile(Fixture);
        var pieceCount = (meta.InfoDictionary!.Length + UtMetadata.BlockSize - 1) / UtMetadata.BlockSize;

        await using var harness = await CreateServingHarness(meta);

        await RequestPiece(harness, pieceCount);
        var response = await ReadUtMetadataResponse(harness);
        Assert.Equal(UtMetadataMessageType.Reject, response.Type);
        Assert.Equal(pieceCount, response.Piece);
    }

    [Fact]
    public async Task Server_rejects_after_serving_twice_the_metadata_size()
    {
        var meta = TorrentMetadataParser.FromFile(Fixture);
        var size = meta.InfoDictionary!.Length;

        await using var harness = await CreateServingHarness(meta);

        //BEP 9 sanctions flood control: a couple of copies per peer is plenty
        var allowedServes = (int)Math.Ceiling(2.0 * size / UtMetadata.BlockSize);
        for (var i = 0; i < allowedServes; i++)
        {
            await RequestPiece(harness, 0);
            Assert.Equal(UtMetadataMessageType.Data, (await ReadUtMetadataResponse(harness)).Type);
        }

        await RequestPiece(harness, 0);
        Assert.Equal(UtMetadataMessageType.Reject, (await ReadUtMetadataResponse(harness)).Type);
    }

    private static async Task<PeerWireClientHarness> CreateServingHarness(TorrentMetadata meta)
    {
        Assert.True(UtMetadataServer.TryCreate(meta, out var server));
        var harness = PeerWireClientHarness.Create();
        harness.Client.RegisterExtensionHandler(server!);
        harness.StartProcessing();

        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 7 });
        await harness.FeedFromPeer(handshake);
        return harness;
    }

    private static async Task RequestPiece(PeerWireClientHarness harness, int piece)
    {
        using var request = PreparedExtendedMessage.Create(1, UtMetadata.CreateRequest(piece));
        await harness.FeedFromPeer(request);
    }

    private static async Task<UtMetadataMessage> ReadUtMetadataResponse(PeerWireClientHarness harness)
    {
        var message = await harness.ReadMessageSentToPeer();
        Assert.Equal((byte)PeerWireMessageId.Extended, message[0]);
        Assert.Equal(7, message[1]); //sent with the peer's advertised id
        Assert.True(UtMetadata.TryParse(new ReadOnlySequence<byte>(message[2..]), out var parsed));
        return parsed;
    }

    [Fact]
    public async Task Requester_rejects_metadata_requests_while_still_fetching()
    {
        //BEP 9: peers that do not have the entire metadata MUST respond with a reject
        await using var harness = PeerWireClientHarness.Create();
        harness.Client.RegisterExtensionHandler(new UtMetadataRequester());
        harness.StartProcessing();

        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 7 });
        await harness.FeedFromPeer(handshake);

        using var request = PreparedExtendedMessage.Create(1, UtMetadata.CreateRequest(2));
        await harness.FeedFromPeer(request);

        var message = await harness.ReadMessageSentToPeer();
        Assert.Equal((byte)PeerWireMessageId.Extended, message[0]);
        Assert.Equal(7, message[1]);
        Assert.Equal(UtMetadata.CreateReject(2), message[2..]);
    }
}
