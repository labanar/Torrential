using BencodeNET.Objects;
using BencodeNET.Parsing;
using System.Buffers;
using System.Security.Cryptography;
using System.Threading.Channels;
using Torrential.Torrents;

namespace Torrential.Peers;

public enum UtMetadataMessageType : byte
{
    Request = 0,
    Data = 1,
    Reject = 2
}

public readonly struct UtMetadataMessage
{
    public required UtMetadataMessageType Type { get; init; }
    public required int Piece { get; init; }
    public long? TotalSize { get; init; }
    public byte[] Data { get; init; }
}

/// <summary>
/// BEP 9 ut_metadata wire codec. Metadata (the raw info dictionary) moves in 16KiB pieces;
/// a data message is a bencoded header dict immediately followed by the raw piece bytes.
/// </summary>
public static class UtMetadata
{
    public const string ExtensionName = "ut_metadata";
    public const int BlockSize = 16384;

    //The spec sets no ceiling on metadata_size; cap to avoid a hostile peer sizing our buffer (common practice ~4 MiB)
    public const long MaxMetadataSize = 4 * 1024 * 1024;

    public static byte[] CreateRequest(int piece) =>
        new BDictionary
        {
            ["msg_type"] = new BNumber((int)UtMetadataMessageType.Request),
            ["piece"] = new BNumber(piece)
        }.EncodeAsBytes();

    public static byte[] CreateData(int piece, long totalSize, ReadOnlySpan<byte> pieceBytes)
    {
        var header = new BDictionary
        {
            ["msg_type"] = new BNumber((int)UtMetadataMessageType.Data),
            ["piece"] = new BNumber(piece),
            ["total_size"] = new BNumber(totalSize)
        }.EncodeAsBytes();

        //BEP 9: the raw piece bytes follow the header dict, outside the bencoding
        var payload = new byte[header.Length + pieceBytes.Length];
        header.CopyTo(payload, 0);
        pieceBytes.CopyTo(payload.AsSpan(header.Length));
        return payload;
    }

    public static byte[] CreateReject(int piece) =>
        new BDictionary
        {
            ["msg_type"] = new BNumber((int)UtMetadataMessageType.Reject),
            ["piece"] = new BNumber(piece)
        }.EncodeAsBytes();

    public static bool TryParse(ReadOnlySequence<byte> payload, out UtMetadataMessage message)
    {
        message = default;
        var bytes = payload.ToArray();
        using var stream = new MemoryStream(bytes);

        BDictionary header;
        try
        {
            header = new BencodeParser().Parse<BDictionary>(stream);
        }
        catch
        {
            return false;
        }

        if (header?.Get<BNumber>("msg_type") is not { } msgType || header.Get<BNumber>("piece") is not { } piece)
            return false;

        //Everything after the bencoded header dict is the raw metadata piece (data messages only)
        var trailing = bytes[(int)stream.Position..];

        message = new UtMetadataMessage
        {
            Type = (UtMetadataMessageType)(byte)msgType.Value,
            Piece = (int)piece.Value,
            TotalSize = header.Get<BNumber>("total_size")?.Value,
            Data = trailing
        };
        return true;
    }
}

/// <summary>
/// The requesting side of metadata exchange for a single peer: registered as that peer's
/// ut_metadata handler, it requests the info dictionary piece by piece and validates the
/// assembled bytes against the expected info-hash before trusting them.
/// </summary>
public sealed class UtMetadataRequester : IExtensionMessageHandler
{
    private static readonly TimeSpan DefaultPieceTimeout = TimeSpan.FromSeconds(20);
    private readonly TimeSpan _pieceTimeout;

    private readonly Channel<UtMetadataMessage> _inbox = Channel.CreateBounded<UtMetadataMessage>(new BoundedChannelOptions(16)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });

    public string Name => UtMetadata.ExtensionName;

    public UtMetadataRequester(TimeSpan? pieceTimeout = null)
    {
        _pieceTimeout = pieceTimeout ?? DefaultPieceTimeout;
    }

    public async ValueTask HandleAsync(PeerWireClient client, ReadOnlySequence<byte> payload)
    {
        if (!UtMetadata.TryParse(payload, out var message))
            return;

        if (message.Type == UtMetadataMessageType.Request)
        {
            //BEP 9: peers that do not have the entire metadata MUST reject any metadata request
            await client.TrySendExtended(UtMetadata.ExtensionName, UtMetadata.CreateReject(message.Piece));
            return;
        }

        _inbox.Writer.TryWrite(message);
    }

    /// <summary>
    /// Fetches the full info dictionary from this peer. Returns the validated bytes, or null when
    /// the peer can't serve (no usable metadata_size), rejects, stalls, breaks the piece-size
    /// rules, or the assembled bytes don't hash to <paramref name="expectedInfoHash"/>.
    /// </summary>
    public async Task<byte[]?> TryFetchInfoDictionaryAsync(PeerWireClient client, InfoHash expectedInfoHash, CancellationToken cancellationToken = default)
    {
        var metadataSize = client.PeerExtensionProtocol.MetadataSize;
        if (metadataSize is not > 0 || metadataSize > UtMetadata.MaxMetadataSize)
            return null;

        var size = (int)metadataSize.Value;
        var pieceCount = (size + UtMetadata.BlockSize - 1) / UtMetadata.BlockSize;
        var buffer = new byte[size];

        while (_inbox.Reader.TryRead(out _)) ; //drain leftovers from a previous attempt

        for (var piece = 0; piece < pieceCount; piece++)
        {
            if (!await client.TrySendExtended(UtMetadata.ExtensionName, UtMetadata.CreateRequest(piece)))
                return null;

            //BEP 9: every piece is 16KiB except the last, which may be smaller
            var expectedLength = piece == pieceCount - 1 ? size - piece * UtMetadata.BlockSize : UtMetadata.BlockSize;
            if (!await TryReceivePiece(piece, expectedLength, size, buffer, cancellationToken))
                return null;
        }

        //BEP 3: hash the exact received bytes; on mismatch discard the whole blob
        return InfoHash.FromSpan(SHA1.HashData(buffer)) == expectedInfoHash ? buffer : null;
    }

    private async ValueTask<bool> TryReceivePiece(int piece, int expectedLength, int metadataSize, byte[] buffer, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_pieceTimeout);

        while (true)
        {
            UtMetadataMessage message;
            try
            {
                message = await _inbox.Reader.ReadAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                return false; //stall
            }

            if (message.Piece != piece)
                continue; //stray or late message from an earlier request

            if (message.Type == UtMetadataMessageType.Reject)
                return false;

            if (message.Type != UtMetadataMessageType.Data)
                continue;

            if (message.TotalSize.HasValue && message.TotalSize.Value != metadataSize)
                return false; //total_size conflicting with the advertised metadata_size

            if (message.Data.Length != expectedLength)
                return false;

            message.Data.CopyTo(buffer.AsSpan(piece * UtMetadata.BlockSize));
            return true;
        }
    }
}

/// <summary>
/// The serving side of metadata exchange for a single peer: answers ut_metadata requests
/// with 16KiB pieces of the validated info dictionary. One instance per peer connection —
/// the flood-control budget is per peer.
/// </summary>
public sealed class UtMetadataServer : IExtensionMessageHandler
{
    private readonly byte[] _infoDictionary;
    private long _servedBytes;

    public string Name => UtMetadata.ExtensionName;

    /// <summary>Advertised as metadata_size in the extended handshake.</summary>
    public long MetadataSize => _infoDictionary.Length;

    private UtMetadataServer(byte[] infoDictionary)
    {
        _infoDictionary = infoDictionary;
    }

    /// <summary>
    /// BEP 9: a peer MUST verify that anything it serves passes info-hash verification,
    /// so a server only exists for metadata whose raw info dictionary hashes correctly.
    /// </summary>
    public static bool TryCreate(TorrentMetadata metadata, out UtMetadataServer? server)
    {
        server = null;
        if (metadata.InfoDictionary is not { Length: > 0 } bytes)
            return false;

        if (InfoHash.FromSpan(SHA1.HashData(bytes)) != metadata.InfoHash)
            return false;

        server = new UtMetadataServer(bytes);
        return true;
    }

    public async ValueTask HandleAsync(PeerWireClient client, ReadOnlySequence<byte> payload)
    {
        if (!UtMetadata.TryParse(payload, out var message) || message.Type != UtMetadataMessageType.Request)
            return;

        var pieceCount = (_infoDictionary.Length + UtMetadata.BlockSize - 1) / UtMetadata.BlockSize;

        //Out-of-range pieces are rejected; so is everything once this peer has been served
        //two full copies of the metadata (BEP 9 sanctions rejecting after a served threshold)
        if (message.Piece < 0 || message.Piece >= pieceCount || _servedBytes >= 2L * _infoDictionary.Length)
        {
            await client.TrySendExtended(UtMetadata.ExtensionName, UtMetadata.CreateReject(message.Piece));
            return;
        }

        var offset = message.Piece * UtMetadata.BlockSize;
        var length = Math.Min(UtMetadata.BlockSize, _infoDictionary.Length - offset);
        var data = UtMetadata.CreateData(message.Piece, _infoDictionary.Length, _infoDictionary.AsSpan(offset, length));
        if (await client.TrySendExtended(UtMetadata.ExtensionName, data))
            _servedBytes += length;
    }
}

public static class MetadataExchange
{
    /// <summary>
    /// Tries each candidate peer in turn until one yields a validated info dictionary,
    /// producing the same TorrentMetadata the .torrent-file path yields. Null when all fail;
    /// retry-on-new-peers cadence is the caller's policy.
    /// </summary>
    public static async Task<TorrentMetadata?> TryFetchFromPeersAsync(
        InfoHash expectedInfoHash,
        IEnumerable<(PeerWireClient Client, UtMetadataRequester Requester)> peers,
        CancellationToken cancellationToken = default)
    {
        foreach (var (client, requester) in peers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var infoDictionary = await requester.TryFetchInfoDictionaryAsync(client, expectedInfoHash, cancellationToken);
            if (infoDictionary is not null)
                return TorrentMetadataParser.FromInfoDictionary(infoDictionary);
        }

        return null;
    }
}
