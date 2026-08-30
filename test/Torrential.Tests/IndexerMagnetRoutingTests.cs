using Torrential.Commands;
using Torrential.Torrents;

namespace Torrential.Tests;

public class MagnetUriDetectionTests
{
    private const string HexHash = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void A_magnet_uri_is_detected()
    {
        Assert.True(MagnetLink.IsMagnetUri($"magnet:?xt=urn:btih:{HexHash}"));
    }

    [Fact]
    public void Detection_is_case_insensitive()
    {
        Assert.True(MagnetLink.IsMagnetUri($"MAGNET:?xt=urn:btih:{HexHash}"));
    }

    [Fact]
    public void A_v2_only_magnet_is_still_a_magnet_uri()
    {
        //Routing happens on scheme alone; the magnet path rejects v2-only with its own message
        Assert.True(MagnetLink.IsMagnetUri("magnet:?xt=urn:btmh:1220cafebabe"));
    }

    [Fact]
    public void Http_urls_are_not_magnet_uris()
    {
        Assert.False(MagnetLink.IsMagnetUri("https://example.com/download/123.torrent"));
    }

    [Fact]
    public void Null_and_whitespace_are_not_magnet_uris()
    {
        Assert.False(MagnetLink.IsMagnetUri(null));
        Assert.False(MagnetLink.IsMagnetUri(""));
        Assert.False(MagnetLink.IsMagnetUri("   "));
    }

    [Fact]
    public void Leading_whitespace_is_ignored()
    {
        //Indexer feeds sometimes pad the link element with whitespace
        Assert.True(MagnetLink.IsMagnetUri($"  magnet:?xt=urn:btih:{HexHash}"));
    }
}

public class MagnetAddValidationTests
{
    private const string HexHash = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void A_magnet_with_trackers_validates()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}&tr=udp%3A%2F%2Ft.example%3A6969";

        Assert.True(MagnetAddValidation.TryValidate(uri, out var magnet, out var error, out var message));
        Assert.Equal(TorrentAddError.None, error);
        Assert.Null(message);
        Assert.Equal(InfoHash.FromHexString(HexHash), magnet!.InfoHash);
    }

    [Fact]
    public void A_malformed_magnet_fails_with_invalid_magnet()
    {
        Assert.False(MagnetAddValidation.TryValidate("magnet:?xt=urn:btih:nothex", out _, out var error, out var message));
        Assert.Equal(TorrentAddError.InvalidMagnet, error);
        Assert.False(string.IsNullOrWhiteSpace(message));
    }

    [Fact]
    public void A_v2_only_magnet_fails_with_unsupported_magnet()
    {
        Assert.False(MagnetAddValidation.TryValidate(
            "magnet:?xt=urn:btmh:1220cafebabecafebabecafebabecafebabecafebabecafebabecafebabecafe",
            out _, out var error, out var message));
        Assert.Equal(TorrentAddError.UnsupportedMagnet, error);
        Assert.Contains("v2", message);
    }

    [Fact]
    public void A_source_less_magnet_fails_with_no_peer_sources()
    {
        Assert.False(MagnetAddValidation.TryValidate($"magnet:?xt=urn:btih:{HexHash}", out _, out var error, out var message));
        Assert.Equal(TorrentAddError.NoPeerSources, error);
        Assert.False(string.IsNullOrWhiteSpace(message));
    }

    [Fact]
    public void A_magnet_with_only_direct_peers_validates()
    {
        //x.pe is honored as a peer source (Magnet add engine flow decision)
        var uri = $"magnet:?xt=urn:btih:{HexHash}&x.pe=10.0.0.1%3A6881";

        Assert.True(MagnetAddValidation.TryValidate(uri, out var magnet, out var error, out _));
        Assert.Equal(TorrentAddError.None, error);
        Assert.Single(magnet!.DirectPeers);
    }
}
