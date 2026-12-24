using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Torrential.Extensions.Streaming.Hls;
using Torrential.Extensions.Streaming.Selection;
using Torrential.Files;
using Torrential.Peers.Pieces;
using Torrential.Torrents;

namespace Torrential.Extensions.Streaming;

public sealed class StreamingService(
    TorrentMetadataCache metaCache,
    IFileSelectionService fileSelection,
    FileSelectionPieceMap pieceMap,
    PiecePriorityWindow priorityWindow)
{
    /// <summary>Selects the main file and subtitles, masks every other piece and sets the initial window.</summary>
    public async Task<StreamFileSelection?> PrepareAsync(InfoHash infoHash)
    {
        if (!metaCache.TryGet(infoHash, out var meta)) return null;
        var selection = StreamFileSelector.Select(meta);
        if (selection is null) return null;

        var ids = selection.Subtitles.Append(selection.MainFile).Select(f => f.Id).ToList();
        await fileSelection.SetSelectedFileIds(infoHash, ids);
        await pieceMap.Recompute(infoHash);
        priorityWindow.Set(infoHash, StreamPieceWindow.Compute(meta, selection));
        return selection;
    }

    /// <summary>Moves the sequential window to a byte offset within the main file.</summary>
    public bool Seek(InfoHash infoHash, StreamFileSelection selection, long byteOffset)
    {
        if (!metaCache.TryGet(infoHash, out var meta)) return false;
        priorityWindow.Set(infoHash, StreamPieceWindow.Compute(meta, selection, byteOffset));
        return true;
    }
}

public static class StreamingExtensions
{
    public static IServiceCollection AddTorrentialStreaming(this IServiceCollection services)
    {
        services.AddSingleton<StreamingService>();
        services.TryAddSingleton(new StreamingOptions());
        services.TryAddSingleton<IStreamPieceAvailability, VerifiedPieceAvailability>();
        services.AddSingleton<StreamSource>();
        services.AddSingleton<HlsStreamManager>();
        return services;
    }
}
