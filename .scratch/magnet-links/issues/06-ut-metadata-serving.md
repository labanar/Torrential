# ut_metadata: serving side

Type: task
Status: resolved
Blocked by: 04

## Question

Implement answering other peers' ut_metadata requests for torrents whose metadata we hold: advertise `metadata_size` in the extended handshake, serve 16KiB piece responses, reject requests for torrents still awaiting metadata, and apply whatever flood-control convention the research surfaced. Includes tests.

Wire details from [Research: BEP 10 + BEP 9 wire details](01-research-bep9-bep10-wire-details.md).

## Answer

Implemented (TDD; 10 new tests, all green — full suite 172 passed, same 8 pre-existing environmental failures noted on [Extension protocol (BEP 10) in the peer stack](04-extension-protocol-handshake.md)).

**The prerequisite discovery**: `.metadata` files persist `TorrentMetadata` as JSON — the original bencoded info-dict bytes were kept nowhere, and BEP 3 forbids serving a re-encode that doesn't hash to the info-hash. So:

- **`TorrentMetadata.InfoDictionary`** (nullable byte[]) now carries the raw info dict and rides the existing JSON `.metadata` persistence (round-trip tested). `TorrentMetadataParser.FromStream` captures it from .torrent files — re-encoded via BencodeNET, then **verified against the info-hash and withheld (null) on mismatch** so a non-canonical file can never be served wrongly; `FromInfoDictionary` stores the exact wire-received bytes. Legacy `.metadata` files deserialize it as null and simply can't serve, which is spec-legal.
- **Codec writers**: `UtMetadata.CreateData(piece, totalSize, bytes)` (bencoded header + trailing raw bytes) and `CreateReject(piece)`, byte-verified.
- **`UtMetadataServer : IExtensionMessageHandler`** (`src/Torrential/Peers/UtMetadata.cs`): built only via `TryCreate(metadata)`, which requires a present info dict that SHA-1s to the info-hash (BEP 9's serve-side MUST). Answers requests with 16KiB pieces (smaller final piece, `total_size` included); rejects out-of-range indices; flood control rejects once a peer has been served two full copies of the metadata (one instance per peer connection holds the budget). Ignores non-request messages.
- **Reject-while-fetching** (BEP 9 MUST): `UtMetadataRequester.HandleAsync` now answers incoming requests with a reject instead of ignoring them, so fetching-metadata torrents behave correctly once ticket 07 registers requesters.
- **Wiring** (`PeerSwarm.AddToSwarm`): when the peer supports BEP 10 and the torrent's metadata is servable, the server handler is registered *before* the read loop starts (the handler map isn't thread-safe) and the extended handshake advertises `metadata_size`; otherwise the handshake goes out without it. This thin wiring is inspection-verified, like ticket 04's — the swarm has no unit-test seam today.

**Note for [Magnet add engine flow](07-magnet-add-engine-flow.md)**: metadata produced by `FromInfoDictionary` is immediately servable (exact bytes retained), and re-sending `SendExtendedHandshake(metadataSize)` after a fetch completes is how connected peers learn we can now serve — worth doing when transitioning a fetched torrent into the normal lifecycle.

Changes are uncommitted in the working tree alongside tickets 04/05.
