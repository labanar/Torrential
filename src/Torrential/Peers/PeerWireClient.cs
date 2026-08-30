using Microsoft.Extensions.Logging;
using System.Buffers;
using System.IO.Pipelines;
using System.Threading.Channels;
using Torrential.Files;
using Torrential.Torrents;
using Torrential.Trackers;

namespace Torrential.Peers;

public sealed class PeerWireState
{
    public DateTimeOffset LastChokedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool AmChoked { get; set; } = true;
    public bool PeerChoked { get; set; } = true;
    public bool AmInterested { get; set; } = false;
    public bool PeerInterested { get; set; } = false;
    public Bitfield? PeerBitfield { get; set; } = null;
    public DateTimeOffset PeerLastInterestedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed class PeerWireClient : IAsyncDisposable
{
    private const int DEFAULT_BLOCK_SIZE = 16384;
    private readonly PeerWireState _state;
    private readonly CancellationTokenSource _cts;
    private readonly IPeerWireConnection _connection;
    private readonly ILogger _logger;

    public PeerInfo PeerInfo => _connection.PeerInfo;


    private readonly Channel<PreparedPacket> OUTBOUND_MESSAGES = Channel.CreateBounded<PreparedPacket>(new BoundedChannelOptions(10)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
    });

    private readonly Channel<PooledBlock> INBOUND_BLOCK_CHANNEL = Channel.CreateBounded<PooledBlock>(new BoundedChannelOptions(10)
    {
        SingleReader = false,
        SingleWriter = true
    });

    public readonly Channel<PieceRequestMessage> PeerPeieceRequests = Channel.CreateBounded<PieceRequestMessage>(new BoundedChannelOptions(5)
    {
        SingleReader = false,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait
    });

    private TorrentMetadata _meta;
    private InfoHash _infoHash;
    private IBlockSaveService _blockSaveService;

    //BEP 10: the ids we advertise in our m dictionary; incoming extended messages carry these
    private readonly Dictionary<string, byte> _localExtensionIds = [];
    private readonly Dictionary<byte, IExtensionMessageHandler> _extensionHandlers = [];

    public ExtensionProtocolState PeerExtensionProtocol { get; } = new();
    public bool SupportsExtensionProtocol => _connection.Extensions.SupportsExtensionProtocol;

    public PeerWireState State => _state;

    public long BytesUploaded { get; private set; }
    public long BytesDownloaded { get; private set; }
    public PeerId PeerId { get; private set; }

    public DateTimeOffset LastMessageTimestamp { get; private set; }

    /// <summary>
    /// Optional callback invoked when the peer sends a Have message for a piece.
    /// Used by PeerSwarm to update piece availability counters.
    /// Set once after construction, before ProcessMessages is called.
    /// </summary>
    public Action<int>? OnPeerHave { get; set; }

    public PeerWireClient(IPeerWireConnection connection, TorrentMetadataCache metaCache, IBlockSaveService blockSaveService, ILogger logger, CancellationToken torrentStoppingToken)
    {
        if (!connection.PeerId.HasValue)
            throw new ArgumentException("Peer Id must be set", nameof(connection));

        if (!metaCache.TryGet(connection.InfoHash, out _meta))
            throw new ArgumentException("Peer Id must be set", nameof(connection));

        LastMessageTimestamp = connection.ConnectionTimestamp;
        PeerId = connection.PeerId.Value;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(torrentStoppingToken);
        _state = new PeerWireState();

        _connection = connection;
        _blockSaveService = blockSaveService;
        _logger = logger;
        _infoHash = connection.InfoHash;
        _state.PeerBitfield = new Bitfield(_meta.NumberOfPieces);
    }


    public async Task ProcessMessages()
    {
        var readerTask = ProcessReads(_cts.Token);
        var writeTask = ProcessWrites(_cts.Token);
        var savingTask = ProcessInboundBlocks(_cts.Token);

        try
        {
            await Task.WhenAll(readerTask, writeTask, savingTask);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing peer connection {PeerId}", PeerId);
        }


        OUTBOUND_MESSAGES.Writer.Complete();
        INBOUND_BLOCK_CHANNEL.Writer.Complete();
        PeerPeieceRequests.Writer.Complete();

        //Clear out any disposables stuck in the channels
        await foreach (var pak in OUTBOUND_MESSAGES.Reader.ReadAllAsync())
            pak.Dispose();

        await foreach (var pak in INBOUND_BLOCK_CHANNEL.Reader.ReadAllAsync())
            pak.Dispose();

        await foreach (var _ in PeerPeieceRequests.Reader.ReadAllAsync()) ;
    }

    private async Task ProcessWrites(CancellationToken cancellationToken)
    {
        try
        {

            await foreach (var pak in OUTBOUND_MESSAGES.Reader.ReadAllAsync(cancellationToken))
            {
                using (pak)
                {
                    try
                    {
                        _connection.Writer.Write(pak.AsSpan());
                        await _connection.Writer.FlushAsync(cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError("Failed to write message to {PeerId} - ending peer connection write processor", PeerId);
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing writes");
        }

        _logger.LogInformation("Ending peer connection write processor");

    }

    private async Task ProcessInboundBlocks(CancellationToken cancellationToken)
    {
        await foreach (var block in INBOUND_BLOCK_CHANNEL.Reader.ReadAllAsync(cancellationToken))
            await _blockSaveService.SaveBlock(block);

        _logger.LogInformation("Ending peer connection block processor");
    }

    private async Task ProcessReads(CancellationToken cancellationToken)
    {
        //TODO - enforce global and peer rate limits here
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                ReadResult result = await _connection.Reader.ReadAsync(cancellationToken);
                ReadOnlySequence<byte> buffer = result.Buffer;

                while (TryReadMessage(ref buffer, out var messageSize, out var messageId, out ReadOnlySequence<byte> payload))
                {
                    if (messageSize < 0)
                    {
                        _logger.LogError("Peer sent invalid message size: {MessageSize} - disconnecting", messageSize);
                        return;
                    }

                    if (!await ProcessAsync(messageSize, messageId, payload))
                    {
                        _logger.LogInformation("Failed to process message {MessageId} {MessageSize} - ending peer connection read processor", messageId, messageSize);
                        return;
                    }
                }

                // Tell the PipeReader how much of the buffer has been consumed.
                _connection.Reader.AdvanceTo(buffer.Start, buffer.End);

                // Stop reading if there's no more data coming.
                if (result.IsCompleted)
                {
                    _logger.LogWarning("No further data from peer");
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading from peer");
                return;
            }
        }

        _logger.LogInformation("Ending peer connection read processor");
    }

    private bool TryReadMessage(ref ReadOnlySequence<byte> buffer, out int messageSize, out byte messageId, out ReadOnlySequence<byte> payload)
    {
        payload = default;
        messageId = 0;
        messageSize = 0;

        //Make sure that we have at least 4 bytes
        //4 for the message size (32-bit) unsigned int
        if (buffer.Length < 4)
            return false;

        var sequenceReader = new SequenceReader<byte>(buffer);
        if (!sequenceReader.TryReadBigEndian(out messageSize))
        {
            _logger.LogError("Could not read msg size");
            return false;
        }

        if (messageSize == 0)
        {
            _logger.LogDebug("Keep alive recieved, return true");
            buffer = buffer.Slice(4);
            return true;
        }

        //Per BEP 3: length is a 4-byte big-endian unsigned integer.
        //A negative value when read as signed int means corrupt/malicious data.
        //Return true so the caller can inspect messageSize and disconnect.
        if (messageSize < 0)
        {
            buffer = buffer.Slice(4);
            return true;
        }

        //Ensure the buffer contains the complete message before parsing
        if (sequenceReader.Remaining < messageSize)
            return false;

        sequenceReader.TryRead(out messageId);

        if (messageSize == 1)
        {
            _logger.LogDebug("Received payloadless message");
            buffer = buffer.Slice(5);
            return true;
        }
        else if (!sequenceReader.TryReadExact(messageSize - 1, out payload))
        {
            return false;
        }

        buffer = buffer.Slice(payload.End);
        return true;
    }

    private async ValueTask<bool> ProcessAsync(int messageSize, byte messageId, ReadOnlySequence<byte> payload)
    {
        //Discard keep alive messages
        if (messageId == 0 && messageSize == 0)
        {
            LastMessageTimestamp = DateTimeOffset.UtcNow;
            return true;
        }


        //Certain messages can be processed immediately, so we'll handle those upfront
        bool handled;
        switch ((PeerWireMessageId)messageId)
        {
            case PeerWireMessageId.Choke:
                HandleChoke();
                handled = true;
                break;
            case PeerWireMessageId.Unchoke:
                HandleUnchoke();
                handled = true;
                break;
            case PeerWireMessageId.Interested:
                HandleInterested();
                handled = true;
                break;
            case PeerWireMessageId.NotInterested:
                HandleNotInterested();
                handled = true;
                break;
            case PeerWireMessageId.Bitfield:
                HandleBitfield(payload);
                handled = true;
                break;
            case PeerWireMessageId.Have:
                HandleHave(payload);
                handled = true;
                break;
            case PeerWireMessageId.Piece:
                handled = await HandlePieceAsync(payload, messageSize - 9);
                break;
            case PeerWireMessageId.Request:
                handled = await HandleRequestAsync(payload);
                break;
            case PeerWireMessageId.Cancel:
                handled = HandleCancel(payload);
                break;
            case PeerWireMessageId.Extended:
                handled = await HandleExtendedAsync(payload);
                break;
            default:
                _logger.LogWarning("Unhandled message type {MessageType}", messageId);
                handled = true;
                break;
        }

        LastMessageTimestamp = DateTimeOffset.UtcNow;
        return handled;
    }

    //These methods modify peer wire state and can be called from the main loop
    private bool HandleChoke()
    {
        _state.AmChoked = true;
        _state.LastChokedAt = DateTime.UtcNow;
        return true;
    }
    private bool HandleUnchoke()
    {
        _state.AmChoked = false;
        return true;
    }
    private bool HandleInterested()
    {
        _state.PeerInterested = true;
        _state.PeerLastInterestedAt = DateTime.UtcNow;
        return true;
    }
    private bool HandleNotInterested()
    {
        _state.PeerInterested = false;
        return true;
    }
    private bool HandleHave(ReadOnlySequence<byte> payload)
    {
        var sequenceReader = new SequenceReader<byte>(payload);
        if (!sequenceReader.TryReadBigEndian(out int index))
            return false;

        //An index beyond the known piece space (always, for a metadata-less magnet stub)
        //must not tear down the connection
        if (_state.PeerBitfield is null || index < 0 || index >= _state.PeerBitfield.NumberOfPieces)
            return true;

        _state.PeerBitfield.MarkHave(index);
        OnPeerHave?.Invoke(index);
        return true;
    }
    private bool HandleBitfield(ReadOnlySequence<byte> payload)
    {
        //Metadata-less (magnet) connections don't know the piece count yet; size the
        //bitfield from the wire so the peer's real bitfield can't kill the read loop
        if (_meta.NumberOfPieces == 0)
        {
            _state.PeerBitfield = new Bitfield(payload);
            return true;
        }

        Span<byte> buffer = stackalloc byte[(int)payload.Length];
        payload.CopyTo(buffer);
        var bitfield = new Bitfield(_meta.NumberOfPieces);
        bitfield.Fill(buffer);
        _state.PeerBitfield = bitfield;
        return true;
    }


    //This should be placed into a request channel and processed sequentially in a separate thread
    private async ValueTask<bool> HandleRequestAsync(ReadOnlySequence<byte> payload)
    {
        var pieceRequest = PieceRequestMessage.FromReadOnlySequence(payload);
        await PeerPeieceRequests.Writer.WriteAsync(pieceRequest);
        return true;
    }

    private async ValueTask<bool> HandlePieceAsync(ReadOnlySequence<byte> payload, int chunkSize)
    {
        var block = PooledBlock.FromReadOnlySequence(payload, chunkSize, _infoHash);
        await INBOUND_BLOCK_CHANNEL.Writer.WriteAsync(block, _cts.Token);
        BytesDownloaded += block.Buffer.Length;
        return true;
    }

    private bool HandleCancel(ReadOnlySequence<byte> payload)
    {
        var sequenceReader = new SequenceReader<byte>(payload);
        if (!sequenceReader.TryReadBigEndian(out int index))
            return false;
        if (!sequenceReader.TryReadBigEndian(out int begin))
            return false;
        if (!sequenceReader.TryReadBigEndian(out int length))
            return false;

        return true;
    }

    private async ValueTask<bool> HandleExtendedAsync(ReadOnlySequence<byte> payload)
    {
        var reader = new SequenceReader<byte>(payload);
        if (!reader.TryRead(out var extendedMessageId))
            return true;

        var body = payload.Slice(1);

        if (extendedMessageId == ExtendedHandshake.MessageId)
        {
            if (ExtendedHandshake.TryParse(body, out var parsed))
                PeerExtensionProtocol.ApplyHandshake(parsed);
            else
                _logger.LogWarning("Ignoring malformed extended handshake from {PeerId}", PeerId);
            return true;
        }

        if (_extensionHandlers.TryGetValue(extendedMessageId, out var handler))
        {
            await handler.HandleAsync(this, body);
            return true;
        }

        _logger.LogDebug("Ignoring extended message with unknown id {ExtendedMessageId}", extendedMessageId);
        return true;
    }

    private bool HandlePort(ReadOnlySequence<byte> payload)
    {
        var reader = new SequenceReader<byte>(payload);
        if (!reader.TryReadBigEndian(out short port))
        {
            _logger.LogError("Error reading piece index value");
            return false;
        }
        return true;
    }


    public async Task SendBitfield(IBitfield bitfield) =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new BitfieldMessage(bitfield)), _cts.Token);
    public async Task SendIntereted() =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new InterestedMessage()), _cts.Token);
    public async Task SendNotInterested() =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new NotInterestedMessage()), _cts.Token);
    public async Task SendChoke() =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new ChokeMessage()), _cts.Token);
    public async Task SendUnchoke() =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new UnchokeMessage()), _cts.Token);
    public async Task SendHave(int pieceIndex) =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new HaveMessage(pieceIndex)), _cts.Token);
    public async Task SendPieceRequest(int pieceIndex, int begin, int length = DEFAULT_BLOCK_SIZE) =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new PieceRequestMessage(pieceIndex, begin, length)), _cts.Token);

    public async Task SendPiece(PreparedPacket pak)
    {
        await OUTBOUND_MESSAGES.Writer.WriteAsync(pak, _cts.Token);
        BytesUploaded += pak.Size - 13;
    }

    /// <summary>
    /// Registers a BEP 10 extension handler, assigning it the next local message id.
    /// Register before ProcessMessages runs; the ids are advertised via SendExtendedHandshake.
    /// </summary>
    public void RegisterExtensionHandler(IExtensionMessageHandler handler)
    {
        var localId = (byte)(_extensionHandlers.Count + 1);
        _localExtensionIds[handler.Name] = localId;
        _extensionHandlers[localId] = handler;
    }

    public async Task SendExtendedHandshake(long? metadataSize = null) =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(ExtendedHandshake.CreatePacket(_localExtensionIds, metadataSize), _cts.Token);

    /// <summary>
    /// Sends an extension message using the id the peer advertised for the extension.
    /// Returns false when the peer hasn't advertised (or has disabled) the extension.
    /// </summary>
    public async ValueTask<bool> TrySendExtended(string extensionName, ReadOnlyMemory<byte> payload)
    {
        if (!PeerExtensionProtocol.TryGetPeerMessageId(extensionName, out var peerMessageId))
            return false;

        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedExtendedMessage.Create(peerMessageId, payload.Span), _cts.Token);
        return true;
    }

    public async Task SendCancel(int pieceIndex, int begin, int length) =>
        await OUTBOUND_MESSAGES.Writer.WriteAsync(PreparedPacket.FromPeerPacket(new CancelMessage(pieceIndex, begin, length)), _cts.Token);


    public async ValueTask DisposeAsync()
    {
        _logger.LogDebug("Disposing peer client {PeerId}", PeerId);
        _cts.Cancel();
        await _connection.DisposeAsync();
    }
}

public sealed class PreparedPacket : IDisposable
{
    private readonly ArrayPool<byte> _pool;
    private readonly byte[] _buffer;
    public readonly int Size;

    public PreparedPacket(int size)
    {
        _pool = ArrayPool<byte>.Shared;
        _buffer = _pool.Rent(size);
        Size = size;
    }

    public PreparedPacket(ArrayPool<byte> pool, int size)
    {
        _pool = pool;
        _buffer = pool.Rent(size);
        Size = size;
    }

    public ReadOnlySpan<byte> PacketData => _buffer.AsSpan()[..Size];

    public static PreparedPacket FromPeerPacket<T>(T packet) where T : IPeerPacket<T>, allows ref struct
    {
        var preparedPacket = new PreparedPacket(packet.MessageSize + 4);
        T.WritePacket(preparedPacket.AsSpan(), packet);
        return preparedPacket;
    }

    public void Dispose()
    {
        _pool.Return(_buffer);
    }

    public Span<byte> AsSpan() => _buffer.AsSpan()[..Size];
}
