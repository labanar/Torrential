using Microsoft.Extensions.Logging.Abstractions;
using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Torrential.Peers;
using Torrential.Torrents;

namespace Torrential.Tests;

/// <summary>
/// Drives MagnetMetadataFetchService's per-connection fetch seam against a fake peer that
/// serves the debian fixture's info dictionary over the real extension-protocol wire format.
/// The announce/dial loop around it is I/O glue covered by the E2E ticket.
/// </summary>
public class MagnetMetadataFetchTests
{
    private const string Fixture = "./debian-12.0.0-amd64-netinst.iso.torrent";

    private static (MagnetMetadataFetchService.FetchSession Session, TorrentMetadataCache StubCache, FakePeerWireConnection Connection) Setup(InfoHash infoHash, bool peerSupportsExtensions = true)
    {
        Assert.True(MagnetLink.TryParse($"magnet:?xt=urn:btih:{infoHash.AsString()}&dn=fixture", out var magnet, out _));
        var session = new MagnetMetadataFetchService.FetchSession(magnet!);
        var stubCache = new TorrentMetadataCache();
        stubCache.Add(magnet!.CreateStubMetadata());
        var connection = new FakePeerWireConnection(infoHash, peerSupportsExtensions);
        return (session, stubCache, connection);
    }

    private static Task<TorrentMetadata?> Fetch(MagnetMetadataFetchService.FetchSession session, TorrentMetadataCache stubCache, FakePeerWireConnection connection, CancellationToken ct = default) =>
        MagnetMetadataFetchService.TryFetchFromConnection(session, stubCache, connection, new NoOpBlockSaveService(), NullLogger.Instance, ct);

    [Fact]
    public async Task Fetches_metadata_from_a_serving_peer_and_yields_the_torrent_file_result()
    {
        var expected = TorrentMetadataParser.FromFile(Fixture);
        var infoDict = UtMetadataCodecTests.ExtractInfoDictionary(Fixture);
        var (session, stubCache, connection) = Setup(expected.InfoHash);

        var fetchTask = Fetch(session, stubCache, connection);
        var serving = ServeAsFakePeer(connection, infoDict);

        var metadata = await fetchTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(metadata);
        Assert.Equal(expected.InfoHash, metadata!.InfoHash);
        Assert.Equal(expected.Name, metadata.Name);
        Assert.Equal(expected.TotalSize, metadata.TotalSize);
        Assert.NotNull(metadata.InfoDictionary); //serving side works from day one
        Assert.All(metadata.Files, f => Assert.True(f.IsSelected));
        Assert.Empty(session.ActivePeers); //fetch connections are torn down either way
        await serving;
    }

    [Fact]
    public async Task Returns_null_when_the_peer_does_not_support_the_extension_protocol()
    {
        var expected = TorrentMetadataParser.FromFile(Fixture);
        var (session, stubCache, connection) = Setup(expected.InfoHash, peerSupportsExtensions: false);

        Assert.Null(await Fetch(session, stubCache, connection));
    }

    [Fact]
    public async Task Returns_null_when_the_peer_never_sends_an_extended_handshake()
    {
        var expected = TorrentMetadataParser.FromFile(Fixture);
        var (session, stubCache, connection) = Setup(expected.InfoHash);

        //Nothing fed from the peer at all: the wait must give up, not hang.
        //(The 10s extended-handshake timeout governs; give it room.)
        var metadata = await Fetch(session, stubCache, connection).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(metadata);
        Assert.Empty(session.ActivePeers);
    }

    [Fact]
    public async Task Returns_null_when_served_bytes_fail_info_hash_validation()
    {
        var expected = TorrentMetadataParser.FromFile(Fixture);
        var infoDict = UtMetadataCodecTests.ExtractInfoDictionary(Fixture);
        infoDict[^1] ^= 0xFF;
        var (session, stubCache, connection) = Setup(expected.InfoHash);

        var fetchTask = Fetch(session, stubCache, connection);
        var serving = ServeAsFakePeer(connection, infoDict);

        Assert.Null(await fetchTask.WaitAsync(TimeSpan.FromSeconds(10)));
        await serving;
    }

    /// <summary>
    /// Fake peer: advertises ut_metadata with metadata_size, then answers each request with
    /// the matching 16KiB piece. Ignores the client's own extended handshake.
    /// </summary>
    private static Task ServeAsFakePeer(FakePeerWireConnection connection, byte[] infoDict) => Task.Run(async () =>
    {
        using (var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 7 }, infoDict.Length))
        {
            connection.InboundWriter.Write(handshake.AsSpan());
            await connection.InboundWriter.FlushAsync();
        }

        var pieceCount = (infoDict.Length + UtMetadata.BlockSize - 1) / UtMetadata.BlockSize;
        var served = 0;
        var buffered = new List<byte>();
        while (served < pieceCount)
        {
            var message = await ReadMessageFromClient(connection, buffered);
            if (message[0] != (byte)PeerWireMessageId.Extended || message[1] == 0)
                continue; //the client's extended handshake (or unrelated traffic)

            Assert.True(UtMetadata.TryParse(new ReadOnlySequence<byte>(message[2..]), out var request));
            if (request.Type != UtMetadataMessageType.Request)
                continue;

            var offset = request.Piece * UtMetadata.BlockSize;
            var piece = infoDict[offset..Math.Min(offset + UtMetadata.BlockSize, infoDict.Length)];
            var header = Encoding.ASCII.GetBytes($"d8:msg_typei1e5:piecei{request.Piece}e10:total_sizei{infoDict.Length}ee");

            //Incoming extension messages carry the id WE (the client) advertised; its first handler gets 1
            using var packet = PreparedExtendedMessage.Create(1, [.. header, .. piece]);
            connection.InboundWriter.Write(packet.AsSpan());
            await connection.InboundWriter.FlushAsync();
            served++;
        }
    });

    /// <summary>Reads one length-prefixed message, keeping any surplus bytes in <paramref name="buffered"/> for the next call.</summary>
    private static async Task<byte[]> ReadMessageFromClient(FakePeerWireConnection connection, List<byte> buffered)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            if (buffered.Count >= 4)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(buffered.ToArray().AsSpan(0, 4));
                if (buffered.Count >= 4 + length)
                {
                    var message = buffered.ToArray()[4..(4 + length)];
                    buffered.RemoveRange(0, 4 + length);
                    return message;
                }
            }

            var result = await connection.OutboundReader.ReadAsync(cts.Token);
            foreach (var segment in result.Buffer)
                buffered.AddRange(segment.ToArray());
            connection.OutboundReader.AdvanceTo(result.Buffer.End);
        }
    }
}
