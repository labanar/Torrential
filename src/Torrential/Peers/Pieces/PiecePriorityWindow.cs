using System.Collections.Concurrent;

namespace Torrential.Peers.Pieces;

/// <summary>
/// Per-torrent ordered list of pieces to download ahead of the normal rarest-first selection
/// (used by streaming). The list is replaced atomically, so a seek is a single Set call.
/// </summary>
public sealed class PiecePriorityWindow
{
    private readonly ConcurrentDictionary<InfoHash, int[]> _windows = new();

    public void Set(InfoHash infoHash, IReadOnlyList<int> orderedPieces) => _windows[infoHash] = orderedPieces.ToArray();

    public void Clear(InfoHash infoHash) => _windows.TryRemove(infoHash, out _);

    public IReadOnlyList<int> Get(InfoHash infoHash) => _windows.TryGetValue(infoHash, out var w) ? w : Array.Empty<int>();
}
