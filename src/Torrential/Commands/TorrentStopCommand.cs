using Torrential.Torrents;

namespace Torrential.Commands
{
    public class TorrentStopCommand : ICommand<TorrentStopResponse>
    {
        public required string InfoHash { get; init; }
    }

    public class TorrentStopResponse
    {

    }

    public class TorrentStopCommandHandler(TorrentTaskManager mgr, TorrentialDb db, IMagnetMetadataFetcher metadataFetcher, TorrentEventBus eventBus)
        : ICommandHandler<TorrentStopCommand, TorrentStopResponse>
    {
        public async Task<TorrentStopResponse> Execute(TorrentStopCommand command)
        {
            //A pending magnet: "stop" halts announcing and metadata requests (uniform controls)
            if (await metadataFetcher.StopFetching(command.InfoHash))
                await eventBus.PublishTorrentStopped(new TorrentStoppedEvent { InfoHash = command.InfoHash });
            else
                await mgr.Stop(command.InfoHash);

            var torrent = await db.Torrents.FindAsync(command.InfoHash);
            if (torrent == null)
            {
                throw new ArgumentException("Torrent not found");
            }

            torrent.Status = TorrentStatus.Stopped;
            await db.SaveChangesAsync();
            return new() { };
        }
    }
}
