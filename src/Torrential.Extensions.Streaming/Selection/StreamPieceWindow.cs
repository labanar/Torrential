using Torrential.Torrents;

namespace Torrential.Extensions.Streaming.Selection;

/// <summary>
/// Computes the ordered piece list for a stream: subtitles, head of the main file, its tail,
/// then sequentially from the head (or from a seek point). Only pieces of the selected files appear.
/// </summary>
public static class StreamPieceWindow
{
    public const int DefaultHeadPieces = 4;
    public const int DefaultTailPieces = 2;

    public static IReadOnlyList<int> Compute(
        TorrentMetadata metadata,
        StreamFileSelection selection,
        long seekByteOffset = 0,
        int headPieces = DefaultHeadPieces,
        int tailPieces = DefaultTailPieces)
    {
        var order = new List<int>();
        var seen = new HashSet<int>();
        var allowed = AllowedPieces(metadata, selection);

        void Add(int piece)
        {
            if (allowed.Contains(piece) && seen.Add(piece)) order.Add(piece);
        }

        foreach (var sub in selection.Subtitles)
        {
            var (first, last) = Range(metadata, sub);
            for (var p = first; p <= last; p++) Add(p);
        }

        var (mainFirst, mainLast) = Range(metadata, selection.MainFile);
        var seekByte = Math.Clamp(seekByteOffset, 0, Math.Max(0, selection.MainFile.FileSize - 1));
        var seekPiece = (int)((selection.MainFile.FileStartByte + seekByte) / metadata.PieceSize);
        var start = seekByteOffset > 0 ? seekPiece : mainFirst;

        // After a seek the window starts at the seek point; the head and tail are only front-loaded
        // for the initial window (the container index at the tail is already buffered by then).
        if (seekByteOffset <= 0)
        {
            for (var p = mainFirst; p <= Math.Min(mainLast, mainFirst + headPieces - 1); p++) Add(p);
            for (var p = Math.Max(mainFirst, mainLast - tailPieces + 1); p <= mainLast; p++) Add(p);
        }

        for (var p = start; p <= mainLast; p++) Add(p);
        return order;
    }

    /// <summary>Pieces covered by the selected files (main + subtitles); all others stay masked.</summary>
    public static IReadOnlySet<int> AllowedPieces(TorrentMetadata metadata, StreamFileSelection selection)
    {
        var set = new HashSet<int>();
        foreach (var file in selection.Subtitles.Append(selection.MainFile))
        {
            var (first, last) = Range(metadata, file);
            for (var p = first; p <= last; p++) set.Add(p);
        }
        return set;
    }

    private static (int First, int Last) Range(TorrentMetadata m, TorrentMetadataFile f)
    {
        var first = (int)(f.FileStartByte / m.PieceSize);
        var last = (int)((f.FileStartByte + Math.Max(f.FileSize, 1) - 1) / m.PieceSize);
        return (first, Math.Min(last, m.NumberOfPieces - 1));
    }
}
