using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Torrential.Extensions.Streaming.Selection;
using Torrential.Torrents;

namespace Torrential.Extensions.Streaming.Hls;

/// <summary>Runs one ffmpeg remux per torrent and serves its playlist, segments and converted subtitles.</summary>
public sealed partial class HlsStreamManager(
    TorrentMetadataCache metaCache,
    StreamingService streaming,
    StreamSource source,
    StreamingOptions options,
    ILogger<HlsStreamManager> logger) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<InfoHash, Session> _sessions = new();
    private readonly ConcurrentDictionary<InfoHash, StreamFileSelection> _prepared = new();
    private readonly ConcurrentDictionary<(InfoHash, int), Lazy<Task<string?>>> _subtitles = new();

    [GeneratedRegex(@"^seg_\d{5}\.ts$")]
    private static partial Regex SegmentName();

    public sealed class Session(string dir, CancellationTokenSource cts)
    {
        public string Directory { get; } = dir;
        public CancellationTokenSource Cts { get; } = cts;
        public Task Started { get; set; } = Task.CompletedTask;
        public Process? Ffmpeg { get; set; }
        public StringBuilder Log { get; } = new();
        public double DurationSeconds { get; set; }
        public int LastSeekSegment { get; set; } = -1;
        public string Playlist => Path.Combine(Directory, "media.m3u8");
        public bool Exited => Ffmpeg is { HasExited: true };
    }

    public async Task<StreamFileSelection?> PrepareAsync(InfoHash infoHash)
    {
        var sel = await streaming.PrepareAsync(infoHash);
        if (sel is not null) _prepared[infoHash] = sel;
        return sel;
    }

    public StreamFileSelection? GetPrepared(InfoHash infoHash) => _prepared.GetValueOrDefault(infoHash);

    public async Task<StreamFileSelection?> EnsurePreparedAsync(InfoHash infoHash) =>
        GetPrepared(infoHash) ?? await PrepareAsync(infoHash);

    /// <summary>True when the pieces of the subtitles, head and tail are all present.</summary>
    public bool IsBufferReady(InfoHash infoHash, StreamFileSelection sel)
    {
        if (!metaCache.TryGet(infoHash, out var meta)) return false;
        foreach (var f in sel.Subtitles)
            if (!source.PiecesPresent(meta, f, 0, f.FileSize)) return false;
        // Same pieces the window front-loads: the first head pieces and the last tail pieces of the main file.
        var main = sel.MainFile;
        var mainFirst = (int)(main.FileStartByte / meta.PieceSize);
        var mainLast = (int)((main.FileStartByte + main.FileSize - 1) / meta.PieceSize);
        var headEnd = Math.Min(mainLast, mainFirst + StreamPieceWindow.DefaultHeadPieces - 1);
        var tailStart = Math.Max(mainFirst, mainLast - StreamPieceWindow.DefaultTailPieces + 1);
        var headLength = Math.Min(main.FileSize, (headEnd + 1L) * meta.PieceSize - main.FileStartByte);
        var tailOffset = Math.Max(0, tailStart * (long)meta.PieceSize - main.FileStartByte);
        return source.PiecesPresent(meta, main, 0, headLength)
            && source.PiecesPresent(meta, main, tailOffset, main.FileSize - tailOffset);
    }

    // ---- playlists ----

    /// <summary>Returns the master playlist text, or null on timeout. The media playlist exists by then.</summary>
    public async Task<string?> GetMasterAsync(InfoHash infoHash, string sourceBaseUrl, CancellationToken ct)
    {
        var sel = await EnsurePreparedAsync(infoHash);
        if (sel is null) throw new KeyNotFoundException("No streamable video in torrent");
        var session = GetOrStart(infoHash, sel, sourceBaseUrl);
        if (!await WaitForPlaylistAsync(session, ct)) return null;

        var sb = new StringBuilder();
        sb.Append("#EXTM3U\n#EXT-X-VERSION:3\n");
        for (var i = 0; i < sel.Subtitles.Count; i++)
        {
            var (name, lang) = SubtitleLabel(sel.Subtitles[i].Filename);
            sb.Append($"#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subs\",NAME=\"{name}\"");
            if (lang is not null) sb.Append($",LANGUAGE=\"{lang}\"");
            sb.Append($",DEFAULT=NO,AUTOSELECT=NO,URI=\"subtitles/{i}.m3u8\"\n");
        }
        sb.Append("#EXT-X-STREAM-INF:BANDWIDTH=8000000");
        if (sel.Subtitles.Count > 0) sb.Append(",SUBTITLES=\"subs\"");
        sb.Append("\nmedia.m3u8\n");
        return sb.ToString();
    }

    public async Task<string?> GetMediaPlaylistAsync(InfoHash infoHash, string sourceBaseUrl, CancellationToken ct)
    {
        var sel = await EnsurePreparedAsync(infoHash);
        if (sel is null) throw new KeyNotFoundException("No streamable video in torrent");
        var session = GetOrStart(infoHash, sel, sourceBaseUrl);
        if (!await WaitForPlaylistAsync(session, ct)) return null;
        return await File.ReadAllTextAsync(session.Playlist, ct);
    }

    public enum SegmentStatus { Ok, Timeout, NotFound }

    public async Task<(SegmentStatus Status, string? Path)> GetSegmentAsync(InfoHash infoHash, string name, CancellationToken ct)
    {
        if (!SegmentName().IsMatch(name) || !_sessions.TryGetValue(infoHash, out var session))
            return (SegmentStatus.NotFound, null);
        var path = Path.Combine(session.Directory, name);
        MaybeSeek(infoHash, session, name, path);
        var deadline = DateTime.UtcNow + options.WaitTimeout;
        while (true)
        {
            // The segment is complete once a later one exists, or ffmpeg is done.
            if (File.Exists(path) && (session.Exited || File.Exists(NextSegment(path)) || PlaylistListsFinished(session, name)))
                return (SegmentStatus.Ok, path);
            if (session.Exited) return File.Exists(path) ? (SegmentStatus.Ok, path) : (SegmentStatus.NotFound, null);
            if (DateTime.UtcNow >= deadline) return (SegmentStatus.Timeout, null);
            await Task.Delay(50, ct);
        }
    }

    /// <summary>
    /// A segment well beyond what ffmpeg has produced moves the sequential window to the matching
    /// byte offset (estimated from the duration and file size), so those pieces download next.
    /// </summary>
    private void MaybeSeek(InfoHash infoHash, Session session, string name, string path)
    {
        if (File.Exists(path) || session.DurationSeconds <= 0) return;
        var index = int.Parse(Path.GetFileNameWithoutExtension(name)[4..], CultureInfo.InvariantCulture);
        var produced = Directory.EnumerateFiles(session.Directory, "seg_*.ts").Count();
        if (index < produced + 2 || index == session.LastSeekSegment) return;
        var sel = GetPrepared(infoHash);
        if (sel is null) return;
        var fraction = Math.Clamp(index * options.SegmentSeconds / session.DurationSeconds, 0, 0.999);
        var offset = (long)(fraction * sel.MainFile.FileSize);
        session.LastSeekSegment = index;
        if (streaming.Seek(infoHash, sel, offset))
            logger.LogInformation("Streaming seek: segment {Segment} (produced {Produced}) -> window moved to byte {Offset} of {Size}",
                index, produced, offset, sel.MainFile.FileSize);
    }

    private static string NextSegment(string path)
    {
        var n = int.Parse(Path.GetFileNameWithoutExtension(path)[4..], CultureInfo.InvariantCulture) + 1;
        return Path.Combine(Path.GetDirectoryName(path)!, $"seg_{n:D5}.ts");
    }

    private static bool PlaylistListsFinished(Session s, string name)
    {
        try { return File.Exists(s.Playlist) && File.ReadAllText(s.Playlist).Contains(name); }
        catch (IOException) { return false; }
    }

    private async Task<bool> WaitForPlaylistAsync(Session session, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + options.WaitTimeout;
        while (true)
        {
            if (session.Started.IsFaulted) throw new InvalidOperationException("ffmpeg failed to start: " + session.Started.Exception?.GetBaseException().Message);
            try
            {
                if (File.Exists(session.Playlist) && File.ReadAllText(session.Playlist).Contains("#EXTINF")) return true;
            }
            catch (IOException) { }
            if (session.Exited)
                throw new InvalidOperationException("ffmpeg exited without a playlist: " + session.Log);
            if (DateTime.UtcNow >= deadline)
            {
                // Stalled on missing pieces: drop the session so a later request starts fresh.
                DropSession(session);
                return false;
            }
            await Task.Delay(50, ct);
        }
    }

    // ---- sessions ----

    private Session GetOrStart(InfoHash infoHash, StreamFileSelection sel, string sourceBaseUrl)
    {
        return _sessions.GetOrAdd(infoHash, _ =>
        {
            var dir = Path.Combine(options.WorkDirectory, infoHash.AsString());
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var session = new Session(dir, new CancellationTokenSource());
            session.Started = Task.Run(() => RunAsync(session, sel, $"{sourceBaseUrl}/stream/{infoHash.AsString()}/source"));
            return session;
        });
    }

    private void DropSession(Session session)
    {
        foreach (var kv in _sessions.Where(kv => kv.Value == session)) _sessions.TryRemove(kv);
        session.Cts.Cancel();
        Ffmpeg.Kill(session.Ffmpeg!);
    }

    private async Task RunAsync(Session session, StreamFileSelection sel, string sourceUrl)
    {
        var ct = session.Cts.Token;
        try
        {
            // Audio is copied when already AAC, otherwise converted. Probing waits for the head pieces.
            var probe = await Ffmpeg.RunAsync(options.FfprobePath,
                ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_name", "-of", "csv=p=0", sourceUrl], ct);
            var audioCodec = probe.StdOut.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim().TrimEnd(',');
            var dur = await Ffmpeg.RunAsync(options.FfprobePath,
                ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", sourceUrl], ct);
            if (double.TryParse(dur.StdOut.Trim().Split('\n')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                session.DurationSeconds = d;
            var audio = string.Equals(audioCodec, "aac", StringComparison.OrdinalIgnoreCase)
                ? new[] { "-c:a", "copy" }
                : new[] { "-c:a", "aac", "-b:a", "192k", "-ac", "2" };

            var args = new List<string>
            {
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                "-i", sourceUrl,
                "-map", "0:v:0", "-map", "0:a:0?", "-sn", "-dn",
                "-c:v", "copy",
            };
            args.AddRange(audio);
            args.AddRange(["-f", "hls", "-hls_time", options.SegmentSeconds.ToString(CultureInfo.InvariantCulture),
                "-hls_list_size", "0", "-hls_playlist_type", "event",
                "-hls_segment_filename", Path.Combine(session.Directory, "seg_%05d.ts"),
                "-hls_base_url", "segments/",
                session.Playlist]);
            session.Ffmpeg = Ffmpeg.Start(options.FfmpegPath, args, session.Log);
            ct.Register(() => Ffmpeg.Kill(session.Ffmpeg));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Streaming session for {Hash} failed to start", sel.MainFile.Filename);
            session.Log.AppendLine(ex.Message);
            throw;
        }
    }

    // ---- subtitles ----

    /// <summary>One-segment WebVTT playlist that wraps subtitles/{n}.vtt, as HLS players require of a SUBTITLES rendition.</summary>
    public async Task<string> GetSubtitlePlaylistAsync(InfoHash infoHash, int n)
    {
        var sel = await EnsurePreparedAsync(infoHash);
        if (sel is null || n < 0 || n >= sel.Subtitles.Count) throw new KeyNotFoundException();
        var duration = _sessions.TryGetValue(infoHash, out var s) && s.DurationSeconds > 0 ? s.DurationSeconds : 3600;
        var secs = Math.Ceiling(duration);
        return "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-PLAYLIST-TYPE:VOD\n" +
            $"#EXT-X-TARGETDURATION:{secs.ToString(CultureInfo.InvariantCulture)}\n#EXT-X-MEDIA-SEQUENCE:0\n" +
            $"#EXTINF:{duration.ToString("F3", CultureInfo.InvariantCulture)},\n{n}.vtt\n#EXT-X-ENDLIST\n";
    }

    /// <summary>Returns the WebVTT file path for subtitle n, or null on timeout. Throws KeyNotFound if there is no such subtitle.</summary>
    public async Task<string?> GetSubtitleAsync(InfoHash infoHash, int n, CancellationToken ct)
    {
        var sel = await EnsurePreparedAsync(infoHash);
        if (sel is null || n < 0 || n >= sel.Subtitles.Count) throw new KeyNotFoundException();
        if (!metaCache.TryGet(infoHash, out var meta)) throw new KeyNotFoundException();
        var file = sel.Subtitles[n];

        if (!await source.WaitForRangeAsync(meta, file, 0, file.FileSize, options.WaitTimeout, ct)) return null;
        var lazy = _subtitles.GetOrAdd((infoHash, n), _ => new Lazy<Task<string?>>(() => ConvertSubtitleAsync(meta, file, infoHash, n)));
        try { return await lazy.Value.WaitAsync(ct); }
        catch { _subtitles.TryRemove((infoHash, n), out _); throw; }
    }

    private async Task<string?> ConvertSubtitleAsync(TorrentMetadata meta, TorrentMetadataFile file, InfoHash infoHash, int n)
    {
        var dir = Path.Combine(options.WorkDirectory, infoHash.AsString(), "subs");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, $"{n}{Path.GetExtension(file.Filename)}");
        var output = Path.Combine(dir, $"{n}.vtt");
        await using (var fs = File.Create(input))
            if (!await source.CopyRangeAsync(meta, file, 0, file.FileSize, fs, CancellationToken.None)) return null;
        var r = await Ffmpeg.RunAsync(options.FfmpegPath, ["-hide_banner", "-loglevel", "error", "-y", "-i", input, "-f", "webvtt", output], CancellationToken.None);
        if (r.ExitCode != 0) throw new InvalidOperationException("Subtitle conversion failed: " + r.StdErr);
        return output;
    }

    private static (string Name, string? Lang) SubtitleLabel(string filename)
    {
        var stem = Path.GetFileNameWithoutExtension(filename.Replace('\\', '/'));
        var name = stem.Replace("\"", "'");
        string? lang = null;
        var dot = stem.LastIndexOf('.');
        if (dot > 0)
        {
            var tag = stem[(dot + 1)..];
            if (tag.Length is 2 or 3 && tag.All(char.IsLetter)) lang = tag.ToLowerInvariant();
        }
        return (name, lang);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _sessions.Values) { s.Cts.Cancel(); if (s.Ffmpeg is not null) Ffmpeg.Kill(s.Ffmpeg); }
        _sessions.Clear();
        await Task.CompletedTask;
    }
}
