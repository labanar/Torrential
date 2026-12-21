using System.Diagnostics;
using System.Net;
using Xunit.Abstractions;

namespace Torrential.Tests.Streaming;

public class PlaylistTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Master_And_Segments_Decode_With_Video_Copied_And_Audio_Aac()
    {
        await using var h = await HlsHarness.StartAsync([], _ => true, TimeSpan.FromSeconds(30), 0x11);
        Assert.Equal(HttpStatusCode.OK, (await h.Http.PostAsync($"/stream/{h.Hash}/prepare", null)).StatusCode);

        var masterResp = await h.Http.GetAsync($"/stream/{h.Hash}/master.m3u8");
        var master = await masterResp.Content.ReadAsStringAsync();
        output.WriteLine("master.m3u8:\n" + master);
        HlsHarness.Save("playlist-master.m3u8", master);
        Assert.Equal(HttpStatusCode.OK, masterResp.StatusCode);
        var masterLines = master.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("#EXTM3U", masterLines[0]);
        Assert.Contains(masterLines, l => l.StartsWith("#EXT-X-STREAM-INF:") && l.Contains("BANDWIDTH="));
        Assert.DoesNotContain("SUBTITLES", master);
        var mediaUri = masterLines.Last();
        Assert.Equal("media.m3u8", mediaUri);

        // The playlist grows while ffmpeg remuxes; wait for the end of the (short) fixture.
        string media;
        var until = DateTime.UtcNow.AddSeconds(30);
        do
        {
            media = await h.Http.GetStringAsync($"/stream/{h.Hash}/{mediaUri}");
            if (media.Contains("#EXT-X-ENDLIST")) break;
            await Task.Delay(100);
        } while (DateTime.UtcNow < until);
        Assert.Contains("#EXT-X-ENDLIST", media);
        output.WriteLine("media.m3u8:\n" + media);
        HlsHarness.Save("playlist-media.m3u8", media);
        var segs = media.Split('\n').Where(l => l.StartsWith("segments/")).ToList();
        Assert.True(segs.Count >= 2, "expected several segments");

        var outDir = Path.Combine(h.Dir, "out");
        Directory.CreateDirectory(outDir);
        var segFiles = new List<string>();
        foreach (var s in segs)
        {
            var bytes = await h.Http.GetByteArrayAsync($"/stream/{h.Hash}/{s}");
            var f = Path.Combine(outDir, Path.GetFileName(s));
            await File.WriteAllBytesAsync(f, bytes);
            segFiles.Add(f);
            var dec = await HlsHarness.RunAsync("ffmpeg", "-v", "error", "-i", f, "-f", "null", "-");
            Assert.True(dec.Exit == 0 && dec.Err.Trim() == "", $"decode of {s} failed: {dec.Err}");
        }

        // Probe the playlist over HTTP: video copied (h264 from the source), audio converted from ac3 to aac.
        var src = await HlsHarness.RunAsync("ffprobe", "-v", "error", "-show_entries", "stream=codec_type,codec_name", "-of", "compact", Path.Combine(h.Dir, "source.mkv"));
        var probe = await HlsHarness.RunAsync("ffprobe", "-v", "error", "-show_entries", "stream=codec_type,codec_name,width,height", "-of", "compact", $"{h.BaseUrl}/stream/{h.Hash}/media.m3u8");
        output.WriteLine("ffprobe source:\n" + src.Out);
        output.WriteLine("ffprobe output:\n" + probe.Out);
        HlsHarness.Save("ffprobe-source.txt", src.Out);
        HlsHarness.Save("ffprobe-output.txt", probe.Out);
        Assert.Contains("codec_name=ac3", src.Out);
        Assert.Contains("codec_name=h264", probe.Out);
        Assert.Contains("codec_type=audio", probe.Out);
        Assert.Contains("codec_name=aac", probe.Out);
        Assert.DoesNotContain("ac3", probe.Out);

        var full = await HlsHarness.RunAsync("ffmpeg", "-v", "error", "-i", $"{h.BaseUrl}/stream/{h.Hash}/media.m3u8", "-f", "null", "-");
        Assert.True(full.Exit == 0 && full.Err.Trim() == "", "full playlist decode failed: " + full.Err);
    }

    [Fact]
    public async Task Request_For_Pieces_That_Never_Arrive_Times_Out()
    {
        var wait = TimeSpan.FromSeconds(2);
        await using var h = await HlsHarness.StartAsync([], _ => false, wait, 0x12);
        await h.Http.PostAsync($"/stream/{h.Hash}/prepare", null);

        var sw = Stopwatch.StartNew();
        var resp = await h.Http.GetAsync($"/stream/{h.Hash}/master.m3u8");
        sw.Stop();
        output.WriteLine($"master.m3u8 -> {(int)resp.StatusCode} after {sw.Elapsed.TotalSeconds:F1}s (configured wait {wait.TotalSeconds}s)");
        Assert.Equal(HttpStatusCode.GatewayTimeout, resp.StatusCode);
        Assert.True(sw.Elapsed >= wait, "returned before the configured wait");

        var seg = await h.Http.GetAsync($"/stream/{h.Hash}/segments/seg_00000.ts");
        output.WriteLine($"segment -> {(int)seg.StatusCode}");
        Assert.NotEqual(HttpStatusCode.OK, seg.StatusCode);
    }
}
