using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net.Sockets;
using Torrential.Files;
using Torrential.Peers;
using Torrential.Settings;
using Torrential.Trackers;

namespace Torrential.Torrents;

public interface IMagnetMetadataFetcher
{
    /// <summary>Starts (or resumes) the metadata fetch for a pending magnet. Idempotent.</summary>
    ValueTask<bool> StartFetching(MagnetLink magnet);

    /// <summary>Cancels the fetch session and tears down its peer connections. The DB row is untouched.</summary>
    ValueTask<bool> StopFetching(InfoHash infoHash);

    bool IsFetching(InfoHash infoHash);

    /// <summary>Live metadata-fetch connections for a pending magnet — what the UIs show as the peer list.</summary>
    IReadOnlyCollection<PeerWireClient> GetPeers(InfoHash infoHash);
}

/// <summary>
/// Owns the pending-magnet lifecycle end to end: announces the magnet's trackers with the bare
/// info-hash, dials tracker-supplied peers (plus any x.pe bootstrap peers), fetches the info
/// dictionary via ut_metadata (BEP 9), and on success hands the torrent to the normal lifecycle.
///
/// Deliberately separate from PeerSwarm/AnnounceService: those are metadata-centric (bitfields,
/// piece counts, progress), and a pending magnet has none of that yet. Fetch peers live on a
/// private stub-metadata cache so no placeholder ever leaks into the shared metadata cache.
///
/// Failure policy (per the map): asynchronous failures retry indefinitely on the announce
/// cadence — no timeout, no error state; only delete or stop ends the loop.
/// </summary>
public sealed class MagnetMetadataFetchService(
    HandshakeService handshakeService,
    IBlockSaveService blockSaveService,
    IPeerService peerService,
    IEnumerable<ITrackerClient> trackerClients,
    SettingsManager settingsManager,
    TorrentStatusCache statusCache,
    MagnetCompletionService completionService,
    ILoggerFactory loggerFactory) : IMagnetMetadataFetcher
{
    private static readonly TimeSpan AnnounceInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ExtendedHandshakeTimeout = TimeSpan.FromSeconds(10);
    private const int MaxConcurrentPeerAttempts = 5;

    //BEP 3 "left" is unknowable without metadata; a non-zero sentinel keeps trackers from
    //classifying us as a seed (libtorrent announces one block for the same reason)
    private const long UnknownBytesRemaining = 16384;

    private readonly ILogger _logger = loggerFactory.CreateLogger<MagnetMetadataFetchService>();
    private readonly ConcurrentDictionary<InfoHash, FetchSession> _sessions = new();

    public ValueTask<bool> StartFetching(MagnetLink magnet)
    {
        var session = new FetchSession(magnet);
        if (!_sessions.TryAdd(magnet.InfoHash, session))
            return ValueTask.FromResult(true); //already fetching

        statusCache.UpdateStatus(magnet.InfoHash, TorrentStatus.FetchingMetadata);
        session.RunTask = Task.Run(() => RunSession(session));
        return ValueTask.FromResult(true);
    }

    public async ValueTask<bool> StopFetching(InfoHash infoHash)
    {
        if (!_sessions.TryRemove(infoHash, out var session))
            return false;

        statusCache.UpdateStatus(infoHash, TorrentStatus.Stopped);
        session.Cts.Cancel();
        if (session.RunTask is not null)
        {
            try
            {
                await session.RunTask;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Fetch session for {InfoHash} ended with an error during stop", infoHash);
            }
        }

        return true;
    }

    public bool IsFetching(InfoHash infoHash) => _sessions.ContainsKey(infoHash);

    public IReadOnlyCollection<PeerWireClient> GetPeers(InfoHash infoHash) =>
        _sessions.TryGetValue(infoHash, out var session)
            ? session.ActivePeers.Values.ToArray()
            : Array.Empty<PeerWireClient>();

    private async Task RunSession(FetchSession session)
    {
        var magnet = session.Magnet;
        var ct = session.Cts.Token;

        //The stub satisfies PeerWireClient's metadata lookup without touching the shared cache
        var stubCache = new TorrentMetadataCache();
        stubCache.Add(magnet.CreateStubMetadata());

        _logger.LogInformation("Fetching metadata for magnet {InfoHash} ({Name})", magnet.InfoHash, magnet.SuggestedName);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var metadata = await RunFetchRound(session, stubCache, ct);
                if (metadata is not null)
                {
                    _sessions.TryRemove(magnet.InfoHash, out _);
                    await completionService.CompleteAsync(magnet, metadata);
                    return;
                }

                await Task.Delay(AnnounceInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
            //stopped or removed
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Metadata fetch session for {InfoHash} crashed", magnet.InfoHash);
            _sessions.TryRemove(magnet.InfoHash, out _);
        }
    }

    private async Task<TorrentMetadata?> RunFetchRound(FetchSession session, TorrentMetadataCache stubCache, CancellationToken ct)
    {
        var magnet = session.Magnet;
        var candidates = new List<MagnetPeerEndpoint>(magnet.DirectPeers);
        await foreach (var peer in AnnounceAll(magnet, ct))
            candidates.Add(peer);

        var distinct = candidates.Distinct().ToArray();
        if (distinct.Length == 0)
        {
            _logger.LogDebug("No peer candidates for {InfoHash} this round", magnet.InfoHash);
            return null;
        }

        //First validated fetch wins; the linked cts abandons the slower attempts
        using var roundCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var attemptLimiter = new SemaphoreSlim(MaxConcurrentPeerAttempts);
        var winner = default(TorrentMetadata);

        var attempts = distinct.Select(async endpoint =>
        {
            await attemptLimiter.WaitAsync(roundCts.Token);
            try
            {
                var metadata = await TryFetchFromEndpoint(session, stubCache, endpoint, roundCts.Token);
                if (metadata is not null && Interlocked.CompareExchange(ref winner, metadata, null) is null)
                    roundCts.Cancel();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Peer {Host}:{Port} failed during metadata fetch", endpoint.Host, endpoint.Port);
            }
            finally
            {
                attemptLimiter.Release();
            }
        });

        await Task.WhenAll(attempts);
        return winner;
    }

    private async IAsyncEnumerable<MagnetPeerEndpoint> AnnounceAll(MagnetLink magnet, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var tcpSettings = await settingsManager.GetTcpListenerSettings();
        var self = peerService.Self.Id;

        foreach (var trackerUrl in magnet.Trackers)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var tracker in trackerClients)
            {
                if (!tracker.IsValidAnnounceForClient(trackerUrl))
                    continue;

                AnnounceResponse? response = null;
                try
                {
                    response = await tracker.Announce(new AnnounceRequest
                    {
                        InfoHash = magnet.InfoHash,
                        PeerId = self,
                        Url = trackerUrl,
                        NumWant = 50,
                        BytesUploaded = 0,
                        BytesDownloaded = 0,
                        BytesRemaining = UnknownBytesRemaining,
                        Port = tcpSettings.Port
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Announce to {Tracker} failed for pending magnet {InfoHash}", trackerUrl, magnet.InfoHash);
                }

                if (response is null)
                    continue;

                foreach (var peer in response.Peers)
                    yield return new MagnetPeerEndpoint(peer.Ip.ToString(), peer.Port);
            }
        }
    }

    private async Task<TorrentMetadata?> TryFetchFromEndpoint(FetchSession session, TorrentMetadataCache stubCache, MagnetPeerEndpoint endpoint, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        var connection = default(PeerWireSocketConnection);
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(ConnectTimeout);
            await socket.ConnectAsync(endpoint.Host, endpoint.Port, connectCts.Token);
            connection = new PeerWireSocketConnection(socket, _logger);

            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshakeCts.CancelAfter(ConnectTimeout);
            var handshake = await handshakeService.HandleOutbound(connection.Writer, connection.Reader, session.Magnet.InfoHash, handshakeCts.Token);
            if (!handshake.Success)
                return null;

            connection.SetInfoHash(handshake.InfoHash);
            connection.SetPeerId(handshake.PeerId);
            connection.SetExtensions(handshake.Extensions);

            return await TryFetchFromConnection(session, stubCache, connection, blockSaveService, _logger, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (connection is not null)
                await connection.DisposeAsync();
            else
                socket.Dispose();
        }
    }

    /// <summary>
    /// Runs the BEP 10 + BEP 9 exchange over an already-handshaked connection.
    /// Internal static seam: the socket dial above is untestable glue, this part is not.
    /// </summary>
    internal static async Task<TorrentMetadata?> TryFetchFromConnection(FetchSession session, TorrentMetadataCache stubCache, IPeerWireConnection connection, IBlockSaveService blockSave, ILogger logger, CancellationToken ct)
    {
        if (!connection.Extensions.SupportsExtensionProtocol)
            return null;

        var client = new PeerWireClient(connection, stubCache, blockSave, logger, ct);
        var requester = new UtMetadataRequester();
        client.RegisterExtensionHandler(requester);
        var processTask = client.ProcessMessages();
        session.ActivePeers.TryAdd(connection.Id, client);

        try
        {
            //We serve nothing while fetching, so no metadata_size in our extended handshake
            await client.SendExtendedHandshake();

            var waited = TimeSpan.Zero;
            while (!client.PeerExtensionProtocol.HandshakeReceived)
            {
                if (waited >= ExtendedHandshakeTimeout || ct.IsCancellationRequested)
                    return null;
                await Task.Delay(100, ct);
                waited += TimeSpan.FromMilliseconds(100);
            }

            var infoDictionary = await requester.TryFetchInfoDictionaryAsync(client, session.Magnet.InfoHash, ct);
            if (infoDictionary is null)
                return null;

            return TorrentMetadataParser.FromInfoDictionary(infoDictionary);
        }
        finally
        {
            session.ActivePeers.TryRemove(connection.Id, out _);
            await client.DisposeAsync();
            try
            {
                await processTask;
            }
            catch (Exception)
            {
            }
        }
    }

    internal sealed class FetchSession(MagnetLink magnet)
    {
        public MagnetLink Magnet { get; } = magnet;
        public CancellationTokenSource Cts { get; } = new();
        public Task? RunTask { get; set; }
        public ConcurrentDictionary<Guid, PeerWireClient> ActivePeers { get; } = new();
    }
}

/// <summary>
/// The hand-off from "fetching metadata" into the normal torrent lifecycle: persist the fetched
/// metadata exactly as a .torrent add would, then start the download with all files selected.
/// Tolerant to re-entry — every step overwrites or no-ops so a failed completion retries cleanly.
/// </summary>
public sealed class MagnetCompletionService(
    TorrentTaskManager taskManager,
    IMetadataFileService metadataFileService,
    IFileSelectionService fileSelectionService,
    RecoverableDataDetector recoveryDetector,
    TorrentStatusCache statusCache,
    IServiceScopeFactory scopeFactory,
    ILogger<MagnetCompletionService> logger)
{
    public async Task CompleteAsync(MagnetLink magnet, TorrentMetadata metadata)
    {
        //The info dictionary carries no trackers; the magnet's tr= params are this torrent's
        //announce list from here on (persisted inside the .metadata file)
        metadata.AnnounceList = magnet.Trackers.ToArray();

        foreach (var file in metadata.Files)
            file.IsSelected = true;

        //Same order as TorrentAddCommandHandler: detect salvageable data before the metadata
        //save creates the directory
        var recoveryResult = await recoveryDetector.Detect(metadata);
        await metadataFileService.SaveMetadata(metadata);
        await fileSelectionService.SetSelectedFileIds(metadata.InfoHash, metadata.Files.Select(f => f.Id).ToArray());

        var addResult = await taskManager.Add(metadata, recoveryResult);
        if (!addResult.Success && addResult.Error != TorrentManagerErrorCode.TORRENT_ALREADY_EXISTS)
        {
            logger.LogError("Failed to register fetched magnet {InfoHash}: {Error}", metadata.InfoHash, addResult.Error);
            return;
        }

        //Metadata arrival auto-starts the download (map decision: all files selected, no pause)
        var startResult = await taskManager.Start(metadata.InfoHash);
        if (startResult.Success || startResult.Error == TorrentManagerErrorCode.TORRENT_ALREADY_STARTED)
        {
            statusCache.UpdateStatus(metadata.InfoHash, TorrentStatus.Running);
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
            var row = await db.Torrents.FirstOrDefaultAsync(x => x.InfoHash == metadata.InfoHash.AsString());
            if (row is not null)
            {
                row.Status = TorrentStatus.Running;
                await db.SaveChangesAsync();
            }
        }

        logger.LogInformation("Magnet {InfoHash} resolved to \"{Name}\" and started", metadata.InfoHash, metadata.Name);
    }
}
