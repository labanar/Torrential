using Torrential.Torrents;

namespace Torrential.Tests;

public class MagnetLinkTests
{
    private const string HexHash = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void Parses_a_minimal_v1_magnet_with_hex_hash()
    {
        Assert.True(MagnetLink.TryParse($"magnet:?xt=urn:btih:{HexHash}", out var link, out var error));
        Assert.Equal(MagnetLinkError.None, error);
        Assert.Equal(InfoHash.FromHexString(HexHash), link!.InfoHash);
        Assert.Null(link.DisplayName);
        Assert.Empty(link.Trackers);
        Assert.Empty(link.DirectPeers);
    }

    [Fact]
    public void Parses_a_base32_hash_to_the_same_info_hash_as_hex()
    {
        //"MFRGGZDFMZTWQ2LKNNWG23TPOBYXE43U" is base32 for ascii "abcdefghijklmnopqrst"
        var expected = InfoHash.FromSpan("abcdefghijklmnopqrst"u8.ToArray());
        Assert.True(MagnetLink.TryParse("magnet:?xt=urn:btih:MFRGGZDFMZTWQ2LKNNWG23TPOBYXE43U", out var link, out _));
        Assert.Equal(expected, link!.InfoHash);
    }

    [Fact]
    public void Base32_hash_is_case_insensitive()
    {
        Assert.True(MagnetLink.TryParse("magnet:?xt=urn:btih:mfrggzdfmztwq2lknnwg23tpobyxe43u", out var link, out _));
        Assert.Equal(InfoHash.FromSpan("abcdefghijklmnopqrst"u8.ToArray()), link!.InfoHash);
    }

    [Fact]
    public void Parses_display_name_and_url_decodes_it()
    {
        Assert.True(MagnetLink.TryParse($"magnet:?xt=urn:btih:{HexHash}&dn=My%20Cool+Torrent", out var link, out _));
        Assert.Equal("My Cool Torrent", link!.DisplayName);
    }

    [Fact]
    public void Parses_repeated_trackers_preserving_order()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}" +
                  "&tr=udp%3A%2F%2Ftracker.example.com%3A6969%2Fannounce" +
                  "&tr=http%3A%2F%2Fbackup.example.org%2Fannounce";
        Assert.True(MagnetLink.TryParse(uri, out var link, out _));
        Assert.Equal(
            new[] { "udp://tracker.example.com:6969/announce", "http://backup.example.org/announce" },
            link!.Trackers);
    }

    [Fact]
    public void Duplicate_trackers_are_collapsed()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}&tr=udp%3A%2F%2Ft.example%3A80&tr=udp%3A%2F%2Ft.example%3A80";
        Assert.True(MagnetLink.TryParse(uri, out var link, out _));
        Assert.Single(link!.Trackers);
    }

    [Fact]
    public void Parses_direct_peer_params()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}&x.pe=192.168.1.5%3A6881&x.pe=peer.example.com:51413";
        Assert.True(MagnetLink.TryParse(uri, out var link, out _));
        Assert.Equal(
            new[] { new MagnetPeerEndpoint("192.168.1.5", 6881), new MagnetPeerEndpoint("peer.example.com", 51413) },
            link!.DirectPeers);
    }

    [Fact]
    public void Parses_bracketed_ipv6_direct_peer()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}&x.pe=[2001:db8::1]:6881";
        Assert.True(MagnetLink.TryParse(uri, out var link, out _));
        Assert.Equal(new MagnetPeerEndpoint("2001:db8::1", 6881), Assert.Single(link!.DirectPeers));
    }

    [Fact]
    public void Malformed_direct_peers_are_skipped_not_fatal()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}&x.pe=nonsense&x.pe=host%3A70000&x.pe=ok.example%3A6881";
        Assert.True(MagnetLink.TryParse(uri, out var link, out _));
        Assert.Equal(new MagnetPeerEndpoint("ok.example", 6881), Assert.Single(link!.DirectPeers));
    }

    [Fact]
    public void Hybrid_magnets_resolve_via_their_v1_hash()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}&xt=urn:btmh:1220cafebabecafebabecafebabecafebabecafebabecafebabecafebabecafebabe";
        Assert.True(MagnetLink.TryParse(uri, out var link, out _));
        Assert.Equal(InfoHash.FromHexString(HexHash), link!.InfoHash);
    }

    [Fact]
    public void V2_only_magnets_are_rejected_with_a_distinct_error()
    {
        var uri = "magnet:?xt=urn:btmh:1220cafebabecafebabecafebabecafebabecafebabecafebabecafebabecafebabe";
        Assert.False(MagnetLink.TryParse(uri, out _, out var error));
        Assert.Equal(MagnetLinkError.UnsupportedV2Only, error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://example.com/file.torrent")]
    [InlineData("magnet?xt=urn:btih:0123456789abcdef0123456789abcdef01234567")]
    public void Non_magnet_input_is_rejected(string? uri)
    {
        Assert.False(MagnetLink.TryParse(uri, out _, out var error));
        Assert.Equal(MagnetLinkError.NotMagnetUri, error);
    }

    [Fact]
    public void Magnet_without_any_xt_is_rejected()
    {
        Assert.False(MagnetLink.TryParse("magnet:?dn=hello&tr=udp%3A%2F%2Ft.example%3A80", out _, out var error));
        Assert.Equal(MagnetLinkError.MissingInfoHash, error);
    }

    [Theory]
    [InlineData("magnet:?xt=urn:btih:tooshort")]
    [InlineData("magnet:?xt=urn:btih:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")] //40 chars but not hex
    [InlineData("magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef0123456")] //39 chars
    public void Invalid_btih_values_are_rejected(string uri)
    {
        Assert.False(MagnetLink.TryParse(uri, out _, out var error));
        Assert.Equal(MagnetLinkError.InvalidInfoHash, error);
    }

    [Fact]
    public void Raw_uri_is_preserved_for_persistence()
    {
        var uri = $"magnet:?xt=urn:btih:{HexHash}&dn=x";
        Assert.True(MagnetLink.TryParse(uri, out var link, out _));
        Assert.Equal(uri, link!.RawUri);
    }

    [Fact]
    public void Has_peer_sources_reflects_trackers_and_direct_peers()
    {
        Assert.True(MagnetLink.TryParse($"magnet:?xt=urn:btih:{HexHash}", out var bare, out _));
        Assert.False(bare!.HasPeerSources);

        Assert.True(MagnetLink.TryParse($"magnet:?xt=urn:btih:{HexHash}&tr=udp%3A%2F%2Ft.example%3A80", out var tracked, out _));
        Assert.True(tracked!.HasPeerSources);

        Assert.True(MagnetLink.TryParse($"magnet:?xt=urn:btih:{HexHash}&x.pe=1.2.3.4%3A6881", out var direct, out _));
        Assert.True(direct!.HasPeerSources);
    }

    [Fact]
    public void Suggested_name_falls_back_to_the_full_hex_hash()
    {
        Assert.True(MagnetLink.TryParse($"magnet:?xt=urn:btih:{HexHash.ToUpperInvariant()}", out var link, out _));
        Assert.Equal(HexHash, link!.SuggestedName, ignoreCase: true);
        Assert.Equal(40, link.SuggestedName.Length);
    }
}
