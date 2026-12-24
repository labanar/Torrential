using System.Net;
using System.Text.RegularExpressions;
using Xunit.Abstractions;

namespace Torrential.Tests.Streaming;

public class SubtitlesTests(ITestOutputHelper output)
{
    private const string Srt = "1\n00:00:01,000 --> 00:00:03,000\nHello world\n\n2\n00:00:04,000 --> 00:00:06,000\nSecond line\n";
    private const string Ass = "[Script Info]\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\nStyle: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,2,2,10,10,10,1\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,Bonjour le monde\n";

    [Fact]
    public async Task Master_Lists_One_Subtitles_Entry_Per_File_And_Each_Is_WebVtt()
    {
        await using var h = await HlsHarness.StartAsync(
            [("Movie.2024.en", ".srt", Srt), ("Movie.2024.fr", ".ass", Ass)], _ => true, TimeSpan.FromSeconds(30), 0x21);
        await h.Http.PostAsync($"/stream/{h.Hash}/prepare", null);

        var master = await h.Http.GetStringAsync($"/stream/{h.Hash}/master.m3u8");
        output.WriteLine(master);
        HlsHarness.Save("subtitles-master.m3u8", master);
        var media = Regex.Matches(master, "^#EXT-X-MEDIA:TYPE=SUBTITLES.*$", RegexOptions.Multiline);
        Assert.Equal(2, media.Count);
        Assert.Contains("SUBTITLES=\"subs\"", master);

        var uris = media.Select(m => Regex.Match(m.Value, "URI=\"([^\"]+)\"").Groups[1].Value).ToList();
        Assert.Equal(2, uris.Distinct().Count());
        // Each EXT-X-MEDIA URI is a one-segment WebVTT playlist (what HLS players require); the segment is the .vtt.
        async Task<string> VttUri(string playlistUri)
        {
            var pl = await h.Http.GetStringAsync($"/stream/{h.Hash}/{playlistUri}");
            HlsHarness.Save("subtitle-playlist-" + playlistUri.Replace('/', '-'), pl);
            Assert.Contains("#EXT-X-ENDLIST", pl);
            return "subtitles/" + pl.Split('\n').Select(l => l.Trim()).Single(l => l.EndsWith(".vtt"));
        }
        foreach (var (playlist, i) in uris.Select((u, i) => (u, i)))
        {
            var uri = await VttUri(playlist);
            var resp = await h.Http.GetAsync($"/stream/{h.Hash}/{uri}");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var vtt = await resp.Content.ReadAsStringAsync();
            output.WriteLine($"--- {uri}\n{vtt}");
            HlsHarness.Save($"subtitle-{i}.vtt", vtt);
            Assert.StartsWith("WEBVTT", vtt);
            var path = Path.Combine(h.Dir, $"check-{i}.vtt");
            await File.WriteAllTextAsync(path, vtt);
            var parse = await HlsHarness.RunAsync("ffmpeg", "-v", "error", "-y", "-i", path, "-f", "webvtt", Path.Combine(h.Dir, $"reparsed-{i}.vtt"));
            Assert.True(parse.Exit == 0 && parse.Err.Trim() == "", "ffmpeg could not parse " + uri + ": " + parse.Err);
        }
        Assert.Contains("Hello world", await h.Http.GetStringAsync($"/stream/{h.Hash}/{await VttUri(uris[0])}"));
        Assert.Contains("Bonjour le monde", await h.Http.GetStringAsync($"/stream/{h.Hash}/{await VttUri(uris[1])}"));
    }

    [Fact]
    public async Task Video_Without_Subtitles_Has_No_Subtitles_Group()
    {
        await using var h = await HlsHarness.StartAsync([], _ => true, TimeSpan.FromSeconds(30), 0x22);
        await h.Http.PostAsync($"/stream/{h.Hash}/prepare", null);
        var master = await h.Http.GetStringAsync($"/stream/{h.Hash}/master.m3u8");
        output.WriteLine(master);
        HlsHarness.Save("no-subtitles-master.m3u8", master);
        Assert.DoesNotContain("SUBTITLES", master);
        Assert.DoesNotContain("EXT-X-MEDIA", master);
    }
}
