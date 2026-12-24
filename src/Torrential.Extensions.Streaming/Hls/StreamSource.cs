using Torrential.Files;
using Torrential.Torrents;

namespace Torrential.Extensions.Streaming.Hls;

/// <summary>Reads byte ranges of a torrent file out of the .part file, waiting for pieces to arrive.</summary>
public sealed class StreamSource(
    IFileHandleProvider files,
    IStreamPieceAvailability availability,
    StreamingOptions options)
{
    public bool PiecesPresent(TorrentMetadata meta, TorrentMetadataFile file, long offset, long length)
    {
        if (length <= 0) return true;
        var first = (int)((file.FileStartByte + offset) / meta.PieceSize);
        var last = (int)((file.FileStartByte + offset + length - 1) / meta.PieceSize);
        return availability.HasPieces(meta.InfoHash, first, Math.Min(last, meta.NumberOfPieces - 1));
    }

    /// <summary>Waits until the pieces covering the range are verified. False on timeout.</summary>
    public async Task<bool> WaitForRangeAsync(TorrentMetadata meta, TorrentMetadataFile file, long offset, long length, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!PiecesPresent(meta, file, offset, length))
        {
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(50, ct);
        }
        return true;
    }

    /// <summary>Copies the file range to the output, waiting for each chunk's pieces (at most the stall timeout each).</summary>
    public async Task<bool> CopyRangeAsync(TorrentMetadata meta, TorrentMetadataFile file, long offset, long length, Stream output, CancellationToken ct)
    {
        const int chunk = 256 * 1024;
        await using var stream = await files.OpenPartFileSegmentReadStream(meta.InfoHash, file);
        var buffer = new byte[chunk];
        var pos = offset;
        var end = offset + length;
        while (pos < end)
        {
            var n = (int)Math.Min(chunk, end - pos);
            if (!await WaitForRangeAsync(meta, file, pos, n, options.SourceStallTimeout, ct)) return false;
            stream.Position = pos;
            var read = await stream.ReadAsync(buffer.AsMemory(0, n), ct);
            if (read <= 0) return false;
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            pos += read;
        }
        return true;
    }
}
