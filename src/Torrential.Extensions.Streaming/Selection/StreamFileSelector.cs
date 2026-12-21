using Torrential.Torrents;

namespace Torrential.Extensions.Streaming.Selection;

public sealed record StreamFileSelection(TorrentMetadataFile MainFile, IReadOnlyList<TorrentMetadataFile> Subtitles);

/// <summary>Chooses the main media file (largest known video) and its sidecar subtitles.</summary>
public static class StreamFileSelector
{
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".webm", ".ts", ".m2ts", ".wmv", ".mpg", ".mpeg"
    };

    public static readonly IReadOnlySet<string> SubtitleExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".vtt", ".ass", ".sub"
    };

    public static StreamFileSelection? Select(TorrentMetadata metadata)
    {
        var main = metadata.Files
            .Where(f => VideoExtensions.Contains(f.Extension) && !IsSample(f.Filename))
            .OrderByDescending(f => f.FileSize)
            .FirstOrDefault();
        if (main is null) return null;

        // Sidecar: a subtitle file in the same directory as, or below, the main file's directory
        // (covers a "Subs/" folder), so long as it is not beside a different, unrelated location.
        var mainDir = DirectoryOf(main.Filename);
        var subtitles = metadata.Files
            .Where(f => SubtitleExtensions.Contains(f.Extension) && IsSidecar(mainDir, DirectoryOf(f.Filename)))
            .OrderBy(f => f.Filename, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new StreamFileSelection(main, subtitles);
    }

    private static bool IsSample(string filename)
    {
        var segments = filename.Replace('\\', '/').Split('/');
        var name = Path.GetFileNameWithoutExtension(segments[^1]);
        return segments[..^1].Any(s => s.Equals("sample", StringComparison.OrdinalIgnoreCase) || s.Equals("samples", StringComparison.OrdinalIgnoreCase))
            || name.Equals("sample", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("sample-", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-sample", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".sample", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("_sample", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(" sample", StringComparison.OrdinalIgnoreCase);
    }

    private static string DirectoryOf(string filename)
    {
        var f = filename.Replace('\\', '/');
        var i = f.LastIndexOf('/');
        return i < 0 ? "" : f[..i];
    }

    private static bool IsSidecar(string mainDir, string subDir) =>
        mainDir.Length == 0
        || subDir.Equals(mainDir, StringComparison.OrdinalIgnoreCase)
        || subDir.StartsWith(mainDir + "/", StringComparison.OrdinalIgnoreCase);
}
