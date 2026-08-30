using Microsoft.EntityFrameworkCore;
using Torrential.Settings;
using Torrential.Torrents;

namespace Torrential.Commands
{
    public class TorrentAddMagnetCommand : ICommand<TorrentAddMagnetResponse>
    {
        public required string MagnetUri { get; init; }
        public string DownloadPath { get; init; } = "";
        public string CompletedPath { get; init; } = "";
        public int? DesiredSeedTimeDays { get; init; }
    }

    public class TorrentAddMagnetResponse
    {
        public InfoHash InfoHash { get; init; } = InfoHash.None;
        public string? Name { get; init; }
        public bool Success { get; init; } = true;
        public TorrentAddError Error { get; init; }
        public string? ErrorMessage { get; init; }
    }

    /// <summary>
    /// Adds a v1 magnet: validates synchronously (malformed, v2-only, and source-less magnets
    /// are rejected up front — with trackers-only discovery they could never resolve), persists
    /// the pending row, and kicks off the metadata fetch. The torrent appears immediately in
    /// the fetching-metadata state and fills in when the info dictionary arrives.
    /// </summary>
    public class TorrentAddMagnetCommandHandler(
        TorrentialDb db,
        SettingsManager settingsManager,
        TorrentEventBus eventBus,
        IMagnetMetadataFetcher metadataFetcher)
        : ICommandHandler<TorrentAddMagnetCommand, TorrentAddMagnetResponse>
    {
        public async Task<TorrentAddMagnetResponse> Execute(TorrentAddMagnetCommand command)
        {
            if (!MagnetAddValidation.TryValidate(command.MagnetUri, out var magnet, out var validationError, out var validationMessage))
            {
                return Failure(validationError, validationMessage!);
            }

            if (await db.Torrents.AsNoTracking().AnyAsync(x => x.InfoHash == magnet.InfoHash.AsString()))
            {
                return Failure(TorrentAddError.AlreadyAdded, "This torrent has already been added", magnet);
            }

            var fileSettings = await settingsManager.GetFileSettings();
            var seedTimeDays = command.DesiredSeedTimeDays;
            if (seedTimeDays is null)
            {
                var seedSettings = await settingsManager.GetSeedSettings();
                seedTimeDays = seedSettings.DesiredSeedTimeDays;
            }

            await db.AddAsync(new TorrentConfiguration
            {
                InfoHash = magnet.InfoHash,
                DateAdded = DateTimeOffset.UtcNow,
                CompletedPath = string.IsNullOrEmpty(command.CompletedPath) ? fileSettings.CompletedPath : command.CompletedPath,
                DownloadPath = string.IsNullOrEmpty(command.DownloadPath) ? fileSettings.DownloadPath : command.DownloadPath,
                Status = TorrentStatus.FetchingMetadata,
                MagnetUri = magnet.RawUri,
                DesiredSeedTimeDays = seedTimeDays
            });

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                //Two concurrent adds of the same magnet: the PK loser reports the duplicate
                return Failure(TorrentAddError.AlreadyAdded, "This torrent has already been added", magnet);
            }

            //UIs hear about the pending torrent right away; sizes and files fill in on arrival
            await eventBus.PublishTorrentAdded(new TorrentAddedEvent
            {
                InfoHash = magnet.InfoHash,
                Name = magnet.SuggestedName,
                PieceSize = 0,
                NumberOfPieces = 0,
                TotalSize = 0,
                Progress = 0,
                AnnounceList = magnet.Trackers.ToArray(),
                Files = Array.Empty<TorrentMetadataFile>()
            });

            await metadataFetcher.StartFetching(magnet);

            return new()
            {
                InfoHash = magnet.InfoHash,
                Name = magnet.SuggestedName,
                Success = true
            };
        }

        private static TorrentAddMagnetResponse Failure(TorrentAddError error, string message, MagnetLink? magnet = null) => new()
        {
            InfoHash = magnet?.InfoHash ?? InfoHash.None,
            Name = magnet?.SuggestedName,
            Success = false,
            Error = error,
            ErrorMessage = message
        };
    }
}
