namespace Torrential.Extensions.Streaming.Hls;

public sealed class StreamingOptions
{
    public string FfmpegPath { get; set; } = "ffmpeg";
    public string FfprobePath { get; set; } = "ffprobe";

    /// <summary>Where per-stream playlists, segments and converted subtitles are written.</summary>
    public string WorkDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "torrential-streaming");

    /// <summary>Target HLS segment length. With copied video, segments are cut at the next keyframe.</summary>
    public int SegmentSeconds { get; set; } = 4;

    /// <summary>How long a playlist, segment or subtitle request waits for pieces before it fails with 504.</summary>
    public TimeSpan WaitTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long ffmpeg's read of the source feed waits for one missing piece before the feed is cut.</summary>
    public TimeSpan SourceStallTimeout { get; set; } = TimeSpan.FromMinutes(2);
}
