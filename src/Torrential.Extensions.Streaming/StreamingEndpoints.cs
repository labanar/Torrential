using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Torrential.Extensions.Streaming.Hls;
using Torrential.Torrents;

namespace Torrential.Extensions.Streaming;

public static class StreamingEndpoints
{
    public static IEndpointRouteBuilder MapTorrentialStreamingEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/stream/{infoHash}");

        g.MapPost("/prepare", async (string infoHash, HlsStreamManager hls) =>
        {
            if (!TryHash(infoHash, out var hash)) return Results.BadRequest("Invalid info hash");
            var sel = await hls.PrepareAsync(hash);
            return sel is null ? Results.NotFound("No streamable video") : Results.Ok(Describe(hls, hash, sel));
        });

        g.MapGet("/status", (string infoHash, HlsStreamManager hls) =>
        {
            if (!TryHash(infoHash, out var hash)) return Results.BadRequest("Invalid info hash");
            var sel = hls.GetPrepared(hash);
            return sel is null
                ? Results.Ok(new { prepared = false, bufferReady = false })
                : Results.Ok(Describe(hls, hash, sel));
        });

        g.MapGet("/master.m3u8", async (string infoHash, HttpContext ctx, HlsStreamManager hls) =>
            await Playlist(infoHash, ctx, (h, url, ct) => hls.GetMasterAsync(h, url, ct)));

        g.MapGet("/media.m3u8", async (string infoHash, HttpContext ctx, HlsStreamManager hls) =>
            await Playlist(infoHash, ctx, (h, url, ct) => hls.GetMediaPlaylistAsync(h, url, ct)));

        g.MapGet("/segments/{name}", async (string infoHash, string name, HttpContext ctx, HlsStreamManager hls) =>
        {
            if (!TryHash(infoHash, out var hash)) return Results.BadRequest("Invalid info hash");
            var (status, path) = await hls.GetSegmentAsync(hash, name, ctx.RequestAborted);
            return status switch
            {
                HlsStreamManager.SegmentStatus.Ok => Results.File(path!, "video/mp2t"),
                HlsStreamManager.SegmentStatus.Timeout => Results.Problem("Timed out waiting for pieces of this segment", statusCode: 504),
                _ => Results.NotFound(),
            };
        });

        g.MapGet("/subtitles/{n:int}.m3u8", async (string infoHash, int n, HlsStreamManager hls) =>
        {
            if (!TryHash(infoHash, out var hash)) return Results.BadRequest("Invalid info hash");
            try { return Results.Text(await hls.GetSubtitlePlaylistAsync(hash, n), "application/vnd.apple.mpegurl"); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        g.MapGet("/subtitles/{n:int}.vtt", async (string infoHash, int n, HttpContext ctx, HlsStreamManager hls) =>
        {
            if (!TryHash(infoHash, out var hash)) return Results.BadRequest("Invalid info hash");
            try
            {
                var path = await hls.GetSubtitleAsync(hash, n, ctx.RequestAborted);
                return path is null
                    ? Results.Problem("Timed out waiting for subtitle pieces", statusCode: 504)
                    : Results.File(path, "text/vtt");
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        // Local byte feed of the main file for ffmpeg: supports Range, waits for missing pieces.
        g.MapMethods("/source", ["GET", "HEAD"], async (string infoHash, HttpContext ctx, HlsStreamManager hls, TorrentMetadataCache cache, StreamSource src) =>
        {
            if (!TryHash(infoHash, out var hash)) { ctx.Response.StatusCode = 400; return; }
            var sel = hls.GetPrepared(hash);
            if (sel is null || !cache.TryGet(hash, out var meta)) { ctx.Response.StatusCode = 404; return; }
            var file = sel.MainFile;
            long start = 0, end = file.FileSize - 1;
            var partial = false;
            if (ctx.Request.Headers.Range.Count > 0 && ParseRange(ctx.Request.Headers.Range.ToString(), file.FileSize, out start, out end))
                partial = true;
            ctx.Response.Headers.AcceptRanges = "bytes";
            ctx.Response.ContentType = "application/octet-stream";
            ctx.Response.ContentLength = end - start + 1;
            if (partial)
            {
                ctx.Response.StatusCode = 206;
                ctx.Response.Headers.ContentRange = $"bytes {start}-{end}/{file.FileSize}";
            }
            if (HttpMethods.IsHead(ctx.Request.Method)) return;
            try { await src.CopyRangeAsync(meta, file, start, end - start + 1, ctx.Response.Body, ctx.RequestAborted); }
            catch (OperationCanceledException) { }
        });

        return app;
    }

    private static async Task<IResult> Playlist(string infoHash, HttpContext ctx, Func<InfoHash, string, CancellationToken, Task<string?>> get)
    {
        if (!TryHash(infoHash, out var hash)) return Results.BadRequest("Invalid info hash");
        try
        {
            var baseUrl = $"http://127.0.0.1:{ctx.Connection.LocalPort}";
            var text = await get(hash, baseUrl, ctx.RequestAborted);
            return text is null
                ? Results.Problem("Timed out waiting for pieces of the stream start", statusCode: 504)
                : Results.Text(text, "application/vnd.apple.mpegurl");
        }
        catch (KeyNotFoundException e) { return Results.NotFound(e.Message); }
        catch (InvalidOperationException e) { return Results.Problem(e.Message, statusCode: 500); }
    }

    private static object Describe(HlsStreamManager hls, InfoHash hash, Selection.StreamFileSelection sel) => new
    {
        prepared = true,
        bufferReady = hls.IsBufferReady(hash, sel),
        mainFile = sel.MainFile.Filename,
        subtitles = sel.Subtitles.Select(s => s.Filename).ToArray(),
    };

    private static bool TryHash(string s, out InfoHash hash)
    {
        try { hash = InfoHash.FromHexString(s); return true; }
        catch { hash = default; return false; }
    }

    private static bool ParseRange(string header, long size, out long start, out long end)
    {
        start = 0; end = size - 1;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
        var spec = header[6..].Split(',')[0].Trim().Split('-');
        if (spec.Length != 2) return false;
        if (spec[0].Length == 0)
        {
            if (!long.TryParse(spec[1], out var suffix) || suffix <= 0) return false;
            start = Math.Max(0, size - suffix);
            return true;
        }
        if (!long.TryParse(spec[0], out start) || start >= size) return false;
        if (spec[1].Length > 0 && long.TryParse(spec[1], out var e)) end = Math.Min(e, size - 1);
        return end >= start;
    }
}
