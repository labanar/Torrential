using Torrential.Torrents;

namespace Torrential.Commands;

/// <summary>
/// The synchronous accept/reject decision for a magnet URI, shared by every entry point that
/// takes one (the add-magnet command, and URL endpoints routing magnet download links) so the
/// error codes and messages the user sees stay identical regardless of where the magnet came from.
/// </summary>
public static class MagnetAddValidation
{
    public static bool TryValidate(string? magnetUri, out MagnetLink? magnet, out TorrentAddError error, out string? errorMessage)
    {
        if (!MagnetLink.TryParse(magnetUri, out magnet, out var parseError))
        {
            (error, errorMessage) = parseError switch
            {
                MagnetLinkError.UnsupportedV2Only => (TorrentAddError.UnsupportedMagnet,
                    "This is a BitTorrent v2 magnet link, which isn't supported. Only v1 (btih) magnets can be added."),
                _ => (TorrentAddError.InvalidMagnet,
                    "This isn't a valid magnet link"),
            };
            return false;
        }

        if (!magnet!.HasPeerSources)
        {
            error = TorrentAddError.NoPeerSources;
            errorMessage = "This magnet link has no trackers or peers, so its metadata can never be fetched. DHT is not supported.";
            return false;
        }

        error = TorrentAddError.None;
        errorMessage = null;
        return true;
    }
}
