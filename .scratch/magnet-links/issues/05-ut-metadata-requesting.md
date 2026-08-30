# ut_metadata: requesting side

Type: task
Status: resolved
Blocked by: 04

## Question

Implement fetching a torrent's info dictionary from peers via ut_metadata (BEP 9): request 16KiB pieces from peers that advertise `metadata_size`, assemble, handle rejects/stalls by moving to other peers, validate the assembled dictionary's SHA-1 against the expected info-hash, and produce the same `TorrentMetadata` the .torrent-file path yields (`TorrentMetadataParser`). Includes tests against a fake peer.

Retry cadence and concurrent-peer limits follow whatever [Metadata fetch failure policy](02-metadata-fetch-failure-policy.md) decides; if it's still open, build the mechanism policy-agnostic.

## Answer

Implemented in `src/Torrential/Peers/UtMetadata.cs` + a new `TorrentMetadataParser.FromInfoDictionary` (TDD; 13 new tests, all green, no regressions — full suite 162 passed with the same 8 pre-existing environmental failures noted on [Extension protocol (BEP 10) in the peer stack](04-extension-protocol-handshake.md)).

**What landed:**

- **Codec** (`UtMetadata`): `CreateRequest(piece)` and `TryParse` for request/data/reject, byte-verified against BEP 9's worked examples; data messages split the bencoded header from the trailing raw piece bytes via BencodeNET's stream position. Constants: `BlockSize` 16 KiB, `MaxMetadataSize` 4 MiB sanity cap.
- **`TorrentMetadataParser.FromInfoDictionary(bytes)`**: wraps the exact received bytes in a `d4:info…e` envelope and reuses `FromStream`, so the result — including the info-hash computed over the original bytes, never a decode-encode roundtrip — is identical to the .torrent-file path (fixture-equivalence test proves it field by field).
- **`UtMetadataRequester : IExtensionMessageHandler`** (per-peer, registered via ticket 04's `RegisterExtensionHandler`): requests pieces sequentially from one peer, enforcing BEP 9's rules — no/oversized `metadata_size` → don't request; non-final piece must be exactly 16 KiB; `total_size` conflicting with the advertised size fails the peer; reject fails the peer; per-piece stall timeout (default 20s, ctor-injectable) instead of hanging; assembled bytes must SHA-1 to the expected info-hash or the whole blob is discarded. Returns validated bytes or null.
- **`MetadataExchange.TryFetchFromPeersAsync(expectedInfoHash, peers)`**: tries candidate (client, requester) pairs in turn, first validated success → `TorrentMetadata`; null when all fail. Per the failure policy, the indefinite retry-across-announces loop is the caller's — [Magnet add engine flow](07-magnet-add-engine-flow.md) owns that cadence.

**For ticket 06** (serving side): `UtMetadataRequester.HandleAsync` deliberately ignores incoming `request` messages — the serving handler picks those up. `UtMetadata.TryParse` already parses requests; a `CreateData`/`CreateReject` writer and the flood-control rule are what's left. The fake-peer pattern in `test/Torrential.Tests/UtMetadataRequesterTests.cs` (`ServePieces`/`FeedDataMessage` over the 04 harness) hand-crafts wire bytes and is the template for serving-side tests.

Changes are uncommitted in the working tree alongside ticket 04's.
