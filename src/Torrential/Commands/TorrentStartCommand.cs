using Torrential.Torrents;

namespace Torrential.Commands
{
    public class TorrentStartCommand : ICommand<TorrentStartResponse>
    {
        public required string InfoHash { get; init; }
    }

    public class TorrentStartResponse
    {

    }

    public class TorrentStartCommandHandler(TorrentTaskManager mgr, TorrentialDb db, TorrentMetadataCache metaCache, IMagnetMetadataFetcher metadataFetcher)
        : ICommandHandler<TorrentStartCommand, TorrentStartResponse>
    {
        public async Task<TorrentStartResponse> Execute(TorrentStartCommand command)
        {

            var torrent = await db.Torrents.FindAsync(command.InfoHash);
            if (torrent == null)
            {
                throw new ArgumentException("Torrent not found");
            }

            //A magnet row with no metadata yet: "start" means resume fetching, not join a swarm
            if (torrent.MagnetUri != null && !metaCache.TryGet(command.InfoHash, out _)
                && MagnetLink.TryParse(torrent.MagnetUri, out var magnet, out _))
            {
                await metadataFetcher.StartFetching(magnet!);
                torrent.Status = TorrentStatus.FetchingMetadata;
                await db.SaveChangesAsync();
                return new() { };
            }

            var result = await mgr.Start(command.InfoHash);
            if (!result.Success)
            {
                throw new InvalidOperationException($"Failed to start torrent: {result.Error}");
            }

            torrent.Status = TorrentStatus.Running;
            await db.SaveChangesAsync();
            return new() { };
        }
    }
}
