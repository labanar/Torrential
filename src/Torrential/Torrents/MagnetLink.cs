using System.Net;

namespace Torrential.Torrents;

public enum MagnetLinkError
{
    None,
    NotMagnetUri,
    MissingInfoHash,
    UnsupportedV2Only,
    InvalidInfoHash,
}

public readonly record struct MagnetPeerEndpoint(string Host, int Port);

/// <summary>
/// A parsed v1 (btih) magnet URI. Hybrid magnets resolve via their v1 hash; v2-only (btmh)
/// magnets are rejected with a distinct error so callers can surface a clear message.
/// </summary>
public sealed class MagnetLink
{
    public required string RawUri { get; init; }
    public required InfoHash InfoHash { get; init; }
    public string? DisplayName { get; init; }
    public required IReadOnlyList<string> Trackers { get; init; }
    public required IReadOnlyList<MagnetPeerEndpoint> DirectPeers { get; init; }

    /// <summary>With trackers-only discovery (+ x.pe bootstrap), a source-less magnet can never resolve.</summary>
    public bool HasPeerSources => Trackers.Count > 0 || DirectPeers.Count > 0;

    /// <summary>Display name when present, else the full 40-char hex info-hash (truncation is a UI choice).</summary>
    public string SuggestedName => string.IsNullOrWhiteSpace(DisplayName) ? InfoHash.AsString() : DisplayName;

    /// <summary>
    /// A zero-piece placeholder for the fetching-metadata phase: it satisfies components that
    /// key off TorrentMetadata (PeerWireClient construction, announce state) before the real
    /// info dictionary arrives. Never persist it — the fetched metadata replaces it wholesale.
    /// </summary>
    public TorrentMetadata CreateStubMetadata() => new()
    {
        Name = SuggestedName,
        AnnounceList = Trackers.ToArray(),
        Files = Array.Empty<TorrentMetadataFile>(),
        PieceSize = 0,
        InfoHash = InfoHash,
        TotalSize = 0,
        PieceHashesConcatenated = Array.Empty<byte>(),
    };

    /// <summary>
    /// Scheme check only — routing decision, not validation. A URL that is a magnet but fails
    /// TryParse still belongs on the magnet path so the user sees the magnet-specific error.
    /// </summary>
    public static bool IsMagnetUri(string? uri) =>
        !string.IsNullOrWhiteSpace(uri) && uri.TrimStart().StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);

    public static bool TryParse(string? uri, out MagnetLink? link, out MagnetLinkError error)
    {
        link = null;
        uri = uri?.Trim();

        if (string.IsNullOrWhiteSpace(uri) || !uri.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            error = MagnetLinkError.NotMagnetUri;
            return false;
        }

        var infoHash = default(InfoHash?);
        var sawBtmh = false;
        var sawInvalidBtih = false;
        string? displayName = null;
        var trackers = new List<string>();
        var directPeers = new List<MagnetPeerEndpoint>();

        foreach (var pair in uri.AsSpan("magnet:?".Length).ToString().Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = pair[..eq];
            var value = Decode(pair[(eq + 1)..]);
            if (value.Length == 0)
                continue;

            switch (key.ToLowerInvariant())
            {
                case "xt":
                    if (value.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryParseBtih(value["urn:btih:".Length..], out var parsed))
                            infoHash ??= parsed;
                        else
                            sawInvalidBtih = true;
                    }
                    else if (value.StartsWith("urn:btmh:", StringComparison.OrdinalIgnoreCase))
                    {
                        sawBtmh = true;
                    }
                    break;

                case "dn":
                    displayName ??= value;
                    break;

                case "tr":
                    if (!trackers.Contains(value, StringComparer.OrdinalIgnoreCase))
                        trackers.Add(value);
                    break;

                case "x.pe":
                    if (TryParseEndpoint(value, out var endpoint))
                        directPeers.Add(endpoint);
                    break;
            }
        }

        if (infoHash is null)
        {
            //A magnet whose only hash is v2, or whose btih is garbage, gets a distinct error each
            error = sawBtmh ? MagnetLinkError.UnsupportedV2Only
                : sawInvalidBtih ? MagnetLinkError.InvalidInfoHash
                : MagnetLinkError.MissingInfoHash;
            return false;
        }

        link = new MagnetLink
        {
            RawUri = uri,
            InfoHash = infoHash.Value,
            DisplayName = displayName,
            Trackers = trackers,
            DirectPeers = directPeers,
        };
        error = MagnetLinkError.None;
        return true;
    }

    private static string Decode(string value) =>
        WebUtility.UrlDecode(value.Replace('+', ' '));

    private static bool TryParseBtih(string value, out InfoHash infoHash)
    {
        infoHash = InfoHash.None;

        //BEP 9: btih is 40 hex chars or the same 20 bytes base32-encoded (32 chars)
        if (value.Length == 40)
        {
            try
            {
                infoHash = InfoHash.FromHexString(value);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        if (value.Length == 32)
            return TryDecodeBase32(value, out infoHash);

        return false;
    }

    private static bool TryDecodeBase32(string value, out InfoHash infoHash)
    {
        //RFC 4648 base32: 32 chars decode to exactly the 20 hash bytes, no padding involved
        infoHash = InfoHash.None;
        Span<byte> bytes = stackalloc byte[20];
        var bitBuffer = 0;
        var bitCount = 0;
        var byteIndex = 0;

        foreach (var c in value)
        {
            var symbol = char.ToUpperInvariant(c) switch
            {
                >= 'A' and <= 'Z' => char.ToUpperInvariant(c) - 'A',
                >= '2' and <= '7' => char.ToUpperInvariant(c) - '2' + 26,
                _ => -1
            };
            if (symbol < 0)
                return false;

            bitBuffer = (bitBuffer << 5) | symbol;
            bitCount += 5;
            if (bitCount >= 8)
            {
                bitCount -= 8;
                bytes[byteIndex++] = (byte)(bitBuffer >> bitCount);
            }
        }

        if (byteIndex != 20)
            return false;

        infoHash = InfoHash.FromSpan(bytes);
        return true;
    }

    private static bool TryParseEndpoint(string value, out MagnetPeerEndpoint endpoint)
    {
        endpoint = default;

        string host;
        string portText;
        if (value.StartsWith('['))
        {
            //Bracketed IPv6: [addr]:port
            var close = value.IndexOf(']');
            if (close < 2 || close + 2 > value.Length || value[close + 1] != ':')
                return false;
            host = value[1..close];
            portText = value[(close + 2)..];
        }
        else
        {
            var colon = value.LastIndexOf(':');
            if (colon <= 0 || colon == value.Length - 1)
                return false;
            host = value[..colon];
            portText = value[(colon + 1)..];
        }

        if (!int.TryParse(portText, out var port) || port < 1 || port > 65535)
            return false;

        endpoint = new MagnetPeerEndpoint(host, port);
        return true;
    }
}
