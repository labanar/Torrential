using Torrential.Extensions.Streaming.Selection;
using Xunit.Abstractions;

namespace Torrential.Tests.Streaming;

public class FileSelectionTests(ITestOutputHelper output)
{
    [Fact]
    public void LargestVideoIsMainFile_SubtitlesChosen_SampleAndNfoNot()
    {
        var meta = StreamingFixtures.Metadata();
        foreach (var f in meta.Files) output.WriteLine($"fixture: {f.Id} {f.Filename} ({f.FileSize} bytes)");

        var sel = StreamFileSelector.Select(meta);

        Assert.NotNull(sel);
        output.WriteLine($"main: {sel!.MainFile.Filename}");
        foreach (var s in sel.Subtitles) output.WriteLine($"subtitle: {s.Filename}");
        Assert.Equal("Movie/Movie.2024.1080p.mkv", sel.MainFile.Filename);
        Assert.Equal(new[] { "Movie/Movie.2024.1080p.en.srt", "Movie/Subs/Movie.2024.1080p.fr.ass" }, sel.Subtitles.Select(s => s.Filename));
        var chosen = sel.Subtitles.Append(sel.MainFile).Select(f => f.Filename).ToList();
        Assert.DoesNotContain("Movie/Sample/movie-sample.mkv", chosen);
        Assert.DoesNotContain("Movie/Movie.nfo", chosen);
    }

    [Fact]
    public void SampleLargerThanMovie_IsStillNotChosen()
    {
        var meta = StreamingFixtures.Metadata();
        meta.Files.First(f => f.Filename.Contains("sample")).FileSize = 90_000;
        Assert.Equal("Movie/Movie.2024.1080p.mkv", StreamFileSelector.Select(meta)!.MainFile.Filename);
    }

    [Fact]
    public void NoVideo_ReturnsNull()
    {
        var meta = StreamingFixtures.Metadata();
        meta.Files = meta.Files.Where(f => f.Extension != ".mkv" && f.Extension != ".mp4").ToList();
        Assert.Null(StreamFileSelector.Select(meta));
    }
}
