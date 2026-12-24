using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using OpenTelemetry.Metrics;
using Serilog;
using Serilog.Core;
using Serilog.Sinks.Grafana.Loki;
using Torrential;
using Torrential.Commands;
using Torrential.Extensions.SignalR;
using Torrential.Files;
using Torrential.Peers;
using Torrential.Pipelines;
using Torrential.Settings;
using Torrential.Torrents;
using Torrential.Trackers;
using Torrential.Web.Api.Models;
using Torrential.Web.Api.Models.Torrents;
using Torrential.Web.Api.Requests.Torrents;
using Torrential.Web.Api.Requests.Settings;
using Torrential.Web.Api.Requests.Torrents;
using Torrential.Web.Api.Responses;
using Torrential.Web.Api.Responses.Settings;
using Torrential.Extensions.Indexing;
using Torrential.Extensions.Indexing.Services;
using Torrential.Extensions.Streaming;
using Torrential.Web.Api.Responses.Torrents;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMemoryCache();
builder.Logging.ClearProviders();
builder.Logging.AddSerilog(BuildLogger(builder.Configuration));
builder.Services.AddTorrential();
builder.Services.AddTorrentialIndexing(builder.Configuration);
builder.Services.AddTorrentialStreaming();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSignalR();
builder.Services.AddSingleton<PieceVerifiedBatchService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PieceVerifiedBatchService>());
builder.Services.AddSingleton<TorrentHubMessageDispatcher>();
builder.Services.AddOpenTelemetry()
    .WithMetrics(b =>
    {
        b.AddAspNetCoreInstrumentation()
         .AddMeter(PeerMetrics.MeterName)
         .AddRuntimeInstrumentation()
         .AddPrometheusExporter();
    });

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy
            .AllowCredentials()
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithOrigins("http://localhost:3000", "http://localhost:5142", "http://192.168.10.49:5142", "http://localhost:5173", "http://192.168.10.30:5142"));
});

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddSingleton<InitializationService>();

var app = builder.Build();

// ---------------------------------------------------------------------------
// Wire up TorrentEventBus handlers.
// All services are singletons so we resolve once and register handler delegates.
// This replaces all MassTransit IConsumer<T> registrations with zero-allocation
// direct method dispatch.
// ---------------------------------------------------------------------------
WireEventBus(app.Services);

app.UseStaticFiles();
app.MapFallbackToFile("index.html");
app.UseOpenTelemetryPrometheusScrapingEndpoint();
app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();
app.MapHub<TorrentHub>("/torrents/hub");
app.MapTorrentialIndexingEndpoints();
app.MapTorrentialStreamingEndpoints();


app.MapPost(
    "/torrents/preview",
    ([FromForm] TorrentPreviewRequest request) =>
    {
        try
        {
            var meta = TorrentMetadataParser.FromStream(request.File.OpenReadStream());
            var files = meta.Files.Select(x => new TorrentPreviewFileVm
            {
                Id = x.Id,
                Filename = x.Filename,
                SizeBytes = x.FileSize,
                DefaultSelected = true
            }).ToArray();

            return new TorrentPreviewResponse(new TorrentPreviewVm
            {
                Name = meta.Name,
                InfoHash = meta.InfoHash,
                TotalSizeBytes = meta.TotalSize,
                Files = files
            });
        }
        catch
        {
            return TorrentPreviewResponse.ErrorResponse(ErrorCode.Unknown);
        }
    })
    .DisableAntiforgery();

app.MapPost(
    "/torrents/add",
    ([FromForm] TorrentAddRequest request, IServiceScopeFactory scopeFactory, ILoggerFactory loggerFactory) =>
    {
        var meta = TorrentMetadataParser.FromStream(request.File.OpenReadStream());
        var selectedFileIds = request.SelectedFileIds;
        var logger = loggerFactory.CreateLogger("TorrentAddEndpoint");

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<TorrentAddCommand, TorrentAddResponse>>();
                await handler.Execute(new()
                {
                  Metadata = meta,
                  DownloadPath = "",
                  CompletedPath = request.CompletedPath ?? "",
                  SelectedFileIds = request.SelectedFileIds,
                  DesiredSeedTimeDays = request.DesiredSeedTimeDays
                });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to add torrent {InfoHash} in background task", meta.InfoHash);
            }
        });

        return Results.Accepted($"/torrents/{meta.InfoHash}", new { infoHash = meta.InfoHash });
    })
    .DisableAntiforgery();

app.MapPost(
    "/torrents/preview-url",
    async (TorrentAddFromUrlRequest request, IHttpClientFactory httpClientFactory, IIndexerSearchService indexerSearch, ILoggerFactory loggerFactory) =>
    {
        if (string.IsNullOrWhiteSpace(request.Url))
            return Results.BadRequest(new { Error = new { Code = "ValidationError", Message = "Url is required" } });

        var logger = loggerFactory.CreateLogger("TorrentPreviewUrlEndpoint");

        //Indexer results can hand over a magnet instead of a .torrent URL; there are no bytes
        //to download, so preview from the magnet itself (name from dn=, files unknown until
        //metadata arrives) and reject up front what the add would reject
        if (MagnetLink.IsMagnetUri(request.Url))
        {
            if (!MagnetAddValidation.TryValidate(request.Url, out var magnet, out var magnetError, out var magnetMessage))
                return Results.BadRequest(new { Error = new { Code = magnetError.ToString(), Message = magnetMessage } });

            return Results.Ok(new TorrentPreviewResponse(new TorrentPreviewVm
            {
                Name = magnet!.SuggestedName,
                InfoHash = magnet.InfoHash,
                TotalSizeBytes = 0,
                Files = [],
                IsMagnet = true
            }));
        }

        try
        {
            byte[] bytes;
            if (request.IndexerId.HasValue && request.IndexerId.Value != Guid.Empty)
            {
                logger.LogInformation("Downloading torrent via indexer {IndexerId} for preview", request.IndexerId.Value);
                bytes = await indexerSearch.DownloadTorrentFileAsync(request.IndexerId.Value, request.Url);
            }
            else
            {
                using var client = httpClientFactory.CreateClient("Indexer");
                bytes = await client.GetByteArrayAsync(request.Url);
            }

            using var ms = new MemoryStream(bytes);
            var meta = TorrentMetadataParser.FromStream(ms);

            var files = meta.Files.Select(x => new TorrentPreviewFileVm
            {
                Id = x.Id,
                Filename = x.Filename,
                SizeBytes = x.FileSize,
                DefaultSelected = true
            }).ToArray();

            return Results.Ok(new TorrentPreviewResponse(new TorrentPreviewVm
            {
                Name = meta.Name,
                InfoHash = meta.InfoHash,
                TotalSizeBytes = meta.TotalSize,
                Files = files
            }));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to preview torrent file from {Url}", request.Url);
            return Results.BadRequest(new { Error = new { Code = "DownloadFailed", Message = "Failed to download torrent file from URL" } });
        }
    });

app.MapPost(
    "/torrents/add-url",
    async (TorrentAddFromUrlRequest request, IHttpClientFactory httpClientFactory, IIndexerSearchService indexerSearch, IServiceScopeFactory scopeFactory, ILoggerFactory loggerFactory, ICommandHandler<TorrentAddMagnetCommand, TorrentAddMagnetResponse> magnetHandler) =>
    {
        if (string.IsNullOrWhiteSpace(request.Url))
            return Results.BadRequest(new { Error = new { Code = "ValidationError", Message = "Url is required" } });

        var logger = loggerFactory.CreateLogger("TorrentAddUrlEndpoint");

        //A magnet DownloadUrl (search result or RSS item) routes through the magnet-add path;
        //downloading it as .torrent bytes is what used to crash here. SelectedFileIds is
        //ignored — a magnet auto-selects everything once metadata arrives.
        if (MagnetLink.IsMagnetUri(request.Url))
            return await ExecuteMagnetAdd(magnetHandler, request.Url, request.CompletedPath, request.DesiredSeedTimeDays);

        TorrentMetadata meta;
        try
        {
            byte[] bytes;
            if (request.IndexerId.HasValue && request.IndexerId.Value != Guid.Empty)
            {
                logger.LogInformation("Downloading torrent via indexer {IndexerId} for add", request.IndexerId.Value);
                bytes = await indexerSearch.DownloadTorrentFileAsync(request.IndexerId.Value, request.Url);
            }
            else
            {
                using var client = httpClientFactory.CreateClient("Indexer");
                bytes = await client.GetByteArrayAsync(request.Url);
            }

            using var ms = new MemoryStream(bytes);
            meta = TorrentMetadataParser.FromStream(ms);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to download torrent file from {Url}", request.Url);
            return Results.BadRequest(new { Error = new { Code = "DownloadFailed", Message = "Failed to download torrent file from URL" } });
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<TorrentAddCommand, TorrentAddResponse>>();
                await handler.Execute(new()
                {
                    Metadata = meta,
                    DownloadPath = "",
                    CompletedPath = request.CompletedPath ?? "",
                    SelectedFileIds = request.SelectedFileIds,
                    DesiredSeedTimeDays = request.DesiredSeedTimeDays
                });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to add torrent {InfoHash} from URL in background task", meta.InfoHash);
            }
        });

        return Results.Accepted($"/torrents/{meta.InfoHash}", new { infoHash = meta.InfoHash });
    });

app.MapPost(
    "/torrents/add-magnet",
    async (TorrentAddFromMagnetRequest request, ICommandHandler<TorrentAddMagnetCommand, TorrentAddMagnetResponse> handler) =>
    {
        if (string.IsNullOrWhiteSpace(request.MagnetUri))
            return Results.BadRequest(new { Error = new { Code = "ValidationError", Message = "MagnetUri is required" } });

        //Validation is synchronous by design (malformed / v2-only / source-less / duplicate all
        //reject before anything persists); the metadata fetch itself runs in the background and
        //the torrent shows up immediately in the FetchingMetadata state.
        return await ExecuteMagnetAdd(handler, request.MagnetUri, request.CompletedPath, request.DesiredSeedTimeDays);
    });

app.MapGet(
    "/torrents",
    async (PeerSwarm swarms,
    TorrentialDb torrentDb,
    BitfieldManager bitfieldManager,
    TorrentStatusCache statusCache,
    TorrentStats rates,
    TorrentMetadataCache metaCache,
    IMagnetMetadataFetcher magnetFetcher) =>
    {
        var summaries = new List<TorrentSummaryVm>();
        await foreach (var torrent in torrentDb.Torrents.AsAsyncEnumerable())
        {
            if (!metaCache.TryGet(torrent.InfoHash, out var meta))
            {
                //A pending magnet has no metadata yet but must still render:
                //name from the magnet, zeros elsewhere, live fetch peers
                if (torrent.MagnetUri != null)
                    summaries.Add(await BuildPendingMagnetSummary(torrent, magnetFetcher, statusCache));
                continue;
            }
            var peers = await swarms.GetPeers(torrent.InfoHash);
            var peerSummaries = peers.Select(x => new PeerSummaryVm
            {
                PeerId = x.PeerId.ToAsciiString(),
                IpAddress = x.PeerInfo.Ip.ToString(),
                Port = x.PeerInfo.Port,
                BytesDownloaded = x.BytesDownloaded,
                BytesUploaded = x.BytesUploaded,
                IsSeed = x.State?.PeerBitfield?.HasAll() ?? false,
                Progress = x.State?.PeerBitfield?.CompletionRatio ?? 0
            });

            if (!bitfieldManager.TryGetVerificationBitfield(torrent.InfoHash, out var bitfield))
                continue;

            var status = await statusCache.GetStatus(torrent.InfoHash);
            var summary = new TorrentSummaryVm
            {
                Name = meta.Name,
                InfoHash = meta.InfoHash,
                Status = status.ToString(),
                Progress = bitfieldManager.GetWantedCompletionRatio(torrent.InfoHash, bitfield),
                TotalSizeBytes = meta.SelectedTotalSize,
                DownloadRate = rates.GetIngressRate(torrent.InfoHash),
                UploadRate = rates.GetEgressRate(torrent.InfoHash),
                BytesDownloaded = rates.GetTotalDownloaded(torrent.InfoHash),
                BytesUploaded = rates.GetTotalUploaded(torrent.InfoHash),
                Peers = peerSummaries,
            };

            summaries.Add(summary);
        }
        return new TorrentListResponse(summaries.ToArray());
    });

app.MapGet(
    "/torrents/{infoHash}",
    async (InfoHash infoHash, TorrentMetadataCache cache, PeerSwarm swarms, BitfieldManager bitfieldManager, TorrentStatusCache statusCache, TorrentStats rates, TorrentialDb db, IMagnetMetadataFetcher magnetFetcher) =>
    {
        if (!cache.TryGet(infoHash, out var meta))
        {
            var pendingRow = await db.Torrents.AsNoTracking().FirstOrDefaultAsync(t => t.InfoHash == infoHash.AsString());
            if (pendingRow?.MagnetUri != null)
                return new TorrentGetResponse(await BuildPendingMagnetSummary(pendingRow, magnetFetcher, statusCache));

            return TorrentGetResponse.ErrorResponse(ErrorCode.Unknown);
        }

        if (!bitfieldManager.TryGetVerificationBitfield(infoHash, out var verificationBitfield))
            return TorrentGetResponse.ErrorResponse(ErrorCode.Unknown);

        var peers = await swarms.GetPeers(infoHash);
        var peerSummaries = peers.Select(x => new PeerSummaryVm
        {
            PeerId = x.PeerId.ToAsciiString(),
            IpAddress = x.PeerInfo.Ip.ToString(),
            Port = x.PeerInfo.Port,
            BytesDownloaded = x.BytesDownloaded,
            BytesUploaded = x.BytesUploaded,
            IsSeed = x.State?.PeerBitfield?.HasAll() ?? false,
            Progress = x.State?.PeerBitfield?.CompletionRatio ?? 0
        });

        var status = await statusCache.GetStatus(infoHash);
        var summary = new TorrentSummaryVm
        {
            Name = meta.Name,
            InfoHash = meta.InfoHash,
            Status = status.ToString(),
            Progress = bitfieldManager.GetWantedCompletionRatio(infoHash, verificationBitfield),
            TotalSizeBytes = meta.SelectedTotalSize,
            DownloadRate = rates.GetIngressRate(infoHash),
            UploadRate = rates.GetEgressRate(infoHash),
            BytesDownloaded = rates.GetTotalDownloaded(infoHash),
            BytesUploaded = rates.GetTotalUploaded(infoHash),
            Peers = peerSummaries,
        };


        return new TorrentGetResponse(summary);
    });

app.MapGet(
    "/torrents/{infoHash}/detail",
    async (InfoHash infoHash, TorrentMetadataCache cache, PeerSwarm swarms, BitfieldManager bitfieldManager, TorrentStatusCache statusCache, TorrentStats rates, IFileSelectionService fileSelection, TorrentialDb db, IMagnetMetadataFetcher magnetFetcher) =>
    {
        if (!cache.TryGet(infoHash, out var meta))
        {
            var pendingRow = await db.Torrents.AsNoTracking().FirstOrDefaultAsync(t => t.InfoHash == infoHash.AsString());
            if (pendingRow?.MagnetUri != null)
                return new TorrentDetailResponse(await BuildPendingMagnetDetail(pendingRow, magnetFetcher, statusCache));

            return TorrentDetailResponse.ErrorResponse(ErrorCode.Unknown);
        }

        if (!bitfieldManager.TryGetVerificationBitfield(infoHash, out var verificationBitfield))
            return TorrentDetailResponse.ErrorResponse(ErrorCode.Unknown);

        var peers = await swarms.GetPeers(infoHash);
        var peerSummaries = peers.Select(x => new PeerSummaryVm
        {
            PeerId = x.PeerId.ToAsciiString(),
            IpAddress = x.PeerInfo.Ip.ToString(),
            Port = x.PeerInfo.Port,
            BytesDownloaded = x.BytesDownloaded,
            BytesUploaded = x.BytesUploaded,
            IsSeed = x.State?.PeerBitfield?.HasAll() ?? false,
            Progress = x.State?.PeerBitfield?.CompletionRatio ?? 0
        });

        var status = await statusCache.GetStatus(infoHash);
        var selectedFileIds = await fileSelection.GetSelectedFileIds(infoHash);

        var files = meta.Files.Select(f => new TorrentFileVm
        {
            Id = f.Id,
            Filename = f.Filename,
            Size = f.FileSize,
            IsSelected = selectedFileIds.Contains(f.Id)
        });

        var bitfieldBytes = verificationBitfield.Bytes;
        var bitfieldVm = new BitfieldVm
        {
            PieceCount = verificationBitfield.NumberOfPieces,
            HaveCount = (int)(verificationBitfield.CompletionRatio * verificationBitfield.NumberOfPieces),
            Bitfield = Convert.ToBase64String(bitfieldBytes)
        };

        var torrentConfig = await db.Torrents.FirstOrDefaultAsync(t => t.InfoHash == infoHash.AsString());

        var detail = new TorrentDetailVm
        {
            InfoHash = meta.InfoHash,
            Name = meta.Name,
            Status = status.ToString(),
            Progress = verificationBitfield.CompletionRatio,
            TotalSizeBytes = meta.PieceSize * meta.NumberOfPieces,
            DownloadRate = rates.GetIngressRate(infoHash),
            UploadRate = rates.GetEgressRate(infoHash),
            BytesDownloaded = rates.GetTotalDownloaded(infoHash),
            BytesUploaded = rates.GetTotalUploaded(infoHash),
            Peers = peerSummaries,
            Bitfield = bitfieldVm,
            Files = files,
            DownloadPath = torrentConfig?.DownloadPath,
            DateAdded = torrentConfig?.DateAdded ?? DateTimeOffset.MinValue,
            DateCompleted = torrentConfig?.DateCompleted,
            DateFirstSeeded = torrentConfig?.DateFirstSeeded,
            DesiredSeedTimeDays = torrentConfig?.DesiredSeedTimeDays,
            TotalSeededSeconds = torrentConfig?.TotalSeededSeconds ?? 0,
        };

        return new TorrentDetailResponse(detail);
    });

app.MapPost(
    "/torrents/{infoHash}/files/select",
    async (InfoHash infoHash, FileSelectionRequest request, TorrentMetadataCache cache, IFileSelectionService fileSelection, FileSelectionPieceMap pieceMap, TorrentEventBus eventBus) =>
    {
        if (!cache.TryGet(infoHash, out _))
            return ActionResponse.ErrorResponse(ErrorCode.Unknown);

        await fileSelection.SetSelectedFileIds(infoHash, request.FileIds);

        // Recompute allowed-pieces bitfield so the download engine picks up changes immediately
        await pieceMap.Recompute(infoHash);

        // Notify UI clients that file selection has changed
        await eventBus.PublishFileSelectionChanged(new FileSelectionChangedEvent
        {
            InfoHash = infoHash,
            SelectedFileIds = request.FileIds
        });

        return ActionResponse.SuccessResponse;
    });

app.MapPost(
    "torrents/{infoHash}/start",
    async (InfoHash infoHash, ICommandHandler<TorrentStartCommand, TorrentStartResponse> handler) =>
        await handler.Execute(new() { InfoHash = infoHash }));

app.MapPost(
    "torrents/{infoHash}/stop",
    async (InfoHash infoHash, ICommandHandler<TorrentStopCommand, TorrentStopResponse> handler) =>
        await handler.Execute(new() { InfoHash = infoHash }));

app.MapPost(
    "torrents/{infoHash}/delete",
    async (InfoHash infoHash, TorrentRemoveCommand cmd, ICommandHandler<TorrentRemoveCommand, TorrentRemoveResponse> handler) =>
    {
        cmd.InfoHash = infoHash;
        await handler.Execute(cmd);
    });


app.MapGet("settings/file", async (SettingsManager mgr) =>
{
    var settings = await mgr.GetFileSettings();
    return new FileSettingsGetResponse(settings);
});
app.MapPost("settings/file", async (FileSettingsUpdateRequest request, SettingsManager mgr) =>
{
    await mgr.SaveFileSettings(new() { CompletedPath = request.CompletedPath, DownloadPath = request.DownloadPath });
    return ActionResponse.SuccessResponse;
});

app.MapGet("settings/tcp", async (SettingsManager mgr) =>
{
    var settings = await mgr.GetTcpListenerSettings();
    return new TcpListenerSettingsGetResponse(settings);
});
app.MapPost("settings/tcp", async (TcpListenerSettingsUpdateRequest request, SettingsManager mgr) =>
{
    await mgr.SaveTcpListenerSettings(new() { Port = request.Port, Enabled = request.Enabled });
    return ActionResponse.SuccessResponse;
});

app.MapGet("settings/connection", async (SettingsManager mgr) =>
{
    var settings = await mgr.GetConnectionSettings();
    return new ConnectionSettingsGetResponse(settings);
});

app.MapPost("settings/connection", async (ConnectionSettingsUpdateRequest request, SettingsManager mgr) =>
{
    await mgr.SaveConnectionSettings(new()
    {
        MaxConnectionsPerTorrent = request.MaxConnectionsPerTorrent,
        MaxConnectionsGlobal = request.MaxConnectionsGlobal,
        MaxHalfOpenConnections = request.MaxHalfOpenConnections
    });
    return ActionResponse.SuccessResponse;
});

app.MapGet("settings/seed", async (SettingsManager mgr) =>
{
    var settings = await mgr.GetSeedSettings();
    return new SeedSettingsGetResponse(settings);
});
app.MapPost("settings/seed", async (SeedSettingsUpdateRequest request, SettingsManager mgr) =>
{
    await mgr.SaveSeedSettings(new() { DesiredSeedTimeDays = request.DesiredSeedTimeDays });
    return ActionResponse.SuccessResponse;
});

app.MapGet("filesystem/directories", (string? path) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(path))
            return Results.Ok(new { Data = BuildRootDirectoryBrowseVm() });

        var fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath))
            return Results.Ok(new { Data = BuildRootDirectoryBrowseVm() });

        var parentPath = Directory.GetParent(fullPath)?.FullName;
        var directories = GetDirectoryChildren(fullPath);
        return Results.Ok(new
        {
            Data = new DirectoryBrowseVm
            {
                CurrentPath = fullPath,
                ParentPath = parentPath,
                CanNavigateUp = !string.IsNullOrWhiteSpace(parentPath),
                Directories = directories
            }
        });
    }
    catch
    {
        return Results.Ok(new { Data = BuildRootDirectoryBrowseVm() });
    }
});


var initService = app.Services.GetRequiredService<InitializationService>();
await initService.Initialize(CancellationToken.None);

await app.RunAsync();


static void WireEventBus(IServiceProvider services)
{
    var bus = services.GetRequiredService<TorrentEventBus>();

    // --- Hot path: piece validation (channel-based, sequential) ---
    var validator = services.GetRequiredService<PieceValidator>();
    bus.OnPieceValidationRequest(validator.ValidateAsync);

    // --- Hot path: piece verified -> broadcast Have to peers + SignalR batch ---
    var swarmDispatcher = services.GetRequiredService<PeerSwarmMessageDispatcher>();
    bus.OnPieceVerified(swarmDispatcher.HandlePieceVerified);

    var hubDispatcher = services.GetRequiredService<TorrentHubMessageDispatcher>();
    var statusMaintainer = services.GetRequiredService<TorrentStatusCacheMaintainer>();
    var verificationTracker = services.GetRequiredService<TorrentVerificationTracker>();
    bus.OnPieceVerified(hubDispatcher.HandlePieceVerified);

    // --- Torrent complete -> post-download actions + SignalR ---
    var postDownload = services.GetRequiredService<PostDownloadActionExecutor>();
    bus.OnTorrentComplete(postDownload.HandleTorrentComplete);
    bus.OnTorrentComplete(hubDispatcher.HandleTorrentComplete);
    bus.OnTorrentVerificationStarted(statusMaintainer.HandleVerificationStarted);
    bus.OnTorrentVerificationStarted(hubDispatcher.HandleTorrentVerificationStarted);
    bus.OnTorrentVerificationCompleted(statusMaintainer.HandleVerificationCompleted);
    bus.OnTorrentVerificationCompleted(hubDispatcher.HandleTorrentVerificationCompleted);
    bus.OnFileCopyStarted(statusMaintainer.HandleFileCopyStarted);
    bus.OnFileCopyStarted(hubDispatcher.HandleTorrentFileCopyStarted);
    bus.OnFileCopyCompleted(statusMaintainer.HandleFileCopyCompleted);
    bus.OnFileCopyCompleted(hubDispatcher.HandleTorrentFileCopyCompleted);

    // --- Lifecycle events -> status cache + announce service + SignalR ---
    var announceHandler = services.GetRequiredService<AnnounceServiceEventHandler>();

    bus.OnTorrentAdded(hubDispatcher.HandleTorrentAdded);

    bus.OnTorrentStarted(statusMaintainer.HandleTorrentStarted);
    bus.OnTorrentStarted(announceHandler.HandleTorrentStarted);
    bus.OnTorrentStarted(hubDispatcher.HandleTorrentStarted);

    bus.OnTorrentStopped(statusMaintainer.HandleTorrentStopped);
    bus.OnTorrentStopped(announceHandler.HandleTorrentStopped);
    bus.OnTorrentStopped(hubDispatcher.HandleTorrentStopped);

    bus.OnTorrentRemoved(statusMaintainer.HandleTorrentRemoved);
    bus.OnTorrentRemoved(announceHandler.HandleTorrentRemoved);
    bus.OnTorrentRemoved(hubDispatcher.HandleTorrentRemoved);
    bus.OnTorrentRemoved(verificationTracker.HandleTorrentRemoved);

    // --- Peer events -> SignalR only ---
    bus.OnPeerConnected(hubDispatcher.HandlePeerConnected);
    bus.OnPeerDisconnected(hubDispatcher.HandlePeerDisconnected);
    bus.OnPeerBitfieldReceived(hubDispatcher.HandlePeerBitfieldReceived);

    // --- Stats -> SignalR ---
    bus.OnTorrentStats(hubDispatcher.HandleTorrentStats);

    // --- File selection changed -> SignalR ---
    bus.OnFileSelectionChanged(hubDispatcher.HandleFileSelectionChanged);

    // Start the validation channel background reader
    bus.Start();
}


static Logger BuildLogger(IConfiguration configuration)
{
    var lokiUrl = configuration.GetValue<string>("GrafanaLokiUrl");
    var config = new LoggerConfiguration();
    config.WriteTo.Console();

    if (!string.IsNullOrEmpty(lokiUrl))
        config.WriteTo.GrafanaLoki(lokiUrl, new LokiLabel[]
        {
            new()
            {
                Key = "app_name",
                Value = "torrential"
            }
        });

    return config.CreateLogger();
}

static PeerSummaryVm[] MapPeerSummaries(IEnumerable<PeerWireClient> peers) =>
    peers.Select(x => new PeerSummaryVm
    {
        PeerId = x.PeerId.ToAsciiString(),
        IpAddress = x.PeerInfo.Ip.ToString(),
        Port = x.PeerInfo.Port,
        BytesDownloaded = x.BytesDownloaded,
        BytesUploaded = x.BytesUploaded,
        IsSeed = x.State?.PeerBitfield?.HasAll() ?? false,
        Progress = x.State?.PeerBitfield?.CompletionRatio ?? 0
    }).ToArray();

/// <summary>
/// The engine keeps the status cache current for pending magnets (FetchingMetadata while a
/// session runs, Stopped otherwise); the DB row is the fallback when the cache has no entry.
/// </summary>
//One result contract for every endpoint that adds a magnet, whether it arrived as a pasted
//magnet or as an indexer result's DownloadUrl
static async Task<IResult> ExecuteMagnetAdd(
    ICommandHandler<TorrentAddMagnetCommand, TorrentAddMagnetResponse> handler,
    string magnetUri, string? completedPath, int? desiredSeedTimeDays)
{
    var response = await handler.Execute(new()
    {
        MagnetUri = magnetUri,
        CompletedPath = completedPath ?? "",
        DesiredSeedTimeDays = desiredSeedTimeDays
    });

    if (!response.Success)
        return Results.BadRequest(new { Error = new { Code = response.Error.ToString(), Message = response.ErrorMessage } });

    return Results.Accepted($"/torrents/{response.InfoHash}", new { infoHash = response.InfoHash, name = response.Name });
}

static async Task<TorrentStatus> ResolvePendingMagnetStatus(TorrentConfiguration torrent, TorrentStatusCache statusCache)
{
    var status = await statusCache.GetStatus(torrent.InfoHash);
    return status == TorrentStatus.Idle ? torrent.Status : status;
}

//Per the representation decision: the status string is the sole discriminator; name comes from
//the magnet's dn (or the full hex hash), sizes/progress are zero, peers are live fetch connections
static async Task<TorrentSummaryVm> BuildPendingMagnetSummary(TorrentConfiguration torrent, IMagnetMetadataFetcher magnetFetcher, TorrentStatusCache statusCache)
{
    var name = MagnetLink.TryParse(torrent.MagnetUri, out var magnet, out _) ? magnet!.SuggestedName : torrent.InfoHash;
    var status = await ResolvePendingMagnetStatus(torrent, statusCache);

    return new TorrentSummaryVm
    {
        Name = name,
        InfoHash = torrent.InfoHash,
        Status = status.ToString(),
        Progress = 0,
        TotalSizeBytes = 0,
        DownloadRate = 0,
        UploadRate = 0,
        BytesDownloaded = 0,
        BytesUploaded = 0,
        Peers = MapPeerSummaries(magnetFetcher.GetPeers(torrent.InfoHash)),
    };
}

static async Task<TorrentDetailVm> BuildPendingMagnetDetail(TorrentConfiguration torrent, IMagnetMetadataFetcher magnetFetcher, TorrentStatusCache statusCache)
{
    var name = MagnetLink.TryParse(torrent.MagnetUri, out var magnet, out _) ? magnet!.SuggestedName : torrent.InfoHash;
    var status = await ResolvePendingMagnetStatus(torrent, statusCache);

    return new TorrentDetailVm
    {
        InfoHash = torrent.InfoHash,
        Name = name,
        Status = status.ToString(),
        Progress = 0,
        TotalSizeBytes = 0,
        DownloadRate = 0,
        UploadRate = 0,
        BytesDownloaded = 0,
        BytesUploaded = 0,
        Peers = MapPeerSummaries(magnetFetcher.GetPeers(torrent.InfoHash)),
        Bitfield = new BitfieldVm { PieceCount = 0, HaveCount = 0, Bitfield = "" },
        Files = Array.Empty<TorrentFileVm>(),
        DownloadPath = torrent.DownloadPath,
        DateAdded = torrent.DateAdded,
        DateCompleted = torrent.DateCompleted,
        DateFirstSeeded = torrent.DateFirstSeeded,
        DesiredSeedTimeDays = torrent.DesiredSeedTimeDays,
        TotalSeededSeconds = torrent.TotalSeededSeconds,
    };
}

static DirectoryBrowseVm BuildRootDirectoryBrowseVm()
{
    var roots = OperatingSystem.IsWindows()
        ? Directory.GetLogicalDrives()
        : [Path.GetPathRoot(Environment.CurrentDirectory) ?? Path.DirectorySeparatorChar.ToString()];

    return new DirectoryBrowseVm
    {
        CurrentPath = string.Empty,
        ParentPath = null,
        CanNavigateUp = false,
        Directories = roots
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray()
    };
}

static string[] GetDirectoryChildren(string fullPath)
{
    try
    {
        return Directory.GetDirectories(fullPath)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
    catch (UnauthorizedAccessException)
    {
        return [];
    }
    catch (DirectoryNotFoundException)
    {
        return [];
    }
}

sealed class DirectoryBrowseVm
{
    public required string CurrentPath { get; init; }
    public required string[] Directories { get; init; }
    public string? ParentPath { get; init; }
    public bool CanNavigateUp { get; init; }
}

internal class InitializationService(
    IServiceProvider serviceProvider,
    TorrentTaskManager taskManager,
    IMetadataFileService metaFileService,
    FileSelectionService fileSelectionService,
    FileSelectionPieceMap fileSelectionPieceMap,
    TorrentStatusCache statusCache,
    IServiceScopeFactory scopeFactory,
    AnnounceServiceState announceServiceState,
    IMagnetMetadataFetcher metadataFetcher,
    ILogger<InitializationService> logger)
{
    public async Task Initialize(CancellationToken stoppingToken)
    {
        await MigrateDatabase();
        logger.LogInformation("Migrated database");
        await LoadTorrents();
    }

    private async Task MigrateDatabase()
    {
        using var scope = serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
        await db.Database.MigrateAsync();
    }

    private async Task LoadTorrents()
    {
        var loadedFromDisk = new HashSet<string>();
        using var scope = serviceProvider.CreateScope();
        await foreach (var torrentMeta in metaFileService.GetAllMetadataFiles())
        {
            loadedFromDisk.Add(torrentMeta.InfoHash.AsString());
            await taskManager.Add(torrentMeta);

            // Load persisted file selection or default to all files selected
            var selectedIds = await fileSelectionService.GetSelectedFileIds(torrentMeta.InfoHash);
            if (selectedIds.Count == 0)
                fileSelectionService.InitializeAllSelected(torrentMeta.InfoHash, torrentMeta.Files.Select(f => f.Id));

            // Compute allowed-pieces bitfield from file selection
            await fileSelectionPieceMap.Recompute(torrentMeta.InfoHash);

            var config = await GetFromDatabase(torrentMeta.InfoHash);
            if (config?.Status != null)
                statusCache.UpdateStatus(torrentMeta.InfoHash, config.Status);

            if (config?.Status == TorrentStatus.Running)
            {
                announceServiceState.AddTorrent(torrentMeta);
                await taskManager.Start(torrentMeta.InfoHash);
            }
        }

        await ResumePendingMagnets(loadedFromDisk);
    }

    /// <summary>
    /// Pending magnets have no .metadata file yet, so they load from their DB rows: an active
    /// (FetchingMetadata) row resumes fetching; a stopped one just becomes visible again.
    /// </summary>
    private async Task ResumePendingMagnets(HashSet<string> loadedFromDisk)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
        var magnetRows = await db.Torrents.AsNoTracking().Where(x => x.MagnetUri != null).ToListAsync();

        foreach (var row in magnetRows)
        {
            //Metadata arrived in an earlier run; the file-based load path already owns this row
            if (loadedFromDisk.Contains(row.InfoHash))
                continue;

            if (!MagnetLink.TryParse(row.MagnetUri, out var magnet, out var parseError))
            {
                logger.LogError("Stored magnet URI for {InfoHash} no longer parses ({Error}); marking stopped", row.InfoHash, parseError);
                statusCache.UpdateStatus(row.InfoHash, TorrentStatus.Stopped);
                continue;
            }

            if (row.Status == TorrentStatus.FetchingMetadata)
            {
                logger.LogInformation("Resuming metadata fetch for pending magnet {InfoHash}", row.InfoHash);
                await metadataFetcher.StartFetching(magnet!);
            }
            else
            {
                statusCache.UpdateStatus(row.InfoHash, row.Status);
            }
        }
    }

    private async Task<TorrentConfiguration?> GetFromDatabase(InfoHash infoHash)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TorrentialDb>();
        var torrent = await db.Torrents.AsNoTracking().FirstOrDefaultAsync(x => x.InfoHash == infoHash.AsString());
        return torrent;
    }
}
