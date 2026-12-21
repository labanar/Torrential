using Torrential.Torrents;

namespace Torrential.Tests.Streaming;

internal static class StreamingFixtures
{
    public const long PieceSize = 1000;

    /// <summary>Many files: two videos, a sample, an nfo, two subtitles, a poster. Files are contiguous.</summary>
    public static readonly (string Name, long Size)[] FileList =
    {
        ("Movie/Movie.nfo", 500),
        ("Movie/Sample/movie-sample.mkv", 3_000),
        ("Movie/Movie.2024.1080p.mkv", 20_000),
        ("Movie/Movie.2024.1080p.en.srt", 1_500),
        ("Movie/Subs/Movie.2024.1080p.fr.ass", 2_500),
        ("Movie/Extras/Featurette.mp4", 8_000),
        ("Movie/poster.jpg", 700),
    };

    public static TorrentMetadata Metadata()
    {
        long offset = 0, id = 1;
        var files = new List<TorrentMetadataFile>();
        foreach (var (name, size) in FileList)
        {
            files.Add(new TorrentMetadataFile { Id = id++, Filename = name, FileStartByte = offset, FileSize = size });
            offset += size;
        }
        var pieces = (int)((offset + PieceSize - 1) / PieceSize);
        return new TorrentMetadata
        {
            Name = "Movie",
            InfoHash = InfoHash.FromHexString("0102030405060708091011121314151617181920"),
            PieceSize = PieceSize,
            TotalSize = offset,
            AnnounceList = Array.Empty<string>(),
            Files = files,
            PieceHashesConcatenated = new byte[pieces * 20]
        };
    }
}
