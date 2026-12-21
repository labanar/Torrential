using Torrential.Peers;

namespace Torrential.Extensions.Streaming.Hls;

/// <summary>Tells whether pieces of a torrent are downloaded and verified, so their bytes can be read.</summary>
public interface IStreamPieceAvailability
{
    bool HasPieces(InfoHash infoHash, int firstPiece, int lastPiece);
}

internal sealed class VerifiedPieceAvailability(BitfieldManager bitfields) : IStreamPieceAvailability
{
    public bool HasPieces(InfoHash infoHash, int firstPiece, int lastPiece)
    {
        if (!bitfields.TryGetVerificationBitfield(infoHash, out var bf)) return false;
        for (var p = firstPiece; p <= lastPiece; p++)
            if (!bf.HasPiece(p)) return false;
        return true;
    }
}
