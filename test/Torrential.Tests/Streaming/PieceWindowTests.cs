using Torrential.Extensions.Streaming.Selection;
using Xunit.Abstractions;

namespace Torrential.Tests.Streaming;

public class PieceWindowTests(ITestOutputHelper output)
{
    // Layout (1000-byte pieces): nfo 0 | sample 1-3 (bytes 500-3500) | main bytes 3500-23500 = pieces 3..23
    // | srt 23500-25000 = pieces 23-24 | ass 25000-27500 = pieces 25-27 | featurette 27500-35500 | poster
    private static (Torrential.Torrents.TorrentMetadata, StreamFileSelection) Setup()
    {
        var meta = StreamingFixtures.Metadata();
        return (meta, StreamFileSelector.Select(meta)!);
    }

    [Fact]
    public void Order_IsSubtitles_Head_Tail_ThenSequential()
    {
        var (meta, sel) = Setup();
        var order = StreamPieceWindow.Compute(meta, sel);
        output.WriteLine("initial window: " + string.Join(",", order));

        var expected = new[] { 23, 24, 25, 26, 27,   // subtitles
                               3, 4, 5, 6,           // head
                               22, 23 /*dup*/,       // tail (23 already present)
                               7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21 };
        Assert.Equal(expected.Distinct(), order);
    }

    [Fact]
    public void Seek_StartsWindowAtSeekPoint()
    {
        var (meta, sel) = Setup();
        var order = StreamPieceWindow.Compute(meta, sel, seekByteOffset: 10_000); // absolute byte 13500 -> piece 13
        output.WriteLine("seek window: " + string.Join(",", order));
        Assert.Equal(13, order[5]);                       // after the 5 subtitle pieces
        Assert.Equal(Enumerable.Range(13, 10), order.Skip(5)); // 13..22 (23 is shared with the srt, already queued)
        Assert.DoesNotContain(3, order.Skip(5));          // head not revisited
    }

    [Fact]
    public void PiecesOutsideSelectedFiles_StayMasked()
    {
        var (meta, sel) = Setup();
        var allowed = StreamPieceWindow.AllowedPieces(meta, sel);
        var order = StreamPieceWindow.Compute(meta, sel);
        output.WriteLine("allowed: " + string.Join(",", allowed.Order()));
        Assert.All(order, p => Assert.Contains(p, allowed));
        Assert.DoesNotContain(0, allowed);    // nfo
        Assert.DoesNotContain(1, allowed);    // sample
        Assert.DoesNotContain(28, allowed);   // featurette
        Assert.DoesNotContain(35, allowed);   // poster
    }
}
