using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Torrential.Peers;
using Torrential.Settings;
using Torrential.Torrents;

namespace Torrential.Trackers
{
    internal class AnnounceService(
        AnnounceServiceState state,
        BitfieldManager bitfields,
        IPeerService peerService,
        IEnumerable<ITrackerClient> trackerClients,
        SettingsManager settingsManager,
        PeerConnectionManager connectionManager,
        TorrentStats stats,
        IServiceScopeFactory scopeFactory,
        ILogger<AnnounceService> logger)
        : BackgroundService
    {
        private readonly ConcurrentDictionary<InfoHash, bool> _seedAnnounceRecorded = new();
        private readonly ConcurrentDictionary<InfoHash, DateTimeOffset> _lastSeedAnnounceTime = new();

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
            logger.LogInformation("Announce service started");
            while (!stoppingToken.IsCancellationRequested)
            {
                var processedAny = false;
                foreach (var torrent in state.ActiveTorrents)
                {
                    processedAny = true;
                    logger.LogInformation("Announcing {InfoHash}", torrent.InfoHash);
                    try
                    {
                        var announced = false;
                        await foreach (var announceResponse in Announce(torrent))
                        {
                            announced = true;
                            foreach (var peer in announceResponse.Peers)
                            {
                                _ = Task.Run(async () =>
                                {
                                    var conn = default(PeerWireSocketConnection);
                                    var socket = default(Socket);
                                    try
                                    {
                                        var timeoutToken = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                                        socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                                        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                                        var endpoint = new IPEndPoint(peer.Ip, peer.Port);
                                        await socket.ConnectAsync(endpoint, timeoutToken.Token);
                                        conn = new PeerWireSocketConnection(socket, logger);
                                        await connectionManager.QueueOutboundConnection(conn, torrent.InfoHash);
                                    }
                                    catch
                                    {
                                        if (conn != null)
                                            await conn.DisposeAsync();
                                        else if (socket != null)
                                            socket.Dispose();
                                    }
                                });
                            }
                        }

                        // If we announced as a seed (remaining=0), record DateFirstSeeded and accumulate seeding time
                        if (announced)
                        {
                            await TryRecordFirstSeedAnnounce(torrent);
                            await TryAccumulateSeedTime(torrent);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to announce {InfoHash}, will retry next cycle", torrent.InfoHash);
                    }
                }

                if (!processedAny)
                {
                    await Task.Delay(1000);
                    continue;
                }

                await timer.WaitForNextTickAsync(stoppingToken);
            }

            logger.LogInformation("Announce service stopped");
        }

        private async Task TryRecordFirstSeedAnnounce(TorrentMetadata meta)
        {
            if (!bitfields.TryGetVerificationBitfield(meta.InfoHash, out var bitfield))
                return;

            if (!bitfields.HasAllWantedPieces(meta.InfoHash, bitfield))
                return;

            // Already recorded for this session
            if (!_seedAnnounceRecorded.TryAdd(meta.InfoHash, true))
                return;

            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
                var torrent = await db.Torrents.FirstOrDefaultAsync(x => x.InfoHash == meta.InfoHash.AsString());
                if (torrent == null || torrent.DateFirstSeeded != null)
                    return;

                torrent.DateFirstSeeded = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
                logger.LogInformation("Recorded first seed announce for {InfoHash}", meta.InfoHash);
            }
            catch (Exception ex)
            {
                // Remove from in-memory set so we retry next cycle
                _seedAnnounceRecorded.TryRemove(meta.InfoHash, out _);
                logger.LogError(ex, "Failed to record first seed announce for {InfoHash}", meta.InfoHash);
            }
        }

        private async Task TryAccumulateSeedTime(TorrentMetadata meta)
        {
            if (!bitfields.TryGetVerificationBitfield(meta.InfoHash, out var bitfield))
                return;

            if (!bitfields.HasAllWantedPieces(meta.InfoHash, bitfield))
                return;

            var now = DateTimeOffset.UtcNow;

            // First seed announce after app start: just record the timestamp, don't increment
            if (!_lastSeedAnnounceTime.TryGetValue(meta.InfoHash, out var lastAnnounce))
            {
                _lastSeedAnnounceTime[meta.InfoHash] = now;
                return;
            }

            var elapsedSeconds = (long)(now - lastAnnounce).TotalSeconds;
            if (elapsedSeconds <= 0)
                return;

            _lastSeedAnnounceTime[meta.InfoHash] = now;

            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
                var torrent = await db.Torrents.FirstOrDefaultAsync(x => x.InfoHash == meta.InfoHash.AsString());
                if (torrent == null)
                    return;

                torrent.TotalSeededSeconds += elapsedSeconds;
                await db.SaveChangesAsync();
                logger.LogDebug("Accumulated {Seconds}s seeding time for {InfoHash} (total: {Total}s)",
                    elapsedSeconds, meta.InfoHash, torrent.TotalSeededSeconds);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to accumulate seed time for {InfoHash}", meta.InfoHash);
            }
        }

        private async IAsyncEnumerable<AnnounceResponse> Announce(TorrentMetadata meta)
        {
            //A torrent can legitimately have no trackers (e.g. resolved from an x.pe-only magnet)
            if (meta.AnnounceList.Count == 0)
                yield break;

            if (!bitfields.TryGetVerificationBitfield(meta.InfoHash, out var bitfield))
            {
                logger.LogError("Failed to get verified bitfield for {InfoHash}", meta.InfoHash);
                yield break;
            }

            var totalBytes = meta.PieceSize * meta.NumberOfPieces;
            var downloadedBytesF = bitfield.CompletionRatio * totalBytes;
            var downloadedBytes = (long)downloadedBytesF;
            var remainingBytes = totalBytes - downloadedBytes;
            var tcpSettings = await settingsManager.GetTcpListenerSettings();
            var bytesUploaded = stats.GetTotalUploaded(meta.InfoHash);

            foreach (var tracker in trackerClients)
            {
                if (!tracker.IsValidAnnounceForClient(meta.AnnounceList.First())) continue;
                var announceResponse = await tracker.Announce(new AnnounceRequest
                {
                    InfoHash = meta.InfoHash,
                    PeerId = peerService.Self.Id,
                    Url = meta.AnnounceList.First(),
                    NumWant = 50,
                    BytesUploaded = bytesUploaded,
                    BytesDownloaded = downloadedBytes,
                    BytesRemaining = remainingBytes,
                    Port = tcpSettings.Port
                });

                if (announceResponse == null) continue;
                yield return announceResponse;
            }
        }
    }

    public sealed class AnnounceServiceState()
    {
        private readonly ConcurrentDictionary<InfoHash, TorrentMetadata> _torrents = new();

        public void AddTorrent(TorrentMetadata metadata)
        {
            _torrents.TryAdd(metadata.InfoHash, metadata);
        }

        public void RemoveTorrent(InfoHash infoHash)
        {
            _torrents.TryRemove(infoHash, out _);
        }

        public IEnumerable<TorrentMetadata> ActiveTorrents => _torrents.Values;
    }


    /// <summary>
    /// Handles torrent lifecycle events for the announce service.
    /// Registered as direct handlers on TorrentEventBus during DI setup.
    /// </summary>
    public sealed class AnnounceServiceEventHandler(AnnounceServiceState state, TorrentMetadataCache metaCache, ILogger<AnnounceServiceEventHandler> logger)
    {
        public Task HandleTorrentStarted(TorrentStartedEvent evt)
        {
            if (!metaCache.TryGet(evt.InfoHash, out var metaData))
            {
                logger.LogInformation("Could not find metadata for {InfoHash}", evt.InfoHash);
                return Task.CompletedTask;
            }

            state.AddTorrent(metaData);
            return Task.CompletedTask;
        }

        public Task HandleTorrentStopped(TorrentStoppedEvent evt)
        {
            state.RemoveTorrent(evt.InfoHash);
            return Task.CompletedTask;
        }

        public Task HandleTorrentRemoved(TorrentRemovedEvent evt)
        {
            state.RemoveTorrent(evt.InfoHash);
            return Task.CompletedTask;
        }
    }

}
