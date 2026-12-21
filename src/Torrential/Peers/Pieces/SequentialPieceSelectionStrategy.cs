namespace Torrential.Peers.Pieces
{
    /// <summary>
    /// There are cases (Streaming mainly) where we want to download a file in order. Walks the
    /// priority window in order and returns the first piece we need that the peer can supply.
    /// </summary>
    internal static class SequentialPieceSelectionStrategy
    {
        public static int? Next(
            IReadOnlyList<int> window,
            Bitfield myBitfield,
            IBitfield peerBitfield,
            Bitfield? reservationBitfield,
            Bitfield? allowedPieces)
        {
            foreach (var piece in window)
            {
                if (piece < 0 || piece >= myBitfield.NumberOfPieces) continue;
                if (myBitfield.HasPiece(piece)) continue;
                if (!peerBitfield.HasPiece(piece)) continue;
                if (reservationBitfield != null && reservationBitfield.HasPiece(piece)) continue;
                if (allowedPieces != null && !allowedPieces.HasPiece(piece)) continue;
                return piece;
            }
            return null;
        }
    }
}
