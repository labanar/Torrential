using Microsoft.EntityFrameworkCore;
using Torrential.Files;
using Torrential.Settings;
using Torrential.Torrents;

namespace Torrential.Commands
{
    public class TorrentAddCommand : ICommand<TorrentAddResponse>
    {
        public required TorrentMetadata Metadata { get; init; }
        public required string DownloadPath { get; init; }
        public required string CompletedPath { get; init; }
        public IReadOnlyCollection<long>? SelectedFileIds { get; init; }
        public int? DesiredSeedTimeDays { get; init; }
    }

    public enum TorrentAddError
    {
        None = 0,
        AlreadyAdded,
        InvalidMagnet,
        UnsupportedMagnet,
        NoPeerSources,
    }

    public class TorrentAddResponse
    {
        public InfoHash InfoHash { get; init; }
        public bool Success { get; init; } = true;
        public TorrentAddError Error { get; init; }
        public string? ErrorMessage { get; init; }
    }

    public class TorrentAddCommandHandler(TorrentialDb db, TorrentTaskManager mgr, IMetadataFileService metaFileService, IFileSelectionService fileSelectionService, SettingsManager settingsManager, RecoverableDataDetector recoveryDetector)
        : ICommandHandler<TorrentAddCommand, TorrentAddResponse>
    {
        public async Task<TorrentAddResponse> Execute(TorrentAddCommand command)
        {
            //Any add — .torrent, URL, or magnet — whose info-hash already exists must fail
            //synchronously and touch nothing. Previously this path silently overwrote the
            //existing torrent's .metadata/.fileselection files and swallowed the PK violation.
            if (await db.Torrents.AsNoTracking().AnyAsync(x => x.InfoHash == command.Metadata.InfoHash.AsString()))
            {
                return new()
                {
                    InfoHash = command.Metadata.InfoHash,
                    Success = false,
                    Error = TorrentAddError.AlreadyAdded,
                    ErrorMessage = "This torrent has already been added"
                };
            }

            var fileSettings = await settingsManager.GetFileSettings();
            ApplyFileSelection(command.Metadata, command.SelectedFileIds);

            // Detect pre-existing incomplete data BEFORE metadata save creates the directory
            var recoveryResult = await recoveryDetector.Detect(command.Metadata);

            var seedTimeDays = command.DesiredSeedTimeDays;
            if (seedTimeDays is null)
            {
                var seedSettings = await settingsManager.GetSeedSettings();
                seedTimeDays = seedSettings.DesiredSeedTimeDays;
            }

            await db.AddAsync(new TorrentConfiguration
            {
                InfoHash = command.Metadata.InfoHash,
                DateAdded = DateTimeOffset.UtcNow,
                CompletedPath = string.IsNullOrEmpty(command.CompletedPath) ? fileSettings.CompletedPath : command.CompletedPath,
                DownloadPath = string.IsNullOrEmpty(command.DownloadPath) ? fileSettings.DownloadPath : command.DownloadPath,
                Status = TorrentStatus.Idle,
                DesiredSeedTimeDays = seedTimeDays
            });

            //Save the metadata to the file system
            await metaFileService.SaveMetadata(command.Metadata);

            // Persist the effective file selection (respects user choice from the add dialog)
            var selectedFileIds = command.Metadata.Files.Where(f => f.IsSelected).Select(f => f.Id).ToArray();
            await fileSelectionService.SetSelectedFileIds(command.Metadata.InfoHash, selectedFileIds);

            await db.SaveChangesAsync();
            await mgr.Add(command.Metadata, recoveryResult);

            // Auto-start the torrent immediately after add
            var startResult = await mgr.Start(command.Metadata.InfoHash);
            if (startResult.Success)
            {
                var torrentConfig = await db.Torrents.FindAsync(command.Metadata.InfoHash.AsString());
                if (torrentConfig != null)
                {
                    torrentConfig.Status = TorrentStatus.Running;
                    await db.SaveChangesAsync();
                }
            }

            return new() { InfoHash = command.Metadata.InfoHash };
        }

        private static void ApplyFileSelection(TorrentMetadata metadata, IReadOnlyCollection<long>? selectedFileIds)
        {
            // Backward compatibility: if no selection is provided, keep all files selected.
            if (selectedFileIds == null)
            {
                foreach (var file in metadata.Files)
                    file.IsSelected = true;

                return;
            }

            var selected = selectedFileIds.ToHashSet();
            foreach (var file in metadata.Files)
                file.IsSelected = selected.Contains(file.Id);
        }
    }
}
