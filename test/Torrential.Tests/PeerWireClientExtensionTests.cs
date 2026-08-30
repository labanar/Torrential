using Microsoft.Extensions.Logging.Abstractions;
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using Torrential.Files;
using Torrential.Peers;
using Torrential.Torrents;
using Torrential.Trackers;

namespace Torrential.Tests;

public class PeerWireClientExtensionTests
{
    [Fact]
    public async Task Extended_handshake_from_peer_populates_extension_state()
    {
        await using var harness = PeerWireClientHarness.Create();
        harness.StartProcessing();

        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 3 }, metadataSize: 31235);
        await harness.FeedFromPeer(handshake);

        await WaitUntil(() => harness.Client.PeerExtensionProtocol.HandshakeReceived);
        Assert.True(harness.Client.PeerExtensionProtocol.TryGetPeerMessageId("ut_metadata", out var id));
        Assert.Equal((byte)3, id);
        Assert.Equal(31235, harness.Client.PeerExtensionProtocol.MetadataSize);
    }

    [Fact]
    public async Task Extended_message_routes_to_registered_handler_by_locally_assigned_id()
    {
        await using var harness = PeerWireClientHarness.Create();
        var handler = new RecordingExtensionHandler("ut_metadata");
        harness.Client.RegisterExtensionHandler(handler);
        harness.StartProcessing();

        //Incoming extended messages carry the id WE advertised; the first registered handler gets id 1
        using var message = PreparedExtendedMessage.Create(1, "d8:msg_typei0e5:piecei0ee"u8);
        await harness.FeedFromPeer(message);

        var payload = await handler.Received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("d8:msg_typei0e5:piecei0ee"u8.ToArray(), payload);
    }

    [Fact]
    public async Task Unknown_extended_message_id_is_ignored_without_dropping_the_connection()
    {
        await using var harness = PeerWireClientHarness.Create();
        harness.StartProcessing();

        using var unknown = PreparedExtendedMessage.Create(9, "junk"u8);
        await harness.FeedFromPeer(unknown);

        //The connection is still processing messages: a subsequent Have lands in the bitfield
        using var have = PreparedPacket.FromPeerPacket(new HaveMessage(5));
        await harness.FeedFromPeer(have);

        await WaitUntil(() => harness.Client.State.PeerBitfield?.HasPiece(5) == true);
    }

    [Fact]
    public async Task Sending_an_extension_message_uses_the_peers_advertised_id()
    {
        await using var harness = PeerWireClientHarness.Create();
        harness.StartProcessing();

        using var handshake = ExtendedHandshake.CreatePacket(new Dictionary<string, byte> { ["ut_metadata"] = 3 });
        await harness.FeedFromPeer(handshake);
        await WaitUntil(() => harness.Client.PeerExtensionProtocol.HandshakeReceived);

        Assert.True(await harness.Client.TrySendExtended("ut_metadata", "d8:msg_typei0e5:piecei0ee"u8.ToArray()));

        var message = await harness.ReadMessageSentToPeer();
        Assert.Equal((byte)PeerWireMessageId.Extended, message[0]);
        Assert.Equal(3, message[1]); //the peer's id for ut_metadata, not ours
        Assert.Equal("d8:msg_typei0e5:piecei0ee"u8.ToArray(), message[2..]);
    }

    [Fact]
    public async Task Sending_an_extension_message_fails_when_the_peer_has_not_advertised_it()
    {
        await using var harness = PeerWireClientHarness.Create();
        harness.StartProcessing();

        Assert.False(await harness.Client.TrySendExtended("ut_metadata", "x"u8.ToArray()));
    }

    [Fact]
    public async Task Extended_handshake_advertises_registered_handlers()
    {
        await using var harness = PeerWireClientHarness.Create();
        harness.Client.RegisterExtensionHandler(new RecordingExtensionHandler("ut_metadata"));
        harness.StartProcessing();

        await harness.Client.SendExtendedHandshake();

        var message = await harness.ReadMessageSentToPeer();
        Assert.Equal((byte)PeerWireMessageId.Extended, message[0]);
        Assert.Equal(0, message[1]); //extended handshake id

        Assert.True(ExtendedHandshake.TryParse(new ReadOnlySequence<byte>(message[2..]), out var parsed));
        Assert.Equal((byte)1, parsed.MessageIds["ut_metadata"]);
    }

    [Fact]
    public void Client_reports_extension_protocol_support_from_the_connection_handshake()
    {
        using var supported = PeerWireClientHarness.Create(peerSupportsExtensionProtocol: true);
        Assert.True(supported.Client.SupportsExtensionProtocol);

        using var unsupported = PeerWireClientHarness.Create(peerSupportsExtensionProtocol: false);
        Assert.False(unsupported.Client.SupportsExtensionProtocol);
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

internal sealed class PeerWireClientHarness : IAsyncDisposable, IDisposable
{
    public PeerWireClient Client { get; }
    private readonly FakePeerWireConnection _connection;
    private Task? _processing;

    private PeerWireClientHarness(PeerWireClient client, FakePeerWireConnection connection)
    {
        Client = client;
        _connection = connection;
    }

    public static PeerWireClientHarness Create(bool peerSupportsExtensionProtocol = true)
    {
        var meta = TorrentMetadataParser.FromFile("./debian-12.0.0-amd64-netinst.iso.torrent");
        return Create(meta, peerSupportsExtensionProtocol);
    }

    public static PeerWireClientHarness Create(TorrentMetadata meta, bool peerSupportsExtensionProtocol = true)
    {
        var cache = new TorrentMetadataCache();
        cache.Add(meta);
        var connection = new FakePeerWireConnection(meta.InfoHash, peerSupportsExtensionProtocol);
        var client = new PeerWireClient(connection, cache, new NoOpBlockSaveService(), NullLogger.Instance, CancellationToken.None);
        return new PeerWireClientHarness(client, connection);
    }

    public void StartProcessing() => _processing = Client.ProcessMessages();

    public async Task FeedFromPeer(PreparedPacket packet)
    {
        _connection.InboundWriter.Write(packet.AsSpan());
        await _connection.InboundWriter.FlushAsync();
    }

    /// <summary>Reads one length-prefixed message the client wrote to the peer; returns id + payload (no length prefix).</summary>
    public async Task<byte[]> ReadMessageSentToPeer()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var collected = new List<byte>();
        while (true)
        {
            var result = await _connection.OutboundReader.ReadAsync(cts.Token);
            foreach (var segment in result.Buffer)
                collected.AddRange(segment.ToArray());
            _connection.OutboundReader.AdvanceTo(result.Buffer.End);

            if (collected.Count >= 4)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(collected.ToArray().AsSpan(0, 4));
                if (collected.Count >= 4 + length)
                    return collected.ToArray()[4..(4 + length)];
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        if (_processing is not null)
            await _processing;
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}

internal sealed class FakePeerWireConnection(InfoHash infoHash, bool peerSupportsExtensionProtocol) : IPeerWireConnection
{
    private readonly Pipe _inbound = new();
    private readonly Pipe _outbound = new();

    public Guid Id { get; } = Guid.NewGuid();
    public PeerInfo PeerInfo { get; } = new() { Ip = IPAddress.Loopback, Port = 6881 };
    public PeerId? PeerId { get; private set; } = new PeerId(1, 2, 3);
    public PipeReader Reader => _inbound.Reader;
    public PipeWriter Writer => _outbound.Writer;
    public InfoHash InfoHash { get; private set; } = infoHash;
    public PeerExtensions Extensions { get; private set; } = peerSupportsExtensionProtocol
        ? new PeerExtensions(0, 0, 0, 0, 0, 0x10, 0, 0)
        : PeerExtensions.None;
    public DateTimeOffset ConnectionTimestamp { get; } = DateTimeOffset.UtcNow;

    public PipeWriter InboundWriter => _inbound.Writer;
    public PipeReader OutboundReader => _outbound.Reader;

    public void SetInfoHash(InfoHash hash) => InfoHash = hash;
    public void SetPeerId(PeerId peerId) => PeerId = peerId;
    public void SetExtensions(PeerExtensions extensions) => Extensions = extensions;

    public ValueTask DisposeAsync()
    {
        _inbound.Writer.Complete();
        _outbound.Writer.Complete();
        return ValueTask.CompletedTask;
    }
}

internal sealed class RecordingExtensionHandler(string name) : IExtensionMessageHandler
{
    public string Name => name;
    public TaskCompletionSource<byte[]> Received { get; } = new();

    public ValueTask HandleAsync(PeerWireClient client, ReadOnlySequence<byte> payload)
    {
        Received.TrySetResult(payload.ToArray());
        return ValueTask.CompletedTask;
    }
}

internal sealed class NoOpBlockSaveService : IBlockSaveService
{
    public Task SaveBlock(PooledBlock block)
    {
        block.Dispose();
        return Task.CompletedTask;
    }
}
