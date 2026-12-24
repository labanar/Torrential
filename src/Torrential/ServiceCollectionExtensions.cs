using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Torrential.Commands;
using Torrential.Files;
using Torrential.Peers;
using Torrential.Pipelines;
using Torrential.Settings;
using Torrential.Torrents;
using Torrential.Trackers;
using Torrential.Trackers.Http;
using Torrential.Trackers.Udp;
using Torrential.Vpn;

namespace Torrential;

public static class ServiceCollectionExtensions
{
    public static void AddTorrential(this IServiceCollection services)
    {
        var dbPath = Path.Combine(FileUtilities.AppDataPath, "torrential.db");

        services.AddDbContext<TorrentialDb>(config => config.UseSqlite($"Data Source={dbPath}"));
        services.AddSingleton<IPeerService, PeerService>();
        services.AddHttpClient<HttpTrackerClient>();
        services.AddSingleton<ITrackerClient>(sp => sp.GetRequiredService<HttpTrackerClient>());
        services.AddSingleton<ITrackerClient, UdpTrackerClient>();

        services.AddSingleton<IFileHandleProvider, FileHandleProvider>();
        services.AddSingleton<IArchiveExtractionService, ArchiveExtractionService>();
        services.AddSingleton<IMetadataFileService, MetadataFileService>();
        services.AddSingleton<FileSelectionService>();
        services.AddSingleton<IFileSelectionService>(sp => sp.GetRequiredService<FileSelectionService>());
        services.AddSingleton<FileSelectionPieceMap>();
        services.AddSingleton<IBlockSaveService, BlockSaveService>();
        services.AddSingleton<PeerSwarm>();
        services.AddSingleton<TorrentRunner>();
        services.AddSingleton<TorrentTaskManager>();

        services.AddSingleton<RecoverableDataDetector>();
        services.AddSingleton<TorrentFileService>();
        services.AddSingleton<PieceReservationService>();
        services.AddSingleton<BitfieldManager>();
        services.AddSingleton<TorrentMetadataCache>();
        services.AddSingleton<Torrential.Peers.Pieces.PiecePriorityWindow>();
        services.AddSingleton<PieceSelector>();
        services.AddSingleton<HandshakeService>();
        services.AddSingleton<SettingsManager>();
        services.AddSingleton<AnnounceServiceState>();
        services.AddSingleton<TorrentStatusCache>();
        services.AddSingleton<TorrentStats>();
        services.AddSingleton<PeerConnectionManager>();
        services.AddSingleton<GeoIpService>();

        // Magnet support: pending-magnet fetch sessions + the hand-off into the normal lifecycle
        services.AddSingleton<MagnetCompletionService>();
        services.AddSingleton<MagnetMetadataFetchService>();
        services.AddSingleton<IMagnetMetadataFetcher>(sp => sp.GetRequiredService<MagnetMetadataFetchService>());

        // Event bus and handler types
        services.AddSingleton<TorrentEventBus>();
        services.AddSingleton<TorrentVerificationTracker>();
        services.AddSingleton<PieceValidator>();
        services.AddSingleton<PeerSwarmMessageDispatcher>();
        services.AddSingleton<TorrentStatusCacheMaintainer>();
        services.AddSingleton<AnnounceServiceEventHandler>();
        services.AddSingleton<PostDownloadActionExecutor>();

        //TODO - add service extension that scans the provided assemblies for implementations of ICommandHandler<,>
        services.AddCommandHandler<TorrentAddCommand, TorrentAddResponse, TorrentAddCommandHandler>();
        services.AddCommandHandler<TorrentAddMagnetCommand, TorrentAddMagnetResponse, TorrentAddMagnetCommandHandler>();
        services.AddCommandHandler<TorrentStartCommand, TorrentStartResponse, TorrentStartCommandHandler>();
        services.AddCommandHandler<TorrentStopCommand, TorrentStopResponse, TorrentStopCommandHandler>();
        services.AddCommandHandler<TorrentRemoveCommand, TorrentRemoveResponse, TorrentRemoveCommandHandler>();

        services.AddHostedService<HalfOpenConnectionShakerService>();

        services.AddHostedService<TorrentThroughputRatesNotifier>();
        services.AddHostedService<BitfieldSyncService>();
        services.AddHostedService<AnnounceService>();
        services.AddHostedService<SeedTimeEnforcementService>();
        services.AddHostedService<TcpPeerListenerBackgroundService>();

        services.AddSingleton(GluetunOptions.FromEnvironment());
        services.AddHttpClient(GluetunPortForwardService.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddHostedService<GluetunPortForwardService>();

        services.AddSingleton<IPostDownloadAction, FileCopyPostDownloadAction>();
    }
}
