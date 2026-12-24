using Microsoft.AspNetCore.Hosting;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using Torrential.Extensions.Streaming;
using Torrential.Extensions.Streaming.Hls;
using Torrential.Files;
using Torrential.Peers.Pieces;
using Torrential.Torrents;

namespace Torrential.Tests.Streaming;

/// <summary>Builds a fixture torrent (real mkv + sidecar subtitles in a fake .part file) and hosts the streaming endpoints on loopback.</summary>
internal sealed class HlsHarness : IAsyncDisposable
{
    public const long PieceSize = 16 * 1024;
    public string Dir { get; }
    public TorrentMetadata Meta { get; }
    public HttpClient Http { get; }
    public string BaseUrl { get; }
    public string Hash => Meta.InfoHash.AsString();
    private readonly WebApplication _app;

    public static string? EvidenceDir => Environment.GetEnvironmentVariable("STREAM_EVIDENCE_DIR");

    private HlsHarness(string dir, TorrentMetadata meta, WebApplication app, HttpClient http, string baseUrl)
    { Dir = dir; Meta = meta; _app = app; Http = http; BaseUrl = baseUrl; }

    public static async Task<HlsHarness> StartAsync(IReadOnlyList<(string Name, string Ext, string Content)> subtitles,
        Func<int, bool> pieceAvailable, TimeSpan waitTimeout, byte seedByte)
    {
        var dir = Path.Combine(Path.GetTempPath(), "torrential-hls-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var mkv = Path.Combine(dir, "source.mkv");
        await RunAsync("ffmpeg", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "8",
            "-c:v", "libx264", "-g", "25", "-keyint_min", "25", "-sc_threshold", "0", "-pix_fmt", "yuv420p",
            "-c:a", "ac3", "-ac", "2", mkv);

        // Torrent layout: main video, then the subtitles, written back to back into the fake .part file.
        var contents = new List<(string Name, byte[] Data)> { ("Movie/Movie.2024.mkv", await File.ReadAllBytesAsync(mkv)) };
        foreach (var (name, ext, content) in subtitles)
            contents.Add(($"Movie/Subs/{name}{ext}", System.Text.Encoding.UTF8.GetBytes(content)));

        long offset = 0, id = 1;
        var files = new List<TorrentMetadataFile>();
        var part = new MemoryStream();
        foreach (var (name, data) in contents)
        {
            files.Add(new TorrentMetadataFile { Id = id++, Filename = name, FileStartByte = offset, FileSize = data.Length });
            part.Write(data);
            offset += data.Length;
        }
        var pieces = (int)((offset + PieceSize - 1) / PieceSize);
        var hashBytes = new byte[20]; Array.Fill(hashBytes, seedByte);
        var meta = new TorrentMetadata
        {
            Name = "Movie",
            InfoHash = InfoHash.FromHexString(Convert.ToHexString(hashBytes)),
            PieceSize = PieceSize,
            TotalSize = offset,
            AnnounceList = Array.Empty<string>(),
            Files = files,
            PieceHashesConcatenated = new byte[pieces * 20],
        };
        var partPath = Path.Combine(dir, meta.InfoHash.AsString() + ".part");
        await File.WriteAllBytesAsync(partPath, part.ToArray());

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var cache = new TorrentMetadataCache();
        cache.Add(meta);
        var selection = new FakeFileSelection();
        builder.Services.AddSingleton(cache);
        builder.Services.AddSingleton<IFileSelectionService>(selection);
        builder.Services.AddSingleton<FileSelectionPieceMap>();
        builder.Services.AddSingleton<PiecePriorityWindow>();
        builder.Services.AddSingleton<IFileHandleProvider>(new FakePartFiles(partPath));
        builder.Services.AddSingleton<IStreamPieceAvailability>(new FakeAvailability(pieceAvailable));
        builder.Services.AddTorrentialStreaming();
        builder.Services.AddSingleton(new StreamingOptions
        {
            WorkDirectory = Path.Combine(dir, "work"),
            SegmentSeconds = 2,
            WaitTimeout = waitTimeout,
        });
        var app = builder.Build();
        app.MapTorrentialStreamingEndpoints();
        await app.StartAsync();
        var baseUrl = app.Urls.First();
        var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(60) };
        return new HlsHarness(dir, meta, app, http, baseUrl);
    }

    public static async Task<(int Exit, string Out, string Err)> RunAsync(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, await o, await e);
    }

    public static void Save(string name, string content)
    {
        if (EvidenceDir is null) return;
        Directory.CreateDirectory(EvidenceDir);
        File.WriteAllText(Path.Combine(EvidenceDir, name), content);
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        try { Directory.Delete(Dir, true); } catch { }
    }

    private sealed class FakeFileSelection : IFileSelectionService
    {
        private IReadOnlySet<long> _ids = new HashSet<long>();
        public Task<IReadOnlySet<long>> GetSelectedFileIds(InfoHash infoHash) => Task.FromResult(_ids);
        public Task SetSelectedFileIds(InfoHash infoHash, IReadOnlyCollection<long> fileIds)
        { _ids = fileIds.ToHashSet(); return Task.CompletedTask; }
    }

    private sealed class FakeAvailability(Func<int, bool> has) : IStreamPieceAvailability
    {
        public bool HasPieces(InfoHash infoHash, int firstPiece, int lastPiece)
        {
            for (var p = firstPiece; p <= lastPiece; p++) if (!has(p)) return false;
            return true;
        }
    }

    private sealed class FakePartFiles(string partPath) : IFileHandleProvider
    {
        public ValueTask<SafeFileHandle> GetPartFileHandle(InfoHash infoHash) =>
            ValueTask.FromResult(File.OpenHandle(partPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileOptions.Asynchronous));
        public async ValueTask<Stream> OpenPartFileSegmentReadStream(InfoHash infoHash, TorrentMetadataFile file, bool leaveOpen = true) =>
            new PartFileSegmentReadStream(await GetPartFileHandle(infoHash), file.FileStartByte, file.FileSize, leaveOpen: false);
        public ValueTask<SafeFileHandle> GetCompletedFileHandle(InfoHash infoHash, TorrentMetadataFile fileName) => throw new NotSupportedException();
        public Task<string> GetCompletedTorrentPath(InfoHash infoHash) => throw new NotSupportedException();
        public void RemovePartFileHandle(InfoHash hash) { }
    }
}
